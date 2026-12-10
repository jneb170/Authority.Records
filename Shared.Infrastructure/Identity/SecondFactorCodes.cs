namespace Shared.Infrastructure.Identity;

/// <summary>
/// The second-factor codes a person types, as Identity compares them (the sign-in's second step, and a re-authentication's
/// code, roadmap 1.5 PR 3a, which takes either kind in one field).
/// </summary>
public static class SecondFactorCodes
{
    /// <summary>The longest code accepted in a field: a recovery code with spaces, or an authenticator code.</summary>
    public const int MaxLength = 32;

    /// <summary>Authenticator apps often show the six digits as "123 456".</summary>
    public static string Authenticator(string code) => code.Replace(" ", string.Empty).Replace("-", string.Empty).Trim();

    /// <summary>Identity stores recovery codes as upper-case "XXXXX-XXXXX" and compares them exactly.</summary>
    public static string Recovery(string code) => code.Replace(" ", string.Empty).Trim().ToUpperInvariant();

    /// <summary>
    /// True for what reads as an authenticator code: six to eight digits once spaces and hyphens are taken out. A recovery
    /// code has letters and is ten characters long, so the two never meet.
    /// </summary>
    public static bool IsAuthenticatorCode(string code) =>
        Authenticator(code) is { Length: >= 6 and <= 8 } digits && digits.All(char.IsAsciiDigit);
}
