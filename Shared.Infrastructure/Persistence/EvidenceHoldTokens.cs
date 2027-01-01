using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Roadmap 1.11, D9 and D11: a save that starts a hold on evidence, whether someone places it or a record gives it, writes the
/// concurrency token of every active evidence item it reaches, in the same save. A disposition (PR 5a) reads its items, then their
/// holds, then saves: one that read the holds before this save finds its item's token moved and fails, one that reads them after it
/// sees the hold. So does an ordinary custody act at the same moment, which is read again and retried.
/// </summary>
/// <remarks>
/// <para>
/// Here and not in each handler, so that no way of reopening a report can be forgotten. What starts a hold: a hold placed; an incident
/// made a draft or opened again, an incident, arrest or citation voided or restored; an item listed on a report; an arrest or citation
/// linked to an incident; a case opened or reopened; a filing sent to the prosecutor; a court order's line that removes or
/// obliterates a record, or its order opened again; what was answered of evidence on an order, once it no longer leaves an item to another
/// order (roadmap 1.20 PR 10e-1); a prosecution's conclusion, which may be one recorded again with an earlier day.
/// What only ends one (a lift, another release, a report closed) writes nothing: a disposition that saw the hold was refused.
/// </para>
/// <para>
/// It may reach items the change does not hold, never fewer: the holds themselves are read by <c>EvidenceHoldFacts</c>. Read past
/// every query filter, as the save may be the system's, and nothing read is shown.
/// </para>
/// </remarks>
internal static class EvidenceHoldTokens
{
    /// <returns>The items reached, for <see cref="EvidenceDispositionMarks"/>.</returns>
    public static async Task<IReadOnlySet<Guid>> ApplyAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var starts = Collect(db.ChangeTracker);
        var reached = await ReachAsync(db, starts, cancellationToken);
        foreach (var (order, again) in starts.NoLongerLeft)
        {
            var items = (await ReachAsync(db, again, cancellationToken)).Where(id => !order.LeavesEvidence(id)).ToList();
            // A request on the order's own basis it never held, so nothing starts there and what was approved stands.
            var own = items.Count == 0 ? [] : await db.Set<EvidenceDispositionItem>().IgnoreQueryFilters().AsNoTracking()
                .Where(i => i.State == EvidenceDispositionItemState.Open && items.Contains(i.EvidenceItemId)
                    && db.Set<EvidenceDispositionRequest>().IgnoreQueryFilters().Any(r => r.Id == i.EvidenceDispositionRequestId
                        && r.TermsVersions.Any(t => t.Version == r.TermsVersion && t.CourtOrderId == order.Id)))
                .Select(i => i.EvidenceItemId).ToListAsync(cancellationToken);
            reached.UnionWith(items.Except(own));
        }
        return reached;
    }

    /// <summary>The active evidence items that what starts here reaches, each with its concurrency token written.</summary>
    private static async Task<HashSet<Guid>> ReachAsync(AppDbContext db, Starts starts, CancellationToken cancellationToken)
    {
        var reached = new HashSet<Guid>();
        if (!starts.Any)
            return reached;

        // A case's order lines and an order opened again lead to the records themselves.
        if (starts.Orders.Count > 0)
        {
            var orders = starts.Orders;
            foreach (var line in await db.Set<CourtOrder>().IgnoreQueryFilters().AsNoTracking()
                         .Where(o => orders.Contains(o.Id))
                         .SelectMany(o => o.ScopeLines
                             .Where(l => l.Disposition == CourtOrders.Remove || l.Disposition == CourtOrders.Obliterate)
                             .Select(l => new { l.RecordType, l.RecordId }))
                         .ToListAsync(cancellationToken))
                starts.AddRecord(line.RecordType, line.RecordId);
        }
        if (starts.Cases.Count > 0)
        {
            var cases = starts.Cases;
            starts.Incidents.UnionWith(await db.Set<Case>().IgnoreQueryFilters().AsNoTracking()
                .Where(c => cases.Contains(c.Id)).Select(c => c.IncidentId).ToListAsync(cancellationToken));
        }

        // A filing holds what is on its incident, and an arrest it names need no longer be linked to that one.
        if (starts.Prosecutions.Count > 0)
        {
            var arrests = starts.Prosecutions;
            starts.Incidents.UnionWith(await db.Set<CaseFiling>().IgnoreQueryFilters().AsNoTracking()
                .Where(f => f.ArrestId != null && arrests.Contains(f.ArrestId.Value)).Select(f => f.IncidentId).ToListAsync(cancellationToken));
        }

        // A prosecution reaches the items on the incidents its arrest or citation is linked to, and what an incident gives those on
        // the arrests and citations linked to it.
        starts.Reports.UnionWith(starts.Incidents);
        starts.Reports.UnionWith(starts.Prosecutions);
        if (starts.Prosecutions.Count > 0)
        {
            var prosecutions = starts.Prosecutions;
            starts.Reports.UnionWith(await db.Set<IncidentArrestLink>().IgnoreQueryFilters().AsNoTracking()
                .Where(l => prosecutions.Contains(l.ArrestId)).Select(l => l.IncidentId).ToListAsync(cancellationToken));
            starts.Reports.UnionWith(await db.Set<IncidentCitationLink>().IgnoreQueryFilters().AsNoTracking()
                .Where(l => prosecutions.Contains(l.CitationId)).Select(l => l.IncidentId).ToListAsync(cancellationToken));
        }
        if (starts.Incidents.Count > 0)
        {
            var incidents = starts.Incidents;
            starts.Reports.UnionWith(await db.Set<IncidentArrestLink>().IgnoreQueryFilters().AsNoTracking()
                .Where(l => incidents.Contains(l.IncidentId)).Select(l => l.ArrestId).ToListAsync(cancellationToken));
            starts.Reports.UnionWith(await db.Set<IncidentCitationLink>().IgnoreQueryFilters().AsNoTracking()
                .Where(l => incidents.Contains(l.IncidentId)).Select(l => l.CitationId).ToListAsync(cancellationToken));
        }
        if (starts.Reports.Count > 0)
        {
            var reports = starts.Reports;
            foreach (var entry in await db.Set<PropertyInvolvement>().IgnoreQueryFilters().AsNoTracking()
                         .Where(p => reports.Contains(p.OwnerId))
                         .Select(p => new { p.AgencyId, p.PropertyItemId })
                         .Distinct()
                         .ToListAsync(cancellationToken))
                starts.PropertyItems.Add((entry.AgencyId, entry.PropertyItemId));
        }

        var items = starts.Items;
        var property = starts.PropertyItems.Select(p => p.ItemId).Distinct().ToList();
        if (items.Count == 0 && property.Count == 0)
            return reached;
        // Tracked: an item the caller has already read keeps the token it read, so a change since then is a conflict.
        foreach (var item in await db.Set<EvidenceItem>().IgnoreQueryFilters()
                     .Where(i => i.Status != EvidenceStatus.Disposed && (items.Contains(i.Id) || property.Contains(i.PropertyItemId)))
                     .ToListAsync(cancellationToken))
        {
            if (!items.Contains(item.Id) && !starts.PropertyItems.Contains((item.AgencyId, item.PropertyItemId)))
                continue;
            db.TouchConcurrencyToken(item);
            reached.Add(item.Id);
        }
        return reached;
    }

    private static Starts Collect(ChangeTracker tracker)
    {
        var starts = new Starts();
        foreach (var entry in tracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified))
                continue;
            switch (entry.Entity)
            {
                case EvidenceHold hold when entry.State == EntityState.Added:
                    if (hold.EvidenceItemId is { } itemId)
                        starts.Items.Add(itemId);
                    else if (hold.OwnerId is { } reportId)
                        starts.Reports.Add(reportId);
                    break;
                // Recorded again with an earlier day, it holds what the one before it let go.
                case EvidenceHoldRelease { Kind: EvidenceHoldReleaseKind.ProsecutionConcluded, OwnerId: { } concludedId } concluded when entry.State == EntityState.Added:
                    (concluded.OwnerType == InvolvementOwnerTypes.Incident ? starts.Incidents : starts.Prosecutions).Add(concludedId);
                    break;
                // A new report lists nothing yet: what is added to it is the entry below.
                case Incident incident when StatusMovedTo(entry, incident.Status, RecordStatus.Draft, RecordStatus.Open, RecordStatus.Voided) || Restored(entry):
                    starts.Incidents.Add(incident.Id);
                    break;
                case Arrest arrest when StatusMovedTo(entry, arrest.Status, RecordStatus.Voided) || Restored(entry):
                    starts.Prosecutions.Add(arrest.Id);
                    break;
                case Citation citation when StatusMovedTo(entry, citation.Status, RecordStatus.Voided) || Restored(entry):
                    starts.Prosecutions.Add(citation.Id);
                    break;
                case PropertyInvolvement listed when entry.State == EntityState.Added || Restored(entry):
                    starts.PropertyItems.Add((listed.AgencyId, listed.PropertyItemId));
                    break;
                case IncidentArrestLink arrestLink when entry.State == EntityState.Added || Restored(entry):
                    starts.Reports.UnionWith([arrestLink.IncidentId, arrestLink.ArrestId]);
                    break;
                case IncidentCitationLink citationLink when entry.State == EntityState.Added || Restored(entry):
                    starts.Reports.UnionWith([citationLink.IncidentId, citationLink.CitationId]);
                    break;
                case Case opened when opened.Status != CaseStatus.Closed
                                      && (entry.State == EntityState.Added || Was<CaseStatus>(entry, nameof(Case.Status)) == CaseStatus.Closed || Restored(entry)):
                    starts.Incidents.Add(opened.IncidentId);
                    break;
                case CaseFiling filing when Sent(filing.Status) && (entry.State == EntityState.Added || !Sent(Was<string>(entry, nameof(CaseFiling.Status)))):
                    starts.Incidents.Add(filing.IncidentId);
                    if (filing.ArrestId is { } arrestId)
                        starts.Prosecutions.Add(arrestId);
                    break;
                case CourtOrderScopeLine line when Destroys(line.Disposition)
                                                   && (entry.State == EntityState.Added || !Destroys(Was<string>(entry, nameof(CourtOrderScopeLine.Disposition)))):
                    starts.AddRecord(line.RecordType, line.RecordId);
                    break;
                case CourtOrder order when entry.State == EntityState.Modified && order.IsOpen && !CourtOrders.IsOpen(Was<string>(entry, nameof(CourtOrder.Status))!):
                    starts.Orders.Add(order.Id);
                    break;
                // Answered otherwise, or asked again after a correction: it holds what it left to another order until now.
                case CourtOrder order when entry.State == EntityState.Modified && order.IsOpen:
                    var (answer, left) = (Was<string>(entry, nameof(CourtOrder.EvidenceAnswer)), Was<string>(entry, nameof(CourtOrder.EvidenceLeftItemIds)));
                    var again = new Starts();
                    if (answer == CourtOrders.EvidenceNotDirected && order.EvidenceAnswer != answer)
                        again.Orders.Add(order.Id);
                    else if (left is not null)
                        again.Items.UnionWith(CourtOrder.LeftItems(left).Where(id => !order.LeavesEvidence(id)));
                    if (again.Any)
                        starts.NoLongerLeft.Add((order, again));
                    break;
            }
        }
        return starts;
    }

    private static bool Sent(string? filingStatus) => filingStatus is not (null or CaseFilings.Draft or CaseFilings.Discarded);

    private static bool Destroys(string? disposition) => disposition is CourtOrders.Remove or CourtOrders.Obliterate;

    private static T? Was<T>(EntityEntry entry, string property) => (T?)entry.Property(property).OriginalValue;

    private static bool StatusMovedTo(EntityEntry entry, RecordStatus now, params RecordStatus[] starting) =>
        entry.State == EntityState.Modified && starting.Contains(now) && Was<RecordStatus>(entry, nameof(Incident.Status)) != now;

    /// <summary>Deleted before this save and not after it: what it recorded counts again.</summary>
    private static bool Restored(EntityEntry entry) =>
        entry.State == EntityState.Modified && entry.Entity is AggregateRoot { IsDeleted: false } && Was<bool>(entry, nameof(AggregateRoot.IsDeleted));

    private sealed class Starts
    {
        /// <summary>Evidence items held by name.</summary>
        public HashSet<Guid> Items { get; } = [];

        /// <summary>Reports whose own items are reached.</summary>
        public HashSet<Guid> Reports { get; } = [];

        /// <summary>Incidents whose items are reached, and those of the arrests and citations linked to them.</summary>
        public HashSet<Guid> Incidents { get; } = [];

        /// <summary>Arrests and citations whose items are reached, and those of the incidents they are linked to or filed for.</summary>
        public HashSet<Guid> Prosecutions { get; } = [];

        public HashSet<Guid> Cases { get; } = [];
        public HashSet<Guid> Orders { get; } = [];
        public HashSet<(Guid AgencyId, Guid ItemId)> PropertyItems { get; } = [];

        /// <summary>Orders that left evidence to another order and do so no longer, each with what it holds again.</summary>
        public List<(CourtOrder Order, Starts Again)> NoLongerLeft { get; } = [];

        public bool Any => Items.Count + Reports.Count + Incidents.Count + Prosecutions.Count + Cases.Count + Orders.Count + PropertyItems.Count > 0;

        public void AddRecord(string recordType, Guid recordId)
        {
            switch (recordType)
            {
                case CourtOrders.CaseRecord:
                    Cases.Add(recordId);
                    break;
                case CourtOrders.ArrestRecord or CourtOrders.CitationRecord or CourtOrders.IncidentRecord:
                    Reports.Add(recordId);
                    break;
            }
        }
    }
}
