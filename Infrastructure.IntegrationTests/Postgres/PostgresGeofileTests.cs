using System.Text;
using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Application.Geofile;
using Modules.Records.Application.Locations;
using Modules.Records.Application.Locations.DomainEventHandlers;
using Modules.Records.Application.Locations.Queries.GetLocationAreas;
using Modules.Records.Application.Locations.Queries.GetLocationsPage;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Areas;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// An agency's area layers (roadmap 1.12 PR 5a) on a real PostgreSQL built by the migrations: what a file holds is stored, read back and
/// deleted with its draft, and two changes at the same moment, the second landing between the first one's check and its write, leave one
/// layer of a name and one version in force on a date.
/// </summary>
public sealed class PostgresGeofileTests : IDisposable
{
    private static readonly DateOnly Past = new(2025, 1, 1);

    private readonly PostgresTestDatabase? _database;

    public PostgresGeofileTests()
    {
        if (!PostgresTestServer.IsConfigured)
            return;
        _database = new PostgresTestDatabase();
        try
        {
            using var app = _database.CreateAppContext();
            app.Database.Migrate();
        }
        catch
        {
            _database.Dispose();
            throw;
        }
    }

    public void Dispose() => _database?.Dispose();

    private PostgresTestDatabase Database => _database!;

    private const string Beats = """
        {"type":"FeatureCollection","features":[
          {"type":"Feature","properties":{"BEAT":"101","NAME":"Downtown"},"geometry":{"type":"Polygon","coordinates":[[[-96.7123457,33.0012346],[-96.7,33],[-96.7,33.1],[-96.8,33.1],[-96.7123457,33.0012346]]]}},
          {"type":"Feature","properties":{"BEAT":"102","NAME":null},"geometry":{"type":"Polygon","coordinates":[[[-96.7,33],[-96.6,33],[-96.6,33.1],[-96.7,33.1],[-96.7,33]]]}}]}
        """;

    [PostgresFact]
    public async Task A_files_areas_are_stored_as_they_were_read_and_go_with_their_draft()
    {
        var layer = await CreateAsync("Beats");
        var version = await ImportAsync(layer.Id, Past);
        var ranges = await RunAsync(db => new ImportAreaVersionHandler(db, Tenant, new TestCurrentUser(), Users, Clock).Handle(
            new(layer.Id, Past, AreaFileFormats.AddressRanges, "ranges.csv", Encoding.UTF8.GetBytes("StreetName,FromNumber,ToNumber,Side,Zip,AreaCode\nMain,1,99,Odd,75074,101")), default));

        var areas = await RunAsync(db => new GetAreasHandler(db, Tenant).Handle(new(layer.Id, version.Id, IncludeGeometry: true), default));
        Assert.Equal([("101", "Downtown"), ("102", "102")], areas.Select(a => (a.Code, a.Name)));
        Assert.Equal([-96.7123457, 33.0012346], areas[0].Geometry!.Coordinates[0][0][0]);
        Assert.Equal((33d, -96.8, 33.1, -96.7), (areas[0].Box!.South, areas[0].Box!.West, areas[0].Box!.North, areas[0].Box!.East));
        Assert.Equal(1, Assert.Single(await RunAsync(db => new GetAreasHandler(db, Tenant).Handle(new(layer.Id, ranges.Version.Id), default))).AddressRanges);

        foreach (var id in new[] { version.Id, ranges.Version.Id })
            await using (var db = Database.CreateAppContext())
                await new DeleteAreaVersionHandler(db, Tenant).Handle(new(layer.Id, id), default);
        await using var after = Database.CreateAppContext();
        Assert.Equal((0, 0, 0), (await after.AreaLayerVersions.IgnoreQueryFilters().CountAsync(), await after.Areas.IgnoreQueryFilters().CountAsync(), await after.AreaAddressRanges.IgnoreQueryFilters().CountAsync()));
    }

    /// <summary>Roadmap 1.12 PR 5b: the worker's pass and the page's question, on the database they run on.</summary>
    [PostgresFact]
    public async Task Locations_are_placed_and_placed_again_once_saved_and_the_page_is_told_the_same()
    {
        var layer = await CreateAsync("Beats");
        await ActivateAsync(layer.Id, (await ImportAsync(layer.Id, Past)).Id);
        var streets = await CreateAsync("Streets");
        var table = await RunAsync(db => new ImportAreaVersionHandler(db, Tenant, new TestCurrentUser(), Users, Clock).Handle(
            new(streets.Id, Past, AreaFileFormats.AddressRanges, "ranges.csv", Encoding.UTF8.GetBytes("StreetName,FromNumber,ToNumber,Side,Zip,AreaCode\nMain,1,99,Odd,75074,101")), default));
        await ActivateAsync(streets.Id, table.Version.Id);
        var made = Enumerable.Range(1, 3).Select(n => new LocationFactory().Create(
            Database.TenantId, "Main", "Plano", streetNumber: $"{n}", zip: "75074", coordinates: n == 3 ? null : "33.05, -96.65")).ToList();
        await using (var db = Database.CreateAppContext())
        {
            foreach (var location in made)
                await LocationMatchKeyBuilder.SetAsync(db, location, default);
            db.Locations.AddRange(made);
            await db.SaveChangesAsync();
        }
        var memory = new AreaWorkMemory();

        Assert.Equal((2, 0, 6), await PassAsync());
        Assert.Equal((0, 0, 0), await PassAsync());
        await using (var db = Database.CreateAppContext())
        {
            db.AreaWorkQueue.Add(new(Database.TenantId, made[0].Id, DateTime.UtcNow));
            await db.Locations.Where(l => l.Id == made[0].Id).ExecuteUpdateAsync(s => s.SetProperty(l => l.Longitude, -96.75).SetProperty(l => l.StreetNumberValue, 2));
            await db.SaveChangesAsync();
        }
        Assert.Equal((0, 1, 2), await PassAsync());

        foreach (var location in made)
            await RunAsync(async db =>
            {
                await LocationReadModelSync.SyncAsync(db, location.Id, default);
                return await db.SaveChangesAsync();
            });
        await using var after = Database.CreateAppContext();
        var stored = (await after.LocationAreaAssignments.AsNoTracking().ToListAsync()).ToLookup(a => a.LocationId);
        Assert.Equal([(layer.Id, "Polygon", "101"), (streets.Id, "OutsideAreas", null)], await ToldAsync(made[0].Id));
        Assert.Equal([(layer.Id, "Polygon", "102"), (streets.Id, "OutsideAreas", null)], await ToldAsync(made[1].Id));
        Assert.Equal([(layer.Id, "NoCoordinates", null), (streets.Id, "AddressRange", "101")], await ToldAsync(made[2].Id));

        async Task<(int, int, int)> PassAsync()
        {
            var pass = await RunAsync(db => AreaWork.RunAsync(db, Database.TenantId, DateTime.UtcNow, memory, default));
            Assert.Empty(pass.Failures);
            return (pass.LayersPlaced, pass.Queued, pass.Written);
        }

        async Task<IReadOnlyList<(Guid, string, string?)>> ToldAsync(Guid locationId)
        {
            var told = (await RunAsync(db => new GetLocationAreasHandler(db, Tenant, Clock).Handle(new(locationId), default)))!.Select(a => (a.LayerId, a.Method, a.AreaCode)).ToList();
            Assert.Equal(told.Order(), stored[locationId].Select(a => (a.LayerId, a.Method, a.AreaCode)).Order());
            // The Locations list finds it by each area it is in (D24).
            foreach (var (layerId, _, code) in told.Where(a => a.AreaCode is not null))
                Assert.Contains(locationId, (await RunAsync(db => new GetLocationsPageHandler(db, Tenant, new TestCurrentUser()).Handle(
                    new(AreaLayerId: layerId, AreaCode: code!.ToLowerInvariant()), default))).Items.Select(l => l.Id));
            return told;
        }
    }

    // ---- The areas of reports (roadmap 1.12 PR 6a) ----

    [PostgresFact]
    public async Task Reports_are_stamped_by_their_save_by_the_pass_and_by_a_rederive()
    {
        var (west, east) = (await PlaceAsync(-96.75), await PlaceAsync(-96.65));
        var before = await ReportAsync(west);
        var layer = await CreateAsync("Beats");
        var first = await ActivateAsync(layer.Id, (await ImportAsync(layer.Id, Past)).Id);
        var after = await ReportAsync(east);
        Assert.Equal("102", (await StampAsync(after))!.AreaCode);
        Assert.Null(await StampAsync(before));
        // Left behind by an order an older program carried out.
        await RunAsync(db => db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"ReportAreaStamps\" SELECT gen_random_uuid(), \"LayerId\", \"OwnerType\", \"JurisdictionId\", \"AgencyId\", \"VersionId\", \"Method\", \"Retro\", "
            + "\"AreaCode\", \"AreaName\", \"LocationId\", \"LocationVersion\", \"EventDate\", \"StampedAtUtc\" FROM \"ReportAreaStamps\""));

        var memory = new AreaWorkMemory();
        Assert.Equal((1, 1), await PassAsync());
        Assert.Equal("101", (await StampAsync(before))!.AreaCode);
        Assert.Equal(2, await RunAsync(db => db.ReportAreaStamps.CountAsync()));

        // The location is moved, and saved as the screens save it: with another content version, and a row of the queue.
        await RunAsync(async db =>
        {
            db.AreaWorkQueue.Add(new(Database.TenantId, west, DateTime.UtcNow));
            await db.Locations.Where(l => l.Id == west).ExecuteUpdateAsync(s => s.SetProperty(l => l.Longitude, -96.65).SetProperty(l => l.ContentVersion, Guid.NewGuid()));
            return await db.SaveChangesAsync();
        });
        Assert.Equal((0, 1), await PassAsync());
        Assert.Equal(("102", first.Id), ((await StampAsync(before))!.AreaCode, (await StampAsync(before))!.VersionId));

        var second = await RunAsync(async db =>
            await new ActivateAreaVersionHandler(db, Tenant, Users, Clock).Handle(new(layer.Id, (await ImportAsync(layer.Id, Past)).Id, first.Id), default));
        Assert.Equal(2, second.ReportsToRederive);
        Assert.Equal(2, (await RunAsync(db => Rederiving(db).Handle(new(layer.Id, Past, new(2099, 1, 1), "Another file."), default))).Reports);
        Assert.Equal((0, 2), await PassAsync());
        Assert.Equal(second.Id, (await StampAsync(before))!.VersionId);
        Assert.Equal([first.Id, first.Id], await RunAsync(db => db.ReportAreaStampHistory.Select(h => h.VersionId).ToListAsync()));

        async Task<(int, int)> PassAsync()
        {
            var pass = await RunAsync(db => AreaWork.RunAsync(db, Database.TenantId, DateTime.UtcNow, memory, default));
            Assert.Empty(pass.Failures);
            return (pass.LayersStamped, pass.Stamped);
        }
    }

    /// <summary>The job read the report before it was moved and writes after: the save waits for it, and so has the last word.</summary>
    [PostgresFact]
    public async Task A_report_moved_while_the_job_stamps_it_ends_where_it_was_moved_to()
    {
        var (west, east) = (await PlaceAsync(-96.75), await PlaceAsync(-96.65));
        var report = await ReportAsync(west);
        var layer = await CreateAsync("Beats");
        await ActivateAsync(layer.Id, (await ImportAsync(layer.Id, Past)).Id);
        Task? moved = null;

        await using var job = Database.CreateAppContext();
        await job.SaveReportAreasAsync([(RestrictableRecordTypes.Incident, report)], async (held, token) =>
        {
            Assert.Equal(1, await SavedReportAreas.StageAsync(job, Database.AgencyId, held, DateTime.UtcNow, token));
            moved = Task.Run(() => MoveAsync(report, east), token);
            while (!moved.IsCompleted && await WaitingForAreasAsync() == 0)
                await Task.Delay(20, token);
        }, new CancellationTokenSource(TimeSpan.FromMinutes(1)).Token);
        await moved!;

        Assert.Equal("102", (await StampAsync(report))!.AreaCode);
    }

    /// <summary>
    /// A pass over many reports goes on for minutes. A report it comes to after boundaries were replaced goes by those that replaced them: it
    /// would else keep the wrong ones for good, and the count told to whoever put them in force would not have it.
    /// </summary>
    [PostgresFact]
    public async Task Boundaries_replaced_while_a_pass_goes_on_are_what_the_rest_of_it_goes_by()
    {
        var report = await ReportAsync(await PlaceAsync(-96.75));
        var layer = await CreateAsync("Beats");
        var first = await ActivateAsync(layer.Id, (await ImportAsync(layer.Id, Past)).Id);
        Task<AreaWorkPass>? pass = null;
        Guid second = default;

        await using var holder = Database.CreateAppContext();
        await holder.SaveReportAreasAsync([(RestrictableRecordTypes.Incident, report)], async (_, token) =>
        {
            pass = Task.Run(() => RunAsync(db => AreaWork.RunAsync(db, Database.TenantId, DateTime.UtcNow, new AreaWorkMemory(), token)), token);
            while (!pass.IsCompleted && await WaitingForAreasAsync() == 0)
                await Task.Delay(20, token);
            var draft = await ImportAsync(layer.Id, Past);
            var replaced = await RunAsync(db => new ActivateAreaVersionHandler(db, Tenant, Users, Clock).Handle(new(layer.Id, draft.Id, first.Id), token));
            Assert.Equal(0, replaced.ReportsToRederive);
            second = replaced.Id;
        }, new CancellationTokenSource(TimeSpan.FromMinutes(1)).Token);

        Assert.Empty((await pass!).Failures);
        Assert.Equal(second, (await StampAsync(report))!.VersionId);
    }

    /// <summary>A report that an order is removing is left alone, and one being stamped is not removed under the job; a save of it need not wait.</summary>
    [PostgresFact]
    public async Task The_job_stamps_no_report_that_is_being_removed_and_keeps_nobody_from_saving_one()
    {
        var report = await ReportAsync(await PlaceAsync(-96.75));
        (string, Guid)[] asked = [(RestrictableRecordTypes.Incident, report)];
        await using var job = Database.CreateAppContext();
        await using (var order = Database.CreateAppContext())
        {
            await using var removal = await order.Database.BeginTransactionAsync();
            await order.Incidents.Where(i => i.Id == report).ExecuteDeleteAsync();
            await job.SaveReportAreasAsync(asked, (held, _) =>
            {
                Assert.Empty(held);
                return Task.CompletedTask;
            }, default);
            await removal.RollbackAsync();
        }

        await job.SaveReportAreasAsync(asked, async (held, _) =>
        {
            Assert.Equal(asked, held);
            Assert.Equal((0, 1), (await FreeForAsync("UPDATE"), await FreeForAsync("NO KEY UPDATE")));
        }, default);
        Assert.Equal(1, await FreeForAsync("UPDATE"));

        async Task<int> FreeForAsync(string strength) => (await RunAsync(db => db.Database.SqlQueryRaw<Guid>(
            $"SELECT \"Id\" AS \"Value\" FROM \"Incidents\" FOR {strength} SKIP LOCKED").ToListAsync())).Count;
    }

    /// <summary>Each kind by its own table: the tests on SQLite hold no row.</summary>
    [PostgresFact]
    public async Task The_job_can_hold_every_kind_of_report_and_holds_none_that_is_not_there()
    {
        var place = await PlaceAsync(-96.75);
        (string Type, Guid Id)[] there =
        [
            (RestrictableRecordTypes.Incident, await ReportAsync(place)),
            .. await RunAsync(async db =>
            {
                var arrest = new ArrestFactory().Create(Database.TenantId, Database.AgencyId, null, new DateTime(2025, 3, 11, 9, 0, 0), "AR-1");
                var citation = new Citation(Database.TenantId, Database.AgencyId, "Speeding", new DateTime(2025, 3, 12), "CT-1");
                var contact = TestFieldContacts.New(
                    Database.TenantId, Database.AgencyId, place, Guid.NewGuid(), new DateTime(2025, 3, 13, 18, 0, 0), TestFieldContacts.Unidentified(30, 40));
                db.AddRange(arrest, citation, contact);
                await db.SaveChangesAsync();
                return new[]
                {
                    (RestrictableRecordTypes.Arrest, arrest.Id), (RestrictableRecordTypes.Citation, citation.Id), (RestrictableRecordTypes.FieldContact, contact.Id),
                };
            }),
        ];
        Assert.Equal(RestrictableRecordTypes.All.Order(), there.Select(r => r.Type).Order());
        await using var job = Database.CreateAppContext();
        // Beside each that is there, one of its kind that is not.
        (string, Guid)[] asked = [.. there, .. RestrictableRecordTypes.All.Select(type => (type, Guid.NewGuid()))];
        var ran = false;
        await job.SaveReportAreasAsync(asked, (held, _) =>
        {
            Assert.Equal(there.Order(), held.Order());
            ran = true;
            return Task.CompletedTask;
        }, default);
        Assert.True(ran);
    }

    /// <summary>An order that seals a report, or is refused in the end, held it and let it go again: what was asked for is not done without it.</summary>
    [PostgresFact]
    public async Task What_leaves_out_a_report_that_an_order_holds_is_not_done_until_it_has_come_back_to_it()
    {
        var (west, east) = (await PlaceAsync(-96.75), await PlaceAsync(-96.65));
        var report = await ReportAsync(west);
        var layer = await CreateAsync("Beats");
        var first = await ActivateAsync(layer.Id, (await ImportAsync(layer.Id, Past)).Id);
        var memory = new AreaWorkMemory();

        // The first pass.
        Assert.Equal((0, 0), await HeldPassAsync());
        Assert.Null(await StampAsync(report));
        Assert.Equal(0, await RunAsync(db => db.AreaStampRuns.CountAsync()));
        Assert.Equal((1, 1), await PassAsync());

        // Its location is corrected.
        await RunAsync(async db =>
        {
            db.AreaWorkQueue.Add(new(Database.TenantId, west, DateTime.UtcNow));
            await db.Locations.Where(l => l.Id == west).ExecuteUpdateAsync(s => s.SetProperty(l => l.Longitude, -96.65).SetProperty(l => l.ContentVersion, Guid.NewGuid()));
            return await db.SaveChangesAsync();
        });
        Assert.Equal((0, 0), await HeldPassAsync());
        Assert.Equal((1, 1), await PassAsync());
        Assert.Equal(("102", first.Id), ((await StampAsync(report))!.AreaCode, (await StampAsync(report))!.VersionId));

        // A re-derive, of another report too.
        await ReportAsync(east);
        var second = await RunAsync(async db =>
            await new ActivateAreaVersionHandler(db, Tenant, Users, Clock).Handle(new(layer.Id, (await ImportAsync(layer.Id, Past)).Id, first.Id), default));
        await RunAsync(db => Rederiving(db).Handle(new(layer.Id, Past, new(2099, 1, 1), "Another file."), default));
        Assert.Equal((0, 1), await HeldPassAsync());
        Assert.Equal((0, 1), await PassAsync());
        Assert.Equal(second.Id, (await StampAsync(report))!.VersionId);
        Assert.Equal([2], await RunAsync(db => db.AreaStampRuns.Where(r => !r.IsFirst && r.CompletedAtUtc != null).Select(r => r.Reports!.Value).ToListAsync()));

        async Task<(int, int)> HeldPassAsync()
        {
            await using var order = Database.CreateAppContext();
            await using var held = await order.Database.BeginTransactionAsync();
            await order.Database.ExecuteSqlRawAsync("SELECT \"Id\" FROM \"Incidents\" WHERE \"Id\" = {0} FOR UPDATE", report);
            return await PassAsync();
        }

        async Task<(int, int)> PassAsync()
        {
            var pass = await RunAsync(db => AreaWork.RunAsync(db, Database.TenantId, DateTime.UtcNow, memory, default));
            Assert.Empty(pass.Failures);
            return (pass.LayersStamped, pass.Stamped);
        }
    }

    [PostgresFact]
    public async Task Two_rederives_of_one_layer_asked_for_at_once_leave_the_first_and_tell_the_second()
    {
        var layer = await CreateAsync("Beats");
        await ActivateAsync(layer.Id, (await ImportAsync(layer.Id, Past)).Id);
        RederiveAreaStampsCommand Request(int days) => new(layer.Id, Past, Past.AddDays(days), "Two beats were swapped.");

        var refused = await Assert.ThrowsAsync<DomainException>(() => RaceAsync(
            db => Rederiving(db).Handle(Request(2), default), () => RunAsync(db => Rederiving(db).Handle(Request(1), default))));

        Assert.Equal(RederiveAreaStampsHandler.WaitingCode, refused.Code);
        Assert.Equal([Past.AddDays(1)], await RunAsync(db => db.AreaStampRuns.Select(r => r.ToDate!.Value).ToListAsync()));
    }

    private RederiveAreaStampsHandler Rederiving(AppDbContext db) => new(db, Tenant, new TestCurrentUser(), Clock);

    private Task<ReportAreaStamp?> StampAsync(Guid report) => RunAsync(db => db.ReportAreaStamps.AsNoTracking().SingleOrDefaultAsync(s => s.OwnerId == report));

    private Task<int> WaitingForAreasAsync() => RunAsync(db => db.Database.SqlQueryRaw<int>(
        "SELECT count(*)::int AS \"Value\" FROM pg_locks WHERE locktype = 'advisory' AND NOT granted AND database = (SELECT oid FROM pg_database WHERE datname = current_database())").SingleAsync());

    private Task<Guid> PlaceAsync(double longitude) => RunAsync(async db =>
    {
        var location = new LocationFactory().Create(
            Database.TenantId, "Main", "Plano", streetNumber: "100", zip: "75074", coordinates: FormattableString.Invariant($"33.05, {longitude}"));
        db.Locations.Add(location);
        await db.SaveChangesAsync();
        return location.Id;
    });

    private Task<Guid> ReportAsync(Guid place) => RunAsync(async db =>
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Database.TenantId, AgencyId = Database.AgencyId, ReportedOnUtc = new DateTime(2025, 3, 10, 18, 0, 0, DateTimeKind.Utc),
            Details = new IncidentDetails { IncidentNum = $"26-{++_reports:D4}", LocalNum = "", Description = "Disturbance" },
        });
        db.Entry(incident).Property(i => i.LocationId).CurrentValue = place;
        db.Incidents.Add(incident);
        await db.SaveChangesAsync();
        return incident.Id;
    });

    private int _reports;

    private Task<int> MoveAsync(Guid report, Guid place) => RunAsync(async db =>
    {
        db.Entry(await db.Incidents.SingleAsync(i => i.Id == report)).Property(i => i.LocationId).CurrentValue = place;
        return await db.SaveChangesAsync();
    });

    [PostgresFact]
    public async Task Two_layers_of_one_name_at_once_leave_the_first_and_tell_the_second()
    {
        var refused = await Assert.ThrowsAsync<DomainException>(() => RaceAsync(
            db => new CreateAreaLayerHandler(db, Tenant, Clock).Handle(new(AreaLayerKinds.Beat, "patrol  BEATS", null, false), default),
            () => CreateAsync("Patrol beats")));

        Assert.Equal("area-layer.name-taken", refused.Code);
        await using var after = Database.CreateAppContext();
        Assert.Equal("Patrol beats", (await after.AreaLayers.SingleAsync()).Name);
    }

    [PostgresFact]
    public async Task Two_versions_of_one_date_put_in_force_at_once_leave_the_first_and_refuse_the_second()
    {
        var layer = await CreateAsync("Beats");
        var (one, other) = (await ImportAsync(layer.Id, Past), await ImportAsync(layer.Id, Past));

        await Assert.ThrowsAsync<RecordVersionConflictException>(() => RaceAsync(
            db => new ActivateAreaVersionHandler(db, Tenant, Users, Clock).Handle(new(layer.Id, one.Id), default),
            () => ActivateAsync(layer.Id, other.Id)));

        await using var after = Database.CreateAppContext();
        Assert.Equal(other.Id, (await after.AreaLayerVersions.SingleAsync(v => v.Status != AreaVersionStatuses.Draft)).Id);
    }

    [PostgresFact]
    public async Task A_draft_put_in_force_and_deleted_at_once_is_what_the_first_made_it()
    {
        var layer = await CreateAsync("Beats");
        var draft = await ImportAsync(layer.Id, Past);

        // Put in force first: the deletion, decided while it was a draft, is refused.
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => RaceAsync(
            async db => await new DeleteAreaVersionHandler(db, Tenant).Handle(new(layer.Id, draft.Id), default),
            () => ActivateAsync(layer.Id, draft.Id)));

        await using var after = Database.CreateAppContext();
        Assert.Equal((AreaVersionStatuses.Active, 2), ((await after.AreaLayerVersions.SingleAsync()).Status, await after.Areas.CountAsync()));

        // Deleted first: it is put in force no more.
        var second = await ImportAsync(layer.Id, Past.AddDays(1));
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => RaceAsync(
            db => new ActivateAreaVersionHandler(db, Tenant, Users, Clock).Handle(new(layer.Id, second.Id), default),
            () => RunAsync(async db =>
            {
                await new DeleteAreaVersionHandler(db, Tenant).Handle(new(layer.Id, second.Id), default);
                return true;
            })));
        Assert.Equal(draft.Id, (await after.AreaLayerVersions.AsNoTracking().SingleAsync()).Id);
    }

    [PostgresFact]
    public async Task Two_layers_each_placed_within_the_other_at_once_leave_no_loop()
    {
        var (one, other) = (await CreateAsync("One"), await CreateAsync("Other"));

        await Assert.ThrowsAsync<RecordVersionConflictException>(() => RaceAsync(
            db => new UpdateAreaLayerHandler(db, Tenant, Clock).Handle(new(one.Id, one.Kind, one.Name, other.Id, false, one.Version), default),
            () => RunAsync(db => new UpdateAreaLayerHandler(db, Tenant, Clock).Handle(new(other.Id, other.Kind, other.Name, one.Id, false, other.Version), default))));

        await using var after = Database.CreateAppContext();
        Assert.Equal([(one.Id, null), (other.Id, one.Id)], (await after.AreaLayers.OrderBy(l => l.Name).ToListAsync()).Select(l => (l.Id, l.ParentLayerId)));
    }

    private Task<AreaLayerDto> CreateAsync(string name) =>
        RunAsync(db => new CreateAreaLayerHandler(db, Tenant, Clock).Handle(new(AreaLayerKinds.Beat, name, null, false), default));

    private async Task<AreaVersionDto> ImportAsync(Guid layerId, DateOnly on) =>
        (await RunAsync(db => new ImportAreaVersionHandler(db, Tenant, new TestCurrentUser(), Users, Clock).Handle(
            new(layerId, on, AreaFileFormats.GeoJson, "beats.geojson", Encoding.UTF8.GetBytes(Beats), "BEAT", "NAME"), default))).Version;

    private Task<AreaVersionDto> ActivateAsync(Guid layerId, Guid versionId) =>
        RunAsync(db => new ActivateAreaVersionHandler(db, Tenant, Users, Clock).Handle(new(layerId, versionId), default));

    private async Task<T> RunAsync<T>(Func<AppDbContext, Task<T>> act)
    {
        await using var context = Database.CreateAppContext();
        return await act(context);
    }

    /// <summary>Runs the first change with the rival's whole change landing between its read and its write.</summary>
    private async Task RaceAsync(Func<AppDbContext, Task> first, Func<Task> rival)
    {
        var interceptor = new RivalBeforeSave(rival);
        await using var context = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).AddInterceptors(interceptor).Options,
            new TestTenantProvider(Database.TenantId, Database.AgencyId), new TestDomainEventDispatcher());
        try
        {
            await first(context);
        }
        finally
        {
            Assert.True(interceptor.Ran);
        }
    }

    private MyTenant Tenant => new(Database.TenantId, Database.AgencyId);

    private static readonly TestUserNames Users = new(new Dictionary<Guid, string>());

    private AgencyWallClock Clock => new(new CentralTime(), Tenant);

    private sealed class CentralTime : IAgencyTimeZoneProvider
    {
        public TimeZoneInfo GetTimeZone(Guid agencyId) => TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
    }

    private sealed class RivalBeforeSave(Func<Task> rival) : SaveChangesInterceptor
    {
        public bool Ran { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!Ran)
            {
                Ran = true;
                await rival();
            }
            return result;
        }
    }

    private sealed class MyTenant(Guid jurisdictionId, Guid agencyId) : ITenantProvider
    {
        private static readonly Guid Me = Guid.NewGuid();

        public Guid GetJurisdictionId() => jurisdictionId;
        public Guid GetAgencyId() => agencyId;
        public Guid GetUserId() => Me;
        public void SetJurisdictionId(Guid id) { }
    }
}
