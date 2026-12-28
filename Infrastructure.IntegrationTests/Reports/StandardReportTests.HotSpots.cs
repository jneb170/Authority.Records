using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Reports.Queries;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Reports;

/// <summary>
/// The analytics map's hot-spot layer (roadmap 2.8) through the real pipeline, over the same fixture agency: the squares
/// count only what the reader may open, a square under the agency's minimum is left out, and the window, the size and the
/// minimum are the agency's settings.
/// </summary>
public sealed partial class StandardReportTests
{
    private static DateOnly AgencyToday() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null)));

    /// <summary>Places the incidents' fact rows at <paramref name="location"/> on <paramref name="date"/>, as the facts hold a date.</summary>
    private async Task MoveIncidentsAsync(Guid location, DateOnly date, params Guid[] incidents)
    {
        await using var db = CreateDb();
        await db.IncidentFacts.Where(x => incidents.Contains(x.IncidentId)).ExecuteUpdateAsync(set => set
            .SetProperty(x => x.LocationId, (Guid?)location)
            .SetProperty(x => x.OccurredDate, date).SetProperty(x => x.OccurredYear, date.Year)
            .SetProperty(x => x.OccurredMonth, date.Month).SetProperty(x => x.OccurredDay, date.DayNumber));
    }

    private async Task SetAsync(string key, string value)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, key, value));
        await db.SaveChangesAsync();
    }

    private async Task<Guid> MappedLocationAsync(Guid incident)
    {
        await using var db = CreateDb();
        return (await db.IncidentFacts.Where(x => x.IncidentId == incident).Select(x => x.LocationId).SingleAsync())!.Value;
    }

    [Fact]
    public async Task A_restricted_record_the_reader_cannot_open_never_adds_to_a_square_and_a_small_square_is_left_out()
    {
        var f = await FixtureAsync();
        var mapped = await MappedLocationAsync(f.Today);
        var today = AgencyToday();
        // Five incidents at one place today; the fifth (I5) is juvenile-restricted.
        await MoveIncidentsAsync(mapped, today, f.I1, f.I2, f.I4, f.I5);

        // An officer may not open I5: four records, under the default minimum of five, so the square is left out whole.
        ActWith(Officer);
        var officer = await Send(new GetAnalyticsHotSpotsQuery());
        Assert.Empty(officer.Cells);
        Assert.Equal(1, officer.CellsSuppressed);
        Assert.Equal(0, officer.RecordsInCells);
        Assert.Equal(ConfigurationKeys.DefaultHotSpotMinimumCount, officer.MinimumCount);

        // A holder of restricted.juvenile counts it: five records, and the square shows.
        ActWith(Supervisor);
        var supervisor = await Send(new GetAnalyticsHotSpotsQuery());
        var cell = Assert.Single(supervisor.Cells);
        Assert.Equal(5, cell.Count);
        Assert.Equal(0, supervisor.CellsSuppressed);
        Assert.Equal(5, supervisor.RecordsInCells);
        // The square holds the place's coordinates, and no record leaves the server.
        Assert.InRange(30.27, cell.South, cell.North);
        Assert.InRange(-97.74, cell.West, cell.East);
        Assert.Equal(ConfigurationKeys.DefaultHotSpotCellMeters, supervisor.CellMeters);
        Assert.Equal(ConfigurationKeys.DefaultHotSpotWindowDays, supervisor.WindowDays);
        Assert.Equal((today.AddDays(1 - supervisor.WindowDays), today), (supervisor.From, supervisor.To));
        Assert.Contains("over the last 28 days", supervisor.HowCounted);
        Assert.Contains("unless it holds at least 5 records", supervisor.HowCounted);
        Assert.Equal(GetAnalyticsHotSpotsHandler.UnitText, supervisor.Unit);

        // The agency's minimum can be lower, never below 3: with 3 the officer's four records show.
        await SetAsync(ConfigurationKeys.HotSpotMinimumCount, "3");
        ActWith(Officer);
        Assert.Equal(4, Assert.Single((await Send(new GetAnalyticsHotSpotsQuery())).Cells).Count);
    }

    [Fact]
    public async Task A_stored_minimum_below_the_floor_is_not_used()
    {
        var f = await FixtureAsync();
        var mapped = await MappedLocationAsync(f.Today);
        await MoveIncidentsAsync(mapped, AgencyToday(), f.I1);
        // iToday and I1: two records at one place. A row edited by hand to "1" or "2" must not make a square of two show.
        await SetAsync(ConfigurationKeys.HotSpotMinimumCount, "2");
        ActWith(Officer);
        var result = await Send(new GetAnalyticsHotSpotsQuery());
        Assert.Empty(result.Cells);
        Assert.Equal(ConfigurationKeys.DefaultHotSpotMinimumCount, result.MinimumCount);
        Assert.Equal(1, result.CellsSuppressed);
    }

    [Fact]
    public async Task The_window_counts_each_records_own_date_and_a_record_with_no_coordinates_is_counted_apart()
    {
        var f = await FixtureAsync();
        var mapped = await MappedLocationAsync(f.Today);
        var today = AgencyToday();
        await SetAsync(ConfigurationKeys.HotSpotMinimumCount, "3");
        // Today's incident, and I1, I2 and I4 at the same place 10, 20 and 40 days ago.
        await MoveIncidentsAsync(mapped, today.AddDays(-10), f.I1);
        await MoveIncidentsAsync(mapped, today.AddDays(-20), f.I2);
        await MoveIncidentsAsync(mapped, today.AddDays(-40), f.I4);
        // I3 is in the window with no location.
        await using (var db = CreateDb())
        {
            await db.IncidentFacts.Where(x => x.IncidentId == f.I3).ExecuteUpdateAsync(set => set
                .SetProperty(x => x.OccurredDate, today).SetProperty(x => x.OccurredYear, today.Year)
                .SetProperty(x => x.OccurredMonth, today.Month).SetProperty(x => x.OccurredDay, today.DayNumber));
        }

        ActWith(Officer);
        // 28 days (the default): today's, 10 and 20 days ago; 40 days is outside.
        var month = await Send(new GetAnalyticsHotSpotsQuery());
        Assert.Equal(3, Assert.Single(month.Cells).Count);
        Assert.Equal(1, month.RecordsWithoutCoordinates);

        // A 7-day window holds today's only: under the minimum of 3.
        await SetAsync(ConfigurationKeys.HotSpotWindowDays, "7");
        var week = await Send(new GetAnalyticsHotSpotsQuery());
        Assert.Empty(week.Cells);
        Assert.Equal(7, week.WindowDays);

        // A 90-day window holds all four.
        await using (var db = CreateDb())
        {
            await db.AgencyConfigurations.Where(c => c.Key == ConfigurationKeys.HotSpotWindowDays).ExecuteUpdateAsync(set => set.SetProperty(c => c.Value, "90"));
        }
        Assert.Equal(4, Assert.Single((await Send(new GetAnalyticsHotSpotsQuery())).Cells).Count);
    }

    [Fact]
    public async Task A_record_type_the_reader_cannot_read_is_not_counted_and_is_named()
    {
        var f = await FixtureAsync();
        var mapped = await MappedLocationAsync(f.Today);
        var today = AgencyToday();
        await SetAsync(ConfigurationKeys.HotSpotMinimumCount, "3");
        await MoveIncidentsAsync(mapped, today, f.I1, f.I2);

        ActWith(Officer);
        Assert.Equal(3, Assert.Single((await Send(new GetAnalyticsHotSpotsQuery())).Cells).Count);

        // With no incident.read there is no incident to count, and the result says which type is left out (D11).
        ActWith(Without(Officer, Permissions.IncidentRead));
        var without = await Send(new GetAnalyticsHotSpotsQuery());
        Assert.Empty(without.Cells);
        Assert.Contains(without.NotIncluded, n => n.What == "Incidents");
    }

    [Fact]
    public async Task The_layer_needs_location_read_and_its_audit_row_says_what_ran_and_names_no_record()
    {
        var f = await FixtureAsync();
        var mapped = await MappedLocationAsync(f.Today);
        await SetAsync(ConfigurationKeys.HotSpotMinimumCount, "3");
        await MoveIncidentsAsync(mapped, AgencyToday(), f.I1, f.I2);

        ActWith(Without(Officer, Permissions.LocationRead));
        var refused = await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => Send(new GetAnalyticsHotSpotsQuery()));
        Assert.Equal(Permissions.LocationRead, refused.Permission);

        ActWith(Officer);
        var result = await Send(new GetAnalyticsHotSpotsQuery());
        var summary = result.GetAuditReportSummary();
        Assert.Equal(GetAnalyticsHotSpotsQuery.Key, summary.DefinitionKey);
        Assert.Equal(1, summary.Cells);
        Assert.Equal(3, summary.RecordsCounted);
        Assert.Equal(ReportAudience.Internal, summary.Audience);
        Assert.False(result.Refreshing);
    }

    [Fact]
    public async Task The_square_is_the_agencys_size_wide_at_its_map_starting_latitude_and_otherwise_at_the_location_indexs_middle()
    {
        var f = await FixtureAsync();
        var mapped = await MappedLocationAsync(f.Today);
        await SetAsync(ConfigurationKeys.HotSpotMinimumCount, "3");
        await MoveIncidentsAsync(mapped, AgencyToday(), f.I1, f.I2);

        // No map starting point stored: the middle of the location index (30.27, to the whole degree: 30) sizes the columns.
        ActWith(Officer);
        var unset = Assert.Single((await Send(new GetAnalyticsHotSpotsQuery())).Cells);
        Assert.Equal(250, (unset.North - unset.South) * HotSpotGrid.MetersPerDegree, 0);
        Assert.Equal(250, (unset.East - unset.West) * HotSpotGrid.MetersPerDegree * Math.Cos(30 * Math.PI / 180), 0);

        // A stored starting point sizes them at its latitude, and the agency's own size is used.
        await SetAsync(ConfigurationKeys.MapStartCoordinates, "45.5,-97.74");
        await SetAsync(ConfigurationKeys.HotSpotCellMeters, "500");
        var stored = await Send(new GetAnalyticsHotSpotsQuery());
        Assert.Equal(500, stored.CellMeters);
        var cell = Assert.Single(stored.Cells);
        Assert.Equal(500, (cell.North - cell.South) * HotSpotGrid.MetersPerDegree, 0);
        Assert.Equal(500, (cell.East - cell.West) * HotSpotGrid.MetersPerDegree * Math.Cos(46 * Math.PI / 180), 0);
    }

    /// <summary>Three arrests (5 March, 20 March, 2 April) and three citations (3 and 4 March, 5 April) of the fixture, made at <paramref name="location"/> today.</summary>
    private async Task MoveArrestsAndCitationsAsync(Guid location, DateOnly today, bool onlyOneArrest = false)
    {
        await using var db = CreateDb();
        var march5 = new DateOnly(2026, 3, 5);
        var arrestDays = onlyOneArrest ? [march5] : new[] { march5, new DateOnly(2026, 3, 20), new DateOnly(2026, 4, 2) };
        await db.ArrestFacts.Where(x => arrestDays.Contains(x.ArrestDate)).ExecuteUpdateAsync(set => set
            .SetProperty(x => x.ArrestDate, today).SetProperty(x => x.ArrestYear, today.Year).SetProperty(x => x.ArrestMonth, today.Month)
            .SetProperty(x => x.ArrestDay, today.DayNumber).SetProperty(x => x.LocationId, (Guid?)location));
        var citationDays = new[] { new DateOnly(2026, 3, 3), new DateOnly(2026, 3, 4), new DateOnly(2026, 4, 5) };
        await db.CitationFacts.Where(x => citationDays.Contains(x.IssueDate)).ExecuteUpdateAsync(set => set
            .SetProperty(x => x.IssueDate, today).SetProperty(x => x.IssueYear, today.Year).SetProperty(x => x.IssueMonth, today.Month)
            .SetProperty(x => x.IssueDay, today.DayNumber).SetProperty(x => x.LocationId, (Guid?)location));
    }

    [Fact]
    public async Task Arrests_and_citations_are_counted_only_when_asked_for_and_the_result_then_carries_the_caveat()
    {
        var f = await FixtureAsync();
        var mapped = await MappedLocationAsync(f.Today);
        var today = AgencyToday();
        await SetAsync(ConfigurationKeys.HotSpotMinimumCount, "3");
        // Three incidents, three arrests and three citations at one place today.
        await MoveIncidentsAsync(mapped, today, f.I1, f.I2);
        await MoveArrestsAndCitationsAsync(mapped, today);

        ActWith(Officer);
        // The default is incidents only, with no caveat about police-initiated activity.
        var incidents = await Send(new GetAnalyticsHotSpotsQuery());
        Assert.Equal(3, Assert.Single(incidents.Cells).Count);
        Assert.False(incidents.IncludesArrests);
        Assert.False(incidents.IncludesCitations);
        Assert.DoesNotContain("police-initiated", incidents.HowCounted);
        Assert.Contains("counts the reportable incidents you may open", incidents.HowCounted);

        var arrests = await Send(new GetAnalyticsHotSpotsQuery(IncludeArrests: true));
        Assert.Equal(6, Assert.Single(arrests.Cells).Count);
        Assert.True(arrests.IncludesArrests);
        Assert.Contains("reportable incidents and arrests", arrests.HowCounted);
        Assert.Contains("police-initiated", arrests.HowCounted);

        var citations = await Send(new GetAnalyticsHotSpotsQuery(IncludeCitations: true));
        Assert.Equal(6, Assert.Single(citations.Cells).Count);
        Assert.True(citations.IncludesCitations);
        Assert.Contains("police-initiated", citations.HowCounted);

        var both = await Send(new GetAnalyticsHotSpotsQuery(true, true));
        Assert.Equal(9, Assert.Single(both.Cells).Count);
        Assert.Contains("reportable incidents, arrests and citations", both.HowCounted);

        // A type not asked for is not named as withheld; one asked for and not readable is named, and not counted or claimed.
        ActWith(Without(Officer, Permissions.ArrestRead));
        Assert.Empty((await Send(new GetAnalyticsHotSpotsQuery())).NotIncluded);
        var withheld = await Send(new GetAnalyticsHotSpotsQuery(IncludeArrests: true));
        Assert.Contains(withheld.NotIncluded, n => n.What == "Arrests");
        Assert.False(withheld.IncludesArrests);
        Assert.DoesNotContain("police-initiated", withheld.HowCounted);
        Assert.Equal(3, Assert.Single(withheld.Cells).Count);
    }

    /// <summary>
    /// Owner, 27 December 2026: selecting arrests and citations should make the numbers increase, never decrease. A square
    /// with one arrest used to go when arrests were counted.
    /// </summary>
    [Fact]
    public async Task Counting_another_kind_only_adds_to_a_square_and_never_takes_it_away()
    {
        var f = await FixtureAsync();
        var mapped = await MappedLocationAsync(f.Today);
        var today = AgencyToday();
        await SetAsync(ConfigurationKeys.HotSpotMinimumCount, "3");
        // Three incidents, one arrest and three citations at one place today.
        await MoveIncidentsAsync(mapped, today, f.I1, f.I2);
        await MoveArrestsAndCitationsAsync(mapped, today, onlyOneArrest: true);

        ActWith(Officer);
        Assert.Equal(3, Assert.Single((await Send(new GetAnalyticsHotSpotsQuery())).Cells).Count);
        Assert.Equal(4, Assert.Single((await Send(new GetAnalyticsHotSpotsQuery(IncludeArrests: true))).Cells).Count);
        Assert.Equal(6, Assert.Single((await Send(new GetAnalyticsHotSpotsQuery(IncludeCitations: true))).Cells).Count);
        var all = await Send(new GetAnalyticsHotSpotsQuery(true, true));
        Assert.Equal(7, Assert.Single(all.Cells).Count);
        Assert.Equal(0, all.CellsSuppressed);
        // Each record in the square is one the same reader's activity map gives, so the number tells nothing more.
        var map = await Send(new GetAnalyticsMapQuery(AnalyticsMapWindow.Last28Days));
        Assert.Equal(7, map.Markers.Count(m => m.Lat >= all.Cells[0].South && m.Lat < all.Cells[0].North && m.Lng >= all.Cells[0].West && m.Lng < all.Cells[0].East));
    }

    /// <summary>
    /// With no map starting point stored, the squares were sized at the middle of the records counted: arrests farther north
    /// moved it past half a degree and every square was cut anew.
    /// </summary>
    [Fact]
    public async Task Counting_another_kind_leaves_the_squares_where_they_were_with_no_map_starting_point_stored()
    {
        var f = await FixtureAsync();
        var mapped = await MappedLocationAsync(f.Today);
        var today = AgencyToday();
        await SetAsync(ConfigurationKeys.HotSpotMinimumCount, "3");
        var north = await CreateLocationAsync("Northline", "Austin");
        await using (var db = CreateDb())
        {
            await db.Locations.Where(l => l.Id == mapped).ExecuteUpdateAsync(s => s.SetProperty(l => l.Latitude, 30.45));
            await db.Locations.Where(l => l.Id == north).ExecuteUpdateAsync(s => s
                .SetProperty(l => l.Latitude, 30.75).SetProperty(l => l.Longitude, -97.6));
        }
        await MoveIncidentsAsync(mapped, today, f.I1, f.I2);
        await MoveArrestsAndCitationsAsync(north, today);

        ActWith(Officer);
        var incidents = Assert.Single((await Send(new GetAnalyticsHotSpotsQuery())).Cells);
        Assert.Equal(3, incidents.Count);
        var all = (await Send(new GetAnalyticsHotSpotsQuery(true, true))).Cells;
        Assert.Equal(2, all.Count);
        // The same square, to the same edges, holding as many.
        Assert.Contains(incidents, all);
    }

    [Fact]
    public async Task Another_kind_can_bring_a_square_to_the_minimum()
    {
        var f = await FixtureAsync();
        var mapped = await MappedLocationAsync(f.Today);
        var today = AgencyToday();
        await SetAsync(ConfigurationKeys.HotSpotMinimumCount, "3");
        // Two incidents and one arrest at one place today: under the minimum until the arrest is counted.
        await MoveIncidentsAsync(mapped, today, f.I1);
        await MoveArrestsAndCitationsAsync(mapped, today, onlyOneArrest: true);

        ActWith(Officer);
        var incidents = await Send(new GetAnalyticsHotSpotsQuery());
        Assert.Empty(incidents.Cells);
        Assert.Equal(1, incidents.CellsSuppressed);
        Assert.Equal(3, Assert.Single((await Send(new GetAnalyticsHotSpotsQuery(IncludeArrests: true))).Cells).Count);
    }
}
