using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Review.Commands;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// A kind on trial, and one that is on while acceptance is stopped, decides as one that is on does (roadmap 1G.0 PR 23, automatic
/// acceptance, A10, A16), also where the answer rests on what the engine did before: what it would have made counts as made.
/// </summary>
public sealed class AcceptanceTrialAsOnTests : AcceptanceStopHarness
{
    private const string WouldRepeat = "Left CallMayRepeat";

    /// <summary>Received ten minutes after the calls of <see cref="AcceptanceStopHarness.Call"/>, at the address of the call <paramref name="of"/>.</summary>
    private static Row SameEvent(int number, int of) => Call(number) with { Address = Call(of).Address, Received = "12/20/2026 14:15" };

    private async Task<List<string>> SaidAsync() =>
        (await DecisionsAsync()).Select(d => d.Reason is null ? d.Outcome : $"{d.Outcome} {d.Reason}").ToList();

    private async Task<InterfaceSuggestion> OfAsync(int call)
    {
        var called = (await StoredCallAsync($"26-{call:0000}")).Id;
        return (await StoredSuggestionsAsync()).Single(s => s.CallId == called);
    }

    [Theory]
    [InlineData(InterfaceAcceptancePosition.On, InterfaceAcceptanceOutcomes.Accepted)]
    [InlineData(InterfaceAcceptancePosition.Trial, InterfaceAcceptanceOutcomes.WouldAccept)]
    public async Task A_second_call_of_one_event_is_left_to_a_person_in_both_positions(InterfaceAcceptancePosition position, string clean)
    {
        var connection = await DispatchAsync();
        await AnswerAsync(connection.Id, CallForServiceMessage.OfficerListKey, "530", InterfaceAgencyCodes.CodeOf(Investigator));
        await PositionAsync(connection, InterfaceAcceptanceKinds.ReportDraft, position);

        await SystemSendsAsync(connection, Call(1));
        await SystemSendsAsync(connection, SameEvent(2, of: 1));
        // Another officer's, one of another time and one elsewhere are of another event.
        await SystemSendsAsync(connection, SameEvent(3, of: 1) with { Badge = "530" });
        await SystemSendsAsync(connection, SameEvent(4, of: 1) with { Received = "12/20/2026 14:36" });
        await SystemSendsAsync(connection, Call(5));

        var said = await SaidAsync();
        Assert.Equal([clean, WouldRepeat, clean, clean, clean], said);
    }

    [Fact]
    public async Task On_trial_a_call_whose_draft_a_person_did_not_want_repeats_nothing()
    {
        var connection = await DispatchAsync();
        await PositionAsync(connection, InterfaceAcceptanceKinds.ReportDraft, InterfaceAcceptancePosition.Trial);
        await SystemSendsAsync(connection, Call(1));
        var first = await OfAsync(1);
        AsAdmin();
        await Send(new RejectSuggestionCommand(first.Id, first.Revision, InterfaceSuggestionRejection.NoReportNeeded));

        await SystemSendsAsync(connection, SameEvent(2, of: 1));

        Assert.Equal([InterfaceAcceptanceOutcomes.WouldAccept, InterfaceAcceptanceOutcomes.WouldAccept], await SaidAsync());
    }

    [Fact]
    public async Task Of_two_calls_of_one_event_that_a_stop_left_one_is_said_to_wait_as_clean()
    {
        var connection = await StoppedByTheHourAsync();

        await SystemSendsAsync(connection, Call(11));
        await SystemSendsAsync(connection, SameEvent(12, of: 11));

        Assert.Equal([InterfaceAcceptanceOutcomes.WouldAccept, WouldRepeat], (await SaidAsync()).TakeLast(2));
        AsAdmin();
        // The sixth call, whose limit stopped it, and the first of the two.
        Assert.Equal(2, (await ShownAsync(connection)).Stop!.LeftWaiting);
    }

    [Theory]
    [InlineData(InterfaceAcceptancePosition.On, InterfaceAcceptanceOutcomes.Accepted)]
    [InlineData(InterfaceAcceptancePosition.Trial, InterfaceAcceptanceOutcomes.WouldAccept)]
    public async Task The_fourth_correction_of_a_report_in_a_day_is_left_to_a_person_in_both_positions(InterfaceAcceptancePosition position, string clean)
    {
        var connection = await ReportStartedAsync(position);

        foreach (var (seq, at) in new[] { ("2", "13:45"), ("3", "13:40"), ("4", "13:42"), ("5", "13:47") })
            await SystemSendsAsync(connection, Call(1) with { Seq = seq, Received = $"12/20/2026 {at}" });

        Assert.Equal([clean, clean, clean, "Left CorrectedOften"], await SaidAsync());
    }

    [Fact]
    public async Task On_trial_what_dispatch_says_twice_counts_once_and_what_it_said_the_day_before_not_at_all()
    {
        var connection = await ReportStartedAsync(InterfaceAcceptancePosition.Trial);
        async Task SaysAsync(string seq, string at) =>
            await SystemSendsAsync(connection, Call(1) with { Seq = seq, Received = $"12/20/2026 {at}" });

        await SaysAsync("2", "13:45");
        Time.Advance(TimeSpan.FromHours(25));
        // Two words, each said twice: the engine looks each time, and the report would have taken two.
        foreach (var (seq, at) in new[] { ("3", "13:40"), ("4", "13:40"), ("5", "13:42"), ("6", "13:42") })
            await SaysAsync(seq, at);
        await SaysAsync("7", "13:47");
        Assert.All(await SaidAsync(), s => Assert.Equal(InterfaceAcceptanceOutcomes.WouldAccept, s));

        await SaysAsync("8", "13:49");
        Assert.Equal("Left CorrectedOften", (await SaidAsync())[^1]);
    }

    [Fact]
    public async Task What_a_stop_left_no_longer_counts_a_change_the_engine_has_since_left_to_a_person()
    {
        var connection = await DraftsOnWithLimitAsync(hourly: 5);
        await PositionAsync(connection, InterfaceAcceptanceKinds.ReportCorrection, InterfaceAcceptancePosition.On);
        for (var call = 1; call <= 6; call++)
            await SystemSendsAsync(connection, Call(call));
        await SystemSendsAsync(connection, Call(1) with { Seq = "2", Received = "12/20/2026 13:45" });
        AsAdmin();
        Assert.Equal(2, (await ShownAsync(connection)).Stop!.LeftWaiting);

        // The report goes to review, and dispatch says the same again.
        var report = (await StoredSuggestionsAsync()).Single(s => s.Kind == InterfaceSuggestionKind.ReportChange).RecordId!.Value;
        await SubmitAsync(report);
        await SystemSendsAsync(connection, Call(1) with { Seq = "3", Received = "12/20/2026 13:45" });

        Assert.Equal("Left ReportInReview", (await SaidAsync())[^1]);
        AsAdmin();
        Assert.Equal(1, (await ShownAsync(connection)).Stop!.LeftWaiting);
    }

    /// <summary>Dispatch's own later word, which waited because the report was in review, and a time of the officer's own.</summary>
    [Theory]
    [InlineData(40, false)]
    [InlineData(20, true)]
    public async Task An_officer_who_types_dispatchs_later_word_overrules_nothing_and_one_who_types_their_own_does(int minute, bool stops)
    {
        var connection = await ReportStartedAsync(InterfaceAcceptancePosition.On);
        await PositionAsync(connection, InterfaceAcceptanceKinds.ReportDraft, InterfaceAcceptancePosition.On);
        await using (var db = CreateDb())
            Assert.Equal(1, await db.InterfaceConnections.IgnoreQueryFilters().Where(c => c.Id == connection.Id)
                .ExecuteUpdateAsync(c => c.SetProperty(x => x.AcceptanceOverruledLimit, 1)));
        await SystemSendsAsync(connection, Call(1) with { Seq = "2", Received = "12/20/2026 13:45" });
        var report = (await StoredSuggestionsAsync()).Single(s => s.Kind == InterfaceSuggestionKind.ReportChange).RecordId!.Value;
        var review = await SubmitAsync(report);
        await SystemSendsAsync(connection, Call(1) with { Seq = "3", Received = "12/20/2026 13:40" });
        Assert.Equal([InterfaceAcceptanceOutcomes.Accepted, "Left ReportInReview"], await SaidAsync());

        As(Supervisor);
        await Send(new ReturnIncidentReportCommand(report, review, "Dispatch corrected the time."));
        As(Officer);
        var shown = (await Send(new GetIncidentByIdQuery(report)))!;
        await Send(new SaveIncidentPageCommand(report, shown.Details, shown.LocationId, ExpectedVersion: shown.Version,
            When: new IncidentWhen(null, new DateTime(2026, 12, 20, 19, minute, 0, DateTimeKind.Utc))));
        await SystemSendsAsync(connection, Call(9));

        Assert.Equal(stops ? InterfaceAcceptanceStopReasons.OftenOverruled : null, (await StoredAsync(connection)).AcceptanceStopReason);
    }

    /// <summary>A connection with the kind for corrections in <paramref name="position"/>, and the report an officer started from its first call.</summary>
    private async Task<InterfaceConnection> ReportStartedAsync(InterfaceAcceptancePosition position)
    {
        var connection = await DispatchAsync();
        await PositionAsync(connection, InterfaceAcceptanceKinds.ReportCorrection, position);
        await SystemSendsAsync(connection, Call(1));
        await StartAsync(Officer, "26-0001");
        return connection;
    }
}
