using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// A record that an order to destroy lets the agency keep, closed to ordinary use (roadmap 1.20 PR 7b-3; decisions D16, D21 and D31 and amendments B3, B7, B8,
/// B11 and B15 of <c>Documents/specs/3.3-sealing-and-expunction.md</c>): its line says what lifts the retention and when it is looked at again; a custodian
/// of records confirms and carries out the whole order; one transaction removes the other records and seals this one; and the line holds the seal like a
/// line of an order that seals.
/// </summary>
public sealed class CourtOrderRetainedLineTests : CourtOrderRetainedLineHarness
{
    public CourtOrderRetainedLineTests() => AsCustodian();

    [Fact]
    public async Task A_scope_is_not_declared_until_the_closed_line_says_what_lifts_the_retention_and_when_it_is_looked_at_again()
    {
        var (removed, kept) = await TwoArrestsAsync();
        var order = await RetainingAsync(removed, kept);

        Assert.Equal(CourtOrders.RetainedLineCode, (await Assert.ThrowsAsync<DomainException>(() => ConfirmAsync(order.OrderId))).Code);
        // A day, or that the order gives none: one of the two, and never both.
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new SetCourtOrderRetainedLineTermsCommand(order.OrderId, null, order.LineId, LiftCondition, null)));
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new SetCourtOrderRetainedLineTermsCommand(order.OrderId, null, order.LineId, LiftCondition, ReviewOn, true)));
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new SetCourtOrderRetainedLineTermsCommand(order.OrderId, null, order.LineId, " ", ReviewOn)));
        // Only a record retained and closed has such terms.
        var other = (await GetAsync(order.OrderId)).ScopeLines.Single(l => l.Id != order.LineId).Id;
        Assert.Equal(CourtOrders.RetainedLineCode, (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new SetCourtOrderRetainedLineTermsCommand(order.OrderId, null, other, LiftCondition, ReviewOn)))).Code);

        await SayTermsAsync(order);
        await ConfirmAsync(order.OrderId);
        var line = (await OrderInDbAsync(order.OrderId)).ScopeLines.Single(l => l.Id == order.LineId);
        Assert.Equal((LiftCondition, ReviewOn, false), (line.LiftCondition, line.ReviewOn!.Value, line.NoReviewDate));

        // Said again, the terms open the confirmed scope: a custodian confirmed those that stood.
        await SayTermsAsync(order, noReviewDate: true);
        Assert.Equal(CourtOrders.Received, (await GetAsync(order.OrderId)).Status);
    }

    [Fact]
    public async Task Only_a_custodian_of_records_confirms_and_carries_out_an_order_that_keeps_a_record_closed()
    {
        var (removed, kept) = await TwoArrestsAsync();
        var order = await RetainingAsync(removed, kept);
        await SayTermsAsync(order);

        // Whoever works the register writes the scope and declares it; they do not confirm it, whatever the agency holds (B3).
        AsClerk();
        Assert.Equal(CourtOrders.NoCustodianCode, (await Assert.ThrowsAsync<DomainException>(() => ConfirmAsync(order.OrderId))).Code);
        Assert.True((await GetAsync(order.OrderId)).NeedsCustodian);
        AsCustodian();
        await Send(new ReopenCourtOrderScopeCommand(order.OrderId, null));
        await ConfirmAsync(order.OrderId);
        await ReadTextsAsync(order.OrderId);

        AsClerk();
        Assert.Equal(CourtOrders.NoCustodianCode, (await RefusedAsync(order.OrderId)).Code);
        Assert.Equal(None, await MarksOfAsync(kept.ArrestId));
        AsCustodian();
        await CarryOutAsync(order.OrderId);
        Assert.Equal(Sealed, await MarksOfAsync(kept.ArrestId));
    }

    [Fact]
    public async Task Carrying_it_out_removes_one_record_and_seals_the_other_in_one_transaction_and_the_journal_says_both()
    {
        var (removed, kept) = await TwoArrestsAsync();
        await SetNameFieldsAsync(kept.NameId, Fbi);
        var order = await ConfirmedRetainingAsync(removed, kept, clear: true);

        await CarryOutAsync(order.OrderId);

        await using (var db = CreateDb())
        {
            Assert.False(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == removed.ArrestId));
            Assert.True(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == kept.ArrestId));
        }
        Assert.Equal(Sealed, await MarksOfAsync(kept.ArrestId));
        var stored = await OrderInDbAsync(order.OrderId);
        Assert.Equal(CourtOrders.CarriedOut, stored.Status);
        var line = stored.ScopeLines.Single(l => l.Id == order.LineId);
        Assert.True(line is { WasSealed: true, KeepsClosed: true, JournalEntryId: not null });
        Assert.True(stored.HoldsSeal(line));
        // What the custodian decided the name does not keep is emptied, and kept on the line for the day the retention ends (B7).
        Assert.Null((await NameAsync(kept.NameId)).FbiNumber);
        Assert.Equal(Fbi, Assert.Single(line.NameFields).Kept);

        // One write of the journal, before the commit: the removal in its own form, the closed record in the seal's, under the order that removes.
        var journal = (await JournalAsync()).Where(e => e.OrderId == order.OrderId).ToList();
        Assert.Equal(2, journal.Count);
        var seal = Assert.Single(journal, e => e.LineId == order.LineId);
        Assert.Equal((CourtOrders.Seal, CourtOrderJournalEntry.FormatOfSeal), (seal.Disposition, seal.Format));
        Assert.Equal(line.JournalEntryId, seal.Id);
        Assert.Equal(CourtOrders.Remove, Assert.Single(journal, e => e.LineId != order.LineId).Disposition);
        Assert.Single(journal.Select(e => e.WrittenAtUtc).Distinct());

        // To everybody else the order is still there, and its closed line says nothing: not its record, its clause or its terms (D16, D21).
        AsClerk();
        var shown = (await GetAsync(order.OrderId)).ScopeLines.Single(l => l.Id == order.LineId);
        Assert.True(shown is { Readable: false, RecordId: null, Note: null, RetainClosed: null });
        AsCustodian();
        Assert.True((await GetAsync(order.OrderId)).ScopeLines.Single(l => l.Id == order.LineId) is { Readable: true, Note: Clause });
    }

    [Fact]
    public async Task What_stands_in_the_way_of_the_closed_line_stops_the_whole_order_and_nothing_is_removed()
    {
        var (removed, kept) = await TwoArrestsAsync();
        await SetNameFieldsAsync(kept.NameId, Fbi);
        var order = await ConfirmedRetainingAsync(removed, kept);

        // The name got a number since the custodian decided: nobody decided that one, so nothing goes and nothing is sealed.
        await SetNameFieldsAsync(kept.NameId, Fbi, local: "L-4471");
        Assert.Equal(CourtOrders.NameFieldsCode, (await RefusedAsync(order.OrderId)).Code);
        await using var db = CreateDb();
        Assert.True(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == removed.ArrestId));
        Assert.Equal(None, await MarksOfAsync(kept.ArrestId));
        Assert.Empty((await JournalAsync()).Where(e => e.OrderId == order.OrderId));
    }

    [Fact]
    public async Task A_closed_line_whose_record_is_gone_refuses_the_whole_order_and_is_named_by_its_place()
    {
        var (removed, kept) = await TwoArrestsAsync();
        var citation = await CitationAsync(kept.NameId, "CT-26-KEEP");
        var order = await RetainingAsync(removed, kept);
        var citationLine = await Send(new AddCourtOrderScopeLineCommand(order.OrderId, null, CourtOrders.CitationRecord, citation, CourtOrders.Retain,
            Note: Clause, RetainClosed: true, Instruction: "Adviser: as the order says."));
        await SayTermsAsync(order);
        await SayTermsAsync(order with { LineId = citationLine }, noReviewDate: true);
        await ConfirmAsync(order.OrderId);
        await ReadTextsAsync(order.OrderId);
        await using (var db = CreateDb())
            await db.Citations.IgnoreQueryFilters().Where(c => c.Id == citation).ExecuteDeleteAsync();

        var refused = await RefusedAsync(order.OrderId);
        Assert.Equal(CarryOutCourtOrderHandler.CannotFinishCode, refused.Code);
        // What stands in the way of a line whose record cannot be opened is told to nobody (D25): only that something does, and at which line.
        Assert.Contains("Line 3: Something stands in its way.", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Line 1", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Line 2", refused.Message, StringComparison.Ordinal);
        Assert.Equal(None, await MarksOfAsync(kept.ArrestId));
    }

    [Fact]
    public async Task A_closed_line_holds_the_seal_when_an_order_that_sealed_the_same_record_is_lifted()
    {
        var order = await RetainedAsync();
        // The court sealed the same arrest by an order of its own, carried out after this one.
        var sealing = await SealedAsync((CourtOrders.ArrestRecord, order.Kept.ArrestId));
        Assert.Equal(Sealed, await MarksOfAsync(order.Kept.ArrestId));

        await LiftSealAsync(sealing);

        // The retained line has not ended: the record stays closed (B11 (1)).
        Assert.True((await OrderInDbAsync(sealing)).IsLifted);
        Assert.Equal(Sealed, await MarksOfAsync(order.Kept.ArrestId));
    }
}
