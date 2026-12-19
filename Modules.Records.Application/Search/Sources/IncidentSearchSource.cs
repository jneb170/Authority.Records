using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Search.Sources;

/// <summary>
/// Incidents by number only (roadmap 1.14, D8): the record number, and the incident, CFS and local numbers as the whole
/// token lower-cased. Through the read model's <c>WhereVisibleTo</c> (agency, restrictions, read scope, grants);
/// deleted incidents are left out for everyone, voided and archived ones kept with their status. No description is
/// searched or shown (D9). Ranked exact, prefix, contains, then newest.
/// </summary>
internal sealed class IncidentSearchSource : ISearchSource
{
    public string Kind => SearchKinds.Incident;

    public bool IsReadable(RecordAccess access) => access.CanReadIncidents && access.AgencyId != Guid.Empty;

    public async Task<IReadOnlyList<Guid>> MatchAsync(SearchContext context, int take, CancellationToken cancellationToken)
    {
        var m = ReportNumberMatch.For(context.Term);
        var (jurisdictionId, number) = (context.JurisdictionId, m.RecordNumber);
        var query = context.Db.IncidentReadModels.AsNoTracking().WhereVisibleTo(context.Access)
            .Where(r => r.JurisdictionId == jurisdictionId && !r.IsDeleted);
        query = m.RecordNumberOnly
            ? query.Where(r => r.JurisdictionId == jurisdictionId && r.RecordNumber == number)
            : query.Where(r => (r.JurisdictionId == jurisdictionId && r.RecordNumber == number)
                               || EF.Functions.Like(r.IncidentNum.ToLower(), m.Pattern, SearchText.Escape)
                               || EF.Functions.Like(r.CFSNum.ToLower(), m.Pattern, SearchText.Escape)
                               || EF.Functions.Like(r.LocalNum.ToLower(), m.Pattern, SearchText.Escape));
        return await query
            .OrderBy(r => r.RecordNumber == number
                          || r.IncidentNum.ToLower() == m.Exact || r.CFSNum.ToLower() == m.Exact || r.LocalNum.ToLower() == m.Exact ? 0
                : EF.Functions.Like(r.IncidentNum.ToLower(), m.Prefix, SearchText.Escape)
                  || EF.Functions.Like(r.CFSNum.ToLower(), m.Prefix, SearchText.Escape)
                  || EF.Functions.Like(r.LocalNum.ToLower(), m.Prefix, SearchText.Escape) ? 1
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
        var rows = await context.Db.IncidentReadModels.AsNoTracking().WhereVisibleTo(context.Access)
            .Where(r => ids.Contains(r.Id))
            .Select(r => new
            {
                r.Id, r.RecordNumber, r.IncidentNum, r.CFSNum, r.LocalNum, r.OccurredOn, r.OccurredOnOffsetMinutes,
                r.ReportedOnUtc, r.ReportedOnOffsetMinutes, r.TimeZoneId, r.Status,
            })
            .ToDictionaryAsync(r => r.Id, cancellationToken);
        var zone = AgencyTimeZone.FromConfigValue(context.Settings.Effective(ConfigurationKeys.TimeZoneId));
        // The incident's date in its own zone (#134), not the UTC one: when it occurred, else when it was reported
        // (post-MVP item 2).
        DateOnly? DateOf(DateTime? utc, short? offset, string? zoneId) => utc is { } at
            ? DateOnly.FromDateTime(RecordTimes.Incident(DateTime.SpecifyKind(at, DateTimeKind.Utc), offset, zoneId, zone).Local)
            : null;
        return ids.Where(rows.ContainsKey).Select(id => rows[id]).Select(r => new SearchResultItemDto(
                Kind,
                r.Id,
                r.RecordNumber,
                ReportNumberMatch.Title(r.IncidentNum, r.RecordNumber),
                Details(("CFS", r.CFSNum), ("Local", r.LocalNum)),
                DateOf(r.OccurredOn, r.OccurredOnOffsetMinutes, r.TimeZoneId) ?? DateOf(r.ReportedOnUtc, r.ReportedOnOffsetMinutes, r.TimeZoneId),
                r.Status,
                m.MatchedOn(r.RecordNumber, ("Incident number", r.IncidentNum), ("CFS number", r.CFSNum), ("Local number", r.LocalNum))))
            .ToList();
    }

    /// <summary>A report's other numbers that it has, as "CFS 2026-0001".</summary>
    internal static IReadOnlyList<string> Details(params (string Label, string? Number)[] numbers) =>
        numbers.Where(n => !string.IsNullOrWhiteSpace(n.Number)).Select(n => $"{n.Label} {n.Number!.Trim()}").ToList();
}
