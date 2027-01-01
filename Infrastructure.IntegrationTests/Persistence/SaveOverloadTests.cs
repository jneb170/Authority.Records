using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Persistence;

/// <summary>
/// <see cref="AppDbContext"/> saves through <c>SaveChanges()</c> and <c>SaveChangesAsync(CancellationToken)</c>, which run its
/// pipeline: the evidence append-only guard, the review freeze, the change and outbox rows, the custody digests, the restriction
/// stamping and the dispatch. EF Core's overloads that take <c>acceptAllChangesOnSuccess</c> would write past all of it, so the
/// context refuses them before anything is written; its own write calls the base class's overload directly, so refusing them
/// leaves the ordinary saves as they were.
/// </summary>
public sealed class SaveOverloadTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly DbContextOptions<SqliteTestAppDbContext> _options;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();

    public SaveOverloadTests()
    {
        _connection.Open();
        _options = new DbContextOptionsBuilder<SqliteTestAppDbContext>().UseSqlite(_connection).Options;
        using var db = Context(new RecordingDispatcher());
        db.Database.EnsureCreated();
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task An_overload_that_takes_acceptAllChangesOnSuccess_is_refused_and_writes_nothing(bool async, bool acceptAll)
    {
        var dispatched = new RecordingDispatcher();
        await using (var db = Context(dispatched))
        {
            var vehicle = NewVehicle();
            db.Vehicles.Add(vehicle);

            var refused = async
                ? await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(acceptAll, CancellationToken.None))
                : Assert.Throws<InvalidOperationException>(() => db.SaveChanges(acceptAll));

            Assert.Contains("acceptAllChangesOnSuccess", refused.Message);
            // Nothing of the save happened: the vehicle is still to be added, and its event still to be written.
            Assert.Equal(EntityState.Added, db.Entry(vehicle).State);
            Assert.IsType<VehicleCreatedDomainEvent>(Assert.Single(vehicle.DomainEvents));
        }

        await using var read = Context(new RecordingDispatcher());
        Assert.Equal(0, await read.Vehicles.IgnoreQueryFilters().CountAsync());
        Assert.Equal(0, await read.AuditLogReadModels.IgnoreQueryFilters().CountAsync());
        Assert.Equal(0, await read.OutboxMessages.IgnoreQueryFilters().CountAsync());
        Assert.Empty(dispatched.Events);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_ordinary_saves_still_write_the_change_and_outbox_rows_and_dispatch_the_event(bool async)
    {
        var dispatched = new RecordingDispatcher();
        Guid vehicleId;
        Guid eventId;
        await using (var db = Context(dispatched))
        {
            var vehicle = NewVehicle();
            vehicleId = vehicle.Id;
            eventId = Assert.Single(vehicle.DomainEvents).EventId;
            db.Vehicles.Add(vehicle);

            var written = async ? await db.SaveChangesAsync(CancellationToken.None) : db.SaveChanges();

            Assert.True(written > 0);
            Assert.Empty(vehicle.DomainEvents);
        }

        var delivered = Assert.IsType<VehicleCreatedDomainEvent>(Assert.Single(dispatched.Events));
        Assert.Equal(eventId, delivered.EventId);

        await using var read = Context(new RecordingDispatcher());
        Assert.Equal(vehicleId, Assert.Single(await read.Vehicles.IgnoreQueryFilters().Select(v => v.Id).ToListAsync()));
        var changeRow = Assert.Single(await read.AuditLogReadModels.IgnoreQueryFilters().ToListAsync());
        Assert.Equal(eventId, changeRow.EventId);
        Assert.Equal(vehicleId, changeRow.AggregateId);
        Assert.Equal(_userId, changeRow.UserId);
        var outbox = Assert.Single(await read.OutboxMessages.IgnoreQueryFilters().ToListAsync());
        Assert.Equal(vehicleId, outbox.AggregateId);
        // Delivered in process, so marked: the outbox processor has nothing left to send.
        Assert.NotNull(outbox.ProcessedOnUtc);
    }

    public void Dispose() => _connection.Dispose();

    private Vehicle NewVehicle() =>
        new(_jurisdictionId, _agencyId, new VehicleDetails { VinState = VehicleVinStates.Unknown, MakeCode = "HOND" }, DateTime.UtcNow.Date);

    private SqliteTestAppDbContext Context(RecordingDispatcher dispatcher) =>
        new(_options, new Tenant(_jurisdictionId, _agencyId, _userId), dispatcher);

    private sealed class RecordingDispatcher : IDomainEventDispatcher
    {
        public List<IDomainEvent> Events { get; } = [];

        public Task DispatchAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
        {
            Events.Add(domainEvent);
            return Task.CompletedTask;
        }

        public Task DispatchAsync(IEnumerable<IDomainEvent> domainEvents, CancellationToken cancellationToken = default)
        {
            Events.AddRange(domainEvents);
            return Task.CompletedTask;
        }
    }

    private sealed class Tenant(Guid jurisdictionId, Guid agencyId, Guid userId) : ITenantProvider
    {
        public Guid GetJurisdictionId() => jurisdictionId;
        public Guid GetAgencyId() => agencyId;
        public Guid GetUserId() => userId;
        public void SetJurisdictionId(Guid jurisdictionId) => throw new NotSupportedException();
    }
}
