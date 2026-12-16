using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;

namespace Modules.Records.Application.Search.Sources;

/// <summary>
/// Arrests by number only (roadmap 1.14, D8): the record number and the arrest number, through the read model's
/// <c>WhereVisibleTo</c> (agency, restrictions including Juvenile, read scope, grants). The arrestee is not shown (D9).
/// Ranked exact, prefix, contains, then newest.
/// </summary>
internal sealed class ArrestSearchSource : ISearchSource
{
    public string Kind => SearchKinds.Arrest;

    public bool IsReadable(RecordAccess access) => access.CanReadArrests && access.AgencyId != Guid.Empty;

    public async Task<IReadOnlyList<Guid>> MatchAsync(SearchContext context, int take, CancellationToken cancellationToken)
    {
        var m = ReportNumberMatch.For(context.Term);
        var (jurisdictionId, number) = (context.JurisdictionId, m.RecordNumber);
        var query = context.Db.ArrestReadModels.AsNoTracking().WhereVisibleTo(context.Access)
            .Where(r => r.JurisdictionId == jurisdictionId);
        query = m.RecordNumberOnly
            ? query.Where(r => r.JurisdictionId == jurisdictionId && r.RecordNumber == number)
            : query.Where(r => (r.JurisdictionId == jurisdictionId && r.RecordNumber == number)
                               || EF.Functions.Like(r.ArrestNum.ToLower(), m.Pattern, SearchText.Escape));
        return await query
            .OrderBy(r => r.RecordNumber == number || r.ArrestNum.ToLower() == m.Exact ? 0
                : EF.Functions.Like(r.ArrestNum.ToLower(), m.Prefix, SearchText.Escape) ? 1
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
        var rows = await context.Db.ArrestReadModels.AsNoTracking().WhereVisibleTo(context.Access)
            .Where(r => ids.Contains(r.Id))
            .Select(r => new { r.Id, r.RecordNumber, r.ArrestNum, r.ArrestedAt, r.Status })
            .ToDictionaryAsync(r => r.Id, cancellationToken);
        return ids.Where(rows.ContainsKey).Select(id => rows[id]).Select(r => new SearchResultItemDto(
                Kind,
                r.Id,
                r.RecordNumber,
                ReportNumberMatch.Title(r.ArrestNum, r.RecordNumber),
                [],
                DateOnly.FromDateTime(r.ArrestedAt),
                r.Status,
                m.MatchedOn(r.RecordNumber, ("Arrest number", r.ArrestNum))))
            .ToList();
    }
}
