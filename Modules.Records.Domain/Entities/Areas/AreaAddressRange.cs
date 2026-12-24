using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Entities.Areas;

/// <summary>What a line of an address-range table says.</summary>
/// <param name="StreetKey">The street in the form a location's match key has, by which the two are compared.</param>
/// <param name="Side">One of <see cref="AddressRangeSides"/>.</param>
/// <param name="CityKey">The city in the form a location's match key has; null when the line gives a ZIP code alone.</param>
/// <param name="Zip">Five digits; null when the line gives a city alone.</param>
public sealed record AddressRangeContent(
    string? PreDirection, string StreetName, string? StreetType, string? PostDirection, string StreetKey,
    int FromNumber, int ToNumber, string Side, string? City, string? CityKey, string? Zip, string AreaCode);

/// <summary>
/// The numbers of a street that are in an area (roadmap 1.12, D14 and D16), as dispatch tables give them. Read only through its version,
/// which never changes it.
/// </summary>
/// <remarks>
/// The street and the city are kept as the file gave them beside their keys: a change to how a key is made makes these again too, as it does
/// a location's.
/// </remarks>
public sealed class AreaAddressRange
{
    public const int StreetNameMaxLength = 200;

    /// <summary>A direction or a street type, as a word or an abbreviation.</summary>
    public const int StreetPartMaxLength = 30;

    public const int CityMaxLength = 100;
    public const int ZipLength = 5;

    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid VersionId { get; private set; }
    public string? PreDirection { get; private set; }
    public string StreetName { get; private set; } = string.Empty;
    public string? StreetType { get; private set; }
    public string? PostDirection { get; private set; }
    public string StreetKey { get; private set; } = string.Empty;
    public int FromNumber { get; private set; }
    public int ToNumber { get; private set; }

    /// <summary>One of <see cref="AddressRangeSides"/>.</summary>
    public string Side { get; private set; } = string.Empty;

    public string? City { get; private set; }
    public string? CityKey { get; private set; }
    public string? Zip { get; private set; }

    /// <summary>The <see cref="Area.Code"/> of the version's area it is in.</summary>
    public string AreaCode { get; private set; } = string.Empty;

    private AreaAddressRange() { } // EF

    internal AreaAddressRange(AreaLayerVersion version, AddressRangeContent content)
    {
        if (content.StreetKey.Length is 0 or > LocationMatchKeys.MaxLength || content.CityKey?.Length > LocationMatchKeys.MaxLength)
            throw new DomainException("area.range-street", "An address range is on a street.");
        if (content.FromNumber < 0 || content.ToNumber < content.FromNumber)
            throw new DomainException("area.range-numbers", "An address range goes from a number to one that is not lower.");
        if (content.CityKey is null && content.Zip is null)
            throw new DomainException("area.range-place", "An address range is in a city or a ZIP code.");

        Id = Guid.NewGuid();
        (JurisdictionId, AgencyId, VersionId) = (version.JurisdictionId, version.AgencyId, version.Id);
        (PreDirection, StreetName, StreetType, PostDirection) = (content.PreDirection, content.StreetName, content.StreetType, content.PostDirection);
        (StreetKey, FromNumber, ToNumber) = (content.StreetKey, content.FromNumber, content.ToNumber);
        Side = AddressRangeSides.Find(content.Side) ?? throw new DomainException("area.range-side", "Say which side of the street the range is on.");
        (City, CityKey, Zip, AreaCode) = (content.City, content.CityKey, content.Zip, content.AreaCode);
    }
}
