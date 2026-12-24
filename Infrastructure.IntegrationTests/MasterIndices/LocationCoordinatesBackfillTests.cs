using Infrastructure.IntegrationTests.Time;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Application.Locations.Commands.RestoreLocation;
using Modules.Records.Application.Locations.Commands.SaveLocation;
using Modules.Records.Application.Locations.Commands.UpdateLocationDetails;
using Modules.Records.Application.Locations.Queries.GetLocationById;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Roadmap 1.12 PR 3, D11: the coordinate text of locations from before the numbers is read into them once, text that is no point is
/// marked, and nothing the fill does takes a point away or writes over a save (Documents/rulings/1.12.md, question 1).
/// </summary>
public sealed class LocationCoordinatesBackfillTests : MasterIndexHarness
{
    private readonly ListLogger _log = new();

    private async Task<LocationCoordinatesBackfillResult> FillAsync(int batchSize = LocationCoordinatesBackfill.DefaultBatchSize)
    {
        await using var db = CreateDb();
        return await LocationCoordinatesBackfill.RunAsync(db, _log, batchSize);
    }

    /// <summary>A location as the version before the numbers left it: its text, and no more of its point, on the record and its row.</summary>
    private async Task<Guid> OldLocationAsync(string? text, string street = "K")
    {
        var id = await CreateLocationAsync(street, "Plano");
        await SetTextAsync(id, text);
        return id;
    }

    /// <summary>What a version from before the numbers does when it saves other text: it knows no other column.</summary>
    private async Task SetTextAsync(Guid id, string? text)
    {
        await using var db = CreateDb();
        var version = Guid.NewGuid();
        await db.Locations.Where(l => l.Id == id).ExecuteUpdateAsync(s => s.SetProperty(l => l.Coordinates, text).SetProperty(l => l.ContentVersion, version));
        await db.LocationReadModels.Where(l => l.Id == id).ExecuteUpdateAsync(s => s.SetProperty(l => l.Coordinates, text).SetProperty(l => l.ContentVersion, version));
    }

    private async Task<Location> RecordAsync(Guid id)
    {
        await using var db = CreateDb();
        return await db.Locations.IgnoreQueryFilters().AsNoTracking().SingleAsync(l => l.Id == id);
    }

    /// <summary>The location as its read-model row gives it, checked against the record.</summary>
    private async Task<LocationDto> ReadAsync(Guid id)
    {
        var dto = (await Send(new GetLocationByIdQuery(id)))!;
        var record = await RecordAsync(id);
        Assert.Equal(
            (record.Latitude, record.Longitude, record.CoordinateSource, record.Coordinates, record.CoordinatesUnreadable, record.ContentVersion),
            (dto.Latitude, dto.Longitude, dto.CoordinateSource, dto.Coordinates, dto.CoordinatesUnreadable, dto.Version));
        return dto;
    }

    private async Task<(double? Latitude, Guid Version)> ReadModelVersionAsync(Guid id)
    {
        await using var db = CreateDb();
        var row = await db.LocationReadModels.AsNoTracking().SingleAsync(r => r.Id == id);
        return (row.Latitude, row.ContentVersion);
    }

    private static (double?, double?, string?, string?, bool) Point(LocationDto l) =>
        (l.Latitude, l.Longitude, l.CoordinateSource, l.Coordinates, l.CoordinatesUnreadable);

    private static UpdateLocationDetailsCommand OldForm(Guid id, string? coordinates, string? comments = null, Guid? version = null) =>
        new(id, "K", "Plano", Coordinates: coordinates, Comments: comments, ExpectedVersion: version);

    [Fact]
    public async Task Text_that_is_a_point_becomes_numbers_and_the_rest_is_marked_in_batches()
    {
        var canonical = await OldLocationAsync("33.0198,-96.6989");
        var spaced = await OldLocationAsync("33.02, -96.699");
        var padded = await OldLocationAsync("33.020000, -96.699000");
        var swapped = await OldLocationAsync("-84.388,33.749");
        var words = await OldLocationAsync("past the 2nd gate");
        var none = await OldLocationAsync(null);
        var blank = await OldLocationAsync("  ");
        var current = (await CreateAsync(new CreateLocationCommand("L", "Plano", Latitude: 32.7767, Longitude: -96.797, CoordinateSource: "Geocoder"))).Id;

        var result = await FillAsync(batchSize: 2);

        Assert.Equal((3, 2, 0, 0, 0), (result.Filled, result.Unreadable, result.ReadModelsCopied, result.Disagreeing, result.Failed));
        Assert.Equal((33.0198, -96.6989, CoordinateSources.Legacy, "33.0198,-96.6989", false), Point(await ReadAsync(canonical)));
        foreach (var id in new[] { spaced, padded })
            Assert.Equal((33.02, -96.699, CoordinateSources.Legacy, "33.02,-96.699", false), Point(await ReadAsync(id)));
        Assert.Equal((null, null, null, "-84.388,33.749", true), Point(await ReadAsync(swapped)));
        Assert.Equal((null, null, null, "past the 2nd gate", true), Point(await ReadAsync(words)));
        Assert.Equal((null, null, null, null, false), Point(await ReadAsync(none)));
        Assert.Equal((null, null, null, "  ", false), Point(await ReadAsync(blank)));
        Assert.Equal((32.7767, -96.797, CoordinateSources.Geocoder, "32.7767,-96.797", false), Point(await ReadAsync(current)));

        var again = await FillAsync(batchSize: 2);
        Assert.Equal((0, 0, 0), (again.Changed, again.Disagreeing, again.Failed));
        Assert.DoesNotContain(_log.Entries, e => e.Level >= LogLevel.Warning);
    }

    /// <summary>The ruling: an older version of the program changes or clears only the text, and the fill takes neither for a wish.</summary>
    [Fact]
    public async Task A_location_whose_text_is_not_its_numbers_is_counted_and_left()
    {
        var moved = (await CreateAsync(new CreateLocationCommand("K", "Plano", Latitude: 33.0198, Longitude: -96.6989, CoordinateSource: "Gps"))).Id;
        var cleared = (await CreateAsync(new CreateLocationCommand("K", "Plano", Latitude: 33.0198, Longitude: -96.6989, CoordinateSource: "Gps"))).Id;
        await SetTextAsync(moved, "32.7767, -96.797");
        await SetTextAsync(cleared, null);
        var version = (await RecordAsync(cleared)).ContentVersion;

        var result = await FillAsync();

        Assert.Equal((0, 2), (result.Changed, result.Disagreeing));
        Assert.Equal((33.0198, -96.6989, CoordinateSources.Gps, "32.7767, -96.797", false), Point(await ReadAsync(moved)));
        Assert.Equal((33.0198, -96.6989, CoordinateSources.Gps, null, false), Point(await ReadAsync(cleared)));
        Assert.Equal(version, (await RecordAsync(cleared)).ContentVersion);
        var warning = Assert.Single(_log.Entries, e => e.Level == LogLevel.Warning).Message;
        Assert.Contains((await RecordAsync(moved)).RecordNumber.ToString(), warning);

        // A save about something else keeps the point, and puts the text back in step.
        await Send(Versioned(OldForm(cleared, null, comments: "Call first")));
        Assert.Equal((33.0198, -96.6989, CoordinateSources.Gps, "33.0198,-96.6989", false), Point(await ReadAsync(cleared)));
        Assert.Equal(1, (await FillAsync()).Disagreeing);
    }

    [Fact]
    public async Task A_deleted_location_has_its_point_when_it_is_restored()
    {
        var id = await OldLocationAsync("33.02, -96.699");
        await using (var db = CreateDb())
        {
            var location = await db.Locations.SingleAsync(l => l.Id == id);
            location.SoftDelete(UserA);
            await db.SaveChangesAsync();
        }

        Assert.Equal(1, (await FillAsync()).Filled);
        Assert.Equal((33.02, -96.699), ((await RecordAsync(id)).Latitude, (await RecordAsync(id)).Longitude));

        await Send(new RestoreLocationCommand(id));
        Assert.Equal((33.02, -96.699, CoordinateSources.Legacy, "33.02,-96.699", false), Point(await ReadAsync(id)));

        // Restored by a version from before the numbers, its row lacks them.
        await using (var db = CreateDb())
            await db.LocationReadModels.Where(r => r.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Latitude, (double?)null).SetProperty(r => r.Longitude, (double?)null).SetProperty(r => r.CoordinateSource, (string?)null));
        var opened = (await ReadModelVersionAsync(id)).Version;
        Assert.Equal((0, 1), ((await FillAsync()) is var copied ? copied.Filled : -1, copied.ReadModelsCopied));
        Assert.Equal((33.02, -96.699, CoordinateSources.Legacy, "33.02,-96.699", false), Point(await ReadAsync(id)));
        // Its page showed no point, so a save of it as it was would take the point away.
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(OldForm(id, null, version: opened)));

        // One that is behind in more than the point still says so.
        var older = Guid.NewGuid();
        await using (var db = CreateDb())
            await db.LocationReadModels.Where(r => r.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Latitude, (double?)null).SetProperty(r => r.Longitude, (double?)null).SetProperty(r => r.ContentVersion, older));
        Assert.Equal(1, (await FillAsync()).ReadModelsCopied);
        Assert.Equal((33.02, older), await ReadModelVersionAsync(id));
    }

    /// <summary>A form opened before the fill is out of date, and a save already on its way when the fill writes meets the conflict.</summary>
    [Fact]
    public async Task A_save_from_before_the_fill_is_refused_and_not_written_over_the_point()
    {
        var id = await OldLocationAsync("33.02, -96.699");
        var opened = (await ReadAsync(id)).Version;
        await using var db = CreateDb();
        var onItsWay = await db.Locations.Include(l => l.PlaceNames).SingleAsync(l => l.Id == id);

        await FillAsync();

        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(OldForm(id, null, version: opened)));
        onItsWay.UpdateDetails("L", "Plano", null, null, null, null, null, null, null, null, null, null, null, null, new Editor(UserA));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
        Assert.Equal((33.02, -96.699, CoordinateSources.Legacy, "33.02,-96.699", false), Point(await ReadAsync(id)));

        // Read again, it is saved, and so is the text the form first showed.
        await Send(Versioned(OldForm(id, "33.02, -96.699", comments: "Call first")));
        var saved = await ReadAsync(id);
        Assert.Equal((33.02, CoordinateSources.Legacy, "Call first"), (saved.Latitude, saved.CoordinateSource, saved.Comments));
    }

    [Fact]
    public async Task A_marked_location_is_saved_with_its_text_until_somebody_gives_a_point()
    {
        var id = await OldLocationAsync("past the 2nd gate");
        await FillAsync();

        await Send(Versioned(OldForm(id, "past the 2nd gate", comments: "Dog")));
        Assert.Equal((null, null, null, "past the 2nd gate", true), Point(await ReadAsync(id)));
        await Send(Versioned(new SaveLocationCommand(id, LocationKinds.Address, "K", "Plano", Coordinates: "past the 2nd gate", County: "Collin")));
        Assert.Equal((null, null, null, "past the 2nd gate", true), Point(await ReadAsync(id)));

        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(Versioned(OldForm(id, "past the 3rd gate"))));
        Assert.Equal("location.coordinates-unreadable", refused.Code);

        await Send(Versioned(new SaveLocationCommand(id, LocationKinds.Address, "K", "Plano", Latitude: 33.02, Longitude: -96.699, CoordinateSource: "MapPin")));
        Assert.Equal((33.02, -96.699, CoordinateSources.MapPin, "33.02,-96.699", false), Point(await ReadAsync(id)));
        Assert.Equal(0, (await FillAsync()).Changed);
    }

    /// <summary>An older version of the program corrects the text of a marked location and knows no mark.</summary>
    [Fact]
    public async Task A_marked_location_whose_text_was_corrected_since_is_read()
    {
        var id = await OldLocationAsync("past the 2nd gate");
        await FillAsync();
        await SetTextAsync(id, "33.02, -96.699");

        Assert.Equal((1, 0), ((await FillAsync()) is var result ? result.Filled : -1, result.Unreadable));

        Assert.Equal((33.02, -96.699, CoordinateSources.Legacy, "33.02,-96.699", false), Point(await ReadAsync(id)));
    }

    /// <summary>An older version of the program clears the text of a marked location: nothing is left for a person to look at.</summary>
    [Fact]
    public async Task A_marked_location_whose_text_was_cleared_since_loses_its_mark()
    {
        var id = await OldLocationAsync("past the 2nd gate");
        var stays = await OldLocationAsync("behind the barn");
        await FillAsync();
        await SetTextAsync(id, null);
        var version = (await RecordAsync(id)).ContentVersion;

        var result = await FillAsync();

        Assert.Equal((1, 1), (result.Unmarked, result.Changed));
        Assert.Equal((null, null, null, null, false), Point(await ReadAsync(id)));
        Assert.Equal(version, (await RecordAsync(id)).ContentVersion);
        Assert.Equal((null, null, null, "behind the barn", true), Point(await ReadAsync(stays)));
        Assert.Equal(0, (await FillAsync()).Changed);
    }

    [Fact]
    public async Task The_fill_is_one_maintenance_row_and_no_change_of_anybodys()
    {
        var id = await OldLocationAsync("33.02, -96.699");
        await OldLocationAsync("past the 2nd gate");
        var before = await RecordAsync(id);
        await using var db = CreateDb();
        var (outbox, audit) = (await db.OutboxMessages.CountAsync(), await db.AuditLogReadModels.IgnoreQueryFilters().CountAsync());

        await LocationCoordinatesBackfill.RunAsync(Provider, _log);
        await LocationCoordinatesBackfill.RunAsync(Provider, _log);

        var row = Assert.Single(await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(r => r.ActionType == IntegrityActions.MaintenanceUpdate).ToListAsync());
        Assert.Equal((AuditCategories.Integrity, nameof(LocationCoordinatesBackfill), (Guid?)null), (row.Category, row.EventType, row.JurisdictionId));
        Assert.Contains("\"filled\":1", row.Payload);
        Assert.Contains("\"unreadable\":1", row.Payload);
        Assert.Equal(outbox, await db.OutboxMessages.CountAsync());
        Assert.Equal(audit + 1, await db.AuditLogReadModels.IgnoreQueryFilters().CountAsync());
        var after = await RecordAsync(id);
        Assert.Equal((before.ModifiedAt, before.ModifiedBy, before.Version), (after.ModifiedAt, after.ModifiedBy, after.Version));
    }

    [Fact]
    public async Task The_service_waits_for_the_host_to_start()
    {
        var id = await OldLocationAsync("33.02, -96.699");
        var lifetime = new Lifetime();
        using var service = new LocationBackfillService(Provider, lifetime, new TypedLogger<LocationBackfillService>(_log));

        await service.StartAsync(CancellationToken.None);
        Assert.False(service.ExecuteTask!.IsCompleted);
        Assert.Null((await RecordAsync(id)).Latitude);

        lifetime.Start();
        await service.ExecuteTask.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(33.02, (await RecordAsync(id)).Latitude);
        Assert.DoesNotContain(_log.Entries, e => e.Level >= LogLevel.Error);
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_shutdown_is_no_error()
    {
        await OldLocationAsync("33.02, -96.699");

        await LocationCoordinatesBackfill.RunAsync(Provider, _log, cancellationToken: new CancellationToken(canceled: true));

        Assert.Contains(_log.Entries, e => e.Level == LogLevel.Information && e.Message.Contains("stopped at shutdown"));
        Assert.DoesNotContain(_log.Entries, e => e.Level >= LogLevel.Error);
    }

    /// <summary>
    /// Its batches are saved as it goes, so what a stopped run changed is on the audit log too: stopped between two batches, or while the
    /// locations of one that failed are written one at a time.
    /// </summary>
    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 2)]
    public async Task A_run_that_is_stopped_says_what_it_changed(int batchSize, int stopsAtWarning)
    {
        var first = await OldLocationAsync("33.02, -96.699");
        await OldLocationAsync("stop here");
        var last = await OldLocationAsync("33.03, -96.7");
        await using var db = CreateDb();
        await db.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER stop BEFORE UPDATE ON Locations WHEN OLD.Coordinates = 'stop here' BEGIN SELECT RAISE(ABORT, 'stop'); END;");
        using var stopping = new CancellationTokenSource();
        var warnings = 0;
        var log = new WarningLogger(_log, () =>
        {
            if (++warnings == stopsAtWarning)
                stopping.Cancel();
        });

        await LocationCoordinatesBackfill.RunAsync(Provider, log, batchSize, stopping.Token);

        Assert.Equal((33.02, (double?)null), ((await RecordAsync(first)).Latitude, (await RecordAsync(last)).Latitude));
        var row = Assert.Single(await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(r => r.ActionType == IntegrityActions.MaintenanceUpdate).ToListAsync());
        Assert.Contains("\"filled\":1", row.Payload);
        Assert.Contains(_log.Entries, e => e.Message.Contains("stopped at shutdown"));
    }

    private async Task<LocationDto> CreateAsync(CreateLocationCommand command)
    {
        var number = await Send(command);
        await using var db = CreateDb();
        return (await Send(new GetLocationByIdQuery(await db.Locations.Where(l => l.RecordNumber == number).Select(l => l.Id).SingleAsync())))!;
    }

    private sealed class Editor(Guid userId) : Modules.Records.Domain.Abstractions.IModificationContext
    {
        public Guid UserId => userId;
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }

    private sealed class Lifetime : IHostApplicationLifetime
    {
        private readonly CancellationTokenSource _started = new();
        public CancellationToken ApplicationStarted => _started.Token;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void Start() => _started.Cancel();
        public void StopApplication() { }
    }

    /// <summary>Does <paramref name="onWarning"/> at each warning.</summary>
    private sealed class WarningLogger(ILogger inner, Action onWarning) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);
        public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            inner.Log(logLevel, eventId, state, exception, formatter);
            if (logLevel == LogLevel.Warning)
                onWarning();
        }
    }

    private sealed class TypedLogger<T>(ILogger inner) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);
        public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => inner.Log(logLevel, eventId, state, exception, formatter);
    }
}
