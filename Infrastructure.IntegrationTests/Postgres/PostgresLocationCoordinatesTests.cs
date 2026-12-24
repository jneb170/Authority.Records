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
/// Roadmap 1.12 PR 3 on PostgreSQL: every query and set-based update of the fill of old coordinate text runs on the real server. The service
/// that runs it only logs a failure, so nothing else would say. What it does is tested by <c>LocationCoordinatesBackfillTests</c>.
/// </summary>
public sealed class PostgresLocationCoordinatesTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;

    public PostgresLocationCoordinatesTests()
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
    public async Task Old_text_becomes_numbers_or_is_marked_in_the_record_and_its_row()
    {
        var point = await OldLocationAsync("33.020000, -96.699000");
        var words = await OldLocationAsync("past the 2nd gate");
        var cleared = await OldLocationAsync(null, marked: true);
        var behind = await OldLocationAsync(null);
        await using (var app = Database.CreateAppContext())
        {
            // A row that an older version of the program wrote when it restored the location, and text that it changed under the numbers.
            await app.Locations.Where(l => l.Id == behind).ExecuteUpdateAsync(s => s
                .SetProperty(l => l.Latitude, 32.7767).SetProperty(l => l.Longitude, -96.797).SetProperty(l => l.CoordinateSource, CoordinateSources.Gps));
        }

        var result = await FillAsync();

        Assert.Equal((1, 1, 1, 1), (result.Filled, result.Unreadable, result.Unmarked, result.ReadModelsCopied));
        Assert.Equal((1, 0), (result.Disagreeing, result.Failed));
        Assert.Equal((33.02, -96.699, "33.02,-96.699", false), await PointAsync(point));
        Assert.Equal((null, null, "past the 2nd gate", true), await PointAsync(words));
        Assert.Equal((null, null, null, false), await PointAsync(cleared));
        Assert.Equal((32.7767, -96.797, null, false), await PointAsync(behind));
        Assert.Equal(0, (await FillAsync()).Changed);
    }

    private async Task<LocationCoordinatesBackfillResult> FillAsync()
    {
        await using var app = Database.CreateAppContext();
        return await LocationCoordinatesBackfill.RunAsync(app, NullLogger.Instance, batchSize: 2);
    }

    private async Task<Guid> OldLocationAsync(string? text, bool marked = false)
    {
        var location = new LocationFactory().Create(Database.TenantId, new LocationContent { Kind = LocationKinds.Address, StreetAddress = "K", City = "Plano" });
        await using var app = Database.CreateAppContext();
        app.Locations.Add(location);
        await app.SaveChangesAsync();
        app.LocationReadModels.Add(LocationReadModel.From(location));
        await app.SaveChangesAsync();
        await app.Locations.Where(l => l.Id == location.Id).ExecuteUpdateAsync(s => s
            .SetProperty(l => l.Coordinates, text).SetProperty(l => l.CoordinatesUnreadable, marked));
        await app.LocationReadModels.Where(l => l.Id == location.Id).ExecuteUpdateAsync(s => s
            .SetProperty(l => l.Coordinates, text).SetProperty(l => l.CoordinatesUnreadable, marked));
        return location.Id;
    }

    /// <summary>The point as the location's row gives it, checked against the record.</summary>
    private async Task<(double?, double?, string?, bool)> PointAsync(Guid id)
    {
        await using var app = Database.CreateAppContext();
        var record = await app.Locations.AsNoTracking().SingleAsync(l => l.Id == id);
        var row = await app.LocationReadModels.AsNoTracking().SingleAsync(l => l.Id == id);
        Assert.Equal(
            (record.Latitude, record.Longitude, record.CoordinateSource, record.Coordinates, record.CoordinatesUnreadable, record.ContentVersion),
            (row.Latitude, row.Longitude, row.CoordinateSource, row.Coordinates, row.CoordinatesUnreadable, row.ContentVersion));
        return (row.Latitude, row.Longitude, row.Coordinates, row.CoordinatesUnreadable);
    }
}
