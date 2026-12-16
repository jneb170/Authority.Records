using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases;
using Modules.Records.Application.Common.Extensions;

namespace Modules.Records.Application.Search.Sources;

/// <summary>
/// Cases by their incident's numbers (roadmap 1.14, D8): its record number and incident number, through the case read
/// model's <c>WhereVisibleTo</c> and, as every case list, <see cref="CaseReadModelQueries.Listed"/>: a case whose incident
/// was deleted or voided is not found (the voided incident itself is, as an incident). Ranked exact, prefix, contains,
/// then newest.
/// </summary>
internal sealed class CaseSearchSource : ISearchSource
{
    public string Kind => SearchKinds.Case;

    public bool IsReadable(RecordAccess access) => access.CanReadCases && access.AgencyId != Guid.Empty;

    public async Task<IReadOnlyList<Guid>> MatchAsync(SearchContext context, int take, CancellationToken cancellationToken)
    {
        var m = ReportNumberMatch.For(context.Term);
        var (jurisdictionId, number) = (context.JurisdictionId, m.RecordNumber);
        var query = context.Db.CaseReadModels.AsNoTracking().WhereVisibleTo(context.Access).Listed()
            .Where(r => r.JurisdictionId == jurisdictionId);
        query = m.RecordNumberOnly
            ? query.Where(r => r.IncidentRecordNumber == number)
            : query.Where(r => r.IncidentRecordNumber == number
                               || EF.Functions.Like(r.IncidentNum.ToLower(), m.Pattern, SearchText.Escape));
        return await query
            .OrderBy(r => r.IncidentRecordNumber == number || r.IncidentNum.ToLower() == m.Exact ? 0
                : EF.Functions.Like(r.IncidentNum.ToLower(), m.Prefix, SearchText.Escape) ? 1
                : 2)
            .ThenByDescending(r => r.IncidentRecordNumber)
            .Select(r => r.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SearchResultItemDto>> RowsAsync(
        SearchContext context, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        var m = ReportNumberMatch.For(context.Term);
        var rows = await context.Db.CaseReadModels.AsNoTracking().WhereVisibleTo(context.Access).Listed()
            .Where(r => ids.Contains(r.Id))
            .Select(r => new { r.Id, r.IncidentRecordNumber, r.IncidentNum, r.IncidentOccurredOn, r.Status })
            .ToDictionaryAsync(r => r.Id, cancellationToken);
        return ids.Where(rows.ContainsKey).Select(id => rows[id]).Select(r => new SearchResultItemDto(
                Kind,
                r.Id,
                r.IncidentRecordNumber,
                ReportNumberMatch.Title(r.IncidentNum, r.IncidentRecordNumber),
                [],
                r.IncidentOccurredOn is { } occurred ? DateOnly.FromDateTime(occurred) : null,
                r.Status,
                m.MatchedOn(r.IncidentRecordNumber, ("Incident number", r.IncidentNum))))
            .ToList();
    }
}
