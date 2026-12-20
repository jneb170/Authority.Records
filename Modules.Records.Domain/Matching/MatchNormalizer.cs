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

    /// <summary>
    /// The words an organization's name is compared by (roadmap 1.13, D9, A9): letters only, as <see cref="Name"/> (so a
    /// store number falls away), after <c>&amp;</c> is read as AND; the legal-form and article words removed
    /// (<see cref="OrganizationNoiseWords"/>) unless nothing else is left; and a trailing S dropped from each word of two
    /// letters or more, so a word that is only S is kept ("S &amp; S Tire"). "WALGREEN CO.", "Walgreens" and
    /// "Walgreens #4412" are all WALGREEN. "7-Eleven" is ELEVEN, as it is today.
    /// <para>
    /// Not idempotent (ROSS gives ROS, and ROS would give RO), so a stored key is compared as it is and never normalized
    /// again (<see cref="NameMatchAlias.IsKey"/>).
    /// </para>
    /// </summary>
    public static IReadOnlyList<string> OrganizationNameForms(string? value)
    {
        var words = OrganizationWords(value);
        if (words.Count == 0)
            return [];

        var joined = Capped(string.Concat(words));
        var forms = new List<string>(words.Count + 1) { joined };
        if (words.Count > 1)
        {
            foreach (var word in words)
            {
                if (!forms.Contains(word))
                    forms.Add(word);
            }
        }

        return forms;
    }

    /// <summary>The joined organization form only (<see cref="OrganizationNameForms"/>): "Walgreen Co." is WALGREEN.</summary>
    public static string OrganizationName(string? value) => Capped(string.Concat(OrganizationWords(value)));

    /// <summary>
    /// The longest form a name is stored and looked up by: the width of a name and of its match key (250). Only an
    /// organization's joined form can grow past its name, because each <c>&amp;</c> becomes AND, so that form is cut here,
    /// the same way wherever it is made, stored or compared.
    /// </summary>
    public const int MaxFormLength = 250;

    private static string Capped(string form) => form.Length > MaxFormLength ? form[..MaxFormLength] : form;

    /// <summary>
    /// The legal-form and article words an organization's name drops (D9): they say how a company is registered, not which
    /// one it is, and are written or left out at will ("Walgreen Co.", "Walgreens").
    /// </summary>
    public static IReadOnlySet<string> OrganizationNoiseWords { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "THE", "INC", "INCORPORATED", "LLC", "LLP", "LP", "LTD", "CO", "CORP", "CORPORATION", "COMPANY", "PC", "PLLC", "DBA"
    };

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

    /// <summary>The words of <see cref="OrganizationNameForms"/>.</summary>
    private static List<string> OrganizationWords(string? value)
    {
        var parts = NameParts(value, ampersandAsAnd: true);
        if (parts.Count == 0)
            return parts;

        // The legal-form and article words, unless the name is nothing else ("The Company" stays THECOMPANY).
        var kept = parts.Where(p => !OrganizationNoiseWords.Contains(p)).ToList();
        if (kept.Count == 0)
            kept = parts;

        // A trailing S: "WALGREENS" is WALGREEN, "MACY'S" (MACYS) is MACY. A word that is only S stays (A9).
        return kept.Select(p => p.Length > 1 && p[^1] == 'S' ? p[..^1] : p).ToList();
    }

    private static List<string> NameParts(string? value, bool ampersandAsAnd = false)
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
            else if (ampersandAsAnd && c == '&')
            {
                // An organization's "&" is a word of its own: "S&S" is S AND S, as "S and S" is (D9).
                Flush(builder, parts);
                parts.Add("AND");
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
