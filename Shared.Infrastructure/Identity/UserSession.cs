namespace Shared.Infrastructure.Identity;

/// <summary>
/// A signed-in session, held by the server (roadmap 1.5, D1). The cookie carries only its id, the <c>sid</c> claim
/// (1.4, D16); the session lives as long as this row says, not as long as the cookie: a cookie whose row has ended, or
/// that has no row, is refused (D2), so signing out, revocation, replacement and the absolute limit end a session for
/// every copy of its cookie (CJIS IA-5 o (1) h and o, AC-12).
/// </summary>
/// <remarks>
/// Never an account change: the sign-in rows of the audit trail describe what happens to a session
/// (<see cref="AccountChangeReader"/> skips it). Written by <see cref="AuditingSignInManager"/> and <see cref="ISessionStore"/>.
/// </remarks>
public sealed class UserSession
{
    /// <summary>The longest id: the <c>sid</c> is 32 hexadecimal digits.</summary>
    public const int IdLength = 32;

    /// <summary>The session's id, the <c>sid</c> claim its cookie carries.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>The account. The row is removed with the account.</summary>
    public string UserId { get; set; } = string.Empty;

    /// <summary>
    /// The account's primary agency at sign-in, and its jurisdiction: where the session's audit rows go (1.4, D19). Null
    /// for an account that belongs to no agency (Super).
    /// </summary>
    public Guid? AgencyId { get; set; }

    /// <inheritdoc cref="AgencyId"/>
    public Guid? JurisdictionId { get; set; }

    /// <summary>
    /// The agency the user chose to work in for this session (classic B0, D1): written only by
    /// <see cref="ActiveAgencySwitcher"/>, and null until a switch, which is the home agency (D3). Never trusted alone: every
    /// request checks it against the account's agencies now (<see cref="ActiveAgency.Resolve(SessionState)"/>, D4), and a
    /// value that fails the check is put back to null (D5). <see cref="AgencyId"/> stays the sign-in's, for the session's
    /// own audit rows (D9).
    /// </summary>
    public Guid? ActiveAgencyId { get; set; }

    /// <summary>How the session was authenticated: <see cref="SessionMethods"/>, space-separated (<c>pwd otp</c>).</summary>
    public string AuthenticationMethods { get; set; } = string.Empty;

    /// <summary>The full sign-in. The absolute limit counts from here, and an unlock does not move it (owner decision 1).</summary>
    public DateTime SignedInUtc { get; set; }

    /// <summary>The sign-in, or the latest time a factor was proved again in the session (an authenticator enrolled).</summary>
    public DateTime LastAuthenticatedUtc { get; set; }

    /// <summary>The user's latest activity (roadmap 1.5 PR 3a, D4). The sign-in until then.</summary>
    public DateTime LastActivityUtc { get; set; }

    /// <summary>When the session locked for inactivity (PR 3a); null while unlocked.</summary>
    public DateTime? LockedUtc { get; set; }

    /// <summary>When the session ended; null while it lasts. Ended rows are kept 30 days, then removed.</summary>
    public DateTime? EndedUtc { get; set; }

    /// <summary>Why it ended: one of <see cref="SessionEndReasons"/>.</summary>
    public string? EndReason { get; set; }
}

/// <summary>Why a session ended (<see cref="UserSession.EndReason"/>).</summary>
public static class SessionEndReasons
{
    /// <summary>The user signed out.</summary>
    public const string SignOut = "SignOut";

    /// <summary>The server ended it: the account's security stamp changed, or it may no longer sign in, or another reason.</summary>
    public const string Revoked = "Revoked";

    /// <summary>A new sign-in in the same browser took its place.</summary>
    public const string Replaced = "Replaced";

    /// <summary>
    /// A visitor of the public demo changed role: a session in the other role took its place, in the same browser and under the same
    /// cookie name, so refusing this one deletes no cookie (<see cref="SessionCheck.CookieIsAnothers"/>).
    /// </summary>
    public const string DemoRoleChanged = "DemoRoleChanged";

    /// <summary>It reached the absolute limit.</summary>
    public const string Expired = "Expired";

    public const string AccountLocked = "AccountLocked";
    public const string Deactivated = "Deactivated";
    public const string Deleted = "Deleted";
    public const string PasswordChanged = "PasswordChanged";

    /// <summary>The longest reason.</summary>
    public const int MaxLength = 32;
}

/// <summary>The words of <see cref="UserSession.AuthenticationMethods"/>.</summary>
public static class SessionMethods
{
    public const string Password = "pwd";
    public const string Authenticator = "otp";
    public const string RecoveryCode = "recovery";

    /// <summary>A second factor named by no other word (Identity's generic two-factor sign-in).</summary>
    public const string SecondFactor = "mfa";

    /// <summary>The demo's passwordless sign-in.</summary>
    public const string Demo = "demo";

    /// <summary>A session issued with no credential at all (no path of the application does this).</summary>
    public const string None = "none";

    /// <summary>The longest list stored.</summary>
    public const int MaxLength = 32;

    /// <summary>Whether <paramref name="methods"/> includes a second factor.</summary>
    public static bool IncludeSecondFactor(string methods) =>
        methods.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Any(m => m is Authenticator or RecoveryCode or SecondFactor);
}
