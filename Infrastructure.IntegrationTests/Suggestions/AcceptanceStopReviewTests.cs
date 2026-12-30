using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// What the counts that stop a connection's acceptance take for one, and what for none (roadmap 1G.0 PR 23, automatic acceptance, A9, A16):
/// an acceptance a person went against counts once and the others of its report not at all, live traffic is told from a file by the message
/// that asked last, and a consideration that ends without an answer leaves its decision too.
/// </summary>
public sealed class AcceptanceStopReviewTests : AcceptanceStopHarness
{
    private async Task<InterfaceConnection> BothOnAsync()
    {
        var connection = await DispatchAsync();
        await DraftsOnAsync(connection);
        await RuleAsync(connection, InterfaceAcceptanceKinds.ReportCorrection);
        return connection;
    }

    /// <summary>What dispatch says of the call in its message number <paramref name="message"/>: another time each, the first at 14:05.</summary>
    private static Row Said(int call, int message) => Call(call) with
    {
        Seq = message.ToString(System.Globalization.CultureInfo.InvariantCulture),
        Received = message == 1 ? "12/20/2026 14:05" : $"12/20/2026 13:{50 - message}",
    };

    private async Task<int> AcceptedAsync() => (await DecisionsAsync()).Count(d => d.Outcome == InterfaceAcceptanceOutcomes.Accepted);

    /// <summary>How many times the engine found that somebody had gone against dispatch on a report.</summary>
    private async Task<int> WentAgainstAsync() => (await DecisionsAsync())
        .Count(d => d.Reason is nameof(InterfaceNoDraftReason.DecidedBefore) or nameof(InterfaceNoDraftReason.ReportDiffers));

    private async Task<Guid> ReportOfAsync(int call)
    {
        var called = (await StoredCallAsync($"26-{call:0000}")).Id;
        return (await StoredSuggestionsAsync()).Single(s => s.CallId == called && s.Kind == InterfaceSuggestionKind.NewReport).RecordId!.Value;
    }

    private async Task RejectWaitingAsync(int call)
    {
        var called = (await StoredCallAsync($"26-{call:0000}")).Id;
        var waiting = (await StoredSuggestionsAsync()).Single(s => s.CallId == called && s.Status == InterfaceSuggestionStatus.Waiting);
        AsAdmin();
        await Send(new RejectSuggestionCommand(waiting.Id, waiting.Revision, InterfaceSuggestionRejection.ReportStands));
    }

    [Fact]
    public async Task One_correction_a_person_undid_counts_once_and_not_the_draft_and_the_corrections_before_it()
    {
        var connection = await BothOnAsync();
        for (var message = 1; message <= 3; message++)
            await SystemSendsAsync(connection, Said(1, message));
        Assert.Equal(3, await AcceptedAsync());

        // One act of one person, and dispatch says yet another time: a person decided before.
        var last = (await StoredSuggestionsAsync()).Where(s => s.Kind == InterfaceSuggestionKind.ReportChange).MaxBy(s => s.AnsweredUtc)!;
        As(Supervisor);
        await Send(new UndoSuggestionCommand(last.Id));
        await SystemSendsAsync(connection, Said(1, 4));
        Assert.Equal(1, await WentAgainstAsync());

        // The next call is clean, and one of the latest three is no reason to stop.
        await SystemSendsAsync(connection, Said(2, 1));
        Assert.Equal(4, await AcceptedAsync());
        Assert.False((await StoredAsync(connection)).AcceptanceIsStopped);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_correction_the_engine_never_made_and_a_person_rejected_counts_against_nothing(bool onTrial)
    {
        var connection = await BothOnAsync();
        for (var call = 1; call <= 3; call++)
        {
            await SystemSendsAsync(connection, Said(call, 1));
            if (!onTrial)
                await SystemSendsAsync(connection, Said(call, 2));
        }
        if (onTrial)
            await PositionAsync(connection, InterfaceAcceptanceKinds.ReportCorrection, InterfaceAcceptancePosition.Trial);
        var accepted = await AcceptedAsync();
        Assert.Equal(onTrial ? 3 : 6, accepted);

        // On trial the engine makes no correction; with the kind on it leaves one of another day to a person. The person rejects each, and
        // dispatch's next word on the call is theirs to answer.
        for (var call = 1; call <= 3; call++)
        {
            await SystemSendsAsync(connection, onTrial ? Said(call, 2) : Said(call, 3) with { Received = "12/18/2026 13:45" });
            await RejectWaitingAsync(call);
            await SystemSendsAsync(connection, Said(call, 4));
        }
        Assert.Equal(3, await WentAgainstAsync());

        await SystemSendsAsync(connection, Said(4, 1));
        Assert.Equal(accepted + 1, await AcceptedAsync());
        Assert.False((await StoredAsync(connection)).AcceptanceIsStopped);
    }

    [Fact]
    public async Task Three_corrections_their_officer_typed_over_stop_acceptance_and_not_two()
    {
        var connection = await BothOnAsync();
        for (var call = 1; call <= 3; call++)
        {
            await SystemSendsAsync(connection, Said(call, 1));
            await SystemSendsAsync(connection, Said(call, 2));
        }
        Assert.Equal(6, await AcceptedAsync());

        // Their officer knows better, and dispatch says yet another time.
        async Task TypeOverAsync(int call)
        {
            var report = await ReportOfAsync(call);
            As(Officer);
            var shown = (await Send(new GetIncidentByIdQuery(report)))!;
            await Send(new SaveIncidentPageCommand(report, shown.Details, shown.LocationId, ExpectedVersion: shown.Version,
                When: new IncidentWhen(null, new DateTime(2026, 12, 20, 19, 0, 0, DateTimeKind.Utc))));
            await SystemSendsAsync(connection, Said(call, 3));
        }
        await TypeOverAsync(1);
        await TypeOverAsync(2);
        // Nothing is suggested for a report that holds its officer's own time, so no decision says that they went against dispatch.
        Assert.Equal(0, await WentAgainstAsync());
        await SystemSendsAsync(connection, Said(4, 1));
        Assert.Equal(7, await AcceptedAsync());
        Assert.False((await StoredAsync(connection)).AcceptanceIsStopped);

        await TypeOverAsync(3);
        await SystemSendsAsync(connection, Said(5, 1));

        Assert.Equal(7, await AcceptedAsync());
        Assert.Equal(InterfaceAcceptanceStopReasons.OftenOverruled, (await StoredAsync(connection)).AcceptanceStopReason);
        Assert.Contains(await HistoryOfAsync(connection), l => l.Contains("3 of the latest 7", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_file_of_what_the_system_sent_before_it_is_a_file_and_goes_past_the_hours_limit()
    {
        var connection = await StoppedByTheHourAsync();
        for (var call = 7; call <= 12; call++)
            await SystemSendsAsync(connection, Call(call));
        AsAdmin();
        await Send(new ResumeInterfaceAcceptanceCommand(connection.Id, InterfaceAcceptanceResumeReasons.VolumeWasRight));

        // Seven calls that wait since they came live, uploaded by a person on a connection that takes five an hour.
        await ImportAsync(connection, [.. Enumerable.Range(6, 7).Select(n => Call(n) with { Seq = "2" })]);
        await MakeDraftsAsync();

        Assert.Equal(12, await AcceptedAsync());
        Assert.False((await StoredAsync(connection)).AcceptanceIsStopped);
    }

    [Fact]
    public async Task What_the_system_sends_live_is_held_to_the_limit_though_a_file_said_it_first()
    {
        var connection = await DraftsOnWithLimitAsync(hourly: 5);
        await DraftsOnAsync(connection, on: false);
        AsAdmin();
        await ImportAsync(connection, [.. Enumerable.Range(1, 7).Select(n => Call(n) with { Seq = "1" })]);
        Assert.Equal(0, await MakeDraftsAsync());

        await DraftsOnAsync(connection);
        for (var call = 1; call <= 7; call++)
            await SystemSendsAsync(connection, Call(call) with { Seq = "2" });

        Assert.Equal(5, await AcceptedAsync());
        Assert.Equal(InterfaceAcceptanceStopReasons.TooMany, (await StoredAsync(connection)).AcceptanceStopReason);
    }

    /// <summary>Three tries that fail, and the look that finds none is left.</summary>
    private async Task FailEveryTryAsync()
    {
        for (var look = 0; look <= InterfaceSuggestion.MaxDraftTries; look++)
        {
            await MakeDraftsAsync();
            Time.Advance(InterfaceSuggestion.DraftTryWait);
        }
    }

    [Theory]
    [InlineData(InterfaceAcceptancePosition.On, InterfaceNoDraftReason.NotMade)]
    [InlineData(InterfaceAcceptancePosition.Trial, null)]
    public async Task Tries_that_all_failed_leave_a_decision_and_tell_the_queue_only_with_the_kind_on(
        InterfaceAcceptancePosition position, InterfaceNoDraftReason? said)
    {
        var connection = await DispatchAsync();
        await PositionAsync(connection, InterfaceAcceptanceKinds.ReportDraft, position);
        AsAdmin();
        await ImportAsync(connection, Call(1));
        ChangeAccount(Officer, u => u with { Roles = null! });

        await FailEveryTryAsync();

        var waits = await StoredSuggestionAsync();
        Assert.Equal((InterfaceSuggestionStatus.Waiting, said, null), (waits.Status, waits.Reason, waits.DraftDueUtc));
        var decision = Assert.Single(await DecisionsAsync());
        Assert.Equal((InterfaceAcceptanceOutcomes.Left, nameof(InterfaceNoDraftReason.NotMade), position.ToString()),
            (decision.Outcome, decision.Reason, decision.Position));
    }

    [Fact]
    public async Task Tries_that_failed_for_the_last_time_since_the_latest_acceptance_count_though_they_were_asked_for_before_it()
    {
        var connection = await DispatchAsync();
        await DraftsOnAsync(connection);
        AsAdmin();
        await AnswerAsync(connection.Id, CallForServiceMessage.OfficerListKey, "731", InterfaceAgencyCodes.CodeOf(Supervisor));
        await ImportAsync(connection, [.. Enumerable.Range(1, 4).Select(Call)]);
        ChangeAccount(Officer, u => u with { Roles = null! });
        await MakeDraftsAsync();
        // Four tries failed, which is one fewer than stops acceptance: a clean call is accepted beside them. They go on failing, and a fifth with them.
        await ImportAsync(connection, Call(6) with { Badge = "731" });
        await MakeDraftsAsync();
        await ImportAsync(connection, Call(5));
        await FailEveryTryAsync();
        Assert.Equal(1, await AcceptedAsync());
        Assert.Equal(5, (await DecisionsAsync()).Count(d => d.Outcome == InterfaceAcceptanceOutcomes.Left));
        Assert.False((await StoredAsync(connection)).AcceptanceIsStopped);

        AsAdmin();
        await ImportAsync(connection, Call(7) with { Badge = "731" });
        await MakeDraftsAsync();

        Assert.Equal(1, await AcceptedAsync());
        Assert.Equal(InterfaceAcceptanceStopReasons.OurErrors, (await StoredAsync(connection)).AcceptanceStopReason);
    }

    [Fact]
    public async Task A_report_edited_for_longer_than_the_engine_waits_leaves_a_decision()
    {
        var connection = await BothOnAsync();
        await SettingAsync(ConfigurationKeys.InterfaceAcceptLockWaitMinutes, "0");
        await SystemSendsAsync(connection, Said(1, 1));
        As(Officer);
        await Send(new AcquireIncidentLockCommand(await ReportOfAsync(1)));

        await SystemSendsAsync(connection, Said(1, 2));

        var decision = Assert.Single(await DecisionsAsync(), d => d.Kind == InterfaceAcceptanceKinds.ReportCorrection);
        Assert.Equal((InterfaceAcceptanceOutcomes.Left, nameof(InterfaceNoDraftReason.ReportLocked)), (decision.Outcome, decision.Reason));
        Assert.Equal(InterfaceNoDraftReason.ReportLocked,
            Assert.Single(await StoredSuggestionsAsync(), s => s.Status == InterfaceSuggestionStatus.Waiting).Reason);
    }

    [Fact]
    public async Task What_a_stop_left_no_longer_waits_once_an_officer_started_the_report_themselves()
    {
        var connection = await StoppedByTheHourAsync();
        AsAdmin();
        Assert.Equal(1, (await ShownAsync(connection)).Stop!.LeftWaiting);

        await StartAsync(Officer, "26-0006");

        AsAdmin();
        Assert.Equal(0, (await ShownAsync(connection)).Stop!.LeftWaiting);
    }
}
