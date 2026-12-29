using Infrastructure.IntegrationTests.Time;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Application.Locations.Commands.RestoreLocation;
using Modules.Records.Application.Locations.Commands.SaveLocation;
using Modules.Records.Application.Locations.Queries.GetLocationById;
using Modules.Records.Application.Locations.Queries.GetLocationsPage;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Roadmap 1.12 PR 4, D31: locations from before the match keys, and those an older version of the program saves after a rollback, get
/// their keys at the next start, on the record, its read-model row and its names, and nothing else about them changes.
/// </summary>
public sealed class LocationMatchKeysBackfillTests : MasterIndexHarness
{
    private readonly ListLogger _log = new();

    private async Task<LocationMatchKeysBackfillResult> FillAsync(int batchSize = LocationMatchKeysBackfill.DefaultBatchSize)
    {
        await using var db = CreateDb();
        return await LocationMatchKeysBackfill.RunAsync(db, _log, batchSize);
    }

    private async Task<Guid> CreateAsync(CreateLocationCommand command)
    {
        var number = await Send(command);
        await using var db = CreateDb();
        return await db.Locations.Where(l => l.RecordNumber == number).Select(l => l.Id).SingleAsync();
    }

    /// <summary>The location as a version from before the keys left it, and, with <paramref name="withoutRows"/>, from before the table of names.</summary>
    private async Task ForgetKeysAsync(Guid id, bool withoutRows = false)
    {
        await using var db = CreateDb();
        await db.Locations.IgnoreQueryFilters().Where(l => l.Id == id).ExecuteUpdateAsync(s => s.SetProperty(l => l.StreetNumberValue, (int?)null)
            .SetProperty(l => l.StreetKey, (string?)null).SetProperty(l => l.CrossStreetKey, (string?)null)
            .SetProperty(l => l.CityKey, (string?)null).SetProperty(l => l.UnitKey, (string?)null));
        await db.LocationReadModels.Where(l => l.Id == id).ExecuteUpdateAsync(s => s.SetProperty(l => l.StreetNumberValue, (int?)null)
            .SetProperty(l => l.StreetKey, (string?)null).SetProperty(l => l.CrossStreetKey, (string?)null));
        await db.LocationPlaceNames.Where(n => n.LocationId == id).ExecuteUpdateAsync(s => s.SetProperty(n => n.NameKey, (string?)null));
        if (withoutRows)
            await db.LocationPlaceNames.Where(n => n.LocationId == id).ExecuteDeleteAsync();
    }

    private async Task<Guid> OldAsync(CreateLocationCommand command, bool withoutRows = false)
    {
        var id = await CreateAsync(command);
        await ForgetKeysAsync(id, withoutRows);
        return id;
    }

    private async Task<Location> RecordAsync(Guid id)
    {
        await using var db = CreateDb();
        return await db.Locations.IgnoreQueryFilters().AsNoTracking().SingleAsync(l => l.Id == id);
    }

    /// <summary>The keys of the record, its names' rows in order, and whether its read-model row has the same.</summary>
    private async Task<(int?, string?, string?, string?, string?, string Names, bool RowAgrees)> KeysAsync(Guid id)
    {
        var record = await RecordAsync(id);
        await using var db = CreateDb();
        var row = await db.LocationReadModels.AsNoTracking().SingleOrDefaultAsync(l => l.Id == id);
        var names = await db.LocationPlaceNames.IgnoreQueryFilters().AsNoTracking().Where(n => n.LocationId == id).OrderBy(n => n.SortOrder)
            .Select(n => $"{n.SortOrder}:{n.Name}={n.NameKey}").ToListAsync();
        return (record.StreetNumberValue, record.StreetKey, record.CrossStreetKey, record.CityKey, record.UnitKey, string.Join('|', names),
            row is not null && (row.StreetNumberValue, row.StreetKey, row.CrossStreetKey) == (record.StreetNumberValue, record.StreetKey, record.CrossStreetKey));
    }

    [Fact]
    public async Task Old_locations_get_their_keys_and_the_row_of_their_first_name_in_batches()
    {
        var street = await RoleAsync(PicklistTypes.StreetType, "St");
        var address = await OldAsync(new("North Main", "Plano", "1234-1240", StreetTypeId: street, AptSuite: "#4", CommonPlaceName: "City Hall"), withoutRows: true);
        var corner = await OldAsync(new("15th", "Plano", StreetTypeId: street, Kind: LocationKinds.Intersection, CrossStreetName: "K Ave"));
        var market = await OldAsync(new("", "Plano", Kind: LocationKinds.NamedPlace, PlaceNames: ["Walmart", "The Market"]));
        var plain = await OldAsync(new("Elm St", "Allen", "9"));
        var current = await CreateAsync(new("Oak St", "Allen", "10"));
        Assert.Empty((await Send(new GetLocationsPageQuery(AddressContains: "n main street"))).Items);
        // Its text finds it until then.
        Assert.Equal(address, Assert.Single((await Send(new GetLocationsPageQuery(AddressContains: "north main"))).Items).Id);
        Assert.Equal(address, Assert.Single((await Send(new GetLocationsPageQuery(PlaceName: "city hall"))).Items).Id);

        var result = await FillAsync(batchSize: 2);

        Assert.Equal((4, 1, 0), (result.Written, result.PlaceNames, result.Failed));
        Assert.Equal((1234, "N MAIN ST", null, "PLANO", "4", "0:City Hall=CITY HALL", true), await KeysAsync(address));
        Assert.Equal((null, "15TH ST", "K AVE", "PLANO", null, "", true), await KeysAsync(corner));
        Assert.Equal((null, null, null, "PLANO", null, "0:Walmart=WALMART|1:The Market=THE MARKET", true), await KeysAsync(market));
        Assert.Equal((9, "ELM ST", null, "ALLEN", null, "", true), await KeysAsync(plain));
        Assert.Equal((10, "OAK ST", null, "ALLEN", null, "", true), await KeysAsync(current));
        Assert.Equal(address, Assert.Single((await Send(new GetLocationsPageQuery(AddressContains: "n main street"))).Items).Id);

        Assert.Equal(0, (await FillAsync(batchSize: 2)).Written);
        Assert.DoesNotContain(_log.Entries, e => e.Level >= LogLevel.Warning);
    }

    /// <summary>What a version that knows neither the keys nor the names' table does: it writes the columns it knows.</summary>
    [Fact]
    public async Task Keys_and_a_first_name_that_an_older_version_left_behind_are_put_right()
    {
        var renamed = await CreateAsync(new("Main St", "Plano", "1", Kind: LocationKinds.Address, PlaceNames: ["City Hall", "The Annex"]));
        var cleared = await CreateAsync(new("Main St", "Plano", "2", Kind: LocationKinds.Address, PlaceNames: ["City Hall", "The Annex"]));
        await using (var db = CreateDb())
        {
            await db.Locations.Where(l => l.Id == renamed).ExecuteUpdateAsync(s => s.SetProperty(l => l.StreetAddress, "Oak St").SetProperty(l => l.CommonPlaceName, "Old Town Hall"));
            await db.LocationReadModels.Where(l => l.Id == renamed).ExecuteUpdateAsync(s => s.SetProperty(l => l.StreetAddress, "Oak St").SetProperty(l => l.CommonPlaceName, "Old Town Hall"));
            await db.Locations.Where(l => l.Id == cleared).ExecuteUpdateAsync(s => s.SetProperty(l => l.CommonPlaceName, (string?)null));
            await db.LocationReadModels.Where(l => l.Id == cleared).ExecuteUpdateAsync(s => s.SetProperty(l => l.CommonPlaceName, (string?)null));
        }
        IReadOnlyList<string> before = [.. (await Send(new GetLocationByIdQuery(renamed)))!.PlaceNames, "/", .. (await Send(new GetLocationByIdQuery(cleared)))!.PlaceNames];

        var result = await FillAsync();

        Assert.Equal((2, 1, 0), (result.Written, result.PlaceNames, result.Failed));
        Assert.Equal((1, "OAK ST", null, "PLANO", null, "0:Old Town Hall=OLD TOWN HALL|1:The Annex=THE ANNEX", true), await KeysAsync(renamed));
        Assert.Equal((2, "MAIN ST", null, "PLANO", null, "1:The Annex=THE ANNEX", true), await KeysAsync(cleared));
        // What anybody reads is as it was.
        Assert.Equal(before, [.. (await Send(new GetLocationByIdQuery(renamed)))!.PlaceNames, "/", .. (await Send(new GetLocationByIdQuery(cleared)))!.PlaceNames]);
        Assert.Equal(0, (await FillAsync()).Written);
    }

    [Fact]
    public async Task A_read_model_row_gets_the_keys_of_what_it_says()
    {
        // One that lost its keys, one from before row versions, and one left behind when its location was renamed.
        var lost = await CreateAsync(new("Main St", "Plano", "1"));
        var unversioned = await CreateAsync(new("Main St", "Plano", "2"));
        var behind = await CreateAsync(new("Main St", "Plano", "3"));
        var older = Guid.NewGuid();
        await using (var db = CreateDb())
        {
            await db.LocationReadModels.ExecuteUpdateAsync(s => s.SetProperty(l => l.StreetKey, (string?)null).SetProperty(l => l.StreetNumberValue, (int?)null));
            await db.LocationReadModels.Where(l => l.Id == unversioned).ExecuteUpdateAsync(s => s.SetProperty(l => l.ContentVersion, Guid.Empty));
            await db.LocationReadModels.Where(l => l.Id == behind).ExecuteUpdateAsync(s => s.SetProperty(l => l.StreetAddress, "Elm St").SetProperty(l => l.ContentVersion, older));
        }

        Assert.Equal(3, (await FillAsync()).Written);

        Assert.True((await KeysAsync(lost)).RowAgrees);
        Assert.True((await KeysAsync(unversioned)).RowAgrees);
        await using (var db = CreateDb())
        {
            var row = await db.LocationReadModels.SingleAsync(l => l.Id == behind);
            Assert.Equal(("ELM ST", 3, older), (row.StreetKey, row.StreetNumberValue, row.ContentVersion));
        }
        Assert.Equal("MAIN ST", (await RecordAsync(behind)).StreetKey);
        // It is as it should be, so the next start writes nothing.
        Assert.Equal(0, (await FillAsync()).Written);
    }

    /// <summary>A form opened before the fill is still good, because it shows nothing the fill changed; a save already on its way meets the conflict.</summary>
    [Fact]
    public async Task A_form_opened_before_the_fill_saves_and_a_save_on_its_way_is_not_written_over()
    {
        var id = await OldAsync(new("Main St", "Plano", "1"));
        var before = await RecordAsync(id);
        var opened = (await Send(new GetLocationByIdQuery(id)))!.Version;
        await using var db = CreateDb();
        var onItsWay = await db.Locations.Include(l => l.PlaceNames).SingleAsync(l => l.Id == id);

        await FillAsync();

        var after = await RecordAsync(id);
        Assert.Equal((before.ContentVersion, before.ModifiedAt, before.ModifiedBy, before.Version), (after.ContentVersion, after.ModifiedAt, after.ModifiedBy, after.Version));
        onItsWay.SoftDelete(UserA);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
        await Send(new SaveLocationCommand(id, LocationKinds.Address, "Elm St", "Plano", "1", ExpectedVersion: opened));
        Assert.Equal("ELM ST", (await RecordAsync(id)).StreetKey);
    }

    [Fact]
    public async Task A_deleted_location_has_its_keys_when_it_is_restored()
    {
        var id = await OldAsync(new("Main St", "Plano", "1"));
        await using (var db = CreateDb())
        {
            var location = await db.Locations.SingleAsync(l => l.Id == id);
            location.SoftDelete(UserA);
            await db.SaveChangesAsync();
        }

        Assert.Equal(1, (await FillAsync()).Written);
        Assert.Equal(0, (await FillAsync()).Written);

        await Send(new RestoreLocationCommand(id));
        Assert.Equal((1, "MAIN ST", null, "PLANO", null, "", true), await KeysAsync(id));
    }

    [Fact]
    public async Task One_that_cannot_be_written_is_logged_and_the_others_are()
    {
        var first = await OldAsync(new("Main St", "Plano", "1"));
        var bad = await OldAsync(new("Stop St", "Plano", "2"));
        var last = await OldAsync(new("Oak St", "Plano", "3"));
        await using (var db = CreateDb())
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER stop BEFORE UPDATE ON Locations WHEN OLD.StreetAddress = 'Stop St' BEGIN SELECT RAISE(ABORT, 'stop'); END;");

        var result = await FillAsync();

        Assert.Equal((2, 1), (result.Written, result.Failed));
        Assert.Equal(("MAIN ST", null, "OAK ST"), ((await RecordAsync(first)).StreetKey, (await RecordAsync(bad)).StreetKey, (await RecordAsync(last)).StreetKey));
        var number = (await RecordAsync(bad)).RecordNumber;
        Assert.Contains(_log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains($"skipped location {number}"));
    }

    [Fact]
    public async Task The_fill_is_one_maintenance_row_and_no_change_of_anybodys()
    {
        await OldAsync(new("Main St", "Plano", "1", CommonPlaceName: "Zebra Diner"), withoutRows: true);
        await OldAsync(new("Main St", "Plano", "2"));
        await using var db = CreateDb();
        var (outbox, audit) = (await db.OutboxMessages.CountAsync(), await db.AuditLogReadModels.IgnoreQueryFilters().CountAsync());

        await LocationMatchKeysBackfill.RunAsync(Provider, _log);
        await LocationMatchKeysBackfill.RunAsync(Provider, _log);

        var row = Assert.Single(await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(r => r.ActionType == IntegrityActions.MaintenanceUpdate).ToListAsync());
        Assert.Equal((AuditCategories.Integrity, nameof(LocationMatchKeysBackfill), (Guid?)null), (row.Category, row.EventType, row.JurisdictionId));
        Assert.Contains("\"written\":2", row.Payload);
        Assert.Contains("\"placeNames\":1", row.Payload);
        Assert.DoesNotContain("Zebra", row.Payload + row.Message);
        Assert.Equal(outbox, await db.OutboxMessages.CountAsync());
        Assert.Equal(audit + 1, await db.AuditLogReadModels.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task A_shutdown_is_no_error()
    {
        await OldAsync(new("Main St", "Plano", "1"));

        await LocationMatchKeysBackfill.RunAsync(Provider, _log, cancellationToken: new CancellationToken(canceled: true));

        Assert.Contains(_log.Entries, e => e.Level == LogLevel.Information && e.Message.Contains("stopped at shutdown"));
        Assert.DoesNotContain(_log.Entries, e => e.Level >= LogLevel.Error);
    }
}
