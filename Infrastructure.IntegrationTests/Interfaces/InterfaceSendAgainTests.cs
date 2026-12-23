using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces.Connectors;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// "Send again" (roadmap 1G.0 PR 12b, D9): one record, every record of a failure, or some days. It only has records looked at again: what may not leave
/// is held back as ever, and nothing in an answer says what became of a record. A record and a period go again only by who may know what a court order holds.
/// </summary>
public sealed class InterfaceSendAgainTests : InterfaceDeliveryHarness
{
    private static readonly IReadOnlySet<string> All = new HashSet<string>(Permissions.Agency);
    private static readonly string EventType = AuditEventTypeFormatter.FromType(typeof(InterfaceRecordsSentAgainDomainEvent));

    // Everything an agency can give: the harness's administrator does not carry court orders out.
    public InterfaceSendAgainTests() => ActWith(All);

    private Task AgainAsync(InterfaceConnection connection, Guid arrest) =>
        Send(new SendInterfaceRecordAgainCommand(connection.Id, RestrictableRecordTypes.Arrest, arrest));

    private Task<InterfaceSendAgainDto> PeriodAsync(InterfaceConnection connection, DateOnly? from = null, DateOnly? to = null, bool also = false) =>
        Send(new SendInterfacePeriodAgainCommand(connection.Id, from ?? Day, to ?? from ?? Day, also));

    private async Task<InterfaceSendFailureDto> FailureAsync(InterfaceConnection connection) =>
        Assert.Single(Assert.Single((await Send(new GetInterfaceDeliveriesQuery(connection.Id))).Connections).Failures);

    [Fact]
    public async Task A_record_they_refused_or_lost_is_sent_again_as_it_is_now()
    {
        var connection = await SendingAsync();
        var arrest = await ArrestAsync("AR-26-0701");
        Loopback.Script(connection.Id, LoopbackStep.Refuse("Not one of our codes."));
        await DeliverAsync();
        await SayItChangedAsync(arrest);
        await DeliverAsync();
        Assert.Empty(ArrivedAt(connection));

        // Their code list was mended.
        await AgainAsync(connection, arrest);
        await DeliverAsync();
        Assert.Single(ArrivedAt(connection));

        // They lost it: a message of its own, which they do not take for the one they had.
        await AgainAsync(connection, arrest);
        await DeliverAsync();
        Assert.Equal(2, Loopback.Received(connection.Id).Select(r => r.MessageId).Distinct().Count());
        Assert.Equal([InterfaceLedgerOutcome.Refused, InterfaceLedgerOutcome.Sent, InterfaceLedgerOutcome.Sent], (await LedgerAsync()).Select(e => e.Outcome));
    }

    /// <summary>
    /// The specification, "For PR 12b-2": held for an order that was withdrawn later, held after a restore, or changed before the rule went live. Nothing makes such a record due by
    /// itself; a person's "send again" does.
    /// </summary>
    [Fact]
    public async Task A_record_no_change_makes_due_goes_when_a_person_sends_it()
    {
        var early = await ArrestAsync("AR-26-0702");
        var connection = await SendingAsync();
        await DeliverAsync();
        Assert.Null(await StateAsync(connection, early));
        await AgainAsync(connection, early);
        await DeliverAsync();
        Assert.Single(ArrivedAt(connection));

        var held = await ArrestAsync("AR-26-0703", last: "Second");
        var order = await LogOrderAsync(CourtOrderKinds.TexasExpunction, CourtOrders.Remove, held);
        await DeliverAsync();
        Assert.Equal(InterfaceSendOutcome.Withheld, (await StateAsync(connection, held))!.Outcome);
        await using (var db = CreateDb())
            await db.CourtOrders.Where(o => o.Id == order).ExecuteUpdateAsync(set => set.SetProperty(o => o.Status, CourtOrders.Withdrawn));
        await DeliverAsync(TimeSpan.FromHours(1));
        Assert.Single(ArrivedAt(connection));
        await AgainAsync(connection, held);
        await DeliverAsync();
        Assert.Equal(2, ArrivedAt(connection).Count);
    }

    [Fact]
    public async Task What_may_not_leave_does_not_however_often_a_person_asks_and_no_audit_row_says_which_was_asked_for()
    {
        var connection = await SendingAsync();
        var held = await ArrestAsync("AR-26-0704");
        await LogOrderAsync(CourtOrderKinds.TexasExpunction, CourtOrders.Remove, held);
        await DeliverAsync();

        await AgainAsync(connection, held);
        await DeliverAsync();
        Assert.Empty(ArrivedAt(connection));
        var row = Assert.Single(await AuditRowsAsync(EventType));
        Assert.Equal("Interface connection \"Test bench\": 1 record to be sent again (a single arrest).", row.Message);
        Assert.DoesNotContain(held.ToString(), row.AggregateId + row.Payload, StringComparison.OrdinalIgnoreCase);

        // Nor does the monitor tell who may not know of the order.
        ActWith(Permissions.Agency.Except([Permissions.CourtOrderCarryOut, Permissions.CourtOrderRead]).ToHashSet());
        var stands = Assert.Single((await Send(new GetInterfaceDeliveriesQuery())).Connections);
        Assert.Equal((null, 0, 0), (stands.Waiting, stands.Late, stands.Failures.Count));
        Assert.Equal((0, true), ((await Send(new GetInterfaceLedgerPageQuery())).TotalCount, (await Send(new GetInterfaceLedgerPageQuery())).CourtOrdersLeftOut));
    }

    /// <summary>
    /// The ruling of 23 December 2026: who sent a record again and found no line of it in the ledger would know that an order holds it. The refusal is the same whatever the
    /// record and the connection are. The failures of a cause name no record, and stay theirs to send.
    /// </summary>
    [Theory]
    [InlineData(Permissions.CourtOrderCarryOut)]
    [InlineData(Permissions.CourtOrderRead)]
    public async Task Who_may_not_know_of_an_order_sends_no_record_or_period_again_but_what_failed(string without)
    {
        var connection = await SendingAsync();
        var arrest = await ArrestAsync("AR-26-0706");
        Loopback.Script(connection.Id, LoopbackStep.Refuse("Not one of our codes."));
        await DeliverAsync();
        var raises = (await StateAsync(connection, arrest))!.Raises;

        ActWith(Permissions.Agency.Except([without]).ToHashSet());
        foreach (var ask in new Func<Task>[]
                 {
                     () => AgainAsync(connection, arrest), () => AgainAsync(connection, Guid.NewGuid()), () => PeriodAsync(connection),
                     () => Send(new SendInterfaceRecordAgainCommand(Guid.NewGuid(), RestrictableRecordTypes.Arrest, arrest)),
                 })
            Assert.Equal("A record or a period is sent again only by who carries court orders out and reads the register of them.",
                (await Assert.ThrowsAsync<UnauthorizedAccessException>(ask)).Message);
        Assert.Equal(raises, (await StateAsync(connection, arrest))!.Raises);

        var failure = await FailureAsync(connection);
        Assert.Equal(new InterfaceSendAgainDto(1, 0), await Send(new SendInterfaceFailuresAgainCommand(connection.Id, failure.Cause, failure.ReasonKey)));
        await DeliverAsync();
        Assert.Single(ArrivedAt(connection));
    }

    [Fact]
    public async Task A_record_the_person_may_not_see_is_not_found_and_nothing_becomes_due()
    {
        var connection = await SendingAsync();
        var arrest = await ArrestAsync("AR-26-0705");
        await DeliverAsync();
        await SetMarksAsync(arrest, RecordRestrictions.Internal);
        var raises = (await StateAsync(connection, arrest))!.Raises;

        // One who took no part in it.
        ActAs(UserB, AgencyA);
        ActWith(Permissions.Agency.Except([Permissions.RestrictedInternal]).ToHashSet());
        var hidden = await Assert.ThrowsAsync<InvalidOperationException>(() => AgainAsync(connection, arrest));
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() => AgainAsync(connection, Guid.NewGuid()));
        Assert.Equal(missing.Message, hidden.Message);
        Assert.Equal(raises, (await StateAsync(connection, arrest))!.Raises);
    }

    [Fact]
    public async Task Every_record_of_a_failure_goes_again_with_one_audit_row_that_says_how_many()
    {
        var connection = await SendingAsync();
        for (var i = 0; i < 3; i++)
            await ArrestAsync($"AR-26-071{i}", last: $"Arrested{i}");
        Loopback.Script(connection.Id, LoopbackStep.Refuse("Not one of our codes."), LoopbackStep.Refuse("It wants a booking agency."), LoopbackStep.Refuse("Not one of our codes."));
        await DeliverAsync();
        ActWith(new HashSet<string>(Permissions.Agency));
        var failures = Assert.Single((await Send(new GetInterfaceDeliveriesQuery())).Connections).Failures;
        var codes = Assert.Single(failures, f => f.Records == 2);

        Assert.Equal(new InterfaceSendAgainDto(2, 0), await Send(new SendInterfaceFailuresAgainCommand(connection.Id, codes.Cause, codes.ReasonKey)));
        Assert.Equal("It wants a booking agency.", (await FailureAsync(connection)).Reason);
        Assert.Equal(new InterfaceSendAgainDto(0, 0), await Send(new SendInterfaceFailuresAgainCommand(connection.Id, codes.Cause, codes.ReasonKey)));
        await DeliverAsync();

        Assert.Equal(2, ArrivedAt(connection).Count);
        var row = Assert.Single(await AuditRowsAsync(EventType));
        Assert.Equal("Interface connection \"Test bench\": 2 records to be sent again (they failed: the other system refused the record).", row.Message);
        Assert.Equal(UserA, row.UserId);
    }

    [Fact]
    public async Task A_refused_record_that_was_held_back_since_is_a_failure_that_can_be_sent_again()
    {
        var connection = await SendingAsync();
        var arrest = await ArrestAsync("AR-26-0719");
        Loopback.Script(connection.Id, LoopbackStep.Refuse("Not one of our codes."));
        await DeliverAsync();
        await SetMarksAsync(arrest, RecordRestrictions.Sensitive);
        await SayItChangedAsync(arrest);
        await DeliverAsync();
        Assert.Equal(InterfaceSendOutcome.Withheld, (await StateAsync(connection, arrest))!.Outcome);
        await SetMarksAsync(arrest, RecordRestrictions.None);
        await SayItChangedAsync(arrest);
        await DeliverAsync();

        var failure = await FailureAsync(connection);
        Assert.Equal((InterfaceFailureCause.RecordRefused, InterfaceSendState.RefusedBeforeReason, 1), (failure.Cause, failure.Reason, failure.Records));
        ActWith(new HashSet<string>(Permissions.Agency));
        Assert.Equal(new InterfaceSendAgainDto(1, 0), await Send(new SendInterfaceFailuresAgainCommand(connection.Id, failure.Cause, failure.ReasonKey)));
        await DeliverAsync();
        Assert.Single(ArrivedAt(connection));
    }

    [Fact]
    public async Task A_period_sends_what_never_went_and_what_they_have_only_when_that_is_asked()
    {
        var before = await ArrestAsync("AR-26-0720");
        var otherDay = await ArrestAsync("AR-26-0721", last: "Second", on: Day.AddDays(-3));
        var connection = await SendingAsync();
        var after = await ArrestAsync("AR-26-0722", last: "Third");
        await DeliverAsync();
        Assert.Single(ArrivedAt(connection));

        ActWith(new HashSet<string>(Permissions.Agency));
        Assert.Equal(new InterfaceSendAgainDto(2, 0), await PeriodAsync(connection));
        await DeliverAsync();
        Assert.Equal(new[] { after, before }.Select(a => $"Arrest:{a:N}"), Loopback.Received(connection.Id).Select(r => r.RecordKey));
        Assert.Equal(InterfaceSendOutcome.NoChange, (await StateAsync(connection, after))!.Outcome);
        Assert.Null(await StateAsync(connection, otherDay));

        Assert.Equal(new InterfaceSendAgainDto(3, 0), await PeriodAsync(connection, Day.AddDays(-3), Day, also: true));
        await DeliverAsync();
        Assert.Equal(5, ArrivedAt(connection).Count);
        // Neither the days nor how many: beside the lines that then left, both would tell the log's readers of one that an order holds back.
        var rows = (await AuditRowsAsync(EventType)).OrderBy(r => r.OccurredOnUtc).ToList();
        Assert.Equal(["Interface connection \"Test bench\": records to be sent again (arrests of a period).",
            "Interface connection \"Test bench\": records to be sent again (arrests of a period, those the other system has too)."], rows.Select(r => r.Message));
        Assert.All(rows.Concat(await AuditRowsAsync(nameof(SendInterfacePeriodAgainCommand))),
            r => Assert.DoesNotContain("2026-12-", r.Message, StringComparison.Ordinal));
        Assert.All(rows, r => Assert.DoesNotContain("2026-12-17", r.Payload, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_period_counts_no_sealed_or_held_arrest_and_tells_of_none_hidden_from_the_person()
    {
        await ArrestAsync("AR-26-0730");
        var isSealed = await ArrestAsync("AR-26-0731", last: "Second");
        var held = await ArrestAsync("AR-26-0732", last: "Third");
        var nondisclosed = await ArrestAsync("AR-26-0733", last: "Fourth");
        var connection = await SendingAsync();
        await SetMarksAsync(isSealed, RecordRestrictions.Sealed);
        await SetMarksAsync(held, RecordRestrictions.HeldForCourtOrder);
        await SetMarksAsync(nondisclosed, RecordRestrictions.Nondisclosed);

        ActWith(new HashSet<string>(Permissions.Agency));
        Assert.Equal(2, (await PeriodAsync(connection)).Records);
        await using (var db = CreateDb())
            await db.InterfaceSendStates.IgnoreQueryFilters().ExecuteDeleteAsync();
        await SetSettingAsync(ConfigurationKeys.NondisclosureAccess, NondisclosureAccesses.PermissionOnly);
        ActWith(Permissions.Agency.Except([Permissions.RestrictedNondisclosure]).ToHashSet());
        Assert.Equal(1, (await PeriodAsync(connection)).Records);
        // It is looked at like the others; the release decision holds it back.
        Assert.NotNull(await StateAsync(connection, nondisclosed));
        Assert.Null(await StateAsync(connection, isSealed));
        Assert.Null(await StateAsync(connection, held));
        await DeliverAsync();
        Assert.Single(ArrivedAt(connection));
    }

    [Theory]
    [InlineData("paused", "The connection is paused. Turn it on first.")]
    [InlineData("test", "The connection is not live, so no record is sent on it.")]
    [InlineData("retired", "The connection is retired, so nothing is sent on it any more.")]
    [InlineData("no rule", "No live rule sends records on this connection.")]
    public async Task Nothing_is_sent_again_where_nothing_goes_on(string how, string why)
    {
        var arrest = await ArrestAsync("AR-26-0740");
        var connection = how switch
        {
            "test" => await ConnectionAsync(InterfaceConnectionStatus.Test, connectorKey: SendingJail),
            "no rule" => await ConnectionAsync(InterfaceConnectionStatus.Live, connectorKey: SendingJail),
            _ => await SendingAsync(),
        };
        if (how == "paused")
            await ChangeAsync(connection, c => c.Pause(UserA, Now));
        if (how == "retired")
            await ChangeAsync(connection, c => c.Retire(UserA, Now));
        ActWith(new HashSet<string>(Permissions.Agency));

        foreach (var ask in new Func<Task>[]
                 {
                     () => AgainAsync(connection, arrest), () => PeriodAsync(connection),
                     () => Send(new SendInterfaceFailuresAgainCommand(connection.Id, InterfaceFailureCause.RecordRefused, "0")),
                 })
        {
            var refused = await Assert.ThrowsAsync<DomainException>(ask);
            Assert.Equal(("interface.send-again.connection", why), (refused.Code, refused.Message));
        }
        Assert.Null(await StateAsync(connection, arrest));
    }

    [Fact]
    public async Task A_person_who_asks_has_the_next_record_go_out_at_once_though_the_other_system_was_not_answering()
    {
        var connection = await SendingAsync();
        var arrest = await ArrestAsync("AR-26-0750");
        Loopback.Script(connection.Id, new LoopbackStep(LoopbackAnswer.RefuseCredential));
        await DeliverAsync();
        await using (var db = CreateDb())
            await db.InterfaceConnectionHealth.IgnoreQueryFilters().ExecuteUpdateAsync(set => set.SetProperty(h => h.NextProbeUtc, Now.AddHours(1)));

        await AgainAsync(connection, arrest);
        await DeliverAsync();
        Assert.Single(ArrivedAt(connection));
    }

    [Fact]
    public async Task Another_agencys_connection_is_not_found_and_only_who_may_send_again_does()
    {
        var connection = await SendingAsync();
        var theirs = await ConnectionAsync(InterfaceConnectionStatus.Live, AgencyB, connectorKey: SendingJail);
        var arrest = await ArrestAsync("AR-26-0760");
        await Assert.ThrowsAsync<InvalidOperationException>(() => AgainAsync(theirs, arrest));
        await Assert.ThrowsAsync<InvalidOperationException>(() => PeriodAsync(theirs));

        ActWith(Permissions.Agency.Except([Permissions.InterfaceReplay]).ToHashSet());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => AgainAsync(connection, arrest));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => PeriodAsync(connection));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SendInterfaceFailuresAgainCommand(connection.Id, InterfaceFailureCause.NoAnswer, "0")));
    }

    [Fact]
    public async Task Days_out_of_order_or_too_many_and_another_kind_of_record_are_refused()
    {
        var connection = await SendingAsync();
        await Assert.ThrowsAsync<ValidationException>(() => PeriodAsync(connection, Day, Day.AddDays(-1)));
        await Assert.ThrowsAsync<ValidationException>(() => PeriodAsync(connection, Day, Day.AddDays(GetWouldBeSentValidator.MaxDays)));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new SendInterfaceRecordAgainCommand(connection.Id, RestrictableRecordTypes.Incident, Guid.NewGuid())));
    }
}
