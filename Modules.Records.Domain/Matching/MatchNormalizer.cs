using System.Globalization;
using System.Text;

namespace Modules.Records.Domain.Matching;

/// <summary>
/// Builds the normalised search forms the rms-data-entry skill asks for: upper case, no
/// accents, punctuation or spacing, suffixes removed, and hyphenated or compound surnames in
/// both joined and split forms. The entered form is kept for display; these are for comparing.
/// </summary>
public static class MatchNormalizer
{
    private static readonly HashSet<string> Suffixes = new(StringComparer.Ordinal)
    {
        "JR", "SR", "II", "III", "IV", "V", "VI", "2ND", "3RD", "4TH"
    };

    /// <summary>
    /// The forms a name can be compared by: the joined form first ("GARCIALOPEZ"), then each
    /// part of a compound name ("GARCIA", "LOPEZ"). Empty when the name has no letters.
    /// </summary>
    public static IReadOnlyList<string> NameForms(string? value)
    {
        var parts = NameParts(value);
        if (parts.Count == 0)
            return [];

        var joined = string.Concat(parts);
        if (parts.Count == 1)
            return [joined];

        var forms = new List<string>(parts.Count + 1) { joined };
        foreach (var part in parts)
        {
            if (!forms.Contains(part))
                forms.Add(part);
        }

        return forms;
    }

    /// <summary>The joined form only ("O'Brien-Smith Jr." becomes "OBRIENSMITH").</summary>
    public static string Name(string? value) => string.Concat(NameParts(value));

    /// <summary>Upper-case letters and digits only, for licence and FBI numbers.</summary>
    public static string Identifier(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var builder = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (char.IsAsciiLetterOrDigit(c))
                builder.Append(char.ToUpperInvariant(c));
        }

        return builder.ToString();
    }

    /// <summary>Digits only, for SSNs.</summary>
    public static string Digits(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var builder = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (char.IsAsciiDigit(c))
                builder.Append(c);
        }

        return builder.ToString();
    }

    /// <summary>
    /// The last ten digits of a phone number (dropping a leading country code 1), or empty when
    /// fewer than seven digits were entered, so an extension or a partial number never matches.
    /// </summary>
    public static string Phone(string? value)
    {
        var digits = Digits(value);
        if (digits.Length < 7)
            return string.Empty;

        return digits.Length > 10 ? digits[^10..] : digits;
    }

    private static List<string> NameParts(string? value)
    {
        var parts = new List<string>();
        if (string.IsNullOrWhiteSpace(value))
            return parts;

        var builder = new StringBuilder(value.Length);
        foreach (var c in value.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue; // drop accents: JOSÉ becomes JOSE

            if (char.IsLetter(c))
            {
                builder.Append(char.ToUpperInvariant(c));
            }
            else if (char.IsWhiteSpace(c) || c is '-' or ',' or '/')
            {
                Flush(builder, parts);
            }
            // Apostrophes, periods and other punctuation are dropped without splitting: O'BRIEN is OBRIEN.
        }

        Flush(builder, parts);

        // Suffixes come last ("SMITH JR"); never strip the only part.
        while (parts.Count > 1 && Suffixes.Contains(parts[^1]))
            parts.RemoveAt(parts.Count - 1);

        return parts;
    }

    private static void Flush(StringBuilder builder, List<string> parts)
    {
        if (builder.Length == 0)
            return;

        // Letters with no A-Z decomposition (ß, Ø) are dropped rather than guessed at.
        var part = new string(builder.ToString().Where(c => c is >= 'A' and <= 'Z').ToArray());
        builder.Clear();
        if (part.Length > 0)
            parts.Add(part);
    }
}
