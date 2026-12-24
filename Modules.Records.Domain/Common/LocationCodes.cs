namespace Modules.Records.Domain.Common;

/// <summary>
/// What a location is (roadmap 1.12, D1). A fixed code, not a picklist value: the rules in <see cref="LocationRules"/>
/// depend on it, and the record is shared by agencies whose picklists differ. It is chosen by a save, never inferred.
/// </summary>
public static class LocationKinds
{
    /// <summary>A street address: a street name and a city.</summary>
    public const string Address = "Address";

    /// <summary>Where two streets cross: no street number and no unit.</summary>
    public const string Intersection = "Intersection";

    /// <summary>A place known by name ("Haggard Park"), with a city or coordinates.</summary>
    public const string NamedPlace = "NamedPlace";

    /// <summary>A place someone described ("behind the grain elevator"), with a city or coordinates.</summary>
    public const string DescribedPlace = "DescribedPlace";

    /// <summary>A point on the map and nothing else.</summary>
    public const string CoordinatesOnly = "CoordinatesOnly";

    public static readonly IReadOnlyList<string> All = [Address, Intersection, NamedPlace, DescribedPlace, CoordinatesOnly];

    /// <summary>The value as stored, matched without regard to case, or null when it is not a kind.</summary>
    public static string? Find(string? value) =>
        All.FirstOrDefault(k => string.Equals(k, value?.Trim(), StringComparison.OrdinalIgnoreCase));

    public static string Label(string kind) => kind switch
    {
        Address => "Street address",
        Intersection => "Intersection",
        NamedPlace => "Named place",
        DescribedPlace => "Described place",
        CoordinatesOnly => "Coordinates only",
        _ => kind,
    };
}

/// <summary>
/// What an apartment or suite number numbers (roadmap 1.12, D5), beside <c>AptSuite</c>, which keeps the number itself.
/// The codes are the abbreviations USPS Publication 28 gives for these units.
/// </summary>
public static class LocationUnitTypes
{
    public const string Apartment = "APT";
    public const string Suite = "STE";
    public const string Unit = "UNIT";
    public const string Lot = "LOT";
    public const string Building = "BLDG";
    public const string Floor = "FL";
    public const string Room = "RM";
    public const string Space = "SPC";
    public const string Trailer = "TRLR";

    public static readonly IReadOnlyList<string> All = [Apartment, Suite, Unit, Lot, Building, Floor, Room, Space, Trailer];

    /// <summary>The value as stored, matched without regard to case, or null when it is not a unit type.</summary>
    public static string? Find(string? value) =>
        All.FirstOrDefault(t => string.Equals(t, value?.Trim(), StringComparison.OrdinalIgnoreCase));

    public static string Label(string code) => code switch
    {
        Apartment => "Apartment",
        Suite => "Suite",
        Unit => "Unit",
        Lot => "Lot",
        Building => "Building",
        Floor => "Floor",
        Room => "Room",
        Space => "Space",
        Trailer => "Trailer",
        _ => code,
    };
}

/// <summary>
/// Whether a person has confirmed that a location is right (roadmap 1.12, D8). An unverified location is saved and used like
/// any other; a change to where it is makes a verified one unverified again.
/// </summary>
public static class LocationVerificationStatuses
{
    public const string Unverified = "Unverified";
    public const string Verified = "Verified";

    public static readonly IReadOnlyList<string> All = [Unverified, Verified];
}

/// <summary>
/// Where a location's point came from (roadmap 1.12, D4). A fixed code, not the CoordinateSource picklist: what must be replaced if
/// a geocoder's terms do not allow keeping its points is told by it, and so is what a person should look at.
/// </summary>
public static class CoordinateSources
{
    /// <summary>A geocoder found it from an address.</summary>
    public const string Geocoder = "Geocoder";

    /// <summary>A device's own position.</summary>
    public const string Gps = "Gps";

    /// <summary>A person put or moved a pin on a map.</summary>
    public const string MapPin = "MapPin";

    /// <summary>A person typed the numbers.</summary>
    public const string Typed = "Typed";

    /// <summary>The caller did not say. An older form fills its point from a geocoder too, so it can be one's.</summary>
    public const string Unspecified = "Unspecified";

    /// <summary>
    /// Read from the text recorded before the numbers (<c>LocationCoordinatesBackfill</c>). No caller can give it to a point: it stays
    /// with the point it was given to.
    /// </summary>
    public const string Legacy = "Legacy";

    public static readonly IReadOnlyList<string> All = [Geocoder, Gps, MapPin, Typed, Unspecified, Legacy];

    /// <summary>What a caller may say of a new point.</summary>
    public static readonly IReadOnlyList<string> Given = [Geocoder, Gps, MapPin, Typed, Unspecified];

    /// <summary>The value as stored, matched without regard to case, or null when it is not a source.</summary>
    public static string? Find(string? value) =>
        All.FirstOrDefault(s => string.Equals(s, value?.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>What a geocoder said of its own match (roadmap 1.12, D4), from the best to the least.</summary>
public static class GeocodeQualities
{
    /// <summary>The building itself.</summary>
    public const string Rooftop = "Rooftop";

    /// <summary>Between two known addresses on the street.</summary>
    public const string Interpolated = "Interpolated";

    /// <summary>The middle of a street or an area.</summary>
    public const string Center = "Center";

    public const string Approximate = "Approximate";

    public static readonly IReadOnlyList<string> All = [Rooftop, Interpolated, Center, Approximate];

    /// <summary>The value as stored, matched without regard to case, or null when it is not one.</summary>
    public static string? Find(string? value) =>
        All.FirstOrDefault(q => string.Equals(q, value?.Trim(), StringComparison.OrdinalIgnoreCase));
}
