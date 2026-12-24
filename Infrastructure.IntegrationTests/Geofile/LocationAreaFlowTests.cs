using System.Text;
using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Geofile;
using Modules.Records.Application.Locations.Commands.AcquireLocationLock;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Application.Locations.Commands.RestoreLocation;
using Modules.Records.Application.Locations.Commands.SaveLocation;
using Modules.Records.Application.Locations.Commands.SoftDeleteLocation;
using Modules.Records.Application.Locations.Queries.GetLocationAreas;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Areas;
using Modules.Records.Domain.Factories;
using Shared.Infrastructure.Geofile;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Geofile;

/// <summary>
/// Which areas each location is in (roadmap 1.12 PR 5b, D18) through the real pipeline: what the worker stores is what the location's page
/// is told, per agency, on a shared location that is never written; again after the location or the version in force changes.
/// </summary>
public sealed class LocationAreaFlowTests : MasterIndexHarness
{
    private static readonly DateOnly Past = new(2025, 1, 1), Later = new(2025, 7, 1), Ahead = new(2099, 1, 1);

    private AreaWorkMemory _memory = new();

    public LocationAreaFlowTests()
    {
        UserNames[UserA] = "Avery Admin";
        ActAs(UserA, AgencyA);
    }

    /// <summary>Beats side by side, a tenth of a degree wide, from <paramref name="west"/> and from latitude 33.</summary>
    private static byte[] Shapes(double west, params string[] codes) => Encoding.UTF8.GetBytes(
        "{\"type\":\"FeatureCollection\",\"features\":[" + string.Join(',', codes.Select((code, n) =>
        {
            var (w, e) = (Math.Round(west + n * 0.1, 1), Math.Round(west + n * 0.1 + 0.1, 1));
            return FormattableString.Invariant(
                $"{{\"type\":\"Feature\",\"properties\":{{\"BEAT\":\"{code}\",\"NAME\":\"Beat {code}\",\"DIST\":\"D1\"}},\"geometry\":{{\"type\":\"Polygon\",\"coordinates\":[[[{w},33],[{e},33],[{e},33.1],[{w},33.1],[{w},33]]]}}}}");
        })) + "]}");

    private const string Streets = "StreetName,StreetType,FromNumber,ToNumber,Side,City,Zip,AreaCode\n";

    private async Task<Guid> LayerAsync(string name = "Patrol beats", string kind = AreaLayerKinds.Beat) =>
        (await Send(new CreateAreaLayerCommand(kind, name, null, false))).Id;

    private async Task<Guid> InForceAsync(Guid layerId, DateOnly on, byte[] file)
    {
        var draft = await Send(new ImportAreaVersionCommand(layerId, on, "GeoJson", "beats.geojson", file, "BEAT", "NAME", "DIST"));
        return (await Send(new ActivateAreaVersionCommand(layerId, draft.Version.Id))).Id;
    }

    private async Task<Guid> InForceAsync(Guid layerId, DateOnly on, string lines)
    {
        var draft = await Send(new ImportAreaVersionCommand(layerId, on, "AddressRanges", "ranges.csv", Encoding.UTF8.GetBytes(Streets + lines)));
        return (await Send(new ActivateAreaVersionCommand(layerId, draft.Version.Id))).Id;
    }

    private async Task<Guid> PlaceAsync(string number, double? longitude, string? zip = "75074", Guid? stateId = null)
    {
        var recordNumber = await Send(new CreateLocationCommand(
            "Main St", "Plano", number, StateId: stateId, Zip: zip, Kind: LocationKinds.Address,
            Latitude: longitude is null ? null : 33.05, Longitude: longitude, CoordinateSource: longitude is null ? null : "Gps"));
        await using var db = CreateDb();
        return await db.Locations.Where(l => l.RecordNumber == recordNumber).Select(l => l.Id).SingleAsync();
    }

    /// <summary>One pass of the worker, as the host runs it: with no signed-in user.</summary>
    private async Task<AreaWorkPass> RunWorkerAsync(DateTime? nowUtc = null)
    {
        var (user, agency, _) = Acting;
        ActAs(Guid.Empty, Guid.Empty);
        try
        {
            await using var db = CreateDb();
            return await AreaWork.RunAsync(db, JurisdictionId, nowUtc ?? DateTime.UtcNow, _memory, default);
        }
        finally
        {
            ActAs(user, agency);
        }
    }

    private static (int Layers, int Queued, int Written, int Failed) Counts(AreaWorkPass pass) => (pass.LayersPlaced, pass.Queued, pass.Written, pass.Failures.Count);

    /// <summary>What is stored for a location, as the agency acted for sees it.</summary>
    private async Task<IReadOnlyList<(Guid Layer, string Method, string? Code)>> StoredAsync(Guid locationId)
    {
        await using var db = CreateDb();
        return (await db.LocationAreaAssignments.Where(a => a.LocationId == locationId).ToListAsync()).Select(a => (a.LayerId, a.Method, a.AreaCode)).ToList();
    }

    /// <summary>The one area a location's page is told, which must be the one stored.</summary>
    private async Task<(string Method, string? Code)> AreaAsync(Guid locationId)
    {
        var told = Assert.Single((await Send(new GetLocationAreasQuery(locationId)))!);
        Assert.Equal((told.LayerId, told.Method, told.AreaCode), Assert.Single(await StoredAsync(locationId)));
        return (told.Method, told.AreaCode);
    }

    [Fact]
    public async Task Every_location_is_placed_by_its_point_or_told_apart_when_it_cannot_be()
    {
        Guid west = await PlaceAsync("100", -96.75), east = await PlaceAsync("200", -96.65), none = await PlaceAsync("300", null), outside = await PlaceAsync("400", -96);
        var layer = await LayerAsync();
        var version = await InForceAsync(layer, Past, Shapes(-96.8, "101", "102"));

        Assert.Equal((1, 0, 4, 0), Counts(await RunWorkerAsync()));

        Assert.Equal((AreaAssignmentMethods.Polygon, "101"), await AreaAsync(west));
        Assert.Equal((AreaAssignmentMethods.Polygon, "102"), await AreaAsync(east));
        Assert.Equal((AreaAssignmentMethods.NoCoordinates, null), await AreaAsync(none));
        Assert.Equal((AreaAssignmentMethods.OutsideAreas, null), await AreaAsync(outside));
        Assert.Equal(
            new LocationAreaDto(layer, AreaLayerKinds.Beat, "Patrol beats", version, Past, AreaAssignmentMethods.Polygon, false, "101", "Beat 101", "D1"),
            Assert.Single((await Send(new GetLocationAreasQuery(west)))!));
    }

    [Fact]
    public async Task An_address_in_a_table_of_streets_is_matched_without_a_point()
    {
        Guid odd = await PlaceAsync("101", null), even = await PlaceAsync("102", null), other = await PlaceAsync("101", null, zip: "75075");
        await InForceAsync(await LayerAsync(), Past, "Main,St,1,199,Odd,Plano,75074,101\nMain,St,1,199,Odd,Plano,75075,102\n");

        await RunWorkerAsync();

        Assert.Equal((AreaAssignmentMethods.AddressRange, "101"), await AreaAsync(odd));
        Assert.Equal((AreaAssignmentMethods.AddressRange, "102"), await AreaAsync(other));
        Assert.Equal((AreaAssignmentMethods.NoCoordinates, null), await AreaAsync(even));
        Assert.True(Assert.Single((await Send(new GetLocationAreasQuery(odd)))!).AddressMatched);
    }

    /// <summary>There is a Plano in Illinois too, and a table of streets has no column for the state.</summary>
    [Fact]
    public async Task A_place_in_another_state_is_in_an_address_range_only_by_its_ZIP_code()
    {
        // The other agency's item for the state says the same as this one's.
        Guid texas = await StateAsync(AgencyB, "TX"), illinois = await StateAsync(AgencyB, "IL");
        Guid here = await PlaceAsync("101", null, stateId: texas), there = await PlaceAsync("103", null, zip: null, stateId: illinois),
            unsaid = await PlaceAsync("105", null), farAway = await PlaceAsync("107", -88.5, zip: null, stateId: illinois),
            // A town on the state line, or the wrong state picked: the ZIP code is one place in the country.
            byZip = await PlaceAsync("201", null, stateId: illinois), otherZip = await PlaceAsync("203", null, zip: "60545", stateId: illinois);
        await InForceAsync(await LayerAsync(), Past, "Main,St,1,199,Both,Plano,,101\nMain,St,200,299,Both,Plano,75074,102\n");

        await RunWorkerAsync();

        Assert.Equal((AreaAssignmentMethods.AddressRange, "101"), await AreaAsync(here));
        Assert.Equal((AreaAssignmentMethods.AddressRange, "101"), await AreaAsync(unsaid));
        Assert.Equal((AreaAssignmentMethods.NoCoordinates, null), await AreaAsync(there));
        Assert.Equal((AreaAssignmentMethods.OutsideAreas, null), await AreaAsync(farAway));
        Assert.Equal((AreaAssignmentMethods.AddressRange, "102"), await AreaAsync(byZip));
        Assert.Equal((AreaAssignmentMethods.NoCoordinates, null), await AreaAsync(otherZip));

        async Task<Guid> StateAsync(Guid agencyId, string code)
        {
            var item = new PicklistItem(JurisdictionId, agencyId, PicklistTypes.State, code, code, 1);
            await using var db = CreateDb();
            db.PicklistItems.Add(item);
            await db.SaveChangesAsync();
            return item.Id;
        }
    }

    /// <summary>D18: a location is the jurisdiction's, so an agency's beats are never written on it.</summary>
    [Fact]
    public async Task Two_agencies_place_one_location_each_in_its_own_areas_and_neither_changes_it()
    {
        var place = await PlaceAsync("100", -96.75);
        await Send(new AcquireLocationLockCommand(place));
        var mine = await LayerAsync();
        await InForceAsync(mine, Past, Shapes(-96.8, "101"));
        ActAs(UserB, AgencyB);
        var theirs = await LayerAsync();
        await InForceAsync(theirs, Past, Shapes(-96.8, "B7"));
        var before = await LocationAsync(place);
        var changes = await ChangeRowsAsync();

        await RunWorkerAsync();

        Assert.Equal(before, await LocationAsync(place));
        Assert.Equal(changes, await ChangeRowsAsync());
        Assert.Equal([(theirs, AreaAssignmentMethods.Polygon, "B7")], await StoredAsync(place));
        Assert.Equal((AreaAssignmentMethods.Polygon, "B7"), await AreaAsync(place));
        ActAs(UserA, AgencyA);
        Assert.Equal([(mine, AreaAssignmentMethods.Polygon, "101")], await StoredAsync(place));
        Assert.Equal((AreaAssignmentMethods.Polygon, "101"), await AreaAsync(place));

        async Task<string> LocationAsync(Guid id)
        {
            await using var db = CreateDb();
            var location = db.Entry(await db.Locations.SingleAsync(l => l.Id == id));
            return string.Join('|', location.Properties.Select(p => $"{p.Metadata.Name}={p.CurrentValue}"));
        }

        async Task<int> ChangeRowsAsync()
        {
            await using var db = CreateDb();
            return await db.AuditLogReadModels.IgnoreQueryFilters().CountAsync();
        }
    }

    [Fact]
    public async Task A_pass_run_again_writes_nothing()
    {
        await PlaceAsync("100", -96.75);
        await InForceAsync(await LayerAsync(), Past, Shapes(-96.8, "101"));

        Assert.Equal((1, 0, 1, 0), Counts(await RunWorkerAsync()));
        Assert.Equal((0, 0, 0, 0), Counts(await RunWorkerAsync()));
        // As after a restart, when every location is placed again.
        await using var db = CreateDb();
        ActAs(Guid.Empty, Guid.Empty);
        Assert.Equal((1, 0, 0, 0), Counts(await AreaWork.RunAsync(db, JurisdictionId, DateTime.UtcNow, new(), default)));
    }

    /// <summary>The owner, 22 December 2026: in force is the latest version not after the agency's day, so it changes with the day and not only when somebody acts.</summary>
    [Fact]
    public async Task On_the_day_a_version_comes_into_force_every_location_is_placed_by_it()
    {
        var place = await PlaceAsync("100", -96.75);
        var layer = await LayerAsync();
        await InForceAsync(layer, Past, Shapes(-96.8, "101"));
        await RunWorkerAsync();

        await InForceAsync(layer, Later, Shapes(-96.8, "201"));
        await InForceAsync(layer, Ahead, Shapes(-96.8, "301"));
        Assert.Equal("201", (await Send(new GetLocationAreasQuery(place)))![0].AreaCode);
        Assert.Equal((1, 0, 1, 0), Counts(await RunWorkerAsync()));
        Assert.Equal((AreaAssignmentMethods.Polygon, "201"), await AreaAsync(place));

        // Midnight in Texas is six hours after midnight UTC.
        Assert.Equal((0, 0, 0, 0), Counts(await RunWorkerAsync(new DateTime(2099, 1, 1, 5, 59, 0, DateTimeKind.Utc))));
        Assert.Equal((1, 0, 1, 0), Counts(await RunWorkerAsync(new DateTime(2099, 1, 1, 6, 0, 0, DateTimeKind.Utc))));
        Assert.Equal("301", Assert.Single(await StoredAsync(place)).Code);
    }

    [Fact]
    public async Task A_location_added_or_moved_is_placed_again_in_every_layer_and_no_other_is()
    {
        var early = await PlaceAsync("100", -96.75);
        // With no layer in use nothing waits for the worker.
        await using (var db = CreateDb())
            Assert.Equal(0, await db.AreaWorkQueue.CountAsync());
        await InForceAsync(await LayerAsync(), Past, Shapes(-96.8, "101", "102"));
        await InForceAsync(await LayerAsync("Streets", AreaLayerKinds.Zone), Past, "Main,St,1,199,Both,Plano,,Z1\nMain,St,200,299,Both,Plano,,Z2\n");
        Assert.Equal((2, 0, 2, 0), Counts(await RunWorkerAsync()));

        // Whoever adds it: this agency has no layer of its own.
        ActAs(UserB, AgencyB);
        var added = await PlaceAsync("150", -96.75);
        ActAs(UserA, AgencyA);
        Assert.Equal((0, 1, 2, 0), Counts(await RunWorkerAsync()));
        Assert.Equal(["101", "Z1"], (await StoredAsync(added)).Select(a => a.Code).Order());

        await Send(Versioned(new SaveLocationCommand(added, LocationKinds.Address, "Main St", "Plano", "250", Zip: "75074", Latitude: 33.05, Longitude: -96.65, CoordinateSource: "Gps")));
        Assert.Equal((0, 1, 2, 0), Counts(await RunWorkerAsync()));
        Assert.Equal(["102", "Z2"], (await StoredAsync(added)).Select(a => a.Code).Order());
        Assert.Equal(["101", "Z1"], (await StoredAsync(early)).Select(a => a.Code).Order());
        await using (var db = CreateDb())
            Assert.Equal(0, await db.AreaWorkQueue.CountAsync());
    }

    [Fact]
    public async Task A_deleted_location_says_nothing_of_its_areas_and_one_restored_has_them()
    {
        var place = await PlaceAsync("100", -96.75);
        await Send(new SoftDeleteLocationCommand(place));
        await InForceAsync(await LayerAsync(), Past, Shapes(-96.8, "101"));
        await RunWorkerAsync();
        Assert.Null(await Send(new GetLocationAreasQuery(place)));

        await Send(new RestoreLocationCommand(place));

        Assert.Equal((AreaAssignmentMethods.Polygon, "101"), await AreaAsync(place));
    }

    [Fact]
    public async Task Another_jurisdictions_location_is_not_there()
    {
        var elsewhere = Guid.NewGuid();
        var theirs = new LocationFactory().Create(elsewhere, "Main St", "Austin", streetNumber: "100");
        await using (var mine = CreateDb())
        await using (var db = new AppDbContext(OptionsOf(mine), new TestTenantProvider(elsewhere), new TestDomainEventDispatcher()))
        {
            db.Locations.Add(theirs);
            await db.SaveChangesAsync();
        }
        await InForceAsync(await LayerAsync(), Past, Shapes(-96.8, "101"));

        Assert.Null(await Send(new GetLocationAreasQuery(theirs.Id)));
        Assert.Equal((1, 0, 0, 0), Counts(await RunWorkerAsync()));
    }

    [Fact]
    public async Task A_layer_that_cannot_be_read_holds_up_no_other_and_is_tried_again()
    {
        var place = await PlaceAsync("100", -96.75);
        var broken = await LayerAsync("Broken");
        await InForceAsync(broken, Past, Shapes(-96.8, "101"));
        await InForceAsync(await LayerAsync("Whole"), Past, Shapes(-96.8, "201"));
        await using var db = CreateDb();
        var kept = (await db.Areas.AsNoTracking().SingleAsync(a => a.Code == "101")).GeometryJson;
        await db.Areas.Where(a => a.Code == "101").ExecuteUpdateAsync(s => s.SetProperty(a => a.GeometryJson, "{}"));
        var now = DateTime.UtcNow;

        var pass = await RunWorkerAsync(now);
        Assert.Equal(broken, Assert.Single(pass.Failures).LayerId);
        Assert.Equal((1, 0, 1, 1), Counts(pass));
        Assert.Equal("201", Assert.Single(await StoredAsync(place)).Code);
        // The wait is from the failure, not from the start of the pass, which can be long before.
        Assert.Equal((0, 0, 0, 0), Counts(await RunWorkerAsync(now + AreaWorkMemory.Retry)));

        await db.Areas.Where(a => a.Code == "101").ExecuteUpdateAsync(s => s.SetProperty(a => a.GeometryJson, kept));
        Assert.Equal((1, 0, 1, 0), Counts(await RunWorkerAsync(now + AreaWorkMemory.Retry + TimeSpan.FromMinutes(1))));
        Assert.Equal(["101", "201"], (await StoredAsync(place)).Select(a => a.Code).Order());
    }

    /// <summary>Its rows of the queue go with the others', so what they stood for must be placed when the layer is tried again.</summary>
    [Fact]
    public async Task A_layer_that_fails_on_a_saved_location_has_it_placed_when_it_is_tried_again()
    {
        await InForceAsync(await LayerAsync("Broken"), Past, Shapes(-96.8, "101"));
        await InForceAsync(await LayerAsync("Whole"), Past, Shapes(-96.8, "201"));
        Assert.Equal((2, 0, 0, 0), Counts(await RunWorkerAsync()));
        await using var db = CreateDb();
        var kept = (await db.Areas.AsNoTracking().SingleAsync(a => a.Code == "101")).GeometryJson;
        await db.Areas.Where(a => a.Code == "101").ExecuteUpdateAsync(s => s.SetProperty(a => a.GeometryJson, "{}"));
        var place = await PlaceAsync("100", -96.75);

        Assert.Equal((0, 1, 1, 1), Counts(await RunWorkerAsync()));
        Assert.Equal("201", Assert.Single(await StoredAsync(place)).Code);

        await db.Areas.Where(a => a.Code == "101").ExecuteUpdateAsync(s => s.SetProperty(a => a.GeometryJson, kept));
        Assert.Equal((1, 0, 1, 0), Counts(await RunWorkerAsync(DateTime.UtcNow + AreaWorkMemory.Retry + TimeSpan.FromMinutes(1))));
        Assert.Equal(["101", "201"], (await StoredAsync(place)).Select(a => a.Code).Order());
    }

    [Fact]
    public async Task More_locations_than_one_batch_are_all_placed_from_the_queue_and_with_a_whole_layer()
    {
        await InForceAsync(await LayerAsync(), Past, Shapes(-96.8, "101"));
        await RunWorkerAsync();
        const int count = AreaWork.BatchSize + 1;
        await using var db = CreateDb();
        // Written with no handlers, which take minutes for so many in one save, so each one's row of the queue is written here.
        await using (var bulk = new AppDbContext(OptionsOf(db), new TestTenantProvider(JurisdictionId), new TestDomainEventDispatcher()))
        {
            var places = Enumerable.Range(1, count).Select(n => new LocationFactory().Create(JurisdictionId, new LocationContent
            {
                StreetNumber = $"{n}", StreetAddress = "Main St", City = "Plano", Latitude = 33.05, Longitude = -96.75, CoordinateSource = CoordinateSources.Gps,
            })).ToList();
            bulk.Locations.AddRange(places);
            bulk.AreaWorkQueue.AddRange(places.Select(l => new AreaWorkQueueEntry(JurisdictionId, l.Id, DateTime.UtcNow)));
            await bulk.SaveChangesAsync();
        }

        Assert.Equal((0, count, count, 0), Counts(await RunWorkerAsync()));
        Assert.Equal(0, await db.AreaWorkQueue.CountAsync());

        await db.LocationAreaAssignments.ExecuteDeleteAsync();
        _memory = new();
        Assert.Equal((1, 0, count, 0), Counts(await RunWorkerAsync()));
        Assert.Equal(count, await db.LocationAreaAssignments.CountAsync(a => a.AreaCode == "101"));
    }

    /// <summary>The fills write points and match keys without an event, so a pass before them would leave what it placed wrong until the next start.</summary>
    [Fact]
    public async Task The_first_pass_after_a_start_waits_for_the_points_that_old_locations_get()
    {
        var old = await PlaceAsync("100", null);
        await InForceAsync(await LayerAsync(), Past, Shapes(-96.8, "101"));
        await using (var db = CreateDb())
            await db.Locations.Where(l => l.Id == old).ExecuteUpdateAsync(s => s.SetProperty(l => l.Coordinates, "33.05,-96.75"));
        ActAs(Guid.Empty, Guid.Empty);
        using var hostStarted = new CancellationTokenSource();
        using var fills = new LocationBackfillService(Provider, new Lifetime(hostStarted.Token), NullLogger<LocationBackfillService>.Instance);
        var host = new HostServices(Provider, fills);
        var log = new FirstPassLog();
        using var worker = new AreaWorker(host, new Lifetime(new(canceled: true)), Options.Create(new AreaWorkerOptions { PollInterval = TimeSpan.FromHours(1) }), log);

        await fills.StartAsync(default);
        await worker.StartAsync(default);
        await host.AskedForFills.WaitAsync(Guard);
        Assert.False(log.Passed.IsCompleted);
        await hostStarted.CancelAsync();
        await log.Passed.WaitAsync(Guard);
        await worker.StopAsync(default);

        ActAs(UserA, AgencyA);
        Assert.Equal((AreaAssignmentMethods.Polygon, "101"), await AreaAsync(old));
    }

    private static readonly TimeSpan Guard = TimeSpan.FromMinutes(1);

    private sealed class Lifetime(CancellationToken started) : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => started;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }

    /// <summary>The services with the fills among the hosted ones, as in the host.</summary>
    private sealed class HostServices(IServiceProvider services, LocationBackfillService fills) : IServiceProvider
    {
        private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task AskedForFills => _asked.Task;

        public object? GetService(Type serviceType)
        {
            if (serviceType != typeof(IEnumerable<IHostedService>))
                return services.GetService(serviceType);
            _asked.TrySetResult();
            return new IHostedService[] { fills };
        }
    }

    /// <summary>Says when the worker has logged what its first pass did.</summary>
    private sealed class FirstPassLog : ILogger<AreaWorker>
    {
        private readonly TaskCompletionSource _passed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Passed => _passed.Task;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error)
                _passed.TrySetException(new InvalidOperationException(formatter(state, exception), exception));
            else
                _passed.TrySetResult();
        }
    }

    /// <summary>The tables that are not aggregates have their filters written by hand, and every handler names the agency too: here, only the filters.</summary>
    [Fact]
    public async Task What_is_stored_is_filtered_by_agency_and_by_jurisdiction()
    {
        await PlaceAsync("100", -96.75);
        await InForceAsync(await LayerAsync(), Past, Shapes(-96.8, "101"));
        await RunWorkerAsync();
        await PlaceAsync("200", -96.75);

        await using var mine = CreateDb();
        Assert.Equal((1, 1), await HeldAsync(mine));
        // Work with no user is the whole jurisdiction's, so only the other filter is left to keep another jurisdiction out.
        await using var ours = new AppDbContext(OptionsOf(mine), new TestTenantProvider(JurisdictionId), new TestDomainEventDispatcher());
        Assert.Equal((1, 1), await HeldAsync(ours));
        await using var elsewhere = new AppDbContext(OptionsOf(mine), new TestTenantProvider(Guid.NewGuid()), new TestDomainEventDispatcher());
        Assert.Equal((0, 0), await HeldAsync(elsewhere));
        // The queue holds the shared locations, which are both agencies'.
        ActAs(UserB, AgencyB);
        await using var theirs = CreateDb();
        Assert.Equal((0, 1), await HeldAsync(theirs));

        static async Task<(int, int)> HeldAsync(AppDbContext db) => (await db.LocationAreaAssignments.CountAsync(), await db.AreaWorkQueue.CountAsync());
    }

    private static DbContextOptions<AppDbContext> OptionsOf(AppDbContext db) =>
        new DbContextOptionsBuilder<AppDbContext>().UseSqlite(db.Database.GetDbConnection()).Options;

    [Fact]
    public async Task Whoever_reads_locations_reads_their_areas_and_the_log_says_which_location_and_not_where_it_is()
    {
        var place = await PlaceAsync("100", -96.75);
        await InForceAsync(await LayerAsync(), Past, Shapes(-96.8, "ZULU77"));
        ActInRole(RoleNames.Officer);

        Assert.Equal("ZULU77", (await Send(new GetLocationAreasQuery(place)))![0].AreaCode);

        await using (var db = CreateDb())
        {
            var row = Assert.Single(await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(r => r.RequestName == nameof(GetLocationAreasQuery)).ToListAsync());
            Assert.Equal((place, UserA, AgencyA), (row.AggregateId, row.UserId, row.AgencyId));
            Assert.DoesNotContain("ZULU77", row.Message + row.Payload, StringComparison.Ordinal);
            Assert.DoesNotContain("Main", row.Message + row.Payload, StringComparison.Ordinal);
        }
        ActWith(new HashSet<string>([Permissions.IncidentRead]));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetLocationAreasQuery(place)));
    }
}
