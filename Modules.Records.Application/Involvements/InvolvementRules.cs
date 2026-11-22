using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Application.Involvements;

/// <summary>Checks shared by the involvement commands, whatever the index.</summary>
internal static class InvolvementRules
{
    /// <summary>
    /// The agency of the report an involvement is written against. The agency query filter hides
    /// another agency's reports, so a report that can't be found here is not the user's to link
    /// (issue #118). A voided incident is read-only and refuses changes.
    /// </summary>
    public static async Task<Guid> ResolveWritableOwnerAgencyAsync(
        IApplicationDbContext db,
        string ownerType,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        Guid? agencyId;
        switch (ownerType)
        {
            case InvolvementOwnerTypes.Incident:
                var incident = await db.Incidents
                    .AsNoTracking()
                    .Where(x => x.Id == ownerId)
                    .Select(x => new { x.AgencyId, x.Status })
                    .FirstOrDefaultAsync(cancellationToken);
                if (incident?.Status == RecordStatus.Voided)
                    throw new InvalidOperationException("The incident has been voided and can no longer be changed.");
                agencyId = incident?.AgencyId;
                break;

            case InvolvementOwnerTypes.Arrest:
                agencyId = await db.Arrests
                    .AsNoTracking()
                    .Where(x => x.Id == ownerId)
                    .Select(x => (Guid?)x.AgencyId)
                    .FirstOrDefaultAsync(cancellationToken);
                break;

            case InvolvementOwnerTypes.Citation:
                agencyId = await db.Citations
                    .AsNoTracking()
                    .Where(x => x.Id == ownerId)
                    .Select(x => (Guid?)x.AgencyId)
                    .FirstOrDefaultAsync(cancellationToken);
                break;

            default:
                throw new InvalidOperationException($"Unsupported involvement owner type '{ownerType}'.");
        }

        return agencyId ?? throw new InvalidOperationException($"{ownerType} record not found.");
    }

    /// <summary>The role must be an active item of the index's role picklist, in the report's agency.</summary>
    public static async Task EnsureRoleAsync(
        IApplicationDbContext db,
        string indexType,
        Guid agencyId,
        Guid roleId,
        CancellationToken cancellationToken)
    {
        var picklistType = MasterIndexTypes.RolePicklistType(indexType);
        var valid = await db.PicklistItems.AnyAsync(
            p => p.Id == roleId && p.AgencyId == agencyId && p.PicklistType == picklistType && p.IsActive,
            cancellationToken);

        if (!valid)
            throw new InvalidOperationException("The role is not an active involvement role for this index.");
    }

    /// <summary>
    /// The next sequence number for a role on a report: one more than the highest ever given,
    /// counting unlinked involvements, so a number is never handed out twice.
    /// </summary>
    public static async Task<int> NextSequenceNumberAsync(
        IApplicationDbContext db,
        string indexType,
        string ownerType,
        Guid ownerId,
        Guid roleId,
        CancellationToken cancellationToken)
    {
        var involvements = Query(db, indexType)
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(x => x.OwnerType == ownerType && x.OwnerId == ownerId && x.RoleId == roleId);

        var max = await involvements.MaxAsync(x => (int?)x.SequenceNumber, cancellationToken);
        return (max ?? 0) + 1;
    }

    /// <summary>A tracked involvement of the given index, within the user's agency.</summary>
    public static async Task<InvolvementLink> FindAsync(
        IApplicationDbContext db,
        string indexType,
        Guid involvementId,
        CancellationToken cancellationToken)
    {
        return await Query(db, indexType).FirstOrDefaultAsync(x => x.Id == involvementId, cancellationToken)
            ?? throw new InvalidOperationException("Involvement not found.");
    }

    /// <summary>True when the report already has this entry in this role (unlinked ones aside).</summary>
    public static Task<bool> ExistsAsync(
        IApplicationDbContext db,
        string indexType,
        string ownerType,
        Guid ownerId,
        Guid indexEntryId,
        Guid roleId,
        CancellationToken cancellationToken) => indexType switch
    {
        MasterIndexTypes.Name => db.NameInvolvements.AnyAsync(
            x => x.OwnerType == ownerType && x.OwnerId == ownerId && x.NameId == indexEntryId && x.RoleId == roleId,
            cancellationToken),
        MasterIndexTypes.Location => db.LocationInvolvements.AnyAsync(
            x => x.OwnerType == ownerType && x.OwnerId == ownerId && x.LocationId == indexEntryId && x.RoleId == roleId,
            cancellationToken),
        _ => throw new InvalidOperationException($"Unsupported master index type '{indexType}'.")
    };

    private static IQueryable<InvolvementLink> Query(IApplicationDbContext db, string indexType) => indexType switch
    {
        MasterIndexTypes.Name => db.NameInvolvements,
        MasterIndexTypes.Location => db.LocationInvolvements,
        _ => throw new InvalidOperationException($"Unsupported master index type '{indexType}'.")
    };
}
