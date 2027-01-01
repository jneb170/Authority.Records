using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.Evidence.Dispositions;

/// <summary>
/// What a disposition is checked with (roadmap 1.11, D14 and D15): each item's facts as they are now, for
/// <see cref="EvidenceDispositionRules"/>, and everyone who had a part in it, for <see cref="EvidenceSeparation"/>. The one reader of
/// both, used when a disposition is asked for, when it is decided and when it is carried out.
/// </summary>
/// <remarks>
/// It reads past what the caller may see: a hold they may not know of still holds. It answers with a rule's code and words only.
/// <b>Read the items first, tracked</b>, then this: a save that starts a hold moves the items' tokens, so a hold these facts missed makes
/// the caller's save fail (<see cref="EvidenceHoldFacts"/>).
/// </remarks>
internal sealed class EvidenceDispositionChecks
{
    private readonly IReadOnlyDictionary<Guid, EvidenceDispositionFacts> _facts;

    private EvidenceDispositionChecks(IReadOnlyDictionary<Guid, EvidenceDispositionFacts> facts, IReadOnlyDictionary<Guid, EvidenceItemPeople> people)
        => (_facts, People) = (facts, people);

    /// <summary>Everyone who handled, signed off or freed each item, on any request, by the item's id.</summary>
    public IReadOnlyDictionary<Guid, EvidenceItemPeople> People { get; }

    public EvidenceDispositionVerdict Verdict(Guid itemId, EvidenceDispositionKind kind, EvidenceDispositionTerms terms) =>
        EvidenceDispositionRules.Check(kind, terms, _facts[itemId]);

    /// <summary>
    /// The verdict as somebody is told it who names a court order as the basis: on an item of <paramref name="notSaidToCover"/>, the order holds
    /// it as one that nobody named does, so that the answer is the one for any order that does not cover the item.
    /// </summary>
    public EvidenceDispositionVerdict Verdict(Guid itemId, EvidenceDispositionKind kind, EvidenceDispositionTerms terms, IReadOnlySet<Guid> notSaidToCover) =>
        !notSaidToCover.Contains(itemId) ? Verdict(itemId, kind, terms)
        : EvidenceDispositionRules.Check(kind, terms, _facts[itemId] with
        {
            Holds = _facts[itemId].Holds.Select(h => h.CourtOrderId == terms.CourtOrderId ? h with { CourtOrderId = null } : h).ToList(),
        });

    /// <summary>
    /// The verdict on a destruction its witness confirms now. The act that waits for a second person is this one: an item takes no other while
    /// it does (<see cref="EvidenceCustodyState.AwaitsDestructionWitness"/>).
    /// </summary>
    public EvidenceDispositionVerdict VerdictAtConfirmation(Guid itemId, EvidenceDispositionKind kind, EvidenceDispositionTerms terms) =>
        EvidenceDispositionRules.Check(kind, terms, _facts[itemId] with { HasPendingAct = false });

    public static async Task<EvidenceDispositionChecks> ReadAsync(IApplicationDbContext db, IAgencyTimeZoneProvider timeZones,
        AgencySettings settings, Guid agencyId, IReadOnlyCollection<EvidenceItem> items, CancellationToken cancellationToken)
    {
        if (items.Count == 0)
            return new EvidenceDispositionChecks(new Dictionary<Guid, EvidenceDispositionFacts>(), new Dictionary<Guid, EvidenceItemPeople>());

        var signOffs = EvidenceDispositionSignOffs.FromSetting(settings.Effective(ConfigurationKeys.EvidenceDispositionSignOffs));
        var laws = settings.EvidenceDispositionLaws;
        var eligibility = await EvidenceEligibility.ReadAsync(db, timeZones, agencyId, cancellationToken);
        var standings = await eligibility.StandingsAsync(items, cancellationToken);
        var holds = await EvidenceHoldFacts.ForItemsAsync(db, items, cancellationToken);
        // What was answered of evidence on each order that holds one of them (1.20 PR 10e-1): an order that was read may leave an item to another one.
        var orderIds = holds.Values.SelectMany(h => h).Select(h => h.CourtOrderId).OfType<Guid>().Distinct().ToList();
        var answers = orderIds.Count == 0 ? []
            : await db.CourtOrders.ReadToDecide(db.Access).AsNoTracking().Where(o => orderIds.Contains(o.Id))
                .Select(o => new { o.Id, o.EvidenceAnswer, o.EvidenceLeftItemIds }).ToDictionaryAsync(o => o.Id, cancellationToken);
        bool Left(Guid? orderId, Guid itemId) =>
            orderId is { } id && answers.TryGetValue(id, out var order) && CourtOrder.LeavesEvidence(order.EvidenceAnswer, order.EvidenceLeftItemIds, itemId);
        bool DirectsNothing(Guid? orderId) => orderId is { } id && answers.TryGetValue(id, out var order) && CourtOrder.DirectsNoEvidence(order.EvidenceAnswer);

        var ids = items.Select(i => i.Id).ToList();
        var chains = (await db.EvidenceCustodyEvents.AsNoTracking()
                .Where(e => e.AgencyId == agencyId && ids.Contains(e.EvidenceItemId))
                .ToListAsync(cancellationToken))
            .ToLookup(e => e.EvidenceItemId);
        var signedOff = (await db.EvidenceSignOffs.AsNoTracking()
                .Where(s => s.AgencyId == agencyId && ids.Contains(s.EvidenceItemId))
                .Select(s => new { s.EvidenceItemId, s.RecordedByUserId })
                .ToListAsync(cancellationToken))
            .ToLookup(s => s.EvidenceItemId, s => s.RecordedByUserId);
        var releasedBy = await ReleasedByAsync(db, agencyId, items, cancellationToken);
        var stolen = await EvidenceStolenProperty.AmongAsync(db, agencyId, items.Select(i => i.PropertyItemId), cancellationToken);

        return new EvidenceDispositionChecks(
            items.ToDictionary(i => i.Id, i => new EvidenceDispositionFacts(
                i.Status, i.HolderPartyCode,
                HasPendingAct: i.PendingWitnessEventId is not null || i.PendingMissingEventId is not null || i.PendingReclassificationEventId is not null,
                i.RetentionClass,
                // Every change of the reason keeps the one before it, so a reason proposed and refused does not count.
                EverHeldAsEvidence: i.CustodyReason == EvidenceCustodyReason.Evidence
                    || chains[i.Id].Any(e => e.OldCustodyReason == EvidenceCustodyReason.Evidence),
                (holds.GetValueOrDefault(i.Id) ?? []).Select(h => new EvidenceHoldOnItem(
                    h.Reason, h.IsDerived, h.CourtOrderId, Left(h.CourtOrderId, i.Id), DirectsNothing(h.CourtOrderId))).ToList(),
                standings[i.Id], eligibility.TakenInOn(i), eligibility.Floors, signOffs, eligibility.Today,
                i.CustodyReason, i.SeizureBasis, stolen.Contains(i.PropertyItemId), i.IsFromPawnshop, laws)),
            items.ToDictionary(i => i.Id, i => new EvidenceItemPeople(
                EvidenceSeparation.HandledBy(chains[i.Id]), signedOff[i.Id].ToHashSet(), releasedBy[i.Id].ToHashSet())));
    }

    /// <summary>
    /// Who ended a hold over each item (D15): who lifted one placed on it or on a report that lists it, released a voided report that lists
    /// it, recorded the end of a prosecution of a report on it, or ended a link that held it. A report that listed the item once still counts,
    /// and so does one that was linked once: the link itself is gone, but ending it left a release that names the report
    /// (<see cref="EvidenceReportGuard.EndLinksAsync"/>). A prosecution counts too where only a case filing brings its arrest to the item: the
    /// filing holds what is on its incident until that arrest's prosecution ends, whether or not the two are linked. Taking a report away
    /// afterwards frees nobody to approve, but for a court order that removes it: what was recorded on it of a hold goes with it (roadmap 1.20 PR 4d-1).
    /// </summary>
    private static async Task<ILookup<Guid, Guid>> ReleasedByAsync(
        IApplicationDbContext db, Guid agencyId, IReadOnlyCollection<EvidenceItem> items, CancellationToken cancellationToken)
    {
        var itemIds = items.Select(i => i.Id).ToList();
        var property = items.Select(i => i.PropertyItemId).Distinct().ToList();
        var listing = (await db.PropertyInvolvements.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking()
                .Where(p => p.AgencyId == agencyId && property.Contains(p.PropertyItemId))
                .Select(p => new { p.PropertyItemId, p.OwnerId })
                .Distinct()
                .ToListAsync(cancellationToken))
            .ToLookup(p => p.PropertyItemId, p => p.OwnerId);
        var listingIds = listing.SelectMany(l => l).Distinct().ToList();

        var links = await db.IncidentArrestLinks.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking()
            .Where(l => listingIds.Contains(l.IncidentId) || listingIds.Contains(l.ArrestId))
            .Select(l => new { l.IncidentId, OtherId = l.ArrestId })
            .ToListAsync(cancellationToken);
        links.AddRange(await db.IncidentCitationLinks.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking()
            .Where(l => listingIds.Contains(l.IncidentId) || listingIds.Contains(l.CitationId))
            .Select(l => new { l.IncidentId, OtherId = l.CitationId })
            .ToListAsync(cancellationToken));
        var linked = links.Select(l => (From: l.IncidentId, To: l.OtherId)).Concat(links.Select(l => (From: l.OtherId, To: l.IncidentId)))
            .ToLookup(l => l.From, l => l.To);
        var ended = (await db.EvidenceHoldReleases.AsNoTracking()
                .Where(r => r.AgencyId == agencyId && r.EvidenceItemId != null && itemIds.Contains(r.EvidenceItemId.Value))
                .Select(r => new { ItemId = r.EvidenceItemId!.Value, r.OwnerId, r.RecordedByUserId })
                .ToListAsync(cancellationToken))
            .ToLookup(r => r.ItemId);

        var on = items.ToDictionary(i => i.Id, i =>
        {
            var reports = listing[i.PropertyItemId].ToHashSet();
            return (Listing: reports, All: reports.Concat(reports.SelectMany(r => linked[r]))
                .Concat(ended[i.Id].Where(r => r.OwnerId is not null).Select(r => r.OwnerId!.Value)).ToHashSet());
        });
        var reached = on.Values.SelectMany(r => r.All).Distinct().ToList();
        var filedFor = (await EvidenceHoldFacts.SentFilings(db).AsNoTracking()
                .Where(f => f.ArrestId != null && reached.Contains(f.IncidentId))
                .Select(f => new { f.IncidentId, ArrestId = f.ArrestId!.Value })
                .ToListAsync(cancellationToken))
            .ToLookup(f => f.IncidentId, f => f.ArrestId);
        foreach (var reports in on.Values)
            reports.All.UnionWith(reports.All.SelectMany(r => filedFor[r]).ToList());
        var reportIds = on.Values.SelectMany(r => r.All).Distinct().ToList();
        var released = await db.EvidenceHoldReleases.AsNoTracking()
            .Where(r => r.AgencyId == agencyId && r.EvidenceItemId == null && r.OwnerId != null && reportIds.Contains(r.OwnerId.Value))
            .Select(r => new { r.Kind, OwnerId = r.OwnerId!.Value, r.RecordedByUserId })
            .ToListAsync(cancellationToken);
        var lifted = await db.EvidenceHolds.AsNoTracking()
            .Where(h => h.AgencyId == agencyId && ((h.EvidenceItemId != null && itemIds.Contains(h.EvidenceItemId.Value))
                                                   || (h.OwnerId != null && listingIds.Contains(h.OwnerId.Value))))
            .Join(db.EvidenceHoldReleases.Where(r => r.AgencyId == agencyId), h => (Guid?)h.Id, r => r.EvidenceHoldId,
                (h, r) => new { h.EvidenceItemId, h.OwnerId, r.RecordedByUserId })
            .ToListAsync(cancellationToken);

        return items
            .SelectMany(i => ended[i.Id].Select(r => r.RecordedByUserId)
                .Concat(released.Where(r => (r.Kind == EvidenceHoldReleaseKind.VoidedReport ? on[i.Id].Listing : on[i.Id].All).Contains(r.OwnerId))
                    .Select(r => r.RecordedByUserId))
                .Concat(lifted.Where(l => l.EvidenceItemId == i.Id || (l.OwnerId is { } owner && on[i.Id].Listing.Contains(owner)))
                    .Select(l => l.RecordedByUserId))
                .Distinct()
                .Select(by => (ItemId: i.Id, By: by)))
            .ToLookup(r => r.ItemId, r => r.By);
    }
}

/// <summary>
/// The case officer of an item (roadmap 1.11, D15), by the report it was taken in from: the primary investigator of the case on its
/// incident, or on one its arrest or citation is linked to; where no case has one, the officer who answers for the report; and where none
/// is named, whoever wrote it. Two incidents with a case each give two, and either signs. Read past what the caller may see, to decide.
/// </summary>
internal static class EvidenceCaseOfficers
{
    /// <summary>The case officers of each report, by its id; none for one nobody of the agency is known to have written.</summary>
    public static async Task<IReadOnlyDictionary<Guid, IReadOnlySet<Guid>>> ForReportsAsync(
        IApplicationDbContext db, IEnumerable<(string OwnerType, Guid OwnerId)> reports, CancellationToken cancellationToken)
    {
        var all = reports.Distinct().ToList();
        List<Guid> Of(string type) => all.Where(r => r.OwnerType == type).Select(r => r.OwnerId).ToList();
        var (incidents, arrests, citations) = (Of(InvolvementOwnerTypes.Incident), Of(InvolvementOwnerTypes.Arrest), Of(InvolvementOwnerTypes.Citation));

        var incidentsOf = incidents.Select(id => (ReportId: id, IncidentId: id)).ToList();
        if (arrests.Count > 0)
            incidentsOf.AddRange((await db.IncidentArrestLinks.AsNoTracking().Where(l => !l.IsDeleted && arrests.Contains(l.ArrestId))
                .Select(l => new { l.ArrestId, l.IncidentId }).ToListAsync(cancellationToken)).Select(l => (l.ArrestId, l.IncidentId)));
        if (citations.Count > 0)
            incidentsOf.AddRange((await db.IncidentCitationLinks.AsNoTracking().Where(l => !l.IsDeleted && citations.Contains(l.CitationId))
                .Select(l => new { l.CitationId, l.IncidentId }).ToListAsync(cancellationToken)).Select(l => (l.CitationId, l.IncidentId)));

        var withCase = incidentsOf.Select(i => i.IncidentId).Distinct().ToList();
        var investigators = (await db.Cases.ReadToDecide(db.Access).AsNoTracking()
                .Where(c => !c.IsDeleted && c.PrimaryInvestigatorUserId != null && withCase.Contains(c.IncidentId))
                .Select(c => new { c.IncidentId, UserId = c.PrimaryInvestigatorUserId!.Value })
                .ToListAsync(cancellationToken))
            .ToLookup(c => c.IncidentId, c => c.UserId);
        var ids = all.Select(r => r.OwnerId).ToList();
        var agencyId = db.Access.AgencyId;
        var answering = (await db.OfficersOfRecord.AsNoTracking()
                .Where(o => o.AgencyId == agencyId && o.UserId != null && ids.Contains(o.OwnerId)
                            && (o.Role == OfficerOfRecordRoles.Reporting || o.Role == OfficerOfRecordRoles.Arresting))
                .Select(o => new { o.OwnerType, o.OwnerId, o.Role, UserId = o.UserId!.Value })
                .ToListAsync(cancellationToken))
            .Where(o => o.Role == OfficerOfRecordRoles.Answering(o.OwnerType))
            .ToLookup(o => o.OwnerId, o => o.UserId);
        var authors = new Dictionary<Guid, Guid>();
        if (incidents.Count > 0)
            foreach (var r in await db.Incidents.ReadToDecide(db.Access).AsNoTracking().Where(r => incidents.Contains(r.Id)).Select(r => new { r.Id, r.CreatedBy }).ToListAsync(cancellationToken))
                authors[r.Id] = r.CreatedBy;
        if (arrests.Count > 0)
            foreach (var r in await db.Arrests.ReadToDecide(db.Access).AsNoTracking().Where(r => arrests.Contains(r.Id)).Select(r => new { r.Id, r.CreatedBy }).ToListAsync(cancellationToken))
                authors[r.Id] = r.CreatedBy;
        if (citations.Count > 0)
            foreach (var r in await db.Citations.ReadToDecide(db.Access).AsNoTracking().Where(r => citations.Contains(r.Id)).Select(r => new { r.Id, r.CreatedBy }).ToListAsync(cancellationToken))
                authors[r.Id] = r.CreatedBy;

        var incidentsByReport = incidentsOf.ToLookup(i => i.ReportId, i => i.IncidentId);
        return ids.Distinct().ToDictionary(id => id, id =>
        {
            var officers = incidentsByReport[id].SelectMany(i => investigators[i]).ToHashSet();
            if (officers.Count == 0)
                officers = answering[id].ToHashSet();
            if (officers.Count == 0 && authors.TryGetValue(id, out var author))
                officers = [author];
            officers.Remove(Guid.Empty);
            return (IReadOnlySet<Guid>)officers;
        });
    }

    /// <summary>
    /// The open requests with an item whose case officer is <paramref name="userId"/>, each with those items: they may read the request, and
    /// sign for the item, whether or not they may see the item otherwise. Not an item from a report sealed to them, whatever their part in it.
    /// </summary>
    public static async Task<ILookup<Guid, Guid>> OpenRequestsOfAsync(IApplicationDbContext db, Guid agencyId, Guid userId, CancellationToken cancellationToken)
    {
        if (agencyId == Guid.Empty || userId == Guid.Empty)
            return Array.Empty<Guid>().ToLookup(id => id);
        // First every report the user has any such part in, in one query, then who its case officer is: an investigator takes the author's place.
        var access = db.Access;
        var investigated = db.Cases.ReadToDecide(access).Where(c => !c.IsDeleted && c.PrimaryInvestigatorUserId == userId).Select(c => c.IncidentId);
        var part = investigated
            .Concat(db.IncidentArrestLinks.Where(l => !l.IsDeleted && investigated.Contains(l.IncidentId)).Select(l => l.ArrestId))
            .Concat(db.IncidentCitationLinks.Where(l => !l.IsDeleted && investigated.Contains(l.IncidentId)).Select(l => l.CitationId))
            .Concat(db.OfficersOfRecord.Where(o => o.AgencyId == agencyId && o.UserId == userId).Select(o => o.OwnerId))
            .Concat(db.Incidents.ReadToDecide(access).Where(r => r.CreatedBy == userId).Select(r => r.Id))
            .Concat(db.Arrests.ReadToDecide(access).Where(r => r.CreatedBy == userId).Select(r => r.Id))
            .Concat(db.Citations.ReadToDecide(access).Where(r => r.CreatedBy == userId).Select(r => r.Id));
        var sealedToThem = EvidenceItemRules.SealedToCaller(db, agencyId).Select(i => i.Id);
        var open = await db.EvidenceDispositionItems.AsNoTracking()
            .Where(i => i.AgencyId == agencyId && i.State == EvidenceDispositionItemState.Open && !sealedToThem.Contains(i.EvidenceItemId))
            .Join(db.EvidenceItems.Where(i => i.AgencyId == agencyId && part.Contains(i.OwnerId)), i => i.EvidenceItemId, e => e.Id,
                (i, e) => new { i.EvidenceDispositionRequestId, i.EvidenceItemId, e.OwnerType, e.OwnerId })
            .ToListAsync(cancellationToken);
        var officers = await ForReportsAsync(db, open.Select(o => (o.OwnerType, o.OwnerId)), cancellationToken);
        return open.Where(o => officers[o.OwnerId].Contains(userId)).ToLookup(o => o.EvidenceDispositionRequestId, o => o.EvidenceItemId);
    }
}
