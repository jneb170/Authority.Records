using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.Application.Evidence.Items;

/// <summary>
/// The report guards of roadmap 1.11, D26: while the agency holds a property item in evidence (an evidence item of the agency
/// not disposed of), the item stays on every one of the agency's reports that records it, and none of those reports is
/// deleted, so the evidence always leads back to the report that explains it and no report correction quietly ends a hold
/// (D11: each report holds it). Voiding such a report stays allowed (it holds the item, <c>ReportVoided</c>, PR 4a). The link of an
/// arrest or a citation to an incident is part of it (PR 4a): each holds the other's evidence through it.
/// </summary>
/// <remarks>
/// <para>
/// A check and the intake it races are made to conflict, so they cannot both pass: each first writes, in its own save, the
/// concurrency token of the shared property item it concerns (<see cref="HoldPropertyItemsAsync"/>), then checks. An unlink holds
/// its entry's item, a delete the items of the report's property entries, an intake its item before it checks again that the
/// entry and the report are still there, and so does a custodian who finds an item written off. Whichever of two at once saves second meets a changed row and is a concurrency conflict
/// ("read it again and retry"); one that read the token after the other saved finds the item held, or the entry gone. The token
/// is the property item's, not the report's or the entry's, so the write changes nothing a report says or who took part in it.
/// </para>
/// Both read the agency's evidence past the caller's own <c>evidence.read</c> (an officer who may delete a draft may see none of
/// its evidence, or not hold the module at all): they decide, and answer only with <see cref="Code"/>, never naming the item, its
/// tag or its state. The agency is the report's own (the caller reached the report through the active agency's filter).
/// </remarks>
internal static class EvidenceReportGuard
{
    /// <summary>The refusal's code: the report holds property the agency keeps in evidence.</summary>
    public const string Code = "evidence.report.held";

    /// <summary>Refuses unlinking an entry of <paramref name="propertyItemId"/> from any of the agency's reports while it is held.</summary>
    public static async Task EnsureEntryMayBeUnlinkedAsync(IApplicationDbContext db, Guid agencyId, Guid propertyItemId,
        CancellationToken cancellationToken)
    {
        await HoldPropertyItemsAsync(db, [propertyItemId], cancellationToken);
        if (await HeldAsync(db, agencyId, [propertyItemId], cancellationToken))
            throw new DomainException(Code,
                "The agency holds this item in evidence, so it stays on the report: the evidence must lead back to every report that records it.");
    }

    /// <summary>Refuses deleting a report of the agency that records property the agency holds in evidence.</summary>
    public static async Task EnsureReportMayBeDeletedAsync(IApplicationDbContext db, Guid agencyId, string ownerType, Guid ownerId,
        CancellationToken cancellationToken)
    {
        // The entries on the report now (an unlinked entry is soft deleted, and the filter leaves it out), of any role.
        var items = await db.PropertyInvolvements.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && p.OwnerType == ownerType && p.OwnerId == ownerId)
            .Select(p => p.PropertyItemId)
            .Distinct()
            .ToListAsync(cancellationToken);
        if (items.Count == 0)
            return;
        await HoldPropertyItemsAsync(db, items, cancellationToken);
        if (await HeldAsync(db, agencyId, items, cancellationToken))
            throw new DomainException(Code,
                "Property on this report is held in evidence, so the report cannot be deleted. Void it instead.");
    }

    /// <summary>
    /// To be asked before ending the links between <paramref name="linkedReportIds"/> (arrests or citations) and <paramref name="incidentIds"/>, or
    /// deleting the report at either end of them: refused while a link holds evidence (<see cref="EvidenceHoldFacts.ThroughLinksAsync"/>),
    /// since the hold would end with no release and no trace of one (D11), and once what held it has ended, since the days the evidence is
    /// still kept count from that (D12) and would be cut short as quietly. Someone who may release a hold may (<c>evidence.hold</c>), for
    /// an arrest linked to the wrong incident, which is no conclusion to record: the caller's save then records each release.
    /// </summary>
    /// <param name="linkHolds">The user's; without it a held link is refused.</param>
    /// <param name="ownerType">The report the caller is changing, for the message.</param>
    public static async Task EndLinksAsync(IApplicationDbContext db, EvidenceLinkHolds? linkHolds, string ownerType,
        IReadOnlyCollection<Guid> linkedReportIds, IReadOnlyCollection<Guid> incidentIds, CancellationToken cancellationToken)
    {
        if (linkedReportIds.Count == 0 || incidentIds.Count == 0)
            return;
        var held = await EvidenceHoldFacts.ThroughLinksAsync(db, linkedReportIds, incidentIds, orCounted: true, cancellationToken);
        if (held.Count == 0)
            return;
        if (linkHolds is { MayRelease: true })
        {
            await linkHolds.ReleaseAsync(db, held, cancellationToken);
            return;
        }
        var linked = ownerType == InvolvementOwnerTypes.Incident ? "an arrest or a citation" : "an incident";
        throw new DomainException(Code,
            $"Evidence is kept because this {ownerType.ToLowerInvariant()} and {linked} are linked, so only someone who may release held "
            + $"evidence, such as a supervisor, can end the link or delete the {ownerType.ToLowerInvariant()}.");
    }

    /// <summary>
    /// Refuses an item written off and found since, when the agency took its property into evidence again meanwhile (D1: one active item for
    /// each), or its report is deleted or no longer lists it, which nothing stopped once its custody had ended.
    /// </summary>
    public static async Task EnsureMayBeHeldAgainAsync(IApplicationDbContext db, EvidenceItem item, CancellationToken cancellationToken)
    {
        await HoldPropertyItemsAsync(db, [item.PropertyItemId], cancellationToken);
        if (await HeldAsync(db, item.AgencyId, [item.PropertyItemId], cancellationToken))
            throw new DomainException("evidence.already-held", "The agency has taken this item into evidence again since it was written off.");
        var listed = await db.PropertyInvolvements.AsNoTracking().AnyAsync(p => p.AgencyId == item.AgencyId && p.PropertyItemId == item.PropertyItemId
            && p.OwnerType == item.OwnerType && p.OwnerId == item.OwnerId, cancellationToken);
        if (!listed || !await ReportStandsAsync(db, item.OwnerType, item.OwnerId, cancellationToken))
            throw new DomainException(Code,
                "The report the item was taken in from is gone, or no longer lists it. Take it into evidence again from the report that lists it now.");
    }

    /// <summary>The report is there and not deleted, whether or not the caller may see it.</summary>
    private static Task<bool> ReportStandsAsync(IApplicationDbContext db, string ownerType, Guid ownerId, CancellationToken cancellationToken) =>
        ownerType switch
        {
            InvolvementOwnerTypes.Incident => db.Incidents.ReadToDecide(db.Access).AnyAsync(r => !r.IsDeleted && r.Id == ownerId, cancellationToken),
            InvolvementOwnerTypes.Arrest => db.Arrests.ReadToDecide(db.Access).AnyAsync(r => !r.IsDeleted && r.Id == ownerId, cancellationToken),
            InvolvementOwnerTypes.Citation => db.Citations.ReadToDecide(db.Access).AnyAsync(r => !r.IsDeleted && r.Id == ownerId, cancellationToken),
            _ => Task.FromResult(false),
        };

    /// <summary>
    /// Writes, in the caller's save, the concurrency token of each property item of <paramref name="propertyItemIds"/>, so two of
    /// an intake, an unlink and a delete concerning one item at the same moment conflict (see the remarks). Read before the check
    /// it guards.
    /// </summary>
    public static async Task HoldPropertyItemsAsync(IApplicationDbContext db, IReadOnlyCollection<Guid> propertyItemIds,
        CancellationToken cancellationToken)
    {
        foreach (var item in await db.PropertyItems.Where(p => propertyItemIds.Contains(p.Id)).ToListAsync(cancellationToken))
            db.TouchConcurrencyToken(item);
    }

    private static Task<bool> HeldAsync(IApplicationDbContext db, Guid agencyId, IReadOnlyCollection<Guid> propertyItemIds,
        CancellationToken cancellationToken)
        => db.EvidenceItems.AsNoTracking().AnyAsync(
            i => i.AgencyId == agencyId && propertyItemIds.Contains(i.PropertyItemId) && i.Status != EvidenceStatus.Disposed, cancellationToken);
}
