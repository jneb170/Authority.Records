using System.Text.RegularExpressions;
using Modules.Records.Application.Search.Sources;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Common;

/// <summary>
/// The parts of a one-line address that say where it is, for withholding a protected person's address wherever it is written
/// (roadmap 1.12). An address used to begin with its street, so the text before its first comma was enough. A place can now lead
/// with its name, its description or its coordinates, with the street behind them ("Shady Pines, 901 Larkspur Ln, Austin"), and
/// each of those tells the address by itself.
/// </summary>
internal static partial class AddressLines
{
    /// <summary>
    /// The lines of the address, each enough to find it: what it leads with, and any street behind that (without the unit written
    /// on its end too: "12 Oak St #4" is found by "12 Oak St"). Never the city, the state, the ZIP code or a unit, which many
    /// addresses share, nor common words alone ("Trailer", "behind the barn"), since each line is looked for in every text about
    /// the person. When nothing else is left, all of it before the state.
    /// </summary>
    public static IReadOnlyList<string> Of(string? address)
    {
        var (all, end) = Split(address);
        var parts = all.Take(end).Select(p => p.Text).ToList();
        var lead = parts.FindIndex(p => !Unit().IsMatch(p));
        var leadsWithPlace = lead >= 0 && !IsStreet(parts[lead]);
        var lines = new List<string>();
        for (var i = 0; i < parts.Count; i++)
        {
            // Behind a place's name anything that is not the city is taken for the street, which can have neither number nor type.
            var isCity = i > 0 && i == parts.Count - 1;
            if (StartsWithNumberOrCrosses(parts[i])
                || ((i == lead || leadsWithPlace) && !isCity && !Unit().IsMatch(parts[i]) && TellsAPlace(parts[i])))
                lines.AddRange(StreetBeforeUnit(parts[i]) is { } street ? [parts[i], street] : [parts[i]]);
        }
        return lines.Count == 0 && parts.Count > 1 ? [string.Join(", ", parts)] : lines;
    }

    /// <summary>
    /// What to compare with a recorded address's lines: this address's own lines, and everything it begins with up to each
    /// comma, since a name or a description can hold commas of its own.
    /// </summary>
    public static IEnumerable<string> Leads(string? address)
    {
        var parts = Split(address).Parts;
        return Of(address).Concat(Enumerable.Range(2, Math.Max(0, parts.Count - 1)).Select(count => string.Join(", ", parts.Take(count).Select(p => p.Text))));
    }

    /// <summary>
    /// The text finds a place by itself: a street, a point, or a word that not every address could have (unlike "Trailer" or
    /// "behind the house").
    /// </summary>
    public static bool TellsAPlace(string text) => IsStreet(text) || GeoCoordinates.TryRead(text, out _, out _)
        || WordsOf(text).Any(word => word.Any(char.IsLetter) && !PlacingWords.Contains(word) && !CommonWords.Contains(word));

    /// <summary>
    /// The address may hold words somebody typed about the place, which can name a person: a part of it is not plainly a street,
    /// a unit, the city or what follows the city (<see cref="PlainStretches"/>).
    /// </summary>
    public static bool MayHoldTypedText(string? address) => PlainStretches(address).Count < Split(address).Parts.Count;

    /// <summary>
    /// Where the address is plainly a street, a unit, a point, its city or what follows the city: a word there that is also a
    /// word of a person's name is the street's or the city's. A city is known by its place, last and behind parts that are plain
    /// themselves; behind a description it can be more of the description.
    /// </summary>
    public static IReadOnlyList<(int Start, int End)> PlainStretches(string? address)
    {
        var (parts, end) = Split(address);
        var plain = new List<(int, int)>();
        for (var i = 0; i < parts.Count; i++)
            if (i >= end || Unit().IsMatch(parts[i].Text) || GeoCoordinates.TryRead(parts[i].Text, out _, out _) || IsPlainlyStreet(parts[i].Text)
                || (i > 0 && i == end - 1 && plain.Count == i && IsCityLike(parts[i].Text)))
                plain.Add((parts[i].Start, parts[i].End));
        return plain;
    }

    /// <summary>The text reads as a street: a house number before a name, two streets that cross, or a street type at its end.</summary>
    public static bool IsStreet(string text) =>
        StartsWithNumberOrCrosses(text) || NumberedRoad().IsMatch(text) || (EndsInStreetType(text) && !SaysHowItLies(text));

    // "2 miles south" is no house on a street called Miles; "12 House Rd" is one on House Rd.
    private static bool StartsWithNumberOrCrosses(string text) =>
        (HouseNumber().IsMatch(text) || text.Contains(" & ", StringComparison.Ordinal)) && (EndsInStreetType(text) || !SaysHowItLies(text));

    /// <summary>
    /// As <see cref="IsStreet"/>, and too short to say anything more: "2 trailers behind Rhea's on Larkspur Ln" is not. A unit on
    /// its end is no more than that ("12 Oak St #4").
    /// </summary>
    private static bool IsPlainlyStreet(string text)
    {
        var written = StreetBeforeUnit(text) ?? text;
        return NumberedRoad().IsMatch(written) || written.Split(" & ").All(street =>
        {
            var words = street.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (!HouseNumber().IsMatch(street))
                return EndsInStreetType(street) && words.Length <= 4 && !SaysHowItLies(street) && !NamesAnOwner(street);
            // "4521 N Martin Luther King Jr Blvd" is as long as a street gets.
            return EndsInStreetType(street)
                ? words.Length <= (SaysHowItLies(street) ? 4 : NamesAnOwner(street) ? 6 : 8)
                : !SaysHowItLies(street) && words.Count(word => AddressWords.DirectionForms(word).Count == 0) <= 3;
        });
    }

    /// <summary>The street of a house whose unit is written behind it with no comma ("12 Oak St" of "12 Oak St #4"); null when none is.</summary>
    private static string? StreetBeforeUnit(string text)
    {
        // "100 Space Dr" ends in its street type, not in the unit "DR".
        if (!HouseNumber().IsMatch(text) || EndsInStreetType(text))
            return null;
        for (var at = text.IndexOf(' '); at > 0; at = text.IndexOf(' ', at + 1))
            if (Unit().IsMatch(text[at..].TrimStart()) && HouseNumber().IsMatch(text[..at]))
                return text[..at].TrimEnd();
        return null;
    }

    private static bool IsCityLike(string text)
    {
        var city = WithoutZipCodeAndCountry(text);
        // "The Colony", "The Woodlands".
        if (city.StartsWith("The ", StringComparison.OrdinalIgnoreCase))
            city = city[4..];
        return !city.Any(char.IsDigit) && WordsOf(city).Count() <= 4 && !SaysHowItLies(city) && !NamesAnOwner(city);
    }

    private static bool SaysHowItLies(string text) => WordsOf(text).Any(PlacingWords.Contains);

    /// <summary>"Rhea's Place" is somebody's. So is a "Miller's Ln", which costs that street a name that is also a victim's.</summary>
    private static bool NamesAnOwner(string text) => WordsOf(text).Any(word => word.EndsWith("'s", StringComparison.OrdinalIgnoreCase));

    private static bool EndsInStreetType(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length > 1 && (AddressWords.StreetTypeForms(words[^1]).Count > 0
            || (AddressWords.DirectionForms(words[^1]).Count > 0 && AddressWords.StreetTypeForms(words[^2]).Count > 0));
    }

    private static IEnumerable<string> WordsOf(string text) =>
        text.Replace('\u2019', '\'').Split([' ', ',', '.', ';', '(', ')', '/'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// The text between the commas and where it stands, and how many of the parts come before the state, the ZIP code, the county
    /// or the country (at least one). The two numbers of a point, and a rural route and its box, are one part.
    /// </summary>
    private static (List<(int Start, int End, string Text)> Parts, int End) Split(string? address)
    {
        var parts = new List<(int Start, int End, string Text)>();
        address ??= string.Empty;
        for (var start = 0; start < address.Length;)
        {
            var comma = address.IndexOf(',', start);
            var stop = comma < 0 ? address.Length : comma;
            if (address[start..stop].Trim() is { Length: > 0 } text)
            {
                var at = address.IndexOf(text, start, StringComparison.Ordinal);
                parts.Add((at, at + text.Length, text));
            }
            start = stop + 1;
        }
        if (parts.Count > 1 && $"{parts[0].Text}, {parts[1].Text}" is var joined
            && (GeoCoordinates.TryRead(joined, out _, out _) || (RuralRoute().IsMatch(parts[0].Text) && Box().IsMatch(parts[1].Text))))
        {
            parts[0] = (parts[0].Start, parts[1].End, joined);
            parts.RemoveAt(1);
        }

        var end = parts.Count;
        while (end > 1 && IsRegion(parts[end - 1].Text))
            end--;
        return (parts, end);
    }

    /// <summary>A ZIP code, a state (with or without its ZIP code), a county or the country.</summary>
    private static bool IsRegion(string part)
    {
        var written = WithoutZipCodeAndCountry(part);
        var name = written.TrimEnd('.');
        return name.Length == 0 || UsStates.Normalize(name) is not null
            || UsStates.All.Any(state => string.Equals(state.Name, name, StringComparison.OrdinalIgnoreCase)
                // "Tex.", "Okla."
                || (name.Length > 2 && written.Length > name.Length && state.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase)))
            || name.EndsWith(" County", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>"TX" of "TX 78701 USA".</summary>
    private static string WithoutZipCodeAndCountry(string part) =>
        ZipCode().Replace(Country().Replace(part, string.Empty).TrimEnd(), string.Empty).Trim();

    /// <summary>Words that say how a place lies or what stands there: a street or a city hardly ever has one, a description does.</summary>
    private static readonly HashSet<string> PlacingWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "behind", "beside", "near", "by", "past", "before", "across", "between", "beyond", "opposite", "under", "over", "off", "from", "to",
        "at", "in", "inside", "outside", "on", "of", "the", "next", "rear", "side", "home", "house", "houses", "trailer", "trailers", "barn", "shed",
        "mile", "miles", "block", "blocks", "feet", "yards", "left", "right", "corner", "door", "doors", "down", "up",
    };

    /// <summary>With <see cref="PlacingWords"/>, words that tell no one place from another.</summary>
    private static readonly HashSet<string> CommonWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "and", "his", "her", "their", "apartment", "apartments", "residence", "dwelling", "mobile", "rv", "camper", "tent", "camp", "car", "vehicle",
        "garage", "building", "office", "store", "shop", "school", "church", "park", "lot", "unit", "room", "field", "lake", "river", "creek", "pond",
        "woods", "bridge", "alley", "driveway", "parking", "yard", "property", "land", "ranch", "farm", "city", "town", "county", "back", "front", "end",
        "north", "south", "east", "west", "northeast", "northwest", "southeast", "southwest", "n", "s", "e", "w", "ne", "nw", "se", "sw",
        "first", "second", "third", "last", "upstairs", "downstairs", "unknown",
    };

    /// <summary>"901 Larkspur Ln", "12-B Oak", but not a number alone, nor an ordinal ("2nd Floor").</summary>
    [GeneratedRegex(@"^\d+(-\d+|-?[A-Za-z])?\s+.*[A-Za-z]", RegexOptions.CultureInvariant)]
    private static partial Regex HouseNumber();

    /// <summary>
    /// "Hwy 21", "4521 County Road 12 N", "FM 1460", "N Avenue K", "PO Box 12", "RR 2, Box 45": a road, route or box known by its number
    /// or letter.
    /// </summary>
    [GeneratedRegex(@"^(\d+[A-Za-z]?\s+)?((old|us|u\.s\.|tx|state|county|farm to market|ranch to market|[nsew]{1,2})\.?\s+)*"
            + @"((highway|hwy|interstate|route|rte|rr|r\.r\.|rural route|hc|star route|road|rd|loop|spur|fm|rm|cr|sh|ih|i|us|tx|p\.?\s?o\.?\s+box)\.?\s*-?\d+[A-Za-z]?"
            + @"|(avenue|ave)\.?\s+([A-Za-z]|\d+))"
            + @"(\s+[nsew]{1,2})?(,?\s+box\s+\d+[A-Za-z]?)?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex NumberedRoad();

    [GeneratedRegex(@"^(rr|r\.r\.|rural route|hc|star route)\.?\s*\d+[A-Za-z]?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex RuralRoute();

    [GeneratedRegex(@"^box\s+\d+[A-Za-z]?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Box();

    [GeneratedRegex(@"\b\d{5}(-\d{4})?$", RegexOptions.CultureInvariant)]
    private static partial Regex ZipCode();

    [GeneratedRegex(@"\b(u\.?\s?s\.?(\s?a\.?)?|united states( of america)?)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Country();

    /// <summary>"Apt 4", "Lot 14", "Bldg 2 Unit B", "#12", "2nd Floor", "Rear": the same in every complex.</summary>
    [GeneratedRegex(@"^(\d+(st|nd|rd|th)\s+(floor|fl)|rear|basement|bsmt|upstairs|downstairs"
            + @"|(?>(#\s*([A-Za-z]{0,2}-?\d[\w-]{0,6}|[A-Za-z]{1,2}\b)|(apt|apartment|unit|ste|suite|lot|space|spc|room|rm|bldg|building|floor|fl|trlr|trailer)\b\.?\s*"
            + @"(#?\s*([A-Za-z]{0,2}-?\d[\w-]{0,6}|[A-Za-z]{1,2}))?\b)\s*)+)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Unit();
}
