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
    /// The vehicle a create or save names (roadmap 1.9 D24), checked, and the details to store:
    /// <list type="bullet">
    /// <item>a new vehicle (one the item did not name before) needs <see cref="Permissions.VehicleRead"/>, and must be
    /// one the caller can see through the query filters; another jurisdiction's, a deleted one, or another agency's
    /// vehicle with no VIN, plate or owner-applied number is "Vehicle record not found.", telling nothing;</item>
    /// <item>a link the caller cannot read (no <see cref="Permissions.VehicleRead"/>, or a vehicle only its agency can
    /// see) stays when the save leaves it out: they were never shown it, so leaving it out does not remove it;</item>
    /// <item>an item that names a vehicle only its agency can see (D1: no VIN, plate or owner-applied number) is not
    /// identifiable either, so a shared item never names a vehicle other agencies cannot see. The vehicle keeps its side
    /// of this: it cannot lose its last identifier while a shared item names it
    /// (<c>VehicleRules.EnsureMayLoseIdentityAsync</c>).</item>
    /// </list>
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

        if (current is { } currentId && details.VehicleId is null)
        {
            var linked = await VehicleStateAsync(db, jurisdictionId, currentId, cancellationToken);
            if (linked != VehicleState.Gone && !(canRead && linked != VehicleState.Hidden))
                details = details with { VehicleId = currentId };
        }

        if (details.VehicleId is not { } vehicleId)
            return details;

        var state = await VehicleStateAsync(db, jurisdictionId, vehicleId, cancellationToken);
        if (vehicleId != current)
        {
            if (!canRead)
                throw new UnauthorizedAccessException("Naming a vehicle record needs permission to read the vehicle index.");
            if (state is VehicleState.Gone or VehicleState.Hidden)
                throw new InvalidOperationException("Vehicle record not found.");
        }

        if (state == VehicleState.Unidentified && details.IsIdentifiable)
            throw new InvalidOperationException(
                "That vehicle record has no VIN, plate or owner-applied number, so only your agency can see it, and an item "
                + "that names it cannot be shared either. Record the item as one that cannot be told apart from others, or "
                + "add an identifier to the vehicle first.");
        return details;
    }

    private enum VehicleState
    {
        /// <summary>Visible to the caller and identified, so shared with the jurisdiction.</summary>
        Identified,

        /// <summary>Visible to the caller, and their agency's only (D1).</summary>
        Unidentified,

        /// <summary>In the jurisdiction, but another agency's only: the caller is never told of it.</summary>
        Hidden,

        /// <summary>Deleted, or not in the jurisdiction.</summary>
        Gone,
    }

    /// <summary>
    /// What the caller's filters let them see of a vehicle. The second read lifts only the agency filter and only
    /// decides whether a link the caller cannot see is kept; nothing it reads is shown or returned.
    /// </summary>
    private static async Task<VehicleState> VehicleStateAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid vehicleId, CancellationToken cancellationToken)
    {
        var identified = await db.Vehicles.AsNoTracking()
            .Where(v => v.Id == vehicleId && v.JurisdictionId == jurisdictionId)
            .Select(v => (bool?)v.IsIdentified)
            .FirstOrDefaultAsync(cancellationToken);
        if (identified is { } seen)
            return seen ? VehicleState.Identified : VehicleState.Unidentified;

        return await db.Vehicles.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .AnyAsync(v => v.Id == vehicleId && v.JurisdictionId == jurisdictionId, cancellationToken)
            ? VehicleState.Hidden
            : VehicleState.Gone;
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
