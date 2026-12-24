using Infrastructure.IntegrationTests.Interfaces;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Arrests.Tracking;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.References;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.Interfaces;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The delivery worker (roadmap 1G.0 PR 12b) on PostgreSQL, which production runs, several records and connections at once: two workers never
/// send one record twice, changes raised at the same moment lose none, and one version of a rule takes another's place.
/// </summary>
public sealed class PostgresInterfaceDeliveryTests : InterfaceDeliveryHarness
{
    // Initialized before the harness builds its services.
    private readonly PostgresTestDatabase? _database = PostgresTestServer.IsConfigured ? new PostgresTestDatabase() : null;

    protected override OutboundDeliveryWorkerOptions WorkerOptions { get; } = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        if (_database is null)
            return;
        services.RemoveAll<AppDbContext>();
        services.AddScoped<AppDbContext>(sp => ActivatorUtilities.CreateInstance<AppDbContext>(sp,
            new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(_database.ConnectionString, npgsql => npgsql.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery)) // as in production
                .AddInterceptors(new AuditInterceptor(sp.GetRequiredService<IModificationContext>())).Options));
    }

    public override void Dispose()
    {
        base.Dispose();
        _database?.Dispose();
    }

    [PostgresFact]
    public async Task Two_workers_at_once_send_each_record_to_each_connection_once()
    {
        var connections = new[] { await SendingAsync(), await SendingAsync() };
        var arrests = new List<Guid>();
        for (var i = 0; i < 6; i++)
            arrests.Add(await ArrestAsync($"AR-26-05{i:D2}", last: $"Arrested{i}"));
        Time.Advance(TimeSpan.FromMinutes(1));

        for (var pass = 0; pass < 3; pass++)
            await AsTheHost(async () =>
            {
                await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(() => Deliverer().RunOnceAsync(CancellationToken.None))));
                return 0;
            });

        var keys = arrests.Select(a => $"Arrest:{a:N}").Order().ToList();
        Assert.All(connections, c => Assert.Equal(keys, Loopback.Received(c.Id).Select(r => r.RecordKey).Order()));
        var ledger = await LedgerAsync();
        Assert.Equal(12, ledger.Count);
        Assert.All(ledger, e => Assert.Equal(InterfaceLedgerOutcome.Sent, e.Outcome));
        Assert.Equal(12, (await AuditRowsAsync(InterfaceLedger.SentAction)).Count);
    }

    [PostgresFact]
    public async Task Changes_raised_at_the_same_moment_make_one_row_and_lose_no_change()
    {
        var connection = await SendingAsync();
        var arrest = await ArrestAsync("AR-26-0510");
        await using (var db = CreateDb())
            await db.InterfaceSendStates.IgnoreQueryFilters().ExecuteDeleteAsync();

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => SayItChangedAsync(arrest))));

        Assert.Equal(4, (await StateAsync(connection, arrest))!.Raises);
        Assert.Equal(1, await DeliverAsync());
        Assert.Single(ArrivedAt(connection));
    }

    [PostgresFact]
    public async Task A_version_of_a_rule_takes_the_live_ones_place_on_postgres()
    {
        var connection = await SendingAsync();
        await Send(new SaveInterfaceRuleDraftCommand(connection.Id, Booking.Key, Booking.Version, nameof(ArrestForBookingTrigger.Approved), null, [], null));
        var draft = (await Send(new GetInterfaceRulesQuery(connection.Id))).Rules[0];
        await Send(new PutInterfaceRuleLiveCommand(connection.Id, draft.Id, draft.Revision));

        Assert.Equal([InterfaceRuleStatus.Live, InterfaceRuleStatus.Earlier], (await Send(new GetInterfaceRulesQuery(connection.Id))).Rules.Select(r => r.Status));
        Assert.Equal(2, (await Send(new GetInterfaceRulesQuery(connection.Id))).Rules[0].Number);
    }

    [PostgresFact]
    public async Task What_was_sent_and_is_held_back_later_is_found_by_the_ledgers_filters_on_postgres()
    {
        ActWith(new HashSet<string>(Modules.Records.Application.Abstractions.Permissions.Agency));
        var connection = await SendingAsync();
        var arrest = await ArrestAsync("AR-26-0520");
        await DeliverAsync();
        await MarkAsync(arrest, Modules.Records.Domain.Common.RecordRestrictions.Sensitive);
        await SayItChangedAsync(arrest);
        await DeliverAsync();

        Assert.Equal(arrest, Assert.Single((await Send(new GetInterfaceLedgerPageQuery(SentBefore: true))).Items).RecordId);
        ActWith(Modules.Records.Application.Abstractions.Permissions.Agency
            .Except([Modules.Records.Application.Abstractions.Permissions.CourtOrderCarryOut, Modules.Records.Application.Abstractions.Permissions.CourtOrderRead]).ToHashSet());
        Assert.Equal(2, (await Send(new GetInterfaceLedgerPageQuery())).TotalCount);
    }

    /// <summary>
    /// What a jail says of an arrest (PR 13b), on PostgreSQL and at the same moment: one row of each kind, whose text is the number as given; the one that loses is refused, so its message is
    /// read again.
    /// </summary>
    [PostgresFact]
    public async Task What_a_jail_says_at_the_same_moment_is_kept_once_on_postgres()
    {
        var connection = await SendingAsync(Told);
        Teller.Does = (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Delivered("TOLD") with { BookingNumber = "BK-00001" });
        var arrest = await ArrestAsync("AR-26-0530");
        await DeliverAsync();
        using var together = new Barrier(2);

        var refused = await Task.WhenAll(new[] { "in-custody", "released" }.Select(status => Task.Run(async () =>
        {
            await using var db = CreateDb();
            var state = await db.InterfaceSendStates.IgnoreQueryFilters().SingleAsync(s => s.ConnectionId == connection.Id && s.RecordId == arrest);
            await OutsideReferences.SayAsync(db, state, InterfaceReferenceKind.CustodyStatus, status, Now, Guid.NewGuid(), Now, CancellationToken.None);
            Assert.True(together.SignalAndWait(TimeSpan.FromSeconds(30)));
            try
            {
                await db.SaveChangesAsync();
                return 0;
            }
            catch (DbUpdateException)
            {
                return 1;
            }
        })));

        Assert.Equal(1, refused.Sum());
        await using var after = CreateDb();
        var said = await after.InterfaceOutsideReferences.IgnoreQueryFilters().AsNoTracking().OrderBy(r => r.Kind).ToListAsync();
        Assert.Equal([InterfaceReferenceKind.BookingNumber, InterfaceReferenceKind.CustodyStatus], said.Select(r => r.Kind));
        Assert.Equal("BK-00001", said[0].Value);
        Assert.Contains(said[1].Value, new[] { "in-custody", "released" });
        Assert.Equal(DateTimeKind.Utc, said[1].AsOfUtc.Kind);
        Assert.Equal(2, (await Send(new GetArrestTrackingQuery(arrest)))!.SaidByOthers.Count);
        Assert.True(await OutsideReferences.SaysBookedAsync(after, connection.Id, RestrictableRecordTypes.Arrest, arrest, CancellationToken.None));
    }

    /// <summary>A rate limit's usual shape: of two messages under way one is taken and the other is asked to slow down. The answer that comes last does not end the wait (PR 13).</summary>
    [PostgresFact]
    public async Task An_answer_to_a_message_on_its_way_does_not_end_the_wait_the_other_system_asked_for()
    {
        var connection = await SendingAsync(Told);
        for (var i = 1; i <= 3; i++)
            await ArrestAsync($"AR-26-054{i}", last: $"Arrested{i}");
        using var together = new Barrier(2);
        var first = 0;
        Teller.Does = async (_, ct) =>
        {
            Assert.True(await Task.Run(() => together.SignalAndWait(TimeSpan.FromSeconds(30), ct), ct));
            if (Interlocked.Increment(ref first) == 1)
                return InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.SlowDown, "Slow down.") with { RetryAfter = TimeSpan.FromMinutes(45) };
            while (await ProblemAsync() is null)
                await Task.Delay(20, ct);
            return InterfaceDeliveryOutcome.Delivered("TOLD-1");
        };
        await DeliverAsync();
        Assert.Equal(2, Teller.Handed.Count);
        Assert.Equal(InterfaceFailureCause.SlowDown, await ProblemAsync());

        Teller.Does = (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Delivered("TOLD-2"));
        await DeliverAsync(TimeSpan.FromMinutes(44));
        Assert.Equal(2, Teller.Handed.Count);

        // One goes to see, and with its answer the other.
        await DeliverAsync(TimeSpan.FromMinutes(1));
        await DeliverAsync(TimeSpan.Zero);
        Assert.Equal(4, Teller.Handed.Count);
        Assert.Null(await ProblemAsync());

        async Task<InterfaceFailureCause?> ProblemAsync()
        {
            await using var db = CreateDb();
            return await db.InterfaceConnectionHealth.IgnoreQueryFilters().AsNoTracking().Where(h => h.ConnectionId == connection.Id && h.NextProbeUtc != null)
                .Select(h => (InterfaceFailureCause?)h.Cause).SingleOrDefaultAsync();
        }
    }

    /// <summary>Two people who store a connection's signing secret at once (PR 13): the second is told to read it again, for the first secret as for a later one.</summary>
    [PostgresFact]
    public async Task Of_two_secrets_stored_at_once_one_is_kept_and_the_other_is_a_conflict()
    {
        var connection = await SendingAsync();
        foreach (var kept in new byte[] { 1, 3 })
        {
            await using var first = CreateDb();
            await using var second = CreateDb();
            await StoreAsync(first, kept);
            await StoreAsync(second, 2);
            await first.SaveChangesAsync();

            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());

            await using var db = CreateDb();
            Assert.Equal([kept], (await db.InterfaceSigningSecrets.AsNoTracking().SingleAsync(s => s.ConnectionId == connection.Id)).Protected);
        }

        async Task StoreAsync(AppDbContext context, byte secret)
        {
            var held = await context.InterfaceSigningSecrets.SingleOrDefaultAsync(s => s.ConnectionId == connection.Id);
            var stored = (await context.InterfaceConnections.SingleAsync(c => c.Id == connection.Id)).StoreSigningSecret(held, [secret], 365, UserA, Now);
            if (held is null)
                context.InterfaceSigningSecrets.Add(stored);
        }
    }

    /// <summary>
    /// The whole of PR 12b-2 on PostgreSQL: tries that fail at the same moment are each counted, the monitor and the alert read it, a person sends the
    /// failures and a period again, and what was sent opens and is deleted.
    /// </summary>
    [PostgresFact]
    public async Task An_outage_is_counted_told_sent_again_and_what_went_is_kept_on_postgres()
    {
        ActWith(new HashSet<string>(Modules.Records.Application.Abstractions.Permissions.Agency));
        var before = await ArrestAsync("AR-26-0530");
        var connection = await SendingAsync(Told);
        for (var i = 1; i <= 3; i++)
            await ArrestAsync($"AR-26-053{i}", last: $"Arrested{i}");
        // Two go at once, and neither is answered before the other is out.
        using var together = new Barrier(2);
        Teller.Does = async (_, ct) =>
        {
            Assert.True(await Task.Run(() => together.SignalAndWait(TimeSpan.FromSeconds(30), ct), ct));
            return InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.NoAnswer, "No answer.");
        };
        await DeliverAsync();
        await using (var db = CreateDb())
            Assert.Equal(2, (await db.InterfaceConnectionHealth.IgnoreQueryFilters().AsNoTracking().SingleAsync()).FailuresInRow);
        Teller.Does = (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.NoAnswer, "No answer."));
        await DeliverAsync(TimeSpan.FromSeconds(1));

        await using (var db = CreateDb())
        {
            var health = await db.InterfaceConnectionHealth.IgnoreQueryFilters().AsNoTracking().SingleAsync();
            Assert.Equal((3, true), (health.FailuresInRow, health.HasProblem));
        }
        Time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(InterfaceFailureCause.NoAnswer, Assert.Single((await Send(new GetInterfaceAlertQuery())).Problems).SendProblem);
        var stands = Assert.Single((await Send(new GetInterfaceDeliveriesQuery())).Connections);
        Assert.Equal((3, 0), (stands.Waiting, stands.Failures.Count));
        Assert.Equal(3, (await Send(new GetInterfaceDeliveryRecordsPageQuery(connection.Id, InterfaceDeliveryView.Waiting))).TotalCount);

        // It answers, and refuses them.
        Teller.Does = (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Person("Not one of ours."));
        for (var pass = 0; pass < 3; pass++)
            await DeliverAsync(TimeSpan.FromHours(1));
        stands = Assert.Single((await Send(new GetInterfaceDeliveriesQuery())).Connections);
        var failure = Assert.Single(stands.Failures);
        Assert.Equal((null, 3), (stands.Problem, failure.Records));

        Teller.Does = (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Delivered("TOLD"));
        Assert.Equal(new InterfaceSendAgainDto(3, 0), await Send(new SendInterfaceFailuresAgainCommand(connection.Id, failure.Cause, failure.ReasonKey)));
        // The one from before the rule with them: all four are looked at, and each goes once.
        Assert.Equal(new InterfaceSendAgainDto(4, 0), await Send(new SendInterfacePeriodAgainCommand(connection.Id, Day, Day)));
        for (var pass = 0; pass < 2; pass++)
            await DeliverAsync(TimeSpan.FromHours(1));
        var sent = (await LedgerAsync()).Where(e => e.Outcome == InterfaceLedgerOutcome.Sent).ToList();
        Assert.Equal(4, sent.Count);
        Assert.NotEmpty((await Send(new GetInterfaceSentContentQuery(Assert.Single(sent, e => e.RecordId == before).Id, RestrictableRecordTypes.Arrest, before))).Fields);

        Time.Advance(TimeSpan.FromDays(400));
        await RunCleanerAsync();
        await using (var db = CreateDb())
            Assert.False(await db.InterfaceSentContents.IgnoreQueryFilters().AnyAsync());
    }

    /// <summary>What was sent against what is due (PR 15b), as PostgreSQL translates and runs it: the days, the marks, the voided ones and the name records.</summary>
    [PostgresFact]
    public async Task What_was_sent_is_compared_with_what_is_due_on_postgres()
    {
        await ArrestAsync("AR-26-0540", last: "Before");
        var connection = await SendingAsync(Told);
        Teller.Does = (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Delivered("TOLD"));
        var corrected = await ArrestAsync("AR-26-0541", last: "Corrected");
        var closed = await ArrestAsync("AR-26-0542", last: "Closed");
        await ArrestAsync("AR-26-0543", last: "Renamed");
        await DeliverAsync();
        await CorrectAsync(corrected, 5);
        await SetMarksAsync(closed, RecordRestrictions.Sealed);
        await using (var db = CreateDb())
            await db.Names.IgnoreQueryFilters().Where(n => n.LastOrBusinessName == "Renamed").ExecuteUpdateAsync(s => s.SetProperty(n => n.LastOrBusinessName, "Someone"));

        ActWith(new HashSet<string>(Modules.Records.Application.Abstractions.Permissions.Agency));
        var asked = new GetInterfaceSentAgainstDueQuery(connection.Id, Day, Day.AddDays(3));
        var report = await Send(asked);
        Assert.Equal(
            [
                ("AR-26-0542", InterfaceSentDifference.HeldBackNow), ("AR-26-0541", InterfaceSentDifference.OutOfDate), ("AR-26-0540", InterfaceSentDifference.NeverSent),
                ("AR-26-0543", InterfaceSentDifference.NameRecordDiffers),
            ],
            report.Records.Select(r => (r.RecordNumber, r.Difference)));
        Assert.Equal(4, report.Compared);

        ActWith(Modules.Records.Application.Abstractions.Permissions.Agency.Except([Modules.Records.Application.Abstractions.Permissions.RestrictedSealed]).ToHashSet());
        report = await Send(asked);
        Assert.Equal((3, true), (report.Compared, report.ClosedLeftOut));
    }
}
