using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// A restored backup from around an order that destroyed a record which an earlier order had let the agency keep closed (roadmap 1.20 PR 7b-4; 3.3, D29, B6): the record
/// is gone again, its line has ended, and an order that the backup lacks is written again as the custodian's alone.
/// </summary>
public sealed class CourtOrderRetainedRemovalRestoreTests : CourtOrderEndingHarness
{
    private async Task<Guid> LogAsync(Guid? ofLine) => (await Send(new LogCourtOrderCommand(
        CourtOrderKinds.TexasExpunction, Court, "EX-2028-00017", "Example", Today.AddDays(-40), Today.AddDays(-5), "Linus Harrowgate", new DateOnly(1988, 7, 3),
        ReceivedOn: Today.AddDays(-3), ReceivedFrom: CourtOrders.FromCourt, ReceivedBy: CourtOrders.SecureEmail,
        Matters: [new CourtOrderMatterInput("The period to bring charges ended.", new DateOnly(2025, 3, 9), null, null, null, null)], OfRetainedLineId: ofLine))).Id;

    /// <summary>The order removes the arrest that the first one kept, and its scope is confirmed.</summary>
    private async Task ScopedAsync(Guid orderId, Guid arrestId)
    {
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, arrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
    }

    private async Task<bool> ClerkFindsAsync(Guid orderId)
    {
        AsClerk();
        var found = await Send(new GetCourtOrderQuery(orderId)) is not null;
        AsCustodian();
        return found;
    }

    private async Task IsGoneAsync(params Guid[] arrests)
    {
        await using var db = CreateDb();
        Assert.Empty(await db.Arrests.IgnoreQueryFilters().Where(a => arrests.Contains(a.Id)).Select(a => a.Id).ToListAsync());
        Assert.Empty(await db.Set<RestrictedRecord>().IgnoreQueryFilters().Where(r => arrests.Contains(r.RecordId)).ToListAsync());
    }

    public enum Backup
    {
        BeforeTheFirstOrder,
        BetweenTheTwo,
        WithTheRemovalLogged,
        WithTheRemovalConfirmed,
        AfterBoth,
    }

    [Theory]
    [InlineData(Backup.BeforeTheFirstOrder)]
    [InlineData(Backup.BetweenTheTwo)]
    [InlineData(Backup.WithTheRemovalLogged)]
    [InlineData(Backup.WithTheRemovalConfirmed)]
    [InlineData(Backup.AfterBoth)]
    public async Task The_record_is_gone_again_its_line_has_ended_and_the_order_is_the_custodians_alone(Backup backup)
    {
        var (removed, kept) = await TwoArrestsAsync();
        if (backup == Backup.BeforeTheFirstOrder)
            BackUp();
        var order = await ConfirmedRetainingAsync(removed, kept);
        await CarryOutAsync(order.OrderId);
        await EndAsync(order.OrderId);
        if (backup == Backup.BetweenTheTwo)
            BackUp();
        var later = await LogAsync(order.LineId);
        if (backup == Backup.WithTheRemovalLogged)
            BackUp();
        await ScopedAsync(later, kept.ArrestId);
        if (backup == Backup.WithTheRemovalConfirmed)
            BackUp();
        await CarryOutAsync(later);
        await EndAsync(later);
        var number = (await GetAsync(later)).Number;
        if (backup == Backup.AfterBoth)
            BackUp();

        await RestoreAsync();
        await CheckAsync();
        await CheckAsync();

        await IsGoneAsync(removed.ArrestId, kept.ArrestId);
        var stored = await OrderInDbAsync(later);
        Assert.Equal((CourtOrders.Verified, true, order.LineId), (stored.Status, stored.IsReduced, stored.OfRetainedLineId));
        Assert.Equal(number, (await GetAsync(later)).Number);
        Assert.False(await ClerkFindsAsync(later));
        Assert.Equal((CourtOrders.EndedAsRemoved, false), await LineAsync(order));
        Assert.True(await ClerkFindsAsync(order.OrderId));
        Assert.Empty(await Send(new GetCourtOrderRetainedLinesQuery()));
        Assert.Equal(0, (await CheckAsync()).Unresolved);
    }

    private async Task<(string? EndedAs, bool KeepsClosed)> LineAsync(Retaining order)
    {
        var line = (await OrderInDbAsync(order.OrderId)).ScopeLines.Single(l => l.RecordId == order.Kept.ArrestId);
        return (line.EndedAs, line.KeepsClosed);
    }

    /// <summary>An order that never touched a record kept closed at the time is anybody's who reads the register, as it was.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_ordinary_order_written_again_is_found_as_any(bool wasKeptClosedOnce)
    {
        var (removed, kept) = await TwoArrestsAsync();
        Guid later;
        if (wasKeptClosedOnce)
        {
            var order = await ConfirmedRetainingAsync(removed, kept);
            await CarryOutAsync(order.OrderId);
            await AskEndAsync(order);
            await ConfirmEndAsync(order);
            BackUp();
            later = await LogAsync(ofLine: null);
            await ScopedAsync(later, kept.ArrestId);
        }
        else
        {
            AsCustodian();
            BackUp();
            later = await ConfirmedAsync((CourtOrders.ArrestRecord, kept.ArrestId));
        }
        await CarryOutAsync(later);
        await EndAsync(later);
        Assert.True(await ClerkFindsAsync(later));

        await RestoreAsync();
        await CheckAsync();

        await IsGoneAsync(kept.ArrestId);
        Assert.Null((await OrderInDbAsync(later)).OfRetainedLineId);
        Assert.True(await ClerkFindsAsync(later));
    }

    /// <summary>
    /// The backup lacks an order that had not ended: the check removes what it removed and ends the first order's line, and nothing in the register tells a clerk of it.
    /// </summary>
    [Fact]
    public async Task One_that_had_not_ended_is_not_written_again_and_its_record_is_gone_all_the_same()
    {
        var (removed, kept) = await TwoArrestsAsync();
        var order = await ConfirmedRetainingAsync(removed, kept);
        await CarryOutAsync(order.OrderId);
        BackUp();
        var later = await LogAsync(order.LineId);
        await ScopedAsync(later, kept.ArrestId);
        await CarryOutAsync(later);

        await RestoreAsync();
        await CheckAsync();

        await IsGoneAsync(kept.ArrestId);
        await using var db = CreateDb();
        Assert.False(await db.CourtOrders.IgnoreQueryFilters().AnyAsync(o => o.Id == later));
        Assert.Equal((CourtOrders.EndedAsRemoved, false), await LineAsync(order));
    }
}
