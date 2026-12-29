using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// What evidence in custody asks of an order before it is carried out (roadmap 1.11, D11, D26 and D28).
/// <para>
/// <b>A record that goes</b> holds an item it lists, wherever the item was taken in, and one held only because the record is linked to another
/// report, or because its case is open or filed. Such a hold would end with the record, with no release and no trace, on evidence that may be on a
/// report that stays, so the order is refused: the item is dealt with first (<see cref="HeldAsync"/>). Evidence taken in on the record itself, and a hold on it,
/// are the removal's own to ask of (CourtOrderRemoval.Evidence).
/// </para>
/// <para>
/// <b>A record that a person is taken out of</b> stays, with its items, their chains of custody and their holds, so evidence in custody there does not stop the order (the
/// owner, 29 December 2026). Two things do: a filing that goes with the person and is all that holds an item (<see cref="HeldByFilingsAsync"/>), and
/// an item the order itself says to return or destroy, which has not been done (<see cref="DirectedAsync"/>).
/// </para>
/// <para>
/// Nor does an order quietly bring forward the day on which evidence of a report that stays may be disposed of (1.11, D12): where that day counts from the
/// end of a record that goes, or of its prosecution, somebody places a hold on the evidence first (roadmap 1.20 PR 4d).
/// </para>
/// </summary>
internal static class CourtOrderEvidence
{
    private const string Held = "It holds evidence that is still in custody. The evidence has to be dealt with first.";

    private const string HeldForItsProsecution =
        "A prosecution that nobody has recorded as ended holds evidence of another report, and that hold would go with this record. "
        + "Record the end of the prosecution, on this record and on the report of any filing for it, or deal with the evidence, first.";

    private const string HeldByFiling =
        "A filing against the person goes with them, and it is what holds evidence for the prosecution. Record that the prosecution has ended, or deal with the evidence, first.";

    private const string RequestOpen =
        "A request to dispose of evidence says that this order directs it, and is still open. It has to be carried out first.";

    private const string KeptLonger =
        "Evidence on another report is kept for a time that counts from this record, and could be disposed of sooner without it. Place a hold on that evidence first.";

    /// <param name="personNames">For each line, the name records of its person (<see cref="CourtOrderRepeat.PersonNamesAsync"/>), as the removal has them.</param>
    public static async Task<IReadOnlyList<CourtOrderObstacle>> HeldAsync(
        IApplicationDbContext db, IAgencyTimeZoneProvider zones, IReadOnlyList<CourtOrderScopeLine> lines, ILookup<Guid, Guid> personNames,
        CancellationToken cancellationToken)
    {
        var obstacles = new List<CourtOrderObstacle>();
        foreach (var line in lines.Where(l => l.Disposition == CourtOrders.Remove))
            if (await HoldsAsync(db, line, personNames[line.Id].ToList(), cancellationToken) is { } obstacle)
                obstacles.Add(obstacle);

        // The filings of an arrest of a mistaken identity go where nobody takes the person's place, and the arrest stays with what is linked to it.
        var filings = lines.Where(l => l is { Disposition: CourtOrders.ReIdentify, RecordType: CourtOrders.ArrestRecord, SubstituteNameId: null }).ToList();
        var goes = lines.Where(l => l.Disposition == CourtOrders.Remove).ToList();
        if (goes.Count + filings.Count > 0)
        {
            var eligibility = await EvidenceEligibility.ReadAsync(db, zones, db.Access.AgencyId, cancellationToken);
            var keeping = await eligibility.KeptLongerByAsync(goes.Select(l => l.RecordId).ToList(), filings.Select(l => l.RecordId).ToList(), cancellationToken);
            obstacles.AddRange(goes.Concat(filings).Where(l => keeping.Contains(l.RecordId) && obstacles.TrueForAll(o => o.LineId != l.Id))
                .Select(l => new CourtOrderObstacle(l.Id, KeptLonger)).ToList());
        }
        return obstacles;
    }

    /// <summary>
    /// The lines that take a person out of a record that stays, and with them a filing without which evidence in custody would no longer be held for the
    /// prosecution (1.11, D11): the hold would end with no release and no trace, as that of a record that goes would. Asked of the filings the plan takes, so of
    /// none that somebody else is given (D17). Where another filing that is pending gives the same hold, it does not end.
    /// </summary>
    /// <param name="going">Every filing that goes, under any line (<see cref="CourtOrderRemovalPlan.Filings"/>).</param>
    public static async Task<IReadOnlyList<CourtOrderObstacle>> HeldByFilingsAsync(
        IApplicationDbContext db, IReadOnlyList<CourtOrderScopeLine> lines, IReadOnlyList<(Guid FilingId, Guid LineId)> going, CancellationToken cancellationToken)
    {
        // Of a record that goes HeldAsync has asked it.
        var staying = lines.Where(l => CourtOrders.TakesPersonOut(l.Disposition)).Select(l => l.Id).ToHashSet();
        var withPerson = going.Where(f => staying.Contains(f.LineId)).ToDictionary(f => f.FilingId, f => f.LineId);
        if (withPerson.Count == 0)
            return [];
        var ends = await EvidenceHoldFacts.ByFilingsAloneAsync(db, going.Select(f => f.FilingId).ToList(), cancellationToken);
        if (ends.Count == 0)
            return [];
        var open = await CourtOrderRules.ReadableAmongAsync(db, db.Access, ends.Select(e => (e.OwnerType, e.OwnerId)), cancellationToken);
        var ids = withPerson.Keys.ToList();
        var filings = await db.CaseFilings.AsNoTracking().Where(f => ids.Contains(f.Id))
            .Select(f => new { f.Id, f.CaseId, f.IncidentId, f.ArrestId }).ToListAsync(cancellationToken);
        return (from filing in filings
                let items = ends.Where(e => e.SourceId == filing.IncidentId || e.SourceId == filing.ArrestId).Select(e => (e.OwnerType, e.OwnerId)).ToList()
                where items.Count > 0
                select new CourtOrderObstacle(withPerson[filing.Id], HeldByFiling)
                {
                    // The case that has the filing, the arrest it is for (a court may have sealed it since: 3.3 B15 g), and where the item is from.
                    About = [(CourtOrders.CaseRecord, filing.CaseId), .. filing.ArrestId is { } arrest ? [(CourtOrders.ArrestRecord, arrest)] : Array.Empty<(string, Guid)>(), ToldOf(items, open)],
                }).ToList();
    }

    /// <summary>
    /// What the order itself says becomes of evidence: to return an item, say, or destroy it. That is done before an order that takes a person out of a record is
    /// called carried out. Nothing on the order's page says it, so it is read from an open request to dispose of evidence that names this order as directing it (1.11, D28), and asked of
    /// whoever carries the order out: an item that nobody put on a request is known to nobody else.
    /// </summary>
    /// <param name="readable">The lines whose record the caller may know of (<see cref="CourtOrderRules.ReadableLinesAsync"/>).</param>
    /// <returns>
    /// What stands in the way whatever the caller answers, and the lines they are asked at (<see cref="CarryOutCourtOrderCommand.DirectsEvidence"/>): those that take a person out of a
    /// record on which an item is in custody. An item that they may not know of is not one they can answer for, so it stands in the way until somebody carries the order out who may.
    /// </returns>
    public static async Task<(IReadOnlyList<CourtOrderObstacle> Obstacles, IReadOnlyList<Guid> Asked)> DirectedAsync(
        IApplicationDbContext db, Guid orderId, IReadOnlyList<CourtOrderScopeLine> lines, IReadOnlySet<Guid> readable, CancellationToken cancellationToken)
    {
        var staying = lines.Where(l => CourtOrders.TakesPersonOut(l.Disposition)).ToList();
        if (staying.Count == 0)
            return ([], []);

        // A case has the evidence of its incident.
        var cases = lines.Where(l => l.RecordType == CourtOrders.CaseRecord).Select(l => l.RecordId).ToList();
        var incidentOf = cases.Count == 0 ? []
            : await db.Cases.ReadToDecide(db.Access).Where(c => cases.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.IncidentId, cancellationToken);
        var recordOf = lines.ToDictionary(l => l.Id, l => incidentOf.GetValueOrDefault(l.RecordId, l.RecordId));
        var records = recordOf.Values.Distinct().ToList();
        var there = await EvidenceHoldFacts.Listed(db).Where(p => records.Contains(p.OwnerId))
            .Join(InCustody(db), p => p.PropertyItemId, i => i.PropertyItemId, (p, i) => new { On = p.OwnerId, i.Id, i.OwnerType, i.OwnerId })
            .Concat(InCustody(db).Where(i => records.Contains(i.OwnerId)).Select(i => new { On = i.OwnerId, i.Id, i.OwnerType, i.OwnerId }))
            .Distinct().ToListAsync(cancellationToken);

        var agencyId = db.Access.AgencyId;
        var naming = db.EvidenceDispositionRequests.AsNoTracking().Where(r => r.AgencyId == agencyId
            && r.TermsVersions.Any(t => t.Version == r.TermsVersion && t.CourtOrderId == orderId && t.OrderDirectsDisposition));
        var directed = await InCustody(db)
            .Where(i => naming.Any(r => r.Items.Any(x => x.EvidenceItemId == i.Id && x.State == EvidenceDispositionItemState.Open)))
            .Select(i => new { i.Id, i.OwnerType, i.OwnerId }).ToListAsync(cancellationToken);

        var open = await CourtOrderRules.ReadableAmongAsync(
            db, db.Access, [.. there.Select(i => (i.OwnerType, i.OwnerId)), .. directed.Select(i => (i.OwnerType, i.OwnerId))], cancellationToken);
        // Said at a line that is about the item: one the caller is told of where there is one, so that where none is they are not told of the request either, as its own
        // page does not tell them of the order (EvidenceDispositionOrders.KeptFromAsync). An item that is on none of the order's records any more is the order's all
        // the same, and is said of the first record that a person is taken out of.
        var byLine = lines.OrderByDescending(l => readable.Contains(l.Id)).ThenByDescending(l => CourtOrders.TakesPersonOut(l.Disposition)).ToList();
        var obstacles = directed.GroupBy(i => byLine.Find(l => there.Exists(t => t.Id == i.Id && t.On == recordOf[l.Id]))?.Id ?? staying[0].Id)
            .Select(g => new CourtOrderObstacle(g.Key, RequestOpen) { About = [ToldOf(g.Select(i => (i.OwnerType, i.OwnerId)), open)] }).ToList();

        var asked = new List<Guid>();
        foreach (var line in staying)
        {
            var reports = there.Where(t => t.On == recordOf[line.Id]).Select(t => (t.OwnerType, t.OwnerId)).ToList();
            var known = readable.Contains(line.Id) ? reports.Count(open.Contains) : 0;
            if (known > 0)
                asked.Add(line.Id);
            if (known < reports.Count)
                obstacles.Add(new CourtOrderObstacle(line.Id, CarryOutCourtOrderHandler.HiddenReason));
        }
        return (obstacles, asked);
    }

    /// <summary>
    /// The report of the item that a refusal tells of: one the caller may open where there is one. An item taken in on a report that is closed to them, a sealed one
    /// above all (3.3, B9), is one they are not told of, so where every item is, the refusal says only that something stands in the way (<see cref="CourtOrderObstacle.About"/>).
    /// </summary>
    private static (string RecordType, Guid RecordId) ToldOf(IEnumerable<(string, Guid)> items, IReadOnlySet<(string, Guid)> open) =>
        items.OrderByDescending(open.Contains).First();

    private static async Task<CourtOrderObstacle?> HoldsAsync(
        IApplicationDbContext db, CourtOrderScopeLine line, IReadOnlyCollection<Guid> people, CancellationToken cancellationToken)
    {
        var id = line.RecordId;
        var held = new CourtOrderObstacle(line.Id, Held);
        switch (line.RecordType)
        {
            case CourtOrders.ArrestRecord:
                return await ListsAsync(db, InvolvementOwnerTypes.Arrest, id, cancellationToken) ? held
                    : await HeldForItsProsecutionAsync(db, line,
                        await db.IncidentArrestLinks.Where(l => l.ArrestId == id).Select(l => l.IncidentId).ToListAsync(cancellationToken), people, cancellationToken);
            case CourtOrders.CitationRecord:
                return await ListsAsync(db, InvolvementOwnerTypes.Citation, id, cancellationToken) ? held
                    : await HeldForItsProsecutionAsync(db, line,
                        await db.IncidentCitationLinks.Where(l => l.CitationId == id).Select(l => l.IncidentId).ToListAsync(cancellationToken), people, cancellationToken);
            case CourtOrders.IncidentRecord:
                var linked = await db.IncidentArrestLinks.Where(l => l.IncidentId == id).Select(l => l.ArrestId)
                    .Concat(db.IncidentCitationLinks.Where(l => l.IncidentId == id).Select(l => l.CitationId)).ToListAsync(cancellationToken);
                return await ListsAsync(db, InvolvementOwnerTypes.Incident, id, cancellationToken)
                       || (await EvidenceHoldFacts.ThroughLinksAsync(db, linked, [id], orCounted: false, cancellationToken)).Count > 0 ? held : null;
            case CourtOrders.CaseRecord:
                // What an open case, or its filing, holds: the evidence of its incident and of what is linked to it.
                var incident = await db.Cases.ReadToDecide(db.Access).Where(c => c.Id == id).Select(c => c.IncidentId).FirstOrDefaultAsync(cancellationToken);
                var holds = EvidenceHoldFacts.Derived(db, EvidenceHoldFacts.Listed(db)).Where(h =>
                    h.SourceType == EvidenceHoldSource.Incident && h.SourceId == incident
                    && (h.Reason == EvidenceHoldReason.CaseOpen || h.Reason == EvidenceHoldReason.ProsecutionPending));
                return await InCustody(db).AnyAsync(i => holds.Any(h => h.PropertyItemId == i.PropertyItemId), cancellationToken) ? held : null;
            default:
                return null;
        }
    }

    /// <summary>
    /// An arrest or a citation that lists no evidence holds that of a report for its prosecution alone: through the link, or through a filing that goes with it. The way on
    /// is then to say that the prosecution has ended, not to dispose of evidence that stays with its report, and the refusal says so.
    /// </summary>
    private static async Task<CourtOrderObstacle?> HeldForItsProsecutionAsync(
        IApplicationDbContext db, CourtOrderScopeLine line, IReadOnlyCollection<Guid> incidents, IReadOnlyCollection<Guid> people, CancellationToken cancellationToken)
    {
        var through = (await EvidenceHoldFacts.ThroughLinksAsync(db, [line.RecordId], incidents, orCounted: false, cancellationToken)).Select(h => h.ItemId).ToList();
        var items = through.Count == 0 ? []
            : await InCustody(db).Where(i => through.Contains(i.Id)).Select(i => new { i.OwnerType, i.OwnerId }).Distinct().ToListAsync(cancellationToken);
        var reports = items.Select(i => (i.OwnerType, i.OwnerId))
            .Concat(await FiledAsync(db, await FiledForAsync(db, line.RecordId, people, cancellationToken), cancellationToken)).ToList();
        if (reports.Count == 0)
            return null;
        var open = await CourtOrderRules.ReadableAmongAsync(db, db.Access, reports, cancellationToken);
        return new CourtOrderObstacle(line.Id, HeldForItsProsecution) { About = [ToldOf(reports, open)] };
    }

    /// <summary>
    /// The reports of the evidence that a filing sent on the person holds. The filing goes with the arrest or the citation, also when an arrest was
    /// taken off the incident since: the evidence of that incident, and of what is linked to it, is then held by nothing else.
    /// </summary>
    private static async Task<IReadOnlyList<(string OwnerType, Guid OwnerId)>> FiledAsync(IApplicationDbContext db, IQueryable<CaseFiling> filings, CancellationToken cancellationToken)
    {
        var incidents = await filings.Select(f => f.IncidentId).Distinct().ToListAsync(cancellationToken);
        if (incidents.Count == 0)
            return [];
        var held = EvidenceHoldFacts.Derived(db, EvidenceHoldFacts.Listed(db)).Where(h =>
            h.SourceType == EvidenceHoldSource.Incident && incidents.Contains(h.SourceId) && h.Reason == EvidenceHoldReason.ProsecutionPending);
        return (await InCustody(db).Where(i => held.Any(h => h.PropertyItemId == i.PropertyItemId)).Select(i => new { i.OwnerType, i.OwnerId }).Distinct()
            .ToListAsync(cancellationToken)).Select(i => (i.OwnerType, i.OwnerId)).ToList();
    }

    /// <summary>
    /// The filings that go with the arrest or the citation: those for the arrest, and those against its person on a report it is on, that say
    /// no arrest. Where one may be for another of theirs the removal refuses it.
    /// </summary>
    private static async Task<IQueryable<CaseFiling>> FiledForAsync(
        IApplicationDbContext db, Guid id, IReadOnlyCollection<Guid> people, CancellationToken cancellationToken)
    {
        var incidents = await db.IncidentArrestLinks.Where(l => l.ArrestId == id).Select(l => l.IncidentId)
            .Concat(db.IncidentCitationLinks.Where(l => l.CitationId == id).Select(l => l.IncidentId)).ToListAsync(cancellationToken);
        // The report the arrest was made on is one of them also when the two were unlinked since.
        incidents.AddRange(await db.Arrests.ReadToDecide(db.Access).Where(a => a.Id == id && a.PrimaryIncidentId != null).Select(a => a.PrimaryIncidentId!.Value)
            .ToListAsync(cancellationToken));
        return db.CaseFilings.Where(f => f.ArrestId == id || (f.ArrestId == null && people.Contains(f.DefendantNameId) && incidents.Contains(f.IncidentId)));
    }

    private static Task<bool> ListsAsync(IApplicationDbContext db, string ownerType, Guid ownerId, CancellationToken cancellationToken)
    {
        var listed = EvidenceHoldFacts.Listed(db).Where(p => p.OwnerType == ownerType && p.OwnerId == ownerId);
        return InCustody(db).AnyAsync(i => listed.Any(p => p.PropertyItemId == i.PropertyItemId), cancellationToken);
    }

    private static IQueryable<EvidenceItem> InCustody(IApplicationDbContext db)
    {
        var agencyId = db.Access.AgencyId;
        return db.EvidenceItems.AsNoTracking().Where(i => i.AgencyId == agencyId && i.Status != EvidenceStatus.Disposed);
    }
}
