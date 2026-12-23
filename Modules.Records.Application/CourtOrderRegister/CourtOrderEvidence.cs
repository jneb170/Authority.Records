using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Evidence.Holds;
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
/// it. Evidence taken in on the record itself, and a hold or a release that names it, refuse it by the store catalog.
/// </summary>
internal static class CourtOrderEvidence
{
    private const string Held = "It holds evidence that is still in custody. The evidence has to be dealt with first.";

    public static async Task<IReadOnlyList<CourtOrderObstacle>> HeldAsync(
        IApplicationDbContext db, IReadOnlyList<CourtOrderScopeLine> lines, CancellationToken cancellationToken)
    {
        var obstacles = new List<CourtOrderObstacle>();
        foreach (var line in lines.Where(l => CourtOrders.TakesAway(l.Disposition)))
            if (await HoldsAsync(db, line, cancellationToken))
                obstacles.Add(new CourtOrderObstacle(line.Id, Held));
        return obstacles;
    }

    private static async Task<bool> HoldsAsync(IApplicationDbContext db, CourtOrderScopeLine line, CancellationToken cancellationToken)
    {
        var id = line.RecordId;
        switch (line.RecordType)
        {
            // The record stays with its links, and what is held through them stays held (D17). A filing goes only where nobody takes the person's place.
            case CourtOrders.ArrestRecord or CourtOrders.CitationRecord when line.Disposition == CourtOrders.ReIdentify:
                return await ListsAsync(db, line.RecordType == CourtOrders.ArrestRecord ? InvolvementOwnerTypes.Arrest : InvolvementOwnerTypes.Citation, id, cancellationToken)
                       || (line.SubstituteNameId is null && await FiledAsync(db, await FiledForAsync(db, line, cancellationToken), cancellationToken));
            case CourtOrders.ArrestRecord:
                return await ListsAsync(db, InvolvementOwnerTypes.Arrest, id, cancellationToken)
                       || (await EvidenceHoldFacts.ThroughLinksAsync(db, [id],
                           await db.IncidentArrestLinks.Where(l => l.ArrestId == id).Select(l => l.IncidentId).ToListAsync(cancellationToken),
                           orCounted: false, cancellationToken)).Count > 0
                       || await FiledAsync(db, db.CaseFilings.Where(f => f.ArrestId == id), cancellationToken);
            case CourtOrders.CitationRecord:
                return await ListsAsync(db, InvolvementOwnerTypes.Citation, id, cancellationToken)
                       || (await EvidenceHoldFacts.ThroughLinksAsync(db, [id],
                           await db.IncidentCitationLinks.Where(l => l.CitationId == id).Select(l => l.IncidentId).ToListAsync(cancellationToken),
                           orCounted: false, cancellationToken)).Count > 0;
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
    /// Whether a filing sent for the arrest holds evidence. The filing goes with the arrest, and names it also when the arrest was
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

    /// <summary>The filings that go with the wrongly named person: those for the arrest, and those against them on a report the arrest or the citation is on.</summary>
    private static async Task<IQueryable<CaseFiling>> FiledForAsync(IApplicationDbContext db, CourtOrderScopeLine line, CancellationToken cancellationToken)
    {
        var id = line.RecordId;
        var people = line.PersonNameId is { } person ? (await CourtOrderInvolvements.PersonAsync(db, db.Access, person, cancellationToken)).ToList() : [];
        var incidents = await db.IncidentArrestLinks.Where(l => l.ArrestId == id).Select(l => l.IncidentId)
            .Concat(db.IncidentCitationLinks.Where(l => l.CitationId == id).Select(l => l.IncidentId)).ToListAsync(cancellationToken);
        // The report the arrest was made on is one of them also when the two were unlinked since.
        incidents.AddRange(await db.Arrests.ReadToDecide(db.Access).Where(a => a.Id == id && a.PrimaryIncidentId != null).Select(a => a.PrimaryIncidentId!.Value)
            .ToListAsync(cancellationToken));
        return db.CaseFilings.Where(f => f.ArrestId == id || (people.Contains(f.DefendantNameId) && incidents.Contains(f.IncidentId)));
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
