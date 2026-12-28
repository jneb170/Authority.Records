using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Mugshots;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Common;

/// <summary>
/// Access checks for records that hang off an owner by (OwnerType, OwnerId) — narratives, mugshots, involvements and
/// attachments — so they inherit their owner's agency isolation (issue #118) and its deletion (roadmap 1.3, D30).
/// <para>
/// Incidents, arrests and citations belong to one agency; the agency query filter on
/// <see cref="IApplicationDbContext"/> hides another agency's, so an owner that can't be found
/// here is not accessible. Names are the shared master index and are accessible to every agency
/// in the jurisdiction. A case is its agency's, seen through its incident (roadmap 1.8, D10). An owner type this does not
/// know is not accessible. In every case the user must hold the owner's read permission
/// (<see cref="RecordAccess.CanReadOwner"/>, roadmap 1.3), and a deleted owner is found only by a user who may see
/// that type's deleted records (<see cref="RecordAccess.CanSeeDeletedOwner"/>, D30). A narrative linked to no record
/// is visible only to the person who wrote it; a photo linked to no record, only to its agency.
/// </para>
/// </summary>
internal static class AgencyRecordAccess
{
    public static Task<bool> CanAccessOwnerAsync(
        IApplicationDbContext db,
        string ownerType,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        // The owner's read permission too (roadmap 1.3): a narrative or mugshot is part of its owner, so it goes
        // when the owner's module is switched off or the user's roles cannot read that kind of record.
        var access = db.Access;
        if (!access.CanReadOwner(ownerType))
            return Task.FromResult(false);

        // A deleted owner counts only for a user who may see that type's deleted records (D30), so its agency can still
        // restore a narrative on a deleted incident. For everyone else the owner is not found, like an id that does not
        // exist, and so is everything that hangs off it: narratives, photos, people, charges, related records.
        var seeDeleted = access.CanSeeDeletedOwner(ownerType);
        return ownerType switch
        {
            NarrativeOwnerTypes.Incident => db.Incidents
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .AnyAsync(x => x.Id == ownerId && (seeDeleted || !x.IsDeleted), cancellationToken),
            NarrativeOwnerTypes.Arrest => db.Arrests
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .AnyAsync(x => x.Id == ownerId && (seeDeleted || !x.IsDeleted), cancellationToken),
            NarrativeOwnerTypes.Citation => db.Citations
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .AnyAsync(x => x.Id == ownerId && (seeDeleted || !x.IsDeleted), cancellationToken),
            // The shared index (D29): every agency's, but a deleted name or location only for those who may see one, and a
            // name that is only a juvenile subject only for those who may see it (D15).
            "Name" => NameOwnerAsync(db, access, ownerId, seeDeleted, cancellationToken),
            "Location" when !seeDeleted => NotDeletedAsync(db.Locations
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .AnyAsync(x => x.Id == ownerId && x.IsDeleted, cancellationToken)),
            "Property" when !seeDeleted => NotDeletedAsync(db.PropertyItems
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .AnyAsync(x => x.Id == ownerId && x.IsDeleted, cancellationToken)),
            // A holder of location.delete or property.delete keeps the answer they had when these fell through to "yes" (roadmap
            // 1.8, D10): the shared index, deleted or not.
            "Location" or "Property" => Task.FromResult(true),
            // A vehicle through its filters (roadmap 1.9): not a deleted one, nor another agency's unidentified one (D1).
            "Vehicle" => db.Vehicles.AnyAsync(x => x.Id == ownerId, cancellationToken),
            // A case (roadmap 1.8, D10) through its filters: the agency's, its incident's restrictions and the case read scope
            // (the named Visibility filter on cases); a case on a deleted incident only for those who may see one (D30).
            RecordAccess.CaseRecordType => CaseOwnerAsync(db, ownerId, cancellationToken),
            // An owner type with no arm here is refused (D10): answering "visible" is how a new owner type would leak. Every
            // owner type of narratives, mugshots, involvements and attachments has its arm
            // (AttachmentVisibilityTests.Every_owner_type_of_a_records_parts_has_an_arm).
            _ => Task.FromResult(false)
        };
    }

    private static async Task<bool> CaseOwnerAsync(IApplicationDbContext db, Guid caseId, CancellationToken cancellationToken)
    {
        var incidentId = await db.Cases.Where(c => c.Id == caseId).Select(c => (Guid?)c.IncidentId).FirstOrDefaultAsync(cancellationToken);
        return incidentId is { } id && !await CaseVisibility.IsHiddenAsDeletedAsync(db, id, cancellationToken);
    }

    private static async Task<bool> NotDeletedAsync(Task<bool> isDeleted) => !await isDeleted;

    /// <summary>
    /// A name as an owner (D29, D30, D15): asked whether it is hidden or deleted rather than whether it is found, as before, so
    /// an id the index does not hold answers as it did; a name the Visibility filter hides is asked for by the D15 test
    /// itself, since the filter would make it look not deleted.
    /// </summary>
    private static async Task<bool> NameOwnerAsync(
        IApplicationDbContext db, RecordAccess access, Guid nameId, bool seeDeleted, CancellationToken cancellationToken)
    {
        if ((await AgencyScopeExtensions.HiddenNamesAsync(db.JuvenileOnlyNameRecords, access, [nameId], cancellationToken)).Count > 0)
            return false;
        return seeDeleted || await NotDeletedAsync(db.Names
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .AnyAsync(x => x.Id == nameId && x.IsDeleted, cancellationToken));
    }

    public static async Task EnsureCanAccessOwnerAsync(
        IApplicationDbContext db,
        string ownerType,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        if (!await CanAccessOwnerAsync(db, ownerType, ownerId, cancellationToken))
            throw new InvalidOperationException($"{ownerType} record not found.");
    }

    /// <summary>A narrative is accessible when any record it is attached to is accessible.</summary>
    public static async Task<bool> CanAccessNarrativeAsync(
        IApplicationDbContext db,
        Guid narrativeId,
        CancellationToken cancellationToken)
    {
        var owners = await db.NarrativeLinks
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(l => l.NarrativeId == narrativeId)
            .Select(l => new { l.OwnerType, l.OwnerId })
            .ToListAsync(cancellationToken);

        // A deleted narrative only for those who may see deleted narratives (D30), whoever its owner is.
        if (!db.Access.CanSeeDeletedNarratives && await db.Narratives
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .AnyAsync(n => n.Id == narrativeId && n.IsDeleted, cancellationToken))
            return false;

        if (owners.Count == 0)
        {
            // An unattached narrative has no owning record to inherit from: only the person who wrote it may reach
            // it (roadmap 1.3), so unlinking a narrative from a report never opens it to the jurisdiction.
            var userId = db.Access.UserId;
            return userId != Guid.Empty && await db.Narratives
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .AnyAsync(n => n.Id == narrativeId && n.CreatedBy == userId, cancellationToken);
        }

        return await AnyOwnerAccessibleAsync(db, owners.Select(o => (o.OwnerType, o.OwnerId)), cancellationToken);
    }

    public static async Task EnsureCanAccessNarrativeAsync(
        IApplicationDbContext db,
        Guid narrativeId,
        CancellationToken cancellationToken)
    {
        if (!await CanAccessNarrativeAsync(db, narrativeId, cancellationToken))
            throw new InvalidOperationException("Narrative record not found.");
    }

    /// <summary>
    /// A mugshot is accessible when any record it is attached to is accessible, but one attached to a sealed record only to the
    /// custodian of records (<see cref="SealedMugshots"/>): the person's name record would show it to everybody.
    /// </summary>
    public static async Task<bool> CanAccessMugshotAsync(
        IApplicationDbContext db,
        Guid mugshotId,
        CancellationToken cancellationToken)
    {
        var owners = await db.MugshotLinks
            .Where(l => l.MugshotId == mugshotId)
            .Select(l => new { l.OwnerType, l.OwnerId })
            .ToListAsync(cancellationToken);

        if (owners.Count == 0)
        {
            // An unattached photo stays with the agency that uploaded it.
            var agencyId = db.Access.AgencyId;
            return agencyId != Guid.Empty && await db.Mugshots
                .AnyAsync(m => m.Id == mugshotId && m.AgencyId == agencyId, cancellationToken);
        }

        if ((await SealedMugshots.HiddenAsync(db, [mugshotId], cancellationToken)).Count > 0)
            return false;
        return await AnyOwnerAccessibleAsync(db, owners.Select(o => (o.OwnerType, o.OwnerId)), cancellationToken);
    }

    private static async Task<bool> AnyOwnerAccessibleAsync(
        IApplicationDbContext db,
        IEnumerable<(string OwnerType, Guid OwnerId)> owners,
        CancellationToken cancellationToken)
    {
        foreach (var (ownerType, ownerId) in owners)
        {
            if (await CanAccessOwnerAsync(db, ownerType, ownerId, cancellationToken))
                return true;
        }

        return false;
    }
}
