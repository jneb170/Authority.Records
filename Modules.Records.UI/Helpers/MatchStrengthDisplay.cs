using Modules.Records.Domain.Matching;

namespace Modules.Records.UI.Helpers;

/// <summary>Labels and badge colours for match strength, shared by the possible-match panel and the duplicate queue.</summary>
public static class MatchStrengthDisplay
{
    public static string Label(MatchStrength strength) => strength switch
    {
        MatchStrength.Definitive => "Definitive",
        MatchStrength.VeryStrong => "Very strong",
        MatchStrength.Strong => "Strong",
        MatchStrength.Moderate => "Moderate",
        MatchStrength.Supporting => "Weak",
        _ => "Conflict"
    };

    public static string BadgeClass(MatchStrength strength) => strength switch
    {
        MatchStrength.Definitive or MatchStrength.VeryStrong => "text-bg-danger",
        MatchStrength.Strong => "text-bg-warning",
        MatchStrength.Moderate => "text-bg-info",
        _ => "text-bg-secondary"
    };

    /// <summary>"Carter, Marcus J" or a business name.</summary>
    public static string FormatName(string? last, string? first, string? middle)
    {
        if (string.IsNullOrWhiteSpace(first))
            return last ?? string.Empty;

        var given = string.IsNullOrWhiteSpace(middle) ? first : $"{first} {middle}";
        return $"{last}, {given}";
    }
}
