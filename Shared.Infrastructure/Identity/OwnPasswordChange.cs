using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;

namespace Shared.Infrastructure.Identity;

/// <summary>What <see cref="OwnPasswordChange.ChangeAsync"/> did.</summary>
public enum OwnPasswordChangeOutcome
{
    /// <summary>The password changed, the account's other sessions ended and this session's cookie was issued again.</summary>
    Changed,

    /// <summary>The session is no longer open (ended, or not this user's): sign in again.</summary>
    SessionEnded,

    /// <summary>A demo account, whose password is public or which has none: never changed (issue #91).</summary>
    DemoAccount,

    /// <summary>The current password was wrong; the attempt counted toward the lockout.</summary>
    WrongPassword,

    /// <summary>The account is locked out, or this attempt locked it: the session has ended.</summary>
    LockedOut,

    /// <summary>The account may no longer sign in (deactivated): the session has ended.</summary>
    NotAllowed,

    /// <summary>The account's temporary password has expired: an administrator must reset it (D14).</summary>
    TemporaryExpired,

    /// <summary>The new password is the current one.</summary>
    SamePassword,

    /// <summary>The password rules refused the new password; <see cref="OwnPasswordChangeResult.Errors"/> says why.</summary>
    Refused,
}

/// <param name="Errors">The rules' refusals, for <see cref="OwnPasswordChangeOutcome.Refused"/>: their descriptions name no password.</param>
public sealed record OwnPasswordChangeResult(OwnPasswordChangeOutcome Outcome, IReadOnlyList<IdentityError> Errors)
{
    public static OwnPasswordChangeResult Of(OwnPasswordChangeOutcome outcome) => new(outcome, []);
}

/// <summary>
/// A user changing their own password, forced or by choice (roadmap 1.5, D14 and D15; CJIS IA-5 e, IA-5(1)(a), IA-11): the
/// rule the Razor <c>/account/set-password</c> page follows. The page, not a Blazor circuit, because the cookie is issued
/// again here, in the same request.
/// </summary>
/// <remarks>
/// <list type="number">
/// <item>The session is read uncached and must be open and the signed-in user's.</item>
/// <item>A demo account is refused, whatever its session (its password is public, or it has none).</item>
/// <item>The current password is checked in the credential scope (<see cref="AuditingSignInManager.CheckCurrentPasswordAsync"/>):
/// a wrong one counts toward the lockout and writes its refusal row; locking the account ends the session.</item>
/// <item>An expired temporary password is refused once it was proved right: it no longer works for anything.</item>
/// <item>The change itself (<see cref="UserManager{TUser}.ChangePasswordAsync"/>, so the password rules apply) clears the
/// forced change's reason and the temporary password's expiry and sets <see cref="ApplicationUser.PasswordChangedUtc"/>, in
/// the one save its <c>Account</c> rows describe.</item>
/// <item>Every other session of the account ends at once, with one <see cref="AuthenticationActions.SessionRevoked"/> row
/// each (<see cref="SessionEndReasons.PasswordChanged"/>, D21), and this session's cookie is issued again with the same
/// <c>sid</c>, now as its latest authentication (<see cref="AuditingSignInManager.ReissueAfterPasswordChangeAsync"/>).</item>
/// </list>
/// </remarks>
public sealed class OwnPasswordChange(
    SignInManager<ApplicationUser> signInManager,
    ISessionStore sessions,
    SignInAuditRecorder audit,
    IConfiguration configuration,
    TimeProvider time,
    ILogger<OwnPasswordChange> logger)
{
    private UserManager<ApplicationUser> Users => signInManager.UserManager;

    /// <summary>The error code of the <c>PasswordChangeFailed</c> account row for a demo account's refused change.</summary>
    public const string DemoAccountCode = "DemoAccount";

    /// <summary>The error code of the <c>PasswordChangeFailed</c> account row for a new password that is the current one.</summary>
    public const string SamePasswordCode = "SamePassword";

    /// <summary>The account <paramref name="principal"/> is signed in to, while its session is open; null otherwise.</summary>
    public async Task<ApplicationUser?> AccountAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default) =>
        await ReadOpenAsync(principal, cancellationToken) is { } session ? await Users.FindByIdAsync(session.UserId) : null;

    /// <summary>
    /// True for the shared demo account (by its configured e-mail) and for demo visitors while the host runs the demo
    /// (<c>Demo:Enabled</c>). With the demo off a demo account is an ordinary one, as <see cref="PasswordChangeReasons.Applying"/>
    /// and the password rules treat it, so a reason it holds can be cleared here rather than confine it for good.
    /// </summary>
    public async Task<bool> IsDemoAccountAsync(ApplicationUser user)
    {
        if (!configuration.GetValue("Demo:Enabled", true))
            return false;

        var demoEmail = DemoUserMatching.ResolveDemoEmail(configuration[DemoUserMatching.LoginEmailConfigKey]);
        return DemoUserMatching.IsDemoEmail(user.Email, demoEmail)
            || DemoUserMatching.IsDemoEmail(user.UserName, demoEmail)
            || (await Users.GetClaimsAsync(user)).Any(c => c.Type == DemoUserMatching.DemoVisitorClaimType);
    }

    /// <exception cref="AuditUnavailableException">
    /// The password changed, but the row that issues this session's cookie again could not be written, so the cookie was not
    /// issued: the session's next request finds the old security stamp and ends it. The caller signs the user in again.
    /// </exception>
    public async Task<OwnPasswordChangeResult> ChangeAsync(
        ClaimsPrincipal principal, string currentPassword, string newPassword, CancellationToken cancellationToken = default)
    {
        if (await ReadOpenAsync(principal, cancellationToken) is not { } session
            || await Users.FindByIdAsync(session.UserId) is not { } user)
            return OwnPasswordChangeResult.Of(OwnPasswordChangeOutcome.SessionEnded);

        // The shared demo account's password is public, and changing it would sign every other visitor out (issue #91).
        // Refused before the password is checked: the account's password is no secret, and a visitor has none.
        if (await IsDemoAccountAsync(user))
        {
            await RecordRefusedChangeAsync(user, DemoAccountCode);
            return OwnPasswordChangeResult.Of(OwnPasswordChangeOutcome.DemoAccount);
        }

        var manager = (AuditingSignInManager)signInManager;
        var check = await manager.CheckCurrentPasswordAsync(user, session, currentPassword ?? string.Empty);
        if (!check.Succeeded)
        {
            if (check.IsLockedOut || check.IsNotAllowed)
            {
                await EndAsync(session, check.IsLockedOut);
                return OwnPasswordChangeResult.Of(check.IsLockedOut ? OwnPasswordChangeOutcome.LockedOut : OwnPasswordChangeOutcome.NotAllowed);
            }
            return OwnPasswordChangeResult.Of(OwnPasswordChangeOutcome.WrongPassword);
        }

        var now = time.GetUtcNow().UtcDateTime;
        if (TemporaryPasswords.HasExpired(user, now))
        {
            await audit.RecordAsync(AuthenticationActions.NotAllowed, AuditingSignInManager.SetPasswordStep, session,
                "Password change refused: the temporary password has expired; an administrator must reset it.");
            return OwnPasswordChangeResult.Of(OwnPasswordChangeOutcome.TemporaryExpired);
        }

        // A new password, not the one an administrator handed over or the one already in use (IA-5 e).
        if (string.Equals(currentPassword, newPassword, StringComparison.Ordinal))
        {
            await RecordRefusedChangeAsync(user, SamePasswordCode);
            return OwnPasswordChangeResult.Of(OwnPasswordChangeOutcome.SamePassword);
        }

        var (reason, expires, changed) = (user.PasswordChangeRequired, user.TemporaryPasswordExpiresUtc, user.PasswordChangedUtc);
        user.PasswordChangeRequired = null;
        user.TemporaryPasswordExpiresUtc = null;
        user.PasswordChangedUtc = now;
        IdentityResult result;
        try
        {
            result = await Users.ChangePasswordAsync(user, currentPassword!, newPassword ?? string.Empty);
        }
        catch
        {
            (user.PasswordChangeRequired, user.TemporaryPasswordExpiresUtc, user.PasswordChangedUtc) = (reason, expires, changed);
            throw;
        }

        if (!result.Succeeded)
        {
            // Nothing was saved; the account in memory goes back to what it holds.
            (user.PasswordChangeRequired, user.TemporaryPasswordExpiresUtc, user.PasswordChangedUtc) = (reason, expires, changed);
            return new OwnPasswordChangeResult(OwnPasswordChangeOutcome.Refused, result.Errors.ToList());
        }

        var othersEnded = await EndOtherSessionsAsync(user, session, cancellationToken);
        await manager.ReissueAfterPasswordChangeAsync(user, othersEnded);
        logger.LogInformation("User {UserId} changed their password{Forced}.", user.Id, reason is null ? string.Empty : $" ({reason})");
        return OwnPasswordChangeResult.Of(OwnPasswordChangeOutcome.Changed);
    }

    /// <summary>
    /// Ends the account's other sessions at once (D15), each with its one end row in its own sign-in agency's chain (D21). The
    /// change stands whatever happens here: the security stamp it rotated ends them at their next check all the same. Returns
    /// how many this call ended, or null when they could not be ended, for the change's own row (the count, "Interaction with
    /// 1.4's audit").
    /// </summary>
    private async Task<int?> EndOtherSessionsAsync(ApplicationUser user, SessionState session, CancellationToken cancellationToken)
    {
        IReadOnlyList<SessionState> ended;
        try
        {
            ended = await sessions.EndUserSessionsAsync(user.Id, SessionEndReasons.PasswordChanged, session.Id, cancellationToken);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "The account's other sessions could not be ended after its password changed; " +
                "its new security stamp ends them at their next check.");
            return null;
        }

        foreach (var other in ended)
        {
            try
            {
                await audit.RecordAsync(AuthenticationActions.SessionRevoked, AuditingSignInManager.SetPasswordStep, other,
                    "Session ended by the server: the account's password was changed in another session.");
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "A session ended by a password change could not be recorded.");
            }
        }
        return ended.Count;
    }

    /// <summary>
    /// A refusal before Identity is the account row Identity's own refusals of a new password get
    /// (<see cref="AccountActions.PasswordChangeFailed"/>), so the trail has one shape for "new password refused".
    /// </summary>
    private Task RecordRefusedChangeAsync(ApplicationUser user, string code) =>
        Users is AuditingUserManager auditing ? auditing.RecordRefusedChangeAsync(user, code) : Task.CompletedTask;

    /// <summary>Ends this session because the check locked the account or found it may not sign in, with its one end row.</summary>
    private async Task EndAsync(SessionState session, bool lockedOut)
    {
        var reason = lockedOut ? SessionEndReasons.AccountLocked : SessionEndReasons.Revoked;
        if (await sessions.EndAsync(session.Id, reason, CancellationToken.None))
        {
            await audit.RecordAsync(AuthenticationActions.SessionRevoked, AuditingSignInManager.SetPasswordStep, session,
                lockedOut
                    ? "Session ended by the server: the account is locked out after failed attempts."
                    : "Session ended by the server: the account can no longer sign in.");
        }
    }

    /// <summary>The principal's own open session, read uncached.</summary>
    private async Task<SessionState?> ReadOpenAsync(ClaimsPrincipal principal, CancellationToken cancellationToken)
    {
        if (principal.Identity?.IsAuthenticated != true
            || principal.FindFirstValue(AuditClaims.SessionId) is not { } sessionId
            || await sessions.ReadAsync(sessionId, cancellationToken) is not { Ended: false } session
            || !string.Equals(session.UserId, principal.FindFirstValue(ClaimTypes.NameIdentifier), StringComparison.Ordinal))
            return null;
        return session;
    }
}
