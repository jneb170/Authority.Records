using System.Text;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Geofile;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Outputs;
using Modules.Records.Application.Reports.Queries;
using Modules.Records.Application.Reports.Running;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Areas;
using M = Modules.Records.Application.Reports.Measures.ReportMeasures;

namespace Infrastructure.IntegrationTests.Reports;

/// <summary>The standard reports by an agency's own beats and districts (roadmap 1.12 PR 6b, D24), over the fixture's records.</summary>
public sealed partial class StandardReportTests
{
    private static readonly DateOnly NewBeats = new(2026, 3, 20);

    /// <summary>
    /// "Patrol beats" with beats 2, 11 and 12 from 1 January, and from 20 March the same with 11 renamed; and which of the fixture's records is in
    /// which: I1 and the arrest A1 in 11, last year's I4 in 11 by the later boundaries, the restricted I5 alone in 12, I2 in none.
    /// </summary>
    private async Task<(Fixture Records, Guid Layer)> BeatsAsync()
    {
        var f = await FixtureAsync();
        var layer = await LayerAsync("Patrol beats", new(2026, 1, 1), ("2", "North"), ("11", "Park Blvd"), ("12", "Beat 12"));
        await InForceAsync(layer, NewBeats, ("2", "North"), ("11", "Legacy"), ("12", "Beat 12"));
        await using var db = CreateDb();
        // The arrest was made where I1 happened.
        var central = await db.IncidentFacts.Where(x => x.IncidentId == f.I1).Select(x => x.LocationId).SingleAsync();
        await db.ArrestFacts.Where(a => a.ArrestId == f.A1).ExecuteUpdateAsync(set => set.SetProperty(a => a.LocationId, central));
        db.ReportFactAreas.AddRange(
            In(f.I1, "11"), In(f.I2, null, AreaAssignmentMethods.OutsideAreas), In(f.I4, "11") with { Retro = true }, In(f.I5, "12"),
            In(f.A1, "11") with { RecordType = ReportFactRecordTypes.Arrest });
        // The background job has been over the agency's reports with it.
        db.AreaStampRuns.Add(AreaStampRun.First(await db.AreaLayers.SingleAsync(l => l.Id == layer), 5, NoonOf(NewBeats), NoonOf(NewBeats)));
        await db.SaveChangesAsync();
        return (f, layer);

        ReportFactArea In(Guid record, string? code, string method = AreaAssignmentMethods.Polygon) => new()
        {
            RecordId = record, LayerId = layer, RecordType = ReportFactRecordTypes.Incident, JurisdictionId = JurisdictionId, AgencyId = AgencyA,
            AreaCode = code, Method = method,
        };
    }

    private static DateTime NoonOf(DateOnly day) => day.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc);

    private async Task<Guid> LayerAsync(string name, DateOnly on, params (string Code, string Name)[] areas)
    {
        var layer = (await Send(new CreateAreaLayerCommand(AreaLayerKinds.Beat, name, null, false))).Id;
        await InForceAsync(layer, on, areas);
        return layer;
    }

    private async Task InForceAsync(Guid layer, DateOnly on, params (string Code, string Name)[] areas)
    {
        var shapes = string.Join(',', areas.Select((a, n) => FormattableString.Invariant(
            $"{{\"type\":\"Feature\",\"properties\":{{\"C\":\"{a.Code}\",\"N\":\"{a.Name}\"}},\"geometry\":{{\"type\":\"Polygon\",\"coordinates\":[[[{n - 98},30],[{n - 97},30],[{n - 97},31],[{n - 98},31],[{n - 98},30]]]}}}}")));
        var draft = await Send(new ImportAreaVersionCommand(layer, on, "GeoJson", "beats.geojson",
            Encoding.UTF8.GetBytes($"{{\"type\":\"FeatureCollection\",\"features\":[{shapes}]}}"), "C", "N"));
        await Send(new ActivateAreaVersionCommand(layer, draft.Version.Id));
    }

    private static ReportParameters ByBeat(Guid layer) => Spring with { Rows = ReportAreaLayer.KeyOf(layer), Columns = ReportDimensions.None };

    [Fact]
    public async Task Rows_by_beat_add_up_to_the_total_and_a_beat_whose_only_report_is_hidden_is_not_there()
    {
        var (f, layer) = await BeatsAsync();
        ActWith(Officer);
        var officer = await RunAsync(StandardReports.Offenses, ByBeat(layer));

        // The latest name of a beat, for the reports before it too; no row for beat 12, whose one report this reader may not open.
        Assert.Equal([("11", "11 (Legacy)", 2m), (ReportAreaRows.Outside, "Outside the areas", 1m), (ReportLabels.NoLocation, "No location", 1m)],
            officer.Rows.Select(r => (r.Key, r.Label, r.Cells.Single().Value!.Value)));
        Assert.Equal(4m, officer.Total!.Cells.Single().Value);
        Assert.Contains("Patrol beats: each record is in the area it happened in by the boundaries of that day, which changed on 2026-03-20.",
            officer.Metadata.Captions);
        Assert.DoesNotContain(officer.Metadata.Captions, c => c.Contains("placed by the first", StringComparison.Ordinal));
        Assert.DoesNotContain(officer.Metadata.Captions, c => c.Contains("worked out", StringComparison.Ordinal));
        var drill = await DrillAsync(StandardReports.Offenses, ByBeat(layer), M.Offenses, "11", null);
        Assert.Equal([f.I1, f.I1], drill.Items.Select(i => i.RecordId));
        Assert.Equal([f.I2], (await DrillAsync(StandardReports.Offenses, ByBeat(layer), M.Offenses, ReportAreaRows.Outside, null)).Items.Select(i => i.RecordId));

        // As columns the same, and last year's report, older than the first boundaries, is said to be placed by them.
        var columns = await RunAsync(StandardReports.Offenses,
            Spring with { Columns = ReportAreaLayer.KeyOf(layer), From = new DateOnly(2025, 3, 1) });
        Assert.Equal(["11", ReportAreaRows.Outside, ReportLabels.NoLocation, ReportTable.TotalColumn], columns.Columns.Select(c => c.Key));
        Assert.Equal([3m, 1m, 1m, 5m], columns.Total!.Cells.Select(c => c.Value));
        Assert.Contains("Patrol beats: 1 of the records counted happened before there were boundaries for that day, and is placed by the first there were.",
            columns.Metadata.Captions);

        ActWith(Supervisor);
        var holder = await RunAsync(StandardReports.Offenses, ByBeat(layer));
        Assert.Equal(["11 (Legacy)", "Beat 12", "Outside the areas", "No location"], holder.Rows.Select(r => r.Label));
        Assert.Equal(5m, holder.Total!.Cells.Single().Value);
    }

    /// <summary>The figures of the year before are most of all older than an agency's first boundaries, in the first year that it has any.</summary>
    [Theory]
    [InlineData("11", "Polygon", true)]
    [InlineData(null, "OutsideAreas", true)]
    [InlineData(null, "NoCoordinates", false)]
    public async Task A_comparison_with_the_year_before_says_which_of_its_records_are_older_than_the_boundaries(string? code, string method, bool said)
    {
        var (f, layer) = await BeatsAsync();
        await using (var db = CreateDb())
            await db.ReportFactAreas.Where(a => a.RecordId == f.I4)
                .ExecuteUpdateAsync(set => set.SetProperty(a => a.AreaCode, code).SetProperty(a => a.Method, method));
        ActWith(Officer);

        var captions = (await RunAsync(StandardReports.Offenses, ByBeat(layer) with { Comparison = ReportComparison.SamePeriodLastYear })).Metadata.Captions;
        const string older = "Patrol beats: 1 of the records counted, the comparison's among them, happened before there were boundaries for that day, " +
                             "and is placed by the first there were.";
        // One without coordinates is placed by no boundaries.
        Assert.Equal(said, captions.Contains(older));
        Assert.Equal(said, captions.Any(c => c.Contains("placed by the first", StringComparison.Ordinal)));
    }

    /// <summary>A filter counts a report without an area as none, so the figures say when there are some that the background job has not come to.</summary>
    [Fact]
    public async Task A_report_by_beat_says_when_the_beats_are_still_being_worked_out()
    {
        var (_, layer) = await BeatsAsync();
        ReportParameters[] asked = [ByBeat(layer), Spring with { Columns = ReportDimensions.None, AreaLayerId = layer, Areas = ["11"] }];

        await Send(new RederiveAreaStampsCommand(layer, new(2026, 3, 1), new(2026, 3, 31), "A beat was drawn wrong."));
        await SaidAsync("Patrol beats: the areas of some reports are being worked out again, so these figures may change.");

        await using (var db = CreateDb())
            await db.AreaStampRuns.ExecuteDeleteAsync();
        await SaidAsync("Patrol beats: the areas of the agency's reports are still being worked out, so these figures are not complete yet.");

        async Task SaidAsync(string caption)
        {
            var (user, agency, permissions) = Acting;
            ActWith(Officer);
            foreach (var parameters in asked)
                Assert.Equal([caption], (await RunAsync(StandardReports.Offenses, parameters)).Metadata.Captions
                    .Where(c => c.Contains("worked out", StringComparison.Ordinal)));
            ActAs(user, agency);
            ActWith(permissions);
        }
    }

    [Fact]
    public async Task A_filter_by_beat_finds_what_the_reader_may_open_and_says_the_same_of_a_beat_with_nothing_and_one_with_a_hidden_report()
    {
        var (f, layer) = await BeatsAsync();
        ActWith(Officer);
        ReportParameters In(params string[] codes) => Spring with { Columns = ReportDimensions.None, AreaLayerId = layer, Areas = codes };

        Assert.Equal(2m, (await RunAsync(StandardReports.Offenses, In(" 11 "))).Total!.Cells.Single().Value);
        Assert.Equal(1m, (await RunAsync(StandardReports.ArrestsByCharge, In("11"))).Total!.Cells.Single().Value);
        Assert.Equal([f.I1, f.I1], (await DrillAsync(StandardReports.Offenses, In("11"), M.Offenses, null, null)).Items.Select(i => i.RecordId));

        // Beat 2 has no report and beat 12 one this reader may not open: the two answers are alike in everything but the beat asked for.
        var empty = await RunAsync(StandardReports.Offenses, In("2"));
        var hidden = await RunAsync(StandardReports.Offenses, In("12"));
        Assert.Equal(0m, empty.Total!.Cells.Single().Value);
        Assert.Equal(empty.Total.Cells.Single(), hidden.Total!.Cells.Single());
        Assert.Equal(empty.Rows.Select(r => (r.Key, r.Cells.Single())), hidden.Rows.Select(r => (r.Key, r.Cells.Single())));
        Assert.Equal(empty.Metadata.Captions, hidden.Metadata.Captions);
        Assert.Equal(empty.Metadata.RecordsCounted, hidden.Metadata.RecordsCounted);

        ActWith(Supervisor);
        Assert.Equal(1m, (await RunAsync(StandardReports.Offenses, In("12"))).Total!.Cells.Single().Value);
    }

    [Fact]
    public async Task A_report_whose_location_the_reader_cannot_read_is_in_no_beat()
    {
        var (f, layer) = await BeatsAsync();
        await using (var db = CreateDb())
        {
            var at = await db.IncidentFacts.Where(x => x.IncidentId == f.I1).Select(x => x.LocationId).SingleAsync();
            db.Entry(await db.Locations.SingleAsync(l => l.Id == at)).Property(l => l.IsDeleted).CurrentValue = true;
            await db.SaveChangesAsync();
        }
        ActWith(Officer);

        var rows = await RunAsync(StandardReports.Offenses, ByBeat(layer));
        Assert.Equal([ReportAreaRows.Outside, ReportLabels.UnreadableLocation, ReportLabels.NoLocation], rows.Rows.Select(r => r.Key));
        Assert.Equal(4m, rows.Total!.Cells.Single().Value);
        Assert.Equal(0m, (await RunAsync(StandardReports.Offenses, Spring with { Columns = ReportDimensions.None, AreaLayerId = layer, Areas = ["11"] }))
            .Total!.Cells.Single().Value);
    }

    [Fact]
    public async Task A_layer_that_is_not_the_agencys_or_not_in_force_an_unknown_beat_and_a_reader_without_locations_are_refused()
    {
        var (_, layer) = await BeatsAsync();
        var ahead = await LayerAsync("Beats to come", new(2099, 1, 1), ("1", "One"));
        ActAs(UserB, AgencyB);
        var theirs = await LayerAsync("Beats", new(2026, 1, 1), ("77", "Theirs"));
        ActAs(UserA, AgencyA);
        ActWith(Officer);

        foreach (var other in new[] { ahead, theirs, Guid.NewGuid() })
        {
            // One answer for all three: another agency's layer is not said to be there.
            const string choose = "Choose a layer of your agency's whose boundaries are in force.";
            Assert.Equal([("Parameters.Rows", choose)], await RefusedAsync(ByBeat(other)));
            Assert.Equal([("Parameters.Columns", choose)], await RefusedAsync(Spring with { Columns = ReportAreaLayer.KeyOf(other) }));
            Assert.Equal([("Parameters.AreaLayerId", choose)], await RefusedAsync(Spring with { AreaLayerId = other, Areas = ["77"] }));
        }
        Assert.Equal([("Parameters.Areas", "Patrol beats has no area 77.")], await RefusedAsync(Spring with { AreaLayerId = layer, Areas = ["11", "77"] }));
        Assert.Contains(await RefusedAsync(Spring with { AreaLayerId = layer }), e => e.Property == "Parameters.Areas");
        // Nor is what boundaries dated ahead will call a beat, or the beat they will add, told before their day.
        ActAs(UserA, AgencyA);
        ActWith(null);
        await InForceAsync(layer, new(2099, 1, 1), ("2", "North"), ("11", "Ahead"), ("13", "New"));
        ActWith(Officer);
        Assert.Equal([("Parameters.Areas", "Patrol beats has no area 13.")], await RefusedAsync(Spring with { AreaLayerId = layer, Areas = ["13"] }));
        var toCome = await RunAsync(StandardReports.Offenses, ByBeat(layer) with { From = new(2095, 1, 1), To = new(2099, 12, 31) });
        Assert.DoesNotContain(toCome.Metadata.Captions, c => c.Contains("2099", StringComparison.Ordinal));
        Assert.Contains((await RunAsync(StandardReports.Offenses, ByBeat(layer))).Rows, r => r.Label == "11 (Legacy)");

        ActWith(Without(Officer, Permissions.LocationRead));
        foreach (var asked in new[] { ByBeat(layer), Spring with { AreaLayerId = layer, Areas = ["11"] }, ByBeat(Guid.NewGuid()) })
            Assert.Equal(Permissions.LocationRead,
                (await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => RunAsync(StandardReports.Offenses, asked))).Permission);

        async Task<IEnumerable<(string Property, string Message)>> RefusedAsync(ReportParameters parameters) =>
            (await Assert.ThrowsAsync<ValidationException>(() => RunAsync(StandardReports.Offenses, parameters))).Errors.Select(e => (e.PropertyName, e.ErrorMessage));
    }

    [Fact]
    public async Task The_catalog_offers_the_agencys_layers_in_force_to_who_reads_locations()
    {
        var (_, layer) = await BeatsAsync();
        await LayerAsync("Beats to come", new(2099, 1, 1), ("1", "One"));
        ActWith(Officer);
        var offenses = (await Send(new GetReportCatalogQuery())).Standard.Single(r => r.Key == StandardReports.Offenses);
        Assert.Equal([(layer, "Patrol beats")], offenses.AreaLayers.Select(l => (l.Id, l.Name)));
        Assert.Equal("Patrol beats", offenses.Columns.Single(c => c.Key == ReportAreaLayer.KeyOf(layer)).Label);
        Assert.DoesNotContain(offenses.Columns, c => c.Label == "Beats to come");

        ActWith(Without(Officer, Permissions.LocationRead));
        offenses = (await Send(new GetReportCatalogQuery())).Standard.Single(r => r.Key == StandardReports.Offenses);
        Assert.Empty(offenses.AreaLayers);
        Assert.DoesNotContain(offenses.Columns.Concat(offenses.Rows), c => c.Label == "Patrol beats");
    }

    [Fact]
    public async Task A_file_by_beat_names_the_layer_and_its_beats()
    {
        var (_, layer) = await BeatsAsync();
        ActWith(Supervisor);

        var csv = Lines(await Send(Export(StandardReports.Offenses, ReportFileFormat.Csv, ByBeat(layer))));
        Assert.Equal("Patrol beats,Measure,Unit,Value", csv[0]);
        Assert.Contains("11 (Legacy),Offenses,Offense,2", csv);

        var pdf = (await Send(Export(StandardReports.Offenses, ReportFileFormat.Pdf, Spring with { AreaLayerId = layer, Areas = ["11"] }))).Document!;
        Assert.Contains("Patrol beats", System.Text.Json.JsonSerializer.Serialize(pdf), StringComparison.Ordinal);
    }
}
