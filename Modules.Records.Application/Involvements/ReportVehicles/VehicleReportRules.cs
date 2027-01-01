using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Names.Merging;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Involvements.ReportVehicles;

/// <summary>
/// The report rules for a vehicle on a report (roadmap 1.9, D14), as 1.10's for property without its recovery exception,
/// since a vehicle role carries no NIBRS code and a recovery is a property row (D24):
/// <list type="bullet">
/// <item>a draft or open incident takes links and changes;</item>
/// <item>a closed incident takes them too, except replacing the copy of the vehicle or of the plate seen, which it keeps as it was closed with;</item>
/// <item>an archived incident refuses every change, and a voided one too (<see cref="InvolvementRules.ResolveWritableOwnerAgencyAsync"/>);</item>
/// <item>an arrest takes the agency check only, as for the other involvements.</item>
/// </list>
/// While an incident waits for review the review freeze refuses every change of it.
/// </summary>
internal static class VehicleReportRules
{
    /// <summary>
    /// A vehicle on a report is part of the vehicle index too: changing one needs <see cref="Permissions.VehicleRead"/> as
    /// well as the report write the request carries, so a role whose vehicle read was taken away touches none of it.
    /// </summary>
    public static void EnsureCanReadVehicles(ICurrentUserContext currentUser)
    {
        if (!currentUser.HasPermission(Permissions.VehicleRead))
            throw new UnauthorizedAccessException("A vehicle on a report needs permission to read the vehicle index.");
    }

    /// <summary>A vehicle is put on an incident or an arrest; a citation's vehicle is its own copy (D16).</summary>
    public static void EnsureOwnerType(string ownerType)
    {
        if (!VehicleInvolvement.OwnerTypes.Contains(ownerType))
            throw new InvalidOperationException(
                "A vehicle is put on an incident or an arrest. A citation's vehicle is recorded on the citation itself.");
    }

    /// <summary>
    /// The role's picklist value, read only from the report's agency's picklist, so another agency's role id is refused
    /// before anything reads it.
    /// </summary>
    public static async Task<string> RoleValueAsync(IApplicationDbContext db, Guid agencyId, Guid roleId, CancellationToken cancellationToken) =>
        await db.PicklistItems.AsNoTracking()
            .Where(p => p.Id == roleId && p.AgencyId == agencyId && p.PicklistType == PicklistTypes.VehicleInvolvementRole)
            .Select(p => p.Value)
            .FirstOrDefaultAsync(cancellationToken)
        ?? throw new InvalidOperationException("The role is not an active involvement role for this index.");

    /// <summary>D24: Stolen and Recovered are property losses, recorded once as property naming the vehicle.</summary>
    public static void EnsureVehicleRole(string roleValue)
    {
        if (VehicleInvolvementRoles.IsPropertyLoss(roleValue))
            throw new DomainException("report.vehicle.role",
                "A stolen or recovered vehicle is recorded as property on the report, naming the vehicle, so its loss and value are recorded once. Add it under property.");
    }

    /// <summary>
    /// Whether the report may take this change: <paramref name="replacingCopy"/> for replacing the copy of the vehicle or
    /// of the plate seen, otherwise a link, a change of what the report says, a role or date change or an unlink.
    /// </summary>
    public static async Task EnsureReportMayChangeAsync(
        IApplicationDbContext db,
        string ownerType,
        Guid ownerId,
        bool replacingCopy,
        CancellationToken cancellationToken)
    {
        await InvolvementRules.ResolveWritableOwnerAgencyAsync(db, ownerType, ownerId, cancellationToken);
        if (ownerType != InvolvementOwnerTypes.Incident)
            return;

        var status = await db.Incidents.AsNoTracking()
            .Where(x => x.Id == ownerId).Select(x => x.Status).FirstAsync(cancellationToken);
        if (status == RecordStatus.Archived)
            throw new InvalidOperationException("The incident is archived, so the vehicles it records stay as they are.");
        if (replacingCopy && status == RecordStatus.Closed)
            throw new InvalidOperationException("The incident is closed, so it keeps the copy of the vehicle it was closed with.");
    }

    /// <summary>
    /// The vehicle and its plates, as the report's agency sees it: through the query filters, so another jurisdiction's,
    /// a deleted one and another agency's unidentified one (D1) are not found.
    /// With <paramref name="tracked"/> the vehicle is tracked, for a write that must hold it as read.
    /// </summary>
    public static async Task<Vehicle> FindVehicleAsync(
        IApplicationDbContext db, Guid vehicleId, CancellationToken cancellationToken, bool tracked = false)
    {
        var vehicles = tracked ? db.Vehicles : db.Vehicles.AsNoTracking();
        return await vehicles
            .Include(v => v.Plates)
            .FirstOrDefaultAsync(v => v.Id == vehicleId, cancellationToken)
            ?? throw new InvalidOperationException("Vehicle not found.");
    }

    /// <summary>
    /// The one refusal of a plate seen that is unknown, another vehicle's, or removed as entered in error (an ended plate is
    /// taken), so it never tells which. The domain's own checks in <see cref="VehicleInvolvement"/> say the same.
    /// </summary>
    public const string PlateRefusal = VehicleInvolvement.PlateRefusal;

    /// <summary>
    /// Checks what a report says about a vehicle and returns it with the plate seen. The plate must be one of the
    /// vehicle's plates and not removed as entered in error, unless the report already names it; with no plate given on a
    /// new link (<paramref name="defaultPlate"/>) the plate seen of <paramref name="current"/> (the vehicle's entry in
    /// another role on the report) is kept, or else the vehicle's current plate is taken when it has exactly one, unless the
    /// request says none was seen. The driver and owner must be names in the jurisdiction, not merged away, except one the
    /// report already names.
    /// </summary>
    public static async Task<(VehicleInvolvementFacts Facts, VehiclePlate? Plate)> ResolveFactsAsync(
        IApplicationDbContext db,
        Vehicle vehicle,
        ReportVehicleFactsInput input,
        bool defaultPlate,
        CancellationToken cancellationToken,
        VehicleInvolvement? current = null,
        VehicleInvolvement? sameVehicleOnReport = null)
    {
        var plateSource = current ?? sameVehicleOnReport;
        var plateId = input.PlateId;
        // A new role of a vehicle the report has listed keeps that entry's plate seen; otherwise the one current plate.
        if (plateId is null && defaultPlate && !input.NoPlateSeen)
            plateId = plateSource is not null ? plateSource.PlateId
                : vehicle.Plates.Where(p => p.IsCurrent).ToList() is { Count: 1 } only ? only[0].Id : null;

        VehiclePlate? plate = null;
        if (plateId is { } id)
        {
            // One refusal for a plate the vehicle never had and for one removed as entered in error: a removed plate is its
            // recording agency's only (D20), and a different answer would confirm another agency's to the caller.
            plate = vehicle.Plates.FirstOrDefault(p => p.Id == id);
            if (plate is null || (plate.IsRemoved && id != plateSource?.PlateId))
                throw new DomainException("report.vehicle.plate", PlateRefusal);
        }

        if (input.DriverNameId is { } driver && driver != current?.DriverNameId)
            await EnsureNameAsync(db, driver, "driver", cancellationToken);
        if (input.OwnerNameId is { } owner && owner != current?.OwnerNameId)
            await EnsureNameAsync(db, owner, "owner", cancellationToken);

        var facts = new VehicleInvolvementFacts
        {
            PlateId = plate?.Id,
            DriverNameId = input.DriverNameId,
            OwnerNameId = input.OwnerNameId,
            IsCommercial = input.IsCommercial,
            CarriesHazardousMaterial = input.CarriesHazardousMaterial,
            Damage = input.Damage,
            Remarks = input.Remarks
        };
        VehicleInvolvement.Validate(facts);
        return (facts, plate);
    }

    /// <summary>
    /// The vehicle's other linked roles on the report (tracked), which a change of the plate seen or a refresh of the copy
    /// reaches too, so one vehicle reads the same in every role on a report (D13).
    /// </summary>
    public static Task<List<VehicleInvolvement>> OtherRolesAsync(
        IApplicationDbContext db, VehicleInvolvement involvement, CancellationToken cancellationToken) =>
        db.VehicleInvolvements
            .Where(x => x.OwnerType == involvement.OwnerType && x.OwnerId == involvement.OwnerId
                        && x.VehicleId == involvement.VehicleId && x.Id != involvement.Id)
            .ToListAsync(cancellationToken);

    /// <summary>
    /// A driver or owner must be a name in the jurisdiction (the name filters). A name merged into another is refused with
    /// the record to choose instead, so a stale form cannot put a retired name on a report.
    /// </summary>
    private static async Task EnsureNameAsync(IApplicationDbContext db, Guid nameId, string who, CancellationToken cancellationToken)
    {
        var name = await db.Names.AsNoTracking()
            .Where(n => n.Id == nameId)
            .Select(n => new { n.MergedIntoNameId, n.JurisdictionId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException($"The {who}'s name record was not found.");
        if (name.MergedIntoNameId is null)
            return;

        var survivor = await ActiveNames.FindAsync(db, nameId, name.JurisdictionId, cancellationToken);
        throw new DomainException("report.vehicle.name-merged", survivor is not null
            ? $"That {who} was merged into name record {survivor.RecordNumber}. Choose that record."
            : $"That {who} was merged into another name record. Choose that record.");
    }
}

/// <summary>
/// What a report says about a vehicle, as a request gives it (roadmap 1.9, D12). The damage and remarks are free text, kept
/// out of the audit criteria; the ids are not identifiers of a person or vehicle in clear.
/// </summary>
public sealed record ReportVehicleFactsInput
{
    /// <summary>The plate seen: one of the vehicle's plates.</summary>
    public Guid? PlateId { get; init; }

    /// <summary>
    /// On a new link, no plate was seen: without this, a link that names no plate takes the vehicle's current plate when it
    /// has exactly one. A save ignores it (a save without a plate clears it).
    /// </summary>
    public bool NoPlateSeen { get; init; }

    /// <summary>
    /// The entry came withheld (<c>ReportVehicleDto.VehicleWithheld</c>): a save that sends no plate keeps the one recorded, even if nothing
    /// hides it any more by then. A new link ignores it.
    /// </summary>
    public bool PlateWithheld { get; init; }

    public Guid? DriverNameId { get; init; }

    /// <summary>
    /// The driver came withheld (<c>ReportVehicleDto.DriverWithheld</c>): a save that sends none keeps the one recorded, even if nothing hides them
    /// any more by then. A new link ignores it.
    /// </summary>
    public bool DriverWithheld { get; init; }

    public Guid? OwnerNameId { get; init; }

    /// <summary>The owner came withheld (<c>ReportVehicleDto.OwnerWithheld</c>): as <see cref="DriverWithheld"/>.</summary>
    public bool OwnerWithheld { get; init; }

    public bool IsCommercial { get; init; }
    public bool CarriesHazardousMaterial { get; init; }

    [AuditRedact(AuditMask.Omit)]
    public string? Damage { get; init; }

    [AuditRedact(AuditMask.Omit)]
    public string? Remarks { get; init; }
}
