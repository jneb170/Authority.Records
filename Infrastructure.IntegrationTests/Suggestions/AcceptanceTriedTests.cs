using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// Trying a kind before it is turned on, and reading what it did since (roadmap 1G.0 PR 23, second part, automatic acceptance A10, A11, A17 and A18): the look back
/// over what people answered, a trial's result, the week in three numbers, the latest acceptances beside a stop, and who answered in the review queue.
/// </summary>
public sealed class AcceptanceTriedTests : AcceptanceStopHarness
{
    private const string Drafts = InterfaceAcceptanceKinds.ReportDraft, Corrections = InterfaceAcceptanceKinds.ReportCorrection;

    private async Task<InterfaceSuggestion> OfAsync(int call, InterfaceSuggestionKind kind = InterfaceSuggestionKind.NewReport)
    {
        var id = (await StoredCallAsync($"26-{call:0000}")).Id;
        return (await StoredSuggestionsAsync()).Last(s => s.CallId == id && s.Kind == kind);
    }

    private Task<InterfaceAcceptanceTriedDto> LookBackAsync(InterfaceConnection connection, string kind = Drafts, IReadOnlyDictionary<string, int>? options = null)
    {
        AsAdmin();
        return Send(new LookBackOnAcceptanceQuery(connection.Id, kind, options));
    }

    private async Task RejectAsync(int call, InterfaceSuggestionKind kind = InterfaceSuggestionKind.NewReport)
    {
        AsAdmin();
        var suggestion = await OfAsync(call, kind);
        await Send(new RejectSuggestionCommand(suggestion.Id, suggestion.Revision,
            kind == InterfaceSuggestionKind.NewReport ? InterfaceSuggestionRejection.NoReportNeeded : InterfaceSuggestionRejection.ReportStands));
    }

    [Fact]
    public async Task A_look_back_says_what_drafts_the_rule_would_have_made_of_what_people_answered_up_to_ninety_days_ago()
    {
        // Everything off: people answer, and nothing of it was ever decided by the engine.
        var connection = await DispatchAsync();
        AsAdmin();
        await ImportAsync(connection, Call(1), Call(2), Call(3), Call(4) with { Badge = "" }, Call(5));
        AsAdmin();
        // As it came; with a number of their own; and rejected. Dispatch names no officer for the fourth, and the fifth nobody answered.
        await AcceptAsync((await OfAsync(1)).Id);
        await AcceptAsync((await OfAsync(2)).Id, new SuggestedReportValues(CallNumber: "26-9999"));
        await RejectAsync(3);
        AsAdmin();
        await AcceptAsync((await OfAsync(4)).Id);
        Assert.Empty(await DecisionsAsync());

        // A month later the calls are older than the rule takes, and the draft of the first exists: neither is held against it.
        Time.Advance(TimeSpan.FromDays(30));
        var tried = await LookBackAsync(connection);

        Assert.Equal((4, 0, 3, 1, 1, 1, 0), (tried.Considered, tried.NotReached, tried.WouldAccept, tried.Same, tried.Changed, tried.Rejected, tried.Unanswered));
        Assert.Equal(new InterfaceAcceptanceReasonCountDto(InterfaceNoDraftReason.OfficerNotMatched, 1), Assert.Single(tried.LeftToPerson));
        Assert.Equal(new[] { ("26-0002", InterfaceAcceptancePersonDid.Changed), ("26-0003", InterfaceAcceptancePersonDid.Rejected) }.Order(),
            tried.Disagreements.Select(d => (d.CallNumber, d.PersonDid)).Order());
        Assert.Equal((2, Now.AddDays(-90), Now), (tried.DisagreementsTotal, tried.FromUtc, tried.ToUtc));
        Assert.NotEmpty(tried.NotAsked);
        // It reads and writes nothing.
        Assert.Empty(await DecisionsAsync());
        Assert.Equal(3, (await ReportsAsync()).Count);

        Time.Advance(TimeSpan.FromDays(61));
        Assert.Equal(0, (await LookBackAsync(connection)).Considered);
    }

    [Fact]
    public async Task A_look_back_has_the_second_draft_of_one_event_wait_as_the_rule_does()
    {
        var connection = await DispatchAsync();
        AsAdmin();
        await ImportAsync(connection, Call(1), Call(2) with { Address = Call(1).Address, Received = "12/20/2026 14:15" });
        AsAdmin();
        await AcceptAsync((await OfAsync(1)).Id);
        Time.Advance(TimeSpan.FromMinutes(1));
        await RejectAsync(2);

        var tried = await LookBackAsync(connection);

        Assert.Equal((2, 1, 1, 0), (tried.Considered, tried.WouldAccept, tried.Same, tried.Rejected));
        // It stands on another record, so it is told as one neutral reason to every reader.
        Assert.Equal(new InterfaceAcceptanceReasonCountDto(InterfaceNoDraftReason.NotMade, 1), Assert.Single(tried.LeftToPerson));
    }

    [Fact]
    public async Task A_look_back_on_corrections_compares_with_what_the_report_said_before_the_answer_and_tries_another_limit()
    {
        var connection = await DispatchAsync();
        AsAdmin();
        await ImportAsync(connection, Call(1), Call(2), Call(3));
        foreach (var call in new[] { 1, 2, 3 })
            await StartAsync(Officer, $"26-{call:0000}");
        AsAdmin();
        // Twenty minutes earlier; twenty hours earlier; and one that a person rejects.
        await ImportAsync(connection, Call(1) with { Seq = "2", Received = "12/20/2026 13:45" }, Call(2) with { Seq = "2", Received = "12/19/2026 18:05" },
            Call(3) with { Seq = "2", Received = "12/20/2026 13:45" });
        foreach (var call in new[] { 1, 2 })
        {
            AsAdmin();
            await AcceptAsync((await OfAsync(call, InterfaceSuggestionKind.ReportChange)).Id);
        }
        await RejectAsync(3, InterfaceSuggestionKind.ReportChange);
        // The report says another time by now, which is nothing the rule was asked.
        Time.Advance(TimeSpan.FromDays(3));
        var report = (await OfAsync(1, InterfaceSuggestionKind.ReportChange)).RecordId!.Value;
        As(Officer);
        var shown = (await Send(new GetIncidentByIdQuery(report)))!;
        await Send(new SaveIncidentPageCommand(report, shown.Details, shown.LocationId, ExpectedVersion: shown.Version,
            When: new IncidentWhen(null, new DateTime(2026, 12, 20, 19, 10, 0, DateTimeKind.Utc))));

        var tried = await LookBackAsync(connection, Corrections);
        Assert.Equal((3, 3, 2, 0, 1), (tried.Considered, tried.WouldAccept, tried.Same, tried.Changed, tried.Rejected));

        var option = InterfaceAcceptanceRegistry.ReportCorrection.Options.Single();
        tried = await LookBackAsync(connection, Corrections, new Dictionary<string, int> { [option.Key] = 1 });
        Assert.Equal((3, 2, 1, 1), (tried.Considered, tried.WouldAccept, tried.Same, tried.LeftToPerson.Sum(l => l.Count)));
        await Assert.ThrowsAsync<DomainException>(() => LookBackAsync(connection, Corrections, new Dictionary<string, int> { [option.Key] = 100_000 }));
    }

    [Fact]
    public async Task A_correction_of_a_report_a_court_order_closed_since_is_in_no_number_of_a_look_back()
    {
        var connection = await DispatchAsync();
        AsAdmin();
        await ImportAsync(connection, Call(1), Call(2));
        var closed = await StartAsync(Officer, "26-0001");
        await StartAsync(Officer, "26-0002");
        AsAdmin();
        await ImportAsync(connection, [.. new[] { 1, 2 }.Select(c => Call(c) with { Seq = "2", Received = "12/20/2026 13:45" })]);
        foreach (var call in new[] { 1, 2 })
        {
            AsAdmin();
            await AcceptAsync((await OfAsync(call, InterfaceSuggestionKind.ReportChange)).Id);
        }
        Assert.Equal(2, (await LookBackAsync(connection, Corrections)).Considered);
        await using (var db = CreateDb())
        {
            db.Add(new RestrictedRecord(closed, JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, RecordRestrictions.Nondisclosed, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        var tried = await LookBackAsync(connection, Corrections);

        Assert.Equal((1, 1, 0, 0), (tried.Considered, tried.WouldAccept, tried.NotReached, tried.LeftToPerson.Count));
        Assert.DoesNotContain(tried.Disagreements, d => d.IncidentId == closed);
    }

    [Fact]
    public async Task A_trials_result_counts_each_suggestion_once_by_what_was_decided_last_and_lists_where_people_did_otherwise()
    {
        var connection = await DispatchAsync();
        await PositionAsync(connection, Drafts, InterfaceAcceptancePosition.Trial);
        AsAdmin();
        await ImportAsync(connection, Call(1), Call(2), Call(3), Call(4) with { Badge = "" }, Call(5));
        await MakeDraftsAsync();
        // The first comes again, and is decided again.
        AsAdmin();
        await ImportAsync(connection, Call(1) with { Seq = "2", Received = "12/20/2026 14:09" });
        await MakeDraftsAsync();
        AsAdmin();
        await AcceptAsync((await OfAsync(1)).Id);
        await AcceptAsync((await OfAsync(2)).Id, new SuggestedReportValues(CallNumber: "26-9999"));
        await RejectAsync(3);

        AsAdmin();
        var tried = await Send(new GetAcceptanceTrialQuery(connection.Id, Drafts, PageSize: 1));

        Assert.Equal((5, 4, 1, 1, 1, 1), (tried.Considered, tried.WouldAccept, tried.Same, tried.Changed, tried.Rejected, tried.Unanswered));
        Assert.Equal(new InterfaceAcceptanceReasonCountDto(InterfaceNoDraftReason.OfficerNotMatched, 1), Assert.Single(tried.LeftToPerson));
        Assert.Equal((2, 1, 1), (tried.DisagreementsTotal, tried.Disagreements.Count, tried.PageNumber));
        // The other kind was never on trial.
        Assert.Equal(0, (await Send(new GetAcceptanceTrialQuery(connection.Id, Corrections))).Considered);
        // Turned on, what the engine does now is no part of the trial.
        await DraftsOnAsync(connection);
        await SystemSendsAsync(connection, Call(6));
        AsAdmin();
        Assert.Equal(5, (await Send(new GetAcceptanceTrialQuery(connection.Id, Drafts))).Considered);
    }

    [Fact]
    public async Task A_kind_is_tried_by_who_sets_connections_up_or_turns_them_on_in_their_own_agency()
    {
        var connection = await DispatchAsync();
        var asked = new Func<Task>[]
        {
            () => Send(new LookBackOnAcceptanceQuery(connection.Id, Drafts)), () => Send(new GetAcceptanceTrialQuery(connection.Id, Drafts)),
        };
        foreach (var ask in asked)
        {
            As(Supervisor, Permissions.InterfaceRead);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(ask);
            As(Supervisor, Permissions.InterfaceRead, Permissions.InterfaceConfigure);
            await ask();
            As(Supervisor, Permissions.InterfaceRead, Permissions.InterfaceActivate);
            await ask();
            As(Supervisor, Permissions.InterfaceActivate);
            if (!RolePermissions.For(RoleNames.Supervisor).Contains(Permissions.InterfaceRead))
                await Assert.ThrowsAsync<UnauthorizedAccessException>(ask);
            AsAdmin(AgencyB);
            await Assert.ThrowsAsync<InvalidOperationException>(ask);
        }
        AsAdmin();
        await Assert.ThrowsAsync<DomainException>(() => Send(new LookBackOnAcceptanceQuery(connection.Id, "Places")));
    }

    [Fact]
    public async Task What_a_reader_may_not_see_is_in_no_number_of_a_trial_a_look_back_or_the_week()
    {
        var connection = await DispatchAsync();
        await DraftsOnAsync(connection);
        await SystemSendsAsync(connection, Call(1));
        await SystemSendsAsync(connection, Call(2));
        await SystemSendsAsync(connection, Call(3) with { Badge = "" });
        AsAdmin();
        Assert.Equal((2, 1, 0), (await ShownAsync(connection) is var all ? (all.Week.Accepted, all.Week.LeftToPerson, all.Week.Undone) : default));

        // The first report is restricted to those who may read such a record.
        await RestrictAsync((await OfAsync(1)).RecordId!.Value);
        As(Supervisor, Permissions.InterfaceRead);
        var visible = 0;
        foreach (var view in new[] { SuggestionQueueView.Open, SuggestionQueueView.Accepted })
            visible += (await Send(new GetSuggestionsPageQuery(view, ConnectionId: connection.Id))).Items.Count;
        var week = (await ShownAsync(connection)).Week;
        Assert.Equal(visible, week.Accepted + week.LeftToPerson);
        Assert.Equal(1, week.LeftToPerson);

        Time.Advance(TimeSpan.FromDays(8));
        AsAdmin();
        Assert.Equal((0, 0, 0), (await ShownAsync(connection) is var later ? (later.Week.Accepted, later.Week.LeftToPerson, later.Week.Undone) : default));
    }

    [Fact]
    public async Task The_week_the_latest_beside_a_stop_and_the_queues_filter_tell_what_the_engine_did_from_what_people_did()
    {
        var connection = await DraftsOnWithLimitAsync(hourly: 5);
        for (var call = 1; call <= 5; call++)
            await SystemSendsAsync(connection, Call(call));
        AsAdmin();
        var undone = (await OfAsync(2)).Id;
        await Send(new UndoSuggestionCommand(undone));
        await SystemSendsAsync(connection, Call(6));
        AsAdmin();
        await AcceptAsync((await OfAsync(6)).Id);

        AsAdmin();
        var shown = await ShownAsync(connection);

        // The sixth was clean and met the limit: the engine did not leave it, the stop did, and a person accepted it.
        Assert.Equal((5, 0, 1), (shown.Week.Accepted, shown.Week.LeftToPerson, shown.Week.Undone));
        var latest = shown.Stop!.Latest;
        Assert.Equal(new[] { 5, 4, 3, 2, 1 }.Select(c => OfAsync(c).Result.Id), latest.Select(l => l.SuggestionId));
        Assert.Equal([undone], latest.Where(l => l.Undone).Select(l => l.SuggestionId));

        async Task<int> AnsweredAsync(SuggestionQueueView view, SuggestionAnsweredBy by) =>
            (await Send(new GetSuggestionsPageQuery(view, ConnectionId: connection.Id, Answered: by))).TotalCount;
        Assert.Equal((4, 1), (await AnsweredAsync(SuggestionQueueView.Accepted, SuggestionAnsweredBy.Automatically), await AnsweredAsync(SuggestionQueueView.Undone, SuggestionAnsweredBy.Automatically)));
        Assert.Equal((1, 0), (await AnsweredAsync(SuggestionQueueView.Accepted, SuggestionAnsweredBy.APerson), await AnsweredAsync(SuggestionQueueView.Undone, SuggestionAnsweredBy.APerson)));
    }
}
