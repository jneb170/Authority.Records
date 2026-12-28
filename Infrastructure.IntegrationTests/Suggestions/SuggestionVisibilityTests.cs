using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Commands.OpenIncident;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// Who sees which suggestion, and what the queue says of the others (roadmap 1G.0, D11, D14): those about calls the reader may see,
/// with matches from the records the reader may read; of the rest, only how many wait.
/// </summary>
public sealed class SuggestionVisibilityTests : SuggestionHarness
{
    private async Task<(string[] Seen, int Withheld)> SeenAsync(Guid user)
    {
        As(user);
        var page = await QueueAsync();
        var counts = await Send(new GetSuggestionCountsQuery());
        Assert.Equal((page.TotalCount, page.Withheld), (counts.Open, counts.Withheld));
        Assert.Equal(page.Items.Count, page.TotalCount);
        return (page.Items.Select(i => i.CallNumber).Order(StringComparer.Ordinal).ToArray(), page.Withheld);
    }

    /// <summary>Roadmap 1.12: the place of a suggestion's report is shown without the name of a protected victim it is named for, as its own screen shows it.</summary>
    [Fact]
    public async Task The_place_of_the_report_is_shown_by_no_name_of_a_protected_victim()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("26-0001") { Seq = "1" });
        var home = await CreateLocationAsync("Harborview", "Plano");
        var report = await StartAsync(Officer, "26-0001", home);
        AsAdmin();
        await ImportAsync(connection, new Row("26-0001") { Seq = "2", Received = "12/20/2026 13:45", Address = "500 Oak St" });
        ActWith(new HashSet<string>(Permissions.Agency));
        var victim = await CreateNameAsync("Quellinger", "Alma", new DateTime(1980, 6, 1));
        await using (var db = CreateDb())
        {
            await db.Locations.Where(l => l.Id == home).ExecuteUpdateAsync(s => s
                .SetProperty(l => l.Kind, LocationKinds.NamedPlace).SetProperty(l => l.CommonPlaceName, "Quellinger farm"));
            await db.LocationReadModels.Where(l => l.Id == home).ExecuteUpdateAsync(s => s
                .SetProperty(l => l.Kind, LocationKinds.NamedPlace).SetProperty(l => l.CommonPlaceName, "Quellinger farm"));
        }
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        async Task<string?> PlaceAsync() => (await Send(new GetSuggestionQuery((await StoredSuggestionAsync()).Id)))!.Report!.Address;

        Assert.StartsWith("Quellinger farm, ", await PlaceAsync());
        ActWith(Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym).ToHashSet());
        Assert.Equal("100 Harborview, Plano", await PlaceAsync());
    }

    private async Task NotThereAsync(InterfaceSuggestion suggestion)
    {
        Assert.Null(await Send(new GetSuggestionQuery(suggestion.Id)));
        foreach (var act in new Func<Task>[]
                 {
                     () => Send(new AcceptSuggestionCommand(suggestion.Id, suggestion.Revision)),
                     () => Send(new RejectSuggestionCommand(suggestion.Id, suggestion.Revision, InterfaceSuggestion.ReasonsFor(suggestion.Kind)[0])),
                     () => Send(new UndoSuggestionCommand(suggestion.Id)),
                 })
            Assert.Equal("Suggestion not found.", (await Assert.ThrowsAsync<InvalidOperationException>(act)).Message);
    }

    [Fact]
    public async Task One_about_a_child_waits_for_who_may_see_juvenile_records_and_the_others_see_only_that_one_waits()
    {
        await ImportAsync(await DispatchAsync(), Needed("26-0001"), Needed("26-0002") with { Nature = "RUNAWAY" });
        var child = (await StoredSuggestionsAsync()).Single(s => Proposed(s, "call-number") == "26-0002");

        // An administrator holds no permission for juvenile records by default; the supervisor does.
        var (seen, withheld) = await SeenAsync(UserB);
        Assert.Equal(["26-0001"], seen);
        Assert.Equal(1, withheld);
        await NotThereAsync(child);
        // Asking for that call by its id says nothing of it either, and the count takes no filter.
        var asked = await Send(new GetSuggestionsPageQuery(CallId: child.CallId));
        Assert.Equal((0, 0, 1), (asked.Items.Count, asked.TotalCount, asked.Withheld));

        var (all, none) = await SeenAsync(Supervisor);
        Assert.Equal(["26-0001", "26-0002"], all);
        Assert.Equal(0, none);
        await AcceptAsync(child.Id);
        Assert.Equal("26-0002", Assert.Single(await ReportsAsync()).CFSNum);
    }

    [Fact]
    public async Task A_change_to_a_report_the_reader_may_not_see_is_withheld()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("26-0001") { Seq = "1" });
        var report = await StartAsync(Officer, "26-0001");
        AsAdmin();
        await ImportAsync(connection, new Row("26-0001") { Seq = "2", Received = "12/20/2026 13:45" });
        var change = await StoredSuggestionAsync();
        Assert.Equal(["26-0001"], (await SeenAsync(Supervisor)).Seen);

        await RestrictAsync(report);

        var (seen, withheld) = await SeenAsync(UserB);
        Assert.Empty(seen);
        Assert.Equal(1, withheld);
        await NotThereAsync(change);
        Assert.Null(await Send(new GetIncidentSourcesQuery(report)));
    }

    [Fact]
    public async Task Another_agency_has_neither_the_suggestion_nor_its_count()
    {
        await ImportAsync(await DispatchAsync(agencyId: AgencyB), Needed("26-0001"));
        var theirs = await StoredSuggestionAsync();

        AsAdmin();
        Assert.Empty((await QueueAsync()).Items);
        Assert.Equal(new SuggestionCountsDto(0, 0, 0), await Send(new GetSuggestionCountsQuery()));
        await NotThereAsync(theirs);

        AsAdmin(AgencyB);
        Assert.Equal(theirs.Id, Assert.Single((await QueueAsync()).Items).Id);
    }

    [Fact]
    public async Task Its_matches_are_the_reports_and_places_the_reader_may_read()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("26-0001") { Seq = "1" });
        // Written before the call was linked to anything: the same number typed by hand.
        As(Officer);
        await Send(new CreateIncidentCommand(Details() with { CFSNum = "26-0001" }));
        var typed = Assert.Single(await ReportsAsync());
        await CreateLocationAsync("Oak", "Plano");
        await CreateLocationAsync("Elm", "Plano");
        AsAdmin();
        await ImportAsync(connection, Needed("26-0001") with { Seq = "2", Address = "100 Oak St" });
        var suggestion = await StoredSuggestionAsync();

        As(Supervisor);
        var shown = (await Send(new GetSuggestionQuery(suggestion.Id)))!;
        Assert.Equal(typed.Id, Assert.Single(shown.PossibleReports).IncidentId);
        Assert.StartsWith("100 Oak", Assert.Single(shown.PossiblePlaces).Address);
        Assert.Null(shown.Report);
        // The searches run inside this request, so its own row names what they found.
        var row = Assert.Single(Audit.Entries, e => e.UserId == Supervisor && e.RequestName == nameof(GetSuggestionQuery));
        Assert.Equal(
            [
                AuditSubject.ById(AuditSubjects.InterfaceSuggestion, suggestion.Id),
                AuditSubject.ById(AuditSubjects.CallForService, suggestion.CallId),
                new AuditSubject(AuditSubjects.Incident, typed.Id, typed.RecordNumber),
                new AuditSubject(AuditSubjects.Location, shown.PossiblePlaces[0].LocationId, shown.PossiblePlaces[0].RecordNumber),
            ],
            row.Subjects);

        // Without a permission to read them, none is offered and nothing says there are any.
        ActWith(new HashSet<string> { Permissions.InterfaceReview, Permissions.CallRead });
        var alone = (await Send(new GetSuggestionQuery(suggestion.Id)))!;
        Assert.Empty(alone.PossibleReports);
        Assert.Empty(alone.PossiblePlaces);
        // Nor is one the reader may not see.
        await RestrictAsync(typed.Id);
        As(UserB);
        Assert.Empty((await Send(new GetSuggestionQuery(suggestion.Id)))!.PossibleReports);
        Assert.Equal(1, (await QueueAsync()).TotalCount);
    }

    [Fact]
    public async Task The_queue_names_each_call_and_report_it_shows_in_the_audit_log()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("26-0001") { Seq = "1" }, Needed("26-0002"));
        var report = await StartAsync(Officer, "26-0001");
        AsAdmin();
        await ImportAsync(connection, new Row("26-0001") { Seq = "2", Received = "12/20/2026 13:45" });

        As(Supervisor);
        var items = (await QueueAsync()).Items;
        Assert.Equal(2, items.Count);
        var row = Assert.Single(Audit.Entries, e => e.UserId == Supervisor && e.RequestName == nameof(GetSuggestionsPageQuery));
        Assert.Equal(
            items.SelectMany(i => new[] { (AuditSubjects.InterfaceSuggestion, (Guid?)i.Id), (AuditSubjects.CallForService, i.CallId) })
                .Append((AuditSubjects.Incident, report)).Order(),
            row.Subjects.Select(s => (s.RecordType, s.RecordId)).Order());
    }

    [Fact]
    public async Task A_voided_report_is_not_the_calls_and_leaves_the_suggestion_waiting()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, Needed("26-0001"));
        var call = await StoredCallAsync("26-0001");
        var started = await StartAsync(Officer, "26-0001");
        await Send(new CreateIncidentCommand(Details() with { CFSNum = "26-0001" }));
        var typed = (await ReportsAsync()).Single(r => r.Id != started);
        AsAdmin();
        Assert.Empty((await QueueAsync()).Items);

        await OpenAsync(started);
        await Send(new OpenIncidentCommand(typed.Id));
        await Send(new VoidIncidentCommand(started, "Written in error."));
        await Send(new VoidIncidentCommand(typed.Id, "Written in error."));
        Assert.True(Assert.Single((await QueueAsync()).Items).CanAnswer);

        As(Officer);
        Assert.Equal(LinkCallToReportHandler.VoidedCode,
            (await Assert.ThrowsAsync<DomainException>(() => Send(new LinkCallToReportCommand(call.Id, typed.Id)))).Code);
        // Dispatch's next message finds it waiting still.
        AsAdmin();
        await ImportAsync(connection, Needed("26-0001") with { Seq = "2", Address = "700 Elm St" });
        Assert.Equal((InterfaceSuggestionStatus.Waiting, "700 Elm St"), ((await StoredSuggestionAsync()).Status, Proposed(await StoredSuggestionAsync(), "address")));
    }

    [Fact]
    public async Task One_that_waited_longer_than_the_agencys_time_is_flagged_and_the_longest_waiting_come_first()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, Needed("26-0001"));
        Time.Advance(TimeSpan.FromMinutes(20));
        await ImportAsync(connection, Needed("26-0002"));
        Time.Advance(TimeSpan.FromMinutes(11));

        As(Supervisor);
        Assert.Equal([("26-0001", true), ("26-0002", false)], (await QueueAsync()).Items.Select(i => (i.CallNumber, i.Overdue)));
        Assert.Equal(new SuggestionCountsDto(2, 1, 0), await Send(new GetSuggestionCountsQuery()));

        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.InterfaceQueueFlagMinutes, "5"));
            await db.SaveChangesAsync();
        }
        Assert.All((await QueueAsync()).Items, i => Assert.True(i.Overdue));
        // Answered, it is late no more.
        await Send(new RejectSuggestionCommand((await QueueAsync()).Items[0].Id, 1, InterfaceSuggestionRejection.NoReportNeeded));
        Assert.Equal(new SuggestionCountsDto(1, 1, 0), await Send(new GetSuggestionCountsQuery()));
        Assert.False(Assert.Single((await QueueAsync(SuggestionQueueView.Rejected)).Items).Overdue);
    }

    [Fact]
    public async Task A_report_with_the_calls_number_is_linked_to_it_and_settles_the_suggestion()
    {
        await ImportAsync(await DispatchAsync(), Needed("26-0001"));
        var call = await StoredCallAsync("26-0001");
        As(Officer);
        await Send(new CreateIncidentCommand(Details()));
        await Send(new CreateIncidentCommand(Details() with { CFSNum = " 26-0001 " }));
        var reports = await ReportsAsync();

        Assert.Equal(LinkCallToReportHandler.OtherNumberCode,
            (await Assert.ThrowsAsync<DomainException>(() => Send(new LinkCallToReportCommand(call.Id, reports[0].Id)))).Code);
        await Send(new LinkCallToReportCommand(call.Id, reports[1].Id));
        await Send(new LinkCallToReportCommand(call.Id, reports[1].Id));

        await using var db = CreateDb();
        var link = await db.CallIncidentLinks.SingleAsync();
        Assert.Equal((reports[1].Id, Officer), (link.IncidentId, link.LinkedByUserId));
        var after = await ReportAsync(reports[1].Id);
        Assert.Equal((reports[1].ContentVersion, reports[1].ReportedOnUtc), (after.ContentVersion, after.ReportedOnUtc));
        Assert.Contains("Report linked to a call for service.", await HistoryAsync(after.Id));

        As(Supervisor);
        Assert.Empty((await QueueAsync()).Items);
        Assert.Equal("26-0001", Assert.Single((await QueueAsync(SuggestionQueueView.Settled)).Items).CallNumber);
        Assert.Equal(InterfaceSuggestion.SettledCode,
            (await Assert.ThrowsAsync<DomainException>(() => Send(new AcceptSuggestionCommand(Assert.Single((QueueAsync(SuggestionQueueView.Settled)).Result.Items).Id, 1)))).Code);
    }

    [Fact]
    public async Task Linking_takes_a_call_and_a_report_the_user_may_see_and_the_permission_to_write_reports()
    {
        await ImportAsync(await DispatchAsync(), Needed("26-0001") with { Nature = "RUNAWAY" }, Needed("26-0002"));
        var child = await StoredCallAsync("26-0001");
        var call = await StoredCallAsync("26-0002");
        As(Officer);
        await Send(new CreateIncidentCommand(Details() with { CFSNum = "26-0002" }));
        var report = Assert.Single(await ReportsAsync());

        Assert.Equal("Call not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new LinkCallToReportCommand(child.Id, report.Id)))).Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new LinkCallToReportCommand(call.Id, Guid.NewGuid())));
        ActWith(new HashSet<string> { Permissions.CallRead, Permissions.IncidentRead });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new LinkCallToReportCommand(call.Id, report.Id)));

        await RestrictAsync(report.Id);
        As(UserB);
        Assert.Equal("Incident not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new LinkCallToReportCommand(call.Id, report.Id)))).Message);
        await using var db = CreateDb();
        Assert.False(await db.CallIncidentLinks.AnyAsync());
    }
}
