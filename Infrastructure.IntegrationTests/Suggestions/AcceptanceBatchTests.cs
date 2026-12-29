using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Application.Interfaces.Files;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// Files accepted together (roadmap 1G.0 PR 23, second part, automatic acceptance A28; the owner, 28 and 29 December 2026): a small one with nobody asked, a
/// larger one once a person confirmed its count, one of any size where the connection says so, and the stops that hold for all of them.
/// </summary>
public sealed class AcceptanceBatchTests : AcceptanceBatchHarness
{
    [Theory]
    [InlineData(30, true)]
    [InlineData(31, false)]
    public async Task A_file_of_thirty_goes_through_with_nobody_asked_and_one_of_thirty_one_waits_for_its_count(int records, bool small)
    {
        // As a connection comes: 30, and not of any size.
        var connection = await DispatchAsync();
        await DraftsOnAsync(connection);

        var id = await UploadAsync(connection, Calls(records));

        var batch = await StoredBatchAsync(id);
        Assert.Equal((InterfaceAcceptanceBatchOrigins.File, records, UserA, small ? InterfaceAcceptanceLetThrough.Small : null),
            (batch.Origin, batch.Size, batch.MadeByUserId, batch.LetThrough));
        Assert.Equal(small ? records : 0, await MadeAsync());
        AsAdmin();
        var read = await BatchAsync(connection, id);
        Assert.Equal(small ? InterfaceAcceptanceBatchState.Done : InterfaceAcceptanceBatchState.WaitsForConfirmation, read.State);
        Assert.Equal((small ? null : 31, small ? null : 0, small ? 30 : 0, 0, 0, !small),
            (read.Reports, read.Corrections, read.ReportsMade, read.ToDo, read.ForAPerson, read.MayConfirm));
        // Every decision of it names the batch, whether it was acted on or waits.
        var decisions = await DecisionsAsync();
        Assert.Equal(records, decisions.Count);
        Assert.All(decisions, d => Assert.Equal(
            (id, small ? InterfaceAcceptanceOutcomes.Accepted : InterfaceAcceptanceOutcomes.WouldAccept, "On"), (d.BatchId, d.Outcome, d.Position)));
        // The file's own page says the same.
        Assert.Equal(read.State, (await Send(new GetInterfaceBatchQuery(id)))!.Acceptance!.State);
    }

    [Fact]
    public async Task A_confirmed_file_has_exactly_what_was_counted_accepted_and_what_the_engine_left_waits_for_a_person()
    {
        var connection = await DraftsOnAskingAboveAsync(3);
        // Four clean, and one dispatch names no officer for.
        var id = await UploadAsync(connection, [.. Calls(4), Call(5) with { Badge = "" }]);
        Assert.Empty(await ReportsAsync());

        AsAdmin();
        var read = await BatchAsync(connection, id);
        Assert.Equal((InterfaceAcceptanceBatchState.WaitsForConfirmation, 5, 4, 0, 1), (read.State, read.Size, read.Reports, read.Corrections, read.ForAPerson));
        // Why the fifth is left is said at once: no confirmation will have it accepted.
        var left = Assert.Single(await StoredSuggestionsAsync(), s => s.Reason is not null);
        Assert.Equal(InterfaceNoDraftReason.OfficerNotMatched, left.Reason);

        await Send(new ConfirmInterfaceFileCountCommand(id, 4, 0));
        Assert.Equal(InterfaceAcceptanceBatchState.Accepting, (await BatchAsync(connection, id)).State);
        Assert.Equal(4, await WorkAsync());

        Assert.Equal(4, await MadeAsync());
        var suggestions = await StoredSuggestionsAsync();
        Assert.Equal((InterfaceSuggestionStatus.Waiting, InterfaceNoDraftReason.OfficerNotMatched), suggestions.Where(s => s.Id == left.Id).Select(s => (s.Status, s.Reason)).Single());
        AsAdmin();
        read = await BatchAsync(connection, id);
        Assert.Equal((InterfaceAcceptanceBatchState.Done, InterfaceAcceptanceLetThrough.Confirmed, 4, 0, 4, 1, false),
            (read.State, read.LetThrough, read.Reports, read.Corrections, read.ReportsMade, read.ForAPerson, read.MayConfirm));
        var stored = await StoredBatchAsync(id);
        Assert.Equal((UserA, 4, 0, Now), (stored.ConfirmedByUserId, stored.ReportsShown, stored.CorrectionsShown, stored.LetThroughUtc));
        // Both decisions about each name the batch: that it was clean, and that it was made.
        Assert.All(await DecisionsAsync(), d => Assert.Equal(id, d.BatchId));

        // Once.
        Assert.Equal(InterfaceAcceptanceBatch.LetThroughCode, (await Assert.ThrowsAsync<DomainException>(
            () => Send(new ConfirmInterfaceFileCountCommand(id, 4, 0)))).Code);
    }

    [Fact]
    public async Task Another_count_than_the_one_that_was_read_is_refused_and_accepts_nothing()
    {
        var connection = await DraftsOnAskingAboveAsync(2);
        var id = await UploadAsync(connection, Calls(4));

        // While it was read, a person answers one of them.
        AsAdmin();
        await AcceptAsync((await StoredSuggestionsAsync())[0].Id);

        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new ConfirmInterfaceFileCountCommand(id, 4, 0)));
        Assert.Equal(0, await WorkAsync());
        Assert.Null((await StoredBatchAsync(id)).LetThrough);
        Assert.Single(await ReportsAsync());

        // Read again, it is three.
        AsAdmin();
        Assert.Equal(3, (await BatchAsync(connection, id)).Reports);
        await Send(new ConfirmInterfaceFileCountCommand(id, 3, 0));
        await WorkAsync();
        Assert.Equal(3, await MadeAsync());
        Assert.Equal(4, (await ReportsAsync()).Count);
    }

    [Fact]
    public async Task What_came_to_be_clean_after_the_count_was_confirmed_is_not_accepted_with_it()
    {
        var connection = await DraftsOnAskingAboveAsync(2);
        await AnswerAsync(connection.Id, CallForServiceMessage.OfficerListKey, "731", InterfaceAgencyCodes.CodeOf(Supervisor));
        ChangeAccount(Supervisor, u => u with { IsActive = false });
        var id = await UploadAsync(connection, [.. Calls(3), Call(4) with { Badge = "731" }]);
        AsAdmin();
        await Send(new ConfirmInterfaceFileCountCommand(id, 3, 0));
        // The fourth's officer is back at work before the engine has gone on.
        ChangeAccount(Supervisor, u => u with { IsActive = true });

        await WorkAsync();

        Assert.Equal(3, await MadeAsync());
        Assert.Equal(1, (await StoredSuggestionsAsync()).Count(s => s.Status == InterfaceSuggestionStatus.Waiting));
    }

    [Fact]
    public async Task What_was_confirmed_is_decided_afresh_and_dispatchs_newer_word_is_in_no_confirmed_count()
    {
        var connection = await DraftsOnAskingAboveAsync(2);
        var id = await UploadAsync(connection, Calls(4));
        AsAdmin();
        await Send(new ConfirmInterfaceFileCountCommand(id, 4, 0));
        // Before the engine goes on, an officer starts one of the reports, and another file says something newer of a second call.
        await StartAsync(Officer, "26-0001");
        AsAdmin();
        var newer = await ImportAsync(connection, [.. Calls(3, from: 2).Select(c => c with { Seq = "2", Received = "12/20/2026 14:20" })]);

        await WorkAsync();

        // Nobody confirmed the newer file's count, so what it says of the three waits.
        Assert.Equal(0, await MadeAsync());
        AsAdmin();
        Assert.Equal(3, (await BatchAsync(connection, newer.BatchId)).Reports);
        var older = await BatchAsync(connection, id);
        Assert.Equal((InterfaceAcceptanceBatchState.Done, 4, 0), (older.State, older.Reports, older.ReportsMade));
        await Send(new ConfirmInterfaceFileCountCommand(newer.BatchId, 3, 0));
        await WorkAsync();
        Assert.Equal(3, await MadeAsync());
        Assert.Equal(4, (await ReportsAsync()).Count);
    }

    [Fact]
    public async Task Files_of_any_size_go_through_with_nobody_asked_where_the_connection_says_so_and_its_audit_row_says_why()
    {
        var connection = await DraftsOnAskingAboveAsync(3, anySize: true);

        var id = await UploadAsync(connection, Calls(8));

        Assert.Equal(8, await MadeAsync());
        var batch = await StoredBatchAsync(id);
        Assert.Equal((InterfaceAcceptanceLetThrough.NoPersonNeeded, null, UserA, null), (batch.LetThrough, batch.ConfirmedByUserId, batch.RuleSetByUserId, batch.ReportsShown));
        Assert.False((await StoredAsync(connection)).AcceptanceIsStopped);
        await using var db = CreateDb();
        var row = Assert.Single(await db.AuditLogReadModels.AsNoTracking().Where(a => a.AggregateId == connection.Id && a.Message.Contains("with nobody asked")).ToListAsync());
        Assert.Equal(UserA, row.UserId);
        Assert.Contains("a file of 8 records", row.Message, StringComparison.Ordinal);

        // Turned off, the next one waits.
        await FileRuleAsync(connection, anySize: false, unasked: 3);
        var next = await UploadAsync(connection, Calls(4, from: 9));
        Assert.Null((await StoredBatchAsync(next)).LetThrough);
        Assert.Equal(8, await MadeAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_large_file_stops_at_the_third_undone_whatever_let_it_through_and_not_one_before(bool anySize)
    {
        var connection = await DraftsOnAskingAboveAsync(3, anySize);
        AsAdmin();
        var file = await ImportAsync(connection, Calls(30));
        if (!anySize)
        {
            await WorkAsync();
            AsAdmin();
            await Send(new ConfirmInterfaceFileCountCommand(file.BatchId, 30, 0));
        }
        async Task UndoAsync(int count)
        {
            foreach (var made in (await StoredSuggestionsAsync()).Where(s => s.Status == InterfaceSuggestionStatus.Accepted).Take(count))
            {
                AsAdmin();
                await Send(new UndoSuggestionCommand(made.Id));
            }
        }
        // Ten at a time: of the twenty latest, a person undoes two, and the engine goes on.
        var ten = new AcceptanceWorkerOptions { BatchSize = 10 };
        Assert.Equal(10, await MakeDraftsAsync(ten));
        await UndoAsync(2);
        Assert.Equal(10, await MakeDraftsAsync(ten));
        Assert.False((await StoredAsync(connection)).AcceptanceIsStopped);
        Assert.Equal(18, await MadeAsync());

        // The third.
        await UndoAsync(1);
        await WorkAsync();

        Assert.Equal(17, await MadeAsync());
        Assert.Equal(InterfaceAcceptanceStopReasons.OftenOverruled, (await StoredAsync(connection)).AcceptanceStopReason);
        AsAdmin();
        // What the file still held was decided and is what the stop left.
        Assert.Equal(10, (await ShownAsync(connection)).Stop!.LeftWaiting);
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(5, true)]
    public async Task A_large_file_stops_at_the_fifth_try_in_a_row_that_failed_and_not_one_before(int failing, bool stops)
    {
        var connection = await DraftsOnAskingAboveAsync(3, anySize: true);
        AsAdmin();
        await AnswerAsync(connection.Id, CallForServiceMessage.OfficerListKey, "731", InterfaceAgencyCodes.CodeOf(Supervisor));
        ChangeAccount(Officer, u => u with { Roles = null! });

        // One file: those that fail, and those that are clean. The worker takes them in one pass, so no try is made twice.
        await ImportAsync(connection, [.. Calls(failing), .. Calls(12, from: 20).Select(c => c with { Badge = "731" })]);
        await FailingFirstAsync(failing);
        await MakeDraftsAsync();

        Assert.Equal(stops ? InterfaceAcceptanceStopReasons.OurErrors : null, (await StoredAsync(connection)).AcceptanceStopReason);
        Assert.Equal(stops ? 0 : 12, await MadeAsync());
        Assert.All((await StoredSuggestionsAsync()).Where(s => s.DraftDueUtc != null), s => Assert.Equal(1, s.DraftTries));
    }

    /// <summary>Has the engine take the first <paramref name="failing"/> calls before the others: all are made at one moment here, so their order is otherwise that of their ids.</summary>
    private async Task FailingFirstAsync(int failing)
    {
        var numbers = Calls(failing).Select(c => c.Number).ToList();
        await using var db = CreateDb();
        var calls = await db.CallsForService.IgnoreQueryFilters().Where(c => numbers.Contains(c.CallNumber)).Select(c => c.Id).ToListAsync();
        Assert.Equal(failing, await db.InterfaceSuggestions.IgnoreQueryFilters().Where(s => calls.Contains(s.CallId))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.DraftDueUtc, Now.AddSeconds(-1))));
    }

    [Fact]
    public async Task Todays_calls_go_before_a_file_and_name_no_batch()
    {
        var connection = await DraftsOnAskingAboveAsync(3, anySize: true);
        AsAdmin();
        await ImportAsync(connection, Calls(6));
        // The system sends a call while the file still waits for the engine.
        AsAdmin();
        await SystemSendsOnlyAsync(connection, Call(20));

        Assert.Equal(1, await MakeDraftsAsync(new AcceptanceWorkerOptions { BatchSize = 1 }));

        var first = Assert.Single(await DecisionsAsync());
        Assert.Null(first.BatchId);
        Assert.Equal("26-0020", Assert.Single(await ReportsAsync()).CFSNum);
        Assert.Equal(6, await WorkAsync());
        Assert.Equal(6, (await DecisionsAsync()).Count(d => d.BatchId is not null));
    }

    [Fact]
    public async Task A_batch_is_confirmed_by_nobody_while_it_is_counted_while_acceptance_is_stopped_or_the_connection_is_paused()
    {
        var connection = await DraftsOnAskingAboveAsync(2);
        AsAdmin();
        var file = await ImportAsync(connection, Calls(4));

        Assert.Equal(InterfaceAcceptanceBatchState.Counting, (await BatchAsync(connection, file.BatchId)).State);
        Assert.Equal("interface.acceptance.batch-counting", (await Assert.ThrowsAsync<DomainException>(
            () => Send(new ConfirmInterfaceFileCountCommand(file.BatchId, 4, 0)))).Code);

        await WorkAsync();
        await StoreAsync(connection, c => c.Status, InterfaceConnectionStatus.Paused);
        AsAdmin();
        Assert.Equal("interface.acceptance.not-live", (await Assert.ThrowsAsync<DomainException>(
            () => Send(new ConfirmInterfaceFileCountCommand(file.BatchId, 4, 0)))).Code);
        Assert.False((await BatchAsync(connection, file.BatchId)).ConnectionLive);

        await StoreAsync(connection, c => c.Status, InterfaceConnectionStatus.Live);
        await StoreAsync(connection, c => c.AcceptanceStoppedUtc, Now);
        AsAdmin();
        Assert.Equal("interface.acceptance.stopped", (await Assert.ThrowsAsync<DomainException>(
            () => Send(new ConfirmInterfaceFileCountCommand(file.BatchId, 4, 0)))).Code);
        Assert.True((await BatchAsync(connection, file.BatchId)).AcceptanceStopped);
        Assert.Equal(0, await WorkAsync());
        Assert.Empty(await ReportsAsync());
    }

    private async Task StoreAsync<T>(InterfaceConnection connection, System.Linq.Expressions.Expression<Func<InterfaceConnection, T>> property, T value)
    {
        await using var db = CreateDb();
        var entry = db.Entry(await db.InterfaceConnections.IgnoreQueryFilters().SingleAsync(c => c.Id == connection.Id));
        entry.Property(property).CurrentValue = value;
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task A_file_nothing_of_which_is_clean_waits_for_nobodys_confirmation_and_one_of_a_kind_that_is_off_has_no_batch()
    {
        var connection = await DraftsOnAskingAboveAsync(2);
        var id = await UploadAsync(connection, [.. Calls(4).Select(c => c with { Badge = "" })]);

        AsAdmin();
        var read = await BatchAsync(connection, id);
        Assert.Equal((InterfaceAcceptanceBatchState.NothingToAccept, 0, 0, 4), (read.State, read.Reports, read.Corrections, read.ForAPerson));
        Assert.Equal(InterfaceAcceptanceBatch.NothingToConfirmCode, (await Assert.ThrowsAsync<DomainException>(
            () => Send(new ConfirmInterfaceFileCountCommand(id, 0, 0)))).Code);

        await DraftsOnAsync(connection, on: false);
        var off = await UploadAsync(connection, Calls(4, from: 10));
        Assert.Single(await StoredBatchesAsync());
        Assert.Null(await Send(new GetInterfaceAcceptanceBatchQuery(connection.Id, off)));
        Assert.Null((await Send(new GetInterfaceBatchQuery(off)))!.Acceptance);

        // Switched on afterwards, it does not have what waited accepted (A14).
        await DraftsOnAsync(connection);
        Assert.Equal(0, await WorkAsync());
        Assert.Empty(await ReportsAsync());
    }

    [Theory]
    [InlineData(InterfaceAcceptancePosition.Trial)]
    [InlineData(InterfaceAcceptancePosition.Off)]
    public async Task A_kind_switched_on_while_a_file_is_worked_through_has_its_rest_asked_about(InterfaceAcceptancePosition before)
    {
        // Corrections are on, so files of any size are let through whole; drafts are not yet.
        var connection = await DispatchAsync();
        await RuleAsync(connection, InterfaceAcceptanceKinds.ReportCorrection);
        await PositionAsync(connection, InterfaceAcceptanceKinds.ReportDraft, InterfaceAcceptancePosition.Trial);
        await FileRuleAsync(connection, anySize: true, unasked: 1);
        AsAdmin();
        var file = await ImportAsync(connection, Calls(4));
        Assert.Equal(InterfaceAcceptanceLetThrough.NoPersonNeeded, (await StoredBatchAsync(file.BatchId)).LetThrough);
        Assert.Equal(2, await MakeDraftsAsync(new AcceptanceWorkerOptions { BatchSize = 2 }));
        await PositionAsync(connection, InterfaceAcceptanceKinds.ReportDraft, before);

        await DraftsOnAsync(connection);
        await WorkAsync();

        // Nothing of what came before is accepted by that (A14): what the engine had not looked at waits for a person to confirm its count.
        Assert.Equal(0, await MadeAsync());
        AsAdmin();
        var read = await BatchAsync(connection, file.BatchId);
        Assert.Equal((InterfaceAcceptanceBatchState.WaitsForConfirmation, 2, 2, (string?)null), (read.State, read.Reports, read.ForAPerson, read.LetThrough));
        await Send(new ConfirmInterfaceFileCountCommand(file.BatchId, 2, 0));
        await WorkAsync();
        Assert.Equal(2, await MadeAsync());
    }

    [Fact]
    public async Task On_trial_a_large_file_is_decided_and_asks_nobody_to_confirm_anything()
    {
        var connection = await DraftsOnAskingAboveAsync(2);
        await PositionAsync(connection, InterfaceAcceptanceKinds.ReportDraft, InterfaceAcceptancePosition.Trial);
        var id = await UploadAsync(connection, [.. Calls(4), Call(5) with { Badge = "" }]);

        AsAdmin();
        var read = await BatchAsync(connection, id);
        // Nor does it tell the one that was left from the others: a reviewer who read the engine's answer would be no check on it (A10).
        Assert.Equal((InterfaceAcceptanceBatchState.NothingToAccept, 0, 5), (read.State, read.Reports, read.ForAPerson));
        Assert.All(await DecisionsAsync(), d => Assert.Equal(("Trial", (Guid?)id), (d.Position, d.BatchId)));

        // On now: what a trial decided is in no count, and is not accepted by it.
        await DraftsOnAsync(connection);
        AsAdmin();
        Assert.Equal(InterfaceAcceptanceBatchState.NothingToAccept, (await BatchAsync(connection, id)).State);
    }

    [Fact]
    public async Task A_visitor_of_the_demo_and_who_may_not_upload_confirm_no_file()
    {
        var connection = await DraftsOnAskingAboveAsync(2);
        var id = await UploadAsync(connection, Calls(4));

        DemoVisitor = true;
        AsAdmin();
        Assert.False((await BatchAsync(connection, id)).MayConfirm);
        Assert.Equal("interface.acceptance.demo", (await Assert.ThrowsAsync<DomainException>(
            () => Send(new ConfirmInterfaceFileCountCommand(id, 4, 0)))).Code);
        DemoVisitor = false;

        As(Officer);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ConfirmInterfaceFileCountCommand(id, 4, 0)));
        // Nor is it found under another way in.
        AsAdmin();
        Assert.Equal("Batch not found.", (await Assert.ThrowsAsync<InvalidOperationException>(
            () => Send(new ConfirmInterfaceReplayCountCommand(id, 4, 0)))).Message);
        Assert.Equal("Batch not found.", (await Assert.ThrowsAsync<InvalidOperationException>(
            () => Send(new ConfirmInterfaceBacklogCountCommand(connection.Id, id, 4, 0)))).Message);
        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ConfirmInterfaceFileCountCommand(id, 4, 0)));
        Assert.Null((await StoredBatchAsync(id)).LetThrough);
    }

    [Theory]
    [InlineData(RecordRestrictions.Nondisclosed)]
    [InlineData(RecordRestrictions.Sealed)]
    [InlineData(RecordRestrictions.Juvenile)]
    public async Task A_correction_under_a_court_order_reads_in_a_batch_as_any_other_that_waits(RecordRestrictions restriction)
    {
        var connection = await DispatchAsync();
        await RuleAsync(connection, InterfaceAcceptanceKinds.ReportCorrection);
        await FileRuleAsync(connection, anySize: false, unasked: 1);
        AsAdmin();
        await ImportAsync(connection, Calls(3));
        var closed = await StartAsync(Officer, "26-0001");
        foreach (var call in new[] { 2, 3 })
            await StartAsync(Officer, $"26-{call:0000}");
        await using (var db = CreateDb())
        {
            db.Add(new RestrictedRecord(closed, JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, restriction, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        var id = await UploadAsync(connection, [.. Calls(3).Select(c => c with { Seq = "2", Received = "12/20/2026 13:45" })]);

        AsAdmin();
        var read = await BatchAsync(connection, id);
        // Three proposed something, and the batch's own figures come to three: one that is missing would say that a court order closed a report.
        Assert.Equal((InterfaceAcceptanceBatchState.WaitsForConfirmation, 3, 0, 2, 0, 1), (read.State, read.Size, read.Reports, read.Corrections, read.ToDo, read.ForAPerson));
        Assert.Equal(3, (await Send(new GetInterfaceBatchQuery(id)))!.Counts.Single(c => c.Outcome == InterfaceMessageOutcome.Suggested).Messages);
        await Send(new ConfirmInterfaceFileCountCommand(id, 0, 2));
        await WorkAsync();
        AsAdmin();
        read = await BatchAsync(connection, id);
        Assert.Equal((InterfaceAcceptanceBatchState.Done, 2, 0, 1), (read.State, read.CorrectionsMade, read.ToDo, read.ForAPerson));
    }
}
