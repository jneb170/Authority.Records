using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Evidence.Dispositions;

/// <summary>
/// A court order of the register as the basis of a disposal (roadmap 1.11, D28), where the order's own page keeps something from the caller
/// (roadmap 1.20 PR 4d-2; 1.27). The register's read permission opens the order, and its page still shows them no line on a report with a
/// victim whose name is kept from them, on an arrest that lists such a victim, or one that names a person to somebody who reads no name
/// records (<see cref="CourtOrderRules.ReadableLinesAsync"/>, the one rule of what the page shows). A disposal that names the order as its
/// basis says that the order is about each of its items. So where the page tells the caller of no line that would say so of an item, the
/// order is to them as one they may not open: not shown on the request, and, named by them, one that does not cover the item. The item's own
/// page tells of the order's hold by the same rule (<see cref="EvidenceHoldViews"/>), so the two never say two things of one item.
/// </summary>
internal static class EvidenceDispositionOrders
{
    /// <summary>
    /// Of <paramref name="orders"/>, each read as the caller may open it, those with items that they may not be told it covers, and those items.
    /// An item has the order's lines on the report it was taken in on, on any that lists it, and on the case of one. A line is told where the
    /// page shows it, or where its report is out of the caller's sight: a hold through that one names the order beside "a related report"
    /// (D24). Never one on a report with a victim whose name is kept from them, or on one sealed to them. An item with a line that is told is
    /// not among them, and neither is one with no line at all, which the order does not cover. A line on a case that is gone, which nothing
    /// can place any more, counts for every item where it is kept from them.
    /// </summary>
    /// <param name="itemsOf">For each order, the evidence items whose disposal names it, whoever sees them.</param>
    public static async Task<IReadOnlyDictionary<Guid, IReadOnlySet<Guid>>> KeptFromAsync(
        IApplicationDbContext db, ICurrentUserContext user, IReadOnlyCollection<CourtOrder> orders,
        IReadOnlyDictionary<Guid, IReadOnlyCollection<Guid>> itemsOf, CancellationToken cancellationToken)
    {
        var kept = new Dictionary<Guid, IReadOnlySet<Guid>>();
        var asked = orders.Where(o => itemsOf.TryGetValue(o.Id, out var its) && its.Count > 0 && o.ScopeLines.Count > 0).ToList();
        if (asked.Count == 0)
            return kept;
        var itemIds = asked.SelectMany(o => itemsOf[o.Id]).Distinct().ToList();
        var items = await db.EvidenceItems.AsNoTracking().Where(i => i.AgencyId == db.Access.AgencyId && itemIds.Contains(i.Id))
            .Select(i => new { i.Id, i.PropertyItemId, i.OwnerType, i.OwnerId }).ToListAsync(cancellationToken);
        var properties = items.Select(i => i.PropertyItemId).Distinct().ToList();
        var listed = (await EvidenceHoldFacts.Listed(db).Where(p => properties.Contains(p.PropertyItemId))
                .Select(p => new { p.PropertyItemId, p.OwnerType, p.OwnerId }).Distinct().ToListAsync(cancellationToken))
            .ToLookup(p => p.PropertyItemId, p => (p.OwnerType, p.OwnerId));
        var reportsOf = items.ToDictionary(i => i.Id, i => listed[i.PropertyItemId].Append((i.OwnerType, i.OwnerId)).Distinct().ToList());
        var reports = reportsOf.Values.SelectMany(r => r).Distinct().ToList();
        // Never told of, whatever the page shows of the line: a victim's report, and one sealed to them.
        var never = (await CourtOrderInvolvements.WithheldAsync(db, user, db.Access, reports, withArrests: false, cancellationToken)).ToHashSet();
        var visible = await EvidenceItemViews.VisibleReportsAsync(db, reports, cancellationToken);
        never.UnionWith(await EvidenceHoldViews.SealedToReaderAsync(db, reports.Select(r => r.OwnerId).Where(id => !visible.Contains(id)).ToList(), cancellationToken));

        foreach (var order in asked)
        {
            // A line on a case is about its report.
            var cases = order.ScopeLines.Where(l => l.RecordType == CourtOrders.CaseRecord).Select(l => l.RecordId).Distinct().ToList();
            var reportOf = await CourtOrderInvolvements.IncidentsOfAsync(db, db.Access, cases, cancellationToken);
            var readable = await CourtOrderRules.ReadableLinesAsync(db, user, db.Access, order, cancellationToken);
            var lines = order.ScopeLines.ToLookup(l => reportOf.GetValueOrDefault(l.RecordId, l.RecordId));
            var unplaced = order.ScopeLines.Any(l => l.RecordType == CourtOrders.CaseRecord && !reportOf.ContainsKey(l.RecordId) && !readable.Contains(l.Id));
            bool IsTold(Guid report) => !never.Contains(report) && (!visible.Contains(report) || lines[report].Any(l => readable.Contains(l.Id)));
            var untold = itemsOf[order.Id].Where(reportsOf.ContainsKey).Where(id =>
            {
                var on = reportsOf[id].Select(r => r.OwnerId).Where(lines.Contains).ToList();
                return (on.Count > 0 || unplaced) && !on.Exists(IsTold);
            }).ToHashSet();
            if (untold.Count > 0)
                kept[order.Id] = untold;
        }
        return kept;
    }
}
