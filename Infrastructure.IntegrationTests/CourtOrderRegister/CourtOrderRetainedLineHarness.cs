using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// What the tests of a record retained and closed share (roadmap 1.20 PR 7b-3; 3.3 D16, B3): an order to destroy that removes one arrest and lets the
/// agency keep another closed, confirmed by a custodian of records, with its texts read.
/// </summary>
public abstract class CourtOrderRetainedLineHarness : CourtOrderSealHarness
{
    protected const string Clause = "Paragraph 6 of the order: the agency may retain the arrest record.";
    protected const string LiftCondition = "The person is arrested or charged again for an offense of the same transaction.";
    protected const string NewCharge = "Charged on 14 March 2027 with an offense of the same transaction.";

    /// <summary>The day the retained record is looked at again in these tests: two years on.</summary>
    protected static DateOnly ReviewOn => Today.AddYears(2);

    /// <param name="Removed">The arrest the order removes.</param>
    /// <param name="Kept">The arrest it lets the agency keep closed.</param>
    /// <param name="LineId">The line of the one that is kept.</param>
    protected sealed record Retaining(Guid OrderId, Record Removed, Record Kept, Guid LineId);

    /// <summary>Two arrests of two people, neither with a text for anybody to read.</summary>
    protected async Task<(Record Removed, Record Kept)> TwoArrestsAsync()
    {
        var removed = await ArrestAsync("AR-26-RT1");
        var kept = await ArrestAsync("AR-26-RT2", "Harrowgate", "Linus", new DateTime(1988, 7, 3));
        await WithoutTextAsync(removed.IncidentId);
        await WithoutTextAsync(kept.IncidentId);
        return (removed, kept);
    }

    /// <summary>A final order to destroy with a line that removes one arrest and one that keeps the other closed. Nothing said or decided yet.</summary>
    protected async Task<Retaining> RetainingAsync(Record removed, Record kept)
    {
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, removed.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        var lineId = await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, kept.ArrestId, CourtOrders.Retain,
            Note: Clause, RetainClosed: true, Instruction: "Adviser: as the order says."));
        return new Retaining(orderId, removed, kept, lineId);
    }

    protected Task SayTermsAsync(Retaining order, DateOnly? reviewOn = null, bool noReviewDate = false) =>
        Send(new SetCourtOrderRetainedLineTermsCommand(order.OrderId, null, order.LineId, LiftCondition, noReviewDate ? null : reviewOn ?? ReviewOn, noReviewDate));

    /// <summary>Decides every field of every name on the record that is kept closed, one way (B7).</summary>
    protected async Task DecideKeptNameFieldsAsync(Retaining order, bool clear)
    {
        var read = (await Send(new GetCourtOrderNameFieldsQuery(order.OrderId, order.LineId)))!;
        if (read.Fields.Count > 0)
            await Send(new DecideCourtOrderNameFieldsCommand(order.OrderId, Guid.Parse(read.Version), order.LineId,
                read.Fields.Select(f => new CourtOrderNameFieldInput(f.NameId, f.Field, f.Digest, clear)).ToList()));
    }

    /// <summary>The order confirmed by a custodian of records, its terms said, the names' fields decided and its texts read.</summary>
    protected async Task<Retaining> ConfirmedRetainingAsync(Record removed, Record kept, bool clear = false)
    {
        AsCustodian();
        var order = await RetainingAsync(removed, kept);
        await SayTermsAsync(order);
        await DecideKeptNameFieldsAsync(order, clear);
        await ConfirmAsync(order.OrderId);
        await ReadTextsAsync(order.OrderId);
        return order;
    }

    /// <summary>The same, carried out: one arrest is gone and the other is sealed.</summary>
    protected async Task<Retaining> RetainedAsync(bool clear = false)
    {
        var (removed, kept) = await TwoArrestsAsync();
        var order = await ConfirmedRetainingAsync(removed, kept, clear);
        await CarryOutAsync(order.OrderId);
        return order;
    }

    /// <summary>What the report says from here on: a text that speaks of the person.</summary>
    protected async Task SayAsync(Guid incidentId, string text)
    {
        await using var db = CreateDb();
        await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId).ExecuteUpdateAsync(s => s.SetProperty(i => i.Description, text));
    }

    protected Task AskEndAsync(Retaining order, string endAs = CourtOrders.EndedAsLifted) =>
        Send(new EndCourtOrderRetainedLineCommand(order.OrderId, null, order.LineId, endAs, NewCharge));

    /// <summary>A second custodian of records confirms the end that waits.</summary>
    protected async Task ConfirmEndAsync(Retaining order)
    {
        var asker = Acting;
        ActAs(Supervisor, AgencyA);
        await Send(new ConfirmCourtOrderRetainedLineEndCommand(order.OrderId, Guid.Parse((await GetAsync(order.OrderId)).Version), order.LineId));
        ActAs(asker.UserId, asker.AgencyId);
    }
}
