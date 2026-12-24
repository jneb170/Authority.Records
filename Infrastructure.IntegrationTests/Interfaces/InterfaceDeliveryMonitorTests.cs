using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces.Connectors;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// How a connection's other system answers, and what the monitor and the alert say of it (roadmap 1G.0 PR 12b, D9, D27): one system that is not answering
/// is one problem however many records wait for it, and nobody who may not know of a court order learns that a named record waits or failed.
/// </summary>
public sealed class InterfaceDeliveryMonitorTests : InterfaceDeliveryHarness
{
    /// <summary>Holds everything an agency can give but one of the two permissions, so that the monitor does not tell them of court orders.</summary>
    private void ActWithout(params string[] permissions) => ActWith(Permissions.Agency.Except(permissions).ToHashSet());

    private void ActWithAll() => ActWith(new HashSet<string>(Permissions.Agency));

    private async Task<InterfaceDeliveryDto> StandsAsync(InterfaceConnection connection) =>
        Assert.Single((await Send(new GetInterfaceDeliveriesQuery())).Connections, c => c.ConnectionId == connection.Id);

    private async Task<InterfaceProblemDto?> AlertedAsync(InterfaceConnection connection) =>
        (await Send(new GetInterfaceAlertQuery())).Problems.SingleOrDefault(p => p.ConnectionId == connection.Id);

    private async Task<InterfaceConnectionHealth?> HealthAsync(InterfaceConnection connection)
    {
        await using var db = CreateDb();
        return await db.InterfaceConnectionHealth.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(h => h.ConnectionId == connection.Id);
    }

    private static LoopbackStep[] Times(int count, LoopbackAnswer answer) => Enumerable.Repeat(new LoopbackStep(answer), count).ToArray();

    [Fact]
    public async Task After_three_failures_in_a_row_all_records_wait_one_goes_out_per_wait_and_the_first_answer_lets_the_rest_go()
    {
        var connection = await SendingAsync(Told);
        for (var i = 0; i < 4; i++)
            await ArrestAsync($"AR-26-060{i}", last: $"Arrested{i}");
        Teller.Does = (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.NoAnswer, "No answer."));

        // One failure ends a pass, so three passes are three failures, each of another record.
        for (var pass = 0; pass < 3; pass++)
            await DeliverAsync(TimeSpan.FromSeconds(pass == 0 ? 31 : 1));
        Assert.Equal(3, Teller.Handed.Count);
        Assert.Equal(3, Teller.Handed.Select(h => h.RecordKey).Distinct().Count());
        var health = (await HealthAsync(connection))!;
        Assert.Equal((3, true, InterfaceFailureCause.NoAnswer), (health.FailuresInRow, health.HasProblem, health.Cause));

        // The fourth is ready and waits with the others.
        await DeliverAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(3, Teller.Handed.Count);

        // Once the wait is over one goes out, and it is the one tried least.
        await DeliverAsync(health.NextProbeUtc!.Value - Now);
        Assert.Equal(4, Teller.Handed.Count);
        Assert.Equal(4, Teller.Handed.Select(h => h.RecordKey).Distinct().Count());
        await DeliverAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(4, Teller.Handed.Count);

        Teller.Does = (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Delivered("TOLD"));
        await DeliverAsync((await HealthAsync(connection))!.NextProbeUtc!.Value - Now);
        health = (await HealthAsync(connection))!;
        Assert.Equal((0, false, Now), (health.FailuresInRow, health.HasProblem, health.AnsweredAgainUtc));
        // Those that were tried meanwhile do not wait on for themselves.
        await DeliverAsync(TimeSpan.FromSeconds(1));
        Assert.All(await LedgerAsync(), e => Assert.Equal(InterfaceLedgerOutcome.Sent, e.Outcome));
        Assert.Equal(4, (await LedgerAsync()).Count);
        Assert.Contains(Logs.Lines, l => l.StartsWith("[Warning]", StringComparison.Ordinal) && l.Contains("does not take what it is sent", StringComparison.Ordinal));
        Assert.Contains(Logs.Lines, l => l.Contains("answers again", StringComparison.Ordinal));
        AssertNoLogLineHoldsTheContent();
    }

    [Theory]
    [InlineData(LoopbackAnswer.RefuseCredential, InterfaceFailureCause.CredentialRefused, "The other system refused our credential")]
    [InlineData(LoopbackAnswer.SlowDown, InterfaceFailureCause.SlowDown, "The other system asked us to slow down")]
    public async Task One_refusal_of_us_holds_every_record_and_an_error_of_ours_or_a_refused_record_holds_none(
        LoopbackAnswer answer, InterfaceFailureCause cause, string label)
    {
        var connection = await SendingAsync();
        await ArrestAsync("AR-26-0610");
        await ArrestAsync("AR-26-0611", last: "Second");
        Loopback.Script(connection.Id, new LoopbackStep(answer));
        await DeliverAsync();
        await DeliverAsync(TimeSpan.FromSeconds(5));

        ActWithAll();
        Assert.Empty(ArrivedAt(connection));
        var stands = await StandsAsync(connection);
        Assert.Equal((cause, label, 1), (stands.Problem!.Cause, stands.Problem.Label, stands.Problem.FailuresInRow));
        Assert.Equal(2, stands.Waiting);

        await DeliverAsync(stands.Problem.NextTryUtc!.Value - Now);
        // It answers, and refuses the record: it is there.
        Loopback.Script(connection.Id, LoopbackStep.Refuse("Not one of our codes."), LoopbackStep.Refuse("Not one of our codes."), LoopbackStep.Refuse("Not one of our codes."));
        await DeliverAsync(TimeSpan.FromMinutes(5));
        Assert.Null((await StandsAsync(connection)).Problem);
        Assert.Equal((0, false), ((await HealthAsync(connection))!.FailuresInRow, (await HealthAsync(connection))!.HasProblem));
    }

    [Fact]
    public async Task An_error_on_our_side_says_nothing_of_the_other_system()
    {
        var connection = await SendingAsync(Told);
        for (var i = 0; i < 4; i++)
            await ArrestAsync($"AR-26-062{i}", last: $"Arrested{i}");
        Teller.Does = (_, _) => throw new InvalidOperationException("It broke.");
        for (var pass = 0; pass < 4; pass++)
            await DeliverAsync(TimeSpan.FromSeconds(pass == 0 ? 31 : 1));

        Assert.Equal(4, Teller.Handed.Count);
        Assert.Null(await HealthAsync(connection));
        Assert.Null((await StandsAsync(connection)).Problem);
    }

    [Fact]
    public async Task A_long_outage_does_not_use_up_the_tries_of_one_record_and_turning_the_connection_on_again_tries_at_once()
    {
        await SetSettingAsync(ConfigurationKeys.InterfaceSendTries, "3");
        var connection = await SendingAsync();
        var arrests = new List<Guid>();
        for (var i = 0; i < 4; i++)
            arrests.Add(await ArrestAsync($"AR-26-063{i}", last: $"Arrested{i}"));
        Loopback.Script(connection.Id, Times(8, LoopbackAnswer.ServerError));
        // The worker looks every few seconds until the third failure; from then on one goes out per wait.
        for (var i = 0; i < 8; i++)
            await DeliverAsync(i < 3 ? TimeSpan.FromSeconds(i == 0 ? 31 : 1) : TimeSpan.FromHours(2));
        foreach (var arrest in arrests)
        {
            var state = (await StateAsync(connection, arrest))!;
            Assert.Equal((2, InterfaceSendOutcome.None), (state.Tries, state.Outcome));
        }

        // A person mends it, pauses it and turns it on: not after the wait, now.
        await ChangeAsync(connection, c => c.Pause(UserA, Now));
        ActWithAll();
        var paused = await Send(new GetInterfaceConnectionQuery(connection.Id));
        await Send(new ActivateInterfaceConnectionCommand(connection.Id, paused!.Version));
        Assert.True((await HealthAsync(connection))!.NextProbeUtc <= Now);
        await DeliverAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(4, ArrivedAt(connection).Count);
    }

    [Fact]
    public async Task What_changes_now_goes_before_what_was_sent_again_in_bulk()
    {
        var connection = await SendingAsync(Told);
        var old = await ArrestAsync("AR-26-0640");
        await DeliverAsync();
        await ChangeStateAsync(connection, old, s => s.SendAgain(alsoWhatTheyHave: true, behindOthers: true, Now));
        Time.Advance(TimeSpan.FromSeconds(1));
        var now = await ArrestAsync("AR-26-0641", last: "Second");
        Teller.Handed.Clear();

        await DeliverAsync();
        Assert.Equal([$"Arrest:{now:N}", $"Arrest:{old:N}"], Teller.Handed.Select(h => h.RecordKey));
    }

    [Fact]
    public async Task A_system_that_is_not_answering_is_one_alert_after_the_agencys_minutes_and_none_once_it_answers()
    {
        await SetSettingAsync(ConfigurationKeys.InterfaceNoAnswerAlertMinutes, "15");
        var connection = await SendingAsync();
        await ArrestAsync("AR-26-0650");
        await ArrestAsync("AR-26-0651", last: "Second");
        Loopback.Script(connection.Id, Times(4, LoopbackAnswer.NoAnswer));
        await DeliverAsync();
        var since = Now;
        await DeliverAsync(TimeSpan.FromSeconds(1));
        await DeliverAsync(TimeSpan.FromMinutes(5));
        Assert.NotNull((await StandsAsync(connection)).Problem);
        Assert.Null(await AlertedAsync(connection));

        Time.Advance(since.AddMinutes(15) - Now);
        var problem = (await AlertedAsync(connection))!;
        // Its records are late because of it, which is not told a second time.
        Assert.Equal((InterfaceFailureCause.NoAnswer, 0, 0, since, since), (problem.SendProblem, problem.NotSent, problem.SendLate, problem.SinceUtc, problem.LatestUtc));

        await ChangeAsync(connection, c => c.Pause(UserA, Now));
        Assert.Null(await AlertedAsync(connection));
        await ChangeAsync(connection, c => c.Activate(new InterfaceActivation(false, InterfaceDestinationKind.Jail, false, false, false, UserA, DateOnly.FromDateTime(Now), Now)));

        // Nobody tries any more, though the time to came long ago: that is told beside it.
        Time.Advance(TimeSpan.FromHours(2));
        Assert.Equal((InterfaceFailureCause.NoAnswer, 2), ((await AlertedAsync(connection))!.SendProblem, (await AlertedAsync(connection))!.SendLate));

        // The last scripted failure, and then it answers.
        await DeliverAsync(TimeSpan.FromHours(3));
        await DeliverAsync(TimeSpan.FromHours(3));
        Assert.Null(await AlertedAsync(connection));
        await DeliverAsync(TimeSpan.FromHours(3));
        Assert.Equal(2, ArrivedAt(connection).Count);
    }

    /// <summary>
    /// The check after a restore holds all sending up (1.20, D29). The monitor says so at once; the alert once it has lasted the agency's minutes, for a check that
    /// ends well a moment after a start is no news, and only of connections that a live rule sends on.
    /// </summary>
    [Fact]
    public async Task While_the_check_after_a_restore_holds_all_sending_up_the_monitor_says_so_and_after_the_agencys_minutes_the_alert()
    {
        await SetSettingAsync(ConfigurationKeys.InterfaceNoAnswerAlertMinutes, "15");
        var connection = await SendingAsync();
        var lacking = await SendingAsync(RealJail);
        await ConnectionAsync(InterfaceConnectionStatus.Live, connectorKey: SendingJail); // no rule sends on it
        ActWithout(Permissions.CourtOrderCarryOut, Permissions.CourtOrderRead);
        Assert.Null((await Send(new GetInterfaceDeliveriesQuery())).AllHeldUpSinceUtc);

        Restored.SetFailed();
        await DeliverAsync();
        var since = Now;
        Assert.Equal(since, (await Send(new GetInterfaceDeliveriesQuery())).AllHeldUpSinceUtc);
        Assert.Null(await AlertedAsync(connection));

        // The worker looks again and finds the same: it is one hold, not a new one.
        await DeliverAsync(TimeSpan.FromMinutes(10));
        Assert.Null(await AlertedAsync(connection));
        await DeliverAsync(TimeSpan.FromMinutes(5));
        Assert.Equal(since, (await Send(new GetInterfaceDeliveriesQuery())).AllHeldUpSinceUtc);
        var problems = (await Send(new GetInterfaceAlertQuery())).Problems;
        Assert.Equivalent(new[] { connection.Id, lacking.Id }, problems.Select(p => p.ConnectionId), strict: true);
        Assert.All(problems, p => Assert.StartsWith("the check of the records after a restore", p.SendNeeds[0], StringComparison.Ordinal));
        var problem = problems.Single(p => p.ConnectionId == connection.Id);
        Assert.Equal((1, since, since, 0, 0), (problem.SendNeeds.Count, problem.SinceUtc, problem.LatestUtc, problem.SendLate, problem.NotSent));

        Restored.Set(NothingCameBack);
        await DeliverAsync();
        Assert.Null((await Send(new GetInterfaceDeliveriesQuery())).AllHeldUpSinceUtc);
        Assert.Null(await AlertedAsync(connection));
    }

    /// <summary>With nothing left to try nobody would see the system answer again: what the last try found is told for the agency's days, as a failure is, and not for good.</summary>
    [Fact]
    public async Task A_system_that_did_not_answer_is_told_of_for_the_agencys_days_after_the_last_try_while_a_rule_sends_there()
    {
        await SetSettingAsync(ConfigurationKeys.InterfaceNoAnswerAlertMinutes, "15");
        await SetSettingAsync(ConfigurationKeys.InterfaceSendTries, "3");
        await SetSettingAsync(ConfigurationKeys.InterfaceAlertDays, "2");
        var connection = await SendingAsync();
        await ArrestAsync("AR-26-0655");
        Loopback.Script(connection.Id, Times(3, LoopbackAnswer.NoAnswer));
        await DeliverAsync();
        var since = Now;
        await DeliverAsync(TimeSpan.FromMinutes(20));
        await DeliverAsync(TimeSpan.FromMinutes(20));

        // The one record used up its tries, so nothing goes out to see any more.
        ActWithAll();
        var stands = await StandsAsync(connection);
        Assert.Equal((InterfaceFailureCause.NoAnswer, since, 3, 0), (stands.Problem!.Cause, stands.Problem.SinceUtc, stands.Problem.FailuresInRow, stands.Waiting));
        Assert.Equal((InterfaceFailureCause.NoAnswer, 1), (Assert.Single(stands.Failures).Cause, stands.Failures[0].Records));
        var problem = (await AlertedAsync(connection))!;
        Assert.Equal((InterfaceFailureCause.NoAnswer, since), (problem.SendProblem, problem.SinceUtc));

        // With no rule nothing will ever go there.
        await using (var db = CreateDb())
            await db.InterfaceRules.IgnoreQueryFilters().ExecuteUpdateAsync(set => set.SetProperty(r => r.Status, InterfaceRuleStatus.TurnedOff));
        Assert.Null((await StandsAsync(connection)).Problem);
        Assert.Null((await AlertedAsync(connection))?.SendProblem);
        await using (var db = CreateDb())
            await db.InterfaceRules.IgnoreQueryFilters().ExecuteUpdateAsync(set => set.SetProperty(r => r.Status, InterfaceRuleStatus.Live));
        Assert.NotNull((await StandsAsync(connection)).Problem);

        Time.Advance(TimeSpan.FromDays(3));
        Assert.Null((await StandsAsync(connection)).Problem);
        Assert.Null(await AlertedAsync(connection));

        // The next record goes out to see, however long ago that was.
        await ArrestAsync("AR-26-0656", last: "Second");
        await DeliverAsync();
        Assert.Single(ArrivedAt(connection));
        Assert.False((await HealthAsync(connection))!.HasProblem);
    }

    /// <summary>
    /// The ruling of 23 December 2026, during an outage and a pause: one record goes out after each wait, and what is looked at then and held back leaves the queue. Who may not
    /// know of the order sees the same before and after, whether other records wait or not.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_record_that_an_order_holds_back_during_an_outage_or_before_a_pause_changes_nothing_that_who_may_not_know_of_it_is_told(bool anotherWaits)
    {
        await SetSettingAsync(ConfigurationKeys.InterfaceNoAnswerAlertMinutes, "1");
        var connection = await SendingAsync();
        await ArrestAsync("AR-26-0657");
        Loopback.Script(connection.Id, [new LoopbackStep(LoopbackAnswer.RefuseCredential), .. Times(20, LoopbackAnswer.RefuseCredential)]);
        await DeliverAsync();
        if (!anotherWaits)
            await using (var db = CreateDb())
                await db.InterfaceSendStates.IgnoreQueryFilters().ExecuteDeleteAsync();
        var held = await ArrestAsync("AR-26-0658", last: "Second");
        await LogOrderAsync(CourtOrderKinds.TexasExpunction, CourtOrders.Remove, held);
        // Long enough for the alert, and the time to try again went by only just now: the worker is there.
        Time.Advance(TimeSpan.FromSeconds(61));

        async Task<string> ToldAsync()
        {
            ActWithout(Permissions.CourtOrderCarryOut, Permissions.CourtOrderRead);
            return System.Text.Json.JsonSerializer.Serialize(new { Stands = await StandsAsync(connection), Alert = await AlertedAsync(connection) });
        }
        var before = await ToldAsync();
        Assert.Contains("CredentialRefused", System.Text.Json.JsonSerializer.Serialize((await StandsAsync(connection)).Problem!.Cause.ToString()));
        ActWithAll();
        var waited = (await StandsAsync(connection)).Waiting;
        await DeliverAsync(TimeSpan.FromHours(2));
        Assert.Equal(InterfaceSendOutcome.Withheld, (await StateAsync(connection, held))!.Outcome);
        Assert.Equal(before, await ToldAsync());
        ActWithAll();
        Assert.Equal(waited - 1, (await StandsAsync(connection)).Waiting);

        await ChangeAsync(connection, c => c.Pause(UserA, Now));
        ActWithout(Permissions.CourtOrderRead);
        Assert.Null((await StandsAsync(connection)).Waiting);
    }

    [Fact]
    public async Task Records_that_failed_are_counted_by_cause_and_alerted_for_the_agencys_days()
    {
        await SetSettingAsync(ConfigurationKeys.InterfaceAlertDays, "2");
        var connection = await SendingAsync();
        await ArrestAsync("AR-26-0660");
        await ArrestAsync("AR-26-0661", last: "Second");
        await ArrestAsync("AR-26-0662", last: "Third");
        Loopback.Script(connection.Id, LoopbackStep.Refuse("Not one of our codes."), LoopbackStep.Refuse("It wants a booking agency."), LoopbackStep.Refuse("Not one of our codes."));
        await DeliverAsync();
        var failed = Now;

        var stands = await StandsAsync(connection);
        Assert.Equal([("It wants a booking agency.", 1), ("Not one of our codes.", 2)], stands.Failures.Select(f => (f.Reason!, f.Records)).Order());
        Assert.All(stands.Failures, f => Assert.Equal((InterfaceFailureCause.RecordRefused, "The other system refused the record", failed, failed), (f.Cause, f.Label, f.FirstUtc, f.LastUtc)));
        Assert.Null(stands.SendAgainRefusal);

        Time.Advance(TimeSpan.FromDays(1));
        var problem = (await AlertedAsync(connection))!;
        Assert.Equal((null, 3, 0, failed), (problem.SendProblem, problem.NotSent, problem.SendLate, problem.SinceUtc));
        Time.Advance(TimeSpan.FromDays(2));
        Assert.Null(await AlertedAsync(connection));
        Assert.Equal(3, (await StandsAsync(connection)).Failures.Sum(f => f.Records));
    }

    [Fact]
    public async Task Records_that_nobody_sends_are_late_but_not_those_of_a_paused_connection_or_one_just_turned_on()
    {
        await SetSettingAsync(ConfigurationKeys.InterfaceNoAnswerAlertMinutes, "15");
        var connection = await SendingAsync();
        await ArrestAsync("AR-26-0670");
        Time.Advance(TimeSpan.FromMinutes(14));
        Assert.Equal(0, (await StandsAsync(connection)).Late);
        Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, (await StandsAsync(connection)).Late);
        Assert.Equal(1, (await AlertedAsync(connection))!.SendLate);

        await ChangeAsync(connection, c => c.Pause(UserA, Now));
        ActWithAll();
        Assert.Equal(0, (await StandsAsync(connection)).Late);
        Time.Advance(TimeSpan.FromHours(2));
        Assert.Equal((0, 1), ((await StandsAsync(connection)).Late, (await StandsAsync(connection)).Waiting));
        await ChangeAsync(connection, c => c.Activate(new InterfaceActivation(false, InterfaceDestinationKind.Jail, false, false, false, UserA, DateOnly.FromDateTime(Now), Now)));
        Time.Advance(TimeSpan.FromMinutes(14));
        Assert.Equal((0, 1), ((await StandsAsync(connection)).Late, (await StandsAsync(connection)).Waiting));
        Assert.Null(await AlertedAsync(connection));
    }

    /// <summary>
    /// rulings/1G.0.md, 23 December 2026: to who does not both carry orders out and read the register, that nothing waits would say that an arrest missing from the
    /// ledger was held back. They are told that the monitor is incomplete, whether or not there is an order.
    /// </summary>
    [Fact]
    public async Task Who_may_not_know_of_an_order_is_not_told_how_many_wait()
    {
        var connection = await SendingAsync();
        await ArrestAsync("AR-26-0680");
        ActWithAll();
        var told = await Send(new GetInterfaceDeliveriesQuery());
        Assert.Equal((false, true, 1), (told.CourtOrdersLeftOut, told.MayListRecords, Assert.Single(told.Connections).Waiting));

        foreach (var without in new string[][] { [Permissions.CourtOrderCarryOut], [Permissions.CourtOrderRead], [Permissions.CourtOrderCarryOut, Permissions.CourtOrderRead] })
        {
            ActWithout(without);
            told = await Send(new GetInterfaceDeliveriesQuery());
            Assert.Equal((true, false, null), (told.CourtOrdersLeftOut, told.MayListRecords, Assert.Single(told.Connections).Waiting));
            foreach (var view in Enum.GetValues<InterfaceDeliveryView>())
                await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetInterfaceDeliveryRecordsPageQuery(connection.Id, view)));
        }

        await ChangeAsync(connection, c => c.Pause(UserA, Now));
        var paused = await StandsAsync(connection);
        Assert.Equal((null, "The connection is paused. Turn it on first."), (paused.Waiting, paused.SendAgainRefusal));
        ActWithAll();
        Assert.Equal(1, (await StandsAsync(connection)).Waiting);
    }

    [Fact]
    public async Task The_list_of_records_shows_only_what_the_reader_may_see_and_its_audit_row_names_none()
    {
        var connection = await SendingAsync();
        var refused = await ArrestAsync("AR-26-0690");
        var restricted = await ArrestAsync("AR-26-0691", last: "Second");
        Loopback.Script(connection.Id, LoopbackStep.Refuse("Not one of our codes."), LoopbackStep.Refuse("Not one of our codes."));
        await DeliverAsync();
        var waiting = await ArrestAsync("AR-26-0692", last: "Third");
        await SetMarksAsync(restricted, RecordRestrictions.Internal);

        // One who took no part in it.
        ActAs(UserB, AgencyA);
        ActWithout(Permissions.RestrictedInternal);
        var failure = Assert.Single((await StandsAsync(connection)).Failures);
        Assert.Equal(2, failure.Records);
        var page = await Send(new GetInterfaceDeliveryRecordsPageQuery(connection.Id, Cause: failure.Cause, ReasonKey: failure.ReasonKey));
        var item = Assert.Single(page.Items);
        Assert.Equal((refused, "AR-26-0690", Booking.Name, "Not one of our codes.", InterfaceFailureCause.RecordRefused, 1),
            (item.RecordId, item.RecordNumber, item.MessageType, item.Reason, item.Cause, page.TotalCount));
        Assert.Equal((InterfaceKindLabels.Of(InterfaceFailureCause.RecordRefused), false), (item.CauseLabel, item.RecordVoided));
        var due = Assert.Single((await Send(new GetInterfaceDeliveryRecordsPageQuery(connection.Id, InterfaceDeliveryView.Waiting))).Items);
        Assert.Equal((waiting, 0, null), (due.RecordId, due.Tries, due.Cause));
        Assert.Empty((await Send(new GetInterfaceDeliveryRecordsPageQuery(connection.Id, ReasonKey: "0000"))).Items);

        // The rows of the three reads: neither which records nor how many, nor that there were none.
        var rows = await AuditRowsAsync(nameof(GetInterfaceDeliveryRecordsPageQuery));
        Assert.Equal(3, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.Equal((AuditOutcomes.Succeeded, (int?)null, Guid.Empty), (r.Outcome, r.SubjectCount, r.AggregateId));
            Assert.DoesNotContain("result", r.Message, StringComparison.Ordinal);
        });
    }

    /// <summary>
    /// Roadmap 1.20 (3.3 D25): what waits, is late, failed or was sent last is counted without a sealed arrest for whoever is no custodian of records, as the
    /// list of the records leaves it out; the alert, one for everybody, counts it for nobody; and what is sent again is what was counted.
    /// </summary>
    [Fact]
    public async Task A_sealed_arrest_is_in_no_number_of_the_monitor_but_the_custodians()
    {
        await SetSettingAsync(ConfigurationKeys.InterfaceNoAnswerAlertMinutes, "15");
        var connection = await SendingAsync();
        await ArrestAsync("AR-26-0695");
        var sealedAndFailed = await ArrestAsync("AR-26-0696", last: "Second");
        Loopback.Script(connection.Id, LoopbackStep.Refuse("Not one of our codes."), LoopbackStep.Refuse("Not one of our codes."));
        await DeliverAsync();
        var sealedAndWaiting = await ArrestAsync("AR-26-0697", last: "Third");
        Time.Advance(TimeSpan.FromMinutes(16));

        async Task<(int? Waiting, int Late, int Failed)> ToldAsync()
        {
            var stands = await StandsAsync(connection);
            return (stands.Waiting, stands.Late, stands.Failures.Sum(f => f.Records));
        }
        async Task<(int NotSent, int Late)> AlertAsync() => await AlertedAsync(connection) is { } alert ? (alert.NotSent, alert.SendLate) : (0, 0);
        ActAs(UserB, AgencyA);
        ActWithout(Permissions.RestrictedSealed);
        Assert.Equal((1, 1, 2), await ToldAsync());
        Assert.Equal((2, 1), await AlertAsync());

        await SealAsync(RestrictableRecordTypes.Arrest, sealedAndFailed);
        await SealAsync(RestrictableRecordTypes.Arrest, sealedAndWaiting);
        Assert.Equal((0, 0, 1), await ToldAsync());
        Assert.Equal((1, 0), await AlertAsync());
        var failure = Assert.Single((await StandsAsync(connection)).Failures);
        Assert.Equal(1, (await Send(new GetInterfaceDeliveryRecordsPageQuery(connection.Id, Cause: failure.Cause, ReasonKey: failure.ReasonKey))).TotalCount);

        ActAs(UserB, AgencyA);
        ActWith(Permissions.All.ToHashSet());
        Assert.Equal(2, (await ToldAsync()).Failed);
        Assert.Equal((1, 0), await AlertAsync());

        ActWithout(Permissions.RestrictedSealed);
        var again = await Send(new SendInterfaceFailuresAgainCommand(connection.Id, failure.Cause, failure.ReasonKey));
        Assert.Equal((1, 0), (again.Records, again.Left));
        Assert.Equal((1, 0, 0), await ToldAsync());
    }

    [Fact]
    public async Task A_connection_that_sends_nothing_by_rule_is_not_in_the_monitor_and_another_agencys_never_is()
    {
        var ours = await ConnectionAsync(InterfaceConnectionStatus.Live, connectorKey: SendingJail);
        var theirs = await ConnectionAsync(InterfaceConnectionStatus.Live, AgencyB, connectorKey: SendingJail);
        ActWithAll();
        Assert.Empty((await Send(new GetInterfaceDeliveriesQuery())).Connections);
        Assert.Empty((await Send(new GetInterfaceDeliveriesQuery(ours.Id))).Connections);
        Assert.Empty((await Send(new GetInterfaceDeliveriesQuery(theirs.Id))).Connections);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetInterfaceDeliveryRecordsPageQuery(theirs.Id)));
    }
}
