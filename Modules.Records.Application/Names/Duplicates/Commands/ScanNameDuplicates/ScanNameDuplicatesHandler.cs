using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Names.Duplicates.Commands.ScanNameDuplicates;

/// <summary>
/// The duplicate scan. Each changed name is scored against the index with
/// <see cref="NameMatchFinder"/>, the same search as "search before create". A pair scoring at
/// least <see cref="MinimumScore"/> with at least <see cref="MinimumStrength"/> evidence goes on
/// the queue (<see cref="NameDuplicateCandidate"/>); an open pair that no longer scores that
/// well, or whose name was deleted, comes off it. Pairs a reviewer marked "not the same" are left
/// alone. Nothing is merged or changed on a name.
/// </summary>
public sealed class ScanNameDuplicatesHandler : IRequestHandler<ScanNameDuplicatesCommand, NameDuplicateScanResult>
{
    /// <summary>The lowest score that puts a pair on the queue: one moderate signal, such as a sound-alike name with the same date of birth.</summary>
    public const int MinimumScore = 40;

    public const MatchStrength MinimumStrength = MatchStrength.Moderate;

    private const int BatchSize = 100;

    private static readonly TimeSpan Overlap = TimeSpan.FromMinutes(1);

    // One scan at a time in this process: the background scan and a reviewer's "scan now" would
    // otherwise race to add the same pair.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;

    public ScanNameDuplicatesHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    {
        _db = db;
        _tenantProvider = tenantProvider;
    }

    public static bool Qualifies(NameMatchResult result) =>
        result.Score >= MinimumScore && result.Strength >= MinimumStrength;

    public async Task<NameDuplicateScanResult> Handle(ScanNameDuplicatesCommand request, CancellationToken cancellationToken)
    {
        if (!await Gate.WaitAsync(0, cancellationToken))
            return new NameDuplicateScanResult(0, 0, 0, AlreadyRunning: true);

        try
        {
            return await ScanAsync(request.FullScan, cancellationToken);
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<NameDuplicateScanResult> ScanAsync(bool fullScan, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var startedAtUtc = DateTime.UtcNow;

        var state = await _db.NameDuplicateScanStates.FirstOrDefaultAsync(s => s.JurisdictionId == jurisdictionId, cancellationToken);
        if (state is null)
        {
            state = NameDuplicateScanState.For(jurisdictionId);
            _db.NameDuplicateScanStates.Add(state);
        }

        // Creating, changing, deleting or restoring a name, or adding detail to it, moves its
        // ModifiedAt, so this finds everything that could change its matches. The overlap covers
        // a save stamped just before the last scan started but committed after it.
        var since = fullScan ? null : state.LastScanStartedAtUtc - Overlap;
        var changed = await _db.Names
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .AsNoTracking()
            .Where(n => n.JurisdictionId == jurisdictionId
                        && (since == null || n.CreatedAt >= since || n.ModifiedAt >= since))
            .OrderBy(n => n.Id)
            .Select(n => new { n.Id, n.IsDeleted })
            .ToListAsync(cancellationToken);

        var finder = new NameMatchFinder(_db);
        var touchedThisScan = new HashSet<Guid>();
        var noLongerMatching = new List<NameDuplicateCandidate>();
        int scanned = 0, found = 0, closed = 0;

        // Deleted names first, so their pairs close for that reason rather than as no longer matching.
        foreach (var batch in changed.Where(n => n.IsDeleted).Select(n => n.Id).Chunk(BatchSize))
        {
            var pairs = await PairsInvolvingAsync(jurisdictionId, batch, cancellationToken);
            foreach (var pair in pairs.Where(p => p.Status == NameDuplicateStatuses.Open))
            {
                pair.Close(NameDuplicateClosedReasons.NameDeleted);
                closed++;
            }

            await _db.SaveChangesAsync(cancellationToken);
        }

        foreach (var batch in changed.Where(n => !n.IsDeleted).Select(n => n.Id).Chunk(BatchSize))
        {
            var pairs = await PairsInvolvingAsync(jurisdictionId, batch, cancellationToken);

            foreach (var nameId in batch)
            {
                var probe = await finder.ProfileOfAsync(jurisdictionId, nameId, cancellationToken);
                if (probe is null)
                    continue; // no read model yet; the next scan after the rebuild picks it up

                scanned++;
                var matches = (await finder.FindAsync(jurisdictionId, probe, nameId, cancellationToken))
                    .Where(m => Qualifies(m.Result))
                    .ToList();

                foreach (var match in matches)
                {
                    var (first, second) = NameDuplicateCandidate.Order(nameId, match.Candidate.Id);
                    var pair = pairs.FirstOrDefault(p => p.FirstNameId == first && p.SecondNameId == second);
                    if (pair is null)
                    {
                        pair = NameDuplicateCandidate.Found(jurisdictionId, nameId, match.Candidate.Id, match.Result, startedAtUtc);
                        _db.NameDuplicateCandidates.Add(pair);
                        pairs.Add(pair);
                        found++;
                    }
                    else
                    {
                        var wasClosed = pair.Status == NameDuplicateStatuses.Closed;
                        pair.FoundAgain(match.Result, startedAtUtc);
                        if (wasClosed)
                            found++;
                    }

                    touchedThisScan.Add(pair.Id);
                }

                // An open pair this name no longer matches comes off the queue at the end of the
                // scan, unless the other name finds it meanwhile (the search is not always
                // symmetric near the candidate cap).
                var stillMatching = matches.Select(m => m.Candidate.Id).ToHashSet();
                noLongerMatching.AddRange(pairs.Where(p => p.Involves(nameId)
                                                           && p.Status == NameDuplicateStatuses.Open
                                                           && !stillMatching.Contains(p.OtherThan(nameId))));
            }

            await _db.SaveChangesAsync(cancellationToken);
        }

        foreach (var pair in noLongerMatching.Distinct().Where(p => !touchedThisScan.Contains(p.Id) && p.Status == NameDuplicateStatuses.Open))
        {
            pair.Close(NameDuplicateClosedReasons.NoLongerMatches);
            closed++;
        }

        state.Completed(startedAtUtc, DateTime.UtcNow, scanned, found, closed);
        await _db.SaveChangesAsync(cancellationToken);
        return new NameDuplicateScanResult(scanned, found, closed);
    }

    private Task<List<NameDuplicateCandidate>> PairsInvolvingAsync(
        Guid jurisdictionId,
        IReadOnlyCollection<Guid> nameIds,
        CancellationToken cancellationToken) =>
        _db.NameDuplicateCandidates
            .Where(p => p.JurisdictionId == jurisdictionId
                        && (nameIds.Contains(p.FirstNameId) || nameIds.Contains(p.SecondNameId)))
            .ToListAsync(cancellationToken);
}
