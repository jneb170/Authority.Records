using System.Text;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Files;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Infrastructure.IntegrationTests.Calls;

/// <summary>
/// A dispatch file becomes calls for service (roadmap 1G.0 PR 5a, D8 to D10): each call kept as dispatch sent it, replaced by a
/// newer message and never by an older one, a repeat adding nothing, a day's file whole or not at all, a test adding no call,
/// and no report or link ever made by the worker (D17, D24).
/// </summary>
public sealed class CallImportTests : CallHarness
{
    [Fact]
    public async Task A_call_is_kept_as_dispatch_sent_it_with_its_caller_and_remarks_encrypted_apart()
    {
        var connection = await DispatchAsync();

        var batch = await ImportAsync(connection, new Row("26-1001")
        {
            Seq = "3", Cleared = "12/20/2026 15:10", Final = "disturbance", Place = "Oak Plaza", Units = "B12, B14", Officers = "Officer, O.",
            Badge = "412", Dispo = "RPT", Case = "2026-000777", Caller = CallerName, Phone = "972-555-0142", Remarks = RemarkText + "\nSecond line",
        });

        Assert.Equal((1, true, false), (batch.Messages, batch.Finished, batch.TestMode));
        // Kept, and a report suggested for it: its disposition says it needs one (PR 5b).
        Assert.Equal(1, Of(batch, InterfaceMessageOutcome.Suggested));
        var call = Assert.Single(await StoredCallsAsync());
        Assert.Equal((AgencyA, connection.Id, "26-1001", "2026-000777"), (call.AgencyId, call.ConnectionId, call.CallNumber, call.DispatchReportNumber));
        // US Central in December: six hours behind UTC.
        Assert.Equal(new DateTime(2026, 12, 20, 20, 5, 0, DateTimeKind.Utc), call.CallReceivedUtc);
        Assert.Equal(new DateTime(2026, 12, 20, 21, 10, 0, DateTimeKind.Utc), call.ClearedUtc);
        Assert.Null(call.DispatchedUtc);
        Assert.Equal(("THEFT", "disturbance", "2", "500 Oak St", "Oak Plaza", "Plano"),
            (call.TypeReceived, call.TypeClosed, call.Priority, call.Address, call.PlaceName, call.City));
        Assert.Equal(("B12, B14", "Officer, O.", Officer, "RPT", CallReportNeed.Needed),
            (call.Units, call.Officers, call.OfficerUserId, call.Disposition, call.ReportNeed));
        Assert.True(call.HasCaller && call.HasRemarks);

        await using var db = CreateDb();
        var apart = await db.CallRemarks.SingleAsync();
        Assert.Equal((call.Id, AgencyA), (apart.CallId, apart.AgencyId));
        var bytes = Encoding.UTF8.GetString(apart.Protected);
        Assert.DoesNotContain("Quillfeather", bytes);
        Assert.DoesNotContain("Zanzibarred", bytes);

        var message = await db.InterfaceMessages.Include(m => m.AttemptHistory).SingleAsync();
        Assert.Equal((InterfaceMessageOutcome.Suggested, 1, batch.BatchId, 1),
            (message.Outcome, message.AttemptHistory.Single().MappingVersion, message.BatchId, message.BatchPosition));
        Assert.DoesNotContain("26-1001", message.Summary ?? "");
        var named = await db.InterfaceMessageRecords.SingleAsync();
        Assert.Equal((message.Id, InterfaceMessageRecord.CallForServiceType, call.Id, AgencyA), (named.MessageId, named.RecordType, named.RecordId, named.AgencyId));

        // D17, D24: a disposition that needs a report makes none, and no link.
        Assert.False(await db.Incidents.IgnoreQueryFilters().AnyAsync());
        Assert.False(await db.CallIncidentLinks.IgnoreQueryFilters().AnyAsync());
        Assert.All(Logs.Lines, line => { Assert.DoesNotContain("Quillfeather", line); Assert.DoesNotContain("Zanzibarred", line); Assert.DoesNotContain("Oak St", line); });
    }

    [Fact]
    public async Task A_newer_message_replaces_the_call_whole_and_an_older_one_changes_nothing()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("26-2") { Seq = "2", Units = "B12", Remarks = RemarkText });

        var older = await ImportAsync(connection, new Row("26-2") { Seq = "1", Address = "1 Old Rd" });
        Assert.Equal(1, Of(older, InterfaceMessageOutcome.Superseded));
        Assert.Equal("500 Oak St", (await StoredCallAsync("26-2")).Address);

        // The newest by the source's own sequence, though the file lists it before the one it follows.
        var both = await ImportAsync(connection, new Row("26-2") { Seq = "4", Address = "4 New Rd" }, new Row("26-2") { Seq = "3", Address = "3 New Rd" });
        Assert.Equal((1, 1), (Of(both, InterfaceMessageOutcome.Stored), Of(both, InterfaceMessageOutcome.Superseded)));
        var call = await StoredCallAsync("26-2");
        // A message says the whole call: what it leaves out is emptied, the remarks included.
        Assert.Equal(("4 New Rd", (string?)null, false), (call.Address, call.Units, call.HasRemarks));
        await using var db = CreateDb();
        Assert.False(await db.CallRemarks.AnyAsync());
        // Every message about the call names it, the two that came too late included (D36).
        Assert.Equal(4, await db.InterfaceMessageRecords.CountAsync(r => r.RecordId == call.Id));
    }

    [Fact]
    public async Task Without_a_sequence_the_sources_time_of_the_update_decides_and_without_either_the_order_received()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection,
            new Row("26-3") { Updated = "12/20/2026 15:00", Address = "3 Noon St" }, new Row("26-3") { Updated = "12/20/2026 14:30", Address = "3 Early St" },
            new Row("26-4") { Address = "First" }, new Row("26-4") { Address = "Second" }, new Row("26-4") { Address = "Third" });

        Assert.Equal("3 Noon St", (await StoredCallAsync("26-3")).Address);
        Assert.Equal("Third", (await StoredCallAsync("26-4")).Address);
        await ImportAsync(connection, new Row("26-4") { Address = "Fourth" });
        Assert.Equal("Fourth", (await StoredCallAsync("26-4")).Address);
    }

    [Fact]
    public async Task The_same_file_twice_adds_nothing_and_a_call_put_back_as_it_was_is_put_back()
    {
        var connection = await DispatchAsync();
        Row[] day = [new("26-5") { Units = "B1" }, new("26-6") { Remarks = RemarkText }];
        await ImportAsync(connection, day);

        var again = await ImportAsync(connection, day);
        Assert.Equal(2, Of(again, InterfaceMessageOutcome.Duplicate));
        // The columns in another order say the same calls.
        var moved = Header.Split(',').Reverse().ToArray();
        var file = string.Join(',', moved) + "\n" + string.Join("\n", day.Select(r => string.Join(',', r.Csv.Split(',').Reverse()))) + "\n";
        Assert.Equal(2, Of(await ImportAsync(connection, Encoding.UTF8.GetBytes(file)), InterfaceMessageOutcome.Duplicate));

        await ImportAsync(connection, new Row("26-5") { Units = "B9" });
        Assert.Equal("B9", (await StoredCallAsync("26-5")).Units);
        var back = await ImportAsync(connection, [.. day, new Row("26-7")]);
        Assert.Equal((2, 1), (Of(back, InterfaceMessageOutcome.Stored), Of(back, InterfaceMessageOutcome.Duplicate)));
        Assert.Equal("B1", (await StoredCallAsync("26-5")).Units);
        Assert.Equal(3, (await StoredCallsAsync()).Count);
    }

    [Fact]
    public async Task An_older_file_uploaded_again_undoes_nothing_a_later_file_said()
    {
        var connection = await DispatchAsync();
        // The export gives no update number or time. Monday's call is general; on Tuesday it proves to be about a child.
        Row[] monday = [new("26-20"), new("26-21") { Nature = "WELFARE CHK" }, new("26-22")];
        await ImportAsync(connection, monday);
        await ImportAsync(connection, new Row("26-20") { Final = "RUNAWAY" }, new Row("26-21") { Units = "B4" });

        var again = await ImportAsync(connection, monday);
        Assert.Equal((1, 2), (Of(again, InterfaceMessageOutcome.Superseded), Of(again, InterfaceMessageOutcome.Duplicate)));
        Assert.Equal("RUNAWAY", (await StoredCallAsync("26-20")).TypeClosed);
        Assert.DoesNotContain("26-20", (await SeenByAsync(Officer)));

        // The way to get a held call in is to upload its file again once the code is answered: it adds what later files did not
        // bring, and still undoes nothing they did.
        await AnswerAsync(connection.Id, CallForServiceMessage.TypeListKey, "WELFARE CHK", CallForServiceMessage.GeneralType);
        again = await ImportAsync(connection, monday);
        Assert.Equal((2, 1), (Of(again, InterfaceMessageOutcome.Superseded), Of(again, InterfaceMessageOutcome.Stored)));
        Assert.Equal(("RUNAWAY", "B4"), ((await StoredCallAsync("26-20")).TypeClosed!, (await StoredCallAsync("26-21")).Units!));

        // Another file that says the same of one call is dispatch's newer word on it.
        await ImportAsync(connection, new Row("26-20"), new Row("26-23"));
        Assert.Null((await StoredCallAsync("26-20")).TypeClosed);
    }

    private async Task<string[]> SeenByAsync(Guid user)
    {
        As(user);
        var seen = (await Send(new GetCallsPageQuery())).Items.Select(c => c.CallNumber).ToArray();
        AsAdmin();
        return seen;
    }

    [Fact]
    public async Task A_held_call_uploaded_again_is_a_duplicate_until_its_code_is_answered_then_it_is_stored()
    {
        var connection = await DispatchAsync();
        Row[] day = [new("26-7") { Nature = "WELFARE CHK" }, new("26-8")];

        var first = await ImportAsync(connection, day);
        Assert.Equal((1, 1), (Of(first, InterfaceMessageOutcome.Held), Of(first, InterfaceMessageOutcome.Stored)));
        Assert.Equal(InterfaceHeldCause.UnmatchedCode, first.Counts.Single(c => c.Outcome == InterfaceMessageOutcome.Held).HeldCause);
        Assert.Equal(["26-8"], (await StoredCallsAsync()).Select(c => c.CallNumber));

        // Still unanswered: nothing new for a person to see, and the value is not counted twice.
        Assert.Equal(2, Of(await ImportAsync(connection, day), InterfaceMessageOutcome.Duplicate));
        var types = (await Send(new GetInterfaceCrosswalksQuery(connection.Id))).Single(l => l.ListKey == CallForServiceMessage.TypeListKey);
        Assert.Equal(("WELFARE CHK", 1), types.Entries.Where(e => e.Disposition == InterfaceCrosswalkDisposition.NoneYet).Select(e => (e.TheirValue, e.TimesHeld)).Single());

        // The cleaner deletes an unanswered value with the content that carried it (D32): sent again, it is listed again.
        await using (var db = CreateDb())
            await db.InterfaceCrosswalkEntries.IgnoreQueryFilters().Where(e => e.Disposition == InterfaceCrosswalkDisposition.NoneYet).ExecuteDeleteAsync();
        Assert.Equal(2, Of(await ImportAsync(connection, day), InterfaceMessageOutcome.Duplicate));
        types = (await Send(new GetInterfaceCrosswalksQuery(connection.Id))).Single(l => l.ListKey == CallForServiceMessage.TypeListKey);
        Assert.Equal("WELFARE CHK", types.Entries.Single(e => e.Disposition == InterfaceCrosswalkDisposition.NoneYet).TheirValue);

        await AnswerAsync(connection.Id, CallForServiceMessage.TypeListKey, "WELFARE CHK", CallForServiceMessage.GeneralType);
        var answered = await ImportAsync(connection, day);
        Assert.Equal(2, Of(answered, InterfaceMessageOutcome.Stored));
        Assert.Equal(2, (await StoredCallsAsync()).Count);
    }

    [Fact]
    public async Task A_file_uploaded_again_after_its_mapping_changed_is_read_by_the_new_mapping()
    {
        var connection = await DispatchAsync();
        Row[] day = [new("26-9") { Place = "Oak Plaza" }];
        await ImportAsync(connection, day);

        await PutLiveAsync(connection.Id, Lines.Where(l => l.To != CallForServiceMessage.PlaceName).ToList());
        Assert.Equal(1, Of(await ImportAsync(connection, day), InterfaceMessageOutcome.Stored));
        Assert.Null((await StoredCallAsync("26-9")).PlaceName);
        Assert.Equal(1, Of(await ImportAsync(connection, day), InterfaceMessageOutcome.Duplicate));
    }

    [Fact]
    public async Task A_number_dispatch_uses_again_months_later_is_another_call()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("0001") { Received = "01/02/2026 08:00" }, new Row("0001") { Received = "12/20/2026 08:00", Address = "9 Later St" });
        // An update to the earlier of them finds it.
        await ImportAsync(connection, new Row("0001") { Received = "01/02/2026 08:00", Units = "B2" });

        var calls = await StoredCallsAsync();
        Assert.Equal([(1, "500 Oak St", "B2"), (2, "9 Later St", null)], calls.Select(c => (c.SourceKeyUse, c.Address!, c.Units)));
    }

    [Fact]
    public async Task A_days_file_of_two_thousand_calls_goes_in_whole_and_the_worker_takes_it_batch_after_batch()
    {
        var connection = await DispatchAsync();
        var receipt = await Send(new ImportInterfaceFileCommand(connection.Id,
            File(Enumerable.Range(1, 2_000).Select(n => new Row($"26-{n:D6}") { Remarks = n % 2 == 0 ? RemarkText : "" }).ToArray())));
        Assert.Equal(2_000, receipt.Items);

        var passes = 0;
        while (await RunWorkerAsync(new Shared.Infrastructure.Interfaces.InboundMessageWorkerOptions { BatchSize = 500 }) == 500)
            passes++;

        Assert.Equal(4, passes);
        var batch = (await Send(new GetInterfaceBatchQuery(receipt.BatchId)))!;
        Assert.Equal((2_000, true, 2_000), (batch.Messages, batch.Finished, Of(batch, InterfaceMessageOutcome.Stored)));
        Assert.Equal("Avery Admin", batch.UploadedBy);
        await using var db = CreateDb();
        Assert.Equal((2_000, 1_000), (await db.CallsForService.CountAsync(), await db.CallRemarks.CountAsync()));
    }

    [Fact]
    public async Task A_test_file_is_mapped_and_adds_no_call()
    {
        var connection = await DispatchAsync(InterfaceConnectionStatus.Test);
        var receipt = await Send(new TestInterfaceFileCommand(connection.Id, File(new Row("26-10"), new Row("26-11") { Nature = "NOBODY ANSWERED" })));
        await RunWorkerAsync();

        var batch = (await Send(new GetInterfaceBatchQuery(receipt.BatchId)))!;
        Assert.True(batch.TestMode);
        Assert.Equal(batch.Counts, (await Send(new GetInterfaceTestBatchQuery(receipt.BatchId)))!.Counts);
        Assert.Equal((1, 1), (Of(batch, InterfaceMessageOutcome.Tested), Of(batch, InterfaceMessageOutcome.Held)));
        await using var db = CreateDb();
        Assert.False(await db.CallsForService.IgnoreQueryFilters().AnyAsync());
        Assert.False(await db.InterfaceMessageRecords.AnyAsync());

        // A live connection takes no test file, and one in test no import.
        Assert.Equal("interface.file.status",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new ImportInterfaceFileCommand(connection.Id, File(new Row("26-12")))))).Code);
        var live = await DispatchAsync();
        Assert.Null(await Send(new GetInterfaceTestBatchQuery((await ImportAsync(live, new Row("26-13"))).BatchId)));
        Assert.Equal("interface.file.status",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new TestInterfaceFileCommand(live.Id, File(new Row("26-12")))))).Code);
    }

    [Theory]
    [InlineData("Call No,Call No\n1,2\n")]
    [InlineData("<!DOCTYPE calls [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><calls><call><n>&x;</n></call></calls>")]
    [InlineData("[{\"Call No\":\"26-1\"},")]
    [InlineData("PK\u0003\u0004archive")]
    public async Task A_file_that_cannot_be_read_is_refused_whole_and_nothing_of_it_is_stored(string content)
    {
        var connection = await DispatchAsync();
        var refusal = await Assert.ThrowsAsync<DomainException>(() => Send(new ImportInterfaceFileCommand(connection.Id, Encoding.UTF8.GetBytes(content))));
        Assert.StartsWith("interface.file.", refusal.Code);
        await using var db = CreateDb();
        Assert.False(await db.InterfaceMessages.AnyAsync());
        Assert.False(await db.InterfaceMessageContents.AnyAsync());
    }

    [Fact]
    public async Task A_file_with_no_calls_and_a_connector_that_takes_no_file_are_refused()
    {
        var connection = await DispatchAsync();
        var empty = await Assert.ThrowsAsync<DomainException>(() => Send(new ImportInterfaceFileCommand(connection.Id, Encoding.UTF8.GetBytes(Header + "\n"))));
        Assert.Equal("interface.file.unreadable", empty.Code);

        var loopback = await ConnectionAsync(InterfaceConnectionStatus.Live);
        var refusal = await Assert.ThrowsAsync<DomainException>(() => Send(new ImportInterfaceFileCommand(loopback.Id, File(new Row("1")))));
        Assert.Equal("interface.file.connector", refusal.Code);
        Assert.Equal([connection.Id], (await Send(new GetInterfaceFileConnectionsQuery())).Select(c => c.Id));
    }

    [Fact]
    public async Task Another_agencys_connection_and_batch_are_not_found_and_nothing_is_stored()
    {
        var theirs = await DispatchAsync(agencyId: AgencyB);
        var batch = await ImportAsync(theirs, new Row("B-1"));
        AsAdmin();

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ImportInterfaceFileCommand(theirs.Id, File(new Row("B-2")))));
        Assert.Equal("Connection not found.", refusal.Message);
        Assert.Null(await Send(new GetInterfaceBatchQuery(batch.BatchId)));
        Assert.Empty(await Send(new GetInterfaceFileConnectionsQuery()));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new GetCallNumberingBreaksQuery(theirs.Id, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31))));
        await using var db = CreateDb();
        Assert.Equal(1, await db.InterfaceMessages.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task A_small_file_whose_calls_would_come_to_many_times_its_size_is_refused_whole()
    {
        var connection = await DispatchAsync();
        // About a megabyte: 200 columns with long names, and rows of nothing but commas, each stored with every name again.
        var header = string.Join(',', Enumerable.Range(0, 200).Select(i => $"{i:000}" + new string('x', 197)));
        var row = new string(',', 199) + "\n";
        var file = Encoding.UTF8.GetBytes(header + "\n" + string.Concat(Enumerable.Repeat(row, 1_000)));
        Assert.True(file.Length < 1024 * 1024);

        var refusal = await Assert.ThrowsAsync<DomainException>(() => Send(new ImportInterfaceFileCommand(connection.Id, file)));

        Assert.Equal("interface.file.size", refusal.Code);
        await using var db = CreateDb();
        Assert.Equal(0, await db.InterfaceMessages.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task Breaks_in_dispatchs_numbering_name_only_the_missing_numbers()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("26-0007"), new Row("26-0008"), new Row("26-0012") { Nature = "RUNAWAY" }, new Row("26-0013"),
            new Row("26-0099") { Received = "11/02/2026 10:00" });

        var found = await Send(new GetCallNumberingBreaksQuery(connection.Id, new DateOnly(2026, 12, 20), new DateOnly(2026, 12, 20)));

        // The runaway call is held, so its number is not missing, whoever asks.
        Assert.False(found.More);
        Assert.Equal([new CallNumberingBreakDto("26-0009", "26-0011", 3)], found.Breaks);
    }

    [Fact]
    public async Task An_officer_who_left_still_names_their_calls_and_is_not_offered_for_a_new_answer()
    {
        var connection = await DispatchAsync();
        var officers = (await Send(new GetInterfaceCrosswalksQuery(connection.Id))).Single(l => l.ListKey == CallForServiceMessage.OfficerListKey);
        Assert.Contains(officers.OurCodes, c => c.Label == "Olive Officer");
        Assert.DoesNotContain(officers.OurCodes, c => c.Label == "Fern Former");
        Assert.Equal("Olive Officer", officers.Entries.Single(e => e.TheirValue == "412").OurLabel);

        var refusal = await Assert.ThrowsAsync<DomainException>(() =>
            AnswerAsync(connection.Id, CallForServiceMessage.OfficerListKey, "9", InterfaceAgencyCodes.CodeOf(Former)));
        Assert.Equal("interface.crosswalk.our-value", refusal.Code);

        // Answered while they were here: the message still finds them.
        await using (var db = CreateDb())
        {
            db.InterfaceCrosswalkEntries.Add(InterfaceCrosswalkEntry.Answered(JurisdictionId, AgencyA, InterfaceCrosswalkOwnerKind.Connection, connection.Id,
                CallForServiceMessage.OfficerListKey, "9", InterfaceCrosswalkDisposition.MapTo, InterfaceAgencyCodes.CodeOf(Former), UserA, Now));
            await db.SaveChangesAsync();
        }
        await ImportAsync(connection, new Row("26-20") { Badge = "9" });
        Assert.Equal(Former, (await StoredCallAsync("26-20")).OfficerUserId);
    }
}
