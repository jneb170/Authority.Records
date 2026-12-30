using FluentValidation;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Commands.ReleaseIncidentLock;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Review.Commands;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.Factories;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// Accepting a suggestion (roadmap 1G.0, D15): the reviewer's own act, through the commands the report's screen sends, so what they
/// are refused there they are refused here; one report however often it is asked; and where the report came from, kept with it.
/// </summary>
public sealed class AcceptSuggestionTests : SuggestionHarness
{
    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.Configure<DemoRateLimitOptions>(o => o.MaxCreatesPerWindow = 1);
    }

    /// <summary>The call 26-0001, received 14:05 (20:05 UTC), with a suggestion for a report.</summary>
    private async Task<InterfaceConnection> NeededAsync()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, Needed("26-0001") with { Seq = "1", Caller = CallerName, Remarks = RemarkText });
        return connection;
    }

    /// <summary>A report of the officer's, started from the call 26-0001, and a suggestion to change its time, number or place.</summary>
    private async Task<(Guid Report, InterfaceSuggestion Change, InterfaceConnection Connection)> ChangedAsync(
        Guid? place = null, string received = "12/20/2026 13:45", string address = "500 Oak St")
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("26-0001") { Seq = "1" });
        var report = await StartAsync(Officer, "26-0001", place);
        AsAdmin();
        await ImportAsync(connection, new Row("26-0001") { Seq = "2", Received = received, Address = address });
        return (report, await StoredSuggestionAsync(), connection);
    }

    [Fact]
    public async Task A_new_report_is_started_from_the_call_as_the_reviewer_and_says_where_it_came_from()
    {
        var connection = await NeededAsync();
        var suggestion = await StoredSuggestionAsync();
        As(Supervisor);

        var accepted = await AcceptAsync(suggestion.Id);

        var report = Assert.Single(await ReportsAsync());
        Assert.Equal((report.Id, (long?)report.RecordNumber, InterfaceSuggestionKind.NewReport, suggestion.Id),
            (accepted.IncidentId, accepted.RecordNumber, accepted.Kind, accepted.SuggestionId));
        Assert.Equal((Supervisor, RecordStatus.Draft, "26-0001", new DateTime(2026, 12, 20, 20, 5, 0), string.Empty),
            (report.CreatedBy, report.Status, report.CFSNum, report.ReportedOnUtc, report.Description));

        var stored = await StoredSuggestionAsync();
        Assert.Equal((InterfaceSuggestionStatus.Accepted, report.Id, "Incident", Supervisor, Now),
            (stored.Status, stored.RecordId!.Value, stored.RecordType, stored.AnsweredByUserId!.Value, stored.AnsweredUtc!.Value));
        await using var db = CreateDb();
        Assert.Equal((suggestion.CallId, report.Id, Supervisor), await db.CallIncidentLinks.Select(l => ValueTuple.Create(l.CallId, l.IncidentId, l.LinkedByUserId)).SingleAsync());
        Assert.False(await db.Narratives.AnyAsync());

        var source = Assert.Single((await Send(new GetIncidentSourcesQuery(report.Id)))!);
        Assert.Equal((true, connection.Id, suggestion.MessageId, suggestion.Id, "Sol Supervisor", Now, (string?)null),
            (source.MadeReport, source.ConnectionId, source.MessageId, source.SuggestionId, source.AcceptedBy, source.AcceptedUtc, source.UndoneBy));
        Assert.Empty(source.Fields);

        // One row for the request, naming both; and the report's own rows, as the reviewer: those of starting it from its call, and one more.
        var answer = Assert.Single(Audit.Entries, e => e.UserId == Supervisor && e.RequestName == nameof(AcceptSuggestionCommand));
        Assert.Equal(AuditOutcomes.Succeeded, answer.Outcome);
        Assert.Contains(AuditSubject.ById(AuditSubjects.InterfaceSuggestion, suggestion.Id), answer.Subjects);
        Assert.Contains(answer.Subjects, s => s.RecordId == report.Id);
        var history = await HistoryAsync(report.Id, Supervisor);
        Assert.Contains("Incident created.", history);
        Assert.Contains("Report made by accepting a suggestion from an interface connection.", history);
        Assert.Contains("Report started from a call for service.", history);
    }

    [Fact]
    public async Task The_reviewers_own_values_go_into_the_report_and_nowhere_else()
    {
        await NeededAsync();
        var place = await CreateLocationAsync("Oak", "Plano");
        var suggestion = await StoredSuggestionAsync();
        As(Supervisor);

        var at = new DateTime(2026, 12, 20, 20, 11, 0, DateTimeKind.Utc);
        var accepted = await AcceptAsync(suggestion.Id, new SuggestedReportValues("26-0001A", at, place));

        var report = await ReportAsync(accepted.IncidentId);
        Assert.Equal(("26-0001A", at, place), (report.CFSNum, report.ReportedOnUtc, report.LocationId));
        Assert.Equal(suggestion.ProposedJson, (await StoredSuggestionAsync()).ProposedJson);
        // The read model lists the place too, as after the report's own save.
        await using var db = CreateDb();
        Assert.Equal(place, (await db.IncidentReadModels.SingleAsync(i => i.Id == report.Id)).LocationId);
    }

    [Fact]
    public async Task Sent_again_it_answers_the_same_report_and_makes_no_other()
    {
        await NeededAsync();
        var suggestion = await StoredSuggestionAsync();
        As(Supervisor);
        var first = await Send(new AcceptSuggestionCommand(suggestion.Id, 1));

        Assert.Equal(first, await Send(new AcceptSuggestionCommand(suggestion.Id, 1)));
        Assert.Single(await ReportsAsync());

        // Someone else is told that it was answered.
        AsAdmin();
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new AcceptSuggestionCommand(suggestion.Id, 1)));
        Assert.Equal((InterfaceSuggestion.AnsweredCode, "This suggestion was accepted already."), (refused.Code, refused.Message));
        Assert.Single(await ReportsAsync());
    }

    [Fact]
    public async Task While_one_accept_runs_another_is_refused_until_it_has_taken_too_long()
    {
        await NeededAsync();
        var suggestion = await StoredSuggestionAsync();
        await using (var db = CreateDb())
        {
            (await db.InterfaceSuggestions.IgnoreQueryFilters().SingleAsync()).Claim(UserB, Now);
            await db.SaveChangesAsync();
        }

        As(Supervisor);
        foreach (var answer in new Func<Task>[]
                 {
                     () => Send(new AcceptSuggestionCommand(suggestion.Id, 1)),
                     () => Send(new RejectSuggestionCommand(suggestion.Id, 1, InterfaceSuggestionRejection.NoReportNeeded)),
                 })
            Assert.Equal(InterfaceSuggestion.BeingAcceptedCode, (await Assert.ThrowsAsync<DomainException>(answer)).Code);
        Assert.Empty(await ReportsAsync());

        // Its host stopped halfway: it made nothing, and waits for whoever comes next.
        Time.Advance(InterfaceSuggestion.AcceptTimeout);
        await Send(new AcceptSuggestionCommand(suggestion.Id, 1));
        Assert.Single(await ReportsAsync());
        Assert.Equal(Supervisor, (await StoredSuggestionAsync()).AnsweredByUserId);
    }

    [Fact]
    public async Task An_accept_of_what_dispatch_has_changed_since_is_refused()
    {
        var connection = await NeededAsync();
        var suggestion = await StoredSuggestionAsync();
        await ImportAsync(connection, Needed("26-0001") with { Seq = "2", Address = "700 Elm St" });

        As(Supervisor);
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new AcceptSuggestionCommand(suggestion.Id, 1)));
        await Assert.ThrowsAsync<RecordVersionConflictException>(
            () => Send(new RejectSuggestionCommand(suggestion.Id, 1, InterfaceSuggestionRejection.NoReportNeeded)));
        Assert.Empty(await ReportsAsync());
        await Send(new AcceptSuggestionCommand(suggestion.Id, 2));
        Assert.Single(await ReportsAsync());
    }

    [Fact]
    public async Task A_message_that_comes_while_an_accept_runs_leaves_that_accept_nothing_to_save()
    {
        var connection = await NeededAsync();
        var suggestion = await StoredSuggestionAsync();
        await using (var db = CreateDb())
        {
            (await db.InterfaceSuggestions.IgnoreQueryFilters().SingleAsync()).Claim(Supervisor, Now);
            await db.SaveChangesAsync();
        }
        await ImportAsync(connection, Needed("26-0001") with { Seq = "2", Address = "700 Elm St" });

        // The command the accept was about to send, as it would have: it takes no number and makes no report.
        As(Supervisor);
        var late = new CreateIncidentCommand(Details(), FromCallId: suggestion.CallId) { AcceptsSuggestionId = suggestion.Id };
        Assert.Equal(InterfaceSuggestion.AnsweredCode, (await Assert.ThrowsAsync<DomainException>(() => Send(late))).Code);
        Assert.Empty(await ReportsAsync());
        await using var after = CreateDb();
        Assert.False(await after.AgencySequenceCounters.AnyAsync(c => c.AgencyId == AgencyA));
        Assert.Equal((InterfaceSuggestionStatus.Waiting, 2), ((await StoredSuggestionAsync()).Status, (await StoredSuggestionAsync()).Revision));
    }

    [Fact]
    public async Task Reviewing_alone_accepts_nothing_and_the_refusal_stays_on_the_suggestion()
    {
        await NeededAsync();
        var suggestion = await StoredSuggestionAsync();
        ActAs(Supervisor, AgencyA);
        ActWith(new HashSet<string> { Permissions.InterfaceReview, Permissions.CallRead, Permissions.IncidentRead });

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => AcceptAsync(suggestion.Id));

        Assert.Empty(await ReportsAsync());
        var stored = await StoredSuggestionAsync();
        Assert.Equal((InterfaceSuggestionStatus.Waiting, InterfaceSuggestionRefusal.NotPermitted, Supervisor, Now, 1),
            (stored.Status, stored.LastRefusal!.Value, stored.LastRefusedByUserId!.Value, stored.LastRefusedUtc!.Value, stored.Revision));
        var listed = Assert.Single((await QueueAsync()).Items);
        Assert.Equal((InterfaceSuggestionRefusal.NotPermitted, "Sol Supervisor"), (listed.LastRefusal!.Value, listed.LastRefusedBy));

        // Without the review permission the queue, an answer and the counts are refused outright.
        ActWith(new HashSet<string> { Permissions.CallRead, Permissions.IncidentRead, Permissions.IncidentWrite });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => QueueAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new AcceptSuggestionCommand(suggestion.Id, 1)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetSuggestionCountsQuery()));
    }

    [Fact]
    public async Task Who_may_write_a_report_but_not_read_one_is_still_told_what_they_made()
    {
        await NeededAsync();
        var suggestion = await StoredSuggestionAsync();
        ActAs(Supervisor, AgencyA);
        ActWith(new HashSet<string> { Permissions.InterfaceReview, Permissions.CallRead, Permissions.IncidentWrite });

        var accepted = await Send(new AcceptSuggestionCommand(suggestion.Id, 1));
        Assert.Equal((Assert.Single(await ReportsAsync()).Id, (long?)null), (accepted.IncidentId, accepted.RecordNumber));
        Assert.Equal(accepted, await Send(new AcceptSuggestionCommand(suggestion.Id, 1)));
        Assert.Single(await ReportsAsync());
    }

    [Fact]
    public async Task A_value_the_report_cannot_hold_is_refused_as_its_screen_refuses_it()
    {
        await NeededAsync();
        var suggestion = await StoredSuggestionAsync();
        As(Supervisor);
        var future = Now.AddDays(2);
        var number = new string('9', 31);

        var screen = await Assert.ThrowsAsync<ValidationException>(() => Send(new CreateIncidentCommand(Details() with { CFSNum = number }, future, suggestion.CallId)));
        var accept = await Assert.ThrowsAsync<ValidationException>(() => AcceptAsync(suggestion.Id, new SuggestedReportValues(number, future)));

        Assert.Equal(screen.Errors.Select(e => (e.PropertyName, e.ErrorMessage)), accept.Errors.Select(e => (e.PropertyName, e.ErrorMessage)));
        Assert.Equal((InterfaceSuggestionStatus.Waiting, InterfaceSuggestionRefusal.NotValid),
            ((await StoredSuggestionAsync()).Status, (await StoredSuggestionAsync()).LastRefusal!.Value));

        // A place that is not there, that is of another jurisdiction, or that they may not read, is refused before anything is marked.
        var elsewhere = new LocationFactory().Create(Guid.NewGuid(), "Elsewhere Rd", "Austin", streetNumber: "100");
        await using (var db = CreateDb())
        {
            db.Locations.Add(elsewhere);
            await db.SaveChangesAsync();
        }
        foreach (var missing in new[] { Guid.NewGuid(), elsewhere.Id })
            Assert.Equal("Linked location not found.",
                (await Assert.ThrowsAsync<InvalidOperationException>(() => AcceptAsync(suggestion.Id, new SuggestedReportValues(LocationId: missing)))).Message);
        var place = await CreateLocationAsync("Oak", "Plano");
        ActWith(RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.LocationRead).ToHashSet());
        Assert.Equal("Linked location not found.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => AcceptAsync(suggestion.Id, new SuggestedReportValues(LocationId: place)))).Message);
        Assert.Empty(await ReportsAsync());
    }

    [Fact]
    public async Task It_counts_toward_a_demo_visitors_records_as_any_new_report()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, Needed("26-0001"), Needed("26-0002"));
        var suggestions = await StoredSuggestionsAsync();
        As(Supervisor);
        DemoVisitor = true;
        await AcceptAsync(suggestions[0].Id);

        await Assert.ThrowsAsync<DemoLimitExceededException>(() => AcceptAsync(suggestions[1].Id));
        Assert.Single(await ReportsAsync());
        Assert.Equal(InterfaceSuggestionRefusal.LimitReached, (await StoredSuggestionsAsync()).Single(s => s.Id == suggestions[1].Id).LastRefusal);
    }

    [Fact]
    public async Task A_change_is_saved_on_the_report_as_the_reviewer_and_nothing_else_of_it_moves()
    {
        var (report, change, _) = await ChangedAsync();
        // What the writer wrote meanwhile stays.
        As(Officer);
        var shown = (await Send(new GetIncidentByIdQuery(report)))!;
        await Send(new SaveIncidentPageCommand(report, shown.Details with { Description = "Bicycle taken from the porch.", LocalNum = "L-7" },
            OccurredOn: new DateTime(2026, 12, 20, 19, 0, 0, DateTimeKind.Utc), ExpectedVersion: shown.Version,
            When: new(new DateTime(2026, 12, 20, 19, 30, 0, DateTimeKind.Utc), shown.ReportedOn)));
        var before = await ReportAsync(report);

        As(Supervisor);
        await OpenAsync(report);
        var accepted = await AcceptAsync(change.Id);

        Assert.Equal((report, InterfaceSuggestionKind.ReportChange), (accepted.IncidentId, accepted.Kind));
        var after = await ReportAsync(report);
        Assert.Equal((new DateTime(2026, 12, 20, 19, 45, 0), Supervisor), (after.ReportedOnUtc, after.ModifiedBy));
        Assert.Equal((before.Description, before.LocalNum, before.CFSNum, before.IncidentNum, before.OccurredOn, before.OccurredToUtc, before.LocationId, before.TimeZoneId),
            (after.Description, after.LocalNum, after.CFSNum, after.IncidentNum, after.OccurredOn, after.OccurredToUtc, after.LocationId, after.TimeZoneId));
        Assert.False(after.IsLocked);

        var source = Assert.Single((await Send(new GetIncidentSourcesQuery(report)))!);
        Assert.Equal((false, "Sol Supervisor"), (source.MadeReport, source.AcceptedBy));
        Assert.Equal([InterfaceReportField.ReportedOn], source.Fields);
        await using var db = CreateDb();
        Assert.Equal([new InterfaceFieldChange(InterfaceReportField.ReportedOn, "2026-12-20T20:05:00Z", "2026-12-20T19:45:00Z")],
            (await db.InterfaceRecordSources.SingleAsync()).Changes);
        Assert.Contains("Suggestion from an interface connection accepted: reported on.",
            await HistoryAsync(report));
        // Who accepted it is one of the report's writers, so not the one to approve it.
        Assert.True(await db.IncidentContributors.AnyAsync(c => c.IncidentId == report && c.UserId == Supervisor));
    }

    [Fact]
    public async Task A_change_of_address_waits_for_a_place_the_reviewer_chooses()
    {
        var oak = await CreateLocationAsync("Oak", "Plano");
        var elm = await CreateLocationAsync("Elm", "Plano");
        var (report, change, _) = await ChangedAsync(oak, received: "12/20/2026 14:05", address: "700 Elm St");
        As(Supervisor);

        var none = await Assert.ThrowsAsync<ValidationException>(() => AcceptAsync(change.Id));
        Assert.Equal("Values.LocationId", Assert.Single(none.Errors).PropertyName);
        // Nothing would change: that is a rejection.
        var same = await Assert.ThrowsAsync<ValidationException>(() => AcceptAsync(change.Id, new SuggestedReportValues(KeepPlace: true)));
        Assert.Equal("Values", Assert.Single(same.Errors).PropertyName);
        // Nor does it change what dispatch did not.
        var other = await Assert.ThrowsAsync<ValidationException>(() => AcceptAsync(change.Id, new SuggestedReportValues("X", Now, elm)));
        Assert.Equal(["Values.CallNumber", "Values.ReportedOn"], other.Errors.Select(e => e.PropertyName));
        await Assert.ThrowsAsync<ValidationException>(() => AcceptAsync(change.Id, new SuggestedReportValues(LocationId: elm, KeepPlace: true)));
        Assert.Null((await StoredSuggestionAsync()).LastRefusal);

        await AcceptAsync(change.Id, new SuggestedReportValues(LocationId: elm));
        Assert.Equal(elm, (await ReportAsync(report)).LocationId);
    }

    [Fact]
    public async Task Another_users_lock_refuses_a_change_as_it_does_the_reports_own_save_and_the_reviewers_own_is_kept()
    {
        var (report, change, _) = await ChangedAsync();
        As(Officer);
        await OpenAsync(report);
        await Send(new AcquireIncidentLockCommand(report));

        As(Supervisor);
        var screen = await Assert.ThrowsAsync<DomainException>(() => Send(new AcquireIncidentLockCommand(report)));
        var accept = await Assert.ThrowsAsync<DomainException>(() => AcceptAsync(change.Id));
        Assert.Equal((screen.Code, screen.Message), (accept.Code, accept.Message));
        var stored = await StoredSuggestionAsync();
        Assert.Equal((InterfaceSuggestionStatus.Waiting, InterfaceSuggestionRefusal.Locked), (stored.Status, stored.LastRefusal!.Value));
        Assert.Equal((true, Officer), ((await ReportAsync(report)).IsLocked, (await ReportAsync(report)).LockedByUserId));

        As(Officer);
        await Send(new ReleaseIncidentLockCommand(report));
        As(Supervisor);
        await Send(new AcquireIncidentLockCommand(report));
        await AcceptAsync(change.Id);
        var after = await ReportAsync(report);
        Assert.Equal((true, Supervisor, new DateTime(2026, 12, 20, 19, 45, 0)), (after.IsLocked, after.LockedByUserId, after.ReportedOnUtc));
        Assert.Null((await StoredSuggestionAsync()).LastRefusal);
    }

    [Fact]
    public async Task A_report_waiting_for_review_or_approved_refuses_a_change_until_an_amendment_is_open()
    {
        var (report, change, _) = await ChangedAsync();
        As(Officer);
        var review = await SubmitAsync(report);

        As(Supervisor);
        Assert.Equal("incident.review.pending", (await Assert.ThrowsAsync<DomainException>(() => AcceptAsync(change.Id))).Code);
        Assert.Equal(InterfaceSuggestionRefusal.WaitingForReview, (await StoredSuggestionAsync()).LastRefusal);

        await Send(new ApproveIncidentReportCommand(report, review));
        Assert.Equal("incident.amendment.required", (await Assert.ThrowsAsync<DomainException>(() => AcceptAsync(change.Id))).Code);
        Assert.Equal(InterfaceSuggestionRefusal.NeedsAmendment, (await StoredSuggestionAsync()).LastRefusal);
        Assert.Equal(new DateTime(2026, 12, 20, 20, 5, 0), (await ReportAsync(report)).ReportedOnUtc);
        Assert.False((await ReportAsync(report)).IsLocked);

        await Send(new StartIncidentAmendmentCommand(report, "Dispatch corrected when the call came in."));
        await AcceptAsync(change.Id);
        Assert.Equal(new DateTime(2026, 12, 20, 19, 45, 0), (await ReportAsync(report)).ReportedOnUtc);
        await using var db = CreateDb();
        Assert.True((await db.Incidents.Include(i => i.Amendments).SingleAsync(i => i.Id == report)).Amendments.Single().FirstChangedAtUtc is not null);
    }

    [Fact]
    public async Task A_change_to_a_report_saved_since_it_was_read_is_refused()
    {
        var (report, change, _) = await ChangedAsync();
        As(Supervisor);
        var read = (await Send(new GetSuggestionQuery(change.Id)))!;
        As(Officer);
        var shown = (await Send(new GetIncidentByIdQuery(report)))!;
        await Send(new SaveIncidentPageCommand(report, shown.Details with { Description = "Now written." }, ExpectedVersion: shown.Version));

        As(Supervisor);
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new AcceptSuggestionCommand(change.Id, 1, null, read.Report!.Version)));
        Assert.Equal("ExpectedVersion", Assert.Single((await Assert.ThrowsAsync<ValidationException>(() => Send(new AcceptSuggestionCommand(change.Id, 1)))).Errors).PropertyName);
        Assert.Equal(("Now written.", new DateTime(2026, 12, 20, 20, 5, 0)), ((await ReportAsync(report)).Description, (await ReportAsync(report)).ReportedOnUtc));
        await AcceptAsync(change.Id);
        Assert.Equal(("Now written.", new DateTime(2026, 12, 20, 19, 45, 0)), ((await ReportAsync(report)).Description, (await ReportAsync(report)).ReportedOnUtc));
    }

    [Fact]
    public async Task Rejecting_takes_a_reason_that_fits_and_changes_no_record()
    {
        await NeededAsync();
        var suggestion = await StoredSuggestionAsync();
        As(Supervisor);
        Assert.Equal("interface.suggestion.reason", (await Assert.ThrowsAsync<DomainException>(
            () => Send(new RejectSuggestionCommand(suggestion.Id, 1, InterfaceSuggestionRejection.ReportStands)))).Code);
        await Assert.ThrowsAsync<ValidationException>(() => Send(new RejectSuggestionCommand(suggestion.Id, 1, 0)));

        await Send(new RejectSuggestionCommand(suggestion.Id, 1, InterfaceSuggestionRejection.DuplicateCall));

        Assert.Empty((await QueueAsync()).Items);
        var rejected = Assert.Single((await QueueAsync(SuggestionQueueView.Rejected)).Items);
        Assert.Equal((InterfaceSuggestionRejection.DuplicateCall, "Sol Supervisor", Now), (rejected.Rejection!.Value, rejected.AnsweredBy, rejected.AnsweredUtc!.Value));
        Assert.Empty(await ReportsAsync());
        Assert.Equal(InterfaceSuggestion.AnsweredCode, (await Assert.ThrowsAsync<DomainException>(() => Send(new AcceptSuggestionCommand(suggestion.Id, 1)))).Code);
    }
}
