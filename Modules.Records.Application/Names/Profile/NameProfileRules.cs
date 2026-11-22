using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Involvements;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names.Profile;

/// <summary>Loading and checks shared by the commands that change a name's repeating detail.</summary>
internal static class NameProfileRules
{
    /// <summary>The NCIC identifier type for a Social Security Number, which has its own protected field.</summary>
    public const string SocialSecurityIdentifierCode = "SOC";

    /// <summary>
    /// Loads a name in the user's jurisdiction, tracked, with the rows of <paramref name="kind"/>
    /// (and descriptor history when <paramref name="kind"/> is null). Names are a shared index,
    /// so any agency in the jurisdiction may add detail to them.
    /// </summary>
    public static async Task<Name> LoadAsync(
        IApplicationDbContext db,
        ITenantProvider tenantProvider,
        Guid nameId,
        string? kind,
        CancellationToken cancellationToken)
    {
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var query = db.Names.Where(n => n.Id == nameId && n.JurisdictionId == jurisdictionId);

        query = kind switch
        {
            null => query.Include(n => n.DescriptorHistory),
            NameProfileItemKinds.Alias => query.Include(n => n.Aliases),
            NameProfileItemKinds.AdditionalDateOfBirth => query.Include(n => n.AdditionalDatesOfBirth),
            NameProfileItemKinds.Identifier => query.Include(n => n.Identifiers),
            NameProfileItemKinds.ScarMarkTattoo => query.Include(n => n.ScarsMarksTattoos),
            NameProfileItemKinds.Address => query.Include(n => n.Addresses),
            NameProfileItemKinds.Email => query.Include(n => n.Emails),
            NameProfileItemKinds.Employer => query.Include(n => n.Employers),
            _ => throw new InvalidOperationException($"Unknown kind of name detail '{kind}'.")
        };

        return await query.FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("Name record not found.");
    }

    /// <summary>
    /// A picklist value must be an active item of <paramref name="picklistType"/> in the user's
    /// agency. A value left as it was is accepted even if the item has since been deactivated.
    /// </summary>
    public static async Task EnsurePicklistItemAsync(
        IApplicationDbContext db,
        ITenantProvider tenantProvider,
        string picklistType,
        Guid? itemId,
        Guid? unchangedItemId,
        string fieldName,
        CancellationToken cancellationToken)
    {
        if (itemId is not { } id || id == unchangedItemId)
            return;

        var agencyId = tenantProvider.GetAgencyId();
        var valid = await db.PicklistItems.AnyAsync(
            p => p.Id == id && p.AgencyId == agencyId && p.PicklistType == picklistType && p.IsActive,
            cancellationToken);

        if (!valid)
            throw new InvalidOperationException($"The {fieldName} is not an active choice in this agency's picklist.");
    }

    /// <summary>
    /// The report a detail came from, when one is given. It must be a report the user's agency
    /// can see; a voided incident is refused, as for involvements.
    /// </summary>
    public static async Task<SourceReport?> ResolveSourceAsync(
        IApplicationDbContext db,
        string? ownerType,
        Guid? ownerId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ownerType) || ownerId is not { } id)
            return null;

        await InvolvementRules.ResolveWritableOwnerAgencyAsync(db, ownerType, id, cancellationToken);
        return new SourceReport(ownerType, id);
    }

    public static async Task EnsureNotSocialSecurityTypeAsync(
        IApplicationDbContext db,
        Guid identifierTypeId,
        CancellationToken cancellationToken)
    {
        var code = await db.PicklistItems.AsNoTracking()
            .Where(p => p.Id == identifierTypeId)
            .Select(p => p.Value)
            .FirstOrDefaultAsync(cancellationToken);

        if (string.Equals(code, SocialSecurityIdentifierCode, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "Enter a Social Security Number in the name's SSN field, where it is masked and protected, not as an identifier.");
    }

    public static async Task EnsureLocationExistsAsync(
        IApplicationDbContext db,
        ITenantProvider tenantProvider,
        Guid locationId,
        CancellationToken cancellationToken)
    {
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        if (!await db.Locations.AnyAsync(l => l.Id == locationId && l.JurisdictionId == jurisdictionId, cancellationToken))
            throw new InvalidOperationException("Location record not found.");
    }

    public static async Task EnsureBusinessNameAsync(
        IApplicationDbContext db,
        ITenantProvider tenantProvider,
        Guid? employerNameId,
        CancellationToken cancellationToken)
    {
        if (employerNameId is not { } id)
            return;

        var jurisdictionId = tenantProvider.GetJurisdictionId();
        if (!await db.Names.AnyAsync(
                n => n.Id == id && n.JurisdictionId == jurisdictionId && n.NameType == NameTypes.Business,
                cancellationToken))
            throw new InvalidOperationException("The employer must be a business in the name index.");
    }
}
