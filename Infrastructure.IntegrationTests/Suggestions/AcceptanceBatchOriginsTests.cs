using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// The batches that are no file (roadmap 1G.0 PR 23, second part, automatic acceptance A17 and A28): messages processed again, what a paused connection held
/// when it was put live, and what a stop left when acceptance was started again.
/// </summary>
public sealed class AcceptanceBatchOriginsTests : AcceptanceBatchHarness
{
    private async Task<InterfaceMessageGroupDto> HeldAsync() =>
        Assert.Single(await Send(new GetInterfaceMessageGroupsQuery()), g => g.Outcome == InterfaceMessageOutcome.Held);

    private static ProcessInterfaceMessageGroupAgainCommand Again(InterfaceMessageGroupDto group) =>
        new(group.ConnectionId, group.Outcome, group.HeldCause, group.ReasonKey!);

    /// <summary>Calls of a type dispatch has not used before, held until somebody answers it, and the answer.</summary>
    private async Task HoldAsync(InterfaceConnection connection, int count)
    {
        AsAdmin();
        await ImportAsync(connection, [.. Calls(count).Select(c => c with { Nature = "WELFARE CHK" })]);
        await AnswerAsync(connection.Id, CallForServiceMessage.TypeListKey, "WELFARE CHK", CallForServiceMessage.GeneralType);
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(4, false)]
    public async Task Messages_processed_again_are_one_batch_which_waits_for_its_count_when_it_is_large(int messages, bool small)
    {
        // Files of any size need nobody here, which says nothing of messages processed again.
        var connection = await DraftsOnAskingAboveAsync(3, anySize: true);
        await HoldAsync(connection, messages);

        var sent = await Send(Again(await HeldAsync()));

        Assert.Equal((messages, 0), (sent.Messages, sent.Left));
        var batch = await StoredBatchAsync(sent.AcceptanceBatchId!.Value);
        Assert.Equal((InterfaceAcceptanceBatchOrigins.ProcessedAgain, messages, small ? InterfaceAcceptanceLetThrough.Small : null), (batch.Origin, batch.Size, batch.LetThrough));
        await RunWorkerAsync();
        await WorkAsync();
        Assert.Equal(small ? messages : 0, await MadeAsync());
        Assert.All(await DecisionsAsync(), d => Assert.Equal(batch.Id, d.BatchId));
        if (small)
            return;

        AsAdmin();
        Assert.Equal((InterfaceAcceptanceBatchState.WaitsForConfirmation, 4), (await BatchAsync(connection, batch.Id) is var read ? (read.State, read.Reports!.Value) : default));
        await Send(new ConfirmInterfaceReplayCountCommand(batch.Id, 4, 0));
        await WorkAsync();
        Assert.Equal(4, await MadeAsync());
    }

    [Fact]
    public async Task One_message_processed_again_is_accepted_as_the_file_it_came_in_was_not_asked_about()
    {
        var connection = await DraftsOnAskingAboveAsync(1);
        await HoldAsync(connection, 1);
        Guid message;
        await using (var db = CreateDb())
            message = (await db.InterfaceMessages.IgnoreQueryFilters().SingleAsync(m => m.Outcome == InterfaceMessageOutcome.Held)).Id;

        await Send(new ProcessInterfaceMessageAgainCommand(message));
        await RunWorkerAsync();
        await WorkAsync();

        Assert.Equal(1, await MadeAsync());
        var batch = (await StoredBatchesAsync())[^1];
        Assert.Equal((InterfaceAcceptanceBatchOrigins.ProcessedAgain, 1, InterfaceAcceptanceLetThrough.Small), (batch.Origin, batch.Size, batch.LetThrough));
        Assert.Equal(batch.Id, Assert.Single(await DecisionsAsync()).BatchId);
    }

    [Fact]
    public async Task What_waited_while_the_connection_was_paused_waits_for_one_count_when_it_is_put_live()
    {
        var connection = await DraftsOnAskingAboveAsync(3);
        // One the engine was asked about and had not answered, and three received before the pause and not processed.
        await SystemSendsOnlyAsync(connection, Call(1));
        AsAdmin();
        await Send(new PauseInterfaceConnectionCommand(connection.Id, (await StoredAsync(connection)).Version));
        await HeldWhilePausedAsync(connection, 3);
        await RunWorkerAsync();
        Assert.Equal(0, await WorkAsync());

        AsAdmin();
        await Send(new ActivateInterfaceConnectionCommand(connection.Id, (await StoredAsync(connection)).Version));

        var batch = (await StoredBatchesAsync())[^1];
        Assert.Equal((InterfaceAcceptanceBatchOrigins.PutLive, 4, null, UserA), (batch.Origin, batch.Size, batch.LetThrough, batch.MadeByUserId));
        await RunWorkerAsync();
        Assert.Equal(4, await WorkAsync());
        Assert.Equal(0, await MadeAsync());
        // Nothing of it counts as live traffic, and what comes now does and goes ahead.
        Assert.All(await StoredSuggestionsAsync(), s => Assert.False(s.AskedLive));
        await SystemSendsAsync(connection, Call(20));
        Assert.Equal(1, await MadeAsync());

        AsAdmin();
        Assert.Equal((4, true), (await BatchAsync(connection, batch.Id) is var read ? (read.Reports!.Value, read.MayConfirm) : default));
        // Who uploads files confirms files, not this.
        As(Supervisor);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ConfirmInterfaceBacklogCountCommand(connection.Id, batch.Id, 4, 0)));
        AsAdmin();
        await Send(new ConfirmInterfaceBacklogCountCommand(connection.Id, batch.Id, 4, 0));
        await WorkAsync();
        Assert.Equal(5, await MadeAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_waited_through_a_pause_is_asked_about_however_small_where_a_kind_was_switched_on_meanwhile(bool onBefore)
    {
        var connection = onBefore ? await DraftsOnAskingAboveAsync(30) : await DispatchAsync();
        AsAdmin();
        await Send(new PauseInterfaceConnectionCommand(connection.Id, (await StoredAsync(connection)).Version));
        await HeldWhilePausedAsync(connection, 3);
        Time.Advance(TimeSpan.FromSeconds(5));
        if (!onBefore)
            await DraftsOnAsync(connection);

        AsAdmin();
        await Send(new ActivateInterfaceConnectionCommand(connection.Id, (await StoredAsync(connection)).Version));
        await RunWorkerAsync();
        await WorkAsync();

        // A kind switched on answers no backlog (A14): the three wait for a person, by a count. Under the rule they came under, three are few.
        var batch = Assert.Single(await StoredBatchesAsync());
        Assert.Equal((InterfaceAcceptanceBatchOrigins.PutLive, 3, onBefore ? InterfaceAcceptanceLetThrough.Small : null), (batch.Origin, batch.Size, batch.LetThrough));
        Assert.Equal(onBefore ? 3 : 0, await MadeAsync());
        if (onBefore)
            return;
        AsAdmin();
        await Send(new ConfirmInterfaceBacklogCountCommand(connection.Id, batch.Id, 3, 0));
        await WorkAsync();
        Assert.Equal(3, await MadeAsync());
    }

    /// <summary>What the system sent and the pause held: received, and not processed.</summary>
    private async Task HeldWhilePausedAsync(InterfaceConnection connection, int count)
    {
        // The file importer takes no file while paused, so the messages come as they would from a system with a key: received before the pause is over.
        await using var db = CreateDb();
        Assert.Equal(1, await db.InterfaceConnections.IgnoreQueryFilters().Where(c => c.Id == connection.Id)
            .ExecuteUpdateAsync(c => c.SetProperty(x => x.Status, InterfaceConnectionStatus.Live)));
        AsAdmin();
        var receipt = await Send(new Modules.Records.Application.Interfaces.Files.ImportInterfaceFileCommand(connection.Id, File(Calls(count, from: 10))));
        Assert.Equal(count, await db.InterfaceMessages.IgnoreQueryFilters().Where(m => m.BatchId == receipt.BatchId).ExecuteUpdateAsync(m => m
            .SetProperty(x => x.ReceivedByUserId, (Guid?)null).SetProperty(x => x.ReceivedByKeyId, Guid.NewGuid()).SetProperty(x => x.AcceptanceBatchId, (Guid?)null)));
        await db.InterfaceAcceptanceBatches.IgnoreQueryFilters().Where(b => b.Id == receipt.BatchId).ExecuteDeleteAsync();
        Assert.Equal(1, await db.InterfaceConnections.IgnoreQueryFilters().Where(c => c.Id == connection.Id)
            .ExecuteUpdateAsync(c => c.SetProperty(x => x.Status, InterfaceConnectionStatus.Paused)));
    }

    [Fact]
    public async Task A_connection_put_live_with_nothing_waiting_makes_no_batch_and_a_file_that_waited_keeps_its_own()
    {
        var connection = await DraftsOnAskingAboveAsync(2);
        var file = await UploadAsync(connection, Calls(3));
        AsAdmin();
        await Send(new PauseInterfaceConnectionCommand(connection.Id, (await StoredAsync(connection)).Version));
        await Send(new ActivateInterfaceConnectionCommand(connection.Id, (await StoredAsync(connection)).Version));

        Assert.Equal(file, Assert.Single(await StoredBatchesAsync()).Id);
        await Send(new ConfirmInterfaceFileCountCommand(file, 3, 0));
        await WorkAsync();
        Assert.Equal(3, await MadeAsync());
    }

    [Fact]
    public async Task A_hundred_changes_a_stop_left_are_accepted_on_one_confirmation_and_none_before_it()
    {
        // A new matching is put live while the kind is on: acceptance stops, and what a file brings then waits.
        var connection = await DraftsOnAskingAboveAsync(3, anySize: true);
        await PutANewMatchingLiveAsync(connection, acceptanceGoesOn: false);
        await UploadAsync(connection, Calls(100));
        Assert.Equal(0, await MadeAsync());
        AsAdmin();
        Assert.Equal(100, (await ShownAsync(connection)).Stop!.LeftWaiting);

        var again = await Send(new ResumeInterfaceAcceptanceCommand(connection.Id, InterfaceAcceptanceResumeReasons.VolumeWasRight));

        // Starting again accepts none of it, though files of any size need nobody: something was wrong.
        Assert.Equal(0, await WorkAsync());
        AsAdmin();
        var read = await BatchAsync(connection, again.AcceptanceBatchId!.Value);
        Assert.Equal((InterfaceAcceptanceBatchOrigins.StartedAgain, 100, InterfaceAcceptanceBatchState.WaitsForConfirmation, 100),
            (read.Origin, read.Size, read.State, read.Reports));
        Assert.Contains(await Send(new GetInterfaceAcceptanceBatchesQuery(connection.Id)), b => b.Id == read.Id);
        // What comes now is accepted meanwhile.
        await SystemSendsAsync(connection, Call(200));
        Assert.Equal(1, await MadeAsync());

        AsAdmin();
        await Send(new ConfirmInterfaceBacklogCountCommand(connection.Id, read.Id, 100, 0));
        Assert.Equal(100, await WorkAsync());
        Assert.Equal(101, await MadeAsync());
        Assert.False((await StoredAsync(connection)).AcceptanceIsStopped);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Starting_again_in_the_middle_of_a_file_accepts_nothing_of_its_rest_until_a_person_confirms_it(bool anySize)
    {
        var connection = await DraftsOnAskingAboveAsync(2, anySize);
        AsAdmin();
        var file = (await ImportAsync(connection, Calls(9))).BatchId;
        if (!anySize)
        {
            await WorkAsync();
            AsAdmin();
            await Send(new ConfirmInterfaceFileCountCommand(file, 9, 0));
        }
        // Three are made; then acceptance stops, two more are decided while it stands, and four are still to be looked at.
        Assert.Equal(3, await MakeDraftsAsync(new AcceptanceWorkerOptions { BatchSize = 3 }));
        await PutANewMatchingLiveAsync(connection, acceptanceGoesOn: false);
        Assert.Equal(2, await MakeDraftsAsync(new AcceptanceWorkerOptions { BatchSize = 2 }));
        AsAdmin();
        Assert.Equal(2, (await ShownAsync(connection)).Stop!.LeftWaiting);

        // The file asks about all that is left of it itself, so there is nothing else to ask about.
        Assert.Null((await Send(new ResumeInterfaceAcceptanceCommand(connection.Id, InterfaceAcceptanceResumeReasons.VolumeWasRight))).AcceptanceBatchId);
        var read = await BatchAsync(connection, file);
        Assert.Equal((InterfaceAcceptanceBatchState.Counting, 3, 4, (string?)null, (string?)null), (read.State, read.ReportsMade, read.ToDo, read.LetThrough, read.ConfirmedBy));
        await WorkAsync();
        Assert.Equal(3, await MadeAsync());

        AsAdmin();
        read = await BatchAsync(connection, file);
        Assert.Equal((InterfaceAcceptanceBatchState.WaitsForConfirmation, 6, 0), (read.State, read.Reports, read.ForAPerson));
        await Send(new ConfirmInterfaceFileCountCommand(file, 6, 0));
        Assert.Equal(6, await WorkAsync());
        Assert.Equal(9, await MadeAsync());
        AsAdmin();
        Assert.Equal((InterfaceAcceptanceBatchState.Done, 0), ((await BatchAsync(connection, file)).State, (await BatchAsync(connection, file)).ForAPerson));
    }

    [Fact]
    public async Task A_stop_that_left_one_change_asks_about_it_too_and_one_that_left_none_asks_nothing()
    {
        var connection = await StoppedByTheHourAsync();
        AsAdmin();
        var again = await Send(new ResumeInterfaceAcceptanceCommand(connection.Id, InterfaceAcceptanceResumeReasons.VolumeWasRight));
        Assert.Equal(InterfaceAcceptanceBatchState.WaitsForConfirmation, (await BatchAsync(connection, again.AcceptanceBatchId!.Value)).State);
        await Send(new ConfirmInterfaceBacklogCountCommand(connection.Id, again.AcceptanceBatchId.Value, 1, 0));
        await WorkAsync();
        Assert.Equal(6, await MadeAsync());

        // Stopped by a new matching, with nothing that came since.
        await PutANewMatchingLiveAsync(connection, acceptanceGoesOn: false);
        AsAdmin();
        Assert.Null((await Send(new ResumeInterfaceAcceptanceCommand(connection.Id, InterfaceAcceptanceResumeReasons.VolumeWasRight))).AcceptanceBatchId);
    }

    [Fact]
    public async Task A_file_that_waits_for_its_count_keeps_it_over_a_stop_and_what_it_was_let_through_for_joins_what_the_stop_left()
    {
        var connection = await DraftsOnAskingAboveAsync(2);
        var waits = await UploadAsync(connection, Calls(3));
        var confirmed = await UploadAsync(connection, Calls(3, from: 10));
        AsAdmin();
        await Send(new ConfirmInterfaceFileCountCommand(confirmed, 3, 0));
        await PutANewMatchingLiveAsync(connection, acceptanceGoesOn: false);
        await WorkAsync();
        AsAdmin();
        Assert.Equal(3, (await ShownAsync(connection)).Stop!.LeftWaiting);
        Assert.Equal("interface.acceptance.stopped", (await Assert.ThrowsAsync<DomainException>(
            () => Send(new ConfirmInterfaceFileCountCommand(waits, 3, 0)))).Code);

        var again = await Send(new ResumeInterfaceAcceptanceCommand(connection.Id, InterfaceAcceptanceResumeReasons.VolumeWasRight));

        Assert.Equal(3, (await BatchAsync(connection, again.AcceptanceBatchId!.Value)).Reports);
        Assert.Equal(3, (await BatchAsync(connection, waits)).Reports);
        await Send(new ConfirmInterfaceFileCountCommand(waits, 3, 0));
        await WorkAsync();
        Assert.Equal(3, await MadeAsync());
        AsAdmin();
        await Send(new ConfirmInterfaceBacklogCountCommand(connection.Id, again.AcceptanceBatchId.Value, 3, 0));
        await WorkAsync();
        Assert.Equal(6, await MadeAsync());
    }
}
