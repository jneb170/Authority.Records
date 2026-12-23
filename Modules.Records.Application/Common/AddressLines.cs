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
    /// The lines of the address, each enough to find it: what it leads with, and any street behind that. Never the city, the
    /// state, the ZIP code or a unit, which many addresses share.
    /// </summary>
    public static IReadOnlyList<string> Of(string? address)
    {
        var parts = Parts(address);
        if (parts.Count == 0)
            return [];

        var leadsWithPlace = !IsStreet(parts[0]);
        var end = parts.Count;
        while (end > 1 && IsRegion(parts[end - 1]))
            end--;

        var lines = new List<string> { parts[0] };
        for (var i = 1; i < end; i++)
        {
            // Behind a place's name anything that is not the city is taken for the street, which can have neither number nor type.
            if (StartsWithNumberOrCrosses(parts[i]) || (leadsWithPlace && i < end - 1 && parts[i].Any(char.IsLetter) && !Unit().IsMatch(parts[i])))
                lines.Add(parts[i]);
        }
        return lines;
    }

    /// <summary>
    /// What to compare with a recorded address's lines: this address's own lines, and everything it begins with up to each
    /// comma, since a name or a description can hold commas of its own.
    /// </summary>
    public static IEnumerable<string> Leads(string? address)
    {
        var parts = Parts(address);
        return Of(address).Concat(Enumerable.Range(2, Math.Max(0, parts.Count - 1)).Select(count => string.Join(", ", parts.Take(count))));
    }

    /// <summary>
    /// The address may begin with words somebody typed about the place, which can name a person: anything not plainly a street,
    /// since a description can hold a number, an "&amp;" or a street of its own ("2 trailers behind Rhea's on Larkspur Ln").
    /// </summary>
    public static bool MayLeadWithTypedText(string? address)
    {
        if (Parts(address) is not { Count: > 0 } parts)
            return false;
        return !parts[0].Split(" & ").All(street =>
        {
            var words = street.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var numbered = HouseNumber().IsMatch(street);
            return EndsInStreetType(words) ? words.Length <= (numbered ? 6 : 4) : numbered && words.Length <= 3;
        });
    }

    /// <summary>The text reads as a street: a house number before a name, two streets that cross, or a street type at its end.</summary>
    public static bool IsStreet(string text) =>
        StartsWithNumberOrCrosses(text) || EndsInStreetType(text.Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static bool StartsWithNumberOrCrosses(string text) => HouseNumber().IsMatch(text) || text.Contains(" & ", StringComparison.Ordinal);

    private static bool EndsInStreetType(string[] words) => words.Length > 1
        && (AddressWords.StreetTypeForms(words[^1]).Count > 0
            || (AddressWords.DirectionForms(words[^1]).Count > 0 && AddressWords.StreetTypeForms(words[^2]).Count > 0));

    /// <summary>The text between the commas, with the two numbers of a point it leads with kept together.</summary>
    private static List<string> Parts(string? address)
    {
        var parts = (address ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (parts.Count > 1 && GeoCoordinates.TryRead($"{parts[0]}, {parts[1]}", out _, out _))
        {
            parts[0] = $"{parts[0]}, {parts[1]}";
            parts.RemoveAt(1);
        }
        return parts;
    }

    /// <summary>A ZIP code, a state (with or without its ZIP code), a county or the country.</summary>
    private static bool IsRegion(string part)
    {
        var name = ZipCode().Replace(part, string.Empty).Trim();
        return name.Length == 0 || UsStates.Normalize(name) is not null
            || UsStates.All.Any(state => string.Equals(state.Name, name, StringComparison.OrdinalIgnoreCase))
            || name.EndsWith(" County", StringComparison.OrdinalIgnoreCase)
            || name.ToUpperInvariant() is "USA" or "US" or "UNITED STATES";
    }

    /// <summary>"901 Larkspur Ln", "12-B Oak", but not a number alone, nor an ordinal ("2nd Floor").</summary>
    [GeneratedRegex(@"^\d+(-\d+|-?[A-Za-z])?\s+.*[A-Za-z]", RegexOptions.CultureInvariant)]
    private static partial Regex HouseNumber();

    [GeneratedRegex(@"\b\d{5}(-\d{4})?$", RegexOptions.CultureInvariant)]
    private static partial Regex ZipCode();

    /// <summary>"Apt 4", "Lot 14", "#12": the same in every complex.</summary>
    [GeneratedRegex(@"^(#|(apt|apartment|unit|ste|suite|lot|space|spc|room|rm|bldg|building|floor|fl|trlr)\b)\.?\s*\S{0,8}$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Unit();
}
