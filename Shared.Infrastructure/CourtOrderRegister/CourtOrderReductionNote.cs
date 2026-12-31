using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>
/// What the carried-out journal will say of an order that the register has just reduced (roadmap 1.20 PR 10b; D28, D29), or whose person a later order took out of a
/// record (PR 10c). Without it a restored backup that has the order whole would name its person again, and nothing would know that the register had forgotten them.
/// </summary>
internal sealed class CourtOrderReductionNote
{
    private readonly CourtOrder _order;
    private readonly Guid _id;
    private readonly string _disposition;
    private readonly CourtOrderJournalContent _content;

    private CourtOrderReductionNote(CourtOrder order, Guid id, string disposition, CourtOrderJournalContent content) =>
        (_order, _id, _disposition, _content) = (order, id, disposition, content);

    /// <summary>Whether something was done to the order that the journal has to say and does not yet.</summary>
    public static bool IsNeededFor(CourtOrder order) => order is { IsReduced: true, ReductionJournalEntryId: null } || order.PersonStateToJournal;

    /// <summary>
    /// Takes down what is left of the order, and on which of its records the person is not any more. The order names each entry from here on: the caller saves after it.
    /// </summary>
    /// <param name="byUserId">Who ended the order; null where nobody is known.</param>
    public static IEnumerable<CourtOrderReductionNote> Of(CourtOrder order, Guid? byUserId, DateTime endedAtUtc)
    {
        var notes = new List<CourtOrderReductionNote>();
        if (order is { IsReduced: true, ReductionJournalEntryId: null })
        {
            var id = Guid.NewGuid();
            order.ReductionSaidBy(id);
            notes.Add(new CourtOrderReductionNote(order, id, CourtOrderJournalEntry.Reduced, CourtOrderJournalContent.OfReduction(order.Id, EndOf(order, byUserId, endedAtUtc))));
        }
        if (order.PersonStateToJournal)
        {
            var id = Guid.NewGuid();
            order.PersonStateSaidBy(id);
            notes.Add(new CourtOrderReductionNote(order, id, CourtOrderJournalEntry.PersonOut, CourtOrderJournalContent.OfPerson(order.Id, new CourtOrderJournalPerson(
                order.KindCode, LinesOf(order, l => l.IsPersonOut), LinesOf(order, l => l.IsPersonInDoubt),
                // Who verified the order, and when, is on it: it can have been before.
                order.IsPersonForgotten && !order.IsReduced ? EndOf(order, order.ClosedByUserId, order.ClosedAtUtc ?? endedAtUtc) : null))));
        }
        return notes;
    }

    private static CourtOrderJournalReduction EndOf(CourtOrder order, Guid? byUserId, DateTime endedAtUtc) => new(
        order.Year, order.Number, order.KindCode, order.Status, endedAtUtc, byUserId,
        KeptCourtReference: order.Court is not null || order.CauseNumber is not null, order.ReceivedOn,
        [.. order.Letters.OrderBy(l => l.Kind, StringComparer.Ordinal).Select(l => new CourtOrderJournalLetter(l.Kind, l.SentOn, l.Method, l.IsOfEarlierReceipt))],
        // One of a record kept closed that the check wrote again may not name its entry yet. Of an order that was never carried out nothing was done to any line,
        // and an entry that listed one would not be understood.
        order.CarriedOutAtUtc is null ? [] : LinesOf(order, l => l.JournalEntryId is not null || l is { Disposition: CourtOrders.Retain, RetainClosed: true }),
        order.OfRetainedLineId);

    private static List<Guid> LinesOf(CourtOrder order, Func<CourtOrderScopeLine, bool> which) => [.. order.ScopeLines.Where(which).Select(l => l.Id).Order()];

    public Guid OrderId => _order.Id;

    public CourtOrderJournalEntry Entry(long recordsEpoch, DateTime nowUtc) => new(
        _id, _order.JurisdictionId, _order.AgencyId, _order.Id, _order.Id, _disposition, recordsEpoch, _content, nowUtc);
}
