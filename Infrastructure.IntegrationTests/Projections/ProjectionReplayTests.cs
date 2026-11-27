using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Maintenance;
using Shared.Infrastructure.Outbox;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Projections;

/// <summary>
/// The outbox processor delivers every event again after its save, the ones the immediate dispatch already projected
/// included, in <c>OccurredOnUtc</c> order and some time later. A projection must therefore be safe to run late and out
/// of order: delivering an older event after a newer one has been projected must not put older content back into the
/// read model. If it did, a read in between shows old content beside the record's current version, and a save made
/// from that read overwrites the newer save (seen in the Names track's trace, 2026-11-27).
/// </summary>
public sealed class ProjectionReplayTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();

    public ProjectionReplayTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(o => o.UseSqlite(_connection), ServiceLifetime.Transient);
        services.AddTransient<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<ITenantProvider>(_ => new FixedTenant(_jurisdictionId, _agencyId, _userId));
        services.AddScoped<IModificationContext>(_ => new UserModificationContext(_userId));
        services.AddScoped<ICurrentUserContext, TestCurrentUser>();
        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        services.AddSingleton<IUserLookupService>(new TestUserNames(new Dictionary<Guid, string>()));
        services.AddApplication();
        services.AddSingleton(new DomainEventTypeRegistry(typeof(IDomainEvent).Assembly));
        services.AddSingleton<IApplicationActivityTracker, ApplicationActivityTracker>();
        services.AddSingleton(Options.Create(new ApplicationMaintenanceOptions()));
        services.AddScoped<DeadLetterQueueWriter>();
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task An_incident_details_event_delivered_again_after_a_newer_save_leaves_the_newer_content()
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = _jurisdictionId,
            AgencyId = _agencyId,
            Details = Details("First"),
        });
        await SaveAsync(db => db.Incidents.Add(incident));
        await SaveAsync(async db => (await db.Incidents.SingleAsync(i => i.Id == incident.Id))
            .UpdateDetails(Details("Second"), null, new UserModificationContext(_userId)));
        await SaveAsync(async db => (await db.Incidents.SingleAsync(i => i.Id == incident.Id))
            .UpdateDetails(Details("Third"), null, new UserModificationContext(_userId)));
        Assert.Equal("Third", await IncidentReadModelDescriptionAsync(incident.Id));

        // The outbox's routine pass reaches the first update after the second was projected.
        await RedeliverAsync<IncidentDetailsUpdatedDomainEvent>(incident.Id, nth: 0);

        Assert.Equal("Third", await IncidentReadModelDescriptionAsync(incident.Id));
    }

    private static IncidentDetails Details(string description) =>
        new() { IncidentNum = "INC-REPLAY", LocalNum = "", Description = description };

    private async Task<string?> IncidentReadModelDescriptionAsync(Guid id)
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().IncidentReadModels
            .Where(i => i.Id == id).Select(i => i.Description).SingleAsync();
    }

    private async Task SaveAsync(Action<AppDbContext> change) => await SaveAsync(db => { change(db); return Task.CompletedTask; });

    private async Task SaveAsync(Func<AppDbContext, Task> change)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await change(db);
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Has the outbox processor deliver one stored event again (the <paramref name="nth"/> event of its type for the
    /// aggregate, oldest first) after newer saves were projected: what a process that stopped between a commit and
    /// marking its events delivered leaves, and what the processor did for every event before it skipped delivered ones.
    /// </summary>
    private async Task RedeliverAsync<TEvent>(Guid aggregateId, int nth)
    {
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var type = typeof(TEvent).Name;
            var target = (await db.OutboxMessages.Where(m => m.AggregateId == aggregateId).OrderBy(m => m.OccurredOnUtc).ToListAsync())
                .Where(m => m.Type.Contains(type)).ElementAt(nth);
            db.Entry(target).Property(m => m.ProcessedOnUtc).CurrentValue = null;
            await db.SaveChangesAsync();
        }

        await new OutboxProcessor(
            _provider,
            _provider.GetRequiredService<DomainEventTypeRegistry>(),
            _provider.GetRequiredService<IApplicationActivityTracker>(),
            _provider.GetRequiredService<IOptions<ApplicationMaintenanceOptions>>(),
            NullLogger<OutboxProcessor>.Instance).ProcessOutboxMessages(CancellationToken.None);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    private sealed class FixedTenant(Guid jurisdiction, Guid agency, Guid user) : ITenantProvider
    {
        public Guid GetAgencyId() => agency;
        public Guid GetJurisdictionId() => jurisdiction;
        public Guid GetUserId() => user;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }
}
