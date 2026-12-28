using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// Everything a save says about a location (roadmap 1.12): what it leaves out is cleared. What each kind needs is in
/// <see cref="LocationRules"/>.
/// </summary>
public sealed record LocationContent
{
    /// <summary>One of <see cref="LocationKinds"/>.</summary>
    public string Kind { get; init; } = LocationKinds.Address;

    public string? StreetNumber { get; init; }
    public Guid? PreDirectionId { get; init; }

    /// <summary>The street's name; empty for a kind that has none.</summary>
    public string StreetAddress { get; init; } = string.Empty;

    public Guid? StreetTypeId { get; init; }
    public Guid? PostDirectionId { get; init; }

    public Guid? CrossPreDirectionId { get; init; }

    /// <summary>The second street of an intersection.</summary>
    public string? CrossStreetName { get; init; }

    public Guid? CrossStreetTypeId { get; init; }
    public Guid? CrossPostDirectionId { get; init; }

    /// <summary>One of <see cref="LocationUnitTypes"/>; the unit's number is <see cref="AptSuite"/>.</summary>
    public string? UnitType { get; init; }

    public string? AptSuite { get; init; }

    /// <summary>Empty for a place given by its coordinates alone.</summary>
    public string City { get; init; } = string.Empty;

    public string? County { get; init; }
    public Guid? StateId { get; init; }
    public Guid? CountryId { get; init; }
    public string? Zip { get; init; }

    /// <summary>
    /// The point in decimal degrees, with <see cref="Longitude"/>: both or neither, kept to six decimals (<see cref="GeoCoordinates"/>).
    /// </summary>
    public double? Latitude { get; init; }

    public double? Longitude { get; init; }

    /// <summary>One of <see cref="CoordinateSources"/>. Null is a caller that does not say.</summary>
    public string? CoordinateSource { get; init; }

    /// <summary>How far off the point can be, in whole meters: what a GPS says of its own position.</summary>
    public int? CoordinateAccuracyMeters { get; init; }

    /// <summary>One of <see cref="GeocodeQualities"/>.</summary>
    public string? GeocodeQuality { get; init; }

    /// <summary>
    /// The coordinates as text, from a caller that does not send the numbers. A new location's point is read from it
    /// (<see cref="WithPointRead"/>); <see cref="Location.Save"/> does not read it.
    /// </summary>
    public string? Coordinates { get; init; }

    /// <summary>Where it is, in words, for a place with no address.</summary>
    public string? PlaceDescription { get; init; }

    /// <summary>What it is known as, in order; the first is the location's common place name.</summary>
    public IReadOnlyList<string> PlaceNames { get; init; } = [];

    /// <summary>A code of <see cref="Common.Nibrs.NibrsCodes.LocationType"/>.</summary>
    public string? PremiseTypeCode { get; init; }

    public int? Floors { get; init; }
    public string? Comments { get; init; }

    /// <summary>The one-line address.</summary>
    public string? Address { get; init; }

    /// <summary>
    /// The content as it is stored: trimmed, blanks as null (or empty for the street and the city, whose columns are required),
    /// codes as they are spelled, and each place name once, whatever its case. A code that is not one stays as it was given, for
    /// <see cref="LocationRules.Check"/> to refuse.
    /// </summary>
    public LocationContent Normalized() => this with
    {
        Kind = LocationKinds.Find(Kind) ?? Kind,
        StreetNumber = Text(StreetNumber),
        StreetAddress = Text(StreetAddress) ?? string.Empty,
        CrossStreetName = Text(CrossStreetName),
        UnitType = LocationUnitTypes.Find(UnitType) ?? Text(UnitType),
        AptSuite = Text(AptSuite),
        City = Text(City) ?? string.Empty,
        County = Text(County),
        Zip = Text(Zip),
        Latitude = Latitude is { } latitude && double.IsFinite(latitude) ? GeoCoordinates.Round(latitude) : Latitude,
        Longitude = Longitude is { } longitude && double.IsFinite(longitude) ? GeoCoordinates.Round(longitude) : Longitude,
        CoordinateSource = CoordinateSources.Find(CoordinateSource) ?? Text(CoordinateSource),
        GeocodeQuality = GeocodeQualities.Find(GeocodeQuality) ?? Text(GeocodeQuality),
        Coordinates = Text(Coordinates),
        PlaceDescription = Text(PlaceDescription),
        PlaceNames = PlaceNames.Select(Text).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
        PremiseTypeCode = Text(PremiseTypeCode),
        Comments = Text(Comments),
        Address = Text(Address),
    };

    /// <summary>
    /// The content with its point read from <see cref="Coordinates"/> where the caller gave no numbers. Text that is no point is left
    /// for the location to refuse.
    /// </summary>
    public LocationContent WithPointRead() =>
        Latitude is null && Longitude is null && GeoCoordinates.TryReadPoint(Coordinates, out var latitude, out var longitude)
            ? this with { Latitude = latitude, Longitude = longitude }
            : this;

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
