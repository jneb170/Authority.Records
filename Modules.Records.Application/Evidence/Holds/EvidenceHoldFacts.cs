using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.Evidence.Holds;

/// <summary>The kind of record a derived hold comes from.</summary>
internal enum EvidenceHoldSource
{
    Incident = 0,
    Arrest = 1,
    Citation = 2,
}

/// <summary>
/// One hold over an item (roadmap 1.11, D11): a hold someone placed, or one the records give. It says which record gives it whatever the
/// caller may see, so it decides; what a reader is told of it is <see cref="EvidenceHoldViews"/>'s to say (D24).
/// </summary>
/// <param name="Placed">The hold's own row; null for a derived hold.</param>
/// <param name="SourceType">The report a derived hold comes from, or that a placed hold is on; null for one on the item itself.</param>
/// <param name="CourtOrderId">The order of the register that holds it, which a disposition may name as its basis (D28).</param>
/// <param name="ListedOn">
/// The reports that list the item and through which the source holds it: the source itself, or those it is linked to. Naming the source
/// tells of the link, so it takes sight of one of them too (<see cref="EvidenceHoldViews"/>).
/// </param>
internal sealed record EvidenceHoldFact(
    EvidenceHoldReason Reason, bool IsDerived, EvidenceHold? Placed, string? SourceType, Guid? SourceId, Guid? CourtOrderId,
    IReadOnlyList<(string OwnerType, Guid OwnerId)> ListedOn)
{
    /// <summary>A hold someone placed, on an item or on a report that lists it.</summary>
    public static EvidenceHoldFact Of(EvidenceHold hold) => new(hold.Reason, false, hold, hold.OwnerType, hold.OwnerId, null,
        hold.OwnerType is { } type ? [(type, hold.OwnerId!.Value)] : []);
}

/// <summary>
/// The holds over evidence (roadmap 1.11, D11), read past everything the caller may or may not see: every report and case of the
/// agency counts, and an open order of the register whoever may read it. The one definition of each derived hold: an item's holds, the
/// list's "on hold" filter and the check a disposition makes (PR 5a) all come from <see cref="Derived"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>A disposition reads its items first, then their holds, then saves.</b> A save that starts a hold moves the concurrency token of
/// every active item it reaches (<c>EvidenceHoldTokens</c>, which must know every way a hold here can start), so holds read before it
/// are never acted on after it.
/// </para>
/// <para>
/// A report here is one of the agency that lists the item, in any role; the incidents "on" it are itself, or those an arrest or
/// citation is linked to (D11). A deleted report holds nothing: one that lists an item in evidence cannot be deleted (D26).
/// </para>
/// <para>
/// <c>ReadToDecide</c> switches the soft-delete and visibility filters off for the whole query it is part of, not for its own records alone, so
/// everything read here says <c>!IsDeleted</c> itself.
/// </para>
/// </remarks>
internal static class EvidenceHoldFacts
{
    /// <summary>One derived hold over a property item, flat so that every kind reads as one query on SQLite and PostgreSQL alike.</summary>
    internal sealed class DerivedHold
    {
        public Guid PropertyItemId { get; init; }
        public EvidenceHoldReason Reason { get; init; }
        public EvidenceHoldSource SourceType { get; init; }
        public Guid SourceId { get; init; }

        /// <summary>
        /// The order that gives a <see cref="EvidenceHoldReason.CourtOrder"/> hold, and the arrest of a filing that a court's seal took with it
        /// (<see cref="ToldOf"/>); the source again for any other.
        /// </summary>
        public Guid CauseId { get; init; }

        /// <summary>The report that lists the item: the source, or one linked to it.</summary>
        public string ListedOnType { get; init; } = string.Empty;
        public Guid ListedOnId { get; init; }

        /// <summary>
        /// The report a reader is told the hold of. A filing whose arrest a court sealed goes with it (roadmap 1.20; 3.3 B15 g): its hold is told as the
        /// arrest's, so that whoever the seal is closed to reads a legal hold and not a prosecution of a report whose case lists none
        /// (EvidenceHoldViews). What decides by the hold, and does not tell of it, asks the source, which stays the incident: what a removal or the end of a
        /// link would let go is the same after a seal as before it (<see cref="ThroughLinksAsync"/>, CourtOrderEvidence).
        /// </summary>
        public (EvidenceHoldSource Type, Guid Id) ToldOf() =>
            Reason == EvidenceHoldReason.ProsecutionPending && CauseId != SourceId ? (EvidenceHoldSource.Arrest, CauseId) : (SourceType, SourceId);
    }

    /// <summary>A report on a property item, and the report that lists the item through which it is: itself, or one linked to it.</summary>
    internal sealed class ReportOnItem
    {
        public Guid PropertyItemId { get; init; }
        public Guid ReportId { get; init; }
        public string OwnerType { get; init; } = string.Empty;
        public Guid OwnerId { get; init; }
    }

    /// <summary>
    /// The reports on the property items of <paramref name="listed"/> (D11). The incidents: those that list one, and those an arrest or
    /// citation that lists it is linked to. The arrests and citations: those that list one, and those linked to an incident that does.
    /// </summary>
    internal static (IQueryable<ReportOnItem> Incidents, IQueryable<ReportOnItem> Arrests, IQueryable<ReportOnItem> Citations) On(
        IApplicationDbContext db, IQueryable<PropertyInvolvement> listed)
    {
        var arrestLinks = db.IncidentArrestLinks.Where(l => !l.IsDeleted);
        var citationLinks = db.IncidentCitationLinks.Where(l => !l.IsDeleted);
        IQueryable<ReportOnItem> Listing(string ownerType) => listed.Where(p => p.OwnerType == ownerType)
            .Select(p => new ReportOnItem { PropertyItemId = p.PropertyItemId, ReportId = p.OwnerId, OwnerType = p.OwnerType, OwnerId = p.OwnerId });
        var onIncidents = Listing(InvolvementOwnerTypes.Incident);
        var onArrests = Listing(InvolvementOwnerTypes.Arrest);
        var onCitations = Listing(InvolvementOwnerTypes.Citation);
        return (
            onIncidents
                .Concat(onArrests.Join(arrestLinks, p => p.OwnerId, l => l.ArrestId,
                    (p, l) => new ReportOnItem { PropertyItemId = p.PropertyItemId, ReportId = l.IncidentId, OwnerType = p.OwnerType, OwnerId = p.OwnerId }))
                .Concat(onCitations.Join(citationLinks, p => p.OwnerId, l => l.CitationId,
                    (p, l) => new ReportOnItem { PropertyItemId = p.PropertyItemId, ReportId = l.IncidentId, OwnerType = p.OwnerType, OwnerId = p.OwnerId })),
            onArrests.Concat(onIncidents.Join(arrestLinks, p => p.OwnerId, l => l.IncidentId,
                (p, l) => new ReportOnItem { PropertyItemId = p.PropertyItemId, ReportId = l.ArrestId, OwnerType = p.OwnerType, OwnerId = p.OwnerId })),
            onCitations.Concat(onIncidents.Join(citationLinks, p => p.OwnerId, l => l.IncidentId,
                (p, l) => new ReportOnItem { PropertyItemId = p.PropertyItemId, ReportId = l.CitationId, OwnerType = p.OwnerType, OwnerId = p.OwnerId })));
    }

    /// <summary>
    /// The derived holds over the property items of <paramref name="listed"/>, the agency's entries of property on reports
    /// (<see cref="Listed"/>), one row per hold, report that gives it and report that lists the item.
    /// </summary>
    /// <param name="withoutFilings">Filings read as if they were not there: what would still hold once they are gone (<see cref="ByFilingsAloneAsync"/>).</param>
    internal static IQueryable<DerivedHold> Derived(
        IApplicationDbContext db, IQueryable<PropertyInvolvement> listed, IReadOnlyCollection<Guid>? withoutFilings = null)
    {
        var access = db.Access;
        var incidents = db.Incidents.ReadToDecide(access).Where(i => !i.IsDeleted);
        var cases = db.Cases.ReadToDecide(access).Where(c => !c.IsDeleted);
        var orders = db.CourtOrders.ReadToDecide(access).Where(o => !o.IsDeleted && CourtOrders.OpenStatuses.Contains(o.Status));

        var onIncidents = listed.Where(p => p.OwnerType == InvolvementOwnerTypes.Incident);
        var onArrests = listed.Where(p => p.OwnerType == InvolvementOwnerTypes.Arrest);
        var onCitations = listed.Where(p => p.OwnerType == InvolvementOwnerTypes.Citation);

        var (incidentsOf, arrestsOf, citationsOf) = On(db, listed);

        var reportOpen = incidentsOf
            .Join(incidents.Where(i => i.Status == RecordStatus.Draft || i.Status == RecordStatus.Open), p => p.ReportId, i => i.Id,
                (p, i) => new DerivedHold
                {
                    PropertyItemId = p.PropertyItemId, Reason = EvidenceHoldReason.ReportOpen,
                    SourceType = EvidenceHoldSource.Incident, SourceId = i.Id, CauseId = i.Id,
                    ListedOnType = p.OwnerType, ListedOnId = p.OwnerId,
                });

        var incidentVoided = onIncidents
            .Join(VoidedIncidents(db), p => p.OwnerId, i => i.Id,
                (p, i) => new DerivedHold
                {
                    PropertyItemId = p.PropertyItemId, Reason = EvidenceHoldReason.ReportVoided,
                    SourceType = EvidenceHoldSource.Incident, SourceId = i.Id, CauseId = i.Id,
                    ListedOnType = p.OwnerType, ListedOnId = p.OwnerId,
                });
        var arrestVoided = onArrests
            .Join(VoidedArrests(db), p => p.OwnerId, a => a.Id,
                (p, a) => new DerivedHold
                {
                    PropertyItemId = p.PropertyItemId, Reason = EvidenceHoldReason.ReportVoided,
                    SourceType = EvidenceHoldSource.Arrest, SourceId = a.Id, CauseId = a.Id,
                    ListedOnType = p.OwnerType, ListedOnId = p.OwnerId,
                });
        var citationVoided = onCitations
            .Join(VoidedCitations(db), p => p.OwnerId, c => c.Id,
                (p, c) => new DerivedHold
                {
                    PropertyItemId = p.PropertyItemId, Reason = EvidenceHoldReason.ReportVoided,
                    SourceType = EvidenceHoldSource.Citation, SourceId = c.Id, CauseId = c.Id,
                    ListedOnType = p.OwnerType, ListedOnId = p.OwnerId,
                });

        // A case is closed or it holds: a suspended one can be taken up again.
        var caseOpen = incidentsOf
            .Join(cases.Where(c => c.Status != CaseStatus.Closed), p => p.ReportId, c => c.IncidentId,
                (p, c) => new DerivedHold
                {
                    PropertyItemId = p.PropertyItemId, Reason = EvidenceHoldReason.CaseOpen,
                    SourceType = EvidenceHoldSource.Incident, SourceId = c.IncidentId, CauseId = c.IncidentId,
                    ListedOnType = p.OwnerType, ListedOnId = p.OwnerId,
                });

        var arrestPending = arrestsOf
            .Join(PendingArrests(db, withoutFilings), p => p.ReportId, a => a.Id,
                (p, a) => new DerivedHold
                {
                    PropertyItemId = p.PropertyItemId, Reason = EvidenceHoldReason.ProsecutionPending,
                    SourceType = EvidenceHoldSource.Arrest, SourceId = a.Id, CauseId = a.Id,
                    ListedOnType = p.OwnerType, ListedOnId = p.OwnerId,
                });
        var citationPending = citationsOf
            .Join(PendingCitations(db), p => p.ReportId, c => c.Id,
                (p, c) => new DerivedHold
                {
                    PropertyItemId = p.PropertyItemId, Reason = EvidenceHoldReason.ProsecutionPending,
                    SourceType = EvidenceHoldSource.Citation, SourceId = c.Id, CauseId = c.Id,
                    ListedOnType = p.OwnerType, ListedOnId = p.OwnerId,
                });
        // A filing whose arrest a court sealed goes with it: the hold stands, the incident's, and its cause is that arrest (DerivedHold.ToldOf).
        var sealedRecords = SealedRecords.Ids(db);
        var filed = incidentsOf
            .Join(PendingFilings(db, withoutFilings).Select(f => new { f.IncidentId, SealedArrestId = f.ArrestId != null && sealedRecords.Contains(f.ArrestId.Value) ? f.ArrestId : null }),
                p => p.ReportId, f => f.IncidentId,
                (p, f) => new DerivedHold
                {
                    PropertyItemId = p.PropertyItemId, Reason = EvidenceHoldReason.ProsecutionPending,
                    SourceType = EvidenceHoldSource.Incident, SourceId = f.IncidentId, CauseId = f.SealedArrestId ?? f.IncidentId,
                    ListedOnType = p.OwnerType, ListedOnId = p.OwnerId,
                });

        // An order that will remove or obliterate a report the item is on, or the case of an incident it is on.
        var lines = orders.SelectMany(o => o.ScopeLines.Where(l => l.Disposition == CourtOrders.Remove || l.Disposition == CourtOrders.Obliterate),
            (o, l) => new { OrderId = o.Id, l.RecordType, l.RecordId });
        var incidentOrdered = onIncidents
            .Join(lines.Where(l => l.RecordType == CourtOrders.IncidentRecord), p => p.OwnerId, l => l.RecordId,
                (p, l) => new DerivedHold
                {
                    PropertyItemId = p.PropertyItemId, Reason = EvidenceHoldReason.CourtOrder,
                    SourceType = EvidenceHoldSource.Incident, SourceId = l.RecordId, CauseId = l.OrderId,
                    ListedOnType = p.OwnerType, ListedOnId = p.OwnerId,
                });
        var arrestOrdered = onArrests
            .Join(lines.Where(l => l.RecordType == CourtOrders.ArrestRecord), p => p.OwnerId, l => l.RecordId,
                (p, l) => new DerivedHold
                {
                    PropertyItemId = p.PropertyItemId, Reason = EvidenceHoldReason.CourtOrder,
                    SourceType = EvidenceHoldSource.Arrest, SourceId = l.RecordId, CauseId = l.OrderId,
                    ListedOnType = p.OwnerType, ListedOnId = p.OwnerId,
                });
        var citationOrdered = onCitations
            .Join(lines.Where(l => l.RecordType == CourtOrders.CitationRecord), p => p.OwnerId, l => l.RecordId,
                (p, l) => new DerivedHold
                {
                    PropertyItemId = p.PropertyItemId, Reason = EvidenceHoldReason.CourtOrder,
                    SourceType = EvidenceHoldSource.Citation, SourceId = l.RecordId, CauseId = l.OrderId,
                    ListedOnType = p.OwnerType, ListedOnId = p.OwnerId,
                });
        var caseOrdered = onIncidents
            .Join(cases, p => p.OwnerId, c => c.IncidentId, (p, c) => new { p.PropertyItemId, c.IncidentId, CaseId = c.Id, p.OwnerType, p.OwnerId })
            .Join(lines.Where(l => l.RecordType == CourtOrders.CaseRecord), c => c.CaseId, l => l.RecordId,
                (c, l) => new DerivedHold
                {
                    PropertyItemId = c.PropertyItemId, Reason = EvidenceHoldReason.CourtOrder,
                    SourceType = EvidenceHoldSource.Incident, SourceId = c.IncidentId, CauseId = l.OrderId,
                    ListedOnType = c.OwnerType, ListedOnId = c.OwnerId,
                });

        return reportOpen.Concat(incidentVoided).Concat(arrestVoided).Concat(citationVoided).Concat(caseOpen)
            .Concat(arrestPending).Concat(citationPending).Concat(filed)
            .Concat(incidentOrdered).Concat(arrestOrdered).Concat(citationOrdered).Concat(caseOrdered);
    }

    // ---- What gives a hold until someone releases it, for the holds above and for a report's own state (OnReportAsync) ----

    internal static IQueryable<EvidenceHoldRelease> Releases(IApplicationDbContext db, EvidenceHoldReleaseKind kind) =>
        db.EvidenceHoldReleases.Where(r => r.AgencyId == db.Access.AgencyId && r.Kind == kind);

    /// <summary>
    /// What counts of the conclusions recorded: on each report the last one recorded, so that one recorded again puts a wrong day right,
    /// also where that holds what the wrong one let go.
    /// </summary>
    internal static IQueryable<EvidenceHoldRelease> Conclusions(IApplicationDbContext db)
    {
        var all = Releases(db, EvidenceHoldReleaseKind.ProsecutionConcluded);
        return all.Where(r => !all.Any(later => later.OwnerId == r.OwnerId && later.RecordedAtUtc > r.RecordedAtUtc));
    }

    private static IQueryable<Incident> VoidedIncidents(IApplicationDbContext db)
    {
        var released = Releases(db, EvidenceHoldReleaseKind.VoidedReport);
        return db.Incidents.ReadToDecide(db.Access).Where(i => !i.IsDeleted && i.Status == RecordStatus.Voided && !released.Any(r => r.OwnerId == i.Id));
    }

    private static IQueryable<Arrest> VoidedArrests(IApplicationDbContext db)
    {
        var released = Releases(db, EvidenceHoldReleaseKind.VoidedReport);
        return db.Arrests.ReadToDecide(db.Access).Where(a => !a.IsDeleted && a.Status == RecordStatus.Voided && !released.Any(r => r.OwnerId == a.Id));
    }

    private static IQueryable<Citation> VoidedCitations(IApplicationDbContext db)
    {
        var released = Releases(db, EvidenceHoldReleaseKind.VoidedReport);
        return db.Citations.ReadToDecide(db.Access).Where(c => !c.IsDeleted && c.Status == RecordStatus.Voided && !released.Any(r => r.OwnerId == c.Id));
    }

    /// <summary>What went to the prosecutor on a case of the agency: a draft never did.</summary>
    internal static IQueryable<CaseFiling> SentFilings(IApplicationDbContext db, IReadOnlyCollection<Guid>? without = null)
    {
        var cases = db.Cases.ReadToDecide(db.Access).Where(c => !c.IsDeleted);
        var sent = db.CaseFilings.Where(f => !f.IsDeleted && f.AgencyId == db.Access.AgencyId && f.Status != CaseFilings.Draft && f.Status != CaseFilings.Discarded
                                             && cases.Any(c => c.Id == f.CaseId));
        return without is null ? sent : sent.Where(f => !without.Contains(f.Id));
    }

    /// <summary>
    /// Arrests whose prosecution nobody recorded as concluded: every arrest is one until then, a voided one included, since voiding a
    /// report does not end a prosecution (D11). A filing sent for the arrest after the day it concluded starts it again.
    /// </summary>
    private static IQueryable<Arrest> PendingArrests(IApplicationDbContext db, IReadOnlyCollection<Guid>? withoutFilings = null)
    {
        var concluded = Conclusions(db);
        var filings = SentFilings(db, withoutFilings);
        return db.Arrests.ReadToDecide(db.Access).Where(a => !a.IsDeleted
            && !concluded.Any(r => r.OwnerId == a.Id && !filings.Any(f => f.ArrestId == a.Id && (f.FiledAtUtc ?? f.DraftedAtUtc) > r.CoversFilingsUntilUtc)));
    }

    private static IQueryable<Citation> PendingCitations(IApplicationDbContext db)
    {
        var concluded = Conclusions(db);
        return db.Citations.ReadToDecide(db.Access).Where(c => !c.IsDeleted && !concluded.Any(r => r.OwnerId == c.Id));
    }

    /// <summary>
    /// Filings whose prosecution nobody recorded as concluded, on the day they were sent or later, for the incident or for the arrest
    /// they name.
    /// </summary>
    private static IQueryable<CaseFiling> PendingFilings(IApplicationDbContext db, IReadOnlyCollection<Guid>? without = null)
    {
        var concluded = Conclusions(db);
        return SentFilings(db, without).Where(f => !concluded.Any(r =>
            (r.OwnerId == f.IncidentId || r.OwnerId == f.ArrestId) && r.CoversFilingsUntilUtc >= (f.FiledAtUtc ?? f.DraftedAtUtc)));
    }

    /// <summary>
    /// Whether any of these reports leads to a prosecution nobody recorded as concluded, by the rules above, for the retention of the reports
    /// themselves (roadmap 1.20R, D12). Decided from every record, whoever asks.
    /// </summary>
    internal static async Task<bool> AnyProsecutionPendingAsync(IApplicationDbContext db,
        IReadOnlyCollection<Guid> incidentIds, IReadOnlyCollection<Guid> arrestIds, IReadOnlyCollection<Guid> citationIds, CancellationToken cancellationToken) =>
        await PendingArrests(db).AnyAsync(a => arrestIds.Contains(a.Id), cancellationToken)
        || await PendingCitations(db).AnyAsync(c => citationIds.Contains(c.Id), cancellationToken)
        || await PendingFilings(db).AnyAsync(f => incidentIds.Contains(f.IncidentId), cancellationToken);

    /// <summary>The agency's entries of property on its reports, in any role; one taken off its report is deleted.</summary>
    internal static IQueryable<PropertyInvolvement> Listed(IApplicationDbContext db) =>
        db.PropertyInvolvements.AsNoTracking().Where(p => !p.IsDeleted && p.AgencyId == db.Access.AgencyId);

    /// <summary>The agency's holds someone placed that nobody has lifted.</summary>
    internal static IQueryable<EvidenceHold> InForce(IApplicationDbContext db) =>
        db.EvidenceHolds.AsNoTracking().Where(h => h.AgencyId == db.Access.AgencyId && !db.EvidenceHoldReleases.Any(r => r.EvidenceHoldId == h.Id));

    /// <summary>
    /// The agency's active items under any hold: what the list's "on hold" keeps.
    /// </summary>
    /// <remarks>
    /// The whole query it becomes part of loses the soft-delete and visibility filters (see the class): whatever else that query reads
    /// of a report must ask <c>WhereVisibleTo</c> and <c>!IsDeleted</c> by name, or it would tell the caller what they may not see.
    /// </remarks>
    /// <param name="tagOnly">
    /// The items the caller is told of by their tag alone (<see cref="EvidenceItemRules.TagOnly"/>), if any: each is said to be on hold, and so is
    /// kept, whatever holds it and whether or not its custody has ended, which is not told.
    /// </param>
    internal static IQueryable<EvidenceItem> WhereOnHold(IApplicationDbContext db, IQueryable<EvidenceItem> items, IQueryable<Guid>? tagOnly = null)
    {
        var held = HeldProperty(db);
        var inForce = InForce(db);
        return tagOnly is null
            ? items.Where(i => i.Status != EvidenceStatus.Disposed
                && (held.Contains(i.PropertyItemId) || inForce.Any(h => h.EvidenceItemId == i.Id)))
            : items.Where(i => tagOnly.Contains(i.Id) || (i.Status != EvidenceStatus.Disposed
                && (held.Contains(i.PropertyItemId) || inForce.Any(h => h.EvidenceItemId == i.Id))));
    }

    /// <summary>
    /// The items under no hold at all, by the same query as <see cref="WhereOnHold"/> and with the same care for what else the query
    /// reads: what the eligible queue starts from (PR 4b). A disposed item is under none, so ask its status too.
    /// </summary>
    internal static IQueryable<EvidenceItem> WhereNotOnHold(IApplicationDbContext db, IQueryable<EvidenceItem> items)
    {
        var held = HeldProperty(db);
        var inForce = InForce(db);
        // Any rather than Contains: an anti-join, where NOT IN would read every held row for each item.
        return items.Where(i => !held.Any(id => id == i.PropertyItemId) && !inForce.Any(h => h.EvidenceItemId == i.Id));
    }

    /// <summary>The property items a report holds, by a hold it gives or one placed on it.</summary>
    private static IQueryable<Guid> HeldProperty(IApplicationDbContext db)
    {
        var listed = Listed(db);
        var inForce = InForce(db);
        return Derived(db, listed).Select(h => h.PropertyItemId)
            .Concat(listed.Where(p => inForce.Any(h => h.OwnerId == p.OwnerId && h.OwnerType == p.OwnerType)).Select(p => p.PropertyItemId));
    }

    /// <summary>
    /// Every hold over each of <paramref name="items"/>, of the active agency, by the item's id; an item under none has no entry. A
    /// disposed item's holds are not asked for: its custody has ended.
    /// </summary>
    internal static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<EvidenceHoldFact>>> ForItemsAsync(
        IApplicationDbContext db, IReadOnlyCollection<EvidenceItem> items, CancellationToken cancellationToken)
    {
        if (items.Count == 0)
            return new Dictionary<Guid, IReadOnlyList<EvidenceHoldFact>>();
        var agencyId = db.Access.AgencyId;
        if (agencyId == Guid.Empty || items.Any(i => i.AgencyId != agencyId))
            throw new InvalidOperationException("Holds are read for the active agency's own evidence.");

        var property = items.Select(i => i.PropertyItemId).Distinct().ToList();
        var itemIds = items.Select(i => i.Id).ToList();
        var listed = Listed(db).Where(p => property.Contains(p.PropertyItemId));

        var derived = await Derived(db, listed).Distinct().ToListAsync(cancellationToken);
        var reports = await listed.Select(p => new { p.PropertyItemId, p.OwnerType, p.OwnerId }).Distinct().ToListAsync(cancellationToken);
        var reportIds = reports.Select(r => r.OwnerId).Distinct().ToList();
        var placed = await InForce(db)
            .Where(h => (h.EvidenceItemId != null && itemIds.Contains(h.EvidenceItemId.Value)) || (h.OwnerId != null && reportIds.Contains(h.OwnerId.Value)))
            .ToListAsync(cancellationToken);

        var result = new Dictionary<Guid, IReadOnlyList<EvidenceHoldFact>>();
        foreach (var item in items)
        {
            var on = reports.Where(r => r.PropertyItemId == item.PropertyItemId).Select(r => (r.OwnerType, r.OwnerId)).ToHashSet();
            var facts = placed
                .Where(h => h.EvidenceItemId == item.Id || (h.OwnerType is not null && on.Contains((h.OwnerType, h.OwnerId!.Value))))
                .Select(EvidenceHoldFact.Of)
                .Concat(derived.Where(d => d.PropertyItemId == item.PropertyItemId)
                    .GroupBy(d => (d.Reason, Of: d.ToldOf(), d.CauseId))
                    .Select(d => new EvidenceHoldFact(d.Key.Reason, true, null, d.Key.Of.Type.ToString(), d.Key.Of.Id,
                        d.Key.Reason == EvidenceHoldReason.CourtOrder ? d.Key.CauseId : null,
                        d.Select(x => (x.ListedOnType, x.ListedOnId)).ToList())))
                .ToList();
            if (facts.Count > 0)
                result[item.Id] = facts;
        }
        return result;
    }

    /// <summary>
    /// What a report gives of the holds a person releases: whether it is voided with its evidence still held, and whether a prosecution
    /// it leads to is still pending. Whether it lists any evidence is not asked. An incident's prosecution is told by the filings the caller
    /// may know of: one whose arrest's seal is closed to them went with it (roadmap 1.20; 3.3 B15 g).
    /// </summary>
    internal static async Task<(bool VoidedHeld, bool ProsecutionPending)> OnReportAsync(
        IApplicationDbContext db, string ownerType, Guid ownerId, CancellationToken cancellationToken) => ownerType switch
    {
        InvolvementOwnerTypes.Incident => (await VoidedIncidents(db).AnyAsync(x => x.Id == ownerId, cancellationToken),
            await PendingFilings(db).WhereArrestOpenTo(db.Access).AnyAsync(f => f.IncidentId == ownerId, cancellationToken)),
        InvolvementOwnerTypes.Arrest => (await VoidedArrests(db).AnyAsync(x => x.Id == ownerId, cancellationToken),
            await PendingArrests(db).AnyAsync(x => x.Id == ownerId, cancellationToken)),
        InvolvementOwnerTypes.Citation => (await VoidedCitations(db).AnyAsync(x => x.Id == ownerId, cancellationToken),
            await PendingCitations(db).AnyAsync(x => x.Id == ownerId, cancellationToken)),
        _ => throw new ArgumentOutOfRangeException(nameof(ownerType), ownerType, "A report is an incident, arrest or citation."),
    };

    /// <summary>
    /// What the links between <paramref name="reportIds"/> (arrests or citations) and <paramref name="incidentIds"/> hold of the active
    /// items: one an incident lists, for the prosecution of the arrest or citation, or one the arrest or citation lists, for the incident,
    /// its case or its filings. Each item with each report that holds it so. A report's own items it holds without a link. An item held
    /// through another link as well still counts.
    /// </summary>
    /// <param name="orCounted">With the items no longer held through the link whose days count from what ended there (PR 4b, D12): without
    /// the link the day would come sooner, as it would have before the end was recorded.</param>
    internal static async Task<IReadOnlyList<(Guid ItemId, string SourceType, Guid SourceId)>> ThroughLinksAsync(IApplicationDbContext db,
        IReadOnlyCollection<Guid> reportIds, IReadOnlyCollection<Guid> incidentIds, bool orCounted, CancellationToken cancellationToken)
    {
        var ends = reportIds.Concat(incidentIds).ToList();
        var agencyId = db.Access.AgencyId;
        var listed = Listed(db).Where(p => ends.Contains(p.OwnerId));
        // At most one active item of a property item in the agency (D1).
        var items = await db.EvidenceItems.AsNoTracking()
            .Where(i => i.AgencyId == agencyId && i.Status != EvidenceStatus.Disposed && listed.Any(p => p.PropertyItemId == i.PropertyItemId))
            .ToDictionaryAsync(i => i.PropertyItemId, i => i.Id, cancellationToken);
        if (items.Count == 0)
            return [];
        var property = items.Keys.ToList();
        listed = listed.Where(p => property.Contains(p.PropertyItemId));
        var entries = (await listed.Select(p => new { p.PropertyItemId, p.OwnerId }).ToListAsync(cancellationToken)).ToHashSet();
        var holds = (await Derived(db, listed).Where(h => ends.Contains(h.SourceId))
                .Select(h => new { h.PropertyItemId, h.SourceType, h.SourceId }).Distinct().ToListAsync(cancellationToken))
            .Select(h => (h.PropertyItemId, SourceType: h.SourceType.ToString(), h.SourceId));
        if (orCounted)
            holds = holds.Concat(await EvidenceEligibility.CountedAsync(db, listed, ends, cancellationToken)).Distinct();
        return holds.Where(h => !entries.Contains(new { h.PropertyItemId, OwnerId = h.SourceId }))
            .Select(h => (items[h.PropertyItemId], h.SourceType, h.SourceId)).ToList();
    }

    /// <summary>
    /// The active items that are held for a prosecution through <paramref name="filings"/> and through nothing else: once those filings are gone, no
    /// prosecution holds the item, with no release and no trace (roadmap 1.20). One that anything else holds for a prosecution, such as somebody else's
    /// filing or an arrest, is held as before and is none of them.
    /// </summary>
    internal static async Task<IReadOnlyList<HeldByFiling>> ByFilingsAloneAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> filings, CancellationToken cancellationToken)
    {
        if (filings.Count == 0)
            return [];
        // What each gives a hold through: its incident while it is pending, and the arrest it names where the prosecution of that had ended before it was sent.
        var concluded = Conclusions(db);
        var gives = (await PendingFilings(db).Where(f => filings.Contains(f.Id)).Select(f => new { f.Id, Source = f.IncidentId }).ToListAsync(cancellationToken))
            .Select(f => (FilingId: f.Id, f.Source, OfArrest: false)).ToList();
        gives.AddRange((await SentFilings(db)
                .Where(f => filings.Contains(f.Id) && f.ArrestId != null && concluded.Any(r => r.OwnerId == f.ArrestId && (f.FiledAtUtc ?? f.DraftedAtUtc) > r.CoversFilingsUntilUtc))
                .Select(f => new { f.Id, Source = f.ArrestId!.Value }).ToListAsync(cancellationToken))
            .Select(f => (FilingId: f.Id, f.Source, OfArrest: true)));
        if (gives.Count == 0)
            return [];

        var agencyId = db.Access.AgencyId;
        var active = db.EvidenceItems.AsNoTracking().Where(i => i.AgencyId == agencyId && i.Status != EvidenceStatus.Disposed);
        var sources = gives.Select(g => g.Source).Distinct().ToList();
        var held = await Derived(db, Listed(db)).Where(h => h.Reason == EvidenceHoldReason.ProsecutionPending && sources.Contains(h.SourceId))
            .Join(active, h => h.PropertyItemId, i => i.PropertyItemId,
                (h, i) => new { h.SourceId, h.PropertyItemId, h.ListedOnType, h.ListedOnId, i.Id, i.OwnerType, i.OwnerId })
            .Distinct().ToListAsync(cancellationToken);
        if (held.Count == 0)
            return [];
        var property = held.Select(h => h.PropertyItemId).Distinct().ToList();
        var still = (await Derived(db, Listed(db).Where(p => property.Contains(p.PropertyItemId)), filings).Where(h => h.Reason == EvidenceHoldReason.ProsecutionPending)
            .Select(h => h.PropertyItemId).Distinct().ToListAsync(cancellationToken)).ToHashSet();
        return (from h in held
                where !still.Contains(h.PropertyItemId)
                join g in gives on h.SourceId equals g.Source
                select new HeldByFiling(g.FilingId, g.OfArrest, h.Id, h.OwnerType, h.OwnerId, h.ListedOnType, h.ListedOnId)).ToList();
    }

    /// <summary>An active item that a filing holds for a prosecution, once for each report that lists it and gives it that hold.</summary>
    /// <param name="OfArrest">The hold is that of the arrest it names, whose prosecution it took up again; otherwise that of its incident.</param>
    /// <param name="OwnerId">The report the item was taken in on, of type <paramref name="OwnerType"/>.</param>
    internal sealed record HeldByFiling(
        Guid FilingId, bool OfArrest, Guid ItemId, string OwnerType, Guid OwnerId, string ListedOnType, Guid ListedOnId);

    /// <summary>
    /// When an incident's case first went to the prosecutor, or null: until then it has no prosecution to conclude. By the filings the caller may know of,
    /// as <see cref="OnReportAsync"/> is, since what this answers refuses a day they give.
    /// </summary>
    internal static Task<DateTime?> FirstSentAtUtcAsync(IApplicationDbContext db, Guid incidentId, CancellationToken cancellationToken) =>
        SentFilings(db).WhereArrestOpenTo(db.Access).Where(f => f.IncidentId == incidentId).MinAsync(f => (DateTime?)(f.FiledAtUtc ?? f.DraftedAtUtc), cancellationToken);
}
