using System.Text.RegularExpressions;
using Modules.Records.Application.Locations;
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
        || (!Looks.Contains(text) && WordsOf(text).Any(word => word.Any(char.IsLetter) && !PlacingWords.Contains(word) && !CommonWords.Contains(word)));

    /// <summary>
    /// The address may hold words somebody typed about the place, which can name a person: a part of it is not plainly a street,
    /// a unit, the city or what follows the city (<see cref="PlainStretches"/>).
    /// </summary>
    public static bool MayHoldTypedText(string? address) => Parts(address).Any(p => p.IsTyped);

    /// <summary>
    /// The address may hold a name of the place: typed text (<see cref="MayHoldTypedText"/>), or a street or a city that need not be the
    /// address's own, since a place can be named as either is ("Rhea Place, 12 Oak St", "12 Oak St, Rhea Farm").
    /// </summary>
    /// <param name="city">The city recorded for the place; without it any part taken for one may be a name.</param>
    public static bool MayHoldAPlaceName(string? address, string? city)
    {
        var parts = Parts(address);
        return parts.Any(p => p.IsTyped || (p.IsCity && !IsCityOf(address![p.Start..p.End], city)))
            || parts.Where(p => p.IsStreet).ToList() is { Count: > 1 } or [{ HasHouseNumber: false }];
    }

    /// <summary>What stands between two commas or line breaks.</summary>
    /// <param name="IsTyped">Not plainly a street, a unit, a point, the city or what follows it (<see cref="PlainStretches"/>).</param>
    /// <param name="IsStreet">Reads as a street and nothing more. So does a home called "Rhea Place" or a city called "High Point".</param>
    /// <param name="HasHouseNumber">It begins with a house's number.</param>
    /// <param name="IsCity">Taken for the city by where it stands alone. So is a home called "Rhea Farm" behind its street.</param>
    public sealed record Part(int Start, int End, bool IsTyped, bool IsStreet, bool HasHouseNumber, bool IsCity);

    /// <summary>The parts of the address in order.</summary>
    public static IReadOnlyList<Part> Parts(string? address)
    {
        var (parts, end) = Split(address);
        return parts.Select((part, i) =>
        {
            // "TX 78701" is no Texas highway behind a city.
            var isStreet = i < end && IsPlainlyStreet(part.Text);
            var isPlain = isStreet || i >= end || Unit().IsMatch(part.Text) || GeoCoordinates.TryRead(part.Text, out _, out _);
            // On a line of its own, with neither state nor ZIP code, it can as well be whose home it is.
            var isCity = !isPlain && i > 0 && i == end - 1 && IsCityLike(part.Text)
                && (end < parts.Count || EndsInZipCode(part.Text)
                    || (!HasAnd(part.Text) && address!.AsSpan(parts[i - 1].End, part.Start - parts[i - 1].End).Contains(',') && parts.Take(i).All(p => Unit().IsMatch(p.Text) || IsPlainlyStreet(p.Text) || !(SaysHowItLies(p.Text) || NamesAnOwner(p.Text)))));
            return new Part(part.Start, part.End, IsTyped: !isPlain && !isCity, isStreet, HouseNumber().IsMatch(part.Text), isCity);
        }).ToList();
    }

    /// <summary>A part of the address is a street or a point, so it says where the place is and not only in which city.</summary>
    public static bool HasStreetOrPoint(string address) =>
        Parts(address).Any(p => p.IsStreet || GeoCoordinates.TryRead(address[p.Start..p.End], out _, out _));

    /// <summary>Where what follows <paramref name="part"/> begins, behind the comma or line break.</summary>
    public static int NextStart(string address, Part part) =>
        address.AsSpan(part.End).IndexOfAny(Separators) is >= 0 and var at ? part.End + at + 1 : address.Length;

    /// <summary>
    /// What can be a street with its house number in an address: each part that is plainly one, and in a part that says more, each number with the words behind it, a
    /// word longer each time ("4512 Harborview", "4512 Harborview Ln" of "c/o Rhea 4512 Harborview Ln"). "Rhea 4512 Harborview Ln" reads as a street of that name.
    /// </summary>
    public static IEnumerable<string> StreetsWithNumber(string address)
    {
        foreach (var part in Parts(address))
        {
            var text = address[part.Start..part.End];
            if (part is { IsStreet: true, HasHouseNumber: true })
                yield return text;
            else if (part.IsTyped || part.IsStreet)
                foreach (Match number in NumberBeforeWords().Matches(text))
                {
                    var words = text[number.Index..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    // As long as a street gets (IsPlainlyOneStreet).
                    for (var count = 2; count <= Math.Min(words.Length, 8); count++)
                        yield return string.Join(' ', words.Take(count));
                }
        }
    }

    /// <summary>
    /// The numbers and names of the address's streets, which tell one street from another: without the units, the directions, the street types and the words for a class of
    /// road ("FM", "County Road"), which many share. A street that is called by such a word keeps it ("12 Bend Dr", "12 North St"), and is told with its
    /// direction as well, since it can be written without its type ("N Loop" and "N Loop Rd", "IH35E" and "IH 35 E").
    /// </summary>
    public static IEnumerable<string> StreetNames(string? address) => Parts(address).Where(p => p.IsStreet)
        .Select(p => address![p.Start..p.End]).Select(street => StreetBeforeUnit(street) ?? street)
        .SelectMany(street => Crossing().Split(street)).SelectMany(NamesOf);

    private static IEnumerable<string> NamesOf(string street)
    {
        var words = LocationMatchKeyBuilder.Words(street);
        var number = HouseNumber().IsMatch(street) ? 1 : 0;
        if (NumberedRoad().IsMatch(street))
        {
            // Its number, also of "FM1460", or its letter ("Avenue K"), which stands behind the type.
            var road = words.Where((word, i) => word.Any(char.IsAsciiDigit) || (word.Length == 1 && i > 0 && words[i - 1] is "AVE" or "AV" or "AVENUE"))
                .Select(FromItsNumber).ToList();
            // And "35E" of "IH 35 E", as "IH35E" has it, whatever stands behind it ("IH 35 E Service Rd").
            for (var i = number + 1; i < words.Count; i++)
                if (words[i - 1].Any(char.IsAsciiDigit) && AddressWords.DirectionForms(words[i]) is [var direction, ..])
                    road.Add(FromItsNumber(words[i - 1]) + direction);
            return road;

            static string FromItsNumber(string word) => word[Math.Max(0, word.AsSpan().IndexOfAnyInRange('0', '9'))..];
        }
        var all = words.Skip(number).ToList();
        var undirected = all.Where(word => AddressWords.DirectionForms(word).Count == 0).ToList();
        var name = undirected.Where(word => !IsStreetType(word)).ToList();
        if (name.Count == 0 && all.Count > 0)
        {
            // "N Bend Dr" is Bend, and N Bend; "North St" and "N Loop" have a direction for a name, which says nothing without the type.
            if (undirected.Count > 1)
            {
                name = undirected[..^1];
                all.RemoveAt(all.LastIndexOf(undirected[^1]));
            }
            if (all.Count > name.Count)
                name.Add(string.Join(' ', all.Select(word => AddressWords.DirectionForms(word).Concat(AddressWords.StreetTypeForms(word)).FirstOrDefault(word))));
        }
        return words.Take(number).Concat(name);
    }

    /// <summary>
    /// The words of a text that can tell one place from another; all of them but its directions where none can ("Trailer", "N Church"). Where only a number or a street
    /// type can, a street is called by a common word, which says more ("12 N Church St").
    /// </summary>
    public static IReadOnlyList<string> TellingWords(string text)
    {
        var words = LocationMatchKeyBuilder.Words(text);
        var telling = words.Where(word => !PlacingWords.Contains(word) && !CommonWords.Contains(word)).ToList();
        if (telling.Exists(word => !char.IsAsciiDigit(word[0]) && !IsStreetType(word)))
            return telling;
        var named = words.Where(word => (telling.Count == 0 || !PlacingWords.Contains(word)) && AddressWords.DirectionForms(word).Count == 0).ToList();
        return named.Count > 0 ? named : words;
    }

    /// <summary>The part of an address is this city, with or without the state and the ZIP code behind it ("Plano", "Plano TX 75074").</summary>
    public static bool IsCityOf(string part, string? city)
    {
        var (written, name) = (LocationMatchKeyBuilder.Words(WithoutZipCodeAndCountry(part)), LocationMatchKeyBuilder.Words(city));
        return name.Count > 0 && written.Take(name.Count).SequenceEqual(name)
            && (written.Count == name.Count || IsRegion(string.Join(' ', written.Skip(name.Count))));
    }

    /// <summary>
    /// Where the address is plainly a street, a unit, a point, its city or what follows the city: a word there that is also a
    /// word of a person's name is the street's or the city's. A city is known by its place: last, and before a state or a ZIP code or
    /// behind parts none of which describes ("behind the barn", "Rhea's shop"), since behind one that does it can be more of the
    /// description. A street this does not know costs its own words, and its city only where that is told by neither.
    /// </summary>
    public static IReadOnlyList<(int Start, int End)> PlainStretches(string? address) =>
        Parts(address).Where(p => !p.IsTyped).Select(p => (p.Start, p.End)).ToList();

    /// <summary>What <see cref="Locations.LocationAddressFormatter.StreetAndCity"/> gives.</summary>
    public static (string Street, string City) StreetAndCity(string? address)
    {
        var (parts, end) = Split(address);
        var city = end > 1 && IsCity(parts[end - 1].Text) ? end - 1 : end;
        string Line(IEnumerable<(int Start, int End, string Text)> of) => string.Join(", ", of.Select(p => p.Text));
        return (Line(parts.Take(city)), Line(parts.Skip(city)));

        // "Copperas Cove" and "High Point" end as streets do: they are cities before a state or a ZIP code, or behind a street.
        bool IsCity(string text) => !Unit().IsMatch(text)
            && (!IsStreet(text)
                || (!StartsWithNumberOrCrosses(text) && CityEndings.Contains(text[(text.LastIndexOf(' ') + 1)..])
                    && (end < parts.Count || parts.Take(end - 1).Any(p => IsStreet(p.Text)))));
    }

    /// <summary>The text reads as a street: a house number before a name, two streets that cross, or a street type at its end.</summary>
    public static bool IsStreet(string text) =>
        StartsWithNumberOrCrosses(text) || NumberedRoad().IsMatch(text) || (EndsInStreetType(text) && !SaysHowItLies(text));

    // "2 miles south" is no house on a street called Miles; "12 House Rd" is one on House Rd.
    private static bool StartsWithNumberOrCrosses(string text) =>
        (HouseNumber().IsMatch(text) || text.Contains(" & ", StringComparison.Ordinal)) && (EndsInStreetType(text) || !SaysHowItLies(text));

    /// <summary>
    /// As <see cref="IsStreet"/>, and saying nothing more: "2 trailers behind Rhea's on Larkspur Ln" is not. A unit on its end is no
    /// more than that ("12 Oak St #4"). Where two streets cross, one that is plain vouches for the other's bare name ("15th &amp; K"), but
    /// not beside a house number, where the other is as likely a person ("901 Larkspur Ln and Rhea").
    /// </summary>
    private static bool IsPlainlyStreet(string text)
    {
        var streets = Crossing().Split(StreetBeforeUnit(text) ?? text);
        return streets.All(IsPlainlyOneStreet)
            || (streets.Length == 2 && streets.Any(IsPlainlyOneStreet)
                && streets.All(street => !HouseNumber().IsMatch(street) && (IsPlainlyOneStreet(street) || IsBareName(street))));
    }

    private static bool IsPlainlyOneStreet(string street)
    {
        if (NumberedRoad().IsMatch(street) || OrdinalStreet().IsMatch(street))
            return true;
        if (!StreetText().IsMatch(street))
            return false;
        var words = street.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!HouseNumber().IsMatch(street))
            return EndsInStreetType(street) && words.Length <= 4 && !SaysHowItLies(street) && !NamesAnOwner(street);
        // "4521 N Martin Luther King Jr Blvd" is as long as a street gets.
        if (EndsInStreetType(street))
            return words.Length <= (SaysHowItLies(street) ? 4 : NamesAnOwner(street) ? 6 : 8);
        // With no street type at its end: "4521 N Cedar Springs", and a word longer, as "4521 Dr Martin Luther King Jr" is, when none in
        // it could begin something more ("4521 Larkspur Unit Rhea", "4521 Larkspur Ln Rhea").
        var named = words.Where(word => AddressWords.DirectionForms(word).Count == 0)
            .Where((word, i) => !NameParticles.Contains(AddressWords.Clean(word)) || (i > 1 && IsStreetType(word))).ToList();
        return !SaysHowItLies(street) && (named.Count <= 3 || (named.Count == 4 && !NamesAnOwner(street)
            && !named.Skip(1).Any(word => CommonWords.Contains(word) || Unit().IsMatch(word)) && !named.Skip(2).Any(IsStreetType)));
    }

    /// <summary>A name of one or two words that could be a street's: "K", "Cedar Springs", but not "Sons Garage".</summary>
    private static bool IsBareName(string text) =>
        WordsOf(text).ToList() is { Count: 1 or 2 } words && !NamesAnOwner(text) && !words.Any(word => PlacingWords.Contains(word) || CommonWords.Contains(word));

    /// <summary>
    /// The street of a house whose unit is written behind it with no comma ("12 Oak St" of "12 Oak St #4" or "12 Oak St 4", "Hwy 6 S" of
    /// "Hwy 6 S Apt B"); null when none is.
    /// </summary>
    internal static string? StreetBeforeUnit(string text)
    {
        // "100 Space Dr" ends in its street type, not in the unit "DR", and "4521 Avenue K" in its street's letter.
        if (EndsInStreetType(text) || NumberedRoad().IsMatch(text))
            return null;
        for (var at = text.IndexOf(' '); at > 0; at = text.IndexOf(' ', at + 1))
        {
            var (street, rest) = (text[..at].TrimEnd(), text[at..].TrimStart());
            if (HouseNumber().IsMatch(street)
                    ? Unit().IsMatch(rest) || (EndsInStreetType(street) && UnitNumber().IsMatch(rest))
                    : NumberedRoad().IsMatch(street) && Unit().IsMatch(rest))
                return street;
        }
        return null;
    }

    // "Cut and Shoot, TX" is a city; with no state behind it, "Rhea and Ada" are people.
    private static bool HasAnd(string text) => WordsOf(text).Contains("and", StringComparer.OrdinalIgnoreCase);

    private static bool IsCityLike(string text)
    {
        var city = WithoutZipCodeAndCountry(text);
        // "The Colony", "The Woodlands".
        if (city.StartsWith("The ", StringComparison.OrdinalIgnoreCase))
            city = city[4..];
        var words = WordsOf(city).ToList();
        // "Rhea M. Littlewren" is no city, where "S. Houston" is; nor is "Littlewren shop", where "Cedar Park" and "College Station" are.
        return CityText().IsMatch(city) && words.Count is > 0 and <= 4
            && !words.Where((word, i) => word.Length == 1 && (i > 0 || AddressWords.DirectionForms(word).Count == 0)).Any()
            && !Buildings.Contains(words[^1]) && !SaysHowItLies(city) && !NamesAnOwner(city);
    }

    private static bool SaysHowItLies(string text) => WordsOf(text).Any(PlacingWords.Contains) || CareOf().IsMatch(text);

    /// <summary>
    /// "Rhea's Place" is somebody's. So is a "Miller's Ln", which costs that street a name that is also a victim's. "St. Mary's St" is not.
    /// </summary>
    private static bool NamesAnOwner(string text)
    {
        var words = WordsOf(text).ToList();
        return words.Where((word, i) => word.EndsWith("'s", StringComparison.OrdinalIgnoreCase)
            && !(i > 0 && (words[i - 1].Equals("St", StringComparison.OrdinalIgnoreCase) || words[i - 1].Equals("Saint", StringComparison.OrdinalIgnoreCase)))).Any();
    }

    private static bool IsStreetType(string word) =>
        AddressWords.StreetTypeForms(word).Count > 0 || TollRoadTypes.Contains(AddressWords.Clean(word));

    private static bool EndsInStreetType(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length > 1 && (IsStreetType(words[^1]) || (AddressWords.DirectionForms(words[^1]).Count > 0 && IsStreetType(words[^2])));
    }

    private static IEnumerable<string> WordsOf(string text) =>
        text.Replace('\u2019', '\'').Split([' ', ',', '.', ';', ':', '(', ')', '/'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// The text between the commas and line breaks and where it stands, and how many of the parts come before the state, the ZIP code, the county
    /// or the country (at least one). The two numbers of a point, and a rural route and its box, are one part.
    /// </summary>
    private static (List<(int Start, int End, string Text)> Parts, int End) Split(string? address)
    {
        var parts = new List<(int Start, int End, string Text)>();
        address ??= string.Empty;
        for (var start = 0; start < address.Length;)
        {
            var separator = address.AsSpan(start).IndexOfAny(Separators);
            var stop = separator < 0 ? address.Length : start + separator;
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

    /// <summary>An address can be typed on two lines, as it is on an envelope.</summary>
    private const string Separators = ",\r\n";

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

    private static bool EndsInZipCode(string part) => ZipCode().IsMatch(Country().Replace(part, string.Empty).TrimEnd());

    /// <summary>"TX" of "TX 78701 USA".</summary>
    private static string WithoutZipCodeAndCountry(string part) =>
        ZipCode().Replace(Country().Replace(part, string.Empty).TrimEnd(), string.Empty).Trim();

    /// <summary>Words that say how a place lies, what stands there or whom to ask: a street or a city hardly ever has one, a description does.</summary>
    private static readonly HashSet<string> PlacingWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "behind", "beside", "near", "by", "past", "before", "across", "between", "beyond", "opposite", "under", "over", "off", "from", "to",
        "at", "in", "inside", "outside", "on", "of", "the", "next", "rear", "side", "home", "house", "houses", "trailer", "trailers", "barn", "shed",
        "mile", "miles", "block", "blocks", "feet", "yards", "left", "right", "corner", "door", "doors", "down", "up",
        "ask", "for", "care", "attn", "with",
    };

    /// <summary>With <see cref="PlacingWords"/>, words that tell no one place from another.</summary>
    private static readonly HashSet<string> CommonWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "and", "his", "her", "their", "apartment", "apartments", "residence", "dwelling", "mobile", "rv", "camper", "tent", "camp", "car", "vehicle",
        "garage", "building", "office", "store", "shop", "school", "church", "park", "lot", "unit", "room", "field", "lake", "river", "creek", "pond",
        "woods", "bridge", "alley", "driveway", "parking", "yard", "property", "land", "ranch", "farm", "city", "town", "county", "back", "front", "end",
        "north", "south", "east", "west", "northeast", "northwest", "southeast", "southwest", "n", "s", "e", "w", "ne", "nw", "se", "sw",
        "first", "second", "third", "last", "upstairs", "downstairs", "unknown", "acre", "acres", "tract", "homestead", "cabin", "shack", "pasture",
    };

    /// <summary>The street types that a city's name ends in too: "Copperas Cove", "Sandy Point", "Temple Terrace".</summary>
    private static readonly HashSet<string> CityEndings = new(StringComparer.OrdinalIgnoreCase)
    {
        "cove", "point", "bend", "place", "crossing", "square", "terrace", "way",
    };

    /// <summary>What no city is called at its end, though somebody's place is.</summary>
    private static readonly HashSet<string> Buildings = new(StringComparer.OrdinalIgnoreCase)
    {
        "shop", "store", "garage", "office", "building", "apartment", "apartments", "residence", "dwelling", "homestead", "cabin", "shack", "driveway",
    };

    /// <summary>
    /// What a street's name holds beside the name itself: "Dr Martin Luther King Jr", "Avenida de las Americas". "Dr" and "St" are a street
    /// type behind the name.
    /// </summary>
    private static readonly HashSet<string> NameParticles = new(StringComparer.OrdinalIgnoreCase)
    {
        "dr", "rev", "st", "saint", "jr", "sr", "ii", "iii", "de", "del", "la", "las", "los", "el",
    };

    /// <summary>What a home can look like. Alone between two commas it tells no place: "blue" would be looked for in every text about the person.</summary>
    private static readonly HashSet<string> Looks = new(StringComparer.OrdinalIgnoreCase)
    {
        "white", "black", "gray", "grey", "silver", "brown", "tan", "beige", "cream", "red", "orange", "yellow", "green", "blue", "purple", "pink",
        "brick", "wood", "wooden", "metal", "stone", "single-wide", "singlewide", "double-wide", "doublewide", "single wide", "double wide",
    };

    /// <summary>Street types that no agency's picklist item stands for (<see cref="AddressWords"/>).</summary>
    private static readonly HashSet<string> TollRoadTypes = new(StringComparer.OrdinalIgnoreCase) { "tollway", "turnpike", "tpke", "bypass" };

    /// <summary>"901 Larkspur Ln", "12-B Oak", but not a number alone, nor an ordinal ("2nd Floor").</summary>
    [GeneratedRegex(@"^\d+(-\d+|-?[A-Za-z])?\s+.*[A-Za-z]", RegexOptions.CultureInvariant)]
    private static partial Regex HouseNumber();

    /// <summary>A number with something behind it, wherever it stands in a text.</summary>
    [GeneratedRegex(@"(?<![\p{L}\p{N}-])\d{1,9}(-\d+|-?[A-Za-z])?\s+(?=\S*[\p{L}\p{N}])", RegexOptions.CultureInvariant)]
    private static partial Regex NumberBeforeWords();

    /// <summary>
    /// "Hwy 21", "4521 County Road 12 N", "FM 1460", "Ranch Road 620 North", "I-35 Frontage Rd", "N Avenue K", "PO Box 12", "RR 2, Box 45": a
    /// road, route or box known by its number or letter.
    /// </summary>
    [GeneratedRegex(@"^(\d+[A-Za-z]?\s+)?((old|us|u\.s\.|tx|state|county|private|park|farm|ranch|business|bus|(farm|ranch)[\s-]to[\s-]market"
            + @"|[nsew]{1,2}|(north|south)(east|west)?|east|west)\.?\s+)*"
            + @"((highway|hwy|interstate|route|rte|rr|r\.r\.|rural route|hc|star route|road|rd|loop|spur|(farm|ranch)[\s-]to[\s-]market|fm|rm|cr|pr|sh|ih|i|us|tx"
            + @"|p\.?\s?o\.?\s+box)\.?\s*-?\d+[A-Za-z]?|(avenue|ave)\.?\s+([A-Za-z]|\d+))"
            + @"(\s+([nsew]{1,2}|(north|south)(east|west)?|east|west))?(\s+(bypass|business|bus|(frontage|service|access)(\s+(road|rd))?))?\.?"
            + @"(,?\s+box\s+\d+[A-Za-z]?)?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex NumberedRoad();

    /// <summary>"15th", "4521 E 15th": a street known by its number, with no type.</summary>
    [GeneratedRegex(@"^(\d+[A-Za-z]?\s+)?([nsew]{1,2}\.?\s+)?\d+(st|nd|rd|th)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex OrdinalStreet();

    /// <summary>What a street is written with; not a bracket, a colon or a quotation mark, which set something beside it ("(Rhea)").</summary>
    [GeneratedRegex(@"^(?:[\p{L}\p{N} .'\u2019#-]|(?<=\d)/(?=\d))*$", RegexOptions.CultureInvariant)]
    private static partial Regex StreetText();

    [GeneratedRegex(@"^[\p{L} .'\u2019-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex CityText();

    /// <summary>"c/o Rhea", "(C/O: Rhea)", "% Rhea", "lives w/ Rhea".</summary>
    [GeneratedRegex(@"(?<![\p{L}\p{N}])(c/o\b|w/|%)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex CareOf();

    /// <summary>What stands between two streets that cross.</summary>
    [GeneratedRegex(@"\s+(?:&|and|@|/)\s+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Crossing();

    [GeneratedRegex(@"^(rr|r\.r\.|rural route|hc|star route)\.?\s*\d+[A-Za-z]?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex RuralRoute();

    [GeneratedRegex(@"^box\s+\d+[A-Za-z]?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Box();

    [GeneratedRegex(@"\b\d{5}(-\d{4})?$", RegexOptions.CultureInvariant)]
    private static partial Regex ZipCode();

    [GeneratedRegex(@"\b(u\.?\s?s\.?(\s?a\.?)?|united states( of america)?)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Country();

    /// <summary>"Apt 4", "Lot 14", "Bldg 2 Unit B", "#12", "No. 4", "2nd Floor", "Rear", "Apt 4 Rear": the same in every complex.</summary>
    [GeneratedRegex(@"^(-\s*)?(?>(\d+(st|nd|rd|th)\s+(floor|fl)\b|(rear|basement|bsmt|upstairs|downstairs)\b|no\b\.?\s*\d[\w-]{0,6}"
            + @"|#\s*([A-Za-z]{0,2}-?\d[\w-]{0,6}|[A-Za-z]{1,2}\b)|(apt|apartment|unit|ste|suite|lot|space|spc|room|rm|bldg|building|floor|fl|trlr|trailer)\b\.?\s*"
            + @"(#?\s*([A-Za-z]{0,2}-?\d[\w-]{0,6}|[A-Za-z]{1,2}))?\b)\s*)+$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Unit();

    /// <summary>"4", "12B" or "C" behind a street's type, where nobody wrote what it numbers. Never as long as a ZIP code.</summary>
    [GeneratedRegex(@"^(\d{1,4}[A-Za-z]?|[A-Za-z])$", RegexOptions.CultureInvariant)]
    private static partial Regex UnitNumber();
}
