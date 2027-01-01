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
/// owner, 29 December 2026). An item the order itself says to return or destroy does, until that is done (<see cref="DirectedAsync"/>). Once somebody says that it is done, whoever
/// carries the order out is shown what is in custody all the same (<see cref="StillHeldAsync"/>).
/// </para>
/// <para>
/// <b>A filing that goes</b>, under any line, stops the order where nothing else holds an item for a prosecution (<see cref="HeldByFilingsAsync"/>).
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
        + "Record on this record that the prosecution has ended, or deal with the evidence, first.";

    private const string HeldByFiling =
        "A filing goes with it, and without that filing nothing holds evidence for a prosecution any more. "
        + "Record on the report of its case that the prosecution has ended, or deal with the evidence, first.";

    // The prosecution of the arrest had ended, and the filing took it up again: only what is recorded on the arrest ends it (1.11, D11).
    private const string HeldByFilingOfArrest =
        "A filing goes with it, and without that filing nothing holds evidence for a prosecution any more. "
        + "Record on the arrest it names that the prosecution has ended, or deal with the evidence, first.";

    private const string RequestOpen =
        "A request to dispose of evidence says that this order directs it, and is still open. It has to be carried out first.";

    private const string KeptLonger =
        "Evidence on another report is kept for a time that counts from this record, and could be disposed of sooner without it. Place a hold on that evidence first.";

    /// <param name="evidenceInUse">Whether the agency has the evidence module on (<see cref="KnownAsync"/>).</param>
    public static async Task<IReadOnlyList<CourtOrderObstacle>> HeldAsync(
        IApplicationDbContext db, IAgencyTimeZoneProvider zones, bool evidenceInUse, IReadOnlyList<CourtOrderScopeLine> lines, CancellationToken cancellationToken)
    {
        var obstacles = new List<CourtOrderObstacle>();
        foreach (var line in lines.Where(l => l.Disposition == CourtOrders.Remove))
            if (await HoldsAsync(db, evidenceInUse, line, cancellationToken) is { } obstacle)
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
    /// The lines with which a filing goes that is all that holds an item in custody for a prosecution (1.11, D11): the hold would end with no release and no trace, as that
    /// of a record that goes would. Asked of the filings the plan takes, under any line, so of none that somebody else is given (D17). Where anything else holds
    /// the item for a prosecution, such as somebody else's filing or an arrest that stays, the item is held as before.
    /// </summary>
    /// <param name="going">Every filing that goes (<see cref="CourtOrderRemovalPlan.Filings"/>).</param>
    /// <param name="refused">The lines that evidence stands in the way of already (<see cref="HeldAsync"/>): that comes first there.</param>
    public static async Task<IReadOnlyList<CourtOrderObstacle>> HeldByFilingsAsync(
        IApplicationDbContext db, bool evidenceInUse, IReadOnlyList<(Guid FilingId, Guid LineId)> going, IReadOnlySet<Guid> refused, CancellationToken cancellationToken)
    {
        var lineOf = going.ToDictionary(f => f.FilingId, f => f.LineId);
        var ends = (await EvidenceHoldFacts.ByFilingsAloneAsync(db, lineOf.Keys.ToList(), cancellationToken)).Where(e => !refused.Contains(lineOf[e.FilingId])).ToList();
        if (ends.Count == 0)
            return [];
        var known = await KnownAsync(db, evidenceInUse, ends.Select(e => (e.ItemId, e.OwnerType, e.OwnerId)), cancellationToken);
        // The reports that list the item: through one of them the filing holds it, which may be another than the one it was taken in on.
        var open = await CourtOrderRules.ReadableAmongAsync(db, db.Access, ends.Select(e => (e.ListedOnType, e.ListedOnId)), cancellationToken);
        var ids = ends.Select(e => e.FilingId).Distinct().ToList();
        var filings = await db.CaseFilings.AsNoTracking().Where(f => ids.Contains(f.Id)).Select(f => new { f.Id, f.CaseId, f.ArrestId }).ToListAsync(cancellationToken);
        return filings.Select(filing =>
        {
            // Told of the items they may know of alone: which record to go to says nothing of any other.
            var told = ends.Where(e => e.FilingId == filing.Id && known.Contains(e.ItemId) && open.Contains((e.ListedOnType, e.ListedOnId))).ToList();
            return new CourtOrderObstacle(lineOf[filing.Id],
                told.Count == 0 ? CarryOutCourtOrderHandler.HiddenReason : told.Exists(e => e.OfArrest) ? HeldByFilingOfArrest : HeldByFiling)
            {
                // The case that has the filing, and the arrest it is for (a court may have sealed it since: 3.3 B15 g).
                About = [(CourtOrders.CaseRecord, filing.CaseId), .. filing.ArrestId is { } arrest ? [(CourtOrders.ArrestRecord, arrest)] : Array.Empty<(string, Guid)>()],
            };
        }).ToList();
    }

    /// <summary>
    /// What the order itself says becomes of evidence: to return an item, say, or destroy it. That is done before an order that takes a person out of a record is
    /// called carried out. It is read from an open request to dispose of evidence that names this order as directing it (1.11, D28), under whatever line the item is, and from what
    /// was answered on the order (<see cref="CourtOrder.EvidenceAnswer"/>): an item that nobody put on a request is known to nobody else.
    /// </summary>
    /// <param name="evidenceInUse">Whether the agency has the evidence module on (<see cref="KnownAsync"/>).</param>
    /// <param name="readable">The lines whose record the caller may know of (<see cref="CourtOrderRules.ReadableLinesAsync"/>).</param>
    /// <returns>
    /// What stands in the way whatever was answered, and the lines that take a person out of a record on which an item is in custody, which a refusal says while what the order directs is not
    /// done. An item that the caller may not know of is not one they can go ahead with, so it stands in the way until somebody carries the order out who may.
    /// </returns>
    public static async Task<(IReadOnlyList<CourtOrderObstacle> Obstacles, IReadOnlyList<Guid> WithEvidence)> DirectedAsync(
        IApplicationDbContext db, bool evidenceInUse, Guid orderId, IReadOnlyList<CourtOrderScopeLine> lines, IReadOnlySet<Guid> readable, CancellationToken cancellationToken)
    {
        if (lines.Count == 0)
            return ([], []);
        var staying = lines.Where(l => CourtOrders.TakesPersonOut(l.Disposition)).ToList();
        var incidentOf = await IncidentsOfCasesAsync(db, lines, cancellationToken);
        var recordOf = lines.ToDictionary(l => l.Id, l => incidentOf.GetValueOrDefault(l.RecordId, l.RecordId));
        var there = await OnRecordsAsync(db, recordOf.Values, cancellationToken);

        var agencyId = db.Access.AgencyId;
        var naming = db.EvidenceDispositionRequests.AsNoTracking().Where(r => r.AgencyId == agencyId
            && r.TermsVersions.Any(t => t.Version == r.TermsVersion && t.CourtOrderId == orderId && t.OrderDirectsDisposition));
        var directed = await InCustody(db)
            .Where(i => naming.Any(r => r.Items.Any(x => x.EvidenceItemId == i.Id && x.State == EvidenceDispositionItemState.Open)))
            .Select(i => new { i.Id, i.OwnerType, i.OwnerId }).ToListAsync(cancellationToken);

        var known = await KnownAsync(
            db, evidenceInUse, [.. there.Select(i => (i.Id, i.OwnerType, i.OwnerId)), .. directed.Select(i => (i.Id, i.OwnerType, i.OwnerId))], cancellationToken);
        // Said at a line that is about the item: one the caller is told of where there is one, so that where none is they are not told of the request either, as its own
        // page does not tell them of the order (EvidenceDispositionOrders.KeptFromAsync). An item that is on none of the order's records any more is the order's all
        // the same, and is said of the first record that a person is taken out of, or of the first there is.
        var byLine = lines.OrderByDescending(l => readable.Contains(l.Id)).ThenByDescending(l => CourtOrders.TakesPersonOut(l.Disposition)).ToList();
        var obstacles = directed.GroupBy(i => byLine.Find(l => there.Exists(t => t.Id == i.Id && t.On == recordOf[l.Id]))?.Id ?? (staying.Count > 0 ? staying[0] : lines[0]).Id)
            .Select(g => new CourtOrderObstacle(g.Key, g.Any(i => known.Contains(i.Id)) ? RequestOpen : CarryOutCourtOrderHandler.HiddenReason)).ToList();

        var withEvidence = new List<Guid>();
        foreach (var line in staying)
        {
            var items = there.Where(t => t.On == recordOf[line.Id]).Select(t => t.Id).ToList();
            var theirs = readable.Contains(line.Id) ? items.Count(known.Contains) : 0;
            if (theirs > 0)
                withEvidence.Add(line.Id);
            if (theirs < items.Count)
                obstacles.Add(new CourtOrderObstacle(line.Id, CarryOutCourtOrderHandler.HiddenReason));
        }
        return (obstacles, withEvidence);
    }

    /// <summary>
    /// The evidence still in custody on the order's records and on the reports linked to them. The system cannot tell an item that the order does not speak of from one that was forgotten, and on a
    /// linked report the order holds nothing, so once it is carried out nothing says that an item there was ever the order's. So whoever answers sees them, and nobody carries the order out on the
    /// word that all is done (<see cref="CourtOrders.EvidenceDone"/>) without having been shown them.
    /// </summary>
    /// <param name="evidenceInUse">Whether the agency has the evidence module on (<see cref="KnownAsync"/>).</param>
    /// <param name="readable">The lines whose record the caller may know of (<see cref="CourtOrderRules.ReadableLinesAsync"/>).</param>
    /// <returns>
    /// The items the caller may know of, each once, at the line whose own record lists it or else at the first that is linked to the report that does. And the lines at which they cannot look: the
    /// record or a linked report is closed to them, or the property room does not show them every item. That is asked of the records and of what the caller holds and not of any item, so that
    /// being refused there does not tell them that there is one.
    /// </returns>
    public static async Task<(IReadOnlyList<CourtOrderEvidenceHeldDto> Items, IReadOnlyList<Guid> Unseen)> StillHeldAsync(
        IApplicationDbContext db, bool evidenceInUse, CourtOrder courtOrder, IReadOnlySet<Guid> readable, CancellationToken cancellationToken)
    {
        var lines = courtOrder.ScopeLines.OrderBy(l => l.AddedAtUtc).ThenBy(l => l.Id).ToList();
        var incidentOf = await IncidentsOfCasesAsync(db, lines, cancellationToken);
        var own = lines.Where(l => l.RecordType is CourtOrders.ArrestRecord or CourtOrders.CitationRecord or CourtOrders.IncidentRecord)
            .Select(l => (LineId: l.Id, Type: l.RecordType, Id: l.RecordId))
            .Concat(lines.Where(l => incidentOf.ContainsKey(l.RecordId)).Select(l => (LineId: l.Id, Type: CourtOrders.IncidentRecord, Id: incidentOf[l.RecordId]))).ToList();
        if (own.Count == 0)
            return ([], []);

        var ids = own.Select(r => r.Id).Distinct().ToList();
        var links = (await db.IncidentArrestLinks.Where(l => ids.Contains(l.ArrestId) || ids.Contains(l.IncidentId))
                .Select(l => new { l.IncidentId, ReportId = l.ArrestId }).ToListAsync(cancellationToken)).Select(l => (l.IncidentId, Type: CourtOrders.ArrestRecord, l.ReportId))
            .Concat((await db.IncidentCitationLinks.Where(l => ids.Contains(l.CitationId) || ids.Contains(l.IncidentId))
                .Select(l => new { l.IncidentId, ReportId = l.CitationId }).ToListAsync(cancellationToken)).Select(l => (l.IncidentId, Type: CourtOrders.CitationRecord, l.ReportId))).ToList();
        // A record's own come first: an item on two of the order's records is said of the one that lists it.
        var order = lines.Select((l, at) => (l.Id, at)).ToDictionary(l => l.Id, l => l.at);
        var reports = own.OrderBy(r => order[r.LineId]).Concat(own.OrderBy(r => order[r.LineId]).SelectMany(r => links
            .Where(l => r.Type == CourtOrders.IncidentRecord ? l.IncidentId == r.Id : l.Type == r.Type && l.ReportId == r.Id)
            .Select(l => r.Type == CourtOrders.IncidentRecord ? (r.LineId, l.Type, Id: l.ReportId) : (r.LineId, Type: CourtOrders.IncidentRecord, Id: l.IncidentId)))).ToList();

        var there = await OnRecordsAsync(db, reports.Select(r => r.Id), cancellationToken);
        var known = await KnownAsync(db, evidenceInUse, there.Select(i => (i.Id, i.OwnerType, i.OwnerId)), cancellationToken);
        var open = await CourtOrderRules.ReadableAmongAsync(db, db.Access, reports.Select(r => (r.Type, r.Id)), cancellationToken);
        var seesEveryItem = !evidenceInUse || db.Access.ScopeFor(Permissions.EvidenceRead) == PermissionScope.Agency;

        var items = reports.Where(r => readable.Contains(r.LineId) && open.Contains((r.Type, r.Id)))
            .SelectMany(r => there.Where(i => i.On == r.Id && known.Contains(i.Id)).Select(i => new CourtOrderEvidenceHeldDto(i.Id, i.Tag, r.LineId, courtOrder.LeavesEvidence(i.Id))))
            .DistinctBy(i => i.ItemId).OrderBy(i => order[i.LineId]).ThenBy(i => i.TagNumber, StringComparer.Ordinal).ToList();
        // The last of these is the one that an item decides: taken in on a report that is closed to them, and listed on one that is not.
        var unseen = reports.Where(r => !readable.Contains(r.LineId) || !open.Contains((r.Type, r.Id)) || !seesEveryItem || there.Exists(i => i.On == r.Id && !known.Contains(i.Id)))
            .Select(r => r.LineId).Distinct().ToList();
        return (items, unseen);
    }

    /// <summary>The incident of each case on the order, by the case: a case has the evidence of its incident.</summary>
    private static async Task<Dictionary<Guid, Guid>> IncidentsOfCasesAsync(IApplicationDbContext db, IReadOnlyList<CourtOrderScopeLine> lines, CancellationToken cancellationToken)
    {
        var cases = lines.Where(l => l.RecordType == CourtOrders.CaseRecord).Select(l => l.RecordId).ToList();
        return cases.Count == 0 ? []
            : await db.Cases.ReadToDecide(db.Access).Where(c => cases.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.IncidentId, cancellationToken);
    }

    /// <summary>An item in custody that a report lists, or that was taken in on it. <see cref="OwnerId"/> is the report it was taken in on.</summary>
    private sealed record ItemOn(Guid On, Guid Id, string Tag, string OwnerType, Guid OwnerId);

    private static async Task<List<ItemOn>> OnRecordsAsync(IApplicationDbContext db, IEnumerable<Guid> reportIds, CancellationToken cancellationToken)
    {
        var records = reportIds.Distinct().ToList();
        return (await EvidenceHoldFacts.Listed(db).Where(p => records.Contains(p.OwnerId))
                .Join(InCustody(db), p => p.PropertyItemId, i => i.PropertyItemId, (p, i) => new { On = p.OwnerId, i.Id, i.TagNumber, i.OwnerType, i.OwnerId })
                .Concat(InCustody(db).Where(i => records.Contains(i.OwnerId)).Select(i => new { On = i.OwnerId, i.Id, i.TagNumber, i.OwnerType, i.OwnerId }))
                .Distinct().ToListAsync(cancellationToken))
            .Select(i => new ItemOn(i.On, i.Id, i.TagNumber, i.OwnerType, i.OwnerId)).ToList();
    }

    /// <summary>
    /// Of <paramref name="items"/>, those the caller may know of: they may open the report it was taken in on, a sealed one above all being closed to them (3.3, B9), and the
    /// property room's own pages show them the item (<c>evidence.read</c>, its scope and the report's restrictions; 1.11, D23 and D24). Where every item that a refusal is about
    /// is another, it says only that something stands in the way. With the module off those pages show nobody anything, so the report alone decides: an order would
    /// otherwise wait for somebody who does not exist.
    /// </summary>
    private static async Task<IReadOnlySet<Guid>> KnownAsync(
        IApplicationDbContext db, bool evidenceInUse, IEnumerable<(Guid Id, string OwnerType, Guid OwnerId)> items, CancellationToken cancellationToken)
    {
        var all = items.Distinct().ToList();
        var open = await CourtOrderRules.ReadableAmongAsync(db, db.Access, all.Select(i => (i.OwnerType, i.OwnerId)), cancellationToken);
        var ids = all.Where(i => open.Contains((i.OwnerType, i.OwnerId))).Select(i => i.Id).ToHashSet();
        if (evidenceInUse && ids.Count > 0)
            ids = (await db.EvidenceItems.AsNoTracking().WhereVisibleTo(db.Access).Where(i => ids.Contains(i.Id)).Select(i => i.Id).ToListAsync(cancellationToken)).ToHashSet();
        return ids;
    }

    private static async Task<CourtOrderObstacle?> HoldsAsync(
        IApplicationDbContext db, bool evidenceInUse, CourtOrderScopeLine line, CancellationToken cancellationToken)
    {
        var id = line.RecordId;
        var held = new CourtOrderObstacle(line.Id, Held);
        switch (line.RecordType)
        {
            case CourtOrders.ArrestRecord:
                return await ListsAsync(db, InvolvementOwnerTypes.Arrest, id, cancellationToken) ? held
                    : await HeldForItsProsecutionAsync(db, evidenceInUse, line,
                        await db.IncidentArrestLinks.Where(l => l.ArrestId == id).Select(l => l.IncidentId).ToListAsync(cancellationToken), cancellationToken);
            case CourtOrders.CitationRecord:
                return await ListsAsync(db, InvolvementOwnerTypes.Citation, id, cancellationToken) ? held
                    : await HeldForItsProsecutionAsync(db, evidenceInUse, line,
                        await db.IncidentCitationLinks.Where(l => l.CitationId == id).Select(l => l.IncidentId).ToListAsync(cancellationToken), cancellationToken);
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
    /// An arrest or a citation that lists no evidence holds that of the reports it is linked to for its own prosecution alone. The way on is then to say that the prosecution has
    /// ended, not to dispose of evidence that stays with its report, and the refusal says so. A filing that goes with it is asked with every other (<see cref="HeldByFilingsAsync"/>).
    /// </summary>
    private static async Task<CourtOrderObstacle?> HeldForItsProsecutionAsync(
        IApplicationDbContext db, bool evidenceInUse, CourtOrderScopeLine line, IReadOnlyCollection<Guid> incidents, CancellationToken cancellationToken)
    {
        var through = (await EvidenceHoldFacts.ThroughLinksAsync(db, [line.RecordId], incidents, orCounted: false, cancellationToken)).Select(h => h.ItemId).ToList();
        if (through.Count == 0)
            return null;
        // Told only to somebody who may open the report that is linked and lists it, too: that it does is what the refusal says.
        var items = await InCustody(db).Where(i => through.Contains(i.Id))
            .Join(EvidenceHoldFacts.Listed(db).Where(p => p.OwnerType == InvolvementOwnerTypes.Incident && incidents.Contains(p.OwnerId)), i => i.PropertyItemId, p => p.PropertyItemId,
                (i, p) => new { i.Id, i.OwnerType, i.OwnerId, ListedOn = p.OwnerId })
            .Distinct().ToListAsync(cancellationToken);
        var known = await KnownAsync(db, evidenceInUse, items.Select(i => (i.Id, i.OwnerType, i.OwnerId)), cancellationToken);
        var open = await CourtOrderRules.ReadableIdsAsync(db, db.Access, CourtOrders.IncidentRecord, items.Select(i => i.ListedOn).Distinct().ToList(), cancellationToken);
        return new CourtOrderObstacle(line.Id,
            items.Exists(i => known.Contains(i.Id) && open.Contains(i.ListedOn)) ? HeldForItsProsecution : CarryOutCourtOrderHandler.HiddenReason);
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
