using System.Globalization;

namespace Modules.Records.Domain.Common;

/// <summary>
/// Hundred-block masking of a location (roadmap 1.21, D42): "1200 block of N Main St". The leading whole number of the
/// street number is rounded down to a hundred (under 100 is the "0 block"), followed by the street's directions, name
/// and type as the picklists label them. A location with no number gives the street alone, and one with no street gives
/// nothing (only its area is ever shown). The apartment or suite, the common place name and the coordinates are never
/// part of it. Computed on the server when the facts are built, so it is the same every time.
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
