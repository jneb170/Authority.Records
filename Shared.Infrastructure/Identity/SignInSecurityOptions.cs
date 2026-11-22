using System.Security.Claims;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// Sign-in hardening settings, bound from the <c>Authentication</c> configuration section
/// (environment variables <c>Authentication__RequireMfa</c>, <c>Authentication__MaxFailedAccessAttempts</c>,
/// <c>Authentication__LockoutMinutes</c>). The defaults follow the FBI CJIS Security Policy:
/// AC-7 (lock after five consecutive invalid attempts until an administrator releases the
/// account) and IA-2(1)/(2) (multi-factor authentication for every account).
/// </summary>
public sealed class SignInSecurityOptions
{
    public const string SectionName = "Authentication";

    /// <summary>
    /// When true (the default), a session that was not established with a second factor can only
    /// reach the sign-in and MFA enrollment pages. Demo accounts, whose credentials are public, are exempt.
    /// </summary>
    public bool RequireMfa { get; set; } = true;

    /// <summary>Consecutive failed password or code attempts before the account locks. CJIS AC-7 allows at most 5.</summary>
    public int MaxFailedAccessAttempts { get; set; } = 5;

    /// <summary>
    /// How long a lockout lasts. 0 (the default) keeps the account locked until an administrator
    /// unlocks it in Admin, Users, as CJIS AC-7 requires. A positive value unlocks automatically.
    /// </summary>
    public int LockoutMinutes { get; set; }

    /// <summary>
    /// Identity has no "until released" lockout, so an administrator-release lockout is one that
    /// would end a century from now. Short of <see cref="TimeSpan.MaxValue"/>, which overflows
    /// when Identity adds it to the current time.
    /// </summary>
    public static readonly TimeSpan AdministratorReleaseLockout = TimeSpan.FromDays(365 * 100);

    public TimeSpan LockoutDuration =>
        LockoutMinutes > 0 ? TimeSpan.FromMinutes(LockoutMinutes) : AdministratorReleaseLockout;

    /// <summary>The authentication-method claim SignInManager adds to a session that passed a second factor.</summary>
    public const string AmrClaimType = "amr";

    public const string MfaAmrValue = "mfa";

    public static bool IsMultiFactorSession(ClaimsPrincipal? principal)
        => principal?.HasClaim(AmrClaimType, MfaAmrValue) == true;
}
