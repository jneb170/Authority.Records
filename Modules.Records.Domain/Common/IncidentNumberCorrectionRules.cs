using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Domain.Common;

/// <summary>
/// What a corrected incident number must be (the owner's ruling of 14 December 2026, "Correct incident number" in
/// <c>Documents/rulings/web-incidents.md</c>): a number NIBRS Data Element 2 can carry, since a report's number is
/// corrected because the state rejected it. So a correction is held to the rules <see cref="NibrsIncidentCheck"/> reports
/// (FBI errors 115 and 117, and the RMS check RMS-001) and cannot leave the report failing them. The domain
/// (<c>Incident.CorrectIncidentNumber</c>) and the command's validator both apply it.
/// </summary>
public static class IncidentNumberCorrectionRules
{
    /// <summary>The longest reason kept, as for a void or reopen.</summary>
    public const int ReasonMaxLength = 500;

    /// <summary>The longest number NIBRS can report (DE 2).</summary>
    public const int NumberMaxLength = NibrsIncidentCheck.IncidentNumberMaxLength;

    /// <summary>The number as it is stored: without the blanks around it, in capitals (DE 2 allows A to Z).</summary>
    public static string Normalize(string? number) => (number ?? string.Empty).Trim().ToUpperInvariant();

    /// <summary>
    /// Why <paramref name="normalized"/> (see <see cref="Normalize"/>) cannot be the incident's number, as a code and a
    /// message; null when it can.
    /// </summary>
    public static (string Code, string Message)? Problem(string normalized)
    {
        if (normalized.Length == 0)
            return ("incident.number.required", "Enter the corrected incident number.");
        if (normalized.Any(char.IsWhiteSpace))
            return ("incident.number.blank", "The incident number can't have a blank in it (NIBRS error 115).");
        if (normalized.Any(c => c != '-' && !char.IsAsciiLetterUpper(c) && !char.IsAsciiDigit(c)))
            return ("incident.number.characters",
                "The incident number can use only the letters A to Z, the digits 0 to 9 and hyphens (NIBRS error 117).");
        if (normalized.Length > NumberMaxLength)
            return ("incident.number.too-long",
                $"The incident number can't be longer than {NumberMaxLength} characters, the most NIBRS can report.");
        return null;
    }
}
