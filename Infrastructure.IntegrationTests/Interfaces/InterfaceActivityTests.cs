using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces.Connectors;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// The traffic of the agency's connections in counts (roadmap 1G.0 PR 6), for the Interfaces page and a connection's
/// overview: by outcome, on the agency's day, of the mode the connection is in, within the days content is kept, and only
/// the agency's own.
/// </summary>
public sealed class InterfaceActivityTests : InterfaceMessageHarness
{
    private async Task<InterfaceConnectionActivityDto> ActivityAsync(InterfaceConnection connection) =>
        Assert.Single(await Send(new GetInterfaceActivityQuery()), a => a.ConnectionId == connection.Id);

    [Fact]
    public async Task Messages_are_counted_by_what_became_of_them()
    {
        ActInRole(RoleNames.Admin);
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live);
        var quiet = await ConnectionAsync(InterfaceConnectionStatus.Live);
        Loopback.ScriptReading(connection.Id, LoopbackRead.Unreadable);
        await ReceiveAsync(connection, "one");
        await RunWorkerAsync();
        await ReceiveAsync(connection, "two");

        var activity = await ActivityAsync(connection);

        Assert.Equal((false, 2, 1, 1, 0, 0),
            (activity.TestMode, activity.Today, activity.Waiting, activity.Held, activity.Failed, activity.CodesToAnswer));
        Assert.Equal(Now, activity.LastMessageUtc);
        Assert.Equal(new InterfaceConnectionActivityDto(quiet.Id, false, 90, null, 0, 0, 0, 0, 0, null, null, false), await ActivityAsync(quiet));
    }

    /// <summary>Only what waits, is held or failed is counted as that; the rest is done with, and counts for today only.</summary>
    [Fact]
    public async Task Each_outcome_is_counted_where_it_belongs()
    {
        ActInRole(RoleNames.Admin);
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live);
        var outcomes = Enum.GetValues<InterfaceMessageOutcome>();
        foreach (var outcome in outcomes)
        {
            var receipt = await ReceiveAsync(connection, outcome.ToString());
            await using var db = CreateDb();
            await db.InterfaceMessages.IgnoreQueryFilters().Where(m => m.Id == receipt.MessageId)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.Outcome, outcome));
        }
        // Two failed, so that no other outcome's single message can stand for them.
        var second = await ReceiveAsync(connection, "second failure");
        await using (var db = CreateDb())
            await db.InterfaceMessages.IgnoreQueryFilters().Where(m => m.Id == second.MessageId)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.Outcome, InterfaceMessageOutcome.Failed));

        var activity = await ActivityAsync(connection);

        Assert.Equal((outcomes.Length + 1, 1, 1, 2), (activity.Today, activity.Waiting, activity.Held, activity.Failed));
    }

    [Fact]
    public async Task Test_messages_are_not_counted_once_the_connection_is_live()
    {
        ActInRole(RoleNames.Admin);
        var connection = await ConnectionAsync();
        await ReceiveAsync(connection);
        var testing = await ActivityAsync(connection);
        Assert.Equal((true, 1, 1), (testing.TestMode, testing.Today, testing.Waiting));

        await ChangeAsync(connection, c => c.Activate(new InterfaceActivation(false, InterfaceDestinationKind.OwnSystem, false, false, false, UserA,
            DateOnly.FromDateTime(Now), Now)));

        var live = await ActivityAsync(connection);
        Assert.Equal((false, 0, 0, (DateTime?)null), (live.TestMode, live.Today, live.Waiting, live.LastMessageUtc));
    }

    /// <summary>The harness's clock stands at 18:00 UTC on 21 December: noon in Chicago, whose day began at 06:00 UTC.</summary>
    [Theory]
    [InlineData(-13, 0)]
    [InlineData(-11, 1)]
    public async Task Today_begins_at_midnight_on_the_agencys_clock(int hours, int today)
    {
        ActInRole(RoleNames.Admin);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeZoneId, "America/Chicago"));
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live);
        await ReceivedAtAsync(await ReceiveAsync(connection), Now.AddHours(hours));

        Assert.Equal(today, (await ActivityAsync(connection)).Today);
    }

    [Fact]
    public async Task A_message_older_than_the_days_content_is_kept_waits_for_nobody()
    {
        ActInRole(RoleNames.Admin);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.InterfaceContentDays, "30"));
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live);
        await ReceivedAtAsync(await ReceiveAsync(connection, "old"), Now.AddDays(-31));
        Assert.Equal((30, 0, (DateTime?)null), Of(await ActivityAsync(connection)));

        await ReceivedAtAsync(await ReceiveAsync(connection, "newer"), Now.AddDays(-29));
        Assert.Equal((30, 1, Now.AddDays(-29)), Of(await ActivityAsync(connection)));

        static (int, int, DateTime?) Of(InterfaceConnectionActivityDto a) => (a.Days, a.Waiting, a.LastMessageUtc);
    }

    /// <summary>Test messages are deleted after 7 days (D4), so a test connection's counts never claim to cover more.</summary>
    [Fact]
    public async Task Test_messages_are_counted_over_the_days_they_are_kept()
    {
        ActInRole(RoleNames.Admin);
        var connection = await ConnectionAsync();
        await ReceivedAtAsync(await ReceiveAsync(connection, "old"), Now.AddDays(-8));
        var old = await ActivityAsync(connection);
        Assert.Equal((true, 7, 0, (DateTime?)null), (old.TestMode, old.Days, old.Waiting, old.LastMessageUtc));

        await ReceivedAtAsync(await ReceiveAsync(connection, "newer"), Now.AddDays(-6));
        var newer = await ActivityAsync(connection);
        Assert.Equal((7, 1, Now.AddDays(-6)), (newer.Days, newer.Waiting, newer.LastMessageUtc));
    }

    [Fact]
    public async Task Codes_without_an_answer_are_counted_for_each_connection()
    {
        ActInRole(RoleNames.Admin);
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live);
        var other = await ConnectionAsync(InterfaceConnectionStatus.Live);
        await using (var db = CreateDb())
        {
            db.InterfaceCrosswalkEntries.AddRange(
                Code(connection.Id, InterfaceCrosswalkOwnerKind.Connection, "A"),
                Code(connection.Id, InterfaceCrosswalkOwnerKind.Connection, "B"),
                Code(connection.Id, InterfaceCrosswalkOwnerKind.ImportProject, "C"),
                InterfaceCrosswalkEntry.Answered(JurisdictionId, AgencyA, InterfaceCrosswalkOwnerKind.Connection, connection.Id, "test-item-kind",
                    "D", InterfaceCrosswalkDisposition.Unknown, null, UserA, Now));
            await db.SaveChangesAsync();
        }

        Assert.Equal(2, (await ActivityAsync(connection)).CodesToAnswer);
        Assert.Equal(0, (await ActivityAsync(other)).CodesToAnswer);

        InterfaceCrosswalkEntry Code(Guid owner, InterfaceCrosswalkOwnerKind kind, string value) =>
            InterfaceCrosswalkEntry.Unmatched(JurisdictionId, AgencyA, kind, owner, "test-item-kind", value, Now);
    }

    [Fact]
    public async Task Another_agencys_connections_are_not_in_it()
    {
        ActInRole(RoleNames.Admin);
        var mine = await ConnectionAsync(InterfaceConnectionStatus.Live);
        var theirs = await ConnectionAsync(InterfaceConnectionStatus.Live, AgencyB);
        await ReceiveAsync(theirs);

        Assert.Equal([mine.Id], (await Send(new GetInterfaceActivityQuery())).Select(a => a.ConnectionId));
    }

    [Theory]
    [InlineData(RoleNames.Auditor, true)]
    [InlineData(RoleNames.Supervisor, false)]
    public async Task It_takes_interface_read(string role, bool allowed)
    {
        ActInRole(role);
        if (allowed)
            Assert.Empty(await Send(new GetInterfaceActivityQuery()));
        else
            await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new GetInterfaceActivityQuery()));
    }

    private async Task ReceivedAtAsync(Modules.Records.Application.Interfaces.Messages.InterfaceReceipt receipt, DateTime at)
    {
        await using var db = CreateDb();
        await db.InterfaceMessages.IgnoreQueryFilters().Where(m => m.Id == receipt.MessageId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.ReceivedUtc, at));
    }
}
