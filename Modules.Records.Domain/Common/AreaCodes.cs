namespace Modules.Records.Domain.Common;

/// <summary>
/// What an agency's area layer divides its city into (roadmap 1.12, D14). A fixed code: a public output asks for a layer by its kind,
/// and the agency's own word for it is the layer's name.
/// </summary>
public static class AreaLayerKinds
{
    public const string Beat = "Beat";
    public const string Sector = "Sector";
    public const string District = "District";
    public const string ReportingArea = "ReportingArea";
    public const string Zone = "Zone";
    public const string CouncilDistrict = "CouncilDistrict";
    public const string CensusTract = "CensusTract";
    public const string County = "County";

    /// <summary>Anything else, by the name the agency gives it.</summary>
    public const string Other = "Other";

    public static readonly IReadOnlyList<string> All =
        [Beat, Sector, District, ReportingArea, Zone, CouncilDistrict, CensusTract, County, Other];

    /// <summary>The value as stored, matched without regard to case, or null when it is not a kind.</summary>
    public static string? Find(string? value) => AreaCodeLists.Find(All, value);

    /// <summary>The kind as a sentence starts with it: "Beat", "Reporting area".</summary>
    public static string Title(string kind) => kind switch
    {
        ReportingArea => "Reporting area",
        CouncilDistrict => "Council district",
        CensusTract => "Census tract",
        Other => "Area",
        _ => kind,
    };
}

/// <summary>Where a boundary version stands (roadmap 1.12, D14).</summary>
public static class AreaVersionStatuses
{
    /// <summary>Loaded and not yet used for anything; the only one that can be deleted.</summary>
    public const string Draft = "Draft";

    /// <summary>The layer's activated version with the latest date.</summary>
    public const string Active = "Active";

    /// <summary>
    /// Activated too, but another has a later date, or took its place on its own date. In the first case it is still the version in
    /// force on the days between its date and the next version's.
    /// </summary>
    public const string Superseded = "Superseded";

    public static readonly IReadOnlyList<string> All = [Draft, Active, Superseded];
}

/// <summary>What a boundary file holds (roadmap 1.12, D16).</summary>
public static class AreaFileFormats
{
    /// <summary>RFC 7946 GeoJSON: a collection of polygons.</summary>
    public const string GeoJson = "GeoJson";

    /// <summary>A CSV table of address ranges.</summary>
    public const string AddressRanges = "AddressRanges";

    public static readonly IReadOnlyList<string> All = [GeoJson, AddressRanges];

    /// <summary>The value as stored, matched without regard to case, or null when it is not a format.</summary>
    public static string? Find(string? value) => AreaCodeLists.Find(All, value);
}

/// <summary>Which numbers of an address range are in it (roadmap 1.12, D16).</summary>
public static class AddressRangeSides
{
    public const string Odd = "Odd";
    public const string Even = "Even";
    public const string Both = "Both";

    public static readonly IReadOnlyList<string> All = [Odd, Even, Both];

    /// <summary>The value as stored, from the word or its first letter as dispatch tables write it, or null when it is neither.</summary>
    public static string? Find(string? value) =>
        AreaCodeLists.Find(All, value)
        ?? (value?.Trim() is { Length: 1 } letter ? All.FirstOrDefault(s => s.StartsWith(letter, StringComparison.OrdinalIgnoreCase)) : null);

    /// <summary>True when the number is on that side of the street.</summary>
    public static bool Has(string side, int number) => side == Both || (side == Even) == (number % 2 == 0);

    /// <summary>True when some number can be in a range of either side.</summary>
    public static bool Meet(string one, string other) => one == other || one == Both || other == Both;
}

/// <summary>How it is known which area of a layer a place is in, or why it is in none (roadmap 1.12, D18).</summary>
public static class AreaAssignmentMethods
{
    /// <summary>The street and number are in one of the layer's address ranges: the agency's own table has the address.</summary>
    public const string AddressRange = "AddressRange";

    /// <summary>The point is inside the area's shape.</summary>
    public const string Polygon = "Polygon";

    /// <summary>In none that is known: no address range says which (none has the address, or two put it in different areas), and it has no coordinates.</summary>
    public const string NoCoordinates = "NoCoordinates";

    /// <summary>In none: no address range says which, as above, and its point is outside every shape.</summary>
    public const string OutsideAreas = "OutsideAreas";

    public static readonly IReadOnlyList<string> All = [AddressRange, Polygon, NoCoordinates, OutsideAreas];
}

file static class AreaCodeLists
{
    public static string? Find(IReadOnlyList<string> all, string? value) =>
        all.FirstOrDefault(code => string.Equals(code, value?.Trim(), StringComparison.OrdinalIgnoreCase));
}
