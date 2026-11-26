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
}
