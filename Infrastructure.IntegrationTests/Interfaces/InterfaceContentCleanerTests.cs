using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// The content cleaner (roadmap 1G.0 PR 2, D32, D4): a message's content is deleted after the agency's content period and the
/// message keeps what it was and what became of it; a test-mode message is deleted whole after 7 days; nothing else moves.
/// </summary>
public sealed class InterfaceContentCleanerTests : InterfaceMessageHarness
{
    [Fact]
    public async Task Content_past_the_agencys_period_is_deleted_and_the_message_keeps_its_record()
    {
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live);
        var id = (await ReceiveAsync(connection, sourceId: "CAD-1")).MessageId;
        await RunWorkerAsync();
        var before = await MessageAsync(id);

        Time.Advance(TimeSpan.FromDays(ConfigurationKeys.DefaultInterfaceContentDays) - TimeSpan.FromMinutes(1));
        Assert.Equal((0, 0), await RunCleanerAsync());
        Assert.NotNull(await StoredContentAsync(id));

        Time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal((1, 0), await RunCleanerAsync());

        Assert.Null(await StoredContentAsync(id));
        var after = await MessageAsync(id);
        Assert.Equal(Now, after.ContentClearedUtc);
        Assert.Equal((before.Outcome, before.HeldCause, before.Summary, before.ContentDigest, before.SourceMessageId, before.Attempts),
            (after.Outcome, after.HeldCause, after.Summary, after.ContentDigest, after.SourceMessageId, after.Attempts));
        Assert.Single(after.AttemptHistory);

        // Cleared once: a later pass changes nothing, the time it was cleared included.
        var cleared = after.ContentClearedUtc;
        Time.Advance(TimeSpan.FromDays(1));
        Assert.Equal((0, 0), await RunCleanerAsync());
        Assert.Equal(cleared, (await MessageAsync(id)).ContentClearedUtc);
        AssertNoLogLineHoldsTheContent();
    }

    [Fact]
    public async Task The_agencys_own_period_decides_and_another_agencys_messages_keep_theirs()
    {
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.InterfaceContentDays,
                ConfigurationKeys.MinInterfaceContentDays.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            await db.SaveChangesAsync();
        }
        var ours = (await ReceiveAsync(await ConnectionAsync(InterfaceConnectionStatus.Live))).MessageId;
        var theirs = (await ReceiveAsync(await ConnectionAsync(InterfaceConnectionStatus.Live, AgencyB))).MessageId;

        Time.Advance(TimeSpan.FromDays(ConfigurationKeys.MinInterfaceContentDays) + TimeSpan.FromMinutes(1));
        Assert.Equal((1, 0), await RunCleanerAsync());

        Assert.Null(await StoredContentAsync(ours));
        Assert.NotNull(await StoredContentAsync(theirs));
        Assert.Null((await MessageAsync(theirs)).ContentClearedUtc);
    }

    [Fact]
    public async Task A_test_mode_message_is_deleted_whole_after_seven_days_and_a_live_one_is_kept()
    {
        var connection = await ConnectionAsync();
        var test = (await ReceiveAsync(connection, sourceId: "T-1")).MessageId;
        await RunWorkerAsync();
        connection = await ChangeAsync(connection, c => c.Activate(new InterfaceActivation(false, InterfaceDestinationKind.OwnSystem, false,
            false, false, UserA, DateOnly.FromDateTime(Now), Now)));
        var live = (await ReceiveAsync(connection, sourceId: "L-1")).MessageId;
        await RunWorkerAsync();

        Time.Advance(InterfaceMessage.TestMessagesKept - TimeSpan.FromMinutes(1));
        Assert.Equal((0, 0), await RunCleanerAsync());

        Time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal((0, 1), await RunCleanerAsync());

        await using var db = CreateDb();
        Assert.False(await db.InterfaceMessages.IgnoreQueryFilters().AnyAsync(m => m.Id == test));
        Assert.False(await db.Set<InterfaceMessageAttempt>().AnyAsync(a => a.MessageId == test));
        Assert.False(await db.InterfaceMessageContents.AnyAsync(c => c.MessageId == test));
        Assert.NotNull(await StoredContentAsync(live));
        Assert.Single((await MessageAsync(live)).AttemptHistory);
        // The connection and its history are untouched.
        Assert.True(await db.InterfaceConnections.IgnoreQueryFilters().AnyAsync(c => c.Id == connection.Id));
    }
}
