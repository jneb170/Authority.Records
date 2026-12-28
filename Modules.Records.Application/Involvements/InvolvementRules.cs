using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Involvements;

/// <summary>Checks shared by the involvement commands, whatever the index.</summary>
internal static class InvolvementRules
{
    /// <summary>
    /// The agency of the report an involvement is written against. The agency query filter hides
    /// another agency's reports, so a report that can't be found here is not the user's to link
    /// (issue #118), and a report the user cannot read is treated the same (roadmap 1.3). A voided
    /// incident is read-only and refuses changes.
    /// </summary>
    public static async Task<Guid> ResolveWritableOwnerAgencyAsync(
        IApplicationDbContext db,
        string ownerType,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        // The report's read permission too (roadmap 1.3): people on a report of a module switched off, or of a type
        // the user's roles cannot read, cannot be changed through the core records permissions. Same answer as a
        // report that does not exist.
        if (InvolvementOwnerTypes.IsSupported(ownerType) && !db.Access.CanReadOwner(ownerType))
            throw new InvalidOperationException($"{ownerType} record not found.");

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

    /// <summary>
    /// The entry an id names, as the caller may know of it: none where it is on a record whose seal is closed to them (roadmap 1.20; 3.3 D25). Whoever
    /// loads an entry by its id answers then as for an id that nothing has: the record's own "not found" would say that an id kept from before the seal
    /// is of something.
    /// </summary>
    public static async Task<T?> OpenAsync<T>(IApplicationDbContext db, T? found, CancellationToken cancellationToken) where T : InvolvementLink
    {
        var access = db.Access;
        return found is null || SystemAccess.IsActive || access.SeesEverySeal
               || !await access.RestrictedRecords!.SealsClosedTo(access).AnyAsync(id => id == found.OwnerId, cancellationToken)
            ? found
            : null;
    }

    /// <summary>A tracked involvement of the given index, within the user's agency (<see cref="OpenAsync"/>).</summary>
    public static async Task<InvolvementLink> FindAsync(
        IApplicationDbContext db,
        string indexType,
        Guid involvementId,
        CancellationToken cancellationToken)
    {
        return await OpenAsync(db, await Query(db, indexType).FirstOrDefaultAsync(x => x.Id == involvementId, cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("Involvement not found.");
    }

    /// <summary>True when the report already has this entry in this role (unlinked ones aside).</summary>
    public static async Task<bool> ExistsAsync(
        IApplicationDbContext db,
        string indexType,
        string ownerType,
        Guid ownerId,
        Guid indexEntryId,
        Guid roleId,
        CancellationToken cancellationToken) =>
        await FindLinkedIdAsync(db, indexType, ownerType, ownerId, indexEntryId, roleId, cancellationToken) is not null;

    /// <summary>The id of the report's linked involvement of this entry in this role, if there is one.</summary>
    public static Task<Guid?> FindLinkedIdAsync(
        IApplicationDbContext db,
        string indexType,
        string ownerType,
        Guid ownerId,
        Guid indexEntryId,
        Guid roleId,
        CancellationToken cancellationToken) => indexType switch
    {
        MasterIndexTypes.Name => db.NameInvolvements
            .Where(x => x.OwnerType == ownerType && x.OwnerId == ownerId && x.NameId == indexEntryId && x.RoleId == roleId)
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(cancellationToken),
        MasterIndexTypes.Location => db.LocationInvolvements
            .Where(x => x.OwnerType == ownerType && x.OwnerId == ownerId && x.LocationId == indexEntryId && x.RoleId == roleId)
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(cancellationToken),
        MasterIndexTypes.Property => db.PropertyInvolvements
            .Where(x => x.OwnerType == ownerType && x.OwnerId == ownerId && x.PropertyItemId == indexEntryId && x.RoleId == roleId)
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(cancellationToken),
        MasterIndexTypes.Vehicle => db.VehicleInvolvements
            .Where(x => x.OwnerType == ownerType && x.OwnerId == ownerId && x.VehicleId == indexEntryId && x.RoleId == roleId)
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(cancellationToken),
        _ => throw new InvalidOperationException($"Unsupported master index type '{indexType}'.")
    };

    /// <summary>
    /// The date rules every report entry with a date of its own shares (roadmap 1.10, 1.9): no date is after today in the
    /// agency's zone, and on an incident with an occurred date no date is before the incident's local date (the occurred
    /// time is stored in UTC, so an evening incident is already the next day in UTC). No date passes.
    /// </summary>
    public static async Task EnsureReportDateAsync(
        IApplicationDbContext db,
        Guid agencyId,
        string ownerType,
        Guid ownerId,
        DateTime? involvedOn,
        CancellationToken cancellationToken)
    {
        if (involvedOn is null)
            return;

        var date = involvedOn.Value.Date;
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        if (date > IncidentNibrsSupport.ToAgencyDate(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId))))
            throw new InvalidOperationException("The date cannot be in the future.");

        if (ownerType != InvolvementOwnerTypes.Incident)
            return;
        var incident = await db.Incidents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == ownerId, cancellationToken);
        if (incident is not null
            && await IncidentNibrsSupport.IncidentLocalDateAsync(db, incident, cancellationToken) is { } occurredOn
            && date < occurredOn)
            throw new InvalidOperationException("The date cannot be before the incident occurred.");
    }

    /// <summary>Adds a new involvement to the set for its index.</summary>
    public static void Add(IApplicationDbContext db, InvolvementLink involvement)
    {
        switch (involvement)
        {
            case NameInvolvement name:
                db.NameInvolvements.Add(name);
                break;
            case LocationInvolvement location:
                db.LocationInvolvements.Add(location);
                break;
            case PropertyInvolvement property:
                db.PropertyInvolvements.Add(property);
                break;
            case VehicleInvolvement vehicle:
                db.VehicleInvolvements.Add(vehicle);
                break;
            default:
                throw new InvalidOperationException($"Unsupported master index type '{involvement.IndexType}'.");
        }
    }

    /// <summary>
    /// Adds and saves a new link and returns its id. The involvement tables have unique indexes
    /// on a linked entry and role, and on a role's sequence number, so when two saves race (a
    /// double-click, or two users on one report) the later one fails here instead of writing a
    /// duplicate. If the winner linked the same entry in the same role, its id is returned, so a
    /// repeated link stays idempotent; otherwise the user is asked to try again.
    /// </summary>
    public static async Task<Guid> SaveNewLinkAsync(
        IApplicationDbContext db,
        InvolvementLink involvement,
        CancellationToken cancellationToken)
    {
        Add(db, involvement);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return involvement.Id;
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            var winner = await FindLinkedIdAsync(db, involvement.IndexType, involvement.OwnerType, involvement.OwnerId,
                involvement.IndexEntryId, involvement.RoleId, cancellationToken);
            if (winner is { } winnerId)
                return winnerId;

            throw ConcurrentChange(ex);
        }
    }

    /// <summary>Saves a change to a report's involvements, reporting a lost race on the unique indexes plainly.</summary>
    public static async Task SaveAsync(IApplicationDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            throw ConcurrentChange(ex);
        }
    }

    private static InvalidOperationException ConcurrentChange(Exception inner) => new(
        "Another change to this report's involvements was saved at the same time. Reload the report and try again.",
        inner);

    private static IQueryable<InvolvementLink> Query(IApplicationDbContext db, string indexType) => indexType switch
    {
        MasterIndexTypes.Name => db.NameInvolvements,
        MasterIndexTypes.Location => db.LocationInvolvements,
        // The drug lines go with a property involvement moved to another role.
        MasterIndexTypes.Property => db.PropertyInvolvements.Include(x => x.DrugLines),
        MasterIndexTypes.Vehicle => db.VehicleInvolvements,
        _ => throw new InvalidOperationException($"Unsupported master index type '{indexType}'.")
    };
}
