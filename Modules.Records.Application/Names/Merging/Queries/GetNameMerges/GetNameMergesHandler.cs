using Modules.Records.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Common.Extensions;

namespace Modules.Records.Application.Names.Merging.Queries.GetNameMerges;

public sealed class GetNameMergesHandler : IRequestHandler<GetNameMergesQuery, IReadOnlyList<NameMergeSummaryDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;

    public GetNameMergesHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    {
        _db = db;
        _tenantProvider = tenantProvider;
    }

    public async Task<IReadOnlyList<NameMergeSummaryDto>> Handle(GetNameMergesQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();

        var merges = await _db.NameMerges
            .AsNoTracking()
            .Where(m => m.JurisdictionId == jurisdictionId
                        && (m.SurvivorNameId == request.NameId || m.RetiredNameId == request.NameId))
            .OrderByDescending(m => m.MergedAtUtc)
            .Select(m => new
            {
                // No count of what the merge moved: it spans every agency's records, which a name.read holder of one
                // agency is not told (1.25 PR 12c review; protection order parties were already left out, D28).
                m.Id, m.SurvivorNameId, m.RetiredNameId, m.MergedAtUtc, m.MergedByUserId, m.Reason, m.EvidenceCodes,
                m.UnmergedAtUtc, m.UnmergedByUserId, m.UnmergeReason
            })
            .ToListAsync(cancellationToken);
        if (merges.Count == 0)
            return [];

        // A merge with a name that is only a juvenile subject the reader may not see is left out, and so is every merge of
        // such a name asked for by its id (roadmap 1.3, D15).
        var hidden = await AgencyScopeExtensions.HiddenNamesAsync(_db.JuvenileOnlyNameRecords, _db.Access,
            merges.SelectMany(m => new[] { m.SurvivorNameId, m.RetiredNameId }).Append(request.NameId).ToList(), cancellationToken);
        if (hidden.Contains(request.NameId))
            return [];
        merges = merges.Where(m => !hidden.Contains(m.SurvivorNameId) && !hidden.Contains(m.RetiredNameId)).ToList();
        if (merges.Count == 0)
            return [];

        var nameIds = merges.SelectMany(m => new[] { m.SurvivorNameId, m.RetiredNameId }).Distinct().ToList();
        var names = await _db.Names
            .AsNoTracking()
            .Where(n => nameIds.Contains(n.Id))
            .Select(n => new { n.Id, n.RecordNumber, n.MergedIntoNameId })
            .ToDictionaryAsync(n => n.Id, cancellationToken);

        // Why they were thought the same can rest on a detail closed to the reader (3.3 D18): then it is not said.
        var closed = await ClosedNameDetails.NamesAsync(_db, jurisdictionId, nameIds, cancellationToken);

        return merges.Select(m =>
            {
                names.TryGetValue(m.SurvivorNameId, out var survivor);
                names.TryGetValue(m.RetiredNameId, out var retired);

                // Only the latest merge of a retired name can be undone, and only while the
                // survivor has not been merged on into a third record.
                var canUndo = m.UnmergedAtUtc is null
                              && retired?.MergedIntoNameId == m.SurvivorNameId
                              && survivor is { MergedIntoNameId: null };

                return new NameMergeSummaryDto(
                    m.Id,
                    m.SurvivorNameId,
                    survivor?.RecordNumber,
                    m.RetiredNameId,
                    retired?.RecordNumber,
                    m.MergedAtUtc,
                    m.MergedByUserId,
                    m.Reason,
                    closed.Contains(m.SurvivorNameId) || closed.Contains(m.RetiredNameId)
                        ? []
                        : NameMergeLoading.Evidence(m.EvidenceCodes).Select(MatchEvidenceDto.From).ToList(),
                    m.UnmergedAtUtc,
                    m.UnmergedByUserId,
                    m.UnmergeReason,
                    canUndo);
            })
            .ToList();
    }
}
