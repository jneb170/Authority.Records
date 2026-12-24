using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1.12 PR 4 (D31) on PostgreSQL: every query and set-based update of the fill of match keys runs on the real server, whose
/// service only logs a failure, and the indexes serve what searching asks of the keys. What the fill does is tested by
/// <c>LocationMatchKeysBackfillTests</c>; the search box's plans at volume by <see cref="PostgresSearchAllTests"/>.
/// </summary>
public sealed class PostgresLocationMatchKeysTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;

    public PostgresLocationMatchKeysTests()
    {
        if (!PostgresTestServer.IsConfigured)
            return;

        _database = new PostgresTestDatabase();
        try
        {
            using var app = _database.CreateAppContext();
            app.Database.EnsureCreated();
        }
        catch
        {
            _database.Dispose();
            throw;
        }
    }

    private PostgresTestDatabase Database => _database!;

    public void Dispose() => _database?.Dispose();

    [PostgresFact]
    public async Task Old_locations_get_their_keys_on_the_record_its_row_and_its_names()
    {
        var address = await OldLocationAsync(new() { Kind = LocationKinds.Address, StreetNumber = "1234-1240", StreetAddress = "North Main St.", City = "San Jos\u00e9", AptSuite = "Apt 4", PlaceNames = ["City Hall"] }, rows: false);
        var corner = await OldLocationAsync(new() { Kind = LocationKinds.Intersection, StreetAddress = "15th St", CrossStreetName = "K Avenue", City = "Plano", PlaceNames = ["A", "The Corner"] });
        // Its first name was cleared by a version that knows only the column.
        var cleared = await OldLocationAsync(new() { Kind = LocationKinds.Address, StreetAddress = "Elm", City = "Plano", PlaceNames = ["Gone"] });
        await using (var app = Database.CreateAppContext())
            await app.Locations.Where(l => l.Id == cleared).ExecuteUpdateAsync(s => s.SetProperty(l => l.CommonPlaceName, (string?)null));

        var result = await FillAsync();

        Assert.Equal((3, 1, 0), (result.Written, result.PlaceNames, result.Failed));
        Assert.Equal((1234, "N MAIN ST", null, "SAN JOSE", "4", "CITY HALL"), await KeysAsync(address));
        Assert.Equal((null, "15TH ST", "K AVE", "PLANO", null, "A|THE CORNER"), await KeysAsync(corner));
        Assert.Equal((null, "ELM", null, "PLANO", null, ""), await KeysAsync(cleared));
        Assert.Equal(0, (await FillAsync()).Written);
    }

    /// <summary>With sequential scans off, so that the few rows here do not decide: whether the index can serve the test at all.</summary>
    [PostgresFact]
    public void A_trigram_index_serves_a_key_searched_for_anywhere_in_it()
    {
        foreach (var (sql, index) in new[]
                 {
                     ("""SELECT 1 FROM "LocationPlaceNames" WHERE "NameKey" LIKE '%WALMART%' ESCAPE '\'""", "IX_LocationPlaceNames_NameKey"),
                     ("""SELECT 1 FROM "LocationReadModels" WHERE "CrossStreetKey" LIKE '% JUPITER%' ESCAPE '\'""", "IX_LocationReadModels_CrossStreetKey"),
                 })
            Assert.Contains(index, string.Join('\n', Database.Query($"SET enable_seqscan = off; EXPLAIN {sql}")));
    }

    private async Task<LocationMatchKeysBackfillResult> FillAsync()
    {
        await using var app = Database.CreateAppContext();
        return await LocationMatchKeysBackfill.RunAsync(app, NullLogger.Instance, batchSize: 2);
    }

    /// <summary>A location without keys, as a version from before them saves one; without <paramref name="rows"/>, from before the table of names too.</summary>
    private async Task<Guid> OldLocationAsync(LocationContent content, bool rows = true)
    {
        var location = new LocationFactory().Create(Database.TenantId, content);
        await using var app = Database.CreateAppContext();
        app.Locations.Add(location);
        await app.SaveChangesAsync();
        app.LocationReadModels.Add(LocationReadModel.From(location));
        await app.SaveChangesAsync();
        if (!rows)
            await app.LocationPlaceNames.Where(n => n.LocationId == location.Id).ExecuteDeleteAsync();
        return location.Id;
    }

    /// <summary>The record's keys, checked against its read-model row, and its names' in order.</summary>
    private async Task<(int?, string?, string?, string?, string?, string)> KeysAsync(Guid id)
    {
        await using var app = Database.CreateAppContext();
        var record = await app.Locations.AsNoTracking().SingleAsync(l => l.Id == id);
        var row = await app.LocationReadModels.AsNoTracking().SingleAsync(l => l.Id == id);
        Assert.Equal((record.StreetNumberValue, record.StreetKey, record.CrossStreetKey, record.ContentVersion), (row.StreetNumberValue, row.StreetKey, row.CrossStreetKey, row.ContentVersion));
        var names = await app.LocationPlaceNames.AsNoTracking().Where(n => n.LocationId == id).OrderBy(n => n.SortOrder).Select(n => n.NameKey).ToListAsync();
        return (record.StreetNumberValue, record.StreetKey, record.CrossStreetKey, record.CityKey, record.UnitKey, string.Join('|', names));
    }
}
