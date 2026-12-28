namespace Shared.Infrastructure.Identity;

/// <summary>
/// The second-factor codes a person types, as Identity compares them (the sign-in's second step, and a re-authentication's
/// code, roadmap 1.5 PR 3a, which takes either kind in one field).
/// </summary>
public static class SecondFactorCodes
{
    /// <summary>The longest code accepted in a field: a recovery code with spaces, or an authenticator code.</summary>
    public const int MaxLength = 32;

    /// <summary>
    /// What a refused authenticator code is answered with, the same for a wrong one and one used before (roadmap 1.5 PR 5a,
    /// D12), and what to do about either: wait for the next, and mind the phone's clock, which must be right to half a minute.
    /// </summary>
    public const string AuthenticatorRefused =
        "That code is not valid. Each code works once and changes every 30 seconds, so enter the next one your app shows. " +
        "If that one is refused too, check that your phone sets its time automatically.";

    /// <summary>
    /// What a refused unlock or re-authentication is answered with: never whether the password or the code was wrong, and,
    /// when a <paramref name="code"/> was given, that one just used does not work again (roadmap 1.5 PR 5a).
    /// </summary>
    public static string ReauthenticationRefused(string? code) => string.IsNullOrWhiteSpace(code)
        ? "That password or code was not accepted."
        : "That password or code was not accepted. Each code works once: if you have just used this one, enter the next one your app shows.";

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
