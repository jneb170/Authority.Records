using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.PropertyItems;

/// <summary>Checks and lookups the property item requests share.</summary>
internal static class PropertyItemRules
{
    /// <summary>
    /// The item, through the query filters: another jurisdiction's item, a deleted one, or another
    /// agency's item that cannot be told apart (D6) is "not found".
    /// </summary>
    public static async Task<PropertyItem> FindAsync(
        IApplicationDbContext db, ITenantProvider tenantProvider, Guid itemId, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        return await db.PropertyItems
            .FirstOrDefaultAsync(p => p.Id == itemId && p.JurisdictionId == jurisdictionId, cancellationToken)
            ?? throw new InvalidOperationException("Property item not found.");
    }

    /// <summary>
    /// Each NCIC code must be an active value of its table as the user's agency loaded it (D4). A
    /// code left as it was is accepted even if the agency has since deactivated it.
    /// </summary>
    public static async Task EnsureNcicCodesAsync(
        IApplicationDbContext db,
        ITenantProvider tenantProvider,
        PropertyItemDetails details,
        PropertyItem? existing,
        CancellationToken cancellationToken)
    {
        await EnsureCodeAsync(db, tenantProvider, PicklistTypes.ArticleType, details.ArticleTypeCode,
            existing?.ArticleTypeCode, "article type", cancellationToken);
        await EnsureCodeAsync(db, tenantProvider, PicklistTypes.GunType, details.GunTypeCode,
            existing?.GunTypeCode, "gun type", cancellationToken);
        await EnsureCodeAsync(db, tenantProvider, PicklistTypes.GunMake, details.GunMakeCode,
            existing?.GunMakeCode, "gun make", cancellationToken);
    }

    private static async Task EnsureCodeAsync(
        IApplicationDbContext db,
        ITenantProvider tenantProvider,
        string picklistType,
        string? code,
        string? unchanged,
        string field,
        CancellationToken cancellationToken)
    {
        var value = Normalize(code);
        if (value is null || value == unchanged)
            return;

        var agencyId = tenantProvider.GetAgencyId();
        var known = await db.PicklistItems.AsNoTracking().AnyAsync(
            p => p.AgencyId == agencyId && p.PicklistType == picklistType && p.IsActive && p.Value == value,
            cancellationToken);
        if (!known)
            throw new InvalidOperationException(
                $"The {field} is not an active code in this agency's NCIC {field} table. Load or activate it on the picklist page first.");
    }

    private static string? Normalize(string? code) =>
        string.IsNullOrWhiteSpace(code) ? null : code.Trim().ToUpperInvariant();

    /// <summary>The reader's agency labels for NCIC codes, by picklist type and code.</summary>
    public static async Task<Func<string, string?, string?>> NcicLabelsAsync(
        IApplicationDbContext db,
        ITenantProvider tenantProvider,
        IEnumerable<(string PicklistType, string? Code)> wanted,
        CancellationToken cancellationToken)
    {
        var codes = wanted.Where(w => w.Code is not null).Select(w => w.Code!).Distinct().ToList();
        var types = wanted.Select(w => w.PicklistType).Distinct().ToList();
        var agencyId = tenantProvider.GetAgencyId();
        var rows = codes.Count == 0
            ? []
            : await db.PicklistItems.AsNoTracking()
                .Where(p => p.AgencyId == agencyId && types.Contains(p.PicklistType) && codes.Contains(p.Value))
                .Select(p => new { p.PicklistType, p.Value, p.Label })
                .ToListAsync(cancellationToken);
        var labels = rows
            .GroupBy(r => (r.PicklistType, r.Value))
            .ToDictionary(g => g.Key, g => g.First().Label);

        return (type, code) => code is null ? null : labels.GetValueOrDefault((type, code), code);
    }

    /// <summary>
    /// The item's involvements in every agency, linked ones only (the agency filter is lifted). Used
    /// for yes-or-no guards whose refusals name no report and no agency.
    /// </summary>
    private static IQueryable<PropertyInvolvement> AllLinkedInvolvements(IApplicationDbContext db, Guid itemId) =>
        db.PropertyInvolvements.IgnoreQueryFilters([QueryFilterNames.Agency]).Where(x => x.PropertyItemId == itemId);

    /// <summary>D15: an item on any agency's report is not deleted ("merge, never delete").</summary>
    public static async Task EnsureNotOnReportsAsync(IApplicationDbContext db, Guid itemId, CancellationToken cancellationToken)
    {
        if (await AllLinkedInvolvements(db, itemId).AnyAsync(cancellationToken))
            throw new InvalidOperationException("This property item is on reports, so it cannot be deleted.");
    }

    /// <summary>
    /// The guards on a correction that depend on the item's reports: an item can be made not
    /// identifiable only while every report it is on is one report of the entering agency (D6),
    /// it can stop being drugs only while no report has drug lines for it, and it can become a
    /// vehicle only while no report records more than one of it. What a report says is its agency's only, so a
    /// refusal over another agency's report says no more than that a report depends on the item as it is.
    /// </summary>
    public static async Task EnsureCorrectionFitsReportsAsync(
        IApplicationDbContext db, PropertyItem item, PropertyItemDetails next, Guid editorAgencyId, CancellationToken cancellationToken)
    {
        if (item.IsIdentifiable && !next.IsIdentifiable)
        {
            var reports = await AllLinkedInvolvements(db, item.Id)
                .Select(x => new { x.AgencyId, x.OwnerType, x.OwnerId })
                .Distinct()
                .ToListAsync(cancellationToken);
            if (reports.Count > 1 || reports.Any(r => r.AgencyId != item.AgencyId))
                throw new InvalidOperationException(
                    "This item is on another report, so it can be told apart and stays in the shared index.");
        }

        if (item.IsDrugs && next.PropertyDescriptionCode?.Trim() != NibrsCodes.PropertyDrugs
            && await ReportingAgenciesAsync(AllLinkedInvolvements(db, item.Id).Where(x => x.DrugLines.Any()), cancellationToken) is { Count: > 0 } withDrugs)
            throw new InvalidOperationException(withDrugs.Contains(editorAgencyId)
                ? "Reports list drugs for this item, so its description must stay drugs until those lines are removed."
                : AnotherAgencysReport);

        if (!NibrsCodes.MotorVehicleDescriptions.Contains(item.PropertyDescriptionCode)
            && next.PropertyDescriptionCode?.Trim() is { } nextCode && NibrsCodes.MotorVehicleDescriptions.Contains(nextCode)
            && await ReportingAgenciesAsync(AllLinkedInvolvements(db, item.Id).Where(x => x.Quantity > 1), cancellationToken) is { Count: > 0 } several)
            throw new InvalidOperationException(several.Contains(editorAgencyId)
                ? "A report records more than one of this item, and a vehicle is one item per vehicle, so it cannot be described as a vehicle."
                : AnotherAgencysReport);
    }

    private const string AnotherAgencysReport =
        "A report this item is on depends on its present description, so it cannot be changed this way.";

    private static async Task<List<Guid>> ReportingAgenciesAsync(IQueryable<PropertyInvolvement> involvements, CancellationToken cancellationToken) =>
        await involvements.Select(x => x.AgencyId).Distinct().ToListAsync(cancellationToken);

    public static string DescriptionLabel(string code) => NibrsCodes.PropertyDescription.MeaningOf(code) ?? code;

    /// <summary>
    /// The refusal for a save by a caller who cannot see the vehicle an item names (no <see cref="Permissions.VehicleRead"/>,
    /// another agency's vehicle with no identifier, or a deleted one). It says no more than that there is a link.
    /// </summary>
    public const string WithheldVehicleMessage =
        "This item names a vehicle record you can't see, so the vehicle it names, its description, make, model and numbers "
        + "can only be changed by someone who can.";

    /// <summary>Why an item cannot name a vehicle only one agency can see while it is shared (D24, 1.9 D1).</summary>
    public const string UnsharedVehicleMessage =
        "This item names a vehicle record with no VIN, plate or owner-applied number, which only the agency that entered "
        + "it can see, so the item cannot be shared. Record the item as one that cannot be told apart from others, or add "
        + "an identifier to the vehicle first.";

    /// <summary>
    /// The vehicle a create or save names (roadmap 1.9 D24), checked, and the details to store:
    /// <list type="bullet">
    /// <item>a new vehicle (one the item did not name before) needs <see cref="Permissions.VehicleRead"/>, and must be
    /// one the caller can see through the query filters; another jurisdiction's, a deleted one, or another agency's
    /// vehicle with no VIN, plate or owner-applied number is "Vehicle record not found.", telling nothing;</item>
    /// <item>a link the caller cannot see (no <see cref="Permissions.VehicleRead"/>, another agency's vehicle, or a deleted
    /// one) is never cleared by the save: leaving it out keeps it. Such a caller may change every field but the ones the
    /// link governs (the vehicle named, the description code, make, model and numbers): a change to those is refused
    /// with <see cref="WithheldVehicleMessage"/>, which says nothing of the vehicle;</item>
    /// <item>only a caller who can see the link may clear it or name another vehicle.</item>
    /// </list>
    /// Whether the item may be shared while it names the vehicle is <see cref="EnsureVehicleKeepsItemConsistentAsync"/>'s.
    /// </summary>
    public static async Task<PropertyItemDetails> ResolveVehicleAsync(
        IApplicationDbContext db,
        ITenantProvider tenantProvider,
        ICurrentUserContext currentUser,
        PropertyItemDetails details,
        PropertyItem? existing,
        CancellationToken cancellationToken)
    {
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var canRead = currentUser.HasPermission(Permissions.VehicleRead);
        var current = existing?.VehicleId;

        if (existing is not null && current is { } currentId
            && !(canRead && await IsVisibleAsync(db, jurisdictionId, currentId, cancellationToken)))
        {
            if (details.VehicleId is { } sent && sent != currentId || ChangesWhatTheLinkGoverns(existing, details))
                throw new InvalidOperationException(WithheldVehicleMessage);
            return details with { VehicleId = currentId };
        }

        if (details.VehicleId is not { } vehicleId || vehicleId == current)
            return details;

        if (!canRead)
            throw new UnauthorizedAccessException("Naming a vehicle record needs permission to read the vehicle index.");
        if (!await IsVisibleAsync(db, jurisdictionId, vehicleId, cancellationToken))
            throw new InvalidOperationException("Vehicle record not found.");
        return details;
    }

    /// <summary>Whether a save changes a field the vehicle link governs, compared as the aggregate stores it.</summary>
    private static bool ChangesWhatTheLinkGoverns(PropertyItem item, PropertyItemDetails next)
    {
        static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        var state = Trimmed(next.SerialNumberState);
        return Trimmed(next.PropertyDescriptionCode)?.ToUpperInvariant() != item.PropertyDescriptionCode
               || Trimmed(next.Make) != item.Make
               || Trimmed(next.Model) != item.Model
               || state != item.SerialNumberState
               || (state == PropertySerialStates.Known ? PropertyNumbers.Normalize(next.SerialNumber) : null) != item.SerialNumber
               || PropertyNumbers.Normalize(next.OwnerAppliedNumber) != item.OwnerAppliedNumber;
    }

    /// <summary>Whether the caller's query filters show the vehicle: in the jurisdiction, not deleted, and not another agency's only.</summary>
    private static Task<bool> IsVisibleAsync(IApplicationDbContext db, Guid jurisdictionId, Guid vehicleId, CancellationToken cancellationToken) =>
        db.Vehicles.AsNoTracking().AnyAsync(v => v.Id == vehicleId && v.JurisdictionId == jurisdictionId, cancellationToken);

    /// <summary>
    /// Whether the reader cannot see the vehicle <paramref name="item"/> names, so its DTO says the link is withheld
    /// (<c>VehicleWithheld</c>) rather than showing it: no <see cref="Permissions.VehicleRead"/>, another agency's vehicle
    /// with no identifier, or a deleted vehicle (whose link is kept until it is restored).
    /// </summary>
    public static bool IsWithheld(Guid? vehicleId, IReadOnlyDictionary<Guid, Modules.Records.Application.DTOs.PropertyVehicleSummaryDto> visible) =>
        vehicleId is { } id && !visible.ContainsKey(id);

    /// <summary>
    /// D24 with 1.9 D1, kept on every write that leaves an item naming a vehicle (create, save, restore): an item that is
    /// shared (identifiable), or is another agency's than the vehicle's, must name a vehicle every agency can see, so the
    /// vehicle must be identified. Read ignoring the agency filter, only to decide; nothing read is shown. A deleted vehicle
    /// asks nothing until it is restored. A save that changes neither the vehicle named nor whether the item is shared
    /// (<paramref name="linkOrSharingChanges"/> false) is neither checked nor holds the vehicle: it makes no state of its
    /// own, so a reader who cannot see the vehicle can still save the fields the link does not govern, and a save that
    /// leaves the link alone never conflicts with the vehicle's own saves. A refusal to a caller who cannot see the
    /// vehicle is <see cref="WithheldVehicleMessage"/>; <see cref="UnsharedVehicleMessage"/> only to one who can.
    /// <para>
    /// When the item must stay consistent with the vehicle, the vehicle's concurrency token is moved in the same save, so a
    /// save that removes the vehicle's last identifier at the same moment (whose guard,
    /// <c>VehicleRules.EnsureMayLoseIdentityAsync</c>, cannot see this item yet) conflicts with this one, and one of the
    /// two is refused as a concurrency conflict (409) instead of both committing.
    /// </para>
    /// </summary>
    public static async Task EnsureVehicleKeepsItemConsistentAsync(
        IApplicationDbContext db, ITenantProvider tenantProvider, ICurrentUserContext currentUser,
        Guid? vehicleId, bool isIdentifiable, Guid itemAgencyId, bool linkOrSharingChanges, CancellationToken cancellationToken)
    {
        // A write that leaves the link and the sharing as they were makes no state of its own: nothing to check or hold.
        if (vehicleId is not { } id || !linkOrSharingChanges)
            return;

        var vehicle = await db.Vehicles.IgnoreQueryFilters([QueryFilterNames.Agency])
            .FirstOrDefaultAsync(v => v.Id == id && v.JurisdictionId == tenantProvider.GetJurisdictionId(), cancellationToken);
        if (vehicle is null || !(isIdentifiable || vehicle.AgencyId != itemAgencyId))
            return;

        if (vehicle.IsIdentified)
        {
            db.TouchConcurrencyToken(vehicle);
            return;
        }

        // An unidentified vehicle is its agency's only: a caller who cannot see it is told no more than that the item
        // names a vehicle they cannot see, never what that vehicle lacks.
        var callerSeesIt = currentUser.HasPermission(Permissions.VehicleRead) && vehicle.AgencyId == tenantProvider.GetAgencyId();
        throw new InvalidOperationException(callerSeesIt ? UnsharedVehicleMessage : WithheldVehicleMessage);
    }

    /// <summary>
    /// The vehicle a report's copy of <paramref name="item"/> takes its identity from (D24), as the copier sees it
    /// through the query filters: null when the item names none, or one the copier cannot see.
    /// </summary>
    public static async Task<Vehicle?> VehicleForCopyAsync(IApplicationDbContext db, PropertyItem item, CancellationToken cancellationToken) =>
        item.VehicleId is { } vehicleId
            ? await db.Vehicles.AsNoTracking().FirstOrDefaultAsync(v => v.Id == vehicleId, cancellationToken)
            : null;
}
