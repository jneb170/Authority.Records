using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// What the review of data accepted together asked for (roadmap 1G.0 PR 23, second part, A14, A28): what is said of a file that came while acceptance was
/// stopped, a backlog that a kind switched on meanwhile does not answer, who confirmed in the connection's history, and the figures of the page.
/// </summary>
public sealed class AcceptanceBatchReviewTests : AcceptanceBatchHarness
{
    private async Task<List<string>> AuditedAsync(InterfaceConnection connection, string words)
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.AsNoTracking().Where(a => a.AggregateId == connection.Id && a.Message.Contains(words)).Select(a => a.Message).ToListAsync();
    }

    [Fact]
    public async Task A_file_of_any_size_that_comes_while_acceptance_is_stopped_is_not_said_to_be_let_through()
    {
        var connection = await DraftsOnAskingAboveAsync(1, anySize: true);
        await PutANewMatchingLiveAsync(connection, acceptanceGoesOn: false);

        await UploadAsync(connection, Calls(3));

        Assert.Equal(0, await MadeAsync());
        Assert.Empty(await AuditedAsync(connection, "with nobody asked"));

        // Started again, a person is asked about all of it, and that is what the log and the history say.
        AsAdmin();
        var again = await Send(new ResumeInterfaceAcceptanceCommand(connection.Id, InterfaceAcceptanceResumeReasons.VolumeWasRight));
        await Send(new ConfirmInterfaceBacklogCountCommand(connection.Id, again.AcceptanceBatchId!.Value, 3, 0));
        await WorkAsync();
        Assert.Equal(3, await MadeAsync());
        Assert.Empty(await AuditedAsync(connection, "with nobody asked"));
        Assert.Single(await AuditedAsync(connection, "3 changes that waited while automatic acceptance was stopped: automatic acceptance of 3 new reports and 0 corrections confirmed."));
    }

    [Fact]
    public async Task The_connections_history_says_who_confirmed_a_count_and_nothing_of_a_file_nobody_was_asked_about()
    {
        var connection = await DraftsOnAskingAboveAsync(2);
        await UploadAsync(connection, Calls(2));
        var before = (await HistoryOfAsync(connection)).Count;
        var file = await UploadAsync(connection, Calls(3, from: 10));
        Assert.Equal(before, (await HistoryOfAsync(connection)).Count);

        AsSecondAdmin();
        await Send(new ConfirmInterfaceFileCountCommand(file, 3, 0));

        await using var db = CreateDb();
        var said = Assert.Single(await db.InterfaceConnectionChanges.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.ConnectionId == connection.Id && c.Summary.Contains("confirmed")).ToListAsync());
        Assert.Equal(("A file of 3 records: automatic acceptance of 3 new reports and 0 corrections confirmed.", UserB, InterfaceConnectionChangeKinds.AutomaticAcceptance),
            (said.Summary, said.ChangedByUserId, said.Kind));
    }

    [Fact]
    public async Task Messages_processed_again_with_every_kind_off_are_no_live_traffic_once_a_kind_is_switched_on()
    {
        var connection = await DispatchAsync();
        AsAdmin();
        await ImportAsync(connection, [.. Calls(3).Select(c => c with { Nature = "WELFARE CHK" })]);
        // As the connected system sent them.
        await using (var db = CreateDb())
            Assert.Equal(3, await db.InterfaceMessages.IgnoreQueryFilters().ExecuteUpdateAsync(m => m
                .SetProperty(x => x.ReceivedByUserId, (Guid?)null).SetProperty(x => x.ReceivedByKeyId, Guid.NewGuid())));
        await AnswerAsync(connection.Id, CallForServiceMessage.TypeListKey, "WELFARE CHK",
            CallForServiceMessage.GeneralType);
        var held = Assert.Single(await Send(new GetInterfaceMessageGroupsQuery()), g => g.Outcome == InterfaceMessageOutcome.Held);
        var sent = await Send(new ProcessInterfaceMessageGroupAgainCommand(held.ConnectionId, held.Outcome, held.HeldCause, held.ReasonKey!));
        Assert.Equal((3, (Guid?)null), (sent.Messages, sent.AcceptanceBatchId));

        // Switched on before the worker came to them: a backlog, of which a person was shown no count (A14).
        Time.Advance(TimeSpan.FromSeconds(5));
        await DraftsOnAsync(connection);
        await RunWorkerAsync();
        await WorkAsync();

        Assert.Equal(0, await MadeAsync());
        Assert.All(await StoredSuggestionsAsync(), s => Assert.Equal((InterfaceSuggestionStatus.Waiting, false), (s.Status, s.AskedLive)));

        // Dispatch's next word on one of them is live.
        await SystemSendsAsync(connection, Call(2) with { Badge = "412", Address = "2 Oak St" });
        Assert.Equal(1, await MadeAsync());
    }

    [Fact]
    public async Task Files_with_nothing_to_confirm_never_hide_one_that_waits_for_its_count()
    {
        var connection = await DraftsOnAskingAboveAsync(2);
        var waits = await UploadAsync(connection, Calls(3));
        await using (var db = CreateDb())
        {
            var stored = await db.InterfaceConnections.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == connection.Id);
            db.InterfaceAcceptanceBatches.AddRange(Enumerable.Range(1, GetInterfaceAcceptanceBatchesHandler.MostUnfinished + 1)
                .Select(n => InterfaceAcceptanceBatch.Of(stored, InterfaceAcceptanceBatchOrigins.File, 40, UserA, Now.AddMinutes(n))));
            await db.SaveChangesAsync();
        }

        AsAdmin();
        var shown = await Send(new GetInterfaceAcceptanceBatchesQuery(connection.Id));

        Assert.Equal((waits, InterfaceAcceptanceBatchState.WaitsForConfirmation), (shown[0].Id, shown[0].State));
        Assert.Equal(GetInterfaceAcceptanceBatchesHandler.Latest, shown.Count(b => b.State == InterfaceAcceptanceBatchState.NothingToAccept));
        Assert.Equal(1 + GetInterfaceAcceptanceBatchesHandler.Latest, shown.Count);
    }

    [Fact]
    public async Task A_file_that_is_being_accepted_stays_on_the_page_whatever_came_after_it()
    {
        var connection = await DraftsOnAskingAboveAsync(2, anySize: true);
        AsAdmin();
        var file = (await ImportAsync(connection, Calls(3))).BatchId;
        await using (var db = CreateDb())
        {
            var stored = await db.InterfaceConnections.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == connection.Id);
            db.InterfaceAcceptanceBatches.AddRange(Enumerable.Range(1, GetInterfaceAcceptanceBatchesHandler.Latest + 1)
                .Select(n => InterfaceAcceptanceBatch.Of(stored, InterfaceAcceptanceBatchOrigins.ProcessedAgain, 1, UserA, Now.AddMinutes(n))));
            await db.SaveChangesAsync();
        }

        var shown = await Send(new GetInterfaceAcceptanceBatchesQuery(connection.Id));
        Assert.Equal((file, InterfaceAcceptanceBatchState.Accepting, 3), (shown[0].Id, shown[0].State, shown[0].ToDo));
        Assert.Equal(1 + GetInterfaceAcceptanceBatchesHandler.Latest, shown.Count);

        // Done, it is one of the others, and older than those shown.
        await WorkAsync();
        AsAdmin();
        Assert.DoesNotContain(await Send(new GetInterfaceAcceptanceBatchesQuery(connection.Id)), b => b.Id == file);
    }

    [Fact]
    public async Task A_confirmed_file_is_accepted_in_the_order_it_came()
    {
        var connection = await DraftsOnAskingAboveAsync(2);
        var file = await UploadAsync(connection, Calls(6));
        // Made one after another as the file was processed. Here against the order of the ids, which says nothing of the file.
        await using (var db = CreateDb())
        {
            var made = await db.InterfaceSuggestions.IgnoreQueryFilters().OrderByDescending(s => s.Id).ToListAsync();
            for (var place = 0; place < made.Count; place++)
            {
                var (id, at) = (made[place].Id, Now.AddSeconds(place - made.Count));
                await db.InterfaceSuggestions.IgnoreQueryFilters().Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.MadeUtc, at));
            }
        }

        AsAdmin();
        await Send(new ConfirmInterfaceFileCountCommand(file, 6, 0));
        await WorkAsync();

        await using var read = CreateDb();
        var numbers = await read.Incidents.IgnoreQueryFilters().ToDictionaryAsync(i => i.Id, i => i.RecordNumber);
        var reports = (await StoredSuggestionsAsync()).Select(s => numbers[s.RecordId!.Value]).ToList();
        Assert.Equal(6, reports.Count);
        Assert.Equal(reports.Order(), reports);
    }

    [Fact]
    public async Task What_the_engine_left_and_accepted_later_is_in_one_number_of_the_week()
    {
        var connection = await DispatchAsync();
        await DraftsOnAsync(connection);
        await SystemSendsAsync(connection, Call(1) with { Badge = "" });
        AsAdmin();
        Assert.Equal((0, 1), ((await ShownAsync(connection)).Week is var first ? (first.Accepted, first.LeftToPerson) : default));

        // Dispatch names the officer: the same suggestion, unchanged in what it proposes, and accepted now.
        await SystemSendsAsync(connection, Call(1));

        Assert.Equal(1, await MadeAsync());
        AsAdmin();
        Assert.Equal((1, 0), ((await ShownAsync(connection)).Week is var then ? (then.Accepted, then.LeftToPerson) : default));
    }

    [Fact]
    public async Task One_confirmed_and_left_with_nothing_said_is_in_no_later_count_of_its_batch()
    {
        var connection = await DispatchAsync();
        await RuleAsync(connection, InterfaceAcceptanceKinds.ReportCorrection);
        await FileRuleAsync(connection, anySize: false, unasked: 1);
        AsAdmin();
        await ImportAsync(connection, Calls(2));
        var closed = await StartAsync(Officer, "26-0001");
        await StartAsync(Officer, "26-0002");
        var id = await UploadAsync(connection, [.. Calls(2).Select(c => c with { Seq = "2", Received = "12/20/2026 13:45" })]);
        AsAdmin();
        Assert.Equal(2, (await BatchAsync(connection, id)).Corrections);
        Time.Advance(TimeSpan.FromSeconds(5));
        await Send(new ConfirmInterfaceFileCountCommand(id, 0, 2));

        // A court order closes one of the two reports before the engine comes to it.
        await using (var db = CreateDb())
        {
            db.Add(new RestrictedRecord(closed, JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, RecordRestrictions.Sealed, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        await WorkAsync();
        Assert.Equal(1, await MadeAsync());

        // Its batch asks again, as one does that a stop came between.
        await using (var db = CreateDb())
        {
            (await db.InterfaceAcceptanceBatches.IgnoreQueryFilters().SingleAsync(b => b.Id == id)).AskAgain();
            await db.SaveChangesAsync();
        }
        AsAdmin();
        var read = await BatchAsync(connection, id);
        Assert.Equal((0, 1), (read.Corrections, read.ForAPerson));
        Assert.NotEqual(InterfaceAcceptanceBatchState.WaitsForConfirmation, read.State);
    }
}
