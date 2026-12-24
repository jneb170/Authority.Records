using System.Text;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Common;

/// <summary>
/// The limits of the fields an agency adds to its reports (roadmap 4.11, D2) and the rules of a field's name and help, fixed in
/// code: the lengths are column sizes, and more fields than these on one report is a form.
/// </summary>
public static class AddedFieldLimits
{
    /// <summary>The one record type a field can be on (D1). A second adds a value here and no table.</summary>
    public const string IncidentRecordType = "Incident";

    public const int NameMaxLength = 60;
    public const int HelpMaxLength = 200;

    /// <summary>
    /// The folded name's column (<see cref="Fold"/>): composing Unicode text can make it up to three times as long, though no name
    /// anybody types gets longer.
    /// </summary>
    public const int FoldedNameMaxLength = NameMaxLength * 3;

    /// <summary>The most fields an agency has switched on for a record type at once.</summary>
    public const int MaxActive = 40;

    /// <summary>The most an agency keeps for a record type, switched on or not.</summary>
    public const int MaxPerAgency = 200;

    /// <summary>
    /// The form of a name that the rule "no two are alike" compares: no spaces, one case, an apostrophe a phone's keyboard
    /// curled read as the straight one, and without the marks that only choose how the character before them is drawn (a variation
    /// selector draws nothing itself). "IP address" and "ip  Address" are one name.
    /// </summary>
    public static string Fold(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var folded = new StringBuilder(name.Length);
        // The selectors go first: one between a letter and its accent would keep the two from composing.
        var plain = string.Concat(name.EnumerateRunes().Where(r => !IsVariationSelector(r.Value)));
        foreach (var rune in plain.Normalize(NormalizationForm.FormC).EnumerateRunes())
        {
            if (!Rune.IsWhiteSpace(rune))
                folded.Append(rune.Value is 0x2018 or 0x2019 or 0x02BC ? "'" : Rune.ToUpperInvariant(rune).ToString());
        }
        return folded.ToString();
    }

    private static bool IsVariationSelector(int codePoint) =>
        codePoint is >= 0xFE00 and <= 0xFE0F or >= 0x180B and <= 0x180F or >= 0xE0100 and <= 0xE01EF;

    /// <summary>
    /// Why <paramref name="name"/> cannot be a field's name, in words, or null when it can. It stands between double quotes in the
    /// audit log, so it holds none, and nothing that hides or reorders text (<see cref="AgencyRole.UnsafeCharacter"/>).
    /// </summary>
    public static string? NameRefusal(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return "Give the field a name.";
        if (trimmed.Length > NameMaxLength)
            return $"A field's name is at most {NameMaxLength} characters.";
        return AgencyRole.UnsafeCharacter(trimmed) is { } unsafeCharacter ? $"A field's name cannot hold {unsafeCharacter}." : null;
    }

    /// <summary>Why <paramref name="help"/> cannot be a field's line of help, or null when it can: one line, or none.</summary>
    public static string? HelpRefusal(string? help)
    {
        var trimmed = help?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return null;
        if (trimmed.Length > HelpMaxLength)
            return $"The help is at most {HelpMaxLength} characters.";
        return AgencyRole.UnsafeCharacter(trimmed) is { } unsafeCharacter ? $"The help cannot hold {unsafeCharacter}." : null;
    }

    internal static string CheckedName(string? name) =>
        NameRefusal(name) is { } refusal ? throw new DomainException("added-field.name", refusal) : name!.Trim();

    internal static string? CheckedHelp(string? help) =>
        HelpRefusal(help) is { } refusal ? throw new DomainException("added-field.help", refusal)
        : string.IsNullOrWhiteSpace(help) ? null : help.Trim();
}
