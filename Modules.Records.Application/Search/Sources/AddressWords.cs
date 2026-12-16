namespace Modules.Records.Application.Search.Sources;

/// <summary>
/// The words every address carries, long and short (roadmap 1.14, A4): a direction ("E", "East") or a street type
/// ("St", "Street"), each with the forms an agency's picklist item may hold as its value or label. A location stores
/// these as picklist ids and the bare street name as text, so the location search resolves such a word to the items
/// before the query. The lists are every form, whatever an agency's picklists hold, as the location pickers' are
/// (<c>web/src/features/locations/streetName.ts</c>).
/// </summary>
internal static class AddressWords
{
    // Each group is one direction or street type: its standard abbreviation first, then its other forms.
    private static readonly string[][] Directions =
    [
        ["N", "NORTH"], ["S", "SOUTH"], ["E", "EAST"], ["W", "WEST"],
        ["NE", "NORTHEAST"], ["NW", "NORTHWEST"], ["SE", "SOUTHEAST"], ["SW", "SOUTHWEST"],
    ];

    private static readonly string[][] StreetTypes =
    [
        ["ST", "STREET"], ["AVE", "AV", "AVENUE"], ["BLVD", "BOULEVARD"], ["DR", "DRIVE"], ["CT", "COURT"],
        ["LN", "LANE"], ["PL", "PLACE"], ["RD", "ROAD"], ["HWY", "HIGHWAY"], ["PKWY", "PARKWAY"], ["WAY"],
        ["CIR", "CIRCLE"], ["TRL", "TRAIL"], ["TER", "TERRACE"], ["EXPY", "EXPRESSWAY"], ["FWY", "FREEWAY"], ["PIKE"],
        ["LOOP"], ["SQ", "SQUARE"], ["CV", "COVE"], ["PT", "POINT"], ["ALY", "ALLEY"], ["XING", "CROSSING"],
        ["BND", "BEND"], ["RUN"], ["ROW"], ["WALK"], ["PATH"],
    ];

    /// <summary>The word without its periods ("N." is "N", "St." is "St").</summary>
    public static string Clean(string word) => word.Replace(".", string.Empty, StringComparison.Ordinal);

    /// <summary>Every form of the direction the word is, in capitals; empty when it is none.</summary>
    public static IReadOnlyList<string> DirectionForms(string word) => FormsOf(Directions, word);

    /// <summary>Every form of the street type the word is, in capitals; empty when it is none.</summary>
    public static IReadOnlyList<string> StreetTypeForms(string word) => FormsOf(StreetTypes, word);

    private static IReadOnlyList<string> FormsOf(string[][] groups, string word)
    {
        var upper = Clean(word).ToUpperInvariant();
        var group = groups.FirstOrDefault(g => g.Contains(upper, StringComparer.Ordinal));
        return group is null ? [] : Array.AsReadOnly(group);
    }
}
