using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Involvements;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names.Profile;

/// <summary>Loading and checks shared by the commands that change a name's repeating detail.</summary>
internal static class NameProfileRules
{
    /// <summary>The NCIC identifier type for a Social Security Number, which has its own protected field.</summary>
    public const string SocialSecurityIdentifierCode = "SOC";

    public const string SocialSecurityNumberMessage =
        "Enter a Social Security Number in the name's SSN field, where it is masked and protected, not as an identifier.";

    // 123-45-6789 or 123 45 6789. A bare nine-digit number is not refused: passport, alien
    // registration and some licence numbers have nine digits too.
    private static readonly Regex SocialSecurityNumberShape =
        new(@"^\s*\d{3}[- ]\d{2}[- ]\d{4}\s*$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>True for a value written the way a Social Security Number is written.</summary>
    public static bool LooksLikeSocialSecurityNumber(string? value) =>
        value is not null && SocialSecurityNumberShape.IsMatch(value);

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

    /// <summary>
    /// Refuses the NCIC SOC type and any agency-added type that names a Social Security Number
    /// (code SSN, or a label mentioning Social Security).
    /// </summary>
    public static async Task EnsureNotSocialSecurityTypeAsync(
        IApplicationDbContext db,
        Guid identifierTypeId,
        CancellationToken cancellationToken)
    {
        var type = await db.PicklistItems.AsNoTracking()
            .Where(p => p.Id == identifierTypeId)
            .Select(p => new { p.Value, p.Label })
            .FirstOrDefaultAsync(cancellationToken);
        if (type is null)
            return;

        if (string.Equals(type.Value, SocialSecurityIdentifierCode, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(type.Value, "SSN", StringComparison.OrdinalIgnoreCase) ||
            type.Label.Contains("social security", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(SocialSecurityNumberMessage);
    }

    /// <summary>
    /// A correction's item is on the name, before anything else about it is checked, so an item id that is not answers
    /// as the domain answers it (<c>name.profile.notfound</c>), whatever the caller may read.
    /// </summary>
    public static void EnsureItemOnName(Guid? itemId, NameProfileItem? item, string kind)
    {
        if (itemId is not null && (item is null || item.IsRemoved))
            throw new DomainException("name.profile.notfound",
                $"That {NameProfileItemKinds.Describe(kind)} is not on this name, or it was removed.");
    }

    /// <param name="held">The locations the name already has at an address: kept without <c>location.read</c>. A newly
    /// chosen one needs it (roadmap 1.3: a link needs its record's read permission, 1.25 PR 12a), and is refused as not
    /// found.</param>
    public static async Task EnsureLocationExistsAsync(
        IApplicationDbContext db,
        ITenantProvider tenantProvider,
        Guid locationId,
        CancellationToken cancellationToken,
        IReadOnlySet<Guid>? held = null)
    {
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        if ((held?.Contains(locationId) != true && !db.Access.CanReadLocations)
            || !await db.Locations.AnyAsync(l => l.Id == locationId && l.JurisdictionId == jurisdictionId, cancellationToken))
            throw new InvalidOperationException("Location record not found.");
    }

    /// <param name="held">The businesses the name already lists as employers: kept without <c>name.read</c>. A newly
    /// chosen one needs it (roadmap 1.3, 1.25 PR 12a), and is refused as the business not being in the index.</param>
    public static async Task EnsureBusinessNameAsync(
        IApplicationDbContext db,
        ITenantProvider tenantProvider,
        Guid? employerNameId,
        CancellationToken cancellationToken,
        IReadOnlySet<Guid>? held = null)
    {
        if (employerNameId is not { } id)
            return;

        var jurisdictionId = tenantProvider.GetJurisdictionId();
        if ((held?.Contains(id) != true && !db.Access.CanReadNames) || !await db.Names.AnyAsync(
                n => n.Id == id && n.JurisdictionId == jurisdictionId && n.NameType == NameTypes.Business && n.MergedIntoNameId == null,
                cancellationToken))
            throw new InvalidOperationException("The employer must be a business in the name index.");
    }
}
