using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>One line that holds a court's seal on its record now (<see cref="CourtOrderSealHolders"/>).</summary>
public sealed class CourtOrderSealHolder
{
    public Guid OrderId { get; init; }
    public Guid AgencyId { get; init; }
    public Guid LineId { get; init; }
    public Guid RecordId { get; init; }

    /// <summary>The kind of the order, and the law it cites: what a print's mark names (D33).</summary>
    public string KindCode { get; init; } = string.Empty;
    public string? Authority { get; init; }
}

/// <summary>
/// Who holds a court's seal on a record (roadmap 1.20; 3.3 amendment B11 (1)): a line that seals, of an order that seals, carried out and not lifted; or the
/// line of a record that an order to destroy lets the agency keep closed, carried out and not ended (D16, PR 7b-3). A seal comes off a record only when no
/// holder is left, so every question "does another order still seal this record" is asked here and nowhere else. A line whose record another order removed
/// holds none (B11 (4)). <see cref="CourtOrder.HoldsSeal"/> is the same rule for an order that is loaded.
/// </summary>
public static class CourtOrderSealHolders
{
    /// <summary>The lines of <paramref name="orders"/> that hold a seal now. The caller says whose orders, and which filters it looks past.</summary>
    public static IQueryable<CourtOrderSealHolder> SealHolders(this IQueryable<CourtOrder> orders) =>
        orders.Where(o => o.CarriedOutAtUtc != null)
            .SelectMany(o => o.ScopeLines, (o, l) => new { Order = o, Line = l })
            .Where(x => (x.Order.Effect == CourtOrders.Seal && x.Line.Disposition == CourtOrders.Seal && x.Line.EndedAtUtc == null && (x.Order.Lift == null || x.Order.Lift.ConfirmedAtUtc == null))
                        || (x.Line.Disposition == CourtOrders.Retain && x.Line.RetainClosed == true && x.Line.DoneAtUtc != null && x.Line.EndedAtUtc == null))
            .Select(x => new CourtOrderSealHolder
            {
                OrderId = x.Order.Id, AgencyId = x.Order.AgencyId, LineId = x.Line.Id, RecordId = x.Line.RecordId, KindCode = x.Order.KindCode,
                Authority = x.Order.Authority,
            });

    /// <summary>Those of <paramref name="orders"/> with a line that holds a seal now.</summary>
    public static IQueryable<CourtOrder> WhereHoldsSeal(this IQueryable<CourtOrder> orders) =>
        orders.Where(o => o.CarriedOutAtUtc != null
                          && ((o.Effect == CourtOrders.Seal && (o.Lift == null || o.Lift.ConfirmedAtUtc == null)
                                  && o.ScopeLines.Any(l => l.Disposition == CourtOrders.Seal && l.EndedAtUtc == null))
                              || o.ScopeLines.Any(l => l.Disposition == CourtOrders.Retain && l.RetainClosed == true && l.DoneAtUtc != null && l.EndedAtUtc == null)));

    /// <summary>
    /// The holders but the one whose seal is coming off: every line of <paramref name="orderId"/> when the order is lifted whole, or the one line
    /// <paramref name="onlyLine"/> when a retained line ends, whose order's other lines go on holding theirs.
    /// </summary>
    public static IQueryable<CourtOrderSealHolder> Except(this IQueryable<CourtOrderSealHolder> holders, Guid orderId, Guid? onlyLine) =>
        onlyLine is { } line ? holders.Where(h => h.LineId != line) : holders.Where(h => h.OrderId != orderId);
}
