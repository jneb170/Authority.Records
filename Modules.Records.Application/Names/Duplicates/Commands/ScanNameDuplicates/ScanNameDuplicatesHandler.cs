using System.Collections.Concurrent;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.Names.Profile;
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

    // One scan at a time per jurisdiction in this process: the background scan and a reviewer's
    // "scan now" would otherwise race to add the same pair.
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> Gates = new();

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
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var gate = Gates.GetOrAdd(jurisdictionId, _ => new SemaphoreSlim(1, 1));
        if (!await gate.WaitAsync(0, cancellationToken))
            return new NameDuplicateScanResult(0, 0, 0, AlreadyRunning: true);

        try
        {
            // The queue is the jurisdiction's, kept for every reviewer: the scan matches the whole index, names hidden from
            // whoever pressed "scan now" included (roadmap 1.3, D15), or it would take their pairs off as no longer
            // matching. The queue shows each reviewer the pairs they may see, and the counts count only those.
            NameDuplicateScanResult result;
            using (SystemAccess.Begin())
                result = await ScanAsync(jurisdictionId, request.FullScan, cancellationToken);
            return await AsTheCallerMaySeeAsync(result, cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    // What the scan did, by name, so its counts can be told to its caller as they may see them (roadmap 1.3, D15).
    private readonly List<Guid> _scannedNames = [];
    private readonly List<(Guid First, Guid Second)> _foundPairs = [];
    private readonly List<(Guid First, Guid Second)> _closedPairs = [];

    /// <summary>
    /// The scan's counts as its caller may see them (roadmap 1.3, D15): a name hidden from them, and a pair with one, is not
    /// counted, so "scan now" cannot tell a reviewer that a name they cannot find matched the one they just entered. The
    /// background scan, which has no user, logs its whole counts.
    /// </summary>
    private async Task<NameDuplicateScanResult> AsTheCallerMaySeeAsync(NameDuplicateScanResult result, CancellationToken cancellationToken)
    {
        RecordAccess access;
        try
        {
            access = _db.Access;
        }
        catch (InvalidOperationException)
        {
            return result; // no user in scope: the background scan
        }
        List<Guid> named =
            [.. _scannedNames, .. _foundPairs.SelectMany(p => new[] { p.First, p.Second }), .. _closedPairs.SelectMany(p => new[] { p.First, p.Second })];
        var hidden = await AgencyScopeExtensions.HiddenNamesAsync(_db.JuvenileOnlyNameRecords, access, named, cancellationToken);
        // Nor is a pair counted that only a detail closed to them made one (3.3 D18): found, where it is not on their queue; taken off,
        // whenever a name of it has such a detail, since what it matched on before is gone.
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var closed = _foundPairs.Count + _closedPairs.Count == 0 ? [] : (await ClosedNameDetails.NamesAsync(_db, jurisdictionId, nameIds: null, cancellationToken)).ToHashSet();
        if (hidden.Count == 0 && closed.Count == 0)
            return result;
        bool HasClosed((Guid First, Guid Second) pair) => closed.Contains(pair.First) || closed.Contains(pair.Second);
        var again = await DuplicatePairsAsSeen.ScoreAsync(
            _db, jurisdictionId, _foundPairs.Where(HasClosed).Distinct().Select(p => (p, p.First, p.Second)).ToList(), cancellationToken);
        bool Seen((Guid First, Guid Second) pair) => !hidden.Contains(pair.First) && !hidden.Contains(pair.Second)
                                                     && (!HasClosed(pair) || again.GetValueOrDefault(pair) is not null);
        return result with
        {
            NamesScanned = _scannedNames.Count(id => !hidden.Contains(id)),
            PairsFound = _foundPairs.Count(Seen),
            PairsClosed = _closedPairs.Count(Seen),
        };
    }

    private async Task<NameDuplicateScanResult> ScanAsync(Guid jurisdictionId, bool fullScan, CancellationToken cancellationToken)
    {
        var startedAtUtc = DateTime.UtcNow;
        var fullScanRequestsAtStart = NameDuplicateScanRequests.CountFor(jurisdictionId);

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
            .Select(n => new { n.Id, n.IsDeleted, IsRetired = n.MergedIntoNameId != null })
            .ToListAsync(cancellationToken);

        var finder = new NameMatchFinder(_db);
        var touchedThisScan = new HashSet<Guid>();
        var noLongerMatching = new List<NameDuplicateCandidate>();
        int scanned = 0, found = 0, closed = 0;

        // Deleted and merged-away names first, so their pairs close for that reason rather than
        // as no longer matching.
        foreach (var batch in changed.Where(n => n.IsDeleted || n.IsRetired).Chunk(BatchSize))
        {
            var pairs = await PairsInvolvingAsync(jurisdictionId, batch.Select(n => n.Id).ToArray(), cancellationToken);
            var deleted = batch.Where(n => n.IsDeleted).Select(n => n.Id).ToHashSet();
            foreach (var pair in pairs.Where(p => p.Status == NameDuplicateStatuses.Open))
            {
                pair.Close(deleted.Contains(pair.FirstNameId) || deleted.Contains(pair.SecondNameId)
                    ? NameDuplicateClosedReasons.NameDeleted
                    : NameDuplicateClosedReasons.NameMerged);
                closed++; _closedPairs.Add((pair.FirstNameId, pair.SecondNameId));
            }

            await SaveAsync(cancellationToken);
        }

        foreach (var batch in changed.Where(n => !n.IsDeleted && !n.IsRetired).Select(n => n.Id).Chunk(BatchSize))
        {
            var pairs = await PairsInvolvingAsync(jurisdictionId, batch, cancellationToken);

            foreach (var nameId in batch)
            {
                var probe = await finder.ProfileOfAsync(jurisdictionId, nameId, cancellationToken);
                if (probe is null)
                    continue; // no read model yet; the next scan after the rebuild picks it up

                scanned++; _scannedNames.Add(nameId);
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
                        found++; _foundPairs.Add((pair.FirstNameId, pair.SecondNameId));
                    }
                    else
                    {
                        var wasClosed = pair.Status == NameDuplicateStatuses.Closed;
                        pair.FoundAgain(match.Result, startedAtUtc);
                        if (wasClosed)
                            { found++; _foundPairs.Add((pair.FirstNameId, pair.SecondNameId)); }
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

            await SaveAsync(cancellationToken);
        }

        foreach (var pair in noLongerMatching.Distinct().Where(p => !touchedThisScan.Contains(p.Id) && p.Status == NameDuplicateStatuses.Open))
        {
            pair.Close(NameDuplicateClosedReasons.NoLongerMatches);
            closed++; _closedPairs.Add((pair.FirstNameId, pair.SecondNameId));
        }

        state.Completed(startedAtUtc, DateTime.UtcNow, scanned, found, closed);

        // A full scan asked for while this one ran (a nickname change or a rebuild) was stored on
        // the state, which Completed just overwrote, and names scanned before it used the old
        // table or keys: ask again.
        if (NameDuplicateScanRequests.CountFor(jurisdictionId) != fullScanRequestsAtStart)
            state.RequestFullScan();

        await SaveAsync(cancellationToken);
        return new NameDuplicateScanResult(scanned, found, closed);
    }

    /// <summary>
    /// Saves the scan's changes. A reviewer may dismiss or reopen a pair the scan holds while it
    /// runs; the reviewer's decision wins, so that pair is reloaded, the scan's change to it is
    /// dropped, and the rest is saved again.
    /// </summary>
    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await _db.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (DbUpdateConcurrencyException ex) when (attempt < 3)
            {
                foreach (var entry in ex.Entries)
                    await entry.ReloadAsync(cancellationToken);
            }
        }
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
