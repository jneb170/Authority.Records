using System.Globalization;

namespace Modules.Records.Domain.Common;

/// <summary>
/// Hundred-block masking of a location (roadmap 1.21, D42): "1200 block of N Main St". The leading whole number of the
/// street number is rounded down to a hundred (under 100 is the "0 block"), followed by the street's directions, name
/// and type as the picklists label them. A location with no number gives the street alone, and one with no street gives
/// nothing (only its area is ever shown). The apartment or suite, the common place name and the coordinates are never
/// part of it. Computed on the server when the facts are built, so it is the same every time.
/// <para>
/// A street number typed into the street name ("1234 Main", with no street number) is read as the number, so such a
/// location still prints as its block and never as its address (spec Review, PR 3, item 12). An ordinal street name
/// ("5th", "21st") is a name, not a number.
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
        if (BlockOf(streetNumber) is null && NumberTypedInName(streetName) is { } typed)
            (streetNumber, streetName) = typed;

        var street = string.Join(' ', new[] { preDirection, streetName, streetType, postDirection }
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p!.Trim()));
        if (street.Length == 0)
            return null;

        var masked = BlockOf(streetNumber) is { } block
            ? $"{block.ToString(CultureInfo.InvariantCulture)} block of {street}"
            : street;
        return masked.Length <= MaxLength ? masked : masked[..MaxLength];
    }

    /// <summary>
    /// A street name that starts with a street number ("1234 Main", "1234-1240 Main", "12A Main") split into the number and
    /// the rest; null when it does not, or when the first word is an ordinal ("5th St") or the whole name.
    /// </summary>
    private static (string Number, string Name)? NumberTypedInName(string? streetName)
    {
        var text = streetName?.Trim() ?? string.Empty;
        var space = text.IndexOfAny([' ', '\t']);
        if (space <= 0)
            return null;
        var first = text[..space];
        var rest = text[space..].Trim();
        if (rest.Length == 0)
            return null;
        // Digits, an optional range ("-1240") and at most one letter ("12A"): a house number. Two letters after the digits are
        // an ordinal ("5th", "21st", "2nd", "3rd"), which names a street.
        var i = 0;
        while (i < first.Length && char.IsAsciiDigit(first[i])) i++;
        if (i == 0)
            return null;
        if (i < first.Length && first[i] == '-')
        {
            var j = i + 1;
            while (j < first.Length && char.IsAsciiDigit(first[j])) j++;
            if (j == i + 1)
                return null;
            i = j;
        }
        if (i < first.Length && char.IsAsciiLetter(first[i]))
            i++;
        return i == first.Length ? (first, rest) : null;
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
