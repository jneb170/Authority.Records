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
}
