using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Interfaces.Files;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Application.Incidents.Commands.RestoreIncident;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// Which calls make a suggestion and what it says (roadmap 1G.0, D13, D14): a call that needs a report and has none, and a change to
/// what a report took from its call; nothing else, never the caller or the remarks, and never a change to a record.
/// </summary>
public sealed class SuggestionMakingTests : SuggestionHarness
{
    [Fact]
    public async Task A_call_that_needs_a_report_and_has_none_makes_one_and_nothing_else_does()
    {
        var connection = await DispatchAsync();
        var batch = await ImportAsync(connection,
            Needed("26-0001") with { Place = "Corner Store", Caller = CallerName, Phone = "9725550142", Remarks = RemarkText },
            new Row("26-0002") { Dispo = "NR" }, new Row("26-0003"));

        Assert.Equal((1, 2), (Of(batch, InterfaceMessageOutcome.Suggested), Of(batch, InterfaceMessageOutcome.Stored)));
        var call = await StoredCallAsync("26-0001");
        var suggestion = await StoredSuggestionAsync();
        Assert.Equal((InterfaceSuggestionKind.NewReport, InterfaceSuggestionStatus.Waiting, call.Id, connection.Id, AgencyA, 1, (Guid?)null),
            (suggestion.Kind, suggestion.Status, suggestion.CallId, suggestion.ConnectionId, suggestion.AgencyId, suggestion.Revision, suggestion.RecordId));
        Assert.Equal(["call-number", "received-at", "address", "place-name", "city"], Fields(suggestion));
        Assert.Equal(("26-0001", "2026-12-20T20:05:00Z", "500 Oak St", "Corner Store", "Plano"),
            (Proposed(suggestion, "call-number"), Proposed(suggestion, "received-at"), Proposed(suggestion, "address"), Proposed(suggestion, "place-name"),
                Proposed(suggestion, "city")));
        // D11: neither what the caller said nor who they are, nor that dispatch sent them.
        Assert.DoesNotContain("Quillfeather", suggestion.ProposedJson);
        Assert.DoesNotContain("Zanzibarred", suggestion.ProposedJson);
        Assert.DoesNotContain("9725550142", suggestion.ProposedJson);
        Assert.Empty(await ReportsAsync());
    }

    [Fact]
    public async Task A_newer_message_refreshes_the_one_that_waits_and_withdraws_it_when_no_report_is_needed()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, Needed("26-0001") with { Seq = "1" });

        // Something the suggestion doesn't say: it stays as it was.
        var same = await ImportAsync(connection, Needed("26-0001") with { Seq = "2", Units = "12A", Caller = CallerName, Remarks = RemarkText });
        Assert.Equal(1, Of(same, InterfaceMessageOutcome.Stored));
        Assert.Equal((1, (DateTime?)null), ((await StoredSuggestionAsync()).Revision, (await StoredSuggestionAsync()).RefreshedUtc));

        var moved = await ImportAsync(connection, Needed("26-0001") with { Seq = "3", Address = "700 Elm St" });
        Assert.Equal(1, Of(moved, InterfaceMessageOutcome.Suggested));
        var refreshed = await StoredSuggestionAsync();
        Assert.Equal((2, "700 Elm St", InterfaceSuggestionStatus.Waiting), (refreshed.Revision, Proposed(refreshed, "address"), refreshed.Status));

        await ImportAsync(connection, new Row("26-0001") { Seq = "4", Dispo = "NR", Address = "700 Elm St" });
        Assert.Equal(InterfaceSuggestionStatus.Withdrawn, (await StoredSuggestionAsync()).Status);
        AsAdmin();
        Assert.Empty((await QueueAsync()).Items);
        Assert.Single((await QueueAsync(SuggestionQueueView.Settled)).Items);

        // Dispatch says again that it needs one: nobody answered the first, so another is made.
        await ImportAsync(connection, Needed("26-0001") with { Seq = "5", Address = "700 Elm St" });
        Assert.Equal([InterfaceSuggestionStatus.Withdrawn, InterfaceSuggestionStatus.Waiting], (await StoredSuggestionsAsync()).Select(s => s.Status));
    }

    [Fact]
    public async Task One_that_was_answered_is_not_made_again_until_dispatch_has_said_otherwise()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, Needed("26-0001") with { Seq = "1" });
        As(Supervisor);
        await Send(new RejectSuggestionCommand((await StoredSuggestionAsync()).Id, 1, InterfaceSuggestionRejection.NoReportNeeded));

        AsAdmin();
        var again = await ImportAsync(connection, Needed("26-0001") with { Seq = "2", Address = "700 Elm St" });
        Assert.Equal(1, Of(again, InterfaceMessageOutcome.Stored));
        Assert.Single(await StoredSuggestionsAsync());

        await ImportAsync(connection, new Row("26-0001") { Seq = "3", Dispo = "NR" });
        await ImportAsync(connection, Needed("26-0001") with { Seq = "4" });
        Assert.Equal([InterfaceSuggestionStatus.Rejected, InterfaceSuggestionStatus.Waiting], (await StoredSuggestionsAsync()).Select(s => s.Status));
    }

    [Fact]
    public async Task A_test_message_makes_none()
    {
        var connection = await DispatchAsync(InterfaceConnectionStatus.Test);
        await Send(new TestInterfaceFileCommand(connection.Id, File(Needed("26-0001"))));
        await RunWorkerAsync();

        Assert.Empty(await StoredCallsAsync());
        Assert.Empty(await StoredSuggestionsAsync());
    }

    [Fact]
    public async Task A_call_with_a_report_makes_one_only_for_what_the_report_took_from_it()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, Needed("26-0001") with { Seq = "1" });
        var place = await CreateLocationAsync("Oak", "Plano");
        var report = await StartAsync(Officer, "26-0001", place);
        AsAdmin();

        // Units, the disposition, the caller and the remarks go into no report.
        var nothing = await ImportAsync(connection, new Row("26-0001") { Seq = "2", Dispo = "NR", Units = "12A", Pri = "1", Caller = CallerName, Remarks = RemarkText });
        Assert.Equal(1, Of(nothing, InterfaceMessageOutcome.Stored));
        Assert.Equal([InterfaceSuggestionKind.NewReport], (await StoredSuggestionsAsync()).Select(s => s.Kind));

        var changed = await ImportAsync(connection, new Row("26-0001") { Seq = "3", Received = "12/20/2026 13:45", Address = "700 Elm St" });
        Assert.Equal(1, Of(changed, InterfaceMessageOutcome.Suggested));
        var change = (await StoredSuggestionsAsync()).Single(s => s.Kind == InterfaceSuggestionKind.ReportChange);
        Assert.Equal((report, "Incident", InterfaceSuggestionStatus.Waiting), (change.RecordId, change.RecordType, change.Status));
        Assert.Equal(
            [
                new("received-at", "2026-12-20T19:45:00Z", "2026-12-20T20:05:00Z"), new("address", "700 Elm St", "500 Oak St"),
                new InterfaceProposedValue("city", "Plano", "Plano"),
            ],
            change.Proposed);
        // The report is as it was: the worker changed nothing of it.
        Assert.Equal((place, new DateTime(2026, 12, 20, 20, 5, 0)), ((await ReportAsync(report)).LocationId, (await ReportAsync(report)).ReportedOnUtc));

        // A later one compares with what the report took, not with the message in between.
        await ImportAsync(connection, new Row("26-0001") { Seq = "4", Received = "12/20/2026 13:40", Address = "500 oak st" });
        change = (await StoredSuggestionsAsync()).Single(s => s.Kind == InterfaceSuggestionKind.ReportChange);
        Assert.Equal((2, InterfaceSuggestionStatus.Waiting), (change.Revision, change.Status));
        Assert.Equal([new InterfaceProposedValue("received-at", "2026-12-20T19:40:00Z", "2026-12-20T20:05:00Z")], change.Proposed);

        // Dispatch goes back to what the report holds: there is nothing to suggest.
        await ImportAsync(connection, new Row("26-0001") { Seq = "5" });
        Assert.Equal(InterfaceSuggestionStatus.Withdrawn, (await StoredSuggestionsAsync()).Single(s => s.Kind == InterfaceSuggestionKind.ReportChange).Status);
    }

    [Fact]
    public async Task An_address_sent_again_after_a_message_without_one_corrects_nothing()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("26-0001") { Seq = "1" });
        await StartAsync(Officer, "26-0001", await CreateLocationAsync("Oak", "Plano"));
        AsAdmin();

        await ImportAsync(connection, new Row("26-0001") { Seq = "2", Address = "", City = "" });
        await ImportAsync(connection, new Row("26-0001") { Seq = "3" });
        Assert.Empty(await StoredSuggestionsAsync());

        // One that was rejected doesn't come back that way either.
        await ImportAsync(connection, new Row("26-0001") { Seq = "4", Address = "700 Elm St" });
        await Send(new RejectSuggestionCommand((await StoredSuggestionAsync()).Id, 1, InterfaceSuggestionRejection.WrongInformation));
        await ImportAsync(connection, new Row("26-0001") { Seq = "5", Address = "" });
        await ImportAsync(connection, new Row("26-0001") { Seq = "6", Address = "700 Elm St" });
        Assert.Equal(InterfaceSuggestionStatus.Rejected, (await StoredSuggestionAsync()).Status);
    }

    [Fact]
    public async Task What_the_writer_changed_on_the_report_is_theirs_and_makes_no_suggestion()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("26-0001") { Seq = "1" });
        // No place on the report, so an address says nothing about it; and the writer entered their own time.
        var report = await StartAsync(Officer, "26-0001");
        var shown = (await Send(new GetIncidentByIdQuery(report)))!;
        await Send(new SaveIncidentPageCommand(report, shown.Details, ExpectedVersion: shown.Version,
            When: new IncidentWhen(null, new DateTime(2026, 12, 20, 21, 0, 0, DateTimeKind.Utc))));

        AsAdmin();
        await ImportAsync(connection, new Row("26-0001") { Seq = "2", Received = "12/20/2026 13:45", Address = "700 Elm St" });
        Assert.Empty(await StoredSuggestionsAsync());
    }

    [Fact]
    public async Task Each_report_of_a_call_gets_its_own_and_a_voided_or_deleted_one_none()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("26-0001") { Seq = "1" });
        var first = await StartAsync(Officer, "26-0001");
        var second = await StartAsync(Officer, "26-0001");
        var third = await StartAsync(Officer, "26-0001");
        await using (var db = CreateDb())
        {
            await db.Incidents.Where(i => i.Id == third).ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, RecordStatus.Voided));
        }

        AsAdmin();
        await ImportAsync(connection, new Row("26-0001") { Seq = "2", Received = "12/20/2026 13:45" });
        Assert.Equal(new[] { first, second }.Order(), (await StoredSuggestionsAsync()).Select(s => s.RecordId!.Value).Order());

        await Send(new SoftDeleteIncidentCommand(first));
        Assert.Equal([second], (await QueueAsync()).Items.Select(i => i.IncidentId!.Value));
        await ImportAsync(connection, new Row("26-0001") { Seq = "3", Received = "12/20/2026 13:30" });
        Assert.Equal([second], (await QueueAsync()).Items.Select(i => i.IncidentId!.Value));

        // Restored, it opens again with what dispatch says by now.
        await Send(new RestoreIncidentCommand(first));
        Assert.Equal(new[] { first, second }.Order(), (await QueueAsync()).Items.Select(i => i.IncidentId!.Value).Order());
        Assert.All(await StoredSuggestionsAsync(), s => Assert.Equal(
            [new InterfaceProposedValue("received-at", "2026-12-20T19:30:00Z", "2026-12-20T20:05:00Z")], s.Proposed));
    }

    [Fact]
    public async Task Nothing_new_is_suggested_for_a_deleted_report()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("26-0001") { Seq = "1" });
        var report = await StartAsync(Officer, "26-0001");
        AsAdmin();
        await Send(new SoftDeleteIncidentCommand(report));

        var changed = await ImportAsync(connection, new Row("26-0001") { Seq = "2", Received = "12/20/2026 13:45" });
        Assert.Equal(1, Of(changed, InterfaceMessageOutcome.Stored));
        Assert.Empty(await StoredSuggestionsAsync());
    }

    [Fact]
    public async Task A_correction_after_a_rejected_one_is_suggested_while_the_report_holds_the_older_value()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("26-0001") { Seq = "1" });
        await StartAsync(Officer, "26-0001");
        AsAdmin();
        await ImportAsync(connection, new Row("26-0001") { Seq = "2", Received = "12/20/2026 13:45" });
        await Send(new RejectSuggestionCommand((await StoredSuggestionAsync()).Id, 1, InterfaceSuggestionRejection.WrongInformation));

        // Saying the same again asks nothing.
        await ImportAsync(connection, new Row("26-0001") { Seq = "3", Received = "12/20/2026 13:45", Units = "12A" });
        Assert.Equal(InterfaceSuggestionStatus.Rejected, (await StoredSuggestionAsync()).Status);
        // Nor does going back to what the report holds.
        await ImportAsync(connection, new Row("26-0001") { Seq = "4" });
        Assert.Equal(InterfaceSuggestionStatus.Rejected, (await StoredSuggestionAsync()).Status);
        await ImportAsync(connection, new Row("26-0001") { Seq = "5", Received = "12/20/2026 13:45" });
        await Send(new RejectSuggestionCommand(
            (await StoredSuggestionsAsync()).Single(s => s.IsOpen).Id, 1, InterfaceSuggestionRejection.WrongInformation));

        await ImportAsync(connection, new Row("26-0001") { Seq = "6", Received = "12/20/2026 13:30" });
        Assert.Equal(
            [new InterfaceProposedValue("received-at", "2026-12-20T19:30:00Z", "2026-12-20T20:05:00Z")],
            (await StoredSuggestionsAsync()).Single(s => s.IsOpen).Proposed);
    }

    [Fact]
    public async Task A_report_started_from_the_call_another_way_settles_it_and_deleting_that_report_opens_it_again()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, Needed("26-0001"));
        var report = await StartAsync(Officer, "26-0001");

        As(Supervisor);
        Assert.Empty((await QueueAsync()).Items);
        var settled = Assert.Single((await QueueAsync(SuggestionQueueView.Settled)).Items);
        Assert.False(settled.CanAnswer);
        Assert.Equal(new SuggestionCountsDto(0, 0, 0), await Send(new GetSuggestionCountsQuery()));
        foreach (var answer in new Func<Task>[]
                 {
                     () => AcceptAsync(settled.Id), () => Send(new RejectSuggestionCommand(settled.Id, 1, InterfaceSuggestionRejection.AlreadyReported)),
                 })
            Assert.Equal(InterfaceSuggestion.SettledCode, (await Assert.ThrowsAsync<Modules.Records.Domain.Common.Exceptions.DomainException>(answer)).Code);
        Assert.Single(await ReportsAsync());

        // Dispatch sends more of the call while the report stands: the one that waits keeps up, and nobody is asked.
        AsAdmin();
        var more = await ImportAsync(connection, Needed("26-0001") with { Seq = "2", Address = "700 Elm St" });
        Assert.Equal(1, Of(more, InterfaceMessageOutcome.Stored));
        Assert.Empty((await QueueAsync()).Items);

        await Send(new SoftDeleteIncidentCommand(report));
        Assert.True(Assert.Single((await QueueAsync()).Items).CanAnswer);
        Assert.Equal("700 Elm St", Proposed(await StoredSuggestionAsync(), "address"));
    }

    [Fact]
    public async Task One_that_waited_too_long_is_flagged()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, Needed("26-0001"));
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.InterfaceQueueFlagMinutes, "60"));
            await db.SaveChangesAsync();
        }

        Time.Advance(TimeSpan.FromMinutes(60));
        Assert.False(Assert.Single((await QueueAsync()).Items).Overdue);
        Time.Advance(TimeSpan.FromMinutes(1));
        await ImportAsync(connection, Needed("26-0002"));
        var items = (await QueueAsync()).Items;
        Assert.Equal([("26-0001", true), ("26-0002", false)], items.Select(i => (i.CallNumber, i.Overdue)));
        Assert.Equal(new SuggestionCountsDto(2, 1, 0), await Send(new GetSuggestionCountsQuery()));
    }

    [Fact]
    public async Task It_goes_with_its_call_when_the_agencys_period_for_calls_ends()
    {
        var connection = await DispatchAsync();
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.InterfaceCallDays, "800"));
            await db.SaveChangesAsync();
        }
        await ImportAsync(connection, Needed("26-0001"), Needed("26-0002"));
        As(Supervisor);
        await AcceptAsync((await StoredSuggestionsAsync()).Single(s => Proposed(s, "call-number") == "26-0002").Id);

        Time.Advance(TimeSpan.FromDays(801));
        await RunCleanerAsync();

        // The one a report was made of stays with its call; the one that waited does not keep the other.
        Assert.Equal(["26-0002"], (await StoredCallsAsync()).Select(c => c.CallNumber));
        Assert.Equal(InterfaceSuggestionStatus.Accepted, (await StoredSuggestionAsync()).Status);
    }
}
