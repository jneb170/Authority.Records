using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Running;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Reports.Queries;

/// <summary>A record the analytics map or its hot-spot layer places: its type, its location and the date it is placed by.</summary>
/// <param name="When">Orders the points; AtUtc is null where no time was entered (the facts' placeholder midnight, D3).</param>
internal sealed record AnalyticsMapPoint(
    string Type, Guid Id, long Number, Guid? LocationId, DateTime When, DateOnly Date, DateTime? AtUtc, bool Estimated);

/// <summary>The record types the analytics map's points reader reads.</summary>
[Flags]
internal enum AnalyticsMapTypes
{
    Incidents = 1,
    Arrests = 2,
    Citations = 4,
    All = Incidents | Arrests | Citations,
}

/// <summary>
/// The records the analytics map (roadmap 1.21, D21) and its hot-spot layer (roadmap 2.8) draw from: each reportable
/// incident, arrest and citation in the date ranges that the reader may open, read from the report facts by the lists' own
/// rule (D10), a type the reader cannot read left out and named. One reader for both, so the heat map can never count a
/// record the points would not show.
/// </summary>
internal static class AnalyticsMapPoints
{
    /// <param name="ranges">The agency days to read; the facts' own-zone dates.</param>
    /// <param name="hoursSince">For the last 24 hours: only a record with a time entered, at or after this instant. Null for none.</param>
    /// <param name="requireLocation">True to read only records with a location; false to read the rest too, to count them.</param>
    /// <param name="types">The record types to read; a type left out is neither read nor named as withheld.</param>
    public static async Task<(List<AnalyticsMapPoint> Points, List<ReportWithheld> NotIncluded)> ReadAsync(
        IApplicationDbContext db,
        RecordAccess access,
        ReportRunContext run,
        IReadOnlyList<ReportDateRange> ranges,
        DateTime? hoursSince,
        bool requireLocation,
        CancellationToken cancellationToken,
        AnalyticsMapTypes types = AnalyticsMapTypes.All)
    {
        var hours = hoursSince is not null;
        var since = hoursSince ?? default;
        var points = new List<AnalyticsMapPoint>();
        var notIncluded = new List<ReportWithheld>();
        if ((types & AnalyticsMapTypes.Incidents) != 0 && access.CanReadIncidents)
        {
            var incidents = db.IncidentFacts.AsNoTracking().WhereVisibleTo(db, access)
                .Where(FactRows.InRanges<IncidentFact>(f => f.OccurredDay, ranges));
            if (requireLocation)
                incidents = incidents.Where(f => f.LocationId != null);
            // A record with no time entered keeps a placeholder midnight instant with no hour (D3): left out of hours.
            if (hours)
                incidents = incidents.Where(f => f.OccurredHour != null && f.OccurredAtUtc != null && f.OccurredAtUtc >= since);
            foreach (var f in await FactRows.ReadAsync(incidents.Select(f => new { f.IncidentId, f.RecordNumber, f.LocationId, f.OccurredAtUtc, f.OccurredHour, f.OccurredDate, f.OccurredEstimated, f.EnteredAtUtc }), cancellationToken))
                points.Add(new(AuditSubjects.Incident, f.IncidentId, f.RecordNumber, f.LocationId, f.OccurredAtUtc ?? f.EnteredAtUtc,
                    f.OccurredDate, f.OccurredHour != null ? f.OccurredAtUtc : null, f.OccurredEstimated));
        }
        else if ((types & AnalyticsMapTypes.Incidents) != 0)
        {
            notIncluded.Add(ReportLabels.Withheld("Incidents", Permissions.IncidentRead));
        }
        if ((types & AnalyticsMapTypes.Arrests) != 0 && access.CanReadArrests)
        {
            var arrests = db.ArrestFacts.AsNoTracking().WhereArrestVisibleTo(db, access)
                .Where(FactRows.InRanges<ArrestFact>(f => f.ArrestDay, ranges));
            if (requireLocation)
                arrests = arrests.Where(f => f.LocationId != null);
            if (hours)
                arrests = arrests.Where(f => f.ArrestHour != null && f.ArrestedAtUtc != null && f.ArrestedAtUtc >= since);
            foreach (var f in await FactRows.ReadAsync(arrests.Select(f => new { f.ArrestId, f.RecordNumber, f.LocationId, f.ArrestedAtUtc, f.ArrestHour, f.ArrestDate }), cancellationToken))
                points.Add(new(AuditSubjects.Arrest, f.ArrestId, f.RecordNumber, f.LocationId, f.ArrestedAtUtc ?? Midnight(f.ArrestDate, run),
                    f.ArrestDate, f.ArrestHour != null ? f.ArrestedAtUtc : null, false));
        }
        else if ((types & AnalyticsMapTypes.Arrests) != 0)
        {
            notIncluded.Add(ReportLabels.Withheld("Arrests", Permissions.ArrestRead));
        }
        if ((types & AnalyticsMapTypes.Citations) != 0 && access.CanReadCitations)
        {
            var citations = db.CitationFacts.AsNoTracking().WhereCitationVisibleTo(db, access)
                .Where(FactRows.InRanges<CitationFact>(f => f.IssueDay, ranges));
            if (requireLocation)
                citations = citations.Where(f => f.LocationId != null);
            if (hours)
                citations = citations.Where(f => f.IssueHour != null && f.IssuedAtUtc != null && f.IssuedAtUtc >= since);
            foreach (var f in await FactRows.ReadAsync(citations.Select(f => new { f.CitationId, f.RecordNumber, f.LocationId, f.IssuedAtUtc, f.IssueHour, f.IssueDate }), cancellationToken))
                points.Add(new(AuditSubjects.Citation, f.CitationId, f.RecordNumber, f.LocationId, f.IssuedAtUtc ?? Midnight(f.IssueDate, run),
                    f.IssueDate, f.IssueHour != null ? f.IssuedAtUtc : null, false));
        }
        else if ((types & AnalyticsMapTypes.Citations) != 0)
        {
            notIncluded.Add(ReportLabels.Withheld("Citations", Permissions.CitationRead));
        }
        return (points, notIncluded);
    }

    private static DateTime Midnight(DateOnly date, ReportRunContext run) =>
        TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), run.Settings.TimeZone);
}
