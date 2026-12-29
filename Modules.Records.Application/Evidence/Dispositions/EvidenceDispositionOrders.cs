using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Evidence.Dispositions;

/// <summary>
/// A court order of the register as the basis of a disposal (roadmap 1.11, D28), where the order's own page keeps something from the caller
/// (roadmap 1.20 PR 4d-2; 1.27). The register's read permission opens the order, and its page still shows them no line on a report with a
/// victim whose name is kept from them, on an arrest that lists such a victim, on a record they could not open, or one that names a person to
/// somebody who reads no name records (<see cref="CourtOrderRules.ReadableLinesAsync"/>, the one rule of what the page shows). A disposal
/// that names the order as its basis says that the order is about the reports of its items. So where a line of the order on one of those
/// reports is kept from the caller, the order is to them as one they may not open: not shown on the request, and not taken as a basis from
/// them. The same rule as for an order's hold on an item (<c>EvidenceHoldViews</c>).
/// </summary>
internal static class EvidenceDispositionOrders
{
    /// <summary>
    /// Of <paramref name="orders"/>, each read as the caller may open it, those with a line that their page keeps from the caller on a report of
    /// one of the items it is asked with: the report the item was taken in on, any report that lists it, or the case of one. An order with no
    /// line on any of them is not one. A line on a case that is gone, which nothing can place any more, counts where it is kept from them.
    /// </summary>
    /// <param name="itemsOf">For each order, the evidence items whose disposal names it, whoever sees them.</param>
    public static async Task<IReadOnlySet<Guid>> KeptFromAsync(
        IApplicationDbContext db, ICurrentUserContext user, IReadOnlyCollection<CourtOrder> orders,
        IReadOnlyDictionary<Guid, IReadOnlyCollection<Guid>> itemsOf, CancellationToken cancellationToken)
    {
        var kept = new HashSet<Guid>();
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
        var withheld = await CourtOrderInvolvements.WithheldAsync(
            db, user, db.Access, reportsOf.Values.SelectMany(r => r), withArrests: false, cancellationToken);

        foreach (var order in asked)
        {
            var reports = itemsOf[order.Id].SelectMany(id => reportsOf.GetValueOrDefault(id) ?? []).Select(r => r.OwnerId).ToHashSet();
            // A line on a case is about its report.
            var cases = order.ScopeLines.Where(l => l.RecordType == CourtOrders.CaseRecord).Select(l => l.RecordId).Distinct().ToList();
            var reportOf = await CourtOrderInvolvements.IncidentsOfAsync(db, db.Access, cases, cancellationToken);
            var onThem = order.ScopeLines
                .Where(l => reports.Contains(reportOf.GetValueOrDefault(l.RecordId, l.RecordId))
                            || (l.RecordType == CourtOrders.CaseRecord && !reportOf.ContainsKey(l.RecordId)))
                .ToList();
            if (onThem.Count == 0)
                continue;
            var readable = await CourtOrderRules.ReadableLinesAsync(db, user, db.Access, order, cancellationToken);
            if (onThem.Exists(l => !readable.Contains(l.Id) || withheld.Contains(reportOf.GetValueOrDefault(l.RecordId, l.RecordId))))
                kept.Add(order.Id);
        }
        return kept;
    }
}
