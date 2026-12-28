using Authority.Records.Testing;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The check after a restore, of a record retained and closed inside an order to destroy (roadmap 1.20 PR 7b-3; decisions D16 and D29 and amendment B6 of
/// <c>Documents/specs/3.3-sealing-and-expunction.md</c>): the other records are removed again by their own entries, this one is sealed again from the
/// journal, with what it emptied of a name, and its line written as the journal has it; and an end that the backup lost is never done again by the
/// system, only told and left to a custodian of records.
/// </summary>
public sealed class CourtOrderRetainedLineRestoreTests : CourtOrderRetainedLineHarness
{
    public CourtOrderRetainedLineRestoreTests() => AsCustodian();

    private async Task<AuditLogReadModel> SaidAsync(Guid orderId) =>
        Assert.Single(await RowsOfTheCheckAsync(), a => a.ActionType == IntegrityActions.RestoredSealsSet && a.AggregateId == orderId);

    private async Task<bool> ExistsAsync(Guid arrestId)
    {
        await using var db = CreateDb();
        return await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == arrestId);
    }

    [Fact]
    public async Task After_a_backup_from_before_the_order_the_check_removes_again_seals_the_kept_record_again_and_writes_its_line()
    {
        var (removed, kept) = await TwoArrestsAsync();
        await SetNameFieldsAsync(kept.NameId, Fbi);
        var order = await ConfirmedRetainingAsync(removed, kept, clear: true);
        BackUp();
        await CarryOutAsync(order.OrderId);
        var sealedBy = (await JournalAsync()).Single(e => e.OrderId == order.OrderId && e.LineId == order.LineId).Id;

        await RestoreAsync();
        Assert.True(await ExistsAsync(removed.ArrestId));
        Assert.Equal((None, Fbi), (await MarksOfAsync(kept.ArrestId), (await NameAsync(kept.NameId)).FbiNumber));
        var report = await CheckAsync();

        // The one record is gone again, by its own entry; the other is there and closed again, with what the seal had emptied of the name (B6, B7).
        Assert.False(await ExistsAsync(removed.ArrestId));
        Assert.True(await ExistsAsync(kept.ArrestId));
        Assert.Equal((Sealed, (string?)null), (await MarksOfAsync(kept.ArrestId), (await NameAsync(kept.NameId)).FbiNumber));
        Assert.Equal((0, 1), (report.Held, report.MarksSet));
        var stored = await OrderInDbAsync(order.OrderId);
        Assert.Equal(CourtOrders.CarriedOut, stored.Status);
        var line = stored.ScopeLines.Single(l => l.Id == order.LineId);
        Assert.True(line is { KeepsClosed: true, WasSealed: true, IsEndToRepeat: false });
        Assert.Equal(sealedBy, line.JournalEntryId);
        Assert.Equal(Fbi, Assert.Single(line.NameFields).Kept);
        Assert.True(stored.HoldsSeal(line));

        // Told once, by a row that names the order alone and says nothing of a record or a person.
        var said = await SaidAsync(order.OrderId);
        Assert.Contains("sealed again", said.Message, StringComparison.Ordinal);
        Assert.Contains("Its line is written as the journal has it", said.Message, StringComparison.Ordinal);
        IdentifierLeakAssert.NotInText(said.Message + said.Payload, Fbi);

        // Closed to everybody but a custodian again.
        AsClerk();
        Assert.False((await GetAsync(order.OrderId)).ScopeLines.Single(l => l.Id == order.LineId).Readable);
        AsCustodian();

        // The next check finds everything as it should be, and says nothing more.
        Assert.Equal(0, (await CheckAsync()).MarksSet);
        Assert.Single(await RowsOfTheCheckAsync(), a => a.ActionType == IntegrityActions.RestoredSealsSet);

        // And the line ends as any other: the name gets its number back.
        await AskEndAsync(order);
        await ConfirmEndAsync(order);
        Assert.Equal((None, Fbi), (await MarksOfAsync(kept.ArrestId), (await NameAsync(kept.NameId)).FbiNumber));
        Assert.Equal(0, (await CheckAsync()).MarksSet);
        Assert.Equal(None, await MarksOfAsync(kept.ArrestId));
    }

    [Fact]
    public async Task An_end_that_the_backup_lost_is_never_done_again_by_the_system_and_is_left_to_a_custodian()
    {
        var order = await RetainedAsync();
        BackUp();
        await AskEndAsync(order);
        await ConfirmEndAsync(order);
        Assert.Equal(None, await MarksOfAsync(order.Kept.ArrestId));
        var said = Assert.Single(await JournalAsync(), e => e.Disposition == CourtOrderJournalEntry.Lifted);
        // Complete in the journal, as every entry that was carried out: the check after a restore acts on no other.
        Assert.NotNull(said.CompletedAtUtc);
        var ended = said.Id;

        await RestoreAsync();
        var report = await CheckAsync();

        // The record stays closed, and the line says that its end is to be done again (B6).
        Assert.True(report.NeedsAttention);
        Assert.Equal(Sealed, await MarksOfAsync(order.Kept.ArrestId));
        var line = (await OrderInDbAsync(order.OrderId)).ScopeLines.Single(l => l.Id == order.LineId);
        Assert.True(line is { KeepsClosed: true, IsEndToRepeat: true, EndAskedAs: null });
        Assert.Equal(ended, line.EndJournalEntryId);
        Assert.Contains("a custodian of records ends the line again", (await SaidAsync(order.OrderId)).Message, StringComparison.Ordinal);

        // Told once, and left to do at every check until it is done.
        Assert.True((await CheckAsync()).NeedsAttention);
        Assert.Single(await RowsOfTheCheckAsync());

        // The custodian finds it in their queue and on the order's page, and ends the line again by the paper.
        Assert.True(Assert.Single(await Send(new GetCourtOrderRetainedLinesQuery())) is { EndToRepeat: true, EndWaits: false });
        Assert.True((await GetAsync(order.OrderId)).ScopeLines.Single(l => l.Id == order.LineId).Retained is { EndToRepeat: true, CanConfirmEnd: false });
        await AskEndAsync(order);
        await ConfirmEndAsync(order);
        Assert.Equal(None, await MarksOfAsync(order.Kept.ArrestId));
        Assert.False((await OrderInDbAsync(order.OrderId)).ScopeLines.Single(l => l.Id == order.LineId).IsEndToRepeat);
        Assert.False((await CheckAsync()).NeedsAttention);
        Assert.Equal(None, await MarksOfAsync(order.Kept.ArrestId));
        Assert.Empty(await Send(new GetCourtOrderRetainedLinesQuery()));
    }

    [Fact]
    public async Task A_backup_from_after_the_end_of_the_line_leaves_the_record_in_ordinary_use()
    {
        var order = await RetainedAsync();
        await AskEndAsync(order);
        await ConfirmEndAsync(order);
        BackUp();

        await RestoreAsync();
        var report = await CheckAsync();

        Assert.Equal((0, 0, 0, false), (report.Unresolved, report.Held, report.MarksSet, report.NeedsAttention));
        Assert.Equal(None, await MarksOfAsync(order.Kept.ArrestId));
        Assert.DoesNotContain(await RowsOfTheCheckAsync(), a => a.ActionType == IntegrityActions.RestoredSealsSet);
    }

    [Fact]
    public async Task From_before_the_order_a_line_that_ended_since_is_sealed_again_and_its_end_left_to_a_custodian()
    {
        var (removed, kept) = await TwoArrestsAsync();
        var order = await ConfirmedRetainingAsync(removed, kept);
        BackUp();
        await CarryOutAsync(order.OrderId);
        await AskEndAsync(order);
        await ConfirmEndAsync(order);

        await RestoreAsync();
        Assert.Equal(None, await MarksOfAsync(kept.ArrestId));
        await CheckAsync();

        // Never left open because the journal says that the retention ended: that is a custodian's to say again.
        Assert.False(await ExistsAsync(removed.ArrestId));
        Assert.Equal(Sealed, await MarksOfAsync(kept.ArrestId));
        var line = (await OrderInDbAsync(order.OrderId)).ScopeLines.Single(l => l.Id == order.LineId);
        Assert.True(line is { KeepsClosed: true, IsEndToRepeat: true, JournalEntryId: not null });
        Assert.Contains("a custodian of records ends the line again", (await SaidAsync(order.OrderId)).Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The backup is from before the order was logged, and somebody enters it again from the paper: another order, with an id of its own. Its line says from
    /// then on what becomes of the record, and the journal's entry of the lost order nothing more.
    /// </summary>
    [Fact]
    public async Task An_order_entered_again_from_the_paper_takes_the_place_of_the_one_the_backup_lost()
    {
        var (removed, kept) = await TwoArrestsAsync();
        BackUp();
        var lost = await ConfirmedRetainingAsync(removed, kept);
        await CarryOutAsync(lost.OrderId);
        await RestoreAsync();
        Assert.True((await CheckAsync()).NeedsAttention);
        Assert.Equal(Sealed, await MarksOfAsync(kept.ArrestId));
        Assert.Contains("The register does not have the order", (await SaidAsync(lost.OrderId)).Message, StringComparison.Ordinal);

        // Logged and confirmed, it holds nothing yet.
        var another = await ArrestAsync("AR-26-RT9", "Ollerenshaw", "Petra", new DateTime(1971, 2, 8));
        await WithoutTextAsync(another.IncidentId);
        var again = await ConfirmedRetainingAsync(another, kept);
        Assert.True((await CheckAsync()).NeedsAttention);
        await CarryOutAsync(again.OrderId);
        Assert.False((await CheckAsync()).NeedsAttention);

        // Its line ends like any other, and no check closes the record again.
        await AskEndAsync(again);
        await ConfirmEndAsync(again);
        Assert.Equal(None, await MarksOfAsync(kept.ArrestId));
        var report = await CheckAsync();
        Assert.Equal((0, 0, 0, false), (report.Unresolved, report.Held, report.MarksSet, report.NeedsAttention));
        Assert.Equal(None, await MarksOfAsync(kept.ArrestId));
    }

    /// <summary>The scope was opened again after the backup, and the line changed: the register's order is not the one that was carried out (D29).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_order_whose_line_was_closed_or_not_after_the_backup_is_not_carried_out_again_by_the_system(bool closedInTheBackup)
    {
        var (removed, kept) = await TwoArrestsAsync();
        var order = await RetainingAsync(removed, kept);
        async Task DecidedAsync(bool closed)
        {
            await Send(new ChangeCourtOrderScopeLineCommand(order.OrderId, null, order.LineId, CourtOrders.Retain, Note: Clause, RetainClosed: closed,
                Instruction: "Adviser: as the order says."));
            if (closed)
            {
                await SayTermsAsync(order);
                await DecideKeptNameFieldsAsync(order, clear: false);
            }
            await ConfirmAsync(order.OrderId);
            await ReadTextsAsync(order.OrderId);
        }
        await DecidedAsync(closedInTheBackup);
        BackUp();
        await Send(new ReopenCourtOrderScopeCommand(order.OrderId, null));
        await DecidedAsync(!closedInTheBackup);
        await CarryOutAsync(order.OrderId);
        await RestoreAsync();

        var report = await CheckAsync();

        // What the order removed is gone again, and the record is closed if the journal says that it was. The register's order is a person's to put right, so it
        // never says that a record is closed that is open, or the other way round.
        Assert.False(await ExistsAsync(removed.ArrestId));
        Assert.Equal(closedInTheBackup ? None : Sealed, await MarksOfAsync(kept.ArrestId));
        var stored = await OrderInDbAsync(order.OrderId);
        Assert.Equal((CourtOrders.Confirmed, false), (stored.Status, stored.ScopeLines.Any(l => l.KeepsClosed)));
        Assert.Contains(await RowsOfTheCheckAsync(), a => a.AggregateId == order.OrderId && a.ActionType == IntegrityActions.RestoredRecordsRemoved
                                                          && a.Message.Contains("The order itself is not in the register as carried out", StringComparison.Ordinal));
        if (!closedInTheBackup)
        {
            Assert.True(report.NeedsAttention);
            Assert.Contains("The register has the order as not carried out", (await SaidAsync(order.OrderId)).Message, StringComparison.Ordinal);
        }
    }

    /// <summary>The process stopped after the removal's entry was completed and before the seal's was: one transaction wrote both.</summary>
    [Fact]
    public async Task A_seal_whose_entry_was_never_completed_is_put_on_again_with_what_the_same_order_removed()
    {
        var (removed, kept) = await TwoArrestsAsync();
        var order = await ConfirmedRetainingAsync(removed, kept);
        BackUp();
        await CarryOutAsync(order.OrderId);
        var entry = (await JournalAsync()).Single(e => e.OrderId == order.OrderId && e.LineId == order.LineId);
        await using (var accounts = CreateAccountsDb())
            await accounts.CourtOrderJournalEntries.Where(e => e.Id == entry.Id).ExecuteUpdateAsync(s => s.SetProperty(e => e.CompletedAtUtc, (DateTime?)null));
        File.Delete(CompletionPath(entry.Id));
        await RestoreAsync();

        await CheckAsync();

        Assert.False(await ExistsAsync(removed.ArrestId));
        Assert.Equal(Sealed, await MarksOfAsync(kept.ArrestId));
        Assert.True((await OrderInDbAsync(order.OrderId)).ScopeLines.Single(l => l.Id == order.LineId) is { KeepsClosed: true, WasSealed: true } line
                    && line.JournalEntryId == entry.Id);
        Assert.False((await CheckAsync()).NeedsAttention);
    }

    [Fact]
    public async Task What_the_seal_had_emptied_is_said_to_be_back_while_the_line_cannot_be_written()
    {
        var (removed, kept) = await TwoArrestsAsync();
        await SetNameFieldsAsync(kept.NameId, Fbi);
        await SayAsync(kept.IncidentId, "Linus Harrowgate was arrested at the gate.");
        AsCustodian();
        var order = await RetainingAsync(removed, kept);
        await SayTermsAsync(order);
        await DecideKeptNameFieldsAsync(order, clear: true);
        await ConfirmAsync(order.OrderId);
        Assert.Equal(1, await LeaveEveryTextAsync(order.OrderId));
        BackUp();
        await CarryOutAsync(order.OrderId);
        Assert.Equal(1, (await GetAsync(order.OrderId)).TextsLeftAsTheyAre);
        await RestoreAsync();
        // A file of the journal that nobody can read may be any order's.
        var unread = IntentPath(Guid.NewGuid());
        await File.WriteAllTextAsync(unread, "{ \"id\"");

        Assert.True((await CheckAsync()).NeedsAttention);
        Assert.Equal((Sealed, Fbi), (await MarksOfAsync(kept.ArrestId), (await NameAsync(kept.NameId)).FbiNumber));
        var said = await SaidAsync(order.OrderId);
        Assert.Contains("Its line is not written yet", said.Message, StringComparison.Ordinal);
        Assert.Contains("What it emptied on name records is there again until then.", said.Message, StringComparison.Ordinal);

        // The file is put right, or taken away: the next check writes the line, and empties the name again.
        File.Delete(unread);
        await CheckAsync();
        Assert.Equal((Sealed, (string?)null), (await MarksOfAsync(kept.ArrestId), (await NameAsync(kept.NameId)).FbiNumber));
        Assert.False((await CheckAsync()).NeedsAttention);
        // And the answer that left the report's text as it was is counted as before the restore (B8).
        Assert.Equal(1, (await GetAsync(order.OrderId)).TextsLeftAsTheyAre);
    }
}
