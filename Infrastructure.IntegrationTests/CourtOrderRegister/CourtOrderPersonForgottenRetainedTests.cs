using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// A report that an order to destroy let the agency keep, and a later order that takes the person out of it (roadmap 1.20 PR 10c). What was typed of the retention can name
/// them, so it goes; the record stays as it was kept, and a custodian can still end that.
/// </summary>
public sealed class CourtOrderPersonForgottenRetainedTests : CourtOrderPersonForgottenHarness
{
    private const string Lawsuit = "Until the lawsuit of Quillfeather against the city has ended.";

    /// <summary>An order that destroys the person's arrest and keeps the report, verified: the register has forgotten them, but for the words of that line.</summary>
    private async Task<Retaining> KeepingAsync(SharedReport r, bool closed)
    {
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        var lineId = await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.Retain,
            Note: Lawsuit, RetainClosed: closed, Instruction: "Adviser: keep what Quillfeather sued over."));
        var kept = new Retaining(orderId, null!, null!, lineId);
        if (closed)
        {
            await Send(new SetCourtOrderRetainedLineTermsCommand(orderId, null, lineId, Lawsuit, ReviewOn, false));
            await DecideKeptNameFieldsAsync(kept, clear: false);
        }
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        if (closed)
            await LeaveEveryTextAsync(orderId);
        await CarryOutAsync(orderId);
        await EndAsync(orderId);
        Assert.Equal(Lawsuit, (await LineAsync(kept)).Note);
        return kept;
    }

    private async Task<CourtOrderScopeLineDto> LineAsync(Retaining kept) => (await GetAsync(kept.OrderId)).ScopeLines.Single(l => l.Id == kept.LineId);

    [Fact]
    public async Task What_was_typed_of_a_record_kept_closed_goes_and_a_custodian_can_still_end_it()
    {
        var r = await SharedReportAsync();
        var kept = await KeepingAsync(r, closed: true);
        BackUp();

        await TakenOutAsync(r.IncidentId, r.PersonId);

        await AssertSilentAsync();
        await RestoreAsync();
        Assert.Equal((0, 0), ((await CheckAsync()).Unresolved, (await CheckAsync()).Unresolved));
        await AssertSilentAsync();

        // The words of an ending are kept for the second person alone.
        await AskEndAsync(kept);
        Assert.Equal(NewCharge, (await LineAsync(kept)).Retained!.EndAuthority);
        await ConfirmEndAsync(kept);
        var ended = (await OrderInDbAsync(kept.OrderId)).ScopeLines.Single(l => l.Id == kept.LineId);
        Assert.Equal((CourtOrders.EndedAsLifted, (string?)null, false), (ended.EndedAs, ended.EndAuthority, ended.KeepsClosed));
        Assert.False((await MarksOfAsync(r.IncidentId)).HasFlag(RecordRestrictions.Sealed));

        async Task AssertSilentAsync()
        {
            var line = await LineAsync(kept);
            Assert.Equal((null, null, null, (DateOnly?)ReviewOn, (long?)r.IncidentNumber), (line.Note, line.Instruction, line.Retained!.LiftCondition, line.Retained.ReviewOn, line.RecordNumber));
            var row = await RowAsync("CourtOrderScopeLines", kept.LineId);
            Assert.DoesNotContain("Quillfeather", row, StringComparison.OrdinalIgnoreCase);
            Assert.True((await OrderInDbAsync(kept.OrderId)).ScopeLines.Single(l => l.Id == kept.LineId).KeepsClosed);
            Assert.True((await MarksOfAsync(r.IncidentId)).HasFlag(RecordRestrictions.Sealed));
        }
    }

    /// <summary>Of a record kept in ordinary use the register does not know whose it was any more: somebody who may be asked says.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_was_typed_of_a_record_kept_in_use_waits_for_somebody_to_say(bool stillOnRecord)
    {
        var r = await SharedReportAsync();
        var kept = await KeepingAsync(r, closed: false);
        var version = await VersionAsync(kept.OrderId);

        await TakenOutAsync(r.IncidentId, r.PersonId);

        Assert.True((await LineAsync(kept)).PersonToCheck);
        Assert.Equal((version, true), (await VersionAsync(kept.OrderId), await IsWaitedForAsync(kept.OrderId)));
        await AnswerAsync(kept.OrderId, stillOnRecord);
        var line = await LineAsync(kept);
        Assert.Equal((false, stillOnRecord ? Lawsuit : null, stillOnRecord), (line.PersonToCheck, line.Note, line.Instruction is not null));
        Assert.Equal(stillOnRecord, version == await VersionAsync(kept.OrderId));
    }
}
