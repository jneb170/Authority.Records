using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Application.Interfaces.Files;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// The trial, the decision rows and the limits that stop a connection's acceptance (roadmap 1G.0 PR 23, automatic acceptance, A9, A10,
/// A16): each through the engine's own pass with no signed-in user.
/// </summary>
public sealed class AcceptanceTrialAndStopTests : SuggestionHarness
{
    private async Task PositionAsync(InterfaceConnection connection, string kind, InterfaceAcceptancePosition position)
    {
        AsAdmin();
        var shown = await Send(new GetInterfaceAcceptanceQuery(connection.Id));
        await Send(new SetInterfaceAcceptanceCommand(connection.Id, kind, position, null, shown.Kinds.Single(k => k.Kind == kind).Revision));
    }

    /// <summary>A call that needs a report, for the officer dispatch lists, at an address of its own (two at one address may be one event).</summary>
    private static Row Call(int number) => Needed($"26-{number:0000}") with { Badge = "412", Address = $"{number} Elm St" };

    /// <summary>The call as the connected system hands it in with its key: as an import, received from nobody. Then the engine's pass.</summary>
    private async Task SystemSendsAsync(InterfaceConnection connection, Row row)
    {
        AsAdmin();
        Time.Advance(TimeSpan.FromMinutes(1));
        var receipt = await Send(new ImportInterfaceFileCommand(connection.Id, File(row)));
        await using (var db = CreateDb())
            Assert.Equal(1, await db.InterfaceMessages.IgnoreQueryFilters().Where(m => m.BatchId == receipt.BatchId)
                .ExecuteUpdateAsync(m => m.SetProperty(x => x.ReceivedByUserId, (Guid?)null).SetProperty(x => x.ReceivedByKeyId, Guid.NewGuid())));
        await RunWorkerAsync();
        await MakeDraftsAsync();
    }

    private async Task<List<InterfaceAcceptanceDecision>> DecisionsAsync()
    {
        await using var db = CreateDb();
        return await db.InterfaceAcceptanceDecisions.IgnoreQueryFilters().AsNoTracking().OrderBy(d => d.DecidedUtc).ToListAsync();
    }

    private async Task<InterfaceConnection> StoredAsync(InterfaceConnection connection)
    {
        await using var db = CreateDb();
        return await db.InterfaceConnections.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == connection.Id);
    }

    private async Task<InterfaceConnection> DraftsOnWithLimitAsync(int hourly)
    {
        var connection = await DispatchAsync();
        await DraftsOnAsync(connection);
        await using var db = CreateDb();
        Assert.Equal(1, await db.InterfaceConnections.IgnoreQueryFilters().Where(c => c.Id == connection.Id)
            .ExecuteUpdateAsync(c => c.SetProperty(x => x.AcceptanceHourlyLimit, hourly)));
        return connection;
    }

    [Fact]
    public async Task A_trial_writes_its_decisions_and_nothing_else_and_tells_the_queue_nothing()
    {
        var connection = await DispatchAsync();
        await PositionAsync(connection, InterfaceAcceptanceKinds.ReportDraft, InterfaceAcceptancePosition.Trial);
        // A trial is no "on": the column the release before reads stays off, and nobody had to confirm it.
        Assert.False((await StoredAsync(connection)).AcceptsAutomatically);
        AsAdmin();
        await ImportAsync(connection, Call(1), Needed("26-0002") with { Address = "2 Elm St" });

        Assert.Equal(2, await MakeDraftsAsync());

        Assert.Empty(await ReportsAsync());
        // Both wait as with the kind off: no reason is shown for the one the engine would have left, or a reviewer could tell the two apart.
        Assert.All(await StoredSuggestionsAsync(), s =>
            Assert.Equal((InterfaceSuggestionStatus.Waiting, null, null), (s.Status, s.Reason, s.DraftDueUtc)));
        var decisions = await DecisionsAsync();
        Assert.Equal(2, decisions.Count);
        Assert.All(decisions, d => Assert.Equal(("Trial", InterfaceAcceptanceKinds.ReportDraft, connection.Id), (d.Position, d.Kind, d.ConnectionId)));
        Assert.Equal((InterfaceAcceptanceOutcomes.WouldAccept, null), Assert.Single(decisions, d => d.Reason is null) is var clean ? (clean.Outcome, clean.Reason) : default);
        Assert.Equal(InterfaceAcceptanceOutcomes.Left, Assert.Single(decisions, d => d.Reason == nameof(InterfaceNoDraftReason.OfficerNotMatched)).Outcome);
        // Nothing stopped, and nothing of the connection changed.
        Assert.False((await StoredAsync(connection)).AcceptanceIsStopped);
    }

    [Fact]
    public async Task Each_draft_started_leaves_a_decision_that_names_the_rule()
    {
        var connection = await DispatchAsync();
        await DraftsOnAsync(connection);
        AsAdmin();
        await ImportAsync(connection, Call(1), Needed("26-0002") with { Address = "2 Elm St" });

        await MakeDraftsAsync();

        Assert.Single(await ReportsAsync());
        var decisions = await DecisionsAsync();
        var accepted = Assert.Single(decisions, d => d.Outcome == InterfaceAcceptanceOutcomes.Accepted);
        Assert.Equal(("On", 1, null, null), (accepted.Position, accepted.RuleRevision, accepted.Reason, accepted.PersonDid));
        // What was left says why on the suggestion and on its decision.
        var left = Assert.Single(decisions, d => d.Outcome == InterfaceAcceptanceOutcomes.Left);
        Assert.Equal(nameof(InterfaceNoDraftReason.OfficerNotMatched), left.Reason);
        Assert.Equal(InterfaceNoDraftReason.OfficerNotMatched, (await StoredSuggestionsAsync()).Single(s => s.Id == left.SuggestionId).Reason);
    }

    [Fact]
    public async Task More_live_acceptances_in_an_hour_than_the_limit_stop_acceptance_and_not_one_before()
    {
        var connection = await DraftsOnWithLimitAsync(hourly: 5);
        for (var call = 1; call <= 5; call++)
            await SystemSendsAsync(connection, Call(call));

        // At the limit: five were made, and nothing stopped.
        Assert.Equal(5, (await ReportsAsync()).Count);
        Assert.False((await StoredAsync(connection)).AcceptanceIsStopped);

        await SystemSendsAsync(connection, Call(6));

        // The sixth would be more than five: it is not made, and the connection's acceptance stops. The connection itself keeps running.
        Assert.Equal(5, (await ReportsAsync()).Count);
        var stopped = await StoredAsync(connection);
        Assert.Equal((InterfaceAcceptanceStopReasons.TooMany, false, InterfaceConnectionStatus.Live),
            (stopped.AcceptanceStopReason, stopped.AcceptsAutomatically, stopped.Status));
        Assert.NotNull(stopped.AcceptanceStoppedUtc);
        await using (var db = CreateDb())
        {
            // One line of history by the system, which says what was found and names no record.
            var line = Assert.Single(await db.InterfaceConnectionChanges.IgnoreQueryFilters().AsNoTracking()
                .Where(c => c.ConnectionId == connection.Id && c.Summary.StartsWith("Automatic acceptance stopped")).ToListAsync());
            Assert.Equal(InterfaceConnectionChange.TheSystem, line.ChangedByUserId);
            Assert.Contains("more than 5", line.Summary, StringComparison.Ordinal);
        }
        // The one that met the limit waits for a person with nothing said, and its decision says it was clean: it is what the stop left.
        var decisions = await DecisionsAsync();
        Assert.Equal(5, decisions.Count(d => d.Outcome == InterfaceAcceptanceOutcomes.Accepted));
        var met = Assert.Single(decisions, d => d.Outcome == InterfaceAcceptanceOutcomes.WouldAccept);
        Assert.Equal("On", met.Position);
        var waits = (await StoredSuggestionsAsync()).Single(s => s.Id == met.SuggestionId);
        Assert.Equal((InterfaceSuggestionStatus.Waiting, null, null), (waits.Status, waits.Reason, waits.DraftDueUtc));

        // Stopped, what arrives is decided as in a trial and waits; the stop is written once.
        await SystemSendsAsync(connection, Call(7));
        Assert.Equal(5, (await ReportsAsync()).Count);
        Assert.Equal(2, (await DecisionsAsync()).Count(d => d.Outcome == InterfaceAcceptanceOutcomes.WouldAccept));
        await using (var db = CreateDb())
            Assert.Single(await db.InterfaceConnectionChanges.IgnoreQueryFilters().AsNoTracking()
                .Where(c => c.ConnectionId == connection.Id && c.Summary.StartsWith("Automatic acceptance stopped")).ToListAsync());
    }

    [Fact]
    public async Task A_file_a_person_uploaded_does_not_count_toward_the_limit_in_an_hour()
    {
        var connection = await DraftsOnWithLimitAsync(hourly: 5);
        AsAdmin();
        await ImportAsync(connection, Enumerable.Range(1, 7).Select(Call).ToArray());

        await MakeDraftsAsync();

        Assert.Equal(7, (await ReportsAsync()).Count);
        Assert.False((await StoredAsync(connection)).AcceptanceIsStopped);
        // And what came in the file leaves the hour's count of live traffic where it was: five more by the system's own key are made.
        for (var call = 8; call <= 12; call++)
            await SystemSendsAsync(connection, Call(call));
        Assert.Equal(12, (await ReportsAsync()).Count);
        Assert.False((await StoredAsync(connection)).AcceptanceIsStopped);
    }

    [Fact]
    public async Task An_agreement_whose_review_date_has_passed_stops_acceptance_at_the_next_act()
    {
        var connection = await DispatchAsync();
        await DraftsOnAsync(connection);
        await using (var db = CreateDb())
            Assert.Equal(1, await db.InterfaceConnections.IgnoreQueryFilters().Where(c => c.Id == connection.Id)
                .ExecuteUpdateAsync(c => c.SetProperty(x => x.AgreementReviewDue, DateOnly.FromDateTime(Now.AddDays(-2)))));
        AsAdmin();
        await ImportAsync(connection, Call(1));

        await MakeDraftsAsync();

        Assert.Empty(await ReportsAsync());
        Assert.Equal(InterfaceAcceptanceStopReasons.AgreementDue, (await StoredAsync(connection)).AcceptanceStopReason);
    }

    private Task<InterfaceAcceptanceDto> ShownAsync(InterfaceConnection connection) => Send(new GetInterfaceAcceptanceQuery(connection.Id));

    private void AsSecondAdmin()
    {
        ActAs(UserB, AgencyA);
        ActWith(null);
    }

    private async Task SecondPersonAsync(bool required)
    {
        AsAdmin();
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.InterfaceSecondPersonActivates, required ? "On" : "Off"));
    }

    private async Task<List<string>> HistoryOfAsync(InterfaceConnection connection)
    {
        await using var db = CreateDb();
        return await db.InterfaceConnectionChanges.IgnoreQueryFilters().AsNoTracking().Where(c => c.ConnectionId == connection.Id)
            .OrderBy(c => c.ChangedAtUtc).Select(c => c.Summary).ToListAsync();
    }

    /// <summary>A connection with drafts on that the hour's limit of 5 has stopped: five drafts made, the sixth call left waiting.</summary>
    private async Task<InterfaceConnection> StoppedByTheHourAsync()
    {
        var connection = await DraftsOnWithLimitAsync(hourly: 5);
        for (var call = 1; call <= 6; call++)
            await SystemSendsAsync(connection, Call(call));
        Assert.Equal(InterfaceAcceptanceStopReasons.TooMany, (await StoredAsync(connection)).AcceptanceStopReason);
        return connection;
    }

    [Fact]
    public async Task Where_no_second_person_is_required_a_higher_limit_holds_at_once()
    {
        var connection = await DispatchAsync();
        await SecondPersonAsync(required: false);
        var shown = await ShownAsync(connection);
        Assert.Equal((30, 5, 1000, 3, 1, 10, 20, 5, 0),
            (shown.Limits.HourlyLimit, shown.Limits.HourlyMinimum, shown.Limits.HourlyMaximum, shown.Limits.OverruledLimit,
                shown.Limits.OverruledMinimum, shown.Limits.OverruledMaximum, shown.Limits.OverruledOfLatest, shown.Limits.ErrorsInARow, shown.Limits.Revision));
        Assert.Null(shown.Stop);

        Assert.Equal(InterfaceAcceptanceChange.Set, await Send(new SetInterfaceAcceptanceLimitsCommand(connection.Id, 1000, 10, 0)));

        shown = await ShownAsync(connection);
        Assert.Equal((1000, 10, 1, null), (shown.Limits.HourlyLimit, shown.Limits.OverruledLimit, shown.Limits.Revision, shown.Limits.Proposal));
        Assert.Contains(await HistoryOfAsync(connection), line => line.Contains("more than 1000 in an hour", StringComparison.Ordinal));

        // The revision the page read, the bounds, and the permission that turns a connection on.
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new SetInterfaceAcceptanceLimitsCommand(connection.Id, 40, 3, 0)));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new SetInterfaceAcceptanceLimitsCommand(connection.Id, 1001, 3, 1)));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new SetInterfaceAcceptanceLimitsCommand(connection.Id, 4, 3, 1)));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new SetInterfaceAcceptanceLimitsCommand(connection.Id, 30, 11, 1)));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new SetInterfaceAcceptanceLimitsCommand(connection.Id, 30, 0, 1)));
        ActWith(new HashSet<string> { Permissions.InterfaceRead, Permissions.InterfaceConfigure, Permissions.InterfaceReview });
        Assert.Equal(1000, (await ShownAsync(connection)).Limits.HourlyLimit);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SetInterfaceAcceptanceLimitsCommand(connection.Id, 40, 3, 1)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ConfirmInterfaceAcceptanceLimitsCommand(connection.Id, 1)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new TakeBackInterfaceAcceptanceLimitsProposalCommand(connection.Id, 1)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => Send(new ResumeInterfaceAcceptanceCommand(connection.Id, InterfaceAcceptanceResumeReasons.CauseFixed)));
    }

    [Fact]
    public async Task Where_a_second_person_is_required_a_higher_limit_waits_for_one_and_a_lower_holds_at_once()
    {
        var connection = await DispatchAsync();
        await SecondPersonAsync(required: true);

        // One number up and one down: the lower holds from now, and only the higher waits.
        Assert.Equal(InterfaceAcceptanceChange.Proposed, await Send(new SetInterfaceAcceptanceLimitsCommand(connection.Id, 200, 2, 0)));

        var shown = await ShownAsync(connection);
        Assert.True(shown.SecondPersonRequired);
        Assert.Equal((30, 2), (shown.Limits.HourlyLimit, shown.Limits.OverruledLimit));
        Assert.Equal((200, 2, true), (shown.Limits.Proposal!.HourlyLimit, shown.Limits.Proposal.OverruledLimit, shown.Limits.Proposal.ProposedByMe));
        // Never the proposer's to confirm.
        Assert.Equal(InterfaceConnection.SecondPersonCode, (await Assert.ThrowsAsync<DomainException>(
            () => Send(new ConfirmInterfaceAcceptanceLimitsCommand(connection.Id, shown.Limits.Revision)))).Code);

        AsSecondAdmin();
        shown = await ShownAsync(connection);
        Assert.False(shown.Limits.Proposal!.ProposedByMe);
        await Send(new ConfirmInterfaceAcceptanceLimitsCommand(connection.Id, shown.Limits.Revision));
        shown = await ShownAsync(connection);
        Assert.Equal((200, 2, null), (shown.Limits.HourlyLimit, shown.Limits.OverruledLimit, shown.Limits.Proposal));

        // A lower limit never waits, whoever sets it.
        Assert.Equal(InterfaceAcceptanceChange.Set, await Send(new SetInterfaceAcceptanceLimitsCommand(connection.Id, 50, 2, shown.Limits.Revision)));

        // Proposed again and taken back: the limits stand as they were. A proposal lapses as a rule's does.
        shown = await ShownAsync(connection);
        Assert.Equal(InterfaceAcceptanceChange.Proposed, await Send(new SetInterfaceAcceptanceLimitsCommand(connection.Id, 60, 2, shown.Limits.Revision)));
        AsAdmin();
        shown = await ShownAsync(connection);
        await Send(new TakeBackInterfaceAcceptanceLimitsProposalCommand(connection.Id, shown.Limits.Revision));
        shown = await ShownAsync(connection);
        Assert.Equal((50, null), (shown.Limits.HourlyLimit, shown.Limits.Proposal));
        Assert.Equal(InterfaceAcceptanceChange.Proposed, await Send(new SetInterfaceAcceptanceLimitsCommand(connection.Id, 60, 2, shown.Limits.Revision)));
        Time.Advance(InterfaceConnectionAcceptance.ProposalLasts + TimeSpan.FromMinutes(1));
        AsSecondAdmin();
        shown = await ShownAsync(connection);
        Assert.Null(shown.Limits.Proposal);
        Assert.Equal(InterfaceConnection.NoProposalCode, (await Assert.ThrowsAsync<DomainException>(
            () => Send(new ConfirmInterfaceAcceptanceLimitsCommand(connection.Id, shown.Limits.Revision)))).Code);

        // The agency switches the requirement off: the same person's higher limit now holds at once.
        await SecondPersonAsync(required: false);
        shown = await ShownAsync(connection);
        Assert.False(shown.SecondPersonRequired);
        Assert.Equal(InterfaceAcceptanceChange.Set, await Send(new SetInterfaceAcceptanceLimitsCommand(connection.Id, 60, 2, shown.Limits.Revision)));
        Assert.Equal(60, (await ShownAsync(connection)).Limits.HourlyLimit);
    }

    [Fact]
    public async Task A_person_starts_acceptance_again_with_a_reason_and_what_the_stop_left_stays_for_people()
    {
        var connection = await StoppedByTheHourAsync();
        // The same with a second person required: starting again restores what was agreed, and one person does it.
        await SecondPersonAsync(required: true);

        var shown = await ShownAsync(connection);
        Assert.True(shown.Stopped);
        Assert.Equal((InterfaceAcceptanceStopReasons.TooMany, false, 1), (shown.Stop!.Reason, shown.Stop.AgreementDue, shown.Stop.LeftWaiting));
        Assert.Equal(InterfaceAcceptanceResumeReasons.InWords.Keys.Order(), shown.Stop.ResumeReasons.Select(r => r.Key).Order());

        await Assert.ThrowsAsync<ValidationException>(() => Send(new ResumeInterfaceAcceptanceCommand(connection.Id, "BecauseISaySo")));
        Assert.True((await StoredAsync(connection)).AcceptanceIsStopped);

        Time.Advance(TimeSpan.FromHours(2));
        await Send(new ResumeInterfaceAcceptanceCommand(connection.Id, InterfaceAcceptanceResumeReasons.VolumeWasRight));

        var stored = await StoredAsync(connection);
        Assert.Equal((false, null, null, Now), (stored.AcceptanceIsStopped, stored.AcceptanceStopReason, stored.AcceptanceStoppedUtc, stored.AcceptanceCountedFromUtc));
        shown = await ShownAsync(connection);
        Assert.Equal((false, null), (shown.Stopped, shown.Stop));
        Assert.Contains(await HistoryOfAsync(connection),
            line => line.Contains("started again: that much data was expected", StringComparison.OrdinalIgnoreCase));
        // What the stop left is not accepted by starting again: it waits for a person.
        Assert.Equal(0, await MakeDraftsAsync());
        Assert.Equal(5, (await ReportsAsync()).Count);
        // What arrives now is accepted, and the count begins at the start.
        await SystemSendsAsync(connection, Call(7));
        Assert.Equal(6, (await ReportsAsync()).Count);
        Assert.False((await StoredAsync(connection)).AcceptanceIsStopped);

        AsAdmin();
        Assert.Equal(InterfaceConnection.NotStoppedCode, (await Assert.ThrowsAsync<DomainException>(
            () => Send(new ResumeInterfaceAcceptanceCommand(connection.Id, InterfaceAcceptanceResumeReasons.CauseFixed)))).Code);
    }

    [Fact]
    public async Task Acceptance_is_not_started_again_while_the_agreements_review_date_is_past()
    {
        var connection = await DispatchAsync();
        await DraftsOnAsync(connection);
        await using (var db = CreateDb())
            Assert.Equal(1, await db.InterfaceConnections.IgnoreQueryFilters().Where(c => c.Id == connection.Id)
                .ExecuteUpdateAsync(c => c.SetProperty(x => x.AgreementReviewDue, DateOnly.FromDateTime(Now.AddDays(-2)))));
        AsAdmin();
        await ImportAsync(connection, Call(1));
        await MakeDraftsAsync();

        AsAdmin();
        var shown = await ShownAsync(connection);
        Assert.Equal((InterfaceAcceptanceStopReasons.AgreementDue, true), (shown.Stop!.Reason, shown.Stop.AgreementDue));
        Assert.Equal(InterfaceConnection.AgreementDueCode, (await Assert.ThrowsAsync<DomainException>(
            () => Send(new ResumeInterfaceAcceptanceCommand(connection.Id, InterfaceAcceptanceResumeReasons.AgreementReviewed)))).Code);

        // The review recorded with a later date: now it starts.
        await using (var db = CreateDb())
            Assert.Equal(1, await db.InterfaceConnections.IgnoreQueryFilters().Where(c => c.Id == connection.Id)
                .ExecuteUpdateAsync(c => c.SetProperty(x => x.AgreementReviewDue, DateOnly.FromDateTime(Now.AddDays(300)))));
        await Send(new ResumeInterfaceAcceptanceCommand(connection.Id, InterfaceAcceptanceResumeReasons.AgreementReviewed));
        Assert.False((await StoredAsync(connection)).AcceptanceIsStopped);
    }

    private async Task PutANewMatchingLiveAsync(InterfaceConnection connection, bool acceptanceGoesOn)
    {
        AsAdmin();
        var type = InterfaceMessageTypes.CallForService;
        var mapping = await Send(new CreateInterfaceMappingDraftCommand(connection.Id, type.Key, type.Version, null));
        var draft = await Send(new GetInterfaceMappingQuery(connection.Id, mapping));
        await Send(new SaveInterfaceMappingDraftCommand(connection.Id, mapping, [.. Lines, Copy(CallForServiceMessage.CallId, "Case")], draft.Version.Revision));
        draft = await Send(new GetInterfaceMappingQuery(connection.Id, mapping));
        await Send(new PutInterfaceMappingLiveCommand(connection.Id, mapping, draft.Version.Revision, acceptanceGoesOn));
    }

    [Fact]
    public async Task A_new_matching_put_live_stops_acceptance_unless_its_request_says_that_it_goes_on()
    {
        var connection = await DispatchAsync();

        // A kind on trial accepts nothing, so a new matching stops nothing.
        await PositionAsync(connection, InterfaceAcceptanceKinds.ReportDraft, InterfaceAcceptancePosition.Trial);
        await PutANewMatchingLiveAsync(connection, acceptanceGoesOn: false);
        Assert.False((await StoredAsync(connection)).AcceptanceIsStopped);

        // On, and the person putting it live says that acceptance goes on.
        await DraftsOnAsync(connection);
        await PutANewMatchingLiveAsync(connection, acceptanceGoesOn: true);
        Assert.False((await StoredAsync(connection)).AcceptanceIsStopped);

        // On, and nothing said: stopped in the save that put it live, with a line of history by the system.
        await PutANewMatchingLiveAsync(connection, acceptanceGoesOn: false);
        var stopped = await StoredAsync(connection);
        Assert.Equal((InterfaceAcceptanceStopReasons.MappingChanged, false, InterfaceConnectionStatus.Live),
            (stopped.AcceptanceStopReason, stopped.AcceptsAutomatically, stopped.Status));
        Assert.Contains(await HistoryOfAsync(connection), line => line.Contains("a new matching of", StringComparison.Ordinal));
        // What arrives is decided and waits.
        await SystemSendsAsync(connection, Call(1));
        Assert.Empty(await ReportsAsync());
        Assert.Equal(InterfaceAcceptanceOutcomes.WouldAccept, Assert.Single(await DecisionsAsync()).Outcome);
        AsAdmin();
        Assert.Equal((InterfaceAcceptanceStopReasons.MappingChanged, 1), ((await ShownAsync(connection)).Stop!.Reason, (await ShownAsync(connection)).Stop!.LeftWaiting));
    }

    [Fact]
    public async Task A_persons_accept_of_what_was_on_trial_says_whether_they_did_the_same()
    {
        var connection = await DispatchAsync();
        await PositionAsync(connection, InterfaceAcceptanceKinds.ReportDraft, InterfaceAcceptancePosition.Trial);
        AsAdmin();
        await ImportAsync(connection, Call(1), Call(2), Call(3));
        Assert.Equal(3, await MakeDraftsAsync());
        var waiting = await StoredSuggestionsAsync();

        AsAdmin();
        // As it came; with a call number of their own; and rejected.
        await AcceptAsync(waiting[0].Id);
        await AcceptAsync(waiting[1].Id, new SuggestedReportValues(CallNumber: "26-9999"));
        var third = (await Send(new GetSuggestionQuery(waiting[2].Id)))!;
        await Send(new RejectSuggestionCommand(waiting[2].Id, third.Suggestion.Revision, InterfaceSuggestionRejection.NoReportNeeded));

        var decisions = await DecisionsAsync();
        Assert.Equal(3, decisions.Count);
        Assert.Equal(InterfaceAcceptancePersonDid.Same, decisions.Single(d => d.SuggestionId == waiting[0].Id).PersonDid);
        Assert.Equal(InterfaceAcceptancePersonDid.Changed, decisions.Single(d => d.SuggestionId == waiting[1].Id).PersonDid);
        Assert.Equal(InterfaceAcceptancePersonDid.Rejected, decisions.Single(d => d.SuggestionId == waiting[2].Id).PersonDid);
        Assert.All(decisions, d => Assert.Equal(Now, d.PersonAnsweredUtc));
    }
}
