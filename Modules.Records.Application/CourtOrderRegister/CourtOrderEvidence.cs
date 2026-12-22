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
/// with first. So is an order that takes a person out of such a report (the specification, A2). Evidence taken in on the record itself, and a hold or a release that names it, refuse it by the store catalog.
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
            case CourtOrders.ArrestRecord:
                return await ListsAsync(db, InvolvementOwnerTypes.Arrest, id, cancellationToken)
                       || (await EvidenceHoldFacts.ThroughLinksAsync(db, [id],
                           await db.IncidentArrestLinks.Where(l => l.ArrestId == id).Select(l => l.IncidentId).ToListAsync(cancellationToken),
                           orCounted: false, cancellationToken)).Count > 0
                       || await FiledAsync(db, id, cancellationToken);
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
    private static async Task<bool> FiledAsync(IApplicationDbContext db, Guid arrestId, CancellationToken cancellationToken)
    {
        var incidents = await db.CaseFilings.Where(f => f.ArrestId == arrestId).Select(f => f.IncidentId).Distinct().ToListAsync(cancellationToken);
        if (incidents.Count == 0)
            return false;
        var held = EvidenceHoldFacts.Derived(db, EvidenceHoldFacts.Listed(db)).Where(h =>
            h.SourceType == EvidenceHoldSource.Incident && incidents.Contains(h.SourceId) && h.Reason == EvidenceHoldReason.ProsecutionPending);
        return await InCustody(db).AnyAsync(i => held.Any(h => h.PropertyItemId == i.PropertyItemId), cancellationToken);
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
