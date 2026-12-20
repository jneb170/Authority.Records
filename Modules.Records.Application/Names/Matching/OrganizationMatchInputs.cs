using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Organizations;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Names.Matching;

/// <summary>
/// What an organization is matched on beyond its name (roadmap 1.13, D7 to D9), read from a request or from the name's own
/// rows, so a create, a search before create and the edit checks probe alike.
/// </summary>
internal static class OrganizationMatchInputs
{
    /// <summary>
    /// A request's identifiers of the four organization types, by code; those of any other type are not matched on. The type
    /// ids are items of any agency in the jurisdiction (<see cref="NameMatchKeyLoader.OrganizationIdentifierTypesAsync"/>).
    /// </summary>
    public static async Task<IReadOnlyList<NameMatchOrganizationIdentifier>> ProbeIdentifiersAsync(
        IApplicationDbContext db, Guid jurisdictionId, IReadOnlyList<OrganizationIdentifierInput>? identifiers, CancellationToken cancellationToken)
    {
        if (identifiers is not { Count: > 0 })
            return [];

        var types = await NameMatchKeyLoader.OrganizationIdentifierTypesAsync(db, jurisdictionId, cancellationToken);
        return identifiers
            .Where(i => i.IdentifierTypeId is { } type && types.ContainsKey(type) && !string.IsNullOrWhiteSpace(i.Value))
            .Select(i => new NameMatchOrganizationIdentifier(types[i.IdentifierTypeId!.Value], i.Value!, i.IssuingAuthority))
            .ToList();
    }

    /// <summary>The name's identifier rows of the four organization types, by code. Its identifiers must be loaded.</summary>
    public static IReadOnlyList<NameMatchOrganizationIdentifier> IdentifiersOf(Name name, IReadOnlyDictionary<Guid, string> types) =>
        name.Identifiers
            .Where(i => !i.IsRemoved && types.ContainsKey(i.IdentifierTypeId))
            .Select(i => new NameMatchOrganizationIdentifier(types[i.IdentifierTypeId], i.Value, i.IssuingAuthority))
            .ToList();

    /// <summary>
    /// The locations of the name's premises rows (D7) that have not ended by <paramref name="today"/>: the rows of the premises
    /// type with no end date or one not before today. Its addresses must be loaded.
    /// </summary>
    public static IReadOnlyList<Guid> CurrentPremisesRowsOf(Name name, IReadOnlyCollection<Guid> premisesTypeIds, DateOnly today) =>
        name.Addresses
            .Where(a => !a.IsRemoved && a.AddressTypeId is { } type && premisesTypeIds.Contains(type)
                        && (a.ToDate is not { } to || DateOnly.FromDateTime(to) >= today))
            .Select(a => a.LocationId)
            .Distinct()
            .ToList();

    /// <summary>An organization of the name type given: only an organization is matched on premises and identifiers.</summary>
    public static bool IsOrganization(string? nameType) => nameType == NameTypes.Business;
}
