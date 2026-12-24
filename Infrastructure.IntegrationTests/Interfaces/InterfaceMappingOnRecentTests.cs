using System.Text.Json;
using Infrastructure.IntegrationTests.Calls;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Domain.Entities.Interfaces;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// A mapping version run on the last messages that came (roadmap 1G.0 PR 15b, D32): beside the live version, with nothing applied; only for who could open the messages, and of
/// those only the ones they could open, in every number.
/// </summary>
public sealed class InterfaceMappingOnRecentTests : CallHarness
{
    private static readonly string[] All =
    [
        Permissions.InterfaceRead, Permissions.InterfaceConfigure, Permissions.InterfaceContent, Permissions.CallRemarks, Permissions.RestrictedJuvenile, Permissions.CallRead,
        Permissions.IncidentRead,
    ];

    private void Hold(params string[] but)
    {
        ActAs(UserB, AgencyA);
        ActWith(All.Except(but).ToHashSet());
    }

    private async Task<Guid> DraftAsync(Guid connectionId, Func<IEnumerable<InterfaceMappingLineDto>, IEnumerable<InterfaceMappingLineDto>> change)
    {
        AsAdmin();
        var type = InterfaceMessageTypes.CallForService;
        var id = await Send(new CreateInterfaceMappingDraftCommand(connectionId, type.Key, type.Version, null));
        var draft = await Send(new GetInterfaceMappingQuery(connectionId, id));
        await Send(new SaveInterfaceMappingDraftCommand(connectionId, id, change(Lines).ToList(), draft.Version.Revision));
        return id;
    }

    private Task<InterfaceMappingOnRecentDto> RunAsync(InterfaceConnection connection, Guid mappingId) => Send(new RunInterfaceMappingOnRecentQuery(connection.Id, mappingId));

    private async Task<string> StoredAsync()
    {
        await using var db = CreateDb();
        return JsonSerializer.Serialize(new
        {
            Messages = await db.InterfaceMessages.IgnoreQueryFilters().AsNoTracking().OrderBy(m => m.Id).Select(m => new { m.Id, m.Version, m.Outcome, m.Attempts }).ToListAsync(),
            Calls = await db.CallsForService.IgnoreQueryFilters().AsNoTracking().OrderBy(c => c.Id).Select(c => new { c.Id, c.Version }).ToListAsync(),
            Codes = await db.InterfaceCrosswalkEntries.IgnoreQueryFilters().AsNoTracking().OrderBy(c => c.Id).Select(c => new { c.Id, c.Revision }).ToListAsync(),
        });
    }

    [Fact]
    public async Task A_draft_is_run_beside_the_live_version_and_says_what_would_come_out_differently_and_applies_nothing()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("R-1") { Caller = CallerName, Remarks = RemarkText }, new Row("R-2"));
        // The caller goes to no field of ours any more.
        var draft = await DraftAsync(connection.Id, lines => lines.Where(l => l.To != CallForServiceMessage.CallerName));
        var stored = await StoredAsync();

        Hold();
        var run = await RunAsync(connection, draft);

        Assert.Equal((2, 1, 2, 2, 0, 0, 0), (run.Number, run.ComparedWith, run.Messages, run.Mapped, run.Held, run.Skipped, run.NotRead));
        Assert.Equal((1, 1, 0, 0), (run.Same, run.Different, run.HeldOnlyNow, run.HeldOnlyLive));
        Assert.Equal([(CallForServiceMessage.CallerName, 1)], run.Fields.Select(f => (f.Field, f.Messages)));
        var example = Assert.Single(run.Examples);
        Assert.Equal(("Mapped", "Mapped", (string?)null), (example.LiveOutcome, example.NowOutcome, example.Reason));
        var change = Assert.Single(example.Changes);
        Assert.Equal((1, CallForServiceMessage.CallerName, CallerName, (string?)null), (change.Item, change.Field, change.Live, change.Now));
        Assert.Equal(0, run.LeftOut);
        // Each message that was run was opened, and so was the call it is about: the one that comes out the same is in the counts, though it is not shown.
        var opened = run.GetAuditSubjects().Select(s => (s.RecordType, s.RecordId!.Value)).ToList();
        Assert.Equal(4, opened.Count);
        Assert.Equal(2, opened.Count(s => s.RecordType == AuditSubjects.InterfaceMessage));
        Assert.Contains((AuditSubjects.InterfaceMessage, example.MessageId), opened);
        Assert.Contains((AuditSubjects.CallForService, (await StoredCallAsync("R-1")).Id), opened);
        Assert.Contains((AuditSubjects.CallForService, (await StoredCallAsync("R-2")).Id), opened);
        Assert.Equal(stored, await StoredAsync());
        AssertNoLogLineHoldsTheContent();
        await using var db = CreateDb();
        var row = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.RequestName == nameof(RunInterfaceMappingOnRecentQuery));
        Assert.DoesNotContain("Quillfeather", row.Message + row.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_a_version_would_hold_and_what_it_would_let_through_are_counted_apart()
    {
        var connection = await DispatchAsync();
        // Held by the live version for its badge, which the draft does not read.
        await ImportAsync(connection, new Row("S-1") { Badge = "777" }, new Row("S-2") { Caller = CallerName });
        var draft = await DraftAsync(connection.Id, lines => lines.Where(l => l.To != CallForServiceMessage.Officer && l.To != CallForServiceMessage.CallNumber));

        Hold();
        var run = await RunAsync(connection, draft);
        // With no call number both are held.
        Assert.Equal((2, 0, 2, 0), (run.Messages, run.Mapped, run.Held, run.Same));
        Assert.Equal((1, 0), (run.HeldOnlyNow, run.HeldOnlyLive));
        // The one held by both comes out another way too, so its fields are counted.
        Assert.Contains((CallForServiceMessage.CallNumber, 1), run.Fields.Select(f => (f.Field, f.Messages)));
        Assert.Equal([(InterfaceHeldCause.RequiredFieldMissing, 2)], run.HeldFor.Select(h => (h.Cause, h.Messages)));
        Assert.Equal(2, run.Examples.Count);
        Assert.All(run.Examples, e => Assert.Equal(("Held", run.HeldFor[0].Reason), (e.NowOutcome, e.Reason)));

        AsAdmin();
        await Send(new DiscardInterfaceMappingDraftCommand(connection.Id, draft, (await Send(new GetInterfaceMappingQuery(connection.Id, draft))).Version.Revision));
        var other = await DraftAsync(connection.Id, lines => lines.Where(l => l.To != CallForServiceMessage.Officer));
        Hold();
        run = await RunAsync(connection, other);
        Assert.Equal((2, 0, 0, 1), (run.Mapped, run.Held, run.HeldOnlyNow, run.HeldOnlyLive));
        Assert.Equal((1, 0), (run.Same, run.Different));
        Assert.Equal(("Held", "Mapped"), (Assert.Single(run.Examples).LiveOutcome, run.Examples[0].NowOutcome));
    }

    [Fact]
    public async Task A_call_with_nothing_to_keep_in_a_field_it_needs_is_held_as_the_worker_holds_it()
    {
        var connection = await DispatchAsync();
        // A number of control characters only, which a call cannot keep.
        await ImportAsync(connection, new Row("S-3"), new Row("\u0001\u0002"));
        await using (var db = CreateDb())
            Assert.Equal("Call number is required and came out empty.",
                (await db.InterfaceMessages.IgnoreQueryFilters().SingleAsync(m => m.Outcome == InterfaceMessageOutcome.Held)).OutcomeReason);

        var draft = await DraftAsync(connection.Id, lines => lines.Where(l => l.To != CallForServiceMessage.CallerName));
        Hold();
        var run = await RunAsync(connection, draft);
        Assert.Equal((2, 1, 1, 2), (run.Messages, run.Mapped, run.Held, run.Same));
        Assert.Equal((InterfaceHeldCause.RequiredFieldMissing, "Call number is required and came out empty."), (Assert.Single(run.HeldFor).Cause, run.HeldFor[0].Reason));
    }

    [Fact]
    public async Task No_more_than_the_last_hundred_are_run()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, Enumerable.Range(1, RunInterfaceMappingOnRecentHandler.MostMessages + 1).Select(i => new Row($"M-{i:000}") { Caller = i == 1 ? CallerName : "" }).ToArray());
        var draft = await DraftAsync(connection.Id, lines => lines.Where(l => l.To != CallForServiceMessage.CallerName));
        Hold();
        var run = await RunAsync(connection, draft);
        // The oldest is the one that would have come out another way.
        Assert.Equal((RunInterfaceMappingOnRecentHandler.MostMessages, RunInterfaceMappingOnRecentHandler.MostMessages), (run.Messages, run.Same));
    }

    [Fact]
    public async Task The_live_version_itself_and_a_connection_with_none_are_compared_with_nothing()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("T-1"), new Row("T-2") { Badge = "777" });
        AsAdmin();
        var live = (await Send(new GetInterfaceMappingsQuery(connection.Id))).Single();
        Hold();
        var run = await RunAsync(connection, live.Id);
        Assert.Equal(((int?)null, 2, 1, 1, 0, 0), (run.ComparedWith, run.Messages, run.Mapped, run.Held, run.Same, run.Different));
        // The one that would be held is shown with why, and nothing beside it.
        var held = Assert.Single(run.Examples);
        Assert.Equal((null, "Held", 0), (held.LiveOutcome, held.NowOutcome, held.Changes.Count));
    }

    [Theory]
    [InlineData(Permissions.CallRemarks)]
    [InlineData(Permissions.RestrictedJuvenile)]
    public async Task Who_could_not_open_such_messages_is_told_no_count_either_and_the_mapping_says_why_beforehand(string without)
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("U-1") { Caller = CallerName });
        var draft = await DraftAsync(connection.Id, lines => lines.Where(l => l.To != CallForServiceMessage.CallerName));

        // Whoever writes the draft chooses what it asks of a value, so a count is an answer about what the messages say.
        Hold(without);
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => RunAsync(connection, draft));
        Assert.Contains(without, refused.Message);
        Assert.Equal(refused.Message, (await Send(new GetInterfaceMappingQuery(connection.Id, draft))).RecentRefusal);
        Hold();
        Assert.Null((await Send(new GetInterfaceMappingQuery(connection.Id, draft))).RecentRefusal);
        Assert.Equal((1, 1), ((await RunAsync(connection, draft)).Messages, (await RunAsync(connection, draft)).Different));
    }

    [Fact]
    public async Task A_message_about_a_record_the_reader_may_not_see_is_not_run_and_is_in_no_number_but_that_of_those_left_out()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("V-1") { Caller = CallerName }, new Row("V-2"));
        As(Officer);
        var number = await Send(new CreateIncidentCommand(Details(), FromCallId: (await StoredCallAsync("V-1")).Id));
        Guid incident;
        await using (var db = CreateDb())
            incident = (await db.Incidents.IgnoreQueryFilters().SingleAsync(i => i.RecordNumber == number && i.AgencyId == AgencyA)).Id;
        await RestrictAsync(incident);
        // Held, so its row names no call: its fields do.
        await ImportAsync(connection, new Row(" v-1 ") { Badge = "777", Caller = CallerName });
        var draft = await DraftAsync(connection.Id, lines => lines.Where(l => l.To != CallForServiceMessage.CallerName));

        Hold();
        var run = await RunAsync(connection, draft);
        Assert.Equal((1, 1, 0, 2), (run.Messages, run.Same, run.Different, run.LeftOut));
        Assert.Empty(run.Examples);
        Assert.Empty(run.Fields);
        // Those left out were not opened for the reader, so the audit row names the other one alone.
        Assert.Equal((await StoredCallAsync("V-2")).Id, Assert.Single(run.GetAuditSubjects(), s => s.RecordType == AuditSubjects.CallForService).RecordId);
        Assert.DoesNotContain("Quillfeather", JsonSerializer.Serialize(run), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Permissions.InterfaceConfigure)]
    [InlineData(Permissions.InterfaceContent)]
    public async Task It_takes_configuring_and_opening_content(string without)
    {
        var connection = await DispatchAsync();
        AsAdmin();
        var live = (await Send(new GetInterfaceMappingsQuery(connection.Id))).Single();
        Hold(without);
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => RunAsync(connection, live.Id));
    }

    [Fact]
    public async Task Content_that_is_gone_is_not_run_and_another_agency_finds_nothing()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("W-1"), new Row("W-2"));
        AsAdmin();
        var live = (await Send(new GetInterfaceMappingsQuery(connection.Id))).Single();
        await using (var db = CreateDb())
        {
            var first = await db.InterfaceMessages.IgnoreQueryFilters().OrderBy(m => m.BatchPosition).Select(m => m.Id).FirstAsync();
            await db.InterfaceMessages.IgnoreQueryFilters().Where(m => m.Id == first).ExecuteUpdateAsync(s => s.SetProperty(m => m.ContentClearedUtc, Now));
        }
        Hold();
        Assert.Equal(1, (await RunAsync(connection, live.Id)).Messages);

        ActAs(UserB, AgencyB);
        ActWith(All.ToHashSet());
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(connection, live.Id));
    }
}
