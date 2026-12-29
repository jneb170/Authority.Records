using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// What a report itself refuses is asked before the limits are counted, and on trial too (roadmap 1G.0 PR 23, automatic acceptance, A10, A16):
/// a correction that would not be made stops nothing, and a trial says of it what the act would have said.
/// </summary>
public sealed class AcceptanceActOrderTests : AcceptanceStopHarness
{
    /// <summary>What there is about the report that keeps dispatch's correction out of it.</summary>
    public enum Refusal
    {
        InReview,
        BeingEdited,
        TimesOutOfOrder,
    }

    /// <summary>What dispatch says of the first call a second time: received at 13:45 and not at 14:05.</summary>
    private static readonly Row Corrected = Call(1) with { Seq = "2", Received = "12/20/2026 13:45" };

    private async Task<InterfaceSuggestion> CorrectionAsync() =>
        Assert.Single(await StoredSuggestionsAsync(), s => s.Kind == InterfaceSuggestionKind.ReportChange);

    /// <summary>
    /// Five drafts on a connection that takes five an hour, so the next change that would be made stops it; the first one's report then
    /// refuses dispatch's correction.
    /// </summary>
    private async Task<InterfaceConnection> AtTheLimitAsync(InterfaceAcceptancePosition corrections, Refusal refusal)
    {
        var connection = await DraftsOnWithLimitAsync(hourly: 5);
        await PositionAsync(connection, InterfaceAcceptanceKinds.ReportCorrection, corrections);
        for (var call = 1; call <= 5; call++)
            await SystemSendsAsync(connection, Call(call));
        var first = (await StoredCallAsync("26-0001")).Id;
        var report = (await StoredSuggestionsAsync()).Single(s => s.CallId == first).RecordId!.Value;

        As(Officer);
        switch (refusal)
        {
            case Refusal.InReview:
                await SubmitAsync(report);
                break;
            case Refusal.BeingEdited:
                await Send(new AcquireIncidentLockCommand(report));
                break;
            default:
                // It happened at 13:55, so it was not reported at 13:45.
                var shown = (await Send(new GetIncidentByIdQuery(report)))!;
                await Send(new SaveIncidentPageCommand(report, shown.Details, shown.LocationId, ExpectedVersion: shown.Version,
                    OccurredOn: new DateTime(2026, 12, 20, 19, 55, 0, DateTimeKind.Utc)));
                break;
        }
        return connection;
    }

    [Theory]
    [InlineData(Refusal.InReview, nameof(InterfaceNoDraftReason.ReportInReview))]
    [InlineData(Refusal.TimesOutOfOrder, nameof(InterfaceNoDraftReason.ValueNotValid))]
    public async Task A_correction_the_report_refuses_stops_nothing_at_the_limit_and_says_why(Refusal refusal, string reason)
    {
        var connection = await AtTheLimitAsync(InterfaceAcceptancePosition.On, refusal);

        await SystemSendsAsync(connection, Corrected);

        Assert.False((await StoredAsync(connection)).AcceptanceIsStopped);
        Assert.Equal(reason, (await CorrectionAsync()).Reason?.ToString());
        var decision = Assert.Single(await DecisionsAsync(), d => d.Kind == InterfaceAcceptanceKinds.ReportCorrection);
        Assert.Equal((InterfaceAcceptanceOutcomes.Left, reason), (decision.Outcome, decision.Reason));

        // One that would be made does stop it.
        await SystemSendsAsync(connection, Call(6));
        Assert.Equal(InterfaceAcceptanceStopReasons.TooMany, (await StoredAsync(connection)).AcceptanceStopReason);
    }

    [Fact]
    public async Task A_correction_of_a_report_being_edited_waits_for_the_editor_and_stops_nothing_at_the_limit()
    {
        var connection = await AtTheLimitAsync(InterfaceAcceptancePosition.On, Refusal.BeingEdited);

        await SystemSendsAsync(connection, Corrected);

        Assert.False((await StoredAsync(connection)).AcceptanceIsStopped);
        var waits = await CorrectionAsync();
        Assert.Equal((InterfaceSuggestionStatus.Waiting, null, true), (waits.Status, waits.Reason, waits.DraftDueUtc is not null));
        Assert.DoesNotContain(await DecisionsAsync(), d => d.Kind == InterfaceAcceptanceKinds.ReportCorrection);
    }

    [Theory]
    [InlineData(Refusal.InReview, nameof(InterfaceNoDraftReason.ReportInReview))]
    [InlineData(Refusal.BeingEdited, nameof(InterfaceNoDraftReason.ReportLocked))]
    [InlineData(Refusal.TimesOutOfOrder, nameof(InterfaceNoDraftReason.ValueNotValid))]
    public async Task On_trial_a_correction_the_report_refuses_is_left_for_the_reason_the_act_would_give(Refusal refusal, string reason)
    {
        var connection = await AtTheLimitAsync(InterfaceAcceptancePosition.Trial, refusal);

        await SystemSendsAsync(connection, Corrected);

        var decision = Assert.Single(await DecisionsAsync(), d => d.Kind == InterfaceAcceptanceKinds.ReportCorrection);
        Assert.Equal((InterfaceAcceptanceOutcomes.Left, reason, "Trial"), (decision.Outcome, decision.Reason, decision.Position));
        // The queue is told nothing of a trial.
        var waits = await CorrectionAsync();
        Assert.Equal((InterfaceSuggestionStatus.Waiting, null, null), (waits.Status, waits.Reason, waits.DraftDueUtc));
    }

    [Fact]
    public async Task What_a_stop_left_does_not_count_what_a_kind_on_trial_decided()
    {
        var connection = await DraftsOnWithLimitAsync(hourly: 5);
        await PositionAsync(connection, InterfaceAcceptanceKinds.ReportCorrection, InterfaceAcceptancePosition.Trial);
        for (var call = 1; call <= 6; call++)
            await SystemSendsAsync(connection, Call(call));
        AsAdmin();
        Assert.Equal(1, (await ShownAsync(connection)).Stop!.LeftWaiting);

        // Clean, and it waits for a person with or without the stop.
        await SystemSendsAsync(connection, Corrected);
        Assert.Single(await DecisionsAsync(), d => d is { Kind: InterfaceAcceptanceKinds.ReportCorrection, Outcome: InterfaceAcceptanceOutcomes.WouldAccept });

        AsAdmin();
        Assert.Equal(1, (await ShownAsync(connection)).Stop!.LeftWaiting);
    }
}
