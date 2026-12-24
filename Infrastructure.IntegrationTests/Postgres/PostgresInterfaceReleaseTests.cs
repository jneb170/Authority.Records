using Infrastructure.IntegrationTests.Interfaces;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The release decision and the ledger (roadmap 1G.0 PR 12a) on PostgreSQL, which production runs: the facts of an arrest, the dry
/// run's days, a line written once, and the ledger's filters by reason and by what the reader may be told, as it translates and
/// runs them.
/// </summary>
public sealed class PostgresInterfaceReleaseTests : InterfaceReleaseHarness
{
    // Initialized before the harness builds its services.
    private readonly PostgresTestDatabase? _database = PostgresTestServer.IsConfigured ? new PostgresTestDatabase() : null;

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
    public async Task An_arrest_is_decided_on_counted_and_written_to_the_ledger_on_postgres()
    {
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live, connectorKey: JailKey);
        var adult = await ArrestAsync("AR-26-0201");
        var child = await ArrestAsync("AR-26-0202", new DateTime(2011, 6, 1), last: "Child");
        var closed = await ArrestAsync("AR-26-0203", last: "Closed");
        await MarkAsync(closed, RecordRestrictions.Sealed);

        Assert.True((await PrepareAsync(connection, adult))!.Release.Sends);
        Assert.True(await HoldBackAsync(connection, child));
        Assert.False(await HoldBackAsync(connection, child));
        Assert.True(await HoldBackAsync(connection, closed));
        await SentAsync(connection, adult, Guid.NewGuid());

        ActWith(new HashSet<string>(Permissions.Agency));
        var asked = new GetWouldBeSentQuery(connection.Id, ArrestForBookingMessage.Key, Day, Day);
        var would = await Send(asked);
        Assert.Equal((1, 2, 0), (would.Sent, would.Withheld, would.NotMatched));
        Assert.Equal(3, (await Send(new GetInterfaceLedgerPageQuery())).TotalCount);
        var today = DateOnly.FromDateTime(Now);
        Assert.Equal(child, Assert.Single((await Send(new GetInterfaceLedgerPageQuery(connection.Id, InterfaceLedgerOutcome.Withheld,
            InterfaceWithheldReason.AboutAChild, today, today))).Items).RecordId);

        // Who opens no sealed record: its line without its number, and it is in no count.
        ActWith(Permissions.Agency.Except([Permissions.CourtOrderCarryOut, Permissions.CourtOrderRead, Permissions.RestrictedSealed]).ToHashSet());
        ActAs(UserB, AgencyA);
        Assert.Equal((1, 1), ((await Send(asked)).Sent, (await Send(asked)).Withheld));
        var lines = (await Send(new GetInterfaceLedgerPageQuery())).Items;
        Assert.Equal(3, lines.Count);
        Assert.Equal([InterfaceWithheldReason.SealedByOrder], Assert.Single(lines, l => l.RecordNotShown).Reasons.Select(r => r.Reason));
    }

    /// <summary>Roadmap 1G.0 PR 16: the lines of two stores in one query, ordered, narrowed by day and outcome and paged together; and the monitor's read.</summary>
    [PostgresFact]
    public async Task The_monthly_reports_to_the_state_stand_among_the_lines_on_postgres()
    {
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live, connectorKey: JailKey);
        var arrest = await ArrestAsync("AR-26-0210");
        var today = DateOnly.FromDateTime(Now);
        var closed = await StateReportAsync(1, s =>
        {
            s.RecordSent(today, today, null, UserA, Now);
            s.RecordOutcome(s.Items.Single(i => !i.Held).Id, NibrsSubmissionOutcome.Accepted, null, Now);
        }, month: 10);
        Time.Advance(TimeSpan.FromMinutes(1));
        await SentAsync(connection, arrest);
        Time.Advance(TimeSpan.FromMinutes(1));
        var takenOut = await StateReportAsync(2, s => s.RecordFileDownloaded(Now));
        ActWith(new HashSet<string>(Permissions.Agency));

        var all = await Send(new GetInterfaceLedgerPageQuery(From: today, To: today));
        Assert.Equal([takenOut, arrest, closed], all.Items.Select(i => i.RecordId ?? i.Id));
        Assert.Equal([DateTimeKind.Utc], all.Items.Select(i => i.AtUtc.Kind).Distinct());
        Assert.Equal([closed], (await Send(new GetInterfaceLedgerPageQuery(PageNumber: 3, PageSize: 1))).Items.Select(i => i.Id));
        Assert.Equal([arrest, closed], (await Send(new GetInterfaceLedgerPageQuery(Outcome: InterfaceLedgerOutcome.Sent))).Items.Select(i => i.RecordId ?? i.Id));
        Assert.Equal([takenOut], (await Send(new GetInterfaceLedgerPageQuery(Outcome: InterfaceLedgerOutcome.NotConfirmed, Source: InterfaceLedgerSource.StateReports)))
            .Items.Select(i => i.Id));
        Assert.Equal(0, (await Send(new GetInterfaceLedgerPageQuery(From: today.AddDays(1)))).TotalCount);
        var monitor = await Send(new GetStateReportsQuery());
        Assert.Equal((takenOut, StateReportStep.NotRecorded, closed), (Assert.Single(monitor.Unfinished).Id, monitor.Unfinished[0].Step, monitor.LastSent!.Id));
    }
}
