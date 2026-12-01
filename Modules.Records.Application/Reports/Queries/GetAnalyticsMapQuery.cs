using System.Text.Json.Serialization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Queries.GetMapMarkers;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Running;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Reports.Queries;

/// <summary>The analytics map's window (D21).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AnalyticsMapWindow>))]
public enum AnalyticsMapWindow
{
    /// <summary>The last 24 hours, by each record's instant; a record with no time entered is left out.</summary>
    Last24Hours,

    /// <summary>The 7 days ending today, by each record's own date.</summary>
    Last7Days,

    Last28Days,
    Last90Days,
}

/// <summary>
/// The analytics page's activity map (roadmap 1.21, D21): a point for each reportable incident, arrest and citation (D2)
/// in the window that the reader may open, read from the report facts by the lists' own rule (D10), never from the read
/// models the maintenance rebuild empties. It is internal and record-level, so it is audited as a List naming every
/// record mapped, as the classic map is. Needs <see cref="Permissions.ReportsRun"/>, then <c>location.read</c>, checked
/// in the handler. It reads the coordinates only of the locations of the records it returns. The classic home map
/// (<see cref="GetMapMarkersQuery"/>) is unchanged; the two share only the parsing of coordinates.
/// </summary>
[RequiresPermission(Permissions.ReportsRun)]
[Audited(AuditKind.List)]
public sealed record GetAnalyticsMapQuery(AnalyticsMapWindow Window = AnalyticsMapWindow.Last7Days) : IRequest<AnalyticsMapDto>;

/// <summary>The points, the window as applied, and the layers left out (a record type the reader cannot read, D11).</summary>
/// <param name="Refreshing">The figures are being refreshed (D34): changes made since the last pass may not show yet.</param>
public sealed record AnalyticsMapDto(
    AnalyticsMapWindow Window,
    DateOnly From,
    DateOnly To,
    DateTime AsOfUtc,
    bool Refreshing,
    IReadOnlyList<AnalyticsMapMarker> Markers,
    IReadOnlyList<ReportWithheld> NotIncluded) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => Markers.Select(m => m.GetAuditSubject());
}

/// <summary>
/// A point of the analytics map: a record the reader may open, at its location. Its own type rather than the classic home
/// map's <see cref="MapMarkerDto"/>, whose time cannot be null (spec Review "PR 4", item 19, and the PR 6 decision on it).
/// </summary>
/// <param name="RecordType">"Incident", "Arrest" or "Citation".</param>
/// <param name="Label">The record's number (or "#" and its record number).</param>
/// <param name="Date">The record's own date: when the incident occurred (else was entered), the arrest was made or the
/// citation issued, on the record's calendar (D3).</param>
/// <param name="AtUtc">The instant on that date, or null where no time was entered: the facts keep a placeholder midnight
/// for such a record, which is not a time it happened.</param>
/// <param name="DateEstimated">An incident whose occurrence is unknown, placed by the date it was entered (D3, NIBRS DE 3).</param>
public sealed record AnalyticsMapMarker(
    string RecordType,
    Guid RecordId,
    long RecordNumber,
    string Label,
    double Lat,
    double Lng,
    DateOnly Date,
    DateTime? AtUtc,
    bool DateEstimated) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => new(AuditSubjects.FromOwnerType(RecordType), RecordId, RecordNumber);
}

public sealed class GetAnalyticsMapQueryValidator : AbstractValidator<GetAnalyticsMapQuery>
{
    public GetAnalyticsMapQueryValidator() => RuleFor(q => q.Window).IsInEnum();
}

public sealed class GetAnalyticsMapHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext user,
    IAgencyModules modules,
    IUserLookupService users) : IRequestHandler<GetAnalyticsMapQuery, AnalyticsMapDto>
{
    public async Task<AnalyticsMapDto> Handle(GetAnalyticsMapQuery request, CancellationToken cancellationToken)
    {
        var access = db.Access;
        if (!access.CanReadLocations)
            throw ReportRefusal.Needs(modules, tenant.GetAgencyId(), Permissions.LocationRead);

        return await StandardReportRuns.Guarded(async () =>
        {
            var now = DateTime.UtcNow;
            var days = request.Window switch
            {
                AnalyticsMapWindow.Last28Days => 28,
                AnalyticsMapWindow.Last90Days => 90,
                _ => 7,
            };
            var run = await ReportRunContext.CreateAsync(db, tenant, user, modules, users,
                new ReportParameters { Relative = ReportRelativePeriod.Last7Days }, now, cancellationToken);
            var today = run.Period.Today;
            // The last 24 hours by each record's instant: its own-zone date (D3) may be a day either side of the agency's
            // calendar, so the dates read take a day of margin and the instant decides.
            var range = request.Window == AnalyticsMapWindow.Last24Hours
                ? new ReportDateRange(today.AddDays(-2), today.AddDays(1))
                : new ReportDateRange(today.AddDays(1 - days), today);
            var since = now.AddHours(-24);
            var hours = request.Window == AnalyticsMapWindow.Last24Hours;
            IReadOnlyList<ReportDateRange> ranges = [range];

            // When orders the points; AtUtc is null where no time was entered (the facts' placeholder midnight, D3).
            var points = new List<(string Type, Guid Id, long Number, Guid LocationId, DateTime When, DateOnly Date, DateTime? AtUtc, bool Estimated)>();
            var notIncluded = new List<ReportWithheld>();
            if (access.CanReadIncidents)
            {
                var incidents = db.IncidentFacts.AsNoTracking().WhereVisibleTo(db, access)
                    .Where(f => f.LocationId != null)
                    .Where(FactRows.InRanges<IncidentFact>(f => f.OccurredDay, ranges));
                // A record with no time entered keeps a placeholder midnight instant with no hour (D3): left out of hours.
                if (hours)
                    incidents = incidents.Where(f => f.OccurredHour != null && f.OccurredAtUtc != null && f.OccurredAtUtc >= since);
                foreach (var f in await FactRows.ReadAsync(incidents.Select(f => new { f.IncidentId, f.RecordNumber, f.LocationId, f.OccurredAtUtc, f.OccurredHour, f.OccurredDate, f.OccurredEstimated, f.EnteredAtUtc }), cancellationToken))
                    points.Add((AuditSubjects.Incident, f.IncidentId, f.RecordNumber, f.LocationId!.Value, f.OccurredAtUtc ?? f.EnteredAtUtc,
                        f.OccurredDate, f.OccurredHour != null ? f.OccurredAtUtc : null, f.OccurredEstimated));
            }
            else
            {
                notIncluded.Add(ReportLabels.Withheld("Incidents", Permissions.IncidentRead));
            }
            if (access.CanReadArrests)
            {
                var arrests = db.ArrestFacts.AsNoTracking().WhereArrestVisibleTo(db, access)
                    .Where(f => f.LocationId != null)
                    .Where(FactRows.InRanges<ArrestFact>(f => f.ArrestDay, ranges));
                if (hours)
                    arrests = arrests.Where(f => f.ArrestHour != null && f.ArrestedAtUtc != null && f.ArrestedAtUtc >= since);
                foreach (var f in await FactRows.ReadAsync(arrests.Select(f => new { f.ArrestId, f.RecordNumber, f.LocationId, f.ArrestedAtUtc, f.ArrestHour, f.ArrestDate }), cancellationToken))
                    points.Add((AuditSubjects.Arrest, f.ArrestId, f.RecordNumber, f.LocationId!.Value, f.ArrestedAtUtc ?? Midnight(f.ArrestDate, run),
                        f.ArrestDate, f.ArrestHour != null ? f.ArrestedAtUtc : null, false));
            }
            else
            {
                notIncluded.Add(ReportLabels.Withheld("Arrests", Permissions.ArrestRead));
            }
            if (access.CanReadCitations)
            {
                var citations = db.CitationFacts.AsNoTracking().WhereCitationVisibleTo(db, access)
                    .Where(f => f.LocationId != null)
                    .Where(FactRows.InRanges<CitationFact>(f => f.IssueDay, ranges));
                if (hours)
                    citations = citations.Where(f => f.IssueHour != null && f.IssuedAtUtc != null && f.IssuedAtUtc >= since);
                foreach (var f in await FactRows.ReadAsync(citations.Select(f => new { f.CitationId, f.RecordNumber, f.LocationId, f.IssuedAtUtc, f.IssueHour, f.IssueDate }), cancellationToken))
                    points.Add((AuditSubjects.Citation, f.CitationId, f.RecordNumber, f.LocationId!.Value, f.IssuedAtUtc ?? Midnight(f.IssueDate, run),
                        f.IssueDate, f.IssueHour != null ? f.IssuedAtUtc : null, false));
            }
            else
            {
                notIncluded.Add(ReportLabels.Withheld("Citations", Permissions.CitationRead));
            }

            // Only the coordinates of the locations of the records returned (D21), never every location of the jurisdiction.
            var locationIds = points.Select(p => p.LocationId).Distinct().ToList();
            var coordinates = locationIds.Count == 0
                ? []
                : await db.Locations.AsNoTracking()
                    .Where(l => locationIds.Contains(l.Id) && l.Coordinates != null && l.Coordinates != string.Empty)
                    .Select(l => new { l.Id, l.Coordinates })
                    .ToDictionaryAsync(l => l.Id, l => l.Coordinates, cancellationToken);
            var labels = await LabelsAsync(points.Where(p => coordinates.ContainsKey(p.LocationId)).Select(p => (p.Type, p.Id)).ToList(), cancellationToken);

            var markers = new List<AnalyticsMapMarker>();
            foreach (var p in points.OrderBy(p => p.When).ThenBy(p => p.Number))
            {
                if (!coordinates.TryGetValue(p.LocationId, out var stored) || !MarkerCoordinates.TryParse(stored, out var lat, out var lng))
                    continue;
                var label = labels.GetValueOrDefault((p.Type, p.Id)) is { Length: > 0 } number ? number : $"#{p.Number}";
                markers.Add(new AnalyticsMapMarker(p.Type, p.Id, p.Number, label, lat, lng, p.Date, p.AtUtc, p.Estimated));
            }
            // Audited as a List naming every record mapped (D21): no more than the audit row names, refused rather than cut.
            if (markers.Count > Common.Behaviors.AuditBehavior<object, object>.MaxListSubjects)
                throw new ReportTooLargeException(
                    $"This map would show {markers.Count:N0} records; the most it shows is {Common.Behaviors.AuditBehavior<object, object>.MaxListSubjects:N0}. Choose a shorter window.");
            // The window as applied: for the last 24 hours, the agency's yesterday and today, not the days read for margin.
            var shown = hours ? new ReportDateRange(today.AddDays(-1), today) : range;
            return new AnalyticsMapDto(request.Window, shown.From, shown.To, now, run.Readiness == ReportFactsStatus.Refreshing, markers, notIncluded);
        });
    }

    private static DateTime Midnight(DateOnly date, ReportRunContext run) =>
        TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), run.Settings.TimeZone);

    private async Task<Dictionary<(string, Guid), string>> LabelsAsync(IReadOnlyList<(string Type, Guid Id)> records, CancellationToken cancellationToken)
    {
        var labels = new Dictionary<(string, Guid), string>();
        var incidents = records.Where(r => r.Type == AuditSubjects.Incident).Select(r => r.Id).ToList();
        if (incidents.Count > 0)
        {
            foreach (var i in await db.Incidents.AsNoTracking().Where(i => incidents.Contains(i.Id)).Select(i => new { i.Id, i.IncidentNum }).ToListAsync(cancellationToken))
                labels[(AuditSubjects.Incident, i.Id)] = i.IncidentNum;
        }
        var arrests = records.Where(r => r.Type == AuditSubjects.Arrest).Select(r => r.Id).ToList();
        if (arrests.Count > 0)
        {
            foreach (var a in await db.Arrests.AsNoTracking().Where(a => arrests.Contains(a.Id)).Select(a => new { a.Id, a.ArrestNum }).ToListAsync(cancellationToken))
                labels[(AuditSubjects.Arrest, a.Id)] = a.ArrestNum;
        }
        var citations = records.Where(r => r.Type == AuditSubjects.Citation).Select(r => r.Id).ToList();
        if (citations.Count > 0)
        {
            foreach (var c in await db.Citations.AsNoTracking().Where(c => citations.Contains(c.Id)).Select(c => new { c.Id, c.CitationNum }).ToListAsync(cancellationToken))
                labels[(AuditSubjects.Citation, c.Id)] = c.CitationNum;
        }
        return labels;
    }
}
