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

    public static string DescriptionLabel(string code) => NibrsCodes.PropertyDescription.MeaningOf(code) ?? code;
}
