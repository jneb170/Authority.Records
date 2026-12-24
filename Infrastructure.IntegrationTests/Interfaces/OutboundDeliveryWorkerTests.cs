using Authority.Records.Testing;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Application.Restrictions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using MediatR;
using Shared.Infrastructure.Interfaces;
using Shared.Infrastructure.Interfaces.Connectors;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// The delivery worker (roadmap 1G.0 PR 12b, D21, D22, D23, D27): an arrest goes to a jail by the agency's rule, without anyone
/// approving it, once it is quiet; again when what it says changed; and never when the release decision holds it back.
/// </summary>
public sealed class OutboundDeliveryWorkerTests : InterfaceDeliveryHarness
{
    private const InterfaceLedgerOutcome Sent = InterfaceLedgerOutcome.Sent, Withheld = InterfaceLedgerOutcome.Withheld,
        NotConfirmed = InterfaceLedgerOutcome.NotConfirmed, Refused = InterfaceLedgerOutcome.Refused;

    [Fact]
    public async Task An_arrest_is_sent_once_it_is_quiet_with_a_line_in_the_ledger_and_an_audit_row_and_nothing_of_it_in_a_log()
    {
        var connection = await SendingAsync();
        var arrest = await ArrestAsync("AR-26-0301");

        Assert.Equal(0, await DeliverAsync(TimeSpan.FromSeconds(20)));
        Assert.Empty(ArrivedAt(connection));
        Assert.Equal(1, await DeliverAsync(TimeSpan.FromSeconds(11)));

        var receipt = Assert.Single(Loopback.Received(connection.Id));
        Assert.Contains(Last, Assert.Single(ArrivedAt(connection)));
        Assert.Equal((Booking.Key, $"Arrest:{arrest:N}", 1L), (receipt.MessageType, receipt.RecordKey, receipt.Sequence));
        var line = Assert.Single(await LedgerAsync());
        Assert.Equal((Sent, arrest, receipt.MessageId, "TX-1"), (line.Outcome, line.RecordId, line.MessageId, line.ReleaseTable));
        Assert.Single(line.People);
        var state = (await StateAsync(connection, arrest))!;
        Assert.Equal((InterfaceSendOutcome.Sent, receipt.MessageId, $"LOOP-{receipt.MessageId:N}"), (state.Outcome, state.SentMessageId, state.SentReference));
        Assert.Null(state.DueSinceUtc);

        var audited = Assert.Single(await AuditRowsAsync(InterfaceLedger.SentAction));
        Assert.Equal((AuditSources.Interface, AuditCategories.Of(AuditKind.Export), AuditOutcomes.Succeeded, AgencyA),
            (audited.Source, audited.Category, audited.Outcome, audited.AgencyId));
        Assert.Contains("Test bench", audited.Message);
        Assert.Contains(receipt.MessageId.ToString(), audited.Payload);
        Assert.Empty(await AuditRowsAsync(IRestrictedRecordAccessLog.Opened));
        foreach (var text in Logs.Lines.Append(audited.Message).Append(audited.Payload))
        {
            AssertHoldsNothingOfTheContent(text);
            Assert.DoesNotContain("AR-26-0301", text);
        }

        Assert.Equal(0, await DeliverAsync(TimeSpan.FromHours(1)));
        Assert.Single(ArrivedAt(connection));
    }

    [Fact]
    public async Task Ten_quick_edits_are_one_message_and_a_later_correction_follows_it()
    {
        var connection = await SendingAsync();
        var arrest = await ArrestAsync("AR-26-0302");
        for (var counts = 3; counts < 13; counts++)
        {
            await CorrectAsync(arrest, counts);
            Assert.Equal(0, await DeliverAsync(TimeSpan.FromSeconds(10)));
        }

        await DeliverAsync();
        Assert.Contains("\"counts\":12", Assert.Single(ArrivedAt(connection)).Replace(" ", ""));

        await CorrectAsync(arrest, 1);
        await DeliverAsync();
        Assert.Equal([1L, 2L], Loopback.Received(connection.Id).Select(r => r.Sequence));
        Assert.Contains("\"counts\":1,", ArrivedAt(connection)[1].Replace(" ", "").Replace("}", ","));
        Assert.Equal([Sent, Sent], (await LedgerAsync()).Select(e => e.Outcome));
    }

    [Fact]
    public async Task A_record_that_keeps_changing_is_sent_after_five_minutes_all_the_same()
    {
        var connection = await SendingAsync();
        var arrest = await ArrestAsync("AR-26-0303");
        for (var i = 0; i < 15; i++)
        {
            Assert.Equal(0, await DeliverAsync(TimeSpan.FromSeconds(19)));
            await SayItChangedAsync(arrest);
        }

        Assert.Equal(1, await DeliverAsync(TimeSpan.FromSeconds(16)));
        Assert.Single(ArrivedAt(connection));
    }

    [Fact]
    public async Task A_replayed_event_or_a_change_the_message_does_not_tell_of_sends_nothing()
    {
        var connection = await SendingAsync();
        var arrest = await ArrestAsync("AR-26-0304");
        await DeliverAsync();
        await SayItChangedAsync(arrest);

        Assert.Equal(1, await DeliverAsync());

        Assert.Single(ArrivedAt(connection));
        Assert.Single(await LedgerAsync());
        Assert.Single(await AuditRowsAsync(InterfaceLedger.SentAction));
        Assert.Equal(InterfaceSendOutcome.NoChange, (await StateAsync(connection, arrest))!.Outcome);
    }

    [Fact]
    public async Task What_the_law_holds_back_is_never_sent_and_has_one_line_however_often_it_changes()
    {
        var connection = await SendingAsync();
        var child = await ArrestAsync("AR-26-0305", new DateTime(2011, 6, 1), last: "Child");
        await DeliverAsync();
        await CorrectAsync(child, 3);
        await DeliverAsync();

        Assert.Empty(ArrivedAt(connection));
        var line = Assert.Single(await LedgerAsync());
        Assert.Equal((Withheld, false), (line.Outcome, line.SentBefore));
        Assert.Equal([InterfaceWithheldReason.AboutAChild], line.Reasons);
        Assert.Empty(await AuditRowsAsync(InterfaceLedger.SentAction));
        Assert.Equal(InterfaceSendOutcome.Withheld, (await StateAsync(connection, child))!.Outcome);
    }

    [Fact]
    public async Task An_arrest_the_message_is_not_for_writes_nothing_until_the_person_is_taken_to_the_jail()
    {
        var connection = await SendingAsync();
        var arrest = await ArrestAsync("AR-26-0306", answer: ArrestCustodyAnswers.CitedAndReleased);
        await DeliverAsync();
        Assert.Empty(ArrivedAt(connection));
        Assert.Empty(await LedgerAsync());
        Assert.Equal(InterfaceSendOutcome.NotMatched, (await StateAsync(connection, arrest))!.Outcome);

        await Send(new SaveArrestCustodyCommand(arrest, await CustodyVersionAsync(), ArrestCustodyAnswers.Jail, await JailAsync()));
        await DeliverAsync();
        Assert.Single(ArrivedAt(connection));

        async Task<Guid?> CustodyVersionAsync()
        {
            await using var db = CreateDb();
            return await db.ArrestCustodies.Where(c => c.ArrestId == arrest).Select(c => (Guid?)c.CustodyVersion).SingleAsync();
        }
    }

    [Fact]
    public async Task A_rule_for_one_jail_and_for_approved_arrests_sends_only_those()
    {
        var jail = await JailAsync();
        var connection = await SendingAsync(trigger: ArrestForBookingTrigger.Approved, facility: jail);
        var elsewhere = await ArrestAsync("AR-26-0307", facility: await JailAsync("Another County Jail"), last: "Elsewhere");
        var arrest = await ArrestAsync("AR-26-0308");
        await SetReviewAsync(ReviewStatuses.Pending);
        await DeliverAsync();
        Assert.Empty(ArrivedAt(connection));

        await SetReviewAsync(ReviewStatuses.Approved);
        using (var scope = Provider.CreateScope())
            foreach (var id in new[] { arrest, elsewhere })
                await scope.ServiceProvider.GetRequiredService<IPublisher>().Publish(
                    new ArrestReviewApprovedDomainEvent(id, Guid.NewGuid(), UserA, UserB, false, false));
        await DeliverAsync();

        Assert.Equal($"Arrest:{arrest:N}", Assert.Single(Loopback.Received(connection.Id)).RecordKey);

        async Task SetReviewAsync(string status)
        {
            await using var db = CreateDb();
            await db.Arrests.ExecuteUpdateAsync(set => set.SetProperty(a => a.ReviewStatus, status));
        }
    }

    [Fact]
    public async Task What_the_agency_holds_back_is_in_neither_the_message_nor_the_ledgers_fields()
    {
        var connection = await SendingAsync(heldBack: ArrestForBookingMessage.LicenseNumber);
        await ArrestAsync("AR-26-0309");
        await DeliverAsync();

        Assert.DoesNotContain(License, Assert.Single(ArrivedAt(connection)));
        var line = Assert.Single(await LedgerAsync());
        Assert.DoesNotContain(ArrestForBookingMessage.LicenseNumber, line.Fields);
        Assert.Contains(ArrestForBookingMessage.LastName, line.Fields);
    }

    [Theory]
    [InlineData(InterfaceConnectionStatus.Setup)]
    [InlineData(InterfaceConnectionStatus.Test)]
    [InlineData(InterfaceConnectionStatus.Retired)]
    public async Task A_connection_that_is_not_live_is_owed_nothing(InterfaceConnectionStatus status)
    {
        var connection = await ConnectionAsync(status, connectorKey: SendingJail);
        await RuleAsync(connection);
        var arrest = await ArrestAsync("AR-26-0310");

        Assert.Equal(0, await DeliverAsync());
        Assert.Null(await StateAsync(connection, arrest));
        Assert.Empty(await LedgerAsync());
    }

    [Fact]
    public async Task What_changes_while_a_connection_is_paused_waits_and_goes_when_it_is_live_again()
    {
        var connection = await SendingAsync();
        await ChangeAsync(connection, c => c.Pause(UserA, Now));
        await ArrestAsync("AR-26-0311");
        Assert.Equal(0, await DeliverAsync());
        Assert.Empty(ArrivedAt(connection));

        await ChangeAsync(connection, c => c.Activate(new InterfaceActivation(false, InterfaceDestinationKind.Jail, false, false, false, UserA,
            DateOnly.FromDateTime(Now), Now)));
        Assert.Equal(1, await DeliverAsync());
        Assert.Single(ArrivedAt(connection));
    }

    [Fact]
    public async Task Nothing_is_sent_while_the_host_the_agency_or_its_state_does_not_allow_it_and_what_is_due_waits()
    {
        var real = await SendingAsync(RealJail);
        var otherState = await SendingAsync(OtherStatesJail);
        var arrest = await ArrestAsync("AR-26-0312");

        Assert.Equal(0, await DeliverAsync());
        Host.LiveTraffic = true;
        SwitchInterfaces(on: false);
        Assert.Equal(0, await DeliverAsync());
        SwitchInterfaces(on: true);
        SetAgencyActive(false);
        Assert.Equal(0, await DeliverAsync());
        Assert.Empty(ArrivedAt(real));
        Assert.Empty(await LedgerAsync());

        SetAgencyActive(true);
        Assert.Equal(1, await DeliverAsync());
        Assert.Single(ArrivedAt(real));
        Assert.Empty(ArrivedAt(otherState));
        Assert.NotNull((await StateAsync(otherState, arrest))!.DueSinceUtc);
    }

    [Fact]
    public async Task A_rule_turned_off_sends_nothing_more_of_what_waits()
    {
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live, connectorKey: SendingJail);
        var rule = await RuleAsync(connection);
        var arrest = await ArrestAsync("AR-26-0313");
        await using (var db = CreateDb())
        {
            (await db.InterfaceRules.SingleAsync(r => r.Id == rule.Id)).TurnOff(UserA, Now);
            await db.SaveChangesAsync();
        }

        Assert.Equal(1, await DeliverAsync());
        Assert.Empty(ArrivedAt(connection));
        Assert.Equal(InterfaceSendOutcome.NotMatched, (await StateAsync(connection, arrest))!.Outcome);
        await CorrectAsync(arrest, 5);
        Assert.Null((await StateAsync(connection, arrest))!.DueSinceUtc);
    }

    [Fact]
    public async Task Another_agencys_rule_is_not_for_this_agencys_arrests()
    {
        var theirs = await ConnectionAsync(InterfaceConnectionStatus.Live, AgencyB, SendingJail);
        await RuleAsync(theirs);
        var arrest = await ArrestAsync("AR-26-0314");

        Assert.Equal(0, await DeliverAsync());
        Assert.Null(await StateAsync(theirs, arrest));
        Assert.Empty(ArrivedAt(theirs));
    }

    [Fact]
    public async Task What_was_sent_and_is_marked_sensitive_is_listed_once_and_goes_on_when_the_mark_is_lifted()
    {
        ActWith(new HashSet<string>(Permissions.Agency));
        var connection = await SendingAsync();
        var sent = await ArrestAsync("AR-26-0315");
        await DeliverAsync();
        var notYet = await ArrestAsync("AR-26-0316", last: "Notyet");
        foreach (var arrest in new[] { sent, notYet })
            await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, arrest, RestrictionCategories.Sensitive, "An officer's relative."));
        await DeliverAsync();

        Assert.Single(ArrivedAt(connection));
        var lines = (await LedgerAsync()).Where(e => e.Outcome == Withheld).ToDictionary(e => e.RecordId);
        Assert.All(lines.Values, l => Assert.Equal([InterfaceWithheldReason.RestrictedByAgency], l.Reasons));
        Assert.True(lines[sent].SentBefore);
        Assert.False(lines[notYet].SentBefore);
        var listed = await Send(new GetInterfaceLedgerPageQuery(SentBefore: true));
        Assert.Equal((sent, true), (Assert.Single(listed.Items).RecordId!.Value, listed.Items[0].SentBefore));

        foreach (var arrest in new[] { sent, notYet })
            await Send(new LiftRecordRestrictionCommand(RestrictableRecordTypes.Arrest, arrest, RestrictionCategories.Sensitive, "No longer."));
        await DeliverAsync();
        // The jail has the first as it was, and is sent the second for the first time.
        Assert.Equal([$"Arrest:{sent:N}", $"Arrest:{notYet:N}"], Loopback.Received(connection.Id).Select(r => r.RecordKey));
        Assert.Equal(InterfaceSendOutcome.NoChange, (await StateAsync(connection, sent))!.Outcome);
    }

    [Fact]
    public async Task An_arrest_deleted_after_it_was_sent_is_listed_as_sent_before()
    {
        var connection = await SendingAsync();
        var arrest = await ArrestAsync("AR-26-0317");
        await DeliverAsync();
        await Send(new SoftDeleteArrestCommand(arrest));
        await DeliverAsync();

        var line = Assert.Single(await LedgerAsync(), e => e.Outcome == Withheld);
        Assert.True(line.SentBefore);
        Assert.Contains(InterfaceWithheldReason.Deleted, line.Reasons);
        Assert.Single(ArrivedAt(connection));
    }

    [Fact]
    public async Task A_system_that_fails_is_tried_again_with_growing_waits_and_the_same_message_once()
    {
        var connection = await SendingAsync();
        var arrest = await ArrestAsync("AR-26-0318");
        Loopback.Script(connection.Id, new LoopbackStep(LoopbackAnswer.ServerError), LoopbackStep.Slowly(TimeSpan.FromMinutes(1)));

        await DeliverAsync();
        var state = (await StateAsync(connection, arrest))!;
        Assert.Equal((1, InterfaceFailureCause.ServerError), (state.Tries, state.LastCause));
        Assert.Equal(NotConfirmed, Assert.Single(await LedgerAsync()).Outcome);
        Assert.Equal(0, await DeliverAsync(TimeSpan.FromSeconds(29)));
        Assert.Equal(1, (await StateAsync(connection, arrest))!.Tries);

        // It arrives this time, and the answer comes too late.
        await DeliverAsync(TimeSpan.FromSeconds(8));
        state = (await StateAsync(connection, arrest))!;
        Assert.Equal((2, InterfaceFailureCause.TimedOut), (state.Tries, state.LastCause));
        Assert.InRange(state.NextTryUtc!.Value, Now.AddSeconds(60), Now.AddSeconds(72));

        await DeliverAsync(TimeSpan.FromSeconds(73));
        var receipt = Assert.Single(Loopback.Received(connection.Id));
        var line = Assert.Single(await LedgerAsync());
        Assert.Equal((Sent, receipt.MessageId), (line.Outcome, line.MessageId));
        Assert.Single(await AuditRowsAsync(InterfaceLedger.SentAction));
        Assert.Equal((0, InterfaceFailureCause.None), ((await StateAsync(connection, arrest))!.Tries, (await StateAsync(connection, arrest))!.LastCause));
    }

    [Fact]
    public async Task The_other_records_of_a_system_that_fails_wait_for_the_next_pass()
    {
        var failing = await SendingAsync();
        var working = await SendingAsync();
        await ArrestAsync("AR-26-0319");
        await ArrestAsync("AR-26-0320", last: "Second");
        Loopback.Script(failing.Id, new LoopbackStep(LoopbackAnswer.NoAnswer));

        await DeliverAsync();
        Assert.Empty(ArrivedAt(failing));
        Assert.Equal(2, ArrivedAt(working).Count);
        await DeliverAsync(TimeSpan.FromSeconds(5));
        Assert.Single(ArrivedAt(failing));
        await DeliverAsync(TimeSpan.FromSeconds(40));
        Assert.Equal(2, ArrivedAt(failing).Count);
    }

    [Fact]
    public async Task A_record_whose_tries_ran_out_waits_until_it_changes()
    {
        await SetSettingAsync(ConfigurationKeys.InterfaceSendTries, "3");
        var connection = await SendingAsync();
        var arrest = await ArrestAsync("AR-26-0321");
        Loopback.Script(connection.Id, Enumerable.Repeat(new LoopbackStep(LoopbackAnswer.RefuseCredential), 3).ToArray());
        for (var i = 0; i < 5; i++)
            await DeliverAsync(TimeSpan.FromHours(2));
        Assert.Empty(ArrivedAt(connection));
        Assert.Equal((InterfaceSendOutcome.Failed, 3), ((await StateAsync(connection, arrest))!.Outcome, (await StateAsync(connection, arrest))!.Tries));

        await CorrectAsync(arrest, 4);
        await DeliverAsync();
        Assert.Single(ArrivedAt(connection));
        // The first message was never answered, so the ledger goes on saying that it may have arrived.
        Assert.Equal([NotConfirmed, Sent], (await LedgerAsync()).Select(e => e.Outcome));
    }

    [Fact]
    public async Task A_record_the_other_system_refused_is_not_sent_again_until_it_says_something_else()
    {
        var connection = await SendingAsync();
        var arrest = await ArrestAsync("AR-26-0322");
        Loopback.Script(connection.Id, LoopbackStep.Refuse("It wants a booking agency."));
        await DeliverAsync();
        await SayItChangedAsync(arrest);
        await DeliverAsync();

        Assert.Empty(ArrivedAt(connection));
        Assert.Equal(Refused, Assert.Single(await LedgerAsync()).Outcome);
        var state = (await StateAsync(connection, arrest))!;
        Assert.Equal((InterfaceSendOutcome.Failed, "It wants a booking agency."), (state.Outcome, state.LastReason));

        await CorrectAsync(arrest, 4);
        await DeliverAsync();
        Assert.Equal([Refused, Sent], (await LedgerAsync()).Select(e => e.Outcome));
    }

    [Fact]
    public async Task A_connector_that_breaks_or_never_ends_is_our_error_or_a_time_out_and_quotes_nothing()
    {
        var connection = await SendingAsync(Told);
        var arrest = await ArrestAsync("AR-26-0323");
        Teller.Does = (_, _) => throw new InvalidOperationException($"It choked on {Secret}");
        await DeliverAsync();
        var state = (await StateAsync(connection, arrest))!;
        Assert.Equal((InterfaceFailureCause.OurError, OutboundDeliveryWorker.OurErrorReason), (state.LastCause, state.LastReason));
        AssertNoLogLineHoldsTheContent();

        // It does not heed its token either.
        Teller.Does = (_, _) => new TaskCompletionSource<InterfaceDeliveryOutcome>().Task;
        await DeliverAsync(TimeSpan.FromMinutes(1), new OutboundDeliveryWorkerOptions
        {
            ConnectionsAtOnce = 1, RecordsAtOnce = 1, SendTimeout = TimeSpan.FromMilliseconds(50),
        });
        Assert.Equal((InterfaceFailureCause.TimedOut, 2), ((await StateAsync(connection, arrest))!.LastCause, (await StateAsync(connection, arrest))!.Tries));
        Assert.Single(Teller.Handed.Select(h => h.MessageId).Distinct());
    }

    [Fact]
    public async Task A_server_that_stopped_between_handing_over_and_the_answer_sends_the_same_message_again()
    {
        var connection = await SendingAsync(Told);
        var arrest = await ArrestAsync("AR-26-0324");
        // The answer never reached the database: the state is as the save before the hand-over left it.
        Teller.Does = async (_, _) =>
        {
            await using var db = CreateDb();
            await db.InterfaceSendStates.IgnoreQueryFilters().ExecuteUpdateAsync(set => set.SetProperty(s => s.TryId, Guid.NewGuid()));
            throw new InvalidOperationException("The server stops here.");
        };
        await DeliverAsync();
        Assert.Equal(NotConfirmed, Assert.Single(await LedgerAsync()).Outcome);
        Assert.NotNull((await StateAsync(connection, arrest))!.TryId);

        Teller.Does = (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Delivered(null, alreadyHad: true));
        Assert.Equal(0, await DeliverAsync(TimeSpan.FromMinutes(4)));
        Assert.Equal(1, await DeliverAsync(TimeSpan.FromMinutes(2)));

        Assert.Equal(2, Teller.Handed.Count);
        Assert.Single(Teller.Handed.Select(h => h.MessageId).Distinct());
        Assert.Equal(Sent, Assert.Single(await LedgerAsync()).Outcome);
        Assert.Single(await AuditRowsAsync(InterfaceLedger.SentAction));
    }

    [Fact]
    public async Task A_change_made_while_a_message_is_under_way_is_sent_after_it()
    {
        var connection = await SendingAsync(Told);
        var arrest = await ArrestAsync("AR-26-0325");
        Teller.Does = async (_, _) =>
        {
            Teller.Does = (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Delivered(null));
            await ElsewhereAsync(() => CorrectAsync(arrest, 9));
            return InterfaceDeliveryOutcome.Delivered(null);
        };
        await DeliverAsync();
        Assert.Equal((InterfaceSendOutcome.Sent, true), ((await StateAsync(connection, arrest))!.Outcome, (await StateAsync(connection, arrest))!.DueSinceUtc is not null));

        await DeliverAsync();
        Assert.Equal([1L, 2L], Teller.Handed.Select(h => h.Sequence));
        Assert.Equal([Sent, Sent], (await LedgerAsync()).Select(e => e.Outcome));
    }

    [Fact]
    public async Task A_record_an_order_removed_while_its_message_was_under_way_leaves_no_row_behind()
    {
        await SendingAsync(Told);
        await ArrestAsync("AR-26-0326");
        Teller.Does = async (_, _) =>
        {
            await using var db = CreateDb();
            await db.InterfaceLedgerEntries.IgnoreQueryFilters().ExecuteDeleteAsync();
            await db.InterfaceSendStates.IgnoreQueryFilters().ExecuteDeleteAsync();
            return InterfaceDeliveryOutcome.Delivered(null);
        };
        await DeliverAsync();

        Assert.Single(Teller.Handed);
        Assert.Empty(await LedgerAsync());
        await using var after = CreateDb();
        Assert.Empty(await after.InterfaceSendStates.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task A_host_that_stops_during_a_send_gives_the_claim_back_and_counts_no_try()
    {
        var connection = await SendingAsync(Told);
        var arrest = await ArrestAsync("AR-26-0327");
        using var stopping = new CancellationTokenSource();
        Teller.Does = async (_, token) =>
        {
            await stopping.CancelAsync();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException("Unreachable.");
        };
        Time.Advance(TimeSpan.FromMinutes(1));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => AsTheHost(() => Deliverer().RunOnceAsync(stopping.Token)));

        var state = (await StateAsync(connection, arrest))!;
        Assert.Equal((0, null), (state.Tries, state.TryId));
        Assert.Equal(Teller.Handed[0].MessageId, state.PendingMessageId);
        Teller.Does = (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Delivered(null));
        await DeliverAsync();
        Assert.Single(Teller.Handed.Select(h => h.MessageId).Distinct());
    }

    [Fact]
    public async Task A_marked_arrest_that_may_go_is_audited_as_a_restricted_record_that_was_opened()
    {
        // The agency's own system that keeps children's records apart is sent a child's.
        var connection = await SendingAsync(SendingApart);
        var child = await ArrestAsync("AR-26-0328", new DateTime(2011, 6, 1), last: "Child");
        await MarkAsync(child, RecordRestrictions.Juvenile);
        await DeliverAsync();

        Assert.Single(ArrivedAt(connection));
        var opened = Assert.Single(await AuditRowsAsync(IRestrictedRecordAccessLog.Opened));
        Assert.Contains("(Juvenile)", opened.Message);
        Assert.Contains("Test bench", opened.Message);
    }

    /// <summary>
    /// 3.3, D21: an order comes between two looks that end the same. The register's custodian sees all three lines; who may not read
    /// the register sees one, since two equal lines in a row would tell them that something they are not told of came between.
    /// </summary>
    [Fact]
    public async Task Two_equal_lines_with_an_order_between_them_are_one_line_to_who_may_not_know_of_it()
    {
        var connection = await SendingAsync();
        var child = await ArrestAsync("AR-26-0329", new DateTime(2011, 6, 1), last: "Child");
        await DeliverAsync();
        var order = await LogOrderAsync(CourtOrderKinds.TexasExpunction, CourtOrders.Remove, child);
        await SayItChangedAsync(child);
        await DeliverAsync();
        await SetOrderAsync(CourtOrders.Withdrawn);
        await SayItChangedAsync(child);
        await DeliverAsync();

        Assert.Equal([(false, false), (false, false), (true, true)], (await LedgerAsync()).Select(e => (e.RepeatsWithoutHeld, e.RepeatsWithoutOrders)));
        ActWith(new HashSet<string>(Permissions.Agency));
        Assert.Equal(3, (await Send(new GetInterfaceLedgerPageQuery())).TotalCount);
        // Reads the register and carries nothing out; carries orders out and may not read the register; neither.
        foreach (var without in new string[][] { [Permissions.CourtOrderCarryOut], [Permissions.CourtOrderRead], [Permissions.CourtOrderCarryOut, Permissions.CourtOrderRead] })
        {
            ActWith(Permissions.Agency.Except(without).ToHashSet());
            var page = await Send(new GetInterfaceLedgerPageQuery());
            Assert.Equal((1, true), (page.TotalCount, page.CourtOrdersLeftOut));
        }

        async Task SetOrderAsync(string status)
        {
            await using var db = CreateDb();
            await db.CourtOrders.Where(o => o.Id == order).ExecuteUpdateAsync(set => set.SetProperty(o => o.Status, status));
        }
    }

    /// <summary>As above, with a nondisclosure order: who reads the register is told of it, and sees all three lines; who does not sees one.</summary>
    [Fact]
    public async Task Two_equal_lines_with_a_nondisclosure_between_them_are_one_line_to_who_does_not_read_the_register()
    {
        await SendingAsync();
        var child = await ArrestAsync("AR-26-0340", new DateTime(2011, 6, 1), last: "Child");
        await DeliverAsync();
        var order = await LogOrderAsync(CourtOrderKinds.TexasNondisclosure, CourtOrders.Restrict, child);
        await SayItChangedAsync(child);
        await DeliverAsync();
        await using (var db = CreateDb())
            await db.CourtOrders.Where(o => o.Id == order).ExecuteUpdateAsync(set => set.SetProperty(o => o.Status, CourtOrders.Withdrawn));
        await SayItChangedAsync(child);
        await DeliverAsync();

        Assert.Equal([(false, false), (false, false), (false, true)], (await LedgerAsync()).Select(e => (e.RepeatsWithoutHeld, e.RepeatsWithoutOrders)));
        foreach (var (without, lines) in new[] { (Permissions.CourtOrderCarryOut, 3), (Permissions.CourtOrderRead, 1) })
        {
            ActWith(Permissions.Agency.Except([without]).ToHashSet());
            Assert.Equal(lines, (await Send(new GetInterfaceLedgerPageQuery())).TotalCount);
        }
    }

    /// <summary>
    /// D33: a message that was never answered and leaves again after its record was held back leaves anew. The other system keeps it once, by its
    /// id; the ledger and the audit trail say of both times that it left, or a list of copies would have the first date for the second.
    /// </summary>
    [Fact]
    public async Task An_unanswered_message_that_leaves_again_after_a_hold_has_a_line_and_an_audit_row_of_its_own()
    {
        var connection = await SendingAsync(Told);
        var arrest = await ArrestAsync("AR-26-0331");
        Teller.Does = (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.NoAnswer, "No answer."));
        await DeliverAsync();
        await HoldAsync();
        await LiftAsync();
        Teller.Does = (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Delivered(null, alreadyHad: true));
        await DeliverAsync();
        await HoldAsync();

        Assert.Equal(2, Teller.Handed.Count);
        Assert.Single(Teller.Handed.Select(h => h.MessageId).Distinct());
        var lines = await LedgerAsync();
        Assert.Equal([(NotConfirmed, false), (Withheld, true), (Sent, false), (Withheld, true)], lines.OrderBy(e => e.AtUtc).Select(e => (e.Outcome, e.SentBefore)));
        Assert.Equal(2, (await AuditRowsAsync(InterfaceLedger.SentAction)).Count);

        async Task HoldAsync()
        {
            await SetMarksAsync(arrest, RecordRestrictions.Sensitive);
            await SayItChangedAsync(arrest);
            await DeliverAsync();
        }

        async Task LiftAsync()
        {
            await SetMarksAsync(arrest, RecordRestrictions.None);
            await SayItChangedAsync(arrest);
        }
    }

    [Fact]
    public async Task An_unanswered_message_that_goes_to_another_party_or_with_a_new_mark_has_a_line_of_its_own()
    {
        var connection = await SendingAsync(Told);
        await ArrestAsync("AR-26-0332");
        Teller.Does = (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.NoAnswer, "No answer."));
        await DeliverAsync();
        await DeliverAsync(TimeSpan.FromMinutes(1));
        Assert.Equal((2, "Test bench"), (Teller.Handed.Count, Assert.Single(await LedgerAsync()).Party));

        await ChangeAsync(connection, c => c.Rename("Another county's jail", UserA, Now));
        await DeliverAsync(TimeSpan.FromMinutes(3));
        Assert.Equal(["Test bench", "Another county's jail"], (await LedgerAsync()).Select(e => e.Party));

        // The agency's own system may be sent a child's record: that the mark came since the first time is in the audit trail.
        var own = await SendingAsync(SendingApart);
        var child = await ArrestAsync("AR-26-0333", new DateTime(2011, 6, 1), last: "Child");
        await SetMarksAsync(child, RecordRestrictions.None);
        Loopback.Script(own.Id, new LoopbackStep(LoopbackAnswer.NoAnswer), new LoopbackStep(LoopbackAnswer.NoAnswer));
        await DeliverAsync();
        Assert.Empty(await AuditRowsAsync(IRestrictedRecordAccessLog.Opened));
        Time.Advance(TimeSpan.FromSeconds(1));
        await SetMarksAsync(child, RecordRestrictions.Juvenile);
        await DeliverAsync(TimeSpan.FromMinutes(2));
        await DeliverAsync(TimeSpan.FromMinutes(4));
        Assert.Single(await AuditRowsAsync(IRestrictedRecordAccessLog.Opened));
        Assert.Equal([NotConfirmed, Sent], (await LedgerAsync()).Where(e => e.RecordId == child && e.ConnectionId == own.Id).Select(e => e.Outcome));
    }

    /// <summary>
    /// Opening an arrest to edit it moves its version and raises nothing. If that comes while the worker reads it, the arrest must stay due: nothing else
    /// would send it.
    /// </summary>
    [Fact]
    public async Task An_arrest_that_is_opened_while_it_is_read_stays_due_and_is_sent_by_the_next_look()
    {
        var connection = await SendingAsync();
        var arrest = await ArrestAsync("AR-26-0337");
        AfterReading = () => MoveVersionAsync(arrest);
        Assert.Equal(0, await DeliverAsync());

        var state = (await StateAsync(connection, arrest))!;
        Assert.Equal((null, 0, null), (state.TryId, state.Tries, state.OutcomeUtc));
        Assert.Empty(ArrivedAt(connection));
        Assert.Equal(1, await DeliverAsync(TimeSpan.FromSeconds(5)));
        Assert.Single(ArrivedAt(connection));
    }

    /// <summary>What comes between the decision and the hand-over is seen: the message does not leave, and the record is looked at again as it is then.</summary>
    [Theory]
    [InlineData("marked", InterfaceSendOutcome.Withheld)]
    [InlineData("ordered", InterfaceSendOutcome.Withheld)]
    [InlineData("marked as under nondisclosure", InterfaceSendOutcome.Withheld)]
    [InlineData("rule turned off", InterfaceSendOutcome.NotMatched)]
    [InlineData("rule replaced", InterfaceSendOutcome.Sent)]
    [InlineData("saved", InterfaceSendOutcome.Sent)]
    [InlineData("paused", null)]
    public async Task What_was_decided_is_asked_once_more_just_before_the_message_leaves(string change, InterfaceSendOutcome? then)
    {
        var connection = await SendingAsync();
        var arrest = await ArrestAsync("AR-26-0334");
        AfterDeciding = change switch
        {
            "marked" => () => SetMarksAsync(arrest, RecordRestrictions.HeldForCourtOrder),
            "marked as under nondisclosure" => () => SetMarksAsync(arrest, RecordRestrictions.Nondisclosed),
            "ordered" => () => LogOrderAsync(CourtOrderKinds.TexasExpunction, CourtOrders.Remove, arrest),
            "paused" => () => ChangeAsync(connection, c => c.Pause(UserA, Now)),
            "saved" => () => MoveVersionAsync(arrest),
            _ => async () =>
            {
                await using (var db = CreateDb())
                {
                    (await db.InterfaceRules.IgnoreQueryFilters().SingleAsync(r => r.ConnectionId == connection.Id)).TurnOff(UserA, Now);
                    await db.SaveChangesAsync();
                }
                if (change == "rule replaced")
                    await RuleAsync(connection, heldBack: ArrestForBookingMessage.LicenseNumber);
            },
        };
        Assert.Equal(0, await DeliverAsync());

        var state = (await StateAsync(connection, arrest))!;
        Assert.Equal((null, 0, null, 0L), (state.TryId, state.Tries, state.OutcomeUtc, state.Messages));
        Assert.NotNull(state.DueSinceUtc);
        Assert.Empty(ArrivedAt(connection));
        Assert.Empty(await LedgerAsync());

        await DeliverAsync(TimeSpan.FromSeconds(5));
        state = (await StateAsync(connection, arrest))!;
        Assert.Equal(then, state.OutcomeUtc is null ? null : state.Outcome);
        Assert.Equal(change == "marked as under nondisclosure" ? [InterfaceWithheldReason.UnderNondisclosure] : change == "marked" ? [InterfaceWithheldReason.HeldForCourtOrder] : null,
            change.StartsWith("marked", StringComparison.Ordinal) ? Assert.Single(await LedgerAsync()).Reasons : null);
        Assert.Equal(then == InterfaceSendOutcome.Sent ? 1 : 0, ArrivedAt(connection).Count);
        // By the rule as it is now.
        Assert.All(ArrivedAt(connection), sent => Assert.Equal(change != "rule replaced", sent.Contains(License)));
    }

    /// <summary>The save before the hand-over is the last word on whether the try is still this worker's, the second time a message is handed over too.</summary>
    [Fact]
    public async Task A_change_that_comes_before_an_unanswered_message_is_handed_over_again_starts_the_look_again()
    {
        var connection = await SendingAsync(Told);
        var arrest = await ArrestAsync("AR-26-0341");
        Teller.Does = (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.NoAnswer, "No answer."));
        await DeliverAsync();
        AfterDeciding = () => SayItChangedAsync(arrest);
        await DeliverAsync(TimeSpan.FromMinutes(1));

        Assert.Single(Teller.Handed);
        Assert.Null((await StateAsync(connection, arrest))!.TryId);
        await DeliverAsync();
        Assert.Equal(2, Teller.Handed.Count);
        Assert.Single(Teller.Handed.Select(h => h.MessageId).Distinct());
        Assert.Single(await LedgerAsync());
    }

    /// <summary>D33: a list of copies that left must not have the day a system was down for the day, weeks later, that it had the message.</summary>
    [Fact]
    public async Task An_unanswered_message_that_leaves_after_a_long_pause_has_a_line_and_an_audit_row_of_its_own()
    {
        var connection = await SendingAsync(Told);
        await ArrestAsync("AR-26-0342");
        Teller.Does = (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.NoAnswer, "No answer."));
        await DeliverAsync();
        await ChangeAsync(connection, c => c.Pause(UserA, Now));
        Time.Advance(TimeSpan.FromDays(20));
        await ChangeAsync(connection, c => c.Activate(new InterfaceActivation(false, InterfaceDestinationKind.Jail, false, false, false, UserA, DateOnly.FromDateTime(Now), Now)));
        Teller.Does = (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Delivered(null));
        await DeliverAsync();

        Assert.Single(Teller.Handed.Select(h => h.MessageId).Distinct());
        var lines = await LedgerAsync();
        Assert.Equal([NotConfirmed, Sent], lines.Select(e => e.Outcome));
        Assert.True(lines[1].AtUtc - lines[0].AtUtc > TimeSpan.FromDays(19));
        Assert.Equal(2, (await AuditRowsAsync(InterfaceLedger.SentAction)).Count);

        // And no wait between tries, however many an agency allows, is taken for a pause.
        var waits = Enumerable.Range(1, ConfigurationKeys.MaxInterfaceSendTries - 1).Aggregate(TimeSpan.Zero, (sum, tries) => sum + InterfaceMessage.WaitAfter(tries));
        Assert.True(waits * 1.2 < InterfaceLedger.SameTry);
    }

    [Fact]
    public async Task A_number_typed_in_a_connections_name_is_not_repeated_in_the_audit_row_of_each_message()
    {
        var connection = await SendingAsync();
        await ChangeAsync(connection, c => c.Rename("Jail, ask 512-555-0147", UserA, Now));
        await ArrestAsync("AR-26-0343");
        await DeliverAsync();

        var sent = Assert.Single(await AuditRowsAsync(InterfaceLedger.SentAction));
        Assert.All([sent.Message, sent.Payload], text => Assert.DoesNotContain("555-0147", text));
        Assert.Contains("Jail, ask [PHONE", sent.Message);
    }

    /// <summary>D23: the jail has the arrest, whatever became of it since. What it must not have any more is told of, and only that.</summary>
    [Fact]
    public async Task What_was_sent_and_is_marked_is_listed_also_once_the_person_is_no_longer_on_the_way_to_the_jail()
    {
        await SendingAsync();
        var (sent, never) = (await ArrestAsync("AR-26-0338"), await ArrestAsync("AR-26-0339", answer: ArrestCustodyAnswers.CitedAndReleased, last: "Never"));
        await DeliverAsync();
        await using (var db = CreateDb())
            await db.ArrestCustodies.Where(c => c.ArrestId == sent)
                .ExecuteUpdateAsync(set => set.SetProperty(c => c.Answer, ArrestCustodyAnswers.CitedAndReleased).SetProperty(c => c.FacilityId, (Guid?)null));
        await SayItChangedAsync(sent);
        await DeliverAsync();
        Assert.Equal(Sent, Assert.Single(await LedgerAsync()).Outcome);

        foreach (var arrest in new[] { sent, never })
        {
            await SetMarksAsync(arrest, RecordRestrictions.Sensitive);
            await SayItChangedAsync(arrest);
        }
        await DeliverAsync();
        var line = Assert.Single(await LedgerAsync(), e => e.Outcome == Withheld);
        Assert.Equal((sent, true), (line.RecordId, line.SentBefore));
    }

    /// <summary>1.20, D29: a record that an old backup brought back looks like any other, and only the check after a restore knows of it.</summary>
    [Fact]
    public async Task Nothing_is_sent_until_the_check_after_a_restore_has_ended_well()
    {
        var connection = await SendingAsync();
        await ArrestAsync("AR-26-0335");
        Restored.SetFailed();
        Assert.Equal(0, await DeliverAsync());
        Restored.Set(NothingCameBack with { Entries = 2, Damaged = 1 });
        Assert.Equal(0, await DeliverAsync());
        Assert.Empty(ArrivedAt(connection));
        Assert.Empty(await LedgerAsync());

        // What came back and was hidden carries a mark, which the decision sees.
        Restored.Set(NothingCameBack with { Entries = 2, Unresolved = 1, Held = 1 });
        Assert.Equal(1, await DeliverAsync());
        Assert.Single(ArrivedAt(connection));
    }

    [Fact]
    public async Task Once_a_seal_is_lifted_the_ledger_does_not_tell_that_there_was_one()
    {
        await SendingAsync();
        var arrest = await ArrestAsync("AR-26-0336");
        await DeliverAsync();
        foreach (var mark in new[] { RecordRestrictions.Sensitive, RecordRestrictions.Sensitive | RecordRestrictions.Sealed, RecordRestrictions.Sensitive })
        {
            await SetMarksAsync(arrest, mark);
            await SayItChangedAsync(arrest);
            await DeliverAsync();
        }

        ActWith(new HashSet<string>(Permissions.Agency));
        Assert.Equal(4, (await Send(new GetInterfaceLedgerPageQuery())).TotalCount);
        foreach (var without in new string[][] { [Permissions.RestrictedSealed], [Permissions.RestrictedSealed, Permissions.CourtOrderCarryOut, Permissions.CourtOrderRead] })
        {
            ActWith(Permissions.Agency.Except(without).ToHashSet());
            var page = await Send(new GetInterfaceLedgerPageQuery());
            Assert.Equal([InterfaceLedgerOutcome.Withheld, InterfaceLedgerOutcome.Sent], page.Items.Select(i => i.Outcome));
            Assert.Equal([InterfaceWithheldReason.RestrictedByAgency], page.Items[0].Reasons.Select(r => r.Reason));
        }
    }

    [Fact]
    public async Task A_sealed_record_that_was_sent_before_is_the_custodians_line_alone()
    {
        var connection = await SendingAsync();
        var arrest = await ArrestAsync("AR-26-0330");
        await DeliverAsync();
        await MarkAsync(arrest, RecordRestrictions.Sealed);
        // The seal itself makes nothing due (D22): a later event does.
        Assert.Equal(0, await DeliverAsync());
        await SayItChangedAsync(arrest);
        await DeliverAsync();

        ActWith(new HashSet<string>(Permissions.Agency));
        var page = await Send(new GetInterfaceLedgerPageQuery(SentBefore: true));
        Assert.Equal([InterfaceWithheldReason.SealedByOrder], Assert.Single(page.Items).Reasons.Select(r => r.Reason));
        ActWith(Permissions.Agency.Except([Permissions.RestrictedSealed]).ToHashSet());
        Assert.Equal(0, (await Send(new GetInterfaceLedgerPageQuery())).TotalCount);
    }
}
