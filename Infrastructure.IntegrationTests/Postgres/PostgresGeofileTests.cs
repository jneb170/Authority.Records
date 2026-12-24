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
using Modules.Records.Application.Locations.Queries.GetLocationAreas;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Factories;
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
            return told;
        }
    }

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
