using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>
/// What the carried-out journal will say of an order that the register has just reduced (roadmap 1.20 PR 10b; D28, D29). Without it a restored backup that has
/// the order whole would name its person again, and nothing would know that the order had ended.
/// </summary>
internal sealed class CourtOrderReductionNote
{
    private readonly CourtOrder _order;
    private readonly CourtOrderJournalContent _content;

    private CourtOrderReductionNote(CourtOrder order, CourtOrderJournalContent content) => (_order, _content) = (order, content);

    /// <summary>Takes down what is left of the order, which names the entry from here on: the caller saves after it.</summary>
    /// <param name="byUserId">Who ended the order; null where nobody is known.</param>
    public static CourtOrderReductionNote Of(CourtOrder order, Guid? byUserId, DateTime endedAtUtc)
    {
        order.ReductionSaidBy(Guid.NewGuid());
        return new CourtOrderReductionNote(order, CourtOrderJournalContent.OfReduction(order.Id, new CourtOrderJournalReduction(
            order.Year, order.Number, order.KindCode, order.Status, endedAtUtc, byUserId,
            KeptCourtReference: order.Court is not null || order.CauseNumber is not null, order.ReceivedOn,
            [.. order.Letters.OrderBy(l => l.Kind, StringComparer.Ordinal).Select(l => new CourtOrderJournalLetter(l.Kind, l.SentOn, l.Method, l.IsOfEarlierReceipt))],
            // One of a record kept closed that the check wrote again may not name its entry yet.
            [.. order.ScopeLines.Where(l => l.JournalEntryId is not null || l is { Disposition: CourtOrders.Retain, RetainClosed: true }).Select(l => l.Id).Order()])));
    }

    public Guid OrderId => _order.Id;

    public CourtOrderJournalEntry Entry(long recordsEpoch, DateTime nowUtc) => new(
        _order.ReductionJournalEntryId!.Value, _order.JurisdictionId, _order.AgencyId, _order.Id, _order.Id, CourtOrderJournalEntry.Reduced, recordsEpoch, _content, nowUtc);
}
