using System.Text;

namespace Modules.Records.Domain.Common;

/// <summary>
/// The state of a property item's serial number (roadmap 1.10, D7). "None" and "unknown" are
/// distinct coded states, never text in the serial field (rms-data-entry, master indices).
/// </summary>
public static class PropertySerialStates
{
    /// <summary>The item has a serial number and it is recorded.</summary>
    public const string Known = "Known";

    /// <summary>The item has no serial number.</summary>
    public const string None = "None";

    /// <summary>The item may have a serial number, but nobody knows it.</summary>
    public const string Unknown = "Unknown";

    public static readonly IReadOnlyList<string> All = [Known, None, Unknown];

    public static bool IsSupported(string? state) => state is Known or None or Unknown;
}

/// <summary>
/// Serial and owner-applied number forms (NCIC SER and OAN: upper case, no spaces or punctuation).
/// Matching and search compare only the normal form.
/// </summary>
public static class PropertyNumbers
{
    /// <summary>Numbers shorter than this after normalising never match: too many false hits.</summary>
    public const int MinimumMatchLength = 4;

    /// <summary>
    /// Upper case letters and digits only, or null when nothing is left. Letters outside A to Z
    /// (accented, other scripts) are dropped, as NCIC takes only A to Z and 0 to 9.
    /// </summary>
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var builder = new StringBuilder(value.Length);
        foreach (var ch in value.ToUpperInvariant())
        {
            if (ch is >= 'A' and <= 'Z' or >= '0' and <= '9')
                builder.Append(ch);
        }

        return builder.Length == 0 ? null : builder.ToString();
    }

    /// <summary>
    /// The normal form with commonly misread characters folded together (O and Q to 0, I and L to 1,
    /// S to 5, B to 8, Z to 2), so a serial read with an O for a 0 still meets the right item. The
    /// same folding covers VINs, which never contain I, O or Q.
    /// </summary>
    public static string? LookAlikeKey(string? normalized)
    {
        if (string.IsNullOrEmpty(normalized))
            return null;

        var chars = normalized.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = chars[i] switch
            {
                'O' or 'Q' => '0',
                'I' or 'L' => '1',
                'S' => '5',
                'B' => '8',
                'Z' => '2',
                var other => other
            };
        }

        return new string(chars);
    }

    /// <summary>Whether a normalised number is long enough to be matched on.</summary>
    public static bool IsMatchable(string? normalized) =>
        normalized is not null && normalized.Length >= MinimumMatchLength;

    /// <summary>A make or brand in text, for comparing: letters and digits only, upper case.</summary>
    public static string? NormalizeMake(string? make) => Normalize(make);
}
