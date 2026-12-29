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
/// The evidence a removed record holds in custody (roadmap 1.11, D11, D26 and D28): an item it lists, wherever the item was taken
/// in, and one held only because it is linked to another report, or because its case is open or filed. Such a hold would end with
/// the record, with no release and no trace, on evidence that may be on a report that stays, so the order is refused: the item is dealt
/// with first. So is an order that takes a person out of such a report (the specification, A2), or a wrongly named one off an arrest or a citation that lists
/// it. Evidence taken in on the record itself, and a hold on it, are the removal's own to ask of (CourtOrderRemoval.Evidence).
/// Nor does an order quietly bring forward the day on which evidence of a report that stays may be disposed of (1.11, D12): where that day counts from the
/// end of a record that goes, or of its prosecution, somebody places a hold on the evidence first (roadmap 1.20 PR 4d).
/// </summary>
internal static class CourtOrderEvidence
{
    private const string Held = "It holds evidence that is still in custody. The evidence has to be dealt with first.";

    private const string KeptLonger =
        "Evidence on another report is kept for a time that counts from this record, and could be disposed of sooner without it. Place a hold on that evidence first.";

    /// <param name="personNames">For each line, the name records of its person (<see cref="CourtOrderRepeat.PersonNamesAsync"/>), as the removal has them.</param>
    public static async Task<IReadOnlyList<CourtOrderObstacle>> HeldAsync(
        IApplicationDbContext db, IAgencyTimeZoneProvider zones, IReadOnlyList<CourtOrderScopeLine> lines, ILookup<Guid, Guid> personNames,
        CancellationToken cancellationToken)
    {
        var obstacles = new List<CourtOrderObstacle>();
        foreach (var line in lines.Where(l => CourtOrders.TakesAway(l.Disposition)))
            if (await HoldsAsync(db, line, personNames[line.Id].ToList(), cancellationToken))
                obstacles.Add(new CourtOrderObstacle(line.Id, Held));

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

    private static async Task<bool> HoldsAsync(
        IApplicationDbContext db, CourtOrderScopeLine line, IReadOnlyCollection<Guid> people, CancellationToken cancellationToken)
    {
        var id = line.RecordId;
        switch (line.RecordType)
        {
            // The record stays with its links, and what is held through them stays held (D17). A filing goes only where nobody takes the person's place.
            case CourtOrders.ArrestRecord or CourtOrders.CitationRecord when line.Disposition == CourtOrders.ReIdentify:
                return await ListsAsync(db, line.RecordType == CourtOrders.ArrestRecord ? InvolvementOwnerTypes.Arrest : InvolvementOwnerTypes.Citation, id, cancellationToken)
                       || (line.SubstituteNameId is null && await FiledAsync(db, await FiledForAsync(db, id, people, cancellationToken), cancellationToken));
            case CourtOrders.ArrestRecord:
                return await ListsAsync(db, InvolvementOwnerTypes.Arrest, id, cancellationToken)
                       || (await EvidenceHoldFacts.ThroughLinksAsync(db, [id],
                           await db.IncidentArrestLinks.Where(l => l.ArrestId == id).Select(l => l.IncidentId).ToListAsync(cancellationToken),
                           orCounted: false, cancellationToken)).Count > 0
                       || await FiledAsync(db, await FiledForAsync(db, id, people, cancellationToken), cancellationToken);
            case CourtOrders.CitationRecord:
                return await ListsAsync(db, InvolvementOwnerTypes.Citation, id, cancellationToken)
                       || (await EvidenceHoldFacts.ThroughLinksAsync(db, [id],
                           await db.IncidentCitationLinks.Where(l => l.CitationId == id).Select(l => l.IncidentId).ToListAsync(cancellationToken),
                           orCounted: false, cancellationToken)).Count > 0
                       || await FiledAsync(db, await FiledForAsync(db, id, people, cancellationToken), cancellationToken);
            case CourtOrders.IncidentRecord:
                var linked = await db.IncidentArrestLinks.Where(l => l.IncidentId == id).Select(l => l.ArrestId)
                    .Concat(db.IncidentCitationLinks.Where(l => l.IncidentId == id).Select(l => l.CitationId)).ToListAsync(cancellationToken);
                return await ListsAsync(db, InvolvementOwnerTypes.Incident, id, cancellationToken)
                       || (await EvidenceHoldFacts.ThroughLinksAsync(db, linked, [id], orCounted: false, cancellationToken)).Count > 0;
            case CourtOrders.CaseRecord:
                // What an open case, or its filing, holds: the evidence of its incident and of what is linked to it.
                var incident = await db.Cases.ReadToDecide(db.Access).Where(c => c.Id == id).Select(c => c.IncidentId).FirstOrDefaultAsync(cancellationToken);
                var held = EvidenceHoldFacts.Derived(db, EvidenceHoldFacts.Listed(db)).Where(h =>
                    h.SourceType == EvidenceHoldSource.Incident && h.SourceId == incident
                    && (h.Reason == EvidenceHoldReason.CaseOpen || h.Reason == EvidenceHoldReason.ProsecutionPending));
                return await InCustody(db).AnyAsync(i => held.Any(h => h.PropertyItemId == i.PropertyItemId), cancellationToken);
            default:
                return false;
        }
    }

    /// <summary>
    /// Whether a filing sent on the person holds evidence. The filing goes with the arrest or the citation, also when an arrest was
    /// taken off the incident since: the evidence of that incident, and of what is linked to it, is then held by nothing else.
    /// </summary>
    private static async Task<bool> FiledAsync(IApplicationDbContext db, IQueryable<CaseFiling> filings, CancellationToken cancellationToken)
    {
        var incidents = await filings.Select(f => f.IncidentId).Distinct().ToListAsync(cancellationToken);
        if (incidents.Count == 0)
            return false;
        var held = EvidenceHoldFacts.Derived(db, EvidenceHoldFacts.Listed(db)).Where(h =>
            h.SourceType == EvidenceHoldSource.Incident && incidents.Contains(h.SourceId) && h.Reason == EvidenceHoldReason.ProsecutionPending);
        return await InCustody(db).AnyAsync(i => held.Any(h => h.PropertyItemId == i.PropertyItemId), cancellationToken);
    }

    /// <summary>
    /// The filings that go with the arrest or the citation: those for the arrest, and those against its person, or whoever was wrongly
    /// named on it, on a report it is on, that say no arrest. Where one may be for another of theirs the removal refuses it.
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
