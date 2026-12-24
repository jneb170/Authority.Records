using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;
using Modules.Records.Application.Common.Extensions;

namespace Modules.Records.Application.Names.Duplicates.Queries.GetNameDuplicateCandidates;

public sealed class GetNameDuplicateCandidatesHandler : IRequestHandler<GetNameDuplicateCandidatesQuery, NameDuplicatePageDto>
{
    private static readonly Dictionary<string, MatchEvidence> EvidenceByCode =
        NameMatchEvidence.All.ToDictionary(e => e.Code, StringComparer.Ordinal);

    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    public GetNameDuplicateCandidatesHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    {
        _db = db;
        _tenantProvider = tenantProvider;
    }

    public async Task<NameDuplicatePageDto> Handle(GetNameDuplicateCandidatesQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        // A pair either of whose names is only a juvenile subject the reviewer may not see is not on their queue, and not
        // counted (roadmap 1.3, D15); a reviewer who may see it merges it.
        var access = _db.Access;
        var pairs = _db.NameDuplicateCandidates.AsNoTracking().Where(c => c.JurisdictionId == jurisdictionId)
            .WhereNameAllows(access, c => c.FirstNameId)
            .WhereNameAllows(access, c => c.SecondNameId);

        // Nor one that only a detail closed to them made (3.3 D18); another whose names have such a detail is shown, and has its place,
        // by what they see of the two.
        var namesWithClosed = await ClosedNameDetails.NamesAsync(_db, jurisdictionId, nameIds: null, cancellationToken);
        var asSeen = namesWithClosed.Count == 0 ? [] : await DuplicatePairsAsSeen.ScoreAsync(_db, jurisdictionId,
            (await pairs.Where(c => (c.Status == NameDuplicateStatuses.Open || c.Status == request.Status)
                                    && (namesWithClosed.Contains(c.FirstNameId) || namesWithClosed.Contains(c.SecondNameId)))
                .Select(c => new { c.Id, c.FirstNameId, c.SecondNameId }).ToListAsync(cancellationToken))
            .Select(c => (c.Id, c.FirstNameId, c.SecondNameId)).ToList(), cancellationToken);
        var leftOut = asSeen.Where(p => p.Value is null).Select(p => p.Key).ToList();
        if (leftOut.Count > 0)
            pairs = pairs.Where(c => !leftOut.Contains(c.Id));

        var openCount = await pairs.CountAsync(c => c.Status == NameDuplicateStatuses.Open, cancellationToken);
        var inStatus = pairs.Where(c => c.Status == request.Status);
        var total = await inStatus.CountAsync(cancellationToken);

        var page = request.Status == NameDuplicateStatuses.Open && asSeen.Count > leftOut.Count
            ? await PageByScoreAsSeenAsync(inStatus, asSeen, request, cancellationToken)
            : await (request.Status == NameDuplicateStatuses.Open
                    ? inStatus.OrderByDescending(c => c.Score).ThenByDescending(c => c.LastFoundAtUtc)
                    : inStatus.OrderByDescending(c => c.ReviewedAtUtc ?? c.LastFoundAtUtc))
                .ThenBy(c => c.Id)
                .Skip(request.Skip)
                .Take(request.Take)
                .ToListAsync(cancellationToken);

        var nameIds = page.SelectMany(p => new[] { p.FirstNameId, p.SecondNameId }).Distinct().ToList();
        var names = await _db.NameReadModels
            .AsNoTracking()
            .WhereNameAllows(access, n => n.Id)
            .Where(n => n.JurisdictionId == jurisdictionId && nameIds.Contains(n.Id))
            .ToDictionaryAsync(n => n.Id, cancellationToken);

        // The last scan's counts are of the whole index (the background scan has no reviewer): a reviewer from whom a name is
        // hidden (D15, or held for a court order: 1.20, D29) is given none, since a count beside a queue that leaves a pair out
        // would say the pair exists. The same where a detail of a name is closed to them (3.3 D18).
        var mayBeHidden = await _db.HeldForCourtOrder().Where(r => r.JurisdictionId == jurisdictionId && r.RecordType == CourtOrders.NameRecord)
            .Select(r => r.RecordId).ToListAsync(cancellationToken);
        if (!access.SeesEveryName)
            mayBeHidden.AddRange(await _db.JuvenileOnlyNameRecords.Where(j => j.JurisdictionId == jurisdictionId).Select(j => j.NameId).Distinct()
                .ToListAsync(cancellationToken));
        var countsShown = namesWithClosed.Count == 0
            && (await AgencyScopeExtensions.HiddenNamesAsync(_db.JuvenileOnlyNameRecords, access, mayBeHidden, cancellationToken)).Count == 0;

        var state = await _db.NameDuplicateScanStates
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.JurisdictionId == jurisdictionId, cancellationToken);

        var items = page.Select(p =>
            {
                var again = asSeen.GetValueOrDefault(p.Id);
                return new NameDuplicateCandidateDto(
                    p.Id,
                    p.Status,
                    p.Status == NameDuplicateStatuses.Closed ? NameDuplicateClosedReasons.Describe(p.ClosedReason) : null,
                    again?.Score ?? p.Score,
                    again?.Strength ?? p.Strength,
                    again is null ? Evidence(p.EvidenceCodes) : again.Evidence.Select(MatchEvidenceDto.From).ToList(),
                    Side(p.FirstNameId, names),
                    Side(p.SecondNameId, names),
                    p.FirstFoundAtUtc,
                    p.LastFoundAtUtc,
                    p.ReviewedAtUtc,
                    p.ReviewedByUserId);
            })
            .ToList();

        var (scanned, found, closed) = countsShown
            ? (state?.LastNamesScanned ?? 0, state?.LastPairsFound ?? 0, state?.LastPairsClosed ?? 0)
            : (0, 0, 0);
        return new NameDuplicatePageDto(
            items,
            total,
            openCount,
            state?.LastScanCompletedAtUtc,
            scanned,
            found,
            closed,
            // Worked out from what this reply already gives and the reviewer's access alone, so it tells nothing more about
            // the index: zeros, after a scan, to a reviewer from whom a name may be hidden, may be withheld counts (as the
            // classic page decided). Whether a hidden name exists now never decides it. That is every reviewer since a court's seal
            // hides names (3.3 D18): the custodian of one agency is not another's.
            LastScanCountsWithheld: state is not null && !access.SeesEveryName && scanned + found + closed == 0);
    }

    /// <summary>
    /// The page of the open pairs, best first, where some score otherwise for the reviewer than on the queue: the place a pair has must not
    /// say what its score is on details closed to them. Ordered here, from each pair's id, score and date.
    /// </summary>
    private static async Task<List<NameDuplicateCandidate>> PageByScoreAsSeenAsync(
        IQueryable<NameDuplicateCandidate> open, IReadOnlyDictionary<Guid, NameMatchResult?> asSeen, GetNameDuplicateCandidatesQuery request,
        CancellationToken cancellationToken)
    {
        var ids = (await open.Select(c => new { c.Id, c.Score, c.LastFoundAtUtc }).ToListAsync(cancellationToken))
            .OrderByDescending(c => asSeen.GetValueOrDefault(c.Id)?.Score ?? c.Score)
            .ThenByDescending(c => c.LastFoundAtUtc)
            .ThenBy(c => c.Id)
            .Skip(request.Skip)
            .Take(request.Take)
            .Select(c => c.Id)
            .ToList();
        var page = await open.Where(c => ids.Contains(c.Id)).ToListAsync(cancellationToken);
        return [.. page.OrderBy(c => ids.IndexOf(c.Id))];
    }

    /// <summary>Evidence from its stored codes; a code no longer in the catalogue is left out.</summary>
    private static IReadOnlyList<MatchEvidenceDto> Evidence(string codes) =>
        codes.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(code => EvidenceByCode.TryGetValue(code, out var e) ? MatchEvidenceDto.From(e) : null)
            .OfType<MatchEvidenceDto>()
            .ToList();

    private static NameDuplicateSideDto Side(Guid nameId, IReadOnlyDictionary<Guid, NameReadModel> names) =>
        names.TryGetValue(nameId, out var n)
            ? new NameDuplicateSideDto(n.Id, n.RecordNumber, n.NameType, n.LastOrBusinessName, n.FirstName, n.MiddleName, n.DateOfBirth, true)
            : new NameDuplicateSideDto(nameId, null, null, null, null, null, null, false);
}
