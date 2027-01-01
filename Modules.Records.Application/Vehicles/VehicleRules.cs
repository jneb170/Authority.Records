using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Application.Picklists.Ncic;
using Modules.Records.Application.Names.Merging;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Vehicles;

/// <summary>Checks and lookups the vehicle requests share (roadmap 1.9).</summary>
internal static class VehicleRules
{
    /// <summary>The report types a plate or a vehicle may name as its source.</summary>
    public static readonly IReadOnlyList<string> SourceOwnerTypes =
        [InvolvementOwnerTypes.Incident, InvolvementOwnerTypes.Arrest, InvolvementOwnerTypes.Citation];

    /// <summary>
    /// The vehicle with its plates, through the query filters: another jurisdiction's vehicle, a deleted one,
    /// or another agency's unidentified one (D1) is "not found".
    /// </summary>
    public static async Task<Vehicle> FindAsync(
        IApplicationDbContext db, ITenantProvider tenantProvider, Guid vehicleId, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        return await db.Vehicles
            .Include(v => v.Plates)
            .Include(v => v.PersonLinks)
            .FirstOrDefaultAsync(v => v.Id == vehicleId && v.JurisdictionId == jurisdictionId, cancellationToken)
            ?? throw new InvalidOperationException("Vehicle not found.");
    }

    /// <summary>
    /// A person link is part of the name index too: making, ending or removing one needs <see cref="Permissions.NameRead"/>
    /// as well as the vehicle write the request carries (D5), as property on a report needs the property read.
    /// </summary>
    public static void EnsureCanReadNames(ICurrentUserContext currentUser)
    {
        if (!currentUser.HasPermission(Permissions.NameRead))
            throw new UnauthorizedAccessException("A person linked to a vehicle needs permission to read the name index.");
    }

    /// <summary>
    /// The person must be a name in the jurisdiction (the name filters: not deleted). A name merged into another is
    /// refused with the record to choose instead (D5), so a stale form cannot put a retired name on the vehicle.
    /// </summary>
    public static async Task EnsureNameAsync(IApplicationDbContext db, Guid nameId, CancellationToken cancellationToken)
    {
        var name = await db.Names.AsNoTracking()
            .Where(n => n.Id == nameId)
            .Select(n => new { n.MergedIntoNameId, n.JurisdictionId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("Name record not found.");
        if (name.MergedIntoNameId is null)
            return;

        var survivor = await ActiveNames.FindAsync(db, nameId, name.JurisdictionId, cancellationToken);
        throw new DomainException("vehicle.person.merged", survivor is not null
            ? $"That person was merged into name record {survivor.RecordNumber}. Choose that record."
            : "That person was merged into another name record. Choose that record.");
    }

    /// <summary>Today in the agency's zone, the bound for every vehicle date.</summary>
    public static async Task<DateTime> AgencyTodayAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        return IncidentNibrsSupport.ToAgencyDate(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId)));
    }

    /// <summary>
    /// The time zone of each agency that recorded an undated plate or person link on these vehicles (as far as they
    /// are loaded), for <see cref="Vehicle.GetCurrentPlates"/> and the links' order. An agency with none orders nothing by its zone, so it is not read.
    /// </summary>
    public static async Task<Func<Guid, TimeZoneInfo>> RecordingZonesAsync(
        IApplicationDbContext db, IEnumerable<Vehicle> vehicles, CancellationToken cancellationToken)
    {
        var zones = new Dictionary<Guid, TimeZoneInfo>();
        var undated = vehicles.SelectMany(v =>
            v.Plates.Where(p => p.FromDate is null).Select(p => p.RecordedByAgencyId)
                .Concat(v.PersonLinks.Where(l => l.FromDate is null).Select(l => l.RecordedByAgencyId)));
        foreach (var agencyId in undated.Distinct().ToList())
        {
            var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
            zones[agencyId] = AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId));
        }
        var fallback = AgencyTimeZone.FromConfigValue(null);
        return agencyId => zones.GetValueOrDefault(agencyId, fallback);
    }

    /// <summary>
    /// Each NCIC code must be an active value of its table as the user's agency loaded it, or, when the agency
    /// has loaded none of that table, a code of the embedded NIEM table (D3). A code left as it was is accepted
    /// even if the agency has since deactivated it.
    /// </summary>
    public static async Task EnsureCodesAsync(
        IApplicationDbContext db,
        ITenantProvider tenantProvider,
        VehicleDetails details,
        Vehicle? existing,
        CancellationToken cancellationToken)
    {
        await EnsureNcicCodeAsync(db, tenantProvider, PicklistTypes.VehicleMake, details.MakeCode, existing?.MakeCode, "make", "vehicle.make", cancellationToken);
        await EnsureNcicCodeAsync(db, tenantProvider, PicklistTypes.VehicleStyle, details.StyleCode, existing?.StyleCode, "style", "vehicle.style", cancellationToken);
        await EnsureNcicCodeAsync(db, tenantProvider, PicklistTypes.VehicleColor, details.PrimaryColorCode, existing?.PrimaryColorCode, "color", "vehicle.color", cancellationToken);
        await EnsureNcicCodeAsync(db, tenantProvider, PicklistTypes.VehicleColor, details.SecondaryColorCode, existing?.SecondaryColorCode, "color", "vehicle.color", cancellationToken);
    }

    /// <summary>
    /// The plate's type is an NCIC plate type, and its state an active value of the agency's State picklist or, when
    /// the agency has loaded no states, a US postal code (<see cref="UsStates"/>), as the NIEM table stands in for the
    /// NCIC tables (D3). A plate from Canada or Mexico needs the agency's list.
    /// </summary>
    public static async Task EnsurePlateCodesAsync(
        IApplicationDbContext db, ITenantProvider tenantProvider, VehiclePlateDetails plate, CancellationToken cancellationToken)
    {
        await EnsureNcicCodeAsync(db, tenantProvider, PicklistTypes.PlateType, plate.PlateTypeCode, unchanged: null, "plate type", "vehicle.plate.type", cancellationToken);

        var state = Normalize(plate.StateCode);
        if (state is null)
            return;
        var agencyId = tenantProvider.GetAgencyId();
        var states = db.PicklistItems.AsNoTracking().Where(p => p.AgencyId == agencyId && p.PicklistType == PicklistTypes.State);
        var known = await states.AnyAsync(cancellationToken)
            ? await states.AnyAsync(p => p.IsActive && p.Value == state, cancellationToken)
            : UsStates.All.Any(s => s.Code == state);
        if (!known)
            throw new DomainException("vehicle.plate.state", "The plate's state is not an active state in this agency's list.");
    }

    private static async Task EnsureNcicCodeAsync(
        IApplicationDbContext db,
        ITenantProvider tenantProvider,
        string picklistType,
        string? code,
        string? unchanged,
        string field,
        string errorCode,
        CancellationToken cancellationToken)
    {
        var value = Normalize(code);
        if (value is null || value == unchanged)
            return;

        var agencyId = tenantProvider.GetAgencyId();
        var agencyCodes = db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && p.PicklistType == picklistType);
        if (await agencyCodes.AnyAsync(p => p.IsActive && p.Value == value, cancellationToken))
            return;

        // The agency has loaded none of this table: the embedded NIEM copy stands in, so nobody enters an invented code.
        var loadedAny = await agencyCodes.AnyAsync(cancellationToken);
        if (!loadedAny && NcicCodeTables.For(picklistType)?.Codes.Any(c => c.Value == value) == true)
            return;

        // The aggregate's codes for the same fields, so a client maps either refusal to one field.
        throw new DomainException(errorCode,
            $"The {field} is not an active code in this agency's NCIC {field} table. Load or activate it on the picklist page first.");
    }

    /// <summary>A source report must be one the user can read, of their own agency (D20).</summary>
    public static async Task EnsureSourceAsync(IApplicationDbContext db, SourceReport? source, CancellationToken cancellationToken)
    {
        if (source is null)
            return;
        if (!SourceOwnerTypes.Contains(source.OwnerType)
            || !await AgencyRecordAccess.CanAccessOwnerAsync(db, source.OwnerType, source.OwnerId, cancellationToken))
            throw new InvalidOperationException($"{source.OwnerType} record not found.");
    }

    /// <summary>
    /// Refuses a change that would leave a shared vehicle with no identifier (D1) unless the user is of the agency
    /// that entered it and everything recorded on it is that agency's: otherwise the vehicle would vanish from the
    /// agencies that relied on it, or from the shared property items that name it (D24). Plates, person links, status
    /// entries and involvements (removed and unlinked ones too, which are history) count, and so do property items, citation
    /// links (PR 7) and field contacts (roadmap 1.17). A vehicle nothing identifies belongs to one report (D1), so the
    /// agency's own involvements, citation links and field contacts must all be on one report. The checks across agencies
    /// answer only yes or no.
    /// </summary>
    public static async Task EnsureMayLoseIdentityAsync(
        IApplicationDbContext db, ITenantProvider tenantProvider, Vehicle vehicle, bool wasIdentified, CancellationToken cancellationToken)
    {
        if (!wasIdentified || vehicle.IsIdentified)
            return;

        if (vehicle.AgencyId != tenantProvider.GetAgencyId())
            throw new DomainException("vehicle.identity",
                "Only the agency that entered this vehicle can remove its last VIN, plate or owner-applied number.");

        var othersRecorded = vehicle.Plates.Any(p => p.RecordedByAgencyId != vehicle.AgencyId)
                             || vehicle.PersonLinks.Any(l => l.RecordedByAgencyId != vehicle.AgencyId)
                             || await db.VehicleStatusEntries.AsNoTracking()
                                 .IgnoreQueryFilters([QueryFilterNames.Agency])
                                 .AnyAsync(e => e.VehicleId == vehicle.Id && e.AgencyId != vehicle.AgencyId, cancellationToken)
                             || await db.VehicleInvolvements.AsNoTracking()
                                 .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
                                 .AnyAsync(i => i.VehicleId == vehicle.Id && i.AgencyId != vehicle.AgencyId, cancellationToken)
                             || await db.CitationVehicleLinks.AsNoTracking()
                                 .IgnoreQueryFilters([QueryFilterNames.Agency])
                                 .AnyAsync(l => l.VehicleId == vehicle.Id && l.AgencyId != vehicle.AgencyId, cancellationToken)
                             || await ContactsWith(db, vehicle.Id).AnyAsync(c => c.AgencyId != vehicle.AgencyId, cancellationToken);
        if (othersRecorded)
            throw new DomainException("vehicle.identity",
                "This vehicle's VIN, plate or owner-applied number cannot all be removed while other agencies have recorded on it.");

        // D1: an unidentified vehicle is on one report only, in any of its roles.
        var reports = await db.VehicleInvolvements.AsNoTracking()
            .Where(i => i.VehicleId == vehicle.Id)
            .Select(i => new { i.OwnerType, i.OwnerId })
            .Distinct()
            .CountAsync(cancellationToken)
            + await db.CitationVehicleLinks.AsNoTracking()
                .IgnoreQueryFilters([QueryFilterNames.Agency])
                .CountAsync(l => l.VehicleId == vehicle.Id, cancellationToken)
            + await ContactsWith(db, vehicle.Id).CountAsync(cancellationToken);
        if (reports > 1)
            throw new DomainException("vehicle.identity",
                "This vehicle is on more than one report, so its VIN, plate or owner-applied number cannot all be removed.");

        // Roadmap 1.9 D24: a property item naming the vehicle. A shared item (any agency's) would name a vehicle the
        // other agencies can no longer see, and another agency's own item would name one its agency cannot see. Checked
        // ignoring the agency filter (a deleted item does not count; its restore is checked instead), yes or no only: the
        // refusal is the plates check's own, naming no item and no agency.
        if (await db.PropertyItems.IgnoreQueryFilters([QueryFilterNames.Agency])
                .AnyAsync(p => p.VehicleId == vehicle.Id && (p.IsIdentifiable || p.AgencyId != vehicle.AgencyId), cancellationToken))
            throw new DomainException("vehicle.identity",
                "This vehicle's VIN, plate or owner-applied number cannot all be removed while other agencies have recorded on it.");
    }

    /// <summary>
    /// D19: a vehicle any agency still relies on is not deleted: one on a report (linked), with a status entry not removed,
    /// named by a property item not deleted (D24), linked to a citation (PR 7), or on a field contact (roadmap 1.17). The
    /// checks look across agencies and name none of them; a field contact is called a report, so the refusal does not tell
    /// someone who may not see field contacts, or this one, that there is one.
    /// </summary>
    public static async Task EnsureMayDeleteAsync(IApplicationDbContext db, Vehicle vehicle, CancellationToken cancellationToken)
    {
        if (await db.VehicleInvolvements.AsNoTracking()
                .IgnoreQueryFilters([QueryFilterNames.Agency])
                .AnyAsync(i => i.VehicleId == vehicle.Id, cancellationToken)
            || await ContactsWith(db, vehicle.Id).AnyAsync(cancellationToken))
            throw new DomainException("vehicle.in-use", "This vehicle is on reports, so it cannot be deleted.");
        if (await db.PropertyItems.AsNoTracking()
                .IgnoreQueryFilters([QueryFilterNames.Agency])
                .AnyAsync(p => p.VehicleId == vehicle.Id, cancellationToken))
            throw new DomainException("vehicle.in-use", "A property record names this vehicle, so it cannot be deleted.");
        if (await db.CitationVehicleLinks.AsNoTracking()
                .IgnoreQueryFilters([QueryFilterNames.Agency])
                .AnyAsync(l => l.VehicleId == vehicle.Id, cancellationToken))
            throw new DomainException("vehicle.in-use", "This vehicle is linked to citations, so it cannot be deleted.");

        if (await db.VehicleStatusEntries.AsNoTracking()
                .IgnoreQueryFilters([QueryFilterNames.Agency])
                .AnyAsync(e => e.VehicleId == vehicle.Id && e.RemovedAtUtc == null, cancellationToken))
            throw new DomainException("vehicle.in-use",
                "This vehicle has a status history, so it cannot be deleted. A status entered in error is removed by a supervisor.");
    }

    /// <summary>
    /// Whether any agency's report, citation or field contact other than <paramref name="exceptContactId"/> names the vehicle:
    /// one nothing identifies belongs to one of them only (D1).
    /// </summary>
    internal static async Task<bool> IsOnAReportAsync(IApplicationDbContext db, Guid vehicleId, Guid? exceptContactId, CancellationToken cancellationToken) =>
        await db.VehicleInvolvements.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.Agency])
            .AnyAsync(i => i.VehicleId == vehicleId, cancellationToken)
        || await db.CitationVehicleLinks.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.Agency])
            .AnyAsync(l => l.VehicleId == vehicleId, cancellationToken)
        || await ContactsWith(db, vehicleId).AnyAsync(c => c.Id != exceptContactId, cancellationToken);

    /// <summary>
    /// Every agency's field contacts (roadmap 1.17) with the vehicle on them, whoever may see them and deleted ones included,
    /// since one can be restored. Only for whether there is one: a contact holds a vehicle as a report does.
    /// </summary>
    internal static IQueryable<FieldContact> ContactsWith(IApplicationDbContext db, Guid vehicleId) =>
        db.FieldContacts.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete, QueryFilterNames.Visibility])
            .Where(c => c.Vehicles.Any(v => v.VehicleId == vehicleId));

    /// <summary>
    /// The agency's required fields (D9): all of them on create; on update only those present before the save
    /// (<paramref name="presentBefore"/>), so an agency's setting never stops it correcting another agency's vehicle.
    /// </summary>
    public static void EnsureRequiredFields(IReadOnlyList<string> required, Vehicle vehicle, IReadOnlyList<string>? presentBefore)
    {
        var applicable = presentBefore is null ? required : required.Where(presentBefore.Contains).ToList();
        VehicleRequiredFields.EnsureComplete(applicable, vehicle, hasPlate: vehicle.Plates.Any(p => p.IsCurrent));
    }

    private static string? Normalize(string? code) =>
        string.IsNullOrWhiteSpace(code) ? null : code.Trim().ToUpperInvariant();

    /// <summary>Labels for the reader: their agency's picklist, then the embedded NIEM table, then nothing (the code shows).</summary>
    public static Task<Func<string, string?, string?>> LabelsAsync(
        IApplicationDbContext db,
        ITenantProvider tenantProvider,
        IEnumerable<(string PicklistType, string? Code)> wanted,
        CancellationToken cancellationToken) =>
        LabelsAsync(db, tenantProvider.GetAgencyId(), wanted, cancellationToken);

    /// <summary>Labels for a reader working in <paramref name="agencyId"/>, as the overload above gives them.</summary>
    public static async Task<Func<string, string?, string?>> LabelsAsync(
        IApplicationDbContext db,
        Guid agencyId,
        IEnumerable<(string PicklistType, string? Code)> wanted,
        CancellationToken cancellationToken)
    {
        var list = wanted.Where(w => w.Code is not null).ToList();
        var codes = list.Select(w => w.Code!).Distinct().ToList();
        var types = list.Select(w => w.PicklistType).Distinct().ToList();
        var rows = codes.Count == 0
            ? []
            : await db.PicklistItems.AsNoTracking()
                .Where(p => p.AgencyId == agencyId && types.Contains(p.PicklistType) && codes.Contains(p.Value))
                .Select(p => new { p.PicklistType, p.Value, p.Label })
                .ToListAsync(cancellationToken);
        var labels = rows
            .GroupBy(r => (r.PicklistType, r.Value))
            .ToDictionary(g => g.Key, g => g.First().Label);

        return (type, code) =>
        {
            if (code is null)
                return null;
            if (labels.TryGetValue((type, code), out var label))
                return label;
            if (type == PicklistTypes.VehicleType)
                return VehicleTypes.Label(code);
            if (type == PicklistTypes.VehiclePersonRole)
                return VehiclePersonRoles.Label(code);
            return NcicCodeTables.For(type)?.Codes.FirstOrDefault(c => c.Value == code).Label;
        };
    }
}
