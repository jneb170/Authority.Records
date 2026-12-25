using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Geofile;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Locations.Commands.SaveLocation;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Areas;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.FieldContacts;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Geofile;

/// <summary>
/// Which areas each report is in (roadmap 1.12 PR 6a, D19 to D22) through the real pipeline: from the save that creates it, by the boundaries
/// of its own day, which it keeps when they change; again when its place or day changes; for the reports there were before the layer; and by
/// other boundaries only when an administrator asks. Only who may see the report is told.
/// </summary>
public sealed class ReportAreaStampFlowTests : AreaFlowHarness
{
    private static readonly DateOnly Past = new(2025, 1, 1), Later = new(2025, 7, 1), Ahead = new(2099, 1, 1);

    // AddApplication() registers no domain factory.
    protected override void ConfigureServices(IServiceCollection services) => services.AddScoped<IncidentFactory>();

    private const string Reason = "The file had two beats the wrong way round.";

    /// <summary>Noon in Texas on a day of 2025, as the report screens send a time.</summary>
    private static DateTime Noon(int month, int day) => new(2025, month, day, 18, 0, 0, DateTimeKind.Utc);

    private async Task<Guid> ReportAsync(DateTime reportedUtc, Guid? place = null)
    {
        var record = await Send(new CreateIncidentCommand(Details(NextIncidentNumber("26-A")), reportedUtc, LocationId: place));
        await using var db = CreateDb();
        return await db.Incidents.Where(i => i.RecordNumber == record).Select(i => i.Id).SingleAsync();
    }

    private static IncidentDetails Details(string number) => new() { IncidentNum = number, LocalNum = string.Empty, Description = "Disturbance" };

    /// <summary>An arrest of 11 March, a citation of the 12th and a field contact of the 13th.</summary>
    private async Task<(Guid Arrest, Guid Citation, Guid Contact)> OthersAsync(Guid place)
    {
        var person = await CreateNameAsync("Sample", "Jordan", new DateTime(1988, 2, 2));
        var arrested = await Send(new CreateArrestCommand(person, new DateTime(2025, 3, 11, 9, 0, 0), [], LocationId: place));
        var cited = await Send(new CreateCitationCommand("Speeding", new DateTime(2025, 3, 12, 9, 0, 0), [], LocationId: place));
        var contact = await Send(new CreateFieldContactCommand(new FieldContactEntry
        {
            Kind = FieldContactKind.Consensual, ReasonId = (await Send(new GetFieldContactOptionsQuery())).Reasons[0].Id,
            ContactedAt = new DateTimeOffset(Noon(3, 13)), LocationId = place,
            Persons = [new() { Role = FieldContactPersonRole.Contacted, DescriptionAtTime = "Tall, green jacket" }],
        }));
        await using var db = CreateDb();
        return (await db.Arrests.Where(a => a.RecordNumber == arrested).Select(a => a.Id).SingleAsync(),
            await db.Citations.Where(c => c.RecordNumber == cited).Select(c => c.Id).SingleAsync(), contact.Id);
    }

    /// <summary>The save of the report's page, with what a user may change of where and when it happened.</summary>
    private async Task SaveAsync(Guid incidentId, Guid? place, DateTime? occurredUtc = null, string? description = null)
    {
        var incident = (await Send(new GetIncidentByIdQuery(incidentId)))!;
        var details = Details(incident.Details.IncidentNum);
        await Send(Versioned(new SaveIncidentPageCommand(incidentId, description is null ? details : details with { Description = description }, place, occurredUtc)));
    }

    private Task MoveAsync(Guid locationId, double? longitude) => Send(Versioned(new SaveLocationCommand(
        locationId, LocationKinds.Address, "Main St", "Plano", "100", Zip: "75074",
        Latitude: longitude is null ? null : 33.05, Longitude: longitude, CoordinateSource: longitude is null ? null : "Gps")));

    /// <summary>What is stored for a report, whoever may see it.</summary>
    private async Task<IReadOnlyList<ReportAreaStamp>> StoredAsync(Guid reportId)
    {
        await using var db = CreateDb();
        return await db.ReportAreaStamps.IgnoreQueryFilters().AsNoTracking().Where(s => s.OwnerId == reportId).OrderBy(s => s.AreaCode).ToListAsync();
    }

    /// <summary>The one area an incident's page is told, which must be the one stored.</summary>
    private async Task<(string Method, string? Code, bool Retro, Guid Version)> AreaAsync(Guid incidentId)
    {
        var told = Assert.Single((await Send(new GetIncidentByIdQuery(incidentId)))!.Areas);
        var stored = Assert.Single(await StoredAsync(incidentId));
        Assert.Equal((told.LayerId, told.VersionId, told.Method, told.Retro, told.AreaCode, told.AreaName),
            (stored.LayerId, stored.VersionId, stored.Method, stored.Retro, stored.AreaCode, stored.AreaName));
        return (told.Method, told.AreaCode, told.Retro, told.VersionId);
    }

    private async Task<string?> CodeAsync(Guid incidentId) => (await AreaAsync(incidentId)).Code;

    private static (int Layers, int Stamped, int Failed) Stamping(AreaWorkPass pass) => (pass.LayersStamped, pass.Stamped, pass.Failures.Count);

    private async Task<List<string>> AuditAsync(string action)
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.RecordType == "AreaLayer" && r.ActionType == action).OrderBy(r => r.Message).Select(r => r.Message).ToListAsync();
    }

    // ---- In the save of the report ----

    [Fact]
    public async Task Every_kind_of_report_is_given_its_area_by_the_save_that_creates_it()
    {
        var place = await PlaceAsync("100", -96.75);
        var layer = await LayerAsync();
        var version = await InForceAsync(layer, Past, Shapes(-96.8, "101", "102"));
        var incident = await ReportAsync(Noon(3, 10), place);
        var (arrest, citation, contact) = await OthersAsync(place);

        var expected = new ReportAreaDto(layer, AreaLayerKinds.Beat, "Patrol beats", version, Past, AreaAssignmentMethods.Polygon, false, "101", "Beat 101");
        Assert.Equal(expected, Assert.Single((await Send(new GetIncidentByIdQuery(incident)))!.Areas));
        Assert.Equal(expected, Assert.Single((await Send(new GetArrestByIdQuery(arrest)))!.Areas));
        Assert.Equal(expected, Assert.Single((await Send(new GetCitationByIdQuery(citation)))!.Areas));
        Assert.Equal(expected, Assert.Single((await Send(new GetFieldContactByIdQuery(contact)))!.Areas));
        await using (var db = CreateDb())
        {
            (string, Guid, DateOnly)[] days =
            [
                (RestrictableRecordTypes.Incident, incident, new(2025, 3, 10)), (RestrictableRecordTypes.Arrest, arrest, new(2025, 3, 11)),
                (RestrictableRecordTypes.Citation, citation, new(2025, 3, 12)), (RestrictableRecordTypes.FieldContact, contact, new(2025, 3, 13)),
            ];
            Assert.Equal(days, (await db.ReportAreaStamps.OrderBy(s => s.EventDate).ToListAsync()).Select(s => (s.OwnerType, s.OwnerId, s.EventDate)));
        }
        // A print or a release copy has no areas, so it does not read them.
        Assert.Empty((await Send(new GetIncidentByIdQuery(incident) { AsRecorded = true }))!.Areas);
        // The job finds nothing left to do for them.
        Assert.Equal((1, 0, 0), Stamping(await RunWorkerAsync()));
    }

    /// <summary>D19: said, and not left out, so that a report by area adds up to the agency's total.</summary>
    [Fact]
    public async Task A_report_in_no_area_says_why()
    {
        Guid noPoint = await PlaceAsync("300", null), outside = await PlaceAsync("400", -96);
        var version = await InForceAsync(await LayerAsync(), Past, Shapes(-96.8, "101"));

        Assert.Equal((AreaAssignmentMethods.NoCoordinates, null, false, version), await AreaAsync(await ReportAsync(Noon(3, 10))));
        Assert.Equal((AreaAssignmentMethods.NoCoordinates, null, false, version), await AreaAsync(await ReportAsync(Noon(3, 10), noPoint)));
        Assert.Equal((AreaAssignmentMethods.OutsideAreas, null, false, version), await AreaAsync(await ReportAsync(Noon(3, 10), outside)));
    }

    [Fact]
    public async Task A_report_keeps_the_beat_of_its_day_after_redistricting_and_one_written_late_goes_by_its_own_day()
    {
        var place = await PlaceAsync("100", -96.75);
        var layer = await LayerAsync();
        var old = await InForceAsync(layer, Past, Shapes(-96.8, "101"));
        Guid march = await ReportAsync(Noon(3, 10), place), august = await ReportAsync(Noon(8, 10), place);

        var july = await ActivatedAsync(layer, Later, Shapes(-96.8, "201"));
        // Said, and not done: the report of August goes by the new boundaries only when somebody asks for that.
        Assert.Equal(1, july.ReportsToRederive);
        await RunWorkerAsync();
        Assert.Equal((AreaAssignmentMethods.Polygon, "101", false, old), await AreaAsync(march));
        Assert.Equal((AreaAssignmentMethods.Polygon, "101", false, old), await AreaAsync(august));

        // Entered now, for a night in June and the next day.
        Assert.Equal("101", await CodeAsync(await ReportAsync(new DateTime(2025, 7, 1, 4, 59, 0, DateTimeKind.Utc), place)));
        Assert.Equal((AreaAssignmentMethods.Polygon, "201", false, july.Id), await AreaAsync(await ReportAsync(new DateTime(2025, 7, 1, 5, 0, 0, DateTimeKind.Utc), place)));
    }

    /// <summary>D21: the agency's first boundaries are the best answer there is for an older report, and it says that they are later than it.</summary>
    [Fact]
    public async Task A_report_older_than_the_first_boundaries_goes_by_them_and_says_so()
    {
        var version = await InForceAsync(await LayerAsync(), Later, Shapes(-96.8, "101"));

        Assert.Equal((AreaAssignmentMethods.Polygon, "101", true, version), await AreaAsync(await ReportAsync(Noon(3, 10), await PlaceAsync("100", -96.75))));
        // What it says of having no point is not lost to that.
        Assert.Equal((AreaAssignmentMethods.NoCoordinates, null, true, version), await AreaAsync(await ReportAsync(Noon(3, 10))));
    }

    [Fact]
    public async Task A_report_whose_place_or_day_changes_is_placed_again_and_any_other_save_leaves_it()
    {
        Guid west = await PlaceAsync("100", -96.75), east = await PlaceAsync("200", -96.65);
        var layer = await LayerAsync();
        await InForceAsync(layer, Past, Shapes(-96.8, "101", "102"));
        await InForceAsync(layer, Later, Shapes(-96.8, "201", "202"));
        var report = await ReportAsync(Noon(8, 10), west);
        Assert.Equal("201", await CodeAsync(report));
        var before = Assert.Single(await StoredAsync(report)).StampedAtUtc;

        await SaveAsync(report, west, description: "Two people argued");
        Assert.Equal(before, Assert.Single(await StoredAsync(report)).StampedAtUtc);

        await SaveAsync(report, east);
        Assert.Equal("202", await CodeAsync(report));
        await SaveAsync(report, east, occurredUtc: Noon(6, 30));
        Assert.Equal("102", await CodeAsync(report));
        await SaveAsync(report, null, occurredUtc: Noon(6, 30));
        Assert.Equal(AreaAssignmentMethods.NoCoordinates, (await AreaAsync(report)).Method);
    }

    /// <summary>The same of the other three, each change saved alone, as one of the ways of saving them may make it.</summary>
    [Fact]
    public async Task An_arrest_a_citation_and_a_contact_are_placed_again_when_their_place_or_day_changes()
    {
        Guid west = await PlaceAsync("100", -96.75), east = await PlaceAsync("200", -96.65);
        var layer = await LayerAsync();
        await InForceAsync(layer, Past, Shapes(-96.8, "101", "102"));
        await InForceAsync(layer, Later, Shapes(-96.8, "201", "202"));
        var (arrest, citation, contact) = await OthersAsync(west);
        // Eleven at night of 30 June in Texas, which is July by then in UTC, and an hour and a minute later.
        DateTime june = new(2025, 7, 1, 4, 0, 0, DateTimeKind.Utc), july = new(2025, 7, 1, 5, 1, 0, DateTimeKind.Utc);

        await CheckAsync<Arrest>(arrest, nameof(Arrest.LocationId), nameof(Arrest.ArrestedAtUtc));
        await CheckAsync<Citation>(citation, nameof(Citation.LocationId), nameof(Citation.IssuedAtUtc));
        await CheckAsync<FieldContact>(contact, nameof(FieldContact.LocationId), nameof(FieldContact.ContactedAtUtc));

        async Task CheckAsync<TReport>(Guid id, string place, string instant) where TReport : class
        {
            Assert.Equal("101", Assert.Single(await StoredAsync(id)).AreaCode);
            foreach (var (property, value, code) in new (string, object?, string?)[]
                     { (place, east, "102"), (instant, july, "202"), (instant, june, "102"), (place, null, null), (place, west, "101") })
            {
                await using var db = CreateDb();
                db.Entry((await db.Set<TReport>().FindAsync(id))!).Property(property).CurrentValue = value;
                await db.SaveChangesAsync();
                Assert.Equal((typeof(TReport).Name, property, code), (typeof(TReport).Name, property, Assert.Single(await StoredAsync(id)).AreaCode));
            }
        }
    }

    /// <summary>The report and its areas are one save: neither is there without the other.</summary>
    [Fact]
    public async Task A_report_whose_areas_cannot_be_worked_out_is_not_saved()
    {
        var place = await PlaceAsync("100", -96.75);
        await InForceAsync(await LayerAsync(), Past, Shapes(-96.8, "101"));
        await using var db = CreateDb();
        var kept = (await db.Areas.AsNoTracking().SingleAsync()).GeometryJson;
        await db.Areas.ExecuteUpdateAsync(s => s.SetProperty(a => a.GeometryJson, "{}"));

        await Assert.ThrowsAnyAsync<Exception>(() => ReportAsync(Noon(3, 10), place));
        Assert.Equal((0, 0), (await db.Incidents.CountAsync(), await db.ReportAreaStamps.CountAsync()));

        await db.Areas.ExecuteUpdateAsync(s => s.SetProperty(a => a.GeometryJson, kept));
        Assert.Equal("101", await CodeAsync(await ReportAsync(Noon(3, 10), place)));
    }

    // ---- When the location is corrected ----

    [Fact]
    public async Task A_corrected_location_moves_its_reports_by_the_boundaries_they_had_and_no_other_report()
    {
        Guid place = await PlaceAsync("100", null), elsewhere = await PlaceAsync("200", -96.75);
        var layer = await LayerAsync();
        var first = await InForceAsync(layer, Past, Shapes(-96.8, "101", "102"));
        Guid report = await ReportAsync(Noon(8, 10), place), other = await ReportAsync(Noon(8, 10), elsewhere);
        await InForceAsync(layer, Later, Shapes(-96.8, "201", "202"));
        await RunWorkerAsync();
        Assert.Equal(AreaAssignmentMethods.NoCoordinates, (await AreaAsync(report)).Method);

        await MoveAsync(place, -96.75);
        Assert.Equal((0, 1, 0), Stamping(await RunWorkerAsync()));
        Assert.Equal((AreaAssignmentMethods.Polygon, "101", false, first), await AreaAsync(report));
        await MoveAsync(place, -96.65);
        Assert.Equal((0, 1, 0), Stamping(await RunWorkerAsync()));
        Assert.Equal((AreaAssignmentMethods.Polygon, "102", false, first), await AreaAsync(report));
        Assert.Equal("101", await CodeAsync(other));
        Assert.Equal((0, 0, 0), Stamping(await RunWorkerAsync()));
        // Following a location is no re-derive: nothing is kept of what it was.
        await using var db = CreateDb();
        Assert.Equal(0, await db.ReportAreaStampHistory.IgnoreQueryFilters().CountAsync());
    }

    /// <summary>The fill of points into old locations raises no event, so nothing is queued for it: the pass after a start finds what it changed.</summary>
    /// <summary>
    /// After a start the job knows of nothing that it did, and comes to a corrected location's reports only when it goes over them all. The queue says
    /// so for as long, and an output for the public waits for it.
    /// </summary>
    [Fact]
    public async Task A_corrected_location_stays_in_the_queue_after_a_start_until_its_reports_have_moved()
    {
        await InForceAsync(await LayerAsync(), Past, Shapes(-96.8, "101", "102"));
        var place = await PlaceAsync("100", -96.75);
        var report = await ReportAsync(Noon(3, 10), place);
        await RunWorkerAsync();
        await MoveAsync(place, -96.65);
        await using var db = CreateDb();
        await db.Database.ExecuteSqlRawAsync(
            "CREATE TABLE \"Waiting\" (\"Value\" INTEGER); " +
            "CREATE TRIGGER \"Moved\" AFTER UPDATE ON \"ReportAreaStamps\" BEGIN INSERT INTO \"Waiting\" SELECT COUNT(*) FROM \"AreaWorkQueue\"; END;");

        Memory = new();
        var pass = await RunWorkerAsync();
        Assert.Equal("102", await CodeAsync(report));
        Assert.Equal([1], await db.Database.SqlQueryRaw<int>("SELECT \"Value\" FROM \"Waiting\"").ToListAsync());
        Assert.Equal((1, 0), (pass.Queued, await db.AreaWorkQueue.CountAsync()));
    }

    [Fact]
    public async Task A_point_that_an_old_location_gets_from_the_fill_reaches_its_reports_with_the_next_start()
    {
        var place = await PlaceAsync("100", null);
        await InForceAsync(await LayerAsync(), Past, Shapes(-96.8, "101"));
        var report = await ReportAsync(Noon(3, 10), place);
        await RunWorkerAsync();
        await using (var db = CreateDb())
            await db.Locations.Where(l => l.Id == place).ExecuteUpdateAsync(s => s.SetProperty(l => l.Coordinates, "33.05,-96.75"));

        var (user, agency, _) = Acting;
        ActAs(Guid.Empty, Guid.Empty);
        using (var fills = new LocationBackfillService(Provider, new Started(), NullLogger<LocationBackfillService>.Instance))
        {
            await fills.StartAsync(default);
            await fills.ExecuteTask!.WaitAsync(TimeSpan.FromMinutes(1));
        }
        ActAs(user, agency);
        Memory = new();

        Assert.Equal((1, 1, 0), Stamping(await RunWorkerAsync()));
        Assert.Equal("101", await CodeAsync(report));
    }

    private sealed class Started : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => new(canceled: true);
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }

    // ---- The reports there were ----

    [Fact]
    public async Task The_first_boundaries_give_every_report_there_was_its_area_and_the_trail_has_one_row_for_them_all()
    {
        var place = await PlaceAsync("100", -96.75);
        Guid first = await ReportAsync(Noon(3, 10), place), second = await ReportAsync(Noon(8, 10));
        var deleted = await ReportAsync(Noon(8, 11), place);
        await Send(new SoftDeleteIncidentCommand(deleted));
        await InForceAsync(await LayerAsync(), Past, Shapes(-96.8, "101"));
        Assert.Empty((await Send(new GetIncidentByIdQuery(first)))!.Areas);

        Assert.Equal((1, 3, 0), Stamping(await RunWorkerAsync()));

        Assert.Equal("101", await CodeAsync(first));
        Assert.Equal(AreaAssignmentMethods.NoCoordinates, (await AreaAsync(second)).Method);
        // One restored has its area.
        Assert.Equal("101", Assert.Single(await StoredAsync(deleted)).AreaCode);
        const string row = "The agency's reports were given their areas of layer \"Patrol beats\" for the first time.";
        Assert.Equal([row], await AuditAsync("ReportsStamped"));

        // The next pass has nothing to do, and one after a restart goes over them and says nothing more.
        Assert.Equal((0, 0, 0), Stamping(await RunWorkerAsync()));
        Memory = new();
        Assert.Equal((1, 0, 0), Stamping(await RunWorkerAsync()));
        Assert.Equal([row], await AuditAsync("ReportsStamped"));
    }

    [Fact]
    public async Task More_reports_than_one_batch_are_all_stamped()
    {
        const int count = AreaWork.BatchSize + 1;
        var place = await PlaceAsync("100", -96.75);
        // Written with no handlers, which take minutes for so many in one save.
        await using (var db = CreateDb())
        await using (var bulk = new AppDbContext(OptionsOf(db), new TestTenantProvider(JurisdictionId), new TestDomainEventDispatcher()))
        {
            var factory = new IncidentFactory();
            bulk.Incidents.AddRange(Enumerable.Range(1, count).Select(n => factory.Create(new CreateIncidentRequest
            {
                JurisdictionId = JurisdictionId, AgencyId = AgencyA, Details = Details($"26-B{n:D5}"), ReportedOnUtc = Noon(3, 10),
            })));
            await bulk.SaveChangesAsync();
            await bulk.Incidents.IgnoreQueryFilters().ExecuteUpdateAsync(s => s.SetProperty(i => i.LocationId, place));
        }
        await InForceAsync(await LayerAsync(), Past, Shapes(-96.8, "101"));

        Assert.Equal((1, count, 0), Stamping(await RunWorkerAsync()));

        await using var after = CreateDb();
        Assert.Equal(count, await after.ReportAreaStamps.CountAsync(s => s.AreaCode == "101"));
        Assert.Equal(count, await after.AreaStampRuns.Select(r => r.Reports!.Value).SingleAsync());
    }

    /// <summary>A layer prepared for next year says nothing of today's reports until its day, which begins at the agency's midnight.</summary>
    [Fact]
    public async Task A_layer_whose_first_boundaries_are_dated_ahead_begins_on_that_day()
    {
        var place = await PlaceAsync("100", -96.75);
        await InForceAsync(await LayerAsync(), Ahead, Shapes(-96.8, "101"));
        var report = await ReportAsync(Noon(3, 10), place);
        Assert.Equal((0, 0, 0), Stamping(await RunWorkerAsync(new DateTime(2099, 1, 1, 5, 59, 0, DateTimeKind.Utc))));
        Assert.Empty(await StoredAsync(report));

        Assert.Equal((1, 1, 0), Stamping(await RunWorkerAsync(new DateTime(2099, 1, 1, 6, 0, 0, DateTimeKind.Utc))));
        Assert.Equal(("101", true), (Assert.Single(await StoredAsync(report)).AreaCode, Assert.Single(await StoredAsync(report)).Retro));
    }

    /// <summary>An older program, after a rollback, saves reports with no areas, moves them with none, and carries out orders that know of none.</summary>
    [Fact]
    public async Task What_an_older_program_left_undone_is_made_good_after_the_next_start_and_nothing_else_is_touched()
    {
        Guid west = await PlaceAsync("100", -96.75), east = await PlaceAsync("200", -96.65);
        await InForceAsync(await LayerAsync(), Past, Shapes(-96.8, "101", "102"));
        Guid whole = await ReportAsync(Noon(3, 10), west), without = await ReportAsync(Noon(3, 11), west), moved = await ReportAsync(Noon(3, 12), west),
            gone = await ReportAsync(Noon(3, 13), west), deleted = await ReportAsync(Noon(3, 14), west);
        await RunWorkerAsync();
        await Send(new SoftDeleteIncidentCommand(deleted));
        var before = Assert.Single(await StoredAsync(whole)).StampedAtUtc;
        await using (var db = CreateDb())
        {
            await db.ReportAreaStamps.Where(s => s.OwnerId == without).ExecuteDeleteAsync();
            await db.Incidents.Where(i => i.Id == moved).ExecuteUpdateAsync(s => s.SetProperty(i => i.LocationId, east));
            // As if the report had been removed: the areas name one that is nowhere.
            await db.ReportAreaStamps.Where(s => s.OwnerId == gone).ExecuteUpdateAsync(s => s.SetProperty(a => a.OwnerId, Guid.NewGuid()));
        }
        Assert.Equal((0, 0, 0), Stamping(await RunWorkerAsync()));

        Memory = new();
        Assert.Equal((1, 3, 0), Stamping(await RunWorkerAsync()));

        Assert.Equal(["101", "102", "101"], new[] { await CodeAsync(without), await CodeAsync(moved), await CodeAsync(gone) });
        Assert.Equal(before, Assert.Single(await StoredAsync(whole)).StampedAtUtc);
        Assert.Equal("101", Assert.Single(await StoredAsync(deleted)).AreaCode);
        await using var after = CreateDb();
        Assert.Equal(5, await after.ReportAreaStamps.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task A_layer_that_cannot_be_read_holds_up_no_other_and_its_reports_are_stamped_when_it_can_be()
    {
        var report = await ReportAsync(Noon(3, 10), await PlaceAsync("100", -96.75));
        var broken = await LayerAsync("Broken");
        await InForceAsync(broken, Past, Shapes(-96.8, "101"));
        await InForceAsync(await LayerAsync("Whole"), Past, Shapes(-96.8, "201"));
        await using var db = CreateDb();
        var kept = (await db.Areas.AsNoTracking().SingleAsync(a => a.Code == "101")).GeometryJson;
        await db.Areas.Where(a => a.Code == "101").ExecuteUpdateAsync(s => s.SetProperty(a => a.GeometryJson, "{}"));
        var now = DateTime.UtcNow;

        var pass = await RunWorkerAsync(now);
        Assert.Equal([(broken, false), (broken, true)], pass.Failures.Select(f => (f.LayerId, f.OfReports)));
        Assert.Equal("201", Assert.Single(await StoredAsync(report)).AreaCode);
        // Said once it is done, so never for the layer that failed.
        Assert.Contains("\"Whole\"", Assert.Single(await AuditAsync("ReportsStamped")), StringComparison.Ordinal);

        await db.Areas.Where(a => a.Code == "101").ExecuteUpdateAsync(s => s.SetProperty(a => a.GeometryJson, kept));
        Assert.Equal((1, 1, 0), Stamping(await RunWorkerAsync(now + AreaWorkMemory.Retry + TimeSpan.FromMinutes(1))));
        Assert.Equal(["101", "201"], (await StoredAsync(report)).Select(s => s.AreaCode));
        Assert.Equal(2, (await AuditAsync("ReportsStamped")).Count);
    }

    // ---- A re-derive ----

    [Fact]
    public async Task A_rederive_moves_the_reports_of_its_days_and_keeps_what_each_said_before()
    {
        var place = await PlaceAsync("100", -96.75);
        var layer = await LayerAsync();
        var wrong = await InForceAsync(layer, Past, Shapes(-96.8, "102"));
        Guid march = await ReportAsync(Noon(3, 10), place), august = await ReportAsync(Noon(8, 10), place);
        await RunWorkerAsync();
        var right = await ActivatedAsync(layer, Past, Shapes(-96.8, "101"), replaces: wrong);
        Assert.Equal(2, right.ReportsToRederive);

        Assert.Equal(1, (await Send(new RederiveAreaStampsCommand(layer, new(2025, 1, 1), new(2025, 7, 31), Reason))).Reports);
        Assert.Equal("102", await CodeAsync(march));
        Assert.Equal((0, 1, 0), Stamping(await RunWorkerAsync()));

        Assert.Equal((AreaAssignmentMethods.Polygon, "101", false, right.Id), await AreaAsync(march));
        Assert.Equal((AreaAssignmentMethods.Polygon, "102", false, wrong), await AreaAsync(august));
        Assert.Equal(
            [$"The areas of layer \"Patrol beats\" are worked out again for the reports of 2025-01-01 to 2025-07-31. Reason: {Reason}"],
            await AuditAsync("ReportAreasRederived"));

        // Again, over both and by a third file: a row for each change, so the first answer is still there.
        var third = await InForceAsync(layer, Past, Shapes(-96.8, "103"), replaces: right.Id);
        Assert.Equal(2, (await Send(new RederiveAreaStampsCommand(layer, new(2025, 1, 1), new(2025, 12, 31), Reason))).Reports);
        Assert.Equal((0, 2, 0), Stamping(await RunWorkerAsync()));
        Assert.Equal((AreaAssignmentMethods.Polygon, "103", false, third), await AreaAsync(march));
        await using var db = CreateDb();
        var history = await db.ReportAreaStampHistory.AsNoTracking().OrderBy(h => h.ReplacedAtUtc).ToListAsync();
        Assert.Equal([("102", wrong), ("101", right.Id)], history.Where(h => h.OwnerId == march).Select(h => (h.AreaCode, h.VersionId)));
        Assert.Equal([("102", wrong)], history.Where(h => h.OwnerId == august).Select(h => (h.AreaCode, h.VersionId)));

        // One that finds everything as it should be changes nothing and keeps nothing.
        await Send(new RederiveAreaStampsCommand(layer, new(2025, 1, 1), new(2025, 12, 31), Reason));
        Assert.Equal((0, 0, 0), Stamping(await RunWorkerAsync()));
        Assert.Equal(3, await db.ReportAreaStampHistory.CountAsync());
        Assert.Equal([1, 2, 0], await db.AreaStampRuns.Where(r => !r.IsFirst).OrderBy(r => r.RequestedAtUtc).Select(r => r.Reports!.Value).ToListAsync());
    }

    [Fact]
    public async Task A_rederive_is_refused_while_one_waits_before_a_layer_is_in_force_in_the_demo_and_for_another_agencys_layer()
    {
        var layer = await LayerAsync();
        var request = new RederiveAreaStampsCommand(layer, new(2025, 1, 1), new(2025, 12, 31), Reason);
        await InForceAsync(layer, Ahead, Shapes(-96.8, "101"));
        Assert.Equal(RederiveAreaStampsHandler.NoneInForceCode, await RefusedAsync());

        await InForceAsync(layer, Past, Shapes(-96.8, "101"));
        ActAsDemoVisitor();
        ActWith(RolePermissions.For(RoleNames.Admin));
        Assert.Equal(RederiveAreaStampsHandler.DemoCode, await RefusedAsync());
        ActAsDemoVisitor(false);
        ActWith(null);

        await Send(request);
        Assert.Equal(RederiveAreaStampsHandler.WaitingCode, await RefusedAsync());
        // The other agency has no such layer, whatever waits for it.
        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(request));
        ActAs(UserA, AgencyA);
        await RunWorkerAsync();
        await Send(request);

        async Task<string> RefusedAsync() => (await Assert.ThrowsAsync<DomainException>(() => Send(request))).Code;
    }

    // ---- Who is told ----

    /// <summary>D20: an area says where a report happened, so it goes no further than the report.</summary>
    [Fact]
    public async Task Whoever_may_not_see_a_report_is_told_neither_its_area_nor_that_there_is_one()
    {
        var place = await PlaceAsync("100", -96.75);
        var layer = await LayerAsync();
        await InForceAsync(layer, Past, Shapes(-96.8, "101"));
        Guid open = await ReportAsync(Noon(8, 10), place), hidden = await ReportAsync(Noon(8, 10), place);
        await SealAsync(RestrictableRecordTypes.Incident, hidden);
        ActInRole(RoleNames.Admin);
        Assert.Null(await Send(new GetIncidentByIdQuery(hidden)));

        // Counted, the hidden one would say that there is one of those days, and give its area away to who tries one area after another.
        Assert.Equal(1, (await ActivatedAsync(layer, Later, Shapes(-96.8, "201"))).ReportsToRederive);
        Assert.Equal(1, (await Send(new RederiveAreaStampsCommand(layer, new(2025, 8, 1), new(2025, 8, 31), Reason))).Reports);

        // The trail names the layer and the days, and no number: of a single day it would say the same to whoever reads it.
        Assert.Equal(
            [$"The areas of layer \"Patrol beats\" are worked out again for the reports of 2025-08-01 to 2025-08-31. Reason: {Reason}"],
            await AuditAsync("ReportAreasRederived"));

        // It is gone over all the same: a report opened again later has the right area.
        await RunWorkerAsync();
        Assert.Equal(["201", "201"], new[] { Assert.Single(await StoredAsync(open)).AreaCode, Assert.Single(await StoredAsync(hidden)).AreaCode });
    }

    /// <summary>An agency may give a role its reports and not its locations: the place is kept from it then, and so is the area.</summary>
    [Fact]
    public async Task Whoever_reads_reports_and_no_locations_is_told_no_area()
    {
        await InForceAsync(await LayerAsync(), Past, Shapes(-96.8, "101"));
        var report = await ReportAsync(Noon(3, 10), await PlaceAsync("100", -96.75));
        ActWith(new HashSet<string>([Permissions.IncidentRead, Permissions.LocationRead]));
        Assert.Equal("101", await CodeAsync(report));

        ActWith(new HashSet<string>([Permissions.IncidentRead]));
        Assert.Empty((await Send(new GetIncidentByIdQuery(report)))!.Areas);
    }

    [Fact]
    public async Task Each_agencys_reports_are_in_its_own_areas_and_what_is_stored_is_filtered_by_agency_and_by_jurisdiction()
    {
        var place = await PlaceAsync("100", -96.75);
        var ours = await LayerAsync();
        var wrong = await InForceAsync(ours, Past, Shapes(-96.8, "102"));
        var mine = await ReportAsync(Noon(3, 10), place);
        ActAs(UserB, AgencyB);
        await InForceAsync(await LayerAsync(), Past, Shapes(-96.8, "B7"));
        var theirs = await ReportAsync(Noon(3, 10), place);
        Assert.Equal("B7", await CodeAsync(theirs));
        ActAs(UserA, AgencyA);
        await RunWorkerAsync();
        await InForceAsync(ours, Past, Shapes(-96.8, "101"), replaces: wrong);
        await Send(new RederiveAreaStampsCommand(ours, new(2025, 1, 1), new(2025, 12, 31), Reason));
        await RunWorkerAsync();
        Assert.Equal("101", await CodeAsync(mine));
        Assert.Equal("B7", Assert.Single(await StoredAsync(theirs)).AreaCode);

        await using var db = CreateDb();
        Assert.Equal((1, 1, 2), await HeldAsync(db));
        // Work with no user is the whole jurisdiction's, so only the other filter is left to keep another jurisdiction out.
        await using var whole = new AppDbContext(OptionsOf(db), new TestTenantProvider(JurisdictionId), new TestDomainEventDispatcher());
        Assert.Equal((2, 1, 3), await HeldAsync(whole));
        await using var elsewhere = new AppDbContext(OptionsOf(db), new TestTenantProvider(Guid.NewGuid()), new TestDomainEventDispatcher());
        Assert.Equal((0, 0, 0), await HeldAsync(elsewhere));
        ActAs(UserB, AgencyB);
        await using var other = CreateDb();
        Assert.Equal((1, 0, 1), await HeldAsync(other));

        static async Task<(int, int, int)> HeldAsync(AppDbContext db) =>
            (await db.ReportAreaStamps.CountAsync(), await db.ReportAreaStampHistory.CountAsync(), await db.AreaStampRuns.CountAsync());
    }

    private static DbContextOptions<AppDbContext> OptionsOf(AppDbContext db) =>
        new DbContextOptionsBuilder<AppDbContext>().UseSqlite(db.Database.GetDbConnection()).Options;
}
