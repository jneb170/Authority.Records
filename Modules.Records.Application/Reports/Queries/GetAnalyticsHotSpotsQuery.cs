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

    /// <summary>2 since 27 December 2026: a square is shown by its total alone, whatever kinds of record make it up.</summary>
    public const int Version = 2;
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

            var placed = new List<(double Lat, double Lng)>();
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
                placed.Add((point.Latitude, point.Longitude));
            }

            // The grid's columns are as wide as a row is tall at one latitude, to the whole degree so a small move of it does
            // not move the squares: the agency's map starting point, or, where it has not set one (the default is the middle
            // of the United States, which would size a Houston square wrongly), the middle of the location index. Never the
            // middle of the records counted: counting another kind would move it, and squares cut anew can lose records.
            var referenceLatitude =
                MarkerCoordinates.TryParse(settings.StoredValue(ConfigurationKeys.MapStartCoordinates), out var startLat, out var startLng)
                && HotSpotGrid.IsPlaceable(startLat, startLng)
                    ? Math.Round(startLat)
                    : placed.Count > 0 ? Math.Round(await MiddleLatitudeAsync(cancellationToken)) : 0;

            // A square is shown when its records, of whatever kinds, reach the minimum, so counting another kind never takes a
            // square away or lowers its number (owner, 27 December 2026). Two reads can be taken apart to find how many
            // arrests a square holds, and that tells nobody more than they may see: only records the reader may open are
            // counted, and the activity map and the lists give the same reader each of them, with its place.
            var counts = placed.CountBy(p => HotSpotGrid.CellOf(p.Lat, p.Lng, cellMeters, referenceLatitude)).ToList();
            var shown = counts
                .Where(c => c.Value >= minimum)
                .Select(c =>
                {
                    var (south, west, north, east) = HotSpotGrid.Bounds(c.Key.Row, c.Key.Column, cellMeters, referenceLatitude);
                    return new HotSpotCell(south, west, north, east, c.Value);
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

    /// <summary>The mean latitude of the locations a map can place, worked out by the database: no location is read.</summary>
    private async Task<double> MiddleLatitudeAsync(CancellationToken cancellationToken) =>
        await db.Locations.AsNoTracking()
            .Where(l => l.Latitude >= -90 && l.Latitude <= 90 && l.Longitude >= -180 && l.Longitude <= 180)
            .AverageAsync(l => l.Latitude, cancellationToken) ?? 0;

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
               $"by each record's own date, over the last {days:N0} days. A square is left out unless it holds at least {minimum:N0} records. " +
               (arrests || citations ? PoliceInitiatedCaveat + " " : "") +
               "A location entered as a default point, such as a station, can look like a hot spot.";
    }
}
