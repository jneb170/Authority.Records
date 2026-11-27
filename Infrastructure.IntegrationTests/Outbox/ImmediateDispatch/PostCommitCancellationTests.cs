using System.Runtime.CompilerServices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Queries.SearchIncidents;
using Modules.Records.Application.ReadModels;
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

namespace Infrastructure.IntegrationTests.Outbox.ImmediateDispatch;

/// <summary>
/// A save's transaction has committed, and then its caller's token is cancelled: a browser aborting its fetch (a
/// navigation, a cancelled query, a closed tab) or a proxy timing out. The in-process dispatch that brings the read
/// models up to date runs after the commit, so it must not be cancellable by that token: the record is saved, and
/// a search, list or count that reads the projection must show it when the call returns, not only after the outbox
/// processor's next pass. Wired as production wires it: a transient <see cref="AppDbContext"/> per handler, the real
/// MediatR dispatcher and the real projection handlers.
/// </summary>
public sealed class PostCommitCancellationTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly CancelAfterCommit _cancelAfterCommit = new();
    private readonly MisbehaveOnce _misbehaveOnce = new();
    private readonly SwitchableMaintenanceOptions _maintenance = new();
    private static readonly TimeSpan DispatchTimeout = TimeSpan.FromSeconds(2);
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();

    public PostCommitCancellationTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        // Transient, as AddInfrastructure registers it: each projection handler saves through a context of its own.
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(
            o => o.UseSqlite(_connection).AddInterceptors(_cancelAfterCommit),
            ServiceLifetime.Transient);
        services.AddTransient<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<ITenantProvider>(_ => new FixedTenant(_jurisdictionId, _agencyId, _userId));
        services.AddScoped<IModificationContext>(_ => new UserModificationContext(_userId));
        services.AddScoped<ICurrentUserContext, TestCurrentUser>();
        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        services.AddSingleton<IUserLookupService>(new TestUserNames(new Dictionary<Guid, string>()));
        services.AddScoped<IncidentFactory>(); // AddApplication() does not register domain factories
        // Before the application's handlers, so it runs first and its failure skips the projection of that event.
        services.AddSingleton<INotificationHandler<IncidentCreatedDomainEvent>>(_misbehaveOnce);
        services.AddApplication();
        // The outbox processor's next pass, as the host runs it.
        services.AddSingleton(new DomainEventTypeRegistry(typeof(IDomainEvent).Assembly));
        services.AddSingleton<IApplicationActivityTracker, ApplicationActivityTracker>();
        // The production defaults; a test that needs another value switches it before its save.
        services.AddSingleton<IOptions<ApplicationMaintenanceOptions>>(_maintenance);
        services.AddScoped<DeadLetterQueueWriter>();
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Database.EnsureCreated();
    }

    [Fact]
    public async Task A_save_whose_caller_cancels_after_the_commit_still_updates_the_read_model()
    {
        var incident = NewIncident("Cancelled after commit");
        using var request = new CancellationTokenSource();
        // The moment the save's own transaction commits, the caller gives up.
        _cancelAfterCommit.Arm(request, context => context.ChangeTracker.Entries<Incident>().Any(e => e.State == EntityState.Added));

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Incidents.Add(incident);
            // The write committed, so the save reports success whatever the caller did afterwards.
            await db.SaveChangesAsync(request.Token);
        }

        Assert.True(request.IsCancellationRequested, "the caller's token was cancelled after the commit");
        Assert.True(await IncidentWasSavedAsync(incident.Id));
        Assert.True(await ReadModelExistsAsync(incident.Id), "the read model is current when the save returns");
    }

    [Fact]
    public async Task A_cancel_during_the_dispatch_does_not_skip_the_later_events_of_the_same_save()
    {
        var first = NewIncident("First of two");
        var second = NewIncident("Second of two");
        using var request = new CancellationTokenSource();
        // The first event's projection has saved its row, and then the caller gives up: the dispatch is part-way.
        _cancelAfterCommit.Arm(request, context => context.ChangeTracker.Entries<IncidentReadModel>().Any(e => e.State == EntityState.Added));

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Incidents.Add(first);
            db.Incidents.Add(second);
            await db.SaveChangesAsync(request.Token);
        }

        Assert.True(request.IsCancellationRequested, "the caller's token was cancelled during the dispatch");
        Assert.True(await ReadModelExistsAsync(first.Id));
        Assert.True(await ReadModelExistsAsync(second.Id), "the event after the cancel was dispatched too");
    }

    [Fact]
    public async Task An_incident_created_through_the_pipeline_by_a_caller_who_then_aborts_is_found_by_the_search()
    {
        var description = $"Aborted create {Guid.NewGuid():N}";
        using var request = new CancellationTokenSource();
        _cancelAfterCommit.Arm(request, context => context.ChangeTracker.Entries<Incident>().Any(e => e.State == EntityState.Added));

        using (var scope = _provider.CreateScope())
        {
            TestReportApproval.OpenReportsWithoutReview(
                scope.ServiceProvider.GetRequiredService<AppDbContext>(), _jurisdictionId, _agencyId);
            // Whether the pipeline then reports the abort or the record number is for the caller, who has gone.
            var thrown = await Record.ExceptionAsync(() => scope.ServiceProvider.GetRequiredService<ISender>().Send(
                new CreateIncidentCommand(new IncidentDetails { IncidentNum = "", LocalNum = "", Description = description }), request.Token));
            Assert.True(request.IsCancellationRequested, $"the caller's token was cancelled after the commit ({thrown})");
        }

        using var search = _provider.CreateScope();
        var page = await search.ServiceProvider.GetRequiredService<ISender>().Send(new SearchIncidentsQuery(description));
        Assert.Single(page.Page.Items);
    }

    [Fact]
    public async Task An_event_whose_handler_fails_leaves_it_and_the_later_events_to_the_outbox_which_delivers_them()
    {
        var failing = NewIncident("Its handler fails once");
        var next = NewIncident("After the failure");
        _misbehaveOnce.Fail(failing.Id);

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Incidents.Add(failing);
            db.Incidents.Add(next);
            await db.SaveChangesAsync();
        }

        // Left in order for the outbox: a later event's handler may read what the failed one should have written.
        Assert.False(await ReadModelExistsAsync(failing.Id), "the failed event waits for the outbox");
        Assert.False(await ReadModelExistsAsync(next.Id), "so does the event after it");
        using (var scope = _provider.CreateScope())
        {
            var messages = await scope.ServiceProvider.GetRequiredService<AppDbContext>().OutboxMessages
                .Where(m => m.AggregateId == failing.Id || m.AggregateId == next.Id)
                .ToListAsync();
            Assert.Equal(2, messages.Count);
            Assert.All(messages, m => Assert.Null(m.ProcessedOnUtc)); // never marked done by the immediate dispatch
        }

        await RunOutboxPassAsync();

        Assert.True(await ReadModelExistsAsync(failing.Id), "the outbox's next pass delivers the failed event");
        Assert.True(await ReadModelExistsAsync(next.Id), "and the one after it");
    }

    [Fact]
    public async Task A_handler_that_hangs_is_given_up_on_at_the_dispatch_timeout_and_the_outbox_delivers_its_event()
    {
        var hanging = NewIncident("Its handler hangs once");
        _misbehaveOnce.Hang(hanging.Id);
        // A short timeout, so the test does not wait the production 30 s; only this test's save uses it.
        _maintenance.Value = new ApplicationMaintenanceOptions { ImmediateDispatchTimeout = DispatchTimeout };
        var watch = System.Diagnostics.Stopwatch.StartNew();

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Incidents.Add(hanging);
            // No caller token at all, as a Blazor page sends: only the dispatch's own timeout can end the wait.
            var save = db.SaveChangesAsync(CancellationToken.None);
            var finished = await Task.WhenAny(save, Task.Delay(DispatchTimeout + TimeSpan.FromSeconds(20)));
            Assert.True(finished == save, "the save returned: the dispatch gave up on the hanging handler");
            await save;
        }

        watch.Stop();
        Assert.True(watch.Elapsed >= DispatchTimeout, $"the dispatch waited for its timeout ({watch.Elapsed})");
        Assert.True(_misbehaveOnce.HangWasCancelled, "the hanging handler's token was the dispatch's own, and it fired");
        Assert.False(await ReadModelExistsAsync(hanging.Id), "the timed-out event waits for the outbox");

        await RunOutboxPassAsync();

        Assert.True(await ReadModelExistsAsync(hanging.Id), "the outbox's next pass delivers it");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(int.MaxValue)] // about 68 years, meant as "no timeout": longer than any token source takes
    public async Task A_timeout_out_of_range_is_corrected_and_the_save_still_projects(int seconds)
    {
        var incident = NewIncident("Misconfigured timeout");
        _maintenance.Value = new ApplicationMaintenanceOptions { ImmediateDispatchTimeout = TimeSpan.FromSeconds(seconds) };

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Incidents.Add(incident);
            await db.SaveChangesAsync();
        }

        Assert.True(await ReadModelExistsAsync(incident.Id), "the dispatch ran with a usable timeout");
    }

    [Fact]
    public async Task An_event_the_immediate_dispatch_delivered_is_marked_processed_and_not_delivered_again()
    {
        var incident = NewIncident("Delivered once");
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Incidents.Add(incident);
            await db.SaveChangesAsync();
        }

        using var check = _provider.CreateScope();
        var message = await check.ServiceProvider.GetRequiredService<AppDbContext>().OutboxMessages.AsNoTracking()
            .SingleAsync(m => m.AggregateId == incident.Id);
        Assert.NotNull(message.ProcessedOnUtc);
        Assert.True(await ReadModelExistsAsync(incident.Id));
    }

    private Task RunOutboxPassAsync() => new OutboxProcessor(
        _provider,
        _provider.GetRequiredService<DomainEventTypeRegistry>(),
        _provider.GetRequiredService<IApplicationActivityTracker>(),
        _provider.GetRequiredService<IOptions<ApplicationMaintenanceOptions>>(),
        NullLogger<OutboxProcessor>.Instance).ProcessOutboxMessages(CancellationToken.None);

    private Incident NewIncident(string description) => new IncidentFactory().Create(new CreateIncidentRequest
    {
        JurisdictionId = _jurisdictionId,
        AgencyId = _agencyId,
        Details = new IncidentDetails { IncidentNum = $"INC-{Guid.NewGuid():N}"[..20], LocalNum = "", Description = description }
    });

    private async Task<bool> IncidentWasSavedAsync(Guid id)
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Incidents.AnyAsync(i => i.Id == id);
    }

    private async Task<bool> ReadModelExistsAsync(Guid id)
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().IncidentReadModels.AnyAsync(i => i.Id == id);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    /// <summary>
    /// Cancels a caller's token once, right after the commit of the first save that <c>when</c> picks: after the
    /// transaction, before anything that follows it in <see cref="AppDbContext.SaveChangesAsync"/>.
    /// </summary>
    private sealed class CancelAfterCommit : SaveChangesInterceptor
    {
        private readonly ConditionalWeakTable<DbContext, object> _picked = new();
        private CancellationTokenSource? _target;
        private Func<DbContext, bool>? _when;

        public void Arm(CancellationTokenSource target, Func<DbContext, bool> when)
        {
            _target = target;
            _when = when;
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (_target is not null && _when is not null && eventData.Context is { } context && _when(context))
                _picked.AddOrUpdate(context, new object());
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }

        public override ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context is { } context && _picked.TryGetValue(context, out _))
            {
                _picked.Remove(context);
                var target = _target;
                _target = null;
                _when = null;
                target?.Cancel();
            }
            return base.SavedChangesAsync(eventData, result, cancellationToken);
        }
    }

    /// <summary>
    /// Spoils the first delivery of one incident's creation: fails it, as a handler bug would, or hangs until its token
    /// is cancelled, as a handler waiting on a locked database would.
    /// </summary>
    private sealed class MisbehaveOnce : INotificationHandler<IncidentCreatedDomainEvent>
    {
        private Guid? _target;
        private bool _hang;

        public bool HangWasCancelled { get; private set; }

        public void Fail(Guid incidentId) => (_target, _hang) = (incidentId, false);

        public void Hang(Guid incidentId) => (_target, _hang) = (incidentId, true);

        public async Task Handle(IncidentCreatedDomainEvent notification, CancellationToken cancellationToken)
        {
            if (_target is not { } target || notification.IncidentId != target)
                return;
            _target = null;
            if (!_hang)
                throw new InvalidOperationException("Simulated projection failure.");
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                HangWasCancelled = true;
                throw;
            }
        }
    }

    /// <summary>The maintenance options every context of the test reads when it is created; a test may replace them.</summary>
    private sealed class SwitchableMaintenanceOptions : IOptions<ApplicationMaintenanceOptions>
    {
        public ApplicationMaintenanceOptions Value { get; set; } = new();
    }

    private sealed class FixedTenant(Guid jurisdiction, Guid agency, Guid user) : ITenantProvider
    {
        public Guid GetAgencyId() => agency;
        public Guid GetJurisdictionId() => jurisdiction;
        public Guid GetUserId() => user;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }
}
