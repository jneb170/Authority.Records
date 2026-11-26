using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Common;

/// <summary>
/// Access checks for records that hang off an owner by (OwnerType, OwnerId) — narratives and
/// mugshots — so they inherit their owner's agency isolation (issue #118).
/// <para>
/// Incidents, arrests and citations belong to one agency; the agency query filter on
/// <see cref="IApplicationDbContext"/> hides another agency's, so an owner that can't be found
/// here is not accessible. Names are the shared master index and are accessible to every agency
/// in the jurisdiction. In every case the user must hold the owner's read permission
/// (<see cref="RecordAccess.CanReadOwner"/>, roadmap 1.3). A narrative linked to no record is
/// visible only to the person who wrote it; a photo linked to no record, only to its agency.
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
        if (!db.Access.CanReadOwner(ownerType))
            return Task.FromResult(false);

        // Deleted owners still count: access is about the agency, not about deletion, so a
        // narrative on a deleted incident can still be restored by that incident's agency.
        return ownerType switch
        {
            NarrativeOwnerTypes.Incident => db.Incidents
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .AnyAsync(x => x.Id == ownerId, cancellationToken),
            NarrativeOwnerTypes.Arrest => db.Arrests
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .AnyAsync(x => x.Id == ownerId, cancellationToken),
            NarrativeOwnerTypes.Citation => db.Citations
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .AnyAsync(x => x.Id == ownerId, cancellationToken),
            _ => Task.FromResult(true)
        };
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

    /// <summary>A mugshot is accessible when any record it is attached to is accessible.</summary>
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
