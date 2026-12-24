using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Queries.GetMapMarkers;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Running;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Reports.Queries;

/// <summary>
/// The analytics map's hot-spot layer (roadmap 2.8): the reportable incidents, arrests and citations the reader may open,
/// counted in the squares of a grid, the squares holding too few left out. It counts incidents; arrests and citations are
/// counted only when asked for (owner ruling, 6 December 2026: police-initiated activity shows where police were, so they
/// are opt-in, and the result carries that caveat when either is on). It counts the records of <see cref="AnalyticsMapPoints"/>
/// (the map's own rule, so a juvenile, sensitive, internal or sealed record the reader cannot open never adds to a square)
/// and shows a count, never a record: no record, identifier or coordinate of a record leaves the server, only each shown
/// square's edges and its count. The square's size, the window's length and the fewest records a square may show are the
/// agency's settings (<see cref="ConfigurationKeys.HotSpotCellMeters"/>, <see cref="ConfigurationKeys.HotSpotWindowDays"/>
/// and <see cref="ConfigurationKeys.HotSpotMinimumCount"/>). Needs <see cref="Permissions.ReportsRun"/>, then
/// <c>location.read</c>, checked in the handler. Audited as a Report: it tabulates records without showing them (D30).
/// </summary>
[RequiresPermission(Permissions.ReportsRun)]
[Audited(AuditKind.Report)]
public sealed record GetAnalyticsHotSpotsQuery(bool IncludeArrests = false, bool IncludeCitations = false) : IRequest<AnalyticsHotSpotsDto>
{
    /// <summary>The key the layer's audit rows name.</summary>
    public const string Key = "analytics-hot-spots";

    public const int Version = 1;
}

/// <summary>One shown square of the grid: its edges in degrees and the records inside it, at least the minimum.</summary>
public sealed record HotSpotCell(double South, double West, double North, double East, int Count);

/// <summary>
/// The squares and what they count. It holds no total of the records read: with the squares left out and a total, a
/// reader could subtract to find how many a square held (complementary suppression, police-analytics skill).
/// </summary>
/// <param name="CellMeters">The side of a square, in metres.</param>
/// <param name="WindowDays">The days counted, ending today.</param>
/// <param name="MinimumCount">The fewest records a shown square holds.</param>
/// <param name="CellsSuppressed">How many squares held records but fewer than the minimum, and are not in <see cref="Cells"/>.</param>
/// <param name="RecordsInCells">The records inside the shown squares.</param>
/// <param name="RecordsWithoutCoordinates">Records in the window with no place on the map (no location, or a location with no coordinates).</param>
/// <param name="IncludesArrests">Arrests are counted as well as incidents.</param>
/// <param name="IncludesCitations">Citations are counted as well as incidents.</param>
/// <param name="Unit">What one count is: "records, one each".</param>
/// <param name="DateField">Which date places a record in the window.</param>
/// <param name="HowCounted">What is counted and how to read it, as the screen states it.</param>
public sealed record AnalyticsHotSpotsDto(
    int CellMeters,
    int WindowDays,
    DateOnly From,
    DateOnly To,
    DateTime AsOfUtc,
    bool Refreshing,
    int MinimumCount,
    int CellsSuppressed,
    int RecordsInCells,
    int RecordsWithoutCoordinates,
    bool IncludesArrests,
    bool IncludesCitations,
    string Unit,
    string DateField,
    string HowCounted,
    IReadOnlyList<HotSpotCell> Cells,
    IReadOnlyList<ReportWithheld> NotIncluded) : IAuditReportSummary
{
    public AuditReportSummary GetAuditReportSummary() => new(
        GetAnalyticsHotSpotsQuery.Key, null, GetAnalyticsHotSpotsQuery.Version, ReportAudience.Internal, From, To, AsOfUtc,
        RecordsInCells, Cells.Count, CellsSuppressed);
}

public sealed class GetAnalyticsHotSpotsHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext user,
    IAgencyModules modules,
    IUserLookupService users) : IRequestHandler<GetAnalyticsHotSpotsQuery, AnalyticsHotSpotsDto>
{
    public const string UnitText = "Records, one each";

    public const string DateFieldText = "Each record's own date: when an incident occurred (else was reported, else entered), an arrest was made or a citation was issued";

    /// <summary>Shown whenever arrests or citations are counted: they are police-initiated, so they show where officers acted.</summary>
    public const string PoliceInitiatedCaveat =
        "Arrests and citations are police-initiated: they show where police were as much as where harm occurred, so read a hot spot " +
        "that counts them as where activity was recorded, not as a measure of risk.";

    public async Task<AnalyticsHotSpotsDto> Handle(GetAnalyticsHotSpotsQuery request, CancellationToken cancellationToken)
    {
        var access = db.Access;
        if (!access.CanReadLocations)
            throw ReportRefusal.Needs(modules, tenant.GetAgencyId(), Permissions.LocationRead);

        return await StandardReportRuns.Guarded(async () =>
        {
            var now = DateTime.UtcNow;
            var settings = await AgencySettings.ReadAsync(db, tenant.GetAgencyId(), cancellationToken);
            var (cellMeters, days, minimum) = HotSpotSettings.Read(settings);
            var run = await ReportRunContext.CreateAsync(db, tenant, user, modules, users,
                new ReportParameters { Relative = ReportRelativePeriod.Last7Days }, now, cancellationToken);
            var today = run.Period.Today;
            var range = new ReportDateRange(today.AddDays(1 - days), today);
            var types = AnalyticsMapTypes.Incidents
                | (request.IncludeArrests ? AnalyticsMapTypes.Arrests : 0)
                | (request.IncludeCitations ? AnalyticsMapTypes.Citations : 0);
            // What is counted: a kind asked for that the reader cannot read is named in NotIncluded and not counted.
            var arrests = request.IncludeArrests && access.CanReadArrests;
            var citations = request.IncludeCitations && access.CanReadCitations;
            List<AnalyticsMapPoint> points;
            List<ReportWithheld> notIncluded;
            try
            {
                (points, notIncluded) = await AnalyticsMapPoints.ReadAsync(db, access, run, [range], null, requireLocation: false, cancellationToken, types);
            }
            catch (ReportTooLargeException)
            {
                // The layer has no period or filters of its own to narrow: the window is the agency's setting.
                throw new ReportTooLargeException(
                    $"The last {days:N0} days hold more records than the heat map can count. An administrator can shorten the window " +
                    "in the agency's settings, under Maps (Hot-spot window), unless it is already at the shortest.");
            }

            // Only the coordinates of the locations of the records counted, never every location of the jurisdiction.
            var locationIds = points.Where(p => p.LocationId is not null).Select(p => p.LocationId!.Value).Distinct().ToList();
            var coordinates = locationIds.Count == 0
                ? []
                : await db.Locations.AsNoTracking()
                    .Where(l => locationIds.Contains(l.Id) && l.Latitude != null && l.Longitude != null)
                    .Select(l => new { l.Id, Latitude = l.Latitude!.Value, Longitude = l.Longitude!.Value })
                    .ToDictionaryAsync(l => l.Id, l => (l.Latitude, l.Longitude), cancellationToken);

            var placed = new List<(double Lat, double Lng, int Kind)>();
            var withoutCoordinates = 0;
            foreach (var p in points)
            {
                if (p.LocationId is not { } id
                    || !coordinates.TryGetValue(id, out var point)
                    || !HotSpotGrid.IsPlaceable(point.Latitude, point.Longitude))
                {
                    withoutCoordinates++;
                    continue;
                }
                placed.Add((point.Latitude, point.Longitude, p.Type == AuditSubjects.Incident ? 0 : p.Type == AuditSubjects.Arrest ? 1 : 2));
            }

            // The grid's columns are as wide as a row is tall at one latitude, to the whole degree so a small move of it does
            // not move the squares: the agency's map starting point, or, where it has not set one (the default is the middle
            // of the United States, which would size a Houston square wrongly), the middle of the records counted.
            var referenceLatitude =
                MarkerCoordinates.TryParse(settings.StoredValue(ConfigurationKeys.MapStartCoordinates), out var startLat, out var startLng)
                && HotSpotGrid.IsPlaceable(startLat, startLng)
                    ? Math.Round(startLat)
                    : placed.Count > 0 ? Math.Round(placed.Average(p => p.Lat)) : 0;

            // Each square's count of each kind of record: incidents, arrests, citations.
            var counts = new Dictionary<(long Row, long Column), int[]>();
            foreach (var (lat, lng, kind) in placed)
            {
                var cell = HotSpotGrid.CellOf(lat, lng, cellMeters, referenceLatitude);
                if (!counts.TryGetValue(cell, out var kinds))
                    counts[cell] = kinds = new int[3];
                kinds[kind]++;
            }

            // A square is shown when it holds the minimum, and each kind of record in it is either absent or at the minimum
            // too. The reader may ask for incidents alone or with arrests or citations, and the squares of two such reads, taken
            // apart, would give the count of a kind below the minimum: so no kind is shown, alone or in the total, under it.
            static bool Shown(int[] kinds, int minimum) => kinds.Sum() >= minimum && kinds.All(k => k == 0 || k >= minimum);
            var shown = counts
                .Where(c => Shown(c.Value, minimum))
                .Select(c =>
                {
                    var (south, west, north, east) = HotSpotGrid.Bounds(c.Key.Row, c.Key.Column, cellMeters, referenceLatitude);
                    return new HotSpotCell(south, west, north, east, c.Value.Sum());
                })
                .OrderByDescending(c => c.Count).ThenBy(c => c.South).ThenBy(c => c.West)
                .ToList();

            return new AnalyticsHotSpotsDto(
                cellMeters, days, range.From, range.To, now, run.Readiness == ReportFactsStatus.Refreshing,
                minimum, counts.Count - shown.Count, shown.Sum(c => c.Count), withoutCoordinates,
                arrests, citations,
                UnitText, DateFieldText, HowCountedText(cellMeters, days, minimum, arrests, citations), shown, notIncluded);
        });
    }

    /// <summary>What the layer counts and how to read it (police-analytics skill: say the unit, the date and the window).</summary>
    private static string HowCountedText(int cellMeters, int days, int minimum, bool arrests, bool citations)
    {
        var counted = (arrests, citations) switch
        {
            (true, true) => "reportable incidents, arrests and citations",
            (true, false) => "reportable incidents and arrests",
            (false, true) => "reportable incidents and citations",
            _ => "reportable incidents",
        };
        return $"Each square is about {cellMeters:N0} metres on a side and counts the {counted} you may open, " +
               $"by each record's own date, over the last {days:N0} days. A square is left out unless it holds at least {minimum:N0} records and each kind of record in it has at least {minimum:N0}. " +
               (arrests || citations ? PoliceInitiatedCaveat + " " : "") +
               "A location entered as a default point, such as a station, can look like a hot spot.";
    }
}
