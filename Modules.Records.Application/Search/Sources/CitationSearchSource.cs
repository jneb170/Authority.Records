using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;

namespace Modules.Records.Application.Search.Sources;

/// <summary>
/// Citations by number only (roadmap 1.14, D8): the record number and the citation number, through the read model's
/// <c>WhereVisibleTo</c>. The defendant and the violation's description are not shown (D9). Ranked exact, prefix,
/// contains, then newest.
/// </summary>
internal sealed class CitationSearchSource : ISearchSource
{
    public string Kind => SearchKinds.Citation;

    public bool IsReadable(RecordAccess access) => access.CanReadCitations && access.AgencyId != Guid.Empty;

    public async Task<IReadOnlyList<Guid>> MatchAsync(SearchContext context, int take, CancellationToken cancellationToken)
    {
        var m = ReportNumberMatch.For(context.Term);
        var (jurisdictionId, number) = (context.JurisdictionId, m.RecordNumber);
        var query = context.Db.CitationReadModels.AsNoTracking().WhereVisibleTo(context.Access)
            .Where(r => r.JurisdictionId == jurisdictionId);
        query = m.RecordNumberOnly
            ? query.Where(r => r.JurisdictionId == jurisdictionId && r.RecordNumber == number)
            : query.Where(r => (r.JurisdictionId == jurisdictionId && r.RecordNumber == number)
                               || EF.Functions.Like(r.CitationNum.ToLower(), m.Pattern, SearchText.Escape));
        return await query
            .OrderBy(r => r.RecordNumber == number || r.CitationNum.ToLower() == m.Exact ? 0
                : EF.Functions.Like(r.CitationNum.ToLower(), m.Prefix, SearchText.Escape) ? 1
                : 2)
            .ThenByDescending(r => r.RecordNumber)
            .Select(r => r.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SearchResultItemDto>> RowsAsync(
        SearchContext context, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        var m = ReportNumberMatch.For(context.Term);
        var rows = await context.Db.CitationReadModels.AsNoTracking().WhereVisibleTo(context.Access)
            .Where(r => ids.Contains(r.Id))
            .Select(r => new { r.Id, r.RecordNumber, r.CitationNum, r.IssueDate, r.IsIssued })
            .ToDictionaryAsync(r => r.Id, cancellationToken);
        return ids.Where(rows.ContainsKey).Select(id => rows[id]).Select(r => new SearchResultItemDto(
                Kind,
                r.Id,
                r.RecordNumber,
                ReportNumberMatch.Title(r.CitationNum, r.RecordNumber),
                [],
                DateOnly.FromDateTime(r.IssueDate),
                r.IsIssued ? "Issued" : "Pending",
                m.MatchedOn(r.RecordNumber, ("Citation number", r.CitationNum))))
            .ToList();
    }
}
