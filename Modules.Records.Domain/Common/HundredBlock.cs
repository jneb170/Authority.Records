using System.Globalization;

namespace Modules.Records.Domain.Common;

/// <summary>
/// Hundred-block masking of a location (roadmap 1.21, D42): "1200 block of N Main St". The leading whole number of the
/// street number is rounded down to a hundred (under 100 is the "0 block"), followed by the street's directions, name
/// and type as the picklists label them. A location with no number gives the street alone, and one with no street gives
/// nothing (only its area is ever shown). The apartment or suite, the common place name and the coordinates are never
/// part of it. Computed on the server when the facts are built, so it is the same every time.
/// <para>
/// A street number typed into the street name ("1234 Main", "#1234 Main", with no street number) is read as the number, so
/// such a location still prints as its block and never as its address (spec Review, PR 3, item 12); typed in both, the
/// name's copy is dropped. An ordinal street name ("5th", "21st") is a name, not a number. A street name that starts with
/// a number it cannot read ("1234½ Main", "1234, Main", "1234-B Main") fails closed: no street is given, so only the area
/// is shown. An apartment, suite or other unit typed after the street's name ("Main St #400", "Main St Apt 4B") is dropped.
/// </para>
/// <para>
/// A place known by its name, its description or its coordinates (roadmap 1.12) has no street, so it masks to nothing: this class is
/// given the street parts only, and nothing else about a location may be added to it.
/// </para>
/// </summary>
public static class HundredBlock
{
    /// <summary>The longest masked value stored.</summary>
    public const int MaxLength = 200;

    /// <param name="streetNumber">As typed: "1234", "1234-1240", "12A". Only its leading digits count.</param>
    /// <param name="preDirection">The label of the pre-direction, or null.</param>
    /// <param name="streetName">The street's name.</param>
    /// <param name="streetType">The label of the street type, or null.</param>
    /// <param name="postDirection">The label of the post-direction, or null.</param>
    /// <returns>The masked location, or null when there is no street.</returns>
    public static string? Mask(string? streetNumber, string? preDirection, string? streetName, string? streetType, string? postDirection)
    {
        if (Street(preDirection, streetName, streetType, postDirection) is not { } street)
            return null;
        if (BlockOf(streetNumber) is null && street.Number is not null)
            streetNumber = street.Number;

        return Cut(BlockOf(streetNumber) is { } block
            ? $"{block.ToString(CultureInfo.InvariantCulture)} block of {street.Text}"
            : street.Text);
    }

    /// <summary>
    /// An intersection's masked location: its two streets, "15th St &amp; K Ave" (roadmap 1.12, D24). A corner is no one's address,
    /// so nothing is rounded; a house number typed into either name is dropped, and a name that cannot be read gives nothing at all.
    /// </summary>
    public static string? MaskIntersection(
        (string? PreDirection, string? Name, string? Type, string? PostDirection) street,
        (string? PreDirection, string? Name, string? Type, string? PostDirection) crossStreet) =>
        Street(street.PreDirection, street.Name, street.Type, street.PostDirection) is { } first
        && Street(crossStreet.PreDirection, crossStreet.Name, crossStreet.Type, crossStreet.PostDirection) is { } second
            ? Cut($"{first.Text} & {second.Text}")
            : null;

    private static string Cut(string masked) => masked.Length <= MaxLength ? masked : masked[..MaxLength];

    /// <summary>
    /// A street as its parts write it, with no unit and no house number, and the house number that was typed into its name; null
    /// when there is no street, or its name cannot be read safely.
    /// </summary>
    private static (string Text, string? Number)? Street(string? preDirection, string? streetName, string? streetType, string? postDirection)
    {
        var name = LeadingNumber(streetName);
        if (!name.Readable)
            return null;

        var text = string.Join(' ', new[] { preDirection, WithoutUnit(name.Number is null ? streetName : name.Remainder), streetType, postDirection }
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p!.Trim()));
        return text.Length == 0 ? null : (text, name.Number);
    }

    /// <summary>
    /// What a street name starts with. A house number ("1234 Main", "1234-1240 Main", "12A Main", "#1234 Main") gives the number
    /// and the rest. A first word that starts with a digit or "#" and is neither a house number nor an ordinal ("5th St",
    /// "21st") is not readable. Anything else, an ordinal or a name alone included, is no number (a null number, readable).
    /// </summary>
    private static (bool Readable, string? Number, string Remainder) LeadingNumber(string? streetName)
    {
        var text = streetName?.Trim() ?? string.Empty;
        if (text.Length == 0 || !(char.IsAsciiDigit(text[0]) || text[0] == '#'))
            return (true, null, text);
        var space = text.IndexOfAny([' ', '\t']);
        var first = space < 0 ? text : text[..space];
        var rest = space < 0 ? string.Empty : text[space..].Trim();
        if (IsOrdinal(first))
            return (true, null, text);
        var number = first.StartsWith('#') ? first[1..] : first;
        return IsHouseNumber(number) && rest.Length > 0 ? (true, number, rest) : (false, null, text);
    }

    /// <summary>The unit designators an address puts after the street (USPS Publication 28, the ones no street name uses).</summary>
    private static readonly HashSet<string> UnitDesignators = new(StringComparer.OrdinalIgnoreCase)
    {
        "APT", "APARTMENT", "UNIT", "STE", "SUITE", "BLDG", "BUILDING", "RM", "ROOM", "FL", "FLOOR", "SPC", "SPACE", "TRLR", "LOT",
        "DEPT", "OFC", "PH",
    };

    /// <summary>
    /// The street name without a unit typed after it: everything from a word with "#" ("#400", "St#400"), or from a unit
    /// designator followed by more ("Apt 4B"), is dropped. The first word is never a unit: it names the street.
    /// </summary>
    private static string? WithoutUnit(string? streetName)
    {
        if (string.IsNullOrWhiteSpace(streetName))
            return streetName;
        var words = streetName.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        for (var i = 1; i < words.Length; i++)
        {
            var hash = words[i].IndexOf('#');
            if (hash >= 0)
                return string.Join(' ', words[..i].Append(words[i][..hash]).Where(w => w.Length > 0));
            if (i < words.Length - 1 && UnitDesignators.Contains(words[i].TrimEnd('.', ',')))
                return string.Join(' ', words[..i]);
        }
        var first = words[0].IndexOf('#');
        return first > 0 ? words[0][..first] : string.Join(' ', words);
    }

    /// <summary>Digits, an optional range ("-1240") and at most one letter ("12A"): a house number.</summary>
    private static bool IsHouseNumber(string word)
    {
        var i = 0;
        while (i < word.Length && char.IsAsciiDigit(word[i])) i++;
        if (i == 0)
            return false;
        if (i < word.Length && word[i] == '-')
        {
            var j = i + 1;
            while (j < word.Length && char.IsAsciiDigit(word[j])) j++;
            if (j == i + 1)
                return false;
            i = j;
        }
        if (i < word.Length && char.IsAsciiLetter(word[i]))
            i++;
        return i == word.Length;
    }

    /// <summary>"5th", "21st", "2nd", "3rd", "100th": a street's name.</summary>
    private static bool IsOrdinal(string word)
    {
        var i = 0;
        while (i < word.Length && char.IsAsciiDigit(word[i])) i++;
        return i > 0 && word.Length - i == 2
               && (word[i..].Equals("st", StringComparison.OrdinalIgnoreCase) || word[i..].Equals("nd", StringComparison.OrdinalIgnoreCase)
                   || word[i..].Equals("rd", StringComparison.OrdinalIgnoreCase) || word[i..].Equals("th", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The street number's leading whole number rounded down to a hundred, or null when it starts with none.</summary>
    public static long? BlockOf(string? streetNumber)
    {
        var text = streetNumber?.Trim() ?? string.Empty;
        var digits = 0;
        while (digits < text.Length && char.IsAsciiDigit(text[digits]))
            digits++;
        if (digits == 0)
            return null;
        // A number too long to be a street number is cut to its leading 15 digits, which still rounds down safely.
        var number = long.Parse(text.AsSpan(0, Math.Min(digits, 15)), NumberStyles.None, CultureInfo.InvariantCulture);
        return number / 100 * 100;
    }
}
