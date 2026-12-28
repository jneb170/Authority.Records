using System.Text.Json;
using FluentValidation;
using Infrastructure.IntegrationTests.Calls;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces.Connectors;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// The message monitor (roadmap 1G.0 PR 9) on dispatch files imported through the real pipeline: one entry per cause however many
/// messages it holds up, the list and one message naming a call only to who may see it, "process again" once the cause is
/// mended, who may open what a message carried, the traffic by day, and the alert.
/// </summary>
public sealed class InterfaceMessageMonitorTests : CallHarness
{
    private Task<IReadOnlyList<InterfaceMessageGroupDto>> GroupsAsync(Guid? connectionId = null) => Send(new GetInterfaceMessageGroupsQuery(connectionId));

    private Task<InterfaceMessagePageDto> PageAsync(InterfaceMessageView view = InterfaceMessageView.All, Guid? connectionId = null) =>
        Send(new GetInterfaceMessagesPageQuery(connectionId, view));

    private async Task<int> WorkAsync() => await RunWorkerAsync(new Shared.Infrastructure.Interfaces.InboundMessageWorkerOptions { BatchSize = 5_000 });

    private async Task<Guid> StartReportAsync(string callNumber)
    {
        As(Officer);
        var number = await Send(new CreateIncidentCommand(Details(), FromCallId: (await StoredCallAsync(callNumber)).Id));
        await using var db = CreateDb();
        return (await db.Incidents.IgnoreQueryFilters().SingleAsync(i => i.RecordNumber == number && i.AgencyId == AgencyA)).Id;
    }

    /// <summary>The one message about call <paramref name="callNumber"/>.</summary>
    private async Task<Guid> MessageOfAsync(string callNumber)
    {
        var call = await StoredCallAsync(callNumber);
        await using var db = CreateDb();
        return (await db.InterfaceMessageRecords.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.RecordId == call.Id)).MessageId;
    }

    private async Task SetAsync(string key, string value)
    {
        AsAdmin();
        await Send(new SetAgencyConfigurationCommand(key, value));
    }

    private async Task UpdateAsync(Guid messageId, DateTime? receivedUtc = null, DateTime? clearedUtc = null)
    {
        await using var db = CreateDb();
        var rows = db.InterfaceMessages.IgnoreQueryFilters().Where(m => m.Id == messageId);
        if (receivedUtc is { } at)
            await rows.ExecuteUpdateAsync(s => s.SetProperty(m => m.ReceivedUtc, at));
        if (clearedUtc is { } cleared)
        {
            await rows.ExecuteUpdateAsync(s => s.SetProperty(m => m.ContentClearedUtc, cleared));
            await db.InterfaceMessageContents.Where(c => c.MessageId == messageId).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task One_cause_is_one_entry_and_an_answer_then_process_again_clears_it()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("A-1") { Badge = "777" }, new Row("A-2") { Badge = "777" }, new Row("A-3"),
            new Row("A-4") { Received = "yesterday" });
        AsAdmin();
        var groups = await GroupsAsync();
        Assert.Equal([(InterfaceHeldCause.UnmatchedCode, 2, 2), (InterfaceHeldCause.ValueNotRead, 1, 1)],
            groups.Select(g => (g.HeldCause!.Value, g.Messages, g.CanProcessAgain)));
        var codes = groups[0];
        Assert.Equal((connection.Id, false, InterfaceMessageOutcome.Held, (string?)null, Now, Now),
            (codes.ConnectionId, codes.TestMode, codes.Outcome, codes.WhyNot, codes.OldestUtc, codes.NewestUtc));
        // Why, and never the value.
        Assert.DoesNotContain("777", codes.Reason);

        // The entry lists its own messages and no other's.
        var listed = await Send(new GetInterfaceMessagesPageQuery(connection.Id, Outcome: codes.Outcome, HeldCause: codes.HeldCause, ReasonKey: codes.ReasonKey));
        Assert.Equal((2, 2), (listed.TotalCount, listed.Items.Count));
        Assert.All(listed.Items, i => Assert.Equal((codes.Reason, false, (Guid?)null), (i.Reason, i.RecordWithheld, i.CallId)));

        // Not mended: each goes round once and is held for the same cause, with its history kept.
        var version = await VersionAsync(connection.Id);
        Assert.Equal(new InterfaceProcessAgainDto(2, 0), await Send(Again(codes)));
        // The connection is as it was: whoever has its page open may still pause it.
        Assert.Equal(version, await VersionAsync(connection.Id));
        Assert.Null((await Send(new GetInterfaceMessageQuery(listed.Items[0].Id)))!.Summary);
        var waiting = Assert.Single(await GroupsAsync(), g => g.Outcome == InterfaceMessageOutcome.Waiting);
        Assert.Equal((2, 0, 0, 2, (string?)null), (waiting.Messages, waiting.Retrying, waiting.Late, waiting.SentBack, waiting.ReasonKey));
        await using (var db = CreateDb())
        {
            var row = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.ActionType == "MessagesProcessedAgain");
            Assert.Equal((connection.Id, "InterfaceConnection"), (row.AggregateId, row.RecordType));
            Assert.Contains("2 messages sent back to be processed again (Held, UnmatchedCode)", row.Message);
        }
        Time.Advance(TimeSpan.FromMinutes(1));
        await WorkAsync();
        AsAdmin();
        Assert.Equal(2, (await GroupsAsync())[0].Messages);
        // The value they are held for is still held by two messages, since they first came: neither is counted a second time.
        await using (var db = CreateDb())
        {
            var entry = await db.InterfaceCrosswalkEntries.IgnoreQueryFilters().AsNoTracking().SingleAsync(e => e.TheirValue == "777");
            Assert.Equal((2, Now.AddMinutes(-1)), (entry.TimesHeld, entry.LastHeldUtc!.Value));
        }
        var tried = await Send(new GetInterfaceMessageQuery(listed.Items[0].Id));
        Assert.Equal([1, 2], tried!.Tries.Select(t => t.Number));
        Assert.Equal(("Avery Admin", (string?)null), (tried.ProcessAgainBy, tried.ProcessAgainRefusal));

        // Mended.
        await AnswerAsync(connection.Id, CallForServiceMessage.OfficerListKey, "777", InterfaceAgencyCodes.CodeOf(Investigator));
        Assert.Equal(2, (await Send(Again(codes))).Messages);
        await WorkAsync();
        AsAdmin();
        Assert.Equal([InterfaceHeldCause.ValueNotRead], (await GroupsAsync()).Select(g => g.HeldCause!.Value));
        Assert.Equal(["A-1", "A-2", "A-3"], (await StoredCallsAsync()).Select(c => c.CallNumber));
        // Asked again by someone who had not seen it clear: nothing to do, and no error.
        Assert.Equal(new InterfaceProcessAgainDto(0, 0), await Send(Again(codes)));
        Assert.Equal(0, (await Send(new GetInterfaceMessagesPageQuery(ReasonKey: codes.ReasonKey))).TotalCount);
    }

    private async Task<long> VersionAsync(Guid connectionId)
    {
        await using var db = CreateDb();
        return await db.InterfaceConnections.IgnoreQueryFilters().Where(c => c.Id == connectionId).Select(c => c.Version).SingleAsync();
    }

    /// <summary>
    /// A message first held for something else counts on the list of codes when it is held for one after "process again", and the
    /// value stays on the list for as long as what the message carried is kept.
    /// </summary>
    [Fact]
    public async Task A_code_first_met_when_processed_again_is_listed_with_every_message_it_holds_up()
    {
        async Task<(int TimesHeld, DateTime? LastHeldUtc)> ListedAsync()
        {
            await using var db = CreateDb();
            var entry = await db.InterfaceCrosswalkEntries.IgnoreQueryFilters().AsNoTracking().SingleAsync(e => e.TheirValue == "777");
            return (entry.TimesHeld, entry.LastHeldUtc);
        }

        var connection = await DispatchAsync();
        await PutLiveAsync(connection.Id, Lines.Where(l => l.To != CallForServiceMessage.Officer).ToList());
        await ImportAsync(connection, new Row("L-1") { Badge = "777", Received = "yesterday" });
        var first = Now;
        await ImportAsync(connection, new Row("L-2") { Badge = "777", Received = "yesterday" });
        var second = Now;
        AsAdmin();
        await PutLiveAsync(connection.Id, Lines);
        Time.Advance(TimeSpan.FromDays(1));
        var held = (await PageAsync(InterfaceMessageView.NeedsPerson)).Items.OrderBy(i => i.ReceivedUtc).ToList();
        Assert.Equal([first, second], held.Select(h => h.ReceivedUtc));
        await Send(new ProcessInterfaceMessageAgainCommand(held[0].Id));
        await WorkAsync();
        Assert.Equal((1, (DateTime?)first), await ListedAsync());
        AsAdmin();
        await Send(new ProcessInterfaceMessageAgainCommand(held[1].Id));
        await WorkAsync();
        Assert.Equal((2, (DateTime?)second), await ListedAsync());

        // And once more for the same: neither counts again.
        AsAdmin();
        Assert.Equal(2, (await Send(Again(Assert.Single(await GroupsAsync())))).Messages);
        await WorkAsync();
        Assert.Equal((2, (DateTime?)second), await ListedAsync());
    }

    /// <summary>More than go at once: the rest are said to be left, and go before the ones that came back.</summary>
    [Fact]
    public async Task A_large_cause_goes_in_turns_and_none_is_kept_from_its_turn()
    {
        AsAdmin();
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live);
        Loopback.ScriptReading(connection.Id, LoopbackRead.Unreadable);
        await ReceiveAsync(connection);
        await RunWorkerAsync();
        AsAdmin();
        await using var db = CreateDb();
        // Copies of the held one, a second apart: 5,002 in all.
        var columns = await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('InterfaceMessages')").ToListAsync();
        var values = columns.Select(c => c switch
        {
            "Id" => "upper(substr(h, 1, 8) || '-' || substr(h, 9, 4) || '-' || substr(h, 13, 4) || '-' || substr(h, 17, 4) || '-' || substr(h, 21, 12))",
            "SourceMessageId" => "'copy ' || n",
            "ReceivedUtc" => "strftime('%Y-%m-%d %H:%M:%S', \"ReceivedUtc\", '+' || n || ' seconds')",
            _ => $"\"{c}\"",
        });
        var insert = "INSERT INTO \"InterfaceMessages\" (" + string.Join(", ", columns.Select(c => $"\"{c}\"")) + ") SELECT " + string.Join(", ", values)
                     + " FROM \"InterfaceMessages\", (WITH RECURSIVE s(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM s WHERE n < 5001) SELECT n, hex(randomblob(16)) AS h FROM s)";
        await db.Database.ExecuteSqlRawAsync(insert);

        var cause = Assert.Single(await GroupsAsync());
        Assert.Equal((5_002, 5_002), (cause.Messages, cause.CanProcessAgain));
        Assert.Equal(new InterfaceProcessAgainDto(5_000, 2), await Send(Again(cause)));
        // The newest two are left. Those that went come back held for the same.
        var left = await db.InterfaceMessages.AsNoTracking().Where(m => m.Outcome == InterfaceMessageOutcome.Held).Select(m => new { m.Id, m.ReceivedUtc }).ToListAsync();
        Assert.Equal([Now.AddSeconds(5_000), Now.AddSeconds(5_001)], left.Select(m => m.ReceivedUtc).Order());
        await db.InterfaceMessages.Where(m => m.Outcome == InterfaceMessageOutcome.Waiting).ExecuteUpdateAsync(s => s
            .SetProperty(m => m.Outcome, InterfaceMessageOutcome.Held).SetProperty(m => m.HeldCause, InterfaceHeldCause.Unreadable).SetProperty(m => m.OutcomeReason, cause.Reason));

        Time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(new InterfaceProcessAgainDto(5_000, 2), await Send(Again(cause)));
        var ids = left.Select(m => m.Id).ToList();
        Assert.Equal(2, await db.InterfaceMessages.CountAsync(m => ids.Contains(m.Id) && m.Outcome == InterfaceMessageOutcome.Waiting));
    }

    private static ProcessInterfaceMessageGroupAgainCommand Again(InterfaceMessageGroupDto group) =>
        new(group.ConnectionId, group.Outcome, group.HeldCause, group.ReasonKey!);

    [Fact]
    public async Task A_message_processed_again_changes_a_call_only_by_the_workers_rules()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("B-1") { Seq = "1", Badge = "777", Units = "OLD" });
        await ImportAsync(connection, new Row("B-1") { Seq = "2", Units = "NEW" });
        AsAdmin();
        await AnswerAsync(connection.Id, CallForServiceMessage.OfficerListKey, "777", InterfaceAgencyCodes.CodeOf(Officer));
        var held = Assert.Single((await PageAsync(InterfaceMessageView.NeedsPerson)).Items);
        await Send(new ProcessInterfaceMessageAgainCommand(held.Id));
        await WorkAsync();

        Assert.Equal(InterfaceMessageOutcome.Superseded, (await MessageAsync(held.Id)).Outcome);
        Assert.Equal("NEW", Assert.Single(await StoredCallsAsync()).Units);
    }

    [Fact]
    public async Task Only_a_message_that_needs_a_person_goes_back_and_only_to_a_connection_that_receives()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("C-1"), new Row("C-2") { Badge = "777" }, new Row("C-3") { Badge = "777" });
        AsAdmin();
        var stored = Assert.Single((await PageAsync(InterfaceMessageView.Done)).Items);
        Assert.Equal("interface.message.not-held", (await Assert.ThrowsAsync<DomainException>(() => Send(new ProcessInterfaceMessageAgainCommand(stored.Id)))).Code);
        Assert.Contains("held or failed", (await Send(new GetInterfaceMessageQuery(stored.Id)))!.ProcessAgainRefusal);

        // What one carried is gone: it stays held, and the other goes back.
        var group = Assert.Single(await GroupsAsync());
        var held = (await PageAsync(InterfaceMessageView.NeedsPerson)).Items;
        await UpdateAsync(held[0].Id, clearedUtc: Now);
        Assert.Equal("interface.message.content-gone", (await Assert.ThrowsAsync<DomainException>(() => Send(new ProcessInterfaceMessageAgainCommand(held[0].Id)))).Code);
        var gone = (await Send(new GetInterfaceMessageQuery(held[0].Id)))!;
        Assert.Contains("no longer kept", gone.ProcessAgainRefusal);
        Assert.Null(gone.ContentKeptUntilUtc);
        Assert.Equal((2, 1), (Assert.Single(await GroupsAsync()).Messages, Assert.Single(await GroupsAsync()).CanProcessAgain));

        // Paused: nothing would take it, so it is not sent back to wait unseen.
        await ChangeAsync(connection, c => c.Pause(UserA, Now));
        var paused = Assert.Single(await GroupsAsync());
        Assert.Equal((0, "The connection is paused. Turn it on first."), (paused.CanProcessAgain, paused.WhyNot));
        Assert.True(paused.IsKept);
        Assert.Equal("interface.message.connection", (await Assert.ThrowsAsync<DomainException>(() => Send(Again(group)))).Code);
        Assert.Equal("interface.message.connection", (await Assert.ThrowsAsync<DomainException>(() => Send(new ProcessInterfaceMessageAgainCommand(held[1].Id)))).Code);

        // Retired: out of the monitor, unless it is asked for.
        await ChangeAsync(connection, c => c.Retire(UserA, Now));
        Assert.Empty(await GroupsAsync());
        Assert.Contains("retired", Assert.Single(await GroupsAsync(connection.Id)).WhyNot);
        // The list too: only when the connection is asked for.
        Assert.Empty((await PageAsync()).Items);
        Assert.NotEmpty((await Send(new GetInterfaceMessagesPageQuery(connection.Id, InterfaceMessageView.All))).Items);
    }

    [Fact]
    public async Task A_test_message_goes_back_while_the_connection_tests_and_not_once_it_is_live()
    {
        var connection = await DispatchAsync(InterfaceConnectionStatus.Test);
        Time.Advance(TimeSpan.FromMinutes(1));
        await Send(new Modules.Records.Application.Interfaces.Files.TestInterfaceFileCommand(connection.Id, File(new Row("T-1") { Badge = "777" })));
        await WorkAsync();
        AsAdmin();
        var group = Assert.Single(await GroupsAsync());
        Assert.True(group.TestMode);
        var page = await PageAsync();
        var held = Assert.Single(page.Items);
        // Not the agency's 90 days: the page and the days say so.
        Assert.Equal(7, page.Days);
        var today = DateOnly.FromDateTime(Now);
        Assert.InRange(today.DayNumber - (await Send(new GetInterfaceTrafficQuery(connection.Id, today, today))).ListedFrom.DayNumber, 6, 7);
        var detail = (await Send(new GetInterfaceMessageQuery(held.Id)))!;
        // Test messages are deleted after seven days, whatever the agency keeps.
        Assert.Equal(held.ReceivedUtc.AddDays(7), detail.ContentKeptUntilUtc);
        await AnswerAsync(connection.Id, CallForServiceMessage.OfficerListKey, "777", InterfaceAgencyCodes.CodeOf(Officer));
        Assert.Equal(1, (await Send(Again(group))).Messages);
        await WorkAsync();
        Assert.Equal(InterfaceMessageOutcome.Tested, (await MessageAsync(held.Id)).Outcome);
        Assert.Empty(await StoredCallsAsync());

        await Send(new Modules.Records.Application.Interfaces.Files.TestInterfaceFileCommand(connection.Id, File(new Row("T-2") { Badge = "778" })));
        await WorkAsync();
        AsAdmin();
        held = Assert.Single((await PageAsync(InterfaceMessageView.NeedsPerson)).Items);
        group = Assert.Single(await GroupsAsync());
        await ChangeAsync(connection, c => c.Activate(new InterfaceActivation(false, InterfaceDestinationKind.OwnSystem, false, false, false, UserA,
            DateOnly.FromDateTime(Now), Now)));
        // The monitor is about live messages now, and a test one can add nothing to the record.
        Assert.Empty((await PageAsync()).Items);
        Assert.Empty(await GroupsAsync());
        Assert.Contains("in test", (await Send(new GetInterfaceMessageQuery(held.Id)))!.ProcessAgainRefusal);
        Assert.Equal("interface.message.connection", (await Assert.ThrowsAsync<DomainException>(() => Send(new ProcessInterfaceMessageAgainCommand(held.Id)))).Code);
        Assert.Equal(0, (await Send(Again(group))).Messages);
    }

    [Fact]
    public async Task Errors_on_our_side_are_shown_as_retrying_and_a_failed_message_has_its_tries_again()
    {
        AsAdmin();
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live);
        await SetAsync(ConfigurationKeys.InterfaceSendTries, "3");
        Loopback.ScriptReading(connection.Id, LoopbackRead.Fail, LoopbackRead.Fail, LoopbackRead.Fail, LoopbackRead.Fail);
        var receipt = await ReceiveAsync(connection);
        await RunWorkerAsync();
        AsAdmin();
        var retrying = Assert.Single(await GroupsAsync());
        Assert.Equal((InterfaceMessageOutcome.Waiting, 1, 1), (retrying.Outcome, retrying.Messages, retrying.Retrying));
        Assert.True(Assert.Single((await PageAsync()).Items).Retrying);
        for (var i = 0; i < 2; i++)
        {
            Time.Advance(TimeSpan.FromHours(1));
            await RunWorkerAsync();
        }
        AsAdmin();
        var failed = Assert.Single(await GroupsAsync());
        Assert.Equal((InterfaceMessageOutcome.Failed, (InterfaceHeldCause?)null), (failed.Outcome, failed.HeldCause));

        Assert.Equal(1, (await Send(Again(failed))).Messages);
        await RunWorkerAsync();
        AsAdmin();
        Assert.Equal((InterfaceMessageOutcome.Waiting, 4), ((await MessageAsync(receipt.MessageId)).Outcome, (await MessageAsync(receipt.MessageId)).Attempts));
        Assert.Equal(1, Assert.Single(await GroupsAsync()).Retrying);
    }

    [Fact]
    public async Task A_call_the_reader_may_not_see_is_not_named_by_its_message()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("D-1"), new Row("D-2") { Nature = "RUNAWAY" });
        await RestrictAsync(await StartReportAsync("D-1"));

        // Holds interface.read and call.read, and sees neither call: the report is restricted, the other is about a child.
        ActAs(Investigator, AgencyA);
        ActWith(new HashSet<string> { Permissions.InterfaceRead, Permissions.CallRead, Permissions.IncidentRead });
        var page = await PageAsync();
        Assert.Equal(2, page.TotalCount);
        Assert.All(page.Items, i => Assert.Equal((true, (Guid?)null, (string?)null), (i.RecordWithheld, i.CallId, i.CallNumber)));
        Assert.DoesNotContain("D-1", JsonSerializer.Serialize(page));
        Assert.All(page.GetAuditSubjects(), s => Assert.Equal(AuditSubjects.InterfaceMessage, s.RecordType));
        var opened = (await Send(new GetInterfaceMessageQuery(await MessageOfAsync("D-1"))))!;
        Assert.True(opened.Message.RecordWithheld);
        Assert.DoesNotContain("D-1", JsonSerializer.Serialize(opened));

        // Who may see both is told, and their audit row names the calls.
        ActWith(new HashSet<string> { Permissions.InterfaceRead, Permissions.CallRead, Permissions.IncidentRead, Permissions.RestrictedJuvenile, Permissions.RestrictedSensitive });
        page = await PageAsync();
        Assert.Equal(["D-1", "D-2"], page.Items.Select(i => i.CallNumber).Order());
        Assert.Equal(2, page.GetAuditSubjects().Count(s => s.RecordType == AuditSubjects.CallForService));
        opened = (await Send(new GetInterfaceMessageQuery(await MessageOfAsync("D-1"))))!;
        Assert.Equal([(AuditSubjects.InterfaceMessage, opened.Message.Id), (AuditSubjects.CallForService, opened.Message.CallId!.Value)],
            opened.GetAuditSubjects().Select(s => (s.RecordType, s.RecordId!.Value)));

        // Without call.read no call is named, whatever the reader may read of the engine.
        ActWith(new HashSet<string> { Permissions.InterfaceRead });
        Assert.All((await PageAsync()).Items, i => Assert.True(i.RecordWithheld));
    }

    /// <summary>What it takes to open what a message carried, one permission at a time (D32): interface.content replaces none.</summary>
    [Fact]
    public async Task What_a_message_carried_opens_only_to_who_may_read_everything_in_it()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("E-1") { Caller = CallerName, Remarks = RemarkText });
        var id = await MessageOfAsync("E-1");
        string[] all = [Permissions.InterfaceRead, Permissions.InterfaceContent, Permissions.CallRemarks, Permissions.RestrictedJuvenile, Permissions.CallRead, Permissions.IncidentRead];

        void Hold(params string[] but)
        {
            ActAs(UserB, AgencyA);
            ActWith(all.Except(but).ToHashSet());
        }
        async Task RefusedAsync(string? told, params string[] but)
        {
            Hold(but);
            var refusal = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetInterfaceMessageContentQuery(id)));
            // Whose content was asked for is in the audit log, though it was refused.
            await using (var db = CreateDb())
            {
                var row = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
                    .Where(a => a.RequestName == nameof(GetInterfaceMessageContentQuery)).OrderByDescending(a => a.OccurredOnUtc).ThenByDescending(a => a.Id).FirstAsync();
                Assert.Equal((id, AuditSubjects.InterfaceMessage, AuditOutcomes.Denied), (row.AggregateId, row.RecordType, row.Outcome));
            }

            if (told is null)
                return;
            Assert.Contains(told, refusal.Message);
            // The page says so beforehand, in the same words.
            Assert.Equal(refusal.Message, (await Send(new GetInterfaceMessageQuery(id)))!.ContentRefusal);
        }

        await RefusedAsync(null, Permissions.InterfaceContent);
        await RefusedAsync(Permissions.CallRemarks, Permissions.CallRemarks);
        await RefusedAsync(Permissions.RestrictedJuvenile, Permissions.RestrictedJuvenile);
        await RefusedAsync("a record you may not see", Permissions.CallRead);

        Hold();
        Assert.Null((await Send(new GetInterfaceMessageQuery(id)))!.ContentRefusal);
        var content = await Send(new GetInterfaceMessageContentQuery(id));
        var item = Assert.Single(content.Items);
        Assert.Equal((CallerName, RemarkText), (item.Single(f => f.Name == "Caller").Value, item.Single(f => f.Name == "Remarks").Value));
        Assert.Equal([(AuditSubjects.InterfaceMessage, id), (AuditSubjects.CallForService, (await StoredCallAsync("E-1")).Id)],
            content.GetAuditSubjects().Select(s => (s.RecordType, s.RecordId!.Value)));

        // The call's report is restricted later: the message closes with it.
        await RestrictAsync(await StartReportAsync("E-1"));
        await RefusedAsync("a record you may not see");

        // Another agency has no such message.
        ActAs(UserB, AgencyB);
        ActWith(all.ToHashSet());
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetInterfaceMessageContentQuery(id)));
        Assert.Null(await Send(new GetInterfaceMessageQuery(id)));
        await Assert.ThrowsAnyAsync<Exception>(() => { ActWith(null); return Send(new ProcessInterfaceMessageAgainCommand(id)); });
        AssertNoLogLineHoldsTheContent();
        Assert.All(Logs.Lines, l => Assert.DoesNotContain("Zanzibarred", l));
    }

    /// <summary>A held message names no record on its row, though its fields name a call: opening it asks who may see that call.</summary>
    [Fact]
    public async Task A_held_message_about_a_call_the_reader_may_not_see_does_not_open_to_them()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("f-1"));
        await RestrictAsync(await StartReportAsync("f-1"));
        await ImportAsync(connection, new Row(" F-1 ") { Badge = "777", Remarks = RemarkText }, new Row("F-2") { Badge = "777" });
        AsAdmin();
        var held = (await PageAsync(InterfaceMessageView.NeedsPerson)).Items.OrderBy(i => i.BatchPosition).ToList();
        Assert.All(held, h => Assert.False(h.RecordWithheld));

        var may = new HashSet<string>
        {
            Permissions.InterfaceRead, Permissions.InterfaceContent, Permissions.CallRemarks, Permissions.RestrictedJuvenile, Permissions.CallRead, Permissions.IncidentRead,
        };
        ActAs(UserB, AgencyA);
        ActWith(may);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetInterfaceMessageContentQuery(held[0].Id)));
        Assert.NotNull(await Send(new GetInterfaceMessageContentQuery(held[1].Id)));
        ActWith(may.Append(Permissions.RestrictedSensitive).ToHashSet());
        // Who may see it is shown it, and the audit row names the call though the message's row does not.
        var content = await Send(new GetInterfaceMessageContentQuery(held[0].Id));
        Assert.Contains(AuditSubject.ById(AuditSubjects.CallForService, (await StoredCallAsync("f-1")).Id), content.GetAuditSubjects());
    }

    /// <summary>
    /// The ways a message can be about a call that neither its row nor the matching live today says: its number was made by an
    /// earlier version, it repeats a message that names the call, or another connection brought the call.
    /// </summary>
    [Fact]
    public async Task A_hidden_call_is_found_through_an_earlier_mapping_a_repeat_and_another_connection()
    {
        var may = new HashSet<string>
        {
            Permissions.InterfaceRead, Permissions.InterfaceContent, Permissions.CallRemarks, Permissions.RestrictedJuvenile, Permissions.CallRead, Permissions.IncidentRead,
        };
        async Task HiddenAsync(Guid messageId, bool hidden = true)
        {
            ActAs(UserB, AgencyA);
            ActWith(may);
            if (hidden)
                await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetInterfaceMessageContentQuery(messageId)));
            else
                Assert.NotNull(await Send(new GetInterfaceMessageContentQuery(messageId)));
            AsAdmin();
        }

        var connection = await DispatchAsync();
        var number = Lines.Single(l => l.To == CallForServiceMessage.CallNumber);
        await PutLiveAsync(connection.Id, [.. Lines.Except([number]), new(number.To, InterfaceMappingChangeKind.CaseAndSpacing, number.From, RemovePunctuation: true)]);
        await ImportAsync(connection, new Row("H-9"));
        await ImportAsync(connection, new Row("H-9"));
        await ImportAsync(connection, new Row("H-9") { Badge = "777" }, new Row("H-8") { Badge = "777" });
        await PutLiveAsync(connection.Id, Lines);
        await RestrictAsync(await StartReportAsync("H9"));
        AsAdmin();
        var held = (await PageAsync(InterfaceMessageView.NeedsPerson)).Items.OrderBy(i => i.BatchPosition).ToList();
        var repeat = Assert.Single((await PageAsync()).Items, i => i.Outcome == InterfaceMessageOutcome.Duplicate);
        Assert.False(repeat.RecordWithheld);
        await HiddenAsync(held[0].Id);
        await HiddenAsync(held[1].Id, hidden: false);
        await HiddenAsync(repeat.Id);

        // The repeat still, once the call goes by a number no version makes of what it carries; the held one no more.
        await using (var db = CreateDb())
            await db.CallsForService.IgnoreQueryFilters().ExecuteUpdateAsync(s => s.SetProperty(c => c.CallNumber, "Z-1").SetProperty(c => c.SourceKey, "Z-1"));
        await HiddenAsync(repeat.Id);
        await HiddenAsync(held[0].Id, hidden: false);

        // A test message of another connection to the same dispatch system.
        var second = await DispatchAsync(InterfaceConnectionStatus.Test);
        await Send(new Modules.Records.Application.Interfaces.Files.TestInterfaceFileCommand(second.Id, File(new Row("z-1"), new Row("Z-2"))));
        await WorkAsync();
        AsAdmin();
        var tests = (await Send(new GetInterfaceMessagesPageQuery(second.Id, InterfaceMessageView.All))).Items.OrderBy(i => i.BatchPosition).ToList();
        await HiddenAsync(tests[0].Id);
        await HiddenAsync(tests[1].Id, hidden: false);
    }

    [Fact]
    public async Task Content_no_longer_kept_and_content_nobody_can_read_are_said_and_not_shown()
    {
        AsAdmin();
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live);
        var bytes = await ReceiveBytesAsync(connection, [0xFF, 0xFE, 0x41]);
        var cleared = await ReceiveAsync(connection, "cleared");
        await UpdateAsync(cleared.MessageId, clearedUtc: Now);

        Assert.Equal("interface.message.unreadable",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new GetInterfaceMessageContentQuery(bytes.MessageId)))).Code);
        Assert.Equal("interface.message.content-gone",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new GetInterfaceMessageContentQuery(cleared.MessageId)))).Code);
        // One the agency does not have: nothing was opened, and the audit log does not say it was.
        var unknown = Guid.NewGuid();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetInterfaceMessageContentQuery(unknown)));
        await using var db = CreateDb();
        Assert.Equal(AuditOutcomes.NotFound, (await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(a => a.RequestName == nameof(GetInterfaceMessageContentQuery) && a.AggregateId == unknown)).Outcome);
    }

    [Theory]
    [InlineData(Permissions.InterfaceReplay)]
    [InlineData(Permissions.InterfaceContent)]
    [InlineData(Permissions.InterfaceRead)]
    public async Task Each_part_takes_its_own_permission(string permission)
    {
        AsAdmin();
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live);
        var id = (await ReceiveAsync(connection)).MessageId;
        ActWith(Permissions.All.Except([permission]).ToHashSet());
        Func<Task>[] asked = permission switch
        {
            Permissions.InterfaceReplay =>
            [
                () => Send(new ProcessInterfaceMessageAgainCommand(id)),
                () => Send(new ProcessInterfaceMessageGroupAgainCommand(connection.Id, InterfaceMessageOutcome.Held, null, "x")),
            ],
            Permissions.InterfaceContent => [() => Send(new GetInterfaceMessageContentQuery(id))],
            _ =>
            [
                () => Send(new GetInterfaceMessageGroupsQuery()), () => Send(new GetInterfaceMessagesPageQuery()), () => Send(new GetInterfaceMessageQuery(id)),
                () => Send(new GetInterfaceAlertQuery()), () => Send(new GetInterfaceTrafficQuery(connection.Id, new DateOnly(2026, 12, 21), new DateOnly(2026, 12, 21))),
            ],
        };
        foreach (var ask in asked)
            await Assert.ThrowsAsync<UnauthorizedAccessException>(ask);
    }

    [Fact]
    public async Task Another_agencys_messages_are_in_nothing()
    {
        AsAdmin();
        var theirs = await ConnectionAsync(InterfaceConnectionStatus.Live, AgencyB);
        Loopback.ScriptReading(theirs.Id, LoopbackRead.Unreadable);
        ActAs(UserB, AgencyB);
        await ReceiveAsync(theirs);
        await RunWorkerAsync();
        Time.Advance(TimeSpan.FromHours(2));
        Assert.Single((await Send(new GetInterfaceAlertQuery())).Problems);

        AsAdmin();
        Assert.Empty(await GroupsAsync());
        Assert.Empty(await GroupsAsync(theirs.Id));
        Assert.Equal(0, (await PageAsync()).TotalCount);
        Assert.Equal(0, (await PageAsync(connectionId: theirs.Id)).TotalCount);
        Assert.Empty((await Send(new GetInterfaceAlertQuery())).Problems);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new GetInterfaceTrafficQuery(theirs.Id, new DateOnly(2026, 12, 21), new DateOnly(2026, 12, 21))));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new ProcessInterfaceMessageGroupAgainCommand(theirs.Id, InterfaceMessageOutcome.Held, InterfaceHeldCause.Unreadable, "0")));
    }

    [Fact]
    public async Task The_alert_waits_the_agencys_minutes_names_a_connection_once_and_stops_after_the_agencys_days()
    {
        AsAdmin();
        await SetAsync(ConfigurationKeys.InterfaceNoAnswerAlertMinutes, "30");
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live);
        var testing = await ConnectionAsync(InterfaceConnectionStatus.Test);
        Loopback.ScriptReading(connection.Id, LoopbackRead.Unreadable, LoopbackRead.Unreadable);
        Loopback.ScriptReading(testing.Id, LoopbackRead.Unreadable);
        var since = Now;
        await ReceiveAsync(testing);
        await ReceiveAsync(connection, "one");
        await RunWorkerAsync();
        AsAdmin();
        Assert.Empty((await Send(new GetInterfaceAlertQuery())).Problems);

        Time.Advance(TimeSpan.FromMinutes(29));
        Assert.Empty((await Send(new GetInterfaceAlertQuery())).Problems);
        await ReceiveAsync(connection, "two");
        await RunWorkerAsync();
        AsAdmin();
        Time.Advance(TimeSpan.FromMinutes(1));
        var problem = Assert.Single((await Send(new GetInterfaceAlertQuery())).Problems);
        Assert.Equal((connection.Id, 2, 0, 0, since, since.AddMinutes(29)),
            (problem.ConnectionId, problem.Held, problem.Failed, problem.NotProcessed, problem.SinceUtc, problem.LatestUtc));

        // A message nobody can mend stays in the monitor, and stops calling for attention.
        Time.Advance(TimeSpan.FromDays(8));
        Assert.Empty((await Send(new GetInterfaceAlertQuery())).Problems);
        await SetAsync(ConfigurationKeys.InterfaceAlertDays, "9");
        Assert.Equal(2, Assert.Single((await Send(new GetInterfaceAlertQuery())).Problems).Held);
        await SetAsync(ConfigurationKeys.InterfaceAlertDays, "7");
        Assert.Contains(await GroupsAsync(), g => g.ConnectionId == connection.Id && g.Messages == 2);
    }

    [Fact]
    public async Task Messages_nobody_processes_are_late_and_in_the_alert_unless_their_connection_is_paused()
    {
        AsAdmin();
        await SetAsync(ConfigurationKeys.InterfaceNoAnswerAlertMinutes, "30");
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live);
        await ReceiveAsync(connection);
        Time.Advance(TimeSpan.FromMinutes(29));
        Assert.Equal(0, Assert.Single(await GroupsAsync()).Late);
        Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, Assert.Single(await GroupsAsync()).Late);
        Assert.Equal(1, Assert.Single((await Send(new GetInterfaceAlertQuery())).Problems).NotProcessed);

        await ChangeAsync(connection, c => c.Pause(UserA, Now));
        Assert.Equal((0, "The connection is paused. Turn it on first."), (Assert.Single(await GroupsAsync()).Late, Assert.Single(await GroupsAsync()).WhyNot));
        Assert.Empty((await Send(new GetInterfaceAlertQuery())).Problems);

        // On again, long after: it is only now being taken, so nothing has stopped until the minutes are over again.
        Time.Advance(TimeSpan.FromHours(5));
        await ChangeAsync(connection, c => c.Activate(
            new InterfaceActivation(false, InterfaceDestinationKind.OwnSystem, false, false, false, UserA, DateOnly.FromDateTime(Now), Now)));
        Assert.Equal(0, Assert.Single(await GroupsAsync()).Late);
        Assert.Empty((await Send(new GetInterfaceAlertQuery())).Problems);
        Time.Advance(TimeSpan.FromMinutes(31));
        Assert.Equal(1, Assert.Single(await GroupsAsync()).Late);
        Assert.Single((await Send(new GetInterfaceAlertQuery())).Problems);
    }

    /// <summary>A server that stops while it tries a message leaves it taken: that is no message on its way.</summary>
    [Fact]
    public async Task A_try_that_never_ends_is_late_too()
    {
        AsAdmin();
        await SetAsync(ConfigurationKeys.InterfaceNoAnswerAlertMinutes, "30");
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live);
        var receipt = await ReceiveAsync(connection);
        Time.Advance(TimeSpan.FromHours(1));
        await using (var db = CreateDb())
        {
            (await db.InterfaceMessages.SingleAsync(m => m.Id == receipt.MessageId)).Claim(Now, 10);
            using var engine = InterfaceEngineWork.Begin();
            await db.SaveChangesAsync();
        }
        Assert.Equal(0, Assert.Single(await GroupsAsync()).Late);
        Assert.False(Assert.Single((await PageAsync()).Items).Retrying);
        Time.Advance(TimeSpan.FromMinutes(30));
        Assert.Equal(1, Assert.Single(await GroupsAsync()).Late);
        Assert.Equal(1, Assert.Single((await Send(new GetInterfaceAlertQuery())).Problems).NotProcessed);
    }

    /// <summary>Counted on the agency's calendar, which is hours behind the UTC one the messages are stored in.</summary>
    [Fact]
    public async Task Traffic_is_counted_by_the_agencys_day_and_hour()
    {
        await SetAsync(ConfigurationKeys.TimeZoneId, "America/Chicago");
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("G-1"), new Row("G-2") { Badge = "777" }, new Row("G-3"));
        AsAdmin();
        var ids = (await PageAsync()).Items.OrderBy(i => i.BatchPosition).Select(i => i.Id).ToList();
        // 11:59 PM on 20 December, midnight and 12:59 AM on the 21st, in Chicago.
        await UpdateAsync(ids[0], new DateTime(2026, 12, 21, 5, 59, 0, DateTimeKind.Utc));
        await UpdateAsync(ids[1], new DateTime(2026, 12, 21, 6, 0, 0, DateTimeKind.Utc));
        await UpdateAsync(ids[2], new DateTime(2026, 12, 21, 6, 59, 59, DateTimeKind.Utc));
        var (sunday, monday) = (new DateOnly(2026, 12, 20), new DateOnly(2026, 12, 21));

        var days = await Send(new GetInterfaceTrafficQuery(connection.Id, sunday, monday));
        Assert.False(days.TestMode);
        // The list goes back 90 days from now: the day it starts in is listed in part, so the next is the first whole one.
        Assert.Equal(DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(Now, TimeZoneInfo.FindSystemTimeZoneById("America/Chicago")).AddDays(-90)).AddDays(1), days.ListedFrom);
        Assert.Equal([(sunday, 1, 1, 0), (monday, 2, 1, 1)], days.Rows.Select(r => (r.Day, r.Received, r.Used, r.Held)));
        Assert.All(days.Rows, r => Assert.Null(r.HourStartUtc));

        var hours = await Send(new GetInterfaceTrafficQuery(connection.Id, monday, monday, ByHour: true));
        var hour = Assert.Single(hours.Rows);
        Assert.Equal((new DateTime(2026, 12, 21, 6, 0, 0, DateTimeKind.Utc), 2), (hour.HourStartUtc!.Value, hour.Received));
        Assert.Equal([ids[2], ids[1]], (await Send(new GetInterfaceMessagesPageQuery(View: InterfaceMessageView.All, Day: monday))).Items.Select(i => i.Id));
    }

    /// <summary>The hour that comes twice when the clocks go back is two rows, 25 hours in all.</summary>
    [Fact]
    public async Task The_hour_the_clocks_repeat_is_counted_twice_over()
    {
        await SetAsync(ConfigurationKeys.TimeZoneId, "America/Chicago");
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("H-1"), new Row("H-2"));
        AsAdmin();
        var ids = (await PageAsync()).Items.Select(i => i.Id).ToList();
        // 1:30 AM twice on 1 November 2026: first by daylight time, then by standard time.
        await UpdateAsync(ids[0], new DateTime(2026, 11, 1, 6, 30, 0, DateTimeKind.Utc));
        await UpdateAsync(ids[1], new DateTime(2026, 11, 1, 7, 30, 0, DateTimeKind.Utc));
        var day = new DateOnly(2026, 11, 1);

        var rows = (await Send(new GetInterfaceTrafficQuery(connection.Id, day, day, ByHour: true))).Rows;
        Assert.Equal([new DateTime(2026, 11, 1, 6, 0, 0, DateTimeKind.Utc), new DateTime(2026, 11, 1, 7, 0, 0, DateTimeKind.Utc)], rows.Select(r => r.HourStartUtc!.Value));
        Assert.Equal(2, Assert.Single((await Send(new GetInterfaceTrafficQuery(connection.Id, day, day))).Rows).Received);
    }

    [Fact]
    public async Task What_is_asked_for_is_checked()
    {
        AsAdmin();
        var id = Guid.NewGuid();
        var day = new DateOnly(2026, 12, 1);
        await Assert.ThrowsAsync<ValidationException>(() => Send(new GetInterfaceTrafficQuery(id, day, day.AddDays(31))));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new GetInterfaceTrafficQuery(id, day, day.AddDays(-1))));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new GetInterfaceTrafficQuery(id, day, day.AddDays(1), ByHour: true)));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new GetInterfaceMessagesPageQuery(PageSize: 100_000)));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new ProcessInterfaceMessageGroupAgainCommand(id, InterfaceMessageOutcome.Skipped, null, "x")));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new ProcessInterfaceMessageGroupAgainCommand(id, InterfaceMessageOutcome.Held, null, "")));
    }
}
