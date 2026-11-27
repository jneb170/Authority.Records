using Modules.Records.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;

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
                m.Id, m.SurvivorNameId, m.RetiredNameId, m.MergedAtUtc, m.MergedByUserId, m.Reason, m.EvidenceCodes,
                m.UnmergedAtUtc, m.UnmergedByUserId, m.UnmergeReason
            })
            .ToListAsync(cancellationToken);
        if (merges.Count == 0)
            return [];

        // The entry count is what the reader can see (roadmap 1.3, D35): the names' own changes, and the links on their
        // agency's records of a type they can read; another agency's links are not counted, as in the merge preview.
        // Protection order parties are left out (roadmap 1.18, D28).
        var mergeIds = merges.Select(m => m.Id).ToList();
        var entries = await _db.NameMerges
            .AsNoTracking()
            .Where(m => mergeIds.Contains(m.Id))
            .SelectMany(m => m.Entries.Select(e => new { e.MergeId, e.Kind, e.ItemId, e.Detail }))
            .ToListAsync(cancellationToken);
        var view = await NameMergeLinkView.LoadAsync(_db, entries.Select(e => (e.Kind, e.ItemId, e.Detail)), cancellationToken);
        var entryCounts = entries
            .Where(e => NameMergeEntryKinds.IsCounted(e.Kind) && view.Sees(e.Kind, e.ItemId, e.Detail))
            .GroupBy(e => e.MergeId)
            .ToDictionary(g => g.Key, g => g.Count());

        var nameIds = merges.SelectMany(m => new[] { m.SurvivorNameId, m.RetiredNameId }).Distinct().ToList();
        var names = await _db.Names
            .AsNoTracking()
            .Where(n => nameIds.Contains(n.Id))
            .Select(n => new { n.Id, n.RecordNumber, n.MergedIntoNameId })
            .ToDictionaryAsync(n => n.Id, cancellationToken);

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
                    NameMergeLoading.Evidence(m.EvidenceCodes).Select(MatchEvidenceDto.From).ToList(),
                    entryCounts.GetValueOrDefault(m.Id),
                    m.UnmergedAtUtc,
                    m.UnmergedByUserId,
                    m.UnmergeReason,
                    canUndo);
            })
            .ToList();
    }
}
