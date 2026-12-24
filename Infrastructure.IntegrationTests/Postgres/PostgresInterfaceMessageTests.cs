using System.Text;
using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.Interfaces;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1G.0 PR 2 on PostgreSQL, which production runs and the pipeline tests do not: the message store's unique source
/// identifier, two workers claiming one message at once, and the worker's and the cleaner's queries (the waiting list, the
/// repeat by digest, the bulk deletes) as PostgreSQL runs them.
/// </summary>
public sealed class PostgresInterfaceMessageTests : IDisposable
{
    private static readonly Guid Admin = Guid.NewGuid();
    private readonly PostgresTestDatabase? _database;
    private readonly TestFieldKeys _keys = new();
    private readonly MovableClock _time = new(new DateTimeOffset(2026, 12, 21, 18, 0, 0, TimeSpan.Zero));
    private readonly ServiceProvider? _services;

    public PostgresInterfaceMessageTests()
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

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(_time);
        services.AddTransient(_ => _database.CreateAppContext());
        services.AddTransient<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<ITenantProvider>(_ => new TestTenantProvider(_database.TenantId, _database.AgencyId));
        services.AddInterfaceConnectors();
        services.AddSingleton(_keys.Protector);
        services.AddSingleton<IUserDirectory>(new EmptyUserDirectory());
        _services = services.BuildServiceProvider();
    }

    private PostgresTestDatabase Database => _database!;

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    public void Dispose()
    {
        _services?.Dispose();
        _keys.Dispose();
        _database?.Dispose();
    }

    [PostgresFact]
    public async Task A_source_identifier_is_received_once_per_connection_and_mode()
    {
        var connection = await ConnectionAsync();

        var first = await ReceiveAsync(connection, "One", "CAD-1");
        var again = await ReceiveAsync(connection, "One", "CAD-1");
        Assert.True(again.AlreadyHad);
        Assert.Equal(first.MessageId, again.MessageId);
        var reused = await Assert.ThrowsAsync<InterfaceMessageIdReusedException>(() => ReceiveAsync(connection, "Two", "CAD-1"));
        Assert.Equal(first.MessageId, reused.FirstMessageId);

        // Sources that give no identifier are any number.
        await ReceiveAsync(connection, "Three", null);
        await ReceiveAsync(connection, "Four", null);

        // The index itself refuses a second row the store's look-up missed (two hand-overs at once), in the same mode only.
        await using (var db = Database.CreateAppContext())
        {
            db.InterfaceMessages.Add(Message(connection, "CAD-1", testMode: true));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
        await using (var db = Database.CreateAppContext())
        {
            db.InterfaceMessages.Add(Message(connection, "CAD-1", testMode: false));
            await db.SaveChangesAsync();
        }

        await using var read = Database.CreateAppContext();
        Assert.Equal(4, await read.InterfaceMessages.IgnoreQueryFilters().CountAsync(m => m.ConnectionId == connection.Id));
    }

    [PostgresFact]
    public async Task One_source_identifier_handed_in_several_times_at_once_is_stored_once_on_postgres()
    {
        var connection = await ConnectionAsync();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var handovers = Enumerable.Range(0, 6).Select(async _ =>
        {
            await start.Task;
            return await ReceiveAsync(connection, "One call, sent again and again", "CAD-RACE");
        }).ToList();
        start.SetResult();
        var receipts = await Task.WhenAll(handovers).WaitAsync(TimeSpan.FromMinutes(1));

        // Whichever lost (the look-up or the unique index), each answers with the one message stored.
        Assert.Single(receipts, r => !r.AlreadyHad);
        Assert.Single(receipts.Select(r => r.MessageId).Distinct());
        await using var read = Database.CreateAppContext();
        Assert.Equal(1, await read.InterfaceMessages.IgnoreQueryFilters().CountAsync(m => m.ConnectionId == connection.Id));
        Assert.Equal(1, await read.InterfaceMessageContents.CountAsync());
    }

    [PostgresFact]
    public async Task One_source_identifier_with_other_content_each_time_is_stored_once_and_refused_to_the_rest_on_postgres()
    {
        var connection = await ConnectionAsync();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var handovers = Enumerable.Range(0, 6).Select(async i =>
        {
            await start.Task;
            try
            {
                return (Stored: (await ReceiveAsync(connection, $"Update {i}", "CAD-RACE")).MessageId, First: Guid.Empty);
            }
            catch (InterfaceMessageIdReusedException reused)
            {
                return (Stored: Guid.Empty, First: reused.FirstMessageId);
            }
        }).ToList();
        start.SetResult();
        var answers = await Task.WhenAll(handovers).WaitAsync(TimeSpan.FromMinutes(1));

        // None is told that its update was had already: the one stored is another's.
        var stored = Assert.Single(answers, a => a.Stored != Guid.Empty).Stored;
        Assert.All(answers.Where(a => a.Stored == Guid.Empty), a => Assert.Equal(stored, a.First));
        await using var read = Database.CreateAppContext();
        Assert.Equal(1, await read.InterfaceMessages.IgnoreQueryFilters().CountAsync(m => m.ConnectionId == connection.Id));
    }

    [PostgresFact]
    public async Task Two_workers_claiming_one_message_at_once_conflict_on_postgres()
    {
        var connection = await ConnectionAsync();
        var id = (await ReceiveAsync(connection, "One", "CAD-1")).MessageId;

        await using (var first = Database.CreateAppContext())
        await using (var second = Database.CreateAppContext())
        {
            var a = await first.InterfaceMessages.SingleAsync(m => m.Id == id);
            var b = await second.InterfaceMessages.SingleAsync(m => m.Id == id);
            Assert.True(a.Claim(Now, 10));
            await first.SaveChangesAsync();

            Assert.True(b.Claim(Now, 10));
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
        }

        await using var read = Database.CreateAppContext();
        Assert.Equal(1, (await read.InterfaceMessages.SingleAsync(m => m.Id == id)).Attempts);
    }

    [PostgresFact]
    public async Task Two_workers_at_once_give_each_message_one_try_on_postgres()
    {
        var connection = await ConnectionAsync();
        var ids = new List<Guid>();
        for (var i = 0; i < 20; i++)
            ids.Add((await ReceiveAsync(connection, $"Message {i}", $"CAD-{i}")).MessageId);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var passes = new[] { Worker(), Worker() }.Select(async worker =>
        {
            await start.Task;
            return await worker.RunOnceAsync(CancellationToken.None);
        }).ToList();
        start.SetResult();
        var done = await Task.WhenAll(passes).WaitAsync(TimeSpan.FromMinutes(2));

        // Each message reached its outcome once, by one worker: the other's claim was refused by the row version.
        Assert.Equal(ids.Count, done.Sum());
        await using var read = Database.CreateAppContext();
        var messages = await read.InterfaceMessages.IgnoreQueryFilters().AsNoTracking().Include(m => m.AttemptHistory)
            .Where(m => ids.Contains(m.Id)).ToListAsync();
        Assert.All(messages, m =>
        {
            Assert.Equal(InterfaceMessageOutcome.Held, m.Outcome);
            Assert.Equal(1, m.Attempts);
            Assert.Single(m.AttemptHistory);
        });
    }

    [PostgresFact]
    public async Task The_worker_takes_the_oldest_first_finds_repeats_and_the_cleaner_clears_on_postgres()
    {
        var connection = await ConnectionAsync();
        var oldest = (await ReceiveAsync(connection, "Same", null)).MessageId;
        _time.Advance(TimeSpan.FromSeconds(1));
        var repeat = (await ReceiveAsync(connection, "Same", null)).MessageId;
        _time.Advance(TimeSpan.FromSeconds(1));
        var newest = (await ReceiveAsync(connection, "Other", "CAD-3")).MessageId;

        Assert.Equal(2, await Worker(batchSize: 2).RunOnceAsync(CancellationToken.None));
        Assert.Equal(InterfaceMessageOutcome.Held, (await MessageAsync(oldest)).Outcome);
        var duplicate = await MessageAsync(repeat);
        Assert.Equal((InterfaceMessageOutcome.Duplicate, (Guid?)oldest), (duplicate.Outcome, duplicate.DuplicateOfMessageId));
        Assert.Equal(InterfaceMessageOutcome.Waiting, (await MessageAsync(newest)).Outcome);
        Assert.Equal(1, await Worker(batchSize: 2).RunOnceAsync(CancellationToken.None));
        Assert.Equal(InterfaceMessageOutcome.Held, (await MessageAsync(newest)).Outcome);

        // The connection was in test: after 7 days its messages go whole, content and tries with them.
        _time.Advance(InterfaceMessage.TestMessagesKept + TimeSpan.FromMinutes(1));
        var cleaner = new InterfaceContentCleaner(_services!, new StartedLifetime(), Options.Create(new InterfaceContentCleanerOptions()), _time,
            NullLogger<InterfaceContentCleaner>.Instance);
        Assert.Equal((0, 3), await cleaner.RunOnceAsync(CancellationToken.None));
        await using var read = Database.CreateAppContext();
        Assert.Equal(0, await read.InterfaceMessages.IgnoreQueryFilters().CountAsync());
        Assert.Equal(0, await read.InterfaceMessageContents.CountAsync());
        Assert.Equal(0, await read.Set<InterfaceMessageAttempt>().CountAsync());
    }

    [PostgresFact]
    public async Task The_cleaner_clears_live_content_after_the_period_and_keeps_the_message_on_postgres()
    {
        var connection = await ConnectionAsync(live: true);
        var id = (await ReceiveAsync(connection, "Live", "CAD-1")).MessageId;
        await Worker().RunOnceAsync(CancellationToken.None);

        _time.Advance(TimeSpan.FromDays(Modules.Records.Domain.Common.ConfigurationKeys.DefaultInterfaceContentDays) + TimeSpan.FromMinutes(1));
        var cleaner = new InterfaceContentCleaner(_services!, new StartedLifetime(), Options.Create(new InterfaceContentCleanerOptions()), _time,
            NullLogger<InterfaceContentCleaner>.Instance);
        Assert.Equal((1, 0), await cleaner.RunOnceAsync(CancellationToken.None));

        var message = await MessageAsync(id);
        Assert.Equal(InterfaceMessageOutcome.Held, message.Outcome);
        Assert.Equal(Now, message.ContentClearedUtc);
        await using var read = Database.CreateAppContext();
        Assert.False(await read.InterfaceMessageContents.AnyAsync(c => c.MessageId == id));
    }

    /// <summary>The message monitor's grouping, dates and "process again" (PR 9), as PostgreSQL runs them.</summary>
    [PostgresFact]
    public async Task The_monitor_groups_counts_and_sends_back_on_postgres()
    {
        var connection = await ConnectionAsync(live: true);
        foreach (var content in new[] { "One", "Two", "Three" })
            await ReceiveAsync(connection, content, null);
        await Worker().RunOnceAsync(CancellationToken.None);
        _time.Advance(TimeSpan.FromHours(7));
        await ReceiveAsync(connection, "Four", null);
        _time.Advance(TimeSpan.FromHours(3));

        var tenant = new TestTenantProvider(Database.TenantId, Database.AgencyId);
        await using var db = Database.CreateAppContext();
        async Task<IReadOnlyList<InterfaceMessageGroupDto>> GroupsAsync() =>
            await new GetInterfaceMessageGroupsHandler(db, tenant, _time).Handle(new GetInterfaceMessageGroupsQuery(), CancellationToken.None);
        var groups = await GroupsAsync();
        Assert.Equal([(InterfaceMessageOutcome.Held, 3, 3, 0), (InterfaceMessageOutcome.Waiting, 1, 0, 1)],
            groups.Select(g => (g.Outcome, g.Messages, g.CanProcessAgain, g.Late)));

        var registry = _services!.GetRequiredService<IInterfaceConnectorRegistry>();
        var alert = new GetInterfaceAlertHandler(
            db, tenant, registry, _keys.Protector, new FixedMonitor(new InterfaceHostOptions()), new InterfaceDeliveryWatch(), _time);
        var problem = Assert.Single((await alert.Handle(new GetInterfaceAlertQuery(), CancellationToken.None)).Problems);
        Assert.Equal((3, 0, 1, Now.AddHours(-10), Now.AddHours(-3)), (problem.Held, problem.Failed, problem.NotProcessed, problem.SinceUtc, problem.LatestUtc));

        // Noon on the 21st in Chicago, and 7 PM: 01:00 UTC on the 22nd.
        var day = new DateOnly(2026, 12, 21);
        var traffic = await new GetInterfaceTrafficHandler(db, tenant, registry, _time).Handle(new GetInterfaceTrafficQuery(connection.Id, day, day, ByHour: true), CancellationToken.None);
        Assert.Equal([(18, 3, 3, 0), (1, 1, 0, 1)], traffic.Rows.Select(r => (r.HourStartUtc!.Value.Hour, r.Received, r.Held, r.Waiting)));

        var page = await new GetInterfaceMessagesPageHandler(db, tenant, registry, _time)
            .Handle(new GetInterfaceMessagesPageQuery(ReasonKey: groups[0].ReasonKey, Day: day), CancellationToken.None);
        Assert.Equal((3, 3), (page.TotalCount, page.Items.Count));

        await using var write = Database.CreateAppContext();
        var again = await new ProcessInterfaceMessageGroupAgainHandler(write, new ActingAdmin(tenant), _time).Handle(
            new ProcessInterfaceMessageGroupAgainCommand(connection.Id, InterfaceMessageOutcome.Held, groups[0].HeldCause, groups[0].ReasonKey!), CancellationToken.None);
        Assert.Equal(new InterfaceProcessAgainDto(3, 0), again);
        Assert.Equal(4, Assert.Single(await GroupsAsync()).Messages);
        Assert.Equal(4, await Worker().RunOnceAsync(CancellationToken.None));
    }

    /// <summary>
    /// What happens to a cause between reading it and saving it is a conflict, and then nothing of it went: the connection was
    /// paused, or a colleague sent it back too.
    /// </summary>
    [PostgresFact]
    public Task Sending_a_cause_back_conflicts_with_a_pause_on_postgres() => ConflictsAsync(paused: true);

    [PostgresFact]
    public Task Two_people_sending_a_cause_back_at_once_conflict_on_postgres() => ConflictsAsync(paused: false);

    private async Task ConflictsAsync(bool paused)
    {
        var connection = await ConnectionAsync(live: true);
        await ReceiveAsync(connection, "Not read", "CAD-1");
        await using (var db = Database.CreateAppContext())
        {
            var held = await db.InterfaceMessages.SingleAsync();
            held.Claim(Now, 10);
            held.Hold(InterfaceHeldCause.Unreadable, "It cannot be read.", null, null, Now);
            using var engine = InterfaceEngineWork.Begin();
            await db.SaveChangesAsync();
        }
        var tenant = new ActingAdmin(new TestTenantProvider(Database.TenantId, Database.AgencyId));
        await using var reading = Database.CreateAppContext();
        var cause = Assert.Single(await new GetInterfaceMessageGroupsHandler(reading, tenant, _time).Handle(new GetInterfaceMessageGroupsQuery(), CancellationToken.None));
        var command = new ProcessInterfaceMessageGroupAgainCommand(connection.Id, InterfaceMessageOutcome.Held, cause.HeldCause, cause.ReasonKey!);

        // The handler asks the time once it has read everything, and saves after.
        var meanwhile = new Meanwhile(_time, () =>
        {
            using var other = Database.CreateAppContext();
            if (paused)
            {
                other.InterfaceConnections.Single(c => c.Id == connection.Id).Pause(Admin, Now);
                other.SaveChanges();
            }
            else
            {
                new ProcessInterfaceMessageGroupAgainHandler(other, tenant, _time).Handle(command, CancellationToken.None).GetAwaiter().GetResult();
            }
        });
        await using var write = Database.CreateAppContext();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() =>
            new ProcessInterfaceMessageGroupAgainHandler(write, tenant, meanwhile).Handle(command, CancellationToken.None));

        await using var after = Database.CreateAppContext();
        Assert.Equal(paused ? InterfaceMessageOutcome.Held : InterfaceMessageOutcome.Waiting, (await after.InterfaceMessages.SingleAsync()).Outcome);
    }

    private sealed class Meanwhile(TimeProvider clock, Action act) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            act();
            return clock.GetUtcNow();
        }
    }

    private InboundMessageWorker Worker(int batchSize = 50) => new(
        _services!, new StartedLifetime(), Options.Create(new InboundMessageWorkerOptions { BatchSize = batchSize }), _time,
        NullLogger<InboundMessageWorker>.Instance);

    private async Task<InterfaceConnection> ConnectionAsync(bool live = false)
    {
        var connection = InterfaceConnection.Create(Database.TenantId, Database.AgencyId, "loopback", "Bench", Admin, Now);
        connection.StartTesting([], Admin, Now);
        if (live)
            connection.Activate(new InterfaceActivation(false, InterfaceDestinationKind.OwnSystem, false, false, false, Admin,
                DateOnly.FromDateTime(Now), Now));
        await using var db = Database.CreateAppContext();
        db.InterfaceConnections.Add(connection);
        await db.SaveChangesAsync();
        return connection;
    }

    private async Task<InterfaceReceipt> ReceiveAsync(InterfaceConnection connection, string content, string? sourceId)
    {
        await using var db = Database.CreateAppContext();
        return await InterfaceMessageStore.ReceiveAsync(db, _keys.Protector, _services!.GetRequiredService<IInterfaceConnectorRegistry>(),
            connection, InterfaceMessageTypes.LoopbackTestIn, Encoding.UTF8.GetBytes(content), sourceId, InterfaceHandedInBy.Person(Admin),
            Now, CancellationToken.None);
    }

    private InterfaceMessage Message(InterfaceConnection connection, string sourceId, bool testMode) => InterfaceMessage.Receive(
        Database.TenantId, Database.AgencyId, connection.Id, InterfaceMessageTypes.LoopbackTestIn.Key, InterfaceMessageTypes.LoopbackTestIn.Version,
        testMode, Now, sourceId, new string('a', InterfaceMessage.DigestLength), null, Admin);

    private async Task<InterfaceMessage> MessageAsync(Guid id)
    {
        await using var db = Database.CreateAppContext();
        return await db.InterfaceMessages.IgnoreQueryFilters().AsNoTracking().SingleAsync(m => m.Id == id);
    }

    /// <summary>The database's agency, with a person signed in.</summary>
    private sealed class ActingAdmin(TestTenantProvider tenant) : ITenantProvider
    {
        public Guid GetJurisdictionId() => tenant.GetJurisdictionId();
        public Guid GetAgencyId() => tenant.GetAgencyId();
        public Guid GetUserId() => Admin;
        public void SetJurisdictionId(Guid jurisdictionId) => tenant.SetJurisdictionId(jurisdictionId);
    }

    private sealed class StartedLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => new(canceled: true);
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }

    private sealed class MovableClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
