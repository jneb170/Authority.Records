using System.Security.Claims;
using Modules.Records.Application.Common;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// Why an account must set a new password before it may do anything else (roadmap 1.5, D14), as
/// <see cref="ApplicationUser.PasswordChangeRequired"/> holds it. A new password the user sets clears it.
/// </summary>
/// <remarks>
/// An administrator's action sets <see cref="Temporary"/> and <see cref="Recovery"/>; a sign-in finds <see cref="Listed"/> and
/// <see cref="Expired"/> (<see cref="PasswordRecheck"/>), and tells them only after the second factor. With a reason set the
/// session is confined to <c>/account/set-password</c> (<c>MustChangePasswordMiddleware</c>) and the API refuses to sign
/// in (403 <c>password-change-required</c>). Demo accounts are exempt while <c>Demo:Enabled</c> (D16).
/// </remarks>
public static class PasswordChangeReasons
{
    /// <summary>
    /// An administrator created the account or reset its password: the application generated it, showed it once, and it
    /// stops working <see cref="TemporaryPasswords.Lifetime"/> after it was set (IA-5 e). The bootstrapped Super's configured
    /// password too.
    /// </summary>
    public const string Temporary = "Temporary";

    /// <summary>An administrator reset the second factor: a new password with the new enrolment (IA-5(1)(a)(2)).</summary>
    public const string Recovery = "Recovery";

    /// <summary>
    /// At a sign-in, the password was found on the list of common and leaked ones it was not on when it was set
    /// (IA-5(1)(a)(1), (15)).
    /// </summary>
    public const string Listed = "Listed";

    /// <summary>At a sign-in, the password was older than the primary agency's <c>PasswordMaxAgeDays</c> (IA-5 f).</summary>
    public const string Expired = "Expired";

    /// <summary>
    /// Whether an account with a second factor may be told <paramref name="reason"/> once its password was right, before its code.
    /// Not <see cref="Listed"/> or <see cref="Expired"/>: whoever holds the password alone learns nothing about it (D14). An
    /// administrator set the others, and the account's holder waits for them.
    /// </summary>
    public static bool ToldBeforeSecondFactor(string reason) => reason is not (Listed or Expired);

    /// <summary>The longest reason, the column's length.</summary>
    public const int MaxLength = 16;

    /// <summary>
    /// The claim a session's cookie carries while its account has a reason, its value the reason. Written by
    /// <see cref="RecordsUserClaimsPrincipalFactory"/> from the account, so it follows the account at every sign-in, at each
    /// re-check of the security stamp and when the cookie is issued again after the new password.
    /// </summary>
    public const string ClaimType = "password_change";

    /// <summary>The reason <paramref name="principal"/>'s cookie carries, or null.</summary>
    public static string? Of(ClaimsPrincipal? principal) => principal?.FindFirst(ClaimType)?.Value;

    /// <summary>
    /// The reason that holds for <paramref name="principal"/>: its claim's, except for a demo account (the shared one or a
    /// visitor) while the host runs the demo (<paramref name="demoEnabled"/>, <c>Demo:Enabled</c>), which is exempt (D16).
    /// With the demo off a demo account is an ordinary one.
    /// </summary>
    public static string? Applying(ClaimsPrincipal? principal, bool demoEnabled, string demoEmail) =>
        Of(principal) is { } reason && !DemoUserMatching.IsExemptAsDemo(principal, demoEnabled, demoEmail) ? reason : null;
}
