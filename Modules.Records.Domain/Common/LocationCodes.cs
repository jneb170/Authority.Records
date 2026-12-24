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
