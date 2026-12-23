using Infrastructure.IntegrationTests.Interfaces;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Domain.Abstractions;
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
}
