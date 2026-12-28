using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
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
            NameProfileItemKinds.OrganizationContact => query.Include(n => n.OrganizationContacts),
            _ => throw new InvalidOperationException($"Unknown kind of name detail '{kind}'.")
        };

        return await query.FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("Name record not found.");
    }

    /// <summary>
    /// Tells a name loaded with its descriptions which of the records they came from, or a new one comes from, a court sealed
    /// (<see cref="Name.SetSealedSources"/>; roadmap 1.20, 3.3 D18). Asked before a description is added, by whatever way: recorded, by an edit, or by a merge.
    /// </summary>
    public static async Task SetSealedSourcesAsync(IApplicationDbContext db, Name name, Guid? newSource, CancellationToken cancellationToken)
    {
        var sources = name.DescriptorHistory.Select(e => e.SourceOwnerId).Append(newSource).OfType<Guid>().Distinct().ToList();
        if (sources.Count > 0)
            name.SetSealedSources(await SealedRecords.Ids(db).Where(id => sources.Contains(id)).ToHashSetAsync(cancellationToken));
    }

    /// <summary>
    /// The row of detail a request names, as the caller may know of it: an id that is on no name for a row whose source is a report closed
    /// to them (roadmap 1.20; 3.3 D18), so that changing or removing it is refused as for a row that does not exist. Null for a new row.
    /// </summary>
    public static async Task<Guid?> OpenItemAsync(
        IApplicationDbContext db, Name name, string kind, Guid? itemId, CancellationToken cancellationToken)
    {
        var source = itemId is { } id ? name.ProfileItems(kind).FirstOrDefault(i => i.Id == id)?.SourceOwnerId : null;
        return (await AgencyScopeExtensions.ClosedSourcesAsync(db.Access, [source], cancellationToken)).Count == 0 ? itemId : Guid.Empty;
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
    /// An identifier type fits the kind of name it is put on (roadmap 1.13, D8): on an organization the NCIC person identifier
    /// values of the defaults are refused, on a person an organization's four (<see cref="OrganizationIdentifierTypes"/>); a
    /// type an agency added itself fits either. Checked when a row is added or changed, so a row held before the rule is kept
    /// until it is corrected.
    /// </summary>
    public static async Task EnsureIdentifierTypeFitsNameAsync(
        IApplicationDbContext db,
        string nameType,
        Guid identifierTypeId,
        CancellationToken cancellationToken)
    {
        var value = await db.PicklistItems.AsNoTracking()
            .Where(p => p.Id == identifierTypeId)
            .Select(p => p.Value)
            .FirstOrDefaultAsync(cancellationToken);
        if (value is null)
            return;

        if (nameType == NameTypes.Business && OrganizationIdentifierTypes.IsPersonValue(value))
            throw new DomainException(PersonIdentifierTypeCode,
                "That identifier type is a person's. For an organization, choose its federal employer identification number, "
                + "state taxpayer number, sales tax permit number, or a business, alcohol or other license or permit number.");
        if (nameType == NameTypes.Person && OrganizationIdentifierTypes.IsOrganizationValue(value))
            throw new DomainException(OrganizationIdentifierTypeCode,
                "That identifier type is an organization's. A person's identifiers are the NCIC ones, or a type your agency added.");
    }

    /// <summary>The refusal of a person's identifier type on an organization (D8).</summary>
    public const string PersonIdentifierTypeCode = "name.identifier.person-type";

    /// <summary>The refusal of an organization's identifier type on a person (D8).</summary>
    public const string OrganizationIdentifierTypeCode = "name.identifier.organization-type";

    /// <summary>
    /// Of <paramref name="identifierTypeIds"/> (items of any agency in the jurisdiction, since a name's rows are shared), the
    /// ones that are an organization's identifier types (D8).
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> OrganizationIdentifierTypeIdsAsync(
        IApplicationDbContext db, IEnumerable<Guid> identifierTypeIds, CancellationToken cancellationToken)
    {
        var ids = identifierTypeIds.Distinct().ToList();
        if (ids.Count == 0)
            return new HashSet<Guid>();

        var types = await db.PicklistItems.AsNoTracking()
            .Where(p => ids.Contains(p.Id) && p.PicklistType == PicklistTypes.NameIdentifierType)
            .Select(p => new { p.Id, p.Value })
            .ToListAsync(cancellationToken);
        return types.Where(t => OrganizationIdentifierTypes.IsOrganizationValue(t.Value)).Select(t => t.Id).ToHashSet();
    }

    /// <summary>The user's agency's active item of <paramref name="picklistType"/> with <paramref name="value"/>, or null.</summary>
    public static async Task<Guid?> ActiveItemIdAsync(
        IApplicationDbContext db, ITenantProvider tenantProvider, string picklistType, string value, CancellationToken cancellationToken)
    {
        var agencyId = tenantProvider.GetAgencyId();
        return await db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && p.PicklistType == picklistType && p.Value == value && p.IsActive)
            .Select(p => (Guid?)p.Id)
            .FirstOrDefaultAsync(cancellationToken);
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

    /// <summary>
    /// An organization's contact is any active name of the jurisdiction, a person or an organization (roadmap 1.13, D11): not
    /// merged into another record, not deleted, and one the user may see (the name index's filters, so a name that is only a
    /// juvenile subject the user may not see is not found). Choosing one needs <c>name.read</c>, as an employer does; the
    /// contact a row already names (<paramref name="held"/>) is kept without it. Refused as the name not being in the index.
    /// </summary>
    public static async Task EnsureContactNameAsync(
        IApplicationDbContext db,
        ITenantProvider tenantProvider,
        Guid contactNameId,
        CancellationToken cancellationToken,
        Guid? held = null)
    {
        if (held == contactNameId)
            return;

        var jurisdictionId = tenantProvider.GetJurisdictionId();
        if (!db.Access.CanReadNames || !await db.Names.AnyAsync(
                n => n.Id == contactNameId && n.JurisdictionId == jurisdictionId && n.MergedIntoNameId == null, cancellationToken))
            throw new InvalidOperationException(ContactNotInIndexMessage);
    }

    /// <summary>The refusal of a contact that is not an active name the user may choose.</summary>
    public const string ContactNotInIndexMessage = "The contact must be a person or organization in the name index.";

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
