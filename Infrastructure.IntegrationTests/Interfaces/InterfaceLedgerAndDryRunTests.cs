using System.Text.Json;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces.Connectors;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// Roadmap 1G.0 PR 12a: "what would be sent" (D26) and the list of what left and was held back (D33, D38), as people read them:
/// the counts are of every arrest, the numbers only of those the reader may see, and nothing says that a court order is on a
/// record except to who carries orders out.
/// </summary>
public sealed class InterfaceLedgerAndDryRunTests : InterfaceReleaseHarness
{
    private static readonly DateOnly First = new(2026, 12, 1), LastDay = new(2026, 12, 31);

    /// <summary>Holds everything of the agency: the custodian of court orders too.</summary>
    private void AsCustodian() => ActWith(new HashSet<string>(Permissions.Agency));

    /// <summary>Sets connections up and reads the ledger, and sees every kind of record except a court's: no order to carry out, no register, no sealed record.</summary>
    private void AsInterfaceAdmin(params string[] without) =>
        ActWith(Permissions.Agency.Except([Permissions.CourtOrderCarryOut, Permissions.CourtOrderRead, Permissions.RestrictedSealed, .. without]).ToHashSet());

    /// <summary>Opens what is held for an order, and may not read the register: a role can hold the one without the other.</summary>
    private void AsCustodianWithoutTheRegister() => ActWith(Permissions.Agency.Except([Permissions.CourtOrderRead]).ToHashSet());

    private Task<WouldBeSentDto> AskAsync(InterfaceConnection connection, ArrestForBookingTrigger trigger = ArrestForBookingTrigger.Recorded, Guid? facility = null) =>
        Send(new GetWouldBeSentQuery(connection.Id, ArrestForBookingMessage.Key, First, LastDay, trigger, facility));

    private Task<InterfaceLedgerPageDto> LedgerPageAsync(
        InterfaceLedgerOutcome? outcome = null, InterfaceWithheldReason? reason = null, Guid? connectionId = null, DateOnly? from = null, DateOnly? to = null) =>
        Send(new GetInterfaceLedgerPageQuery(connectionId, outcome, reason, from, to));

    [Fact]
    public async Task What_would_be_sent_counts_every_arrest_of_the_days_by_what_would_become_of_it()
    {
        // Before going live, which is when it is asked.
        var connection = await ConnectionAsync(connectorKey: JailKey);
        var sent = await ArrestAsync("AR-26-0101", on: new DateOnly(2026, 12, 1));
        var child = await ArrestAsync("AR-26-0102", new DateTime(2011, 6, 1), last: "Child", on: new DateOnly(2026, 12, 2));
        var unknown = await ArrestAsync("AR-26-0103", bornKnown: false, last: "Unknown", on: new DateOnly(2026, 12, 3));
        await MarkAsync(unknown, RecordRestrictions.Sensitive);
        await ArrestAsync("AR-26-0104", answer: ArrestCustodyAnswers.CitedAndReleased, last: "Cited");
        await ArrestAsync("AR-26-0105", last: "Before", on: new DateOnly(2026, 11, 30));
        AsCustodian();

        var answer = await AskAsync(connection);

        Assert.Equal((1, 2, 1, "TX-1"), (answer.Sent, answer.Withheld, answer.NotMatched, answer.ReleaseTable));
        // Newest first; a record held back for two reasons is counted under each.
        Assert.Equal([unknown, child, sent], answer.Records.Select(r => r.RecordId));
        Assert.Equal(["AR-26-0103", "AR-26-0102", "AR-26-0101"], answer.Records.Select(r => r.RecordNumber));
        Assert.Equal([false, false, true], answer.Records.Select(r => r.Sent));
        Assert.Equal(
            [(InterfaceWithheldReason.AboutAChild, 1), (InterfaceWithheldReason.AgeNotKnown, 1), (InterfaceWithheldReason.RestrictedByAgency, 1)],
            answer.Reasons.Select(r => (r.Reason, r.Records)));
        Assert.Equal((0, false), (answer.NotListed, answer.CourtOrdersLeftOut));
        // It says which records, and nothing any of them holds; and asking wrote nothing.
        var text = JsonSerializer.Serialize(answer);
        Assert.DoesNotContain(Last, text);
        Assert.DoesNotContain(License, text);
        Assert.Empty(await LedgerAsync());
    }

    [Fact]
    public async Task The_trigger_and_the_jail_say_which_arrests_the_message_is_for()
    {
        var connection = await ConnectionAsync(connectorKey: JailKey);
        await ArrestAsync("AR-26-0110");
        await ArrestAsync("AR-26-0111", facility: await JailAsync("Example City Jail"), last: "City");
        AsCustodian();

        Assert.Equal(2, (await AskAsync(connection)).Sent);
        var county = await AskAsync(connection, facility: await JailAsync());
        Assert.Equal((1, 1), (county.Sent, county.NotMatched));
        Assert.Equal((0, 2), ((await AskAsync(connection, ArrestForBookingTrigger.Approved)).Sent, (await AskAsync(connection, ArrestForBookingTrigger.Approved)).NotMatched));
    }

    [Fact]
    public async Task A_record_the_person_may_not_see_is_counted_and_not_listed()
    {
        var connection = await ConnectionAsync(connectorKey: JailKey);
        await ArrestAsync("AR-26-0120", new DateTime(2011, 6, 1), last: "Child");
        await ArrestAsync("AR-26-0121");
        AsInterfaceAdmin(without: Permissions.RestrictedJuvenile);
        ActAs(UserB, AgencyA);

        var answer = await AskAsync(connection);

        Assert.Equal((1, 1, 1), (answer.Sent, answer.Withheld, answer.NotListed));
        Assert.Equal("AR-26-0121", Assert.Single(answer.Records).RecordNumber);
    }

    /// <summary>D23: that a court order is on a record is told to who carries orders out, and otherwise not even counted.</summary>
    [Fact]
    public async Task A_court_order_is_in_no_count_for_who_does_not_carry_orders_out()
    {
        var connection = await ConnectionAsync(connectorKey: JailKey);
        await ArrestAsync("AR-26-0130");
        var held = await ArrestAsync("AR-26-0131", last: "Held");
        await HoldForCourtOrderAsync(RestrictableRecordTypes.Arrest, held);
        var closed = await ArrestAsync("AR-26-0132", last: "Closed");
        await MarkAsync(closed, RecordRestrictions.Sealed);

        AsCustodian();
        var all = await AskAsync(connection);
        Assert.Equal((1, 2, false), (all.Sent, all.Withheld, all.CourtOrdersLeftOut));

        AsInterfaceAdmin();
        ActAs(UserB, AgencyA);
        var rest = await AskAsync(connection);
        Assert.Equal((1, 0, 0, 0, true), (rest.Sent, rest.Withheld, rest.NotMatched, rest.NotListed, rest.CourtOrdersLeftOut));
        Assert.Empty(rest.Reasons);
        Assert.DoesNotContain("rder", JsonSerializer.Serialize(rest).Replace(nameof(WouldBeSentDto.CourtOrdersLeftOut), string.Empty));
    }

    /// <summary>
    /// 3.3, D21: an order in the register puts no mark on the arrest, so everyone still finds it in the list of arrests. An answer that
    /// left it out, or held it back, would tell who may not read the register that there is an order, and on which arrest.
    /// </summary>
    [Theory]
    [InlineData(CourtOrderKinds.TexasExpunction, CourtOrders.Remove, null)]
    [InlineData(CourtOrderKinds.TexasExpunction, CourtOrders.Retain, true)]
    [InlineData(CourtOrderKinds.TexasNondisclosure, CourtOrders.Restrict, null)]
    public async Task An_order_that_only_the_register_knows_of_changes_nothing_in_the_answer_of_who_may_not_read_it(string kind, string disposition, bool? retainClosed)
    {
        var connection = await ConnectionAsync(connectorKey: JailKey);
        await ArrestAsync("AR-26-0133");
        var named = await ArrestAsync("AR-26-0134", last: "Named");
        async Task<string> AskAsAdminAsync(bool carriesOut)
        {
            if (carriesOut) AsCustodianWithoutTheRegister(); else AsInterfaceAdmin();
            ActAs(UserB, AgencyA);
            var answer = await AskAsync(connection);
            Assert.True(answer.CourtOrdersLeftOut);
            return JsonSerializer.Serialize(answer);
        }

        var before = await AskAsAdminAsync(carriesOut: false);
        await LogOrderAsync(kind, disposition, named, retainClosed);

        Assert.Equal(before, await AskAsAdminAsync(carriesOut: false));
        Assert.Equal(before, await AskAsAdminAsync(carriesOut: true));
        Assert.Contains("AR-26-0134", before);
        // Who reads the register and carries nothing out is told of a nondisclosure, and of no order that takes the arrest away (3.3, D21).
        ActWith(Permissions.Agency.Except([Permissions.CourtOrderCarryOut]).ToHashSet());
        var reads = await AskAsync(connection);
        if (disposition == CourtOrders.Restrict)
            Assert.Equal([(InterfaceWithheldReason.UnderNondisclosure, 1)], reads.Reasons.Select(r => (r.Reason, r.Records)));
        else
            Assert.Equal(before, JsonSerializer.Serialize(reads));
        Assert.True(reads.CourtOrdersLeftOut);
        // Who carries orders out is told, and the decision itself never leaves the order out.
        AsCustodian();
        var all = await AskAsync(connection);
        Assert.Equal((1, 1, false), (all.Sent, all.Withheld, all.CourtOrdersLeftOut));
        Assert.False((await PrepareAsync(connection, named))!.Release.Sends);
    }

    /// <summary>
    /// An order to destroy a record that was kept closed is a custodian's of records alone (roadmap 1.20 PR 7b-4). Where it takes an ordinary arrest away with that,
    /// whoever reads the register and carries orders out, and does not find this one, is not told that an order holds the arrest back.
    /// </summary>
    [Fact]
    public async Task An_order_that_only_a_custodian_finds_changes_nothing_in_the_answer_of_who_carries_orders_out()
    {
        var connection = await ConnectionAsync(connectorKey: JailKey);
        var named = await ArrestAsync("AR-26-0135", last: "Named");
        async Task<string> AskWithoutSealedAsync()
        {
            ActWith(Permissions.Agency.Except([Permissions.RestrictedSealed]).ToHashSet());
            ActAs(UserB, AgencyA);
            return JsonSerializer.Serialize(await AskAsync(connection));
        }
        var before = await AskWithoutSealedAsync();

        var order = await LogOrderAsync(CourtOrderKinds.TexasExpunction, CourtOrders.Remove, named);
        Assert.NotEqual(before, await AskWithoutSealedAsync());
        await using (var db = CreateDb())
            await db.CourtOrders.IgnoreQueryFilters().Where(o => o.Id == order).ExecuteUpdateAsync(s => s.SetProperty(o => o.OfRetainedLineId, Guid.NewGuid()));

        Assert.Equal(before, await AskWithoutSealedAsync());
        AsCustodian();
        var all = await AskAsync(connection);
        Assert.Equal((0, 1), (all.Sent, all.Withheld));
        Assert.False((await PrepareAsync(connection, named))!.Release.Sends);

        // With an ordinary order on it too, that one says so.
        await LogOrderAsync(CourtOrderKinds.TexasExpunction, CourtOrders.Remove, named);
        Assert.NotEqual(before, await AskWithoutSealedAsync());
    }

    [Fact]
    public async Task What_would_be_sent_is_asked_of_a_connection_that_sends_the_message_and_of_a_month_at_most()
    {
        AsCustodian();
        var connection = await ConnectionAsync();
        var dispatch = await ConnectionAsync(connectorKey: CadFileImportConnector.ConnectorKey);
        var theirs = await ConnectionAsync(agencyId: AgencyB, connectorKey: JailKey);

        Assert.Equal("interface.release.not-sent", (await Assert.ThrowsAsync<DomainException>(() => AskAsync(dispatch))).Code);
        await Assert.ThrowsAnyAsync<Exception>(() => AskAsync(theirs));
        foreach (var bad in new[]
                 {
                     new GetWouldBeSentQuery(connection.Id, "loopback-test", First, LastDay),
                     new GetWouldBeSentQuery(connection.Id, ArrestForBookingMessage.Key, First, First.AddDays(31)),
                     new GetWouldBeSentQuery(connection.Id, ArrestForBookingMessage.Key, LastDay, First),
                     new GetWouldBeSentQuery(connection.Id, ArrestForBookingMessage.Key, First, LastDay, (ArrestForBookingTrigger)7),
                 })
            await Assert.ThrowsAsync<ValidationException>(() => Send(bad));
        Assert.Equal(0, (await AskAsync(connection)).Sent);
    }

    [Fact]
    public async Task The_ledger_lists_what_left_and_what_was_held_back_the_latest_first()
    {
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live, connectorKey: JailKey);
        var other = await ConnectionAsync(InterfaceConnectionStatus.Live);
        var child = await ArrestAsync("AR-26-0140", new DateTime(2011, 6, 1), last: "Child");
        await HoldBackAsync(connection, child);
        Time.Advance(TimeSpan.FromDays(1));
        var adult = await ArrestAsync("AR-26-0141");
        await SentAsync(connection, adult, Guid.NewGuid());
        await HoldBackAsync(other, child);
        AsCustodian();

        var page = await LedgerPageAsync(connectionId: connection.Id);

        Assert.Equal([adult, child], page.Items.Select(i => i.RecordId!.Value));
        var left = page.Items[0];
        Assert.Equal((InterfaceLedgerOutcome.Sent, "AR-26-0141", "Test bench", "Arrest for booking", "TX-1"),
            (left.Outcome, left.RecordNumber, left.Party, left.MessageType, left.ReleaseTable));
        // By name, never what they said.
        Assert.Equal(["Last name", "Offense"], left.Fields);
        Assert.Empty(left.Reasons);
        Assert.Equal([InterfaceWithheldReason.AboutAChild], page.Items[1].Reasons.Select(r => r.Reason));
        Assert.Empty(page.Items[1].Fields);
        Assert.DoesNotContain(Last, JsonSerializer.Serialize(page));

        Assert.Equal(3, (await LedgerPageAsync()).TotalCount);
        Assert.Equal(adult, Assert.Single((await LedgerPageAsync(InterfaceLedgerOutcome.Sent)).Items).RecordId);
        Assert.Equal(2, (await LedgerPageAsync(reason: InterfaceWithheldReason.AboutAChild)).TotalCount);
        Assert.Empty((await LedgerPageAsync(reason: InterfaceWithheldReason.NotApproved)).Items);
        // By the agency's days: the clock stands at noon there on 21 December, then a day later.
        Assert.Equal(1, (await LedgerPageAsync(from: new DateOnly(2026, 12, 21), to: new DateOnly(2026, 12, 21))).TotalCount);
        Assert.Equal(2, (await LedgerPageAsync(from: new DateOnly(2026, 12, 22))).TotalCount);
    }

    [Fact]
    public async Task A_sealed_records_line_says_that_it_was_sealed_and_nothing_else_to_anyone()
    {
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live, connectorKey: JailKey);
        var closed = await ArrestAsync("AR-26-0150", new DateTime(2011, 6, 1), last: "Closed");
        await MarkAsync(closed, RecordRestrictions.Sealed);
        await HoldBackAsync(connection, closed);

        foreach (var custodian in new[] { true, false })
        {
            if (custodian) AsCustodian(); else AsInterfaceAdmin();
            var line = Assert.Single((await LedgerPageAsync()).Items);
            Assert.Equal((null, null, true), (line.RecordId, line.RecordNumber, line.RecordNotShown));
            // Not that it is about a child too, nor by asking for a child's.
            Assert.Equal([InterfaceWithheldReason.SealedByOrder], line.Reasons.Select(r => r.Reason));
            Assert.Empty((await LedgerPageAsync(reason: InterfaceWithheldReason.AboutAChild)).Items);
            Assert.Single((await LedgerPageAsync(reason: InterfaceWithheldReason.SealedByOrder)).Items);
            Assert.DoesNotContain(closed.ToString(), JsonSerializer.Serialize(line));
        }
    }

    [Fact]
    public async Task Lines_about_a_court_order_are_the_custodians_and_the_registers_readers()
    {
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live, connectorKey: JailKey);
        var held = await ArrestAsync("AR-26-0160", last: "Held");
        await HoldForCourtOrderAsync(RestrictableRecordTypes.Arrest, held);
        await HoldBackAsync(connection, held);
        // Sent before it was sealed: the older line would name it.
        var later = await ArrestAsync("AR-26-0161", last: "Later");
        await SentAsync(connection, later, Guid.NewGuid());
        await MarkAsync(later, RecordRestrictions.Sealed);
        // Sent before a restored backup brought it back: the mark hides the arrest, and so its older line.
        var restored = await ArrestAsync("AR-26-0163", last: "Restored");
        await SentAsync(connection, restored, Guid.NewGuid());
        await HoldForCourtOrderAsync(RestrictableRecordTypes.Arrest, restored);
        var undisclosed = await ArrestAsync("AR-26-0162", last: "Undisclosed");
        await using (var db = CreateDb())
        {
            db.InterfaceLedgerEntries.Add(InterfaceLedgerEntry.Withheld(connection, new InterfaceLedgerDestination(CountyJail, null, InterfaceDestinationKind.Jail),
                Booking.Key, 1, RestrictableRecordTypes.Arrest, undisclosed, 1, "TX-1", [InterfaceWithheldReason.UnderNondisclosure], Now));
            await db.SaveChangesAsync();
        }

        AsCustodian();
        var all = await LedgerPageAsync();
        Assert.Equal((4, false, true), (all.TotalCount, all.CourtOrdersLeftOut, all.TellsOfCourtOrders));
        // The audit row of this look keeps the reason asked for, so it names no arrest beside it: the audit log has other readers.
        foreach (var reason in new[] { InterfaceWithheldReason.HeldForCourtOrder, InterfaceWithheldReason.UnderNondisclosure })
        {
            var asked = await LedgerPageAsync(reason: reason);
            Assert.NotNull(Assert.Single(asked.Items).RecordId);
            Assert.Empty(asked.GetAuditSubjects());
        }

        AsInterfaceAdmin();
        ActAs(UserB, AgencyA);
        var rest = await LedgerPageAsync();
        Assert.Equal((0, true, false), (rest.TotalCount, rest.CourtOrdersLeftOut, rest.TellsOfCourtOrders));
        Assert.Equal(0, (await LedgerPageAsync(reason: InterfaceWithheldReason.HeldForCourtOrder)).TotalCount);

        // Who reads the register, carries nothing out and opens no sealed record: the nondisclosure's line alone.
        ActWith(Permissions.Agency.Except([Permissions.CourtOrderCarryOut, Permissions.RestrictedSealed]).ToHashSet());
        var registers = await LedgerPageAsync();
        Assert.Equal(undisclosed, Assert.Single(registers.Items).RecordId);
        // Some lines are left out for them, and the one they are shown gives the order as the reason: both are said.
        Assert.Equal((true, true), (registers.CourtOrdersLeftOut, registers.TellsOfCourtOrders));

        // Who carries orders out and opens no sealed record (3.3, D18), and the other way round: each is told of their own.
        ActWith(Permissions.Agency.Except([Permissions.RestrictedSealed]).ToHashSet());
        Assert.Equivalent(new[] { held, restored, undisclosed }, (await LedgerPageAsync()).Items.Select(i => i.RecordId), strict: true);
        ActWith(Permissions.Agency.Except([Permissions.CourtOrderCarryOut]).ToHashSet());
        Assert.Equivalent(new[] { later, undisclosed }, (await LedgerPageAsync()).Items.Select(i => i.RecordId), strict: true);
    }

    /// <summary>
    /// 3.3, D15: the mark hides the arrest from who does not hold its permission, where the agency has it so. Neither the ledger, with a
    /// line from before the order, nor the counts of what would be sent tell them of it, though they read the register and carry orders out.
    /// </summary>
    [Theory]
    [InlineData(NondisclosureAccesses.AllReaders, true)]
    [InlineData(NondisclosureAccesses.PermissionOnly, false)]
    public async Task An_arrest_marked_as_under_nondisclosure_is_told_of_to_who_may_see_it(string setting, bool told)
    {
        AsCustodian();
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NondisclosureAccess, setting));
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live, connectorKey: JailKey);
        var marked = await ArrestAsync("AR-26-0170", last: "Marked");
        await SentAsync(connection, marked, Guid.NewGuid());
        await MarkAsync(marked, RecordRestrictions.Nondisclosed);

        ActWith(Permissions.Agency.Except([Permissions.RestrictedNondisclosure]).ToHashSet());
        ActAs(UserB, AgencyA);
        var answer = await AskAsync(connection);
        Assert.Equal((0, told ? 1 : 0), (answer.Sent, answer.Withheld));
        Assert.Equal(told ? 1 : 0, (await LedgerPageAsync()).TotalCount);

        // Who may not read the register is told of no named record that an order held it back (the owner's ruling), though this one says itself that it is so
        // marked: it is left out, and never said to go.
        AsInterfaceAdmin(without: Permissions.RestrictedNondisclosure);
        ActAs(UserB, AgencyA);
        var unread = await AskAsync(connection);
        Assert.Equal((0, 0, 0, 0, true), (unread.Sent, unread.Withheld, unread.NotMatched, unread.NotListed, unread.CourtOrdersLeftOut));
        Assert.Empty(unread.Records);
        Assert.Empty(unread.Reasons);

        AsCustodian();
        var all = await AskAsync(connection);
        Assert.Equal([InterfaceWithheldReason.UnderNondisclosure], all.Reasons.Select(r => r.Reason));
        Assert.Equal("AR-26-0170", Assert.Single((await LedgerPageAsync()).Items).RecordNumber);
    }

    /// <summary>
    /// 3.3, D21: the arrest carries no mark, so whoever sees arrests sees this one, and a line that said why it was held back would tell
    /// a custodian who may not read the register that the register names it.
    /// </summary>
    [Fact]
    public async Task A_line_held_back_for_an_order_is_not_shown_to_who_carries_orders_out_and_may_not_read_the_register()
    {
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live, connectorKey: JailKey);
        var named = await ArrestAsync("AR-26-0165", last: "Named");
        await LogOrderAsync(CourtOrderKinds.TexasExpunction, CourtOrders.Remove, named);
        await HoldBackAsync(connection, named);
        AsCustodian();
        Assert.Equal("AR-26-0165", Assert.Single((await LedgerPageAsync()).Items).RecordNumber);

        AsCustodianWithoutTheRegister();
        ActAs(UserB, AgencyA);

        foreach (var reason in new InterfaceWithheldReason?[] { null, InterfaceWithheldReason.HeldForCourtOrder })
        {
            var page = await LedgerPageAsync(reason: reason);
            Assert.Equal((0, true), (page.TotalCount, page.CourtOrdersLeftOut));
        }
    }

    [Fact]
    public async Task A_line_about_a_record_the_reader_may_not_see_has_no_number()
    {
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live, connectorKey: JailKey);
        await HoldBackAsync(connection, await ArrestAsync("AR-26-0170", new DateTime(2011, 6, 1), last: "Child"));
        AsInterfaceAdmin(without: Permissions.RestrictedJuvenile);
        ActAs(UserB, AgencyA);

        var line = Assert.Single((await LedgerPageAsync()).Items);

        Assert.Equal((null, null, true), (line.RecordId, line.RecordNumber, line.RecordNotShown));
        Assert.Equal([InterfaceWithheldReason.AboutAChild], line.Reasons.Select(r => r.Reason));
    }

    [Fact]
    public async Task Another_agency_reads_its_own_ledger_only()
    {
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live, connectorKey: JailKey);
        await HoldBackAsync(connection, await ArrestAsync("AR-26-0180", new DateTime(2011, 6, 1), last: "Child"));
        AsCustodian();
        ActAs(UserB, AgencyB);

        Assert.Equal(0, (await LedgerPageAsync()).TotalCount);
        Assert.Equal(0, (await LedgerPageAsync(connectionId: connection.Id)).TotalCount);
    }
}
