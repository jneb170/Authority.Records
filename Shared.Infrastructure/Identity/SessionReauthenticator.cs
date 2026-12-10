using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;

namespace Shared.Infrastructure.Identity;

/// <summary>A session's lock as its user may know it (roadmap 1.5 PR 3a): <c>GET /api/v1/auth/session</c> and <c>/account/unlock</c>.</summary>
/// <param name="Locked">Locked for inactivity now (D5).</param>
/// <param name="NowUtc">The server's time, which a client times the lock from, never its own clock.</param>
/// <param name="LockAtUtc">When the session locks, or locked, by its last activity.</param>
/// <param name="EndsAtUtc">When it ends, whatever the activity (D6).</param>
/// <param name="UnlockNeedsCode">An unlock now needs the second factor as well as the password (30 minutes inactive, D5).</param>
/// <param name="Demo">A session the demo button issued: it unlocks with "Continue" (D16).</param>
/// <param name="CanUnlock">
/// Whether an unlock can succeed at all: false for an account with no second factor once the code is needed, and for a demo
/// visitor's session once the demo is switched off. The user signs in again instead.
/// </param>
public sealed record SessionLockStatus(
    bool Locked, DateTime NowUtc, DateTime LockAtUtc, DateTime EndsAtUtc, bool UnlockNeedsCode, bool Demo, bool CanUnlock);

/// <summary>How a re-authentication ended (<see cref="SessionReauthenticator.ReauthenticateAsync"/>).</summary>
public enum ReauthenticationOutcome
{
    /// <summary>The locked session is unlocked; its <c>SessionUnlocked</c> row was written first.</summary>
    Unlocked,

    /// <summary>The open session's latest authentication is now; its <c>Reauthenticated</c> row was written first.</summary>
    Reauthenticated,

    /// <summary>No password was given (a session that needs one). Nothing was checked or written.</summary>
    PasswordMissing,

    /// <summary>
    /// The second factor is needed and no code was given (nothing was checked or written), or the password was right but the
    /// session reached 30 minutes without activity while it was checked (a row says the restore did not take effect).
    /// </summary>
    CodeRequired,

    /// <summary>The password or the code was wrong; it counted toward the lockout and its row was written.</summary>
    Refused,

    /// <summary>
    /// The session cannot be unlocked: the code is needed and the account has no second factor, or a demo visitor's session
    /// with the demo switched off. The user signs out and signs in again.
    /// </summary>
    CannotUnlock,

    /// <summary>
    /// The session has ended: it had already, or the account locked out (this attempt or an earlier one) or may no longer
    /// sign in, which ends it here with its row. The cookie is deleted.
    /// </summary>
    SessionEnded,
}

/// <summary>
/// Unlocking a session locked for inactivity, and re-authenticating in an open one (roadmap 1.5 PR 3a, D5, D16, D19, D21):
/// the rule both <c>POST /api/v1/auth/reauthenticate</c> and the Razor <c>/account/unlock</c> page follow, and the status
/// <c>GET /api/v1/auth/session</c> answers.
/// </summary>
/// <remarks>
/// <para>
/// The password unlocks while the user has been inactive less than
/// <see cref="ConfigurationKeys.SessionUnlockSecondFactorMinutes"/> minutes; from then on the password and an authenticator
/// or recovery code (IA-5 o (2)). A session the demo button issued (<see cref="SessionMethods.Demo"/>) unlocks with
/// "Continue", only while the demo is on (D16). The session keeps its <c>sid</c> and its sign-in time (owner decision 1).
/// </para>
/// <para>
/// The session is always read uncached, so a lock or unlock another process made is seen at once. A wrong password or code
/// counts toward the lockout (<see cref="AuditingSignInManager.CheckReauthenticationAsync"/>); locking the account ends the
/// session (<see cref="SessionEndReasons.AccountLocked"/>). The row that restores access is written before access is
/// restored, and if it cannot be, <see cref="AuditUnavailableException"/> leaves the session as it was (D21).
/// </para>
/// </remarks>
public sealed class SessionReauthenticator(
    SignInManager<ApplicationUser> signInManager,
    ISessionStore sessions,
    ISessionLimits limits,
    SessionValidator validator,
    SignInAuditRecorder audit,
    IConfiguration configuration,
    TimeProvider time,
    ILogger<SessionReauthenticator> logger)
{
    private static readonly TimeSpan SecondFactorAfter = TimeSpan.FromMinutes(ConfigurationKeys.SessionUnlockSecondFactorMinutes);

    /// <summary>
    /// <paramref name="principal"/>'s session as its user may know it, read uncached (a lock or unlock in another process is
    /// seen at once, D1); null when it is not open. Never counts as activity (D4).
    /// </summary>
    public async Task<SessionLockStatus?> StatusAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default)
    {
        if (await ReadOpenAsync(principal, cancellationToken) is not { } session)
            return null;

        var now = time.GetUtcNow().UtcDateTime;
        var idle = await limits.IdleLockAsync(session.AgencyIds, cancellationToken);
        var absolute = await limits.AbsoluteLimitAsync(session.AgencyIds, cancellationToken);
        var needsCode = NeedsCode(session, now);
        var demo = IsDemoSession(session);
        bool canUnlock;
        if (demo)
        {
            canUnlock = DemoOffered;
        }
        else if (!needsCode)
        {
            canUnlock = true;
        }
        else
        {
            var user = await signInManager.UserManager.FindByIdAsync(session.UserId);
            canUnlock = user is not null && await signInManager.UserManager.GetTwoFactorEnabledAsync(user);
        }

        return new SessionLockStatus(
            Locked: session.LockedUtc is not null || now >= session.LastActivityUtc + idle,
            NowUtc: now,
            LockAtUtc: session.LastActivityUtc + idle,
            EndsAtUtc: session.SignedInUtc + absolute,
            UnlockNeedsCode: needsCode && !demo,
            Demo: demo,
            CanUnlock: canUnlock);
    }

    /// <summary>
    /// Unlocks <paramref name="principal"/>'s locked session, or refreshes the latest authentication of its open one, when the
    /// credentials the rule asks for are right. <paramref name="code"/> is an authenticator or recovery code, read only when
    /// the second factor is needed.
    /// </summary>
    /// <exception cref="AuditUnavailableException">The row that would restore access could not be written: nothing changed.</exception>
    public async Task<ReauthenticationOutcome> ReauthenticateAsync(
        ClaimsPrincipal principal, string? password, string? code, CancellationToken cancellationToken = default)
    {
        // Decided as every request's is (the lock marked here, with its row, if this is the first request to find it), then
        // read uncached for the exact time of the last activity.
        var check = await validator.CheckAsync(principal, AuditingSignInManager.ReauthenticateStep, cancellationToken);
        if (check.Status is not (SessionStatus.Open or SessionStatus.Locked)
            || await ReadOpenAsync(principal, cancellationToken) is not { } session)
            return ReauthenticationOutcome.SessionEnded;

        var now = time.GetUtcNow().UtcDateTime;
        var locked = session.LockedUtc is not null || now >= session.LastActivityUtc + check.IdleLock;
        var purpose = locked ? "Unlock" : "Re-authentication";

        if (IsDemoSession(session))
        {
            if (!DemoOffered)
            {
                await audit.RecordAsync(AuthenticationActions.NotAllowed, AuditingSignInManager.ReauthenticateStep, session,
                    $"{purpose} refused: the demo is switched off, so a demo visitor's session cannot continue.");
                return ReauthenticationOutcome.CannotUnlock;
            }

            return await RestoreAsync(session, locked, passwordOnly: false,
                unlocking => unlocking ? "Session unlocked: a demo visitor chose Continue." : "Demo visitor re-confirmed with Continue.");
        }

        var needsCode = NeedsCode(session, now);
        var user = await signInManager.UserManager.FindByIdAsync(session.UserId);
        if (user is null)
            return ReauthenticationOutcome.SessionEnded;

        if (needsCode && !await signInManager.UserManager.GetTwoFactorEnabledAsync(user))
        {
            await audit.RecordAsync(AuthenticationActions.SecondFactorNotEnrolled, AuditingSignInManager.ReauthenticateStep, session,
                $"{purpose} refused: the session was inactive for {ConfigurationKeys.SessionUnlockSecondFactorMinutes} minutes or more " +
                "and the account has no second factor, so it must sign in again.");
            return ReauthenticationOutcome.CannotUnlock;
        }

        if (string.IsNullOrEmpty(password))
            return ReauthenticationOutcome.PasswordMissing;
        if (needsCode && string.IsNullOrWhiteSpace(code))
            return ReauthenticationOutcome.CodeRequired;

        var manager = (AuditingSignInManager)signInManager;
        var result = await manager.CheckReauthenticationAsync(user, session, password, needsCode ? code : null, purpose);
        if (result.IsLockedOut || result.IsNotAllowed)
        {
            await EndAsync(principal, session, result.IsLockedOut);
            return ReauthenticationOutcome.SessionEnded;
        }
        if (!result.Succeeded)
            return ReauthenticationOutcome.Refused;

        var recovery = needsCode && !SecondFactorCodes.IsAuthenticatorCode(code!);
        var how = !needsCode ? "a password" : recovery ? "a password and a recovery code" : "a password and an authenticator code";
        try
        {
            return await RestoreAsync(session, locked, passwordOnly: !needsCode,
                unlocking => unlocking ? $"Session unlocked with {how}." : $"Re-authenticated with {how}.");
        }
        catch (AuditUnavailableException) when (recovery)
        {
            // The check spent the recovery code, and nothing was restored: give it back, or a user on their last code could
            // not unlock or sign in until an administrator reset their authenticator (as the sign-in's second step does).
            try
            {
                await manager.GiveBackRecoveryCodeAsync(user, SecondFactorCodes.Recovery(code!));
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "A recovery code could not be given back after its unlock was refused.");
            }
            throw;
        }
    }

    /// <summary>
    /// Writes the row that restores access, then restores it (D21). With <paramref name="passwordOnly"/>, only while the
    /// session's last activity is inside the password's window at the moment of the update: a password alone never unlocks
    /// a session that passed the 30 minutes meanwhile (IA-5 o (2)), which then needs the code too.
    /// </summary>
    /// <remarks>
    /// A session decided unlocked is re-authenticated only while its row is still unlocked: one another request marked
    /// locked meanwhile is unlocked instead, with its own <see cref="AuthenticationActions.SessionUnlocked"/> row, so the
    /// trail never records an unlock as a re-authentication.
    /// </remarks>
    private async Task<ReauthenticationOutcome> RestoreAsync(SessionState session, bool locked, bool passwordOnly, Func<bool, string> message)
    {
        await audit.RecordAsync(locked ? AuthenticationActions.SessionUnlocked : AuthenticationActions.Reauthenticated,
            AuditingSignInManager.ReauthenticateStep, session, message(locked), required: true);

        // From the time of the update, not of the decision, so the window cannot pass between the two unnoticed.
        DateTime? passwordOnlySinceUtc = passwordOnly ? time.GetUtcNow().UtcDateTime - SecondFactorAfter : null;

        // Not the request's token: once the row is written, a client that goes away does not leave the session half-restored.
        if (await sessions.ReauthenticatedAsync(session.Id, session.UserId, passwordOnlySinceUtc, onlyUnlocked: !locked, CancellationToken.None))
            return locked ? ReauthenticationOutcome.Unlocked : ReauthenticationOutcome.Reauthenticated;

        var current = await sessions.ReadAsync(session.Id, CancellationToken.None);
        if (!locked && current is { Ended: false, LockedUtc: not null })
        {
            // Marked locked by another request since the decision: this is an unlock, recorded as one before it takes effect.
            return await RestoreAsync(current, locked: true, passwordOnly, message);
        }

        if (passwordOnly && current is { Ended: false })
        {
            // Still open: the password's window passed while it was being checked. The row above did not take effect.
            await audit.RecordAsync(AuthenticationActions.ReauthenticationNotApplied, AuditingSignInManager.ReauthenticateStep, session,
                $"{(locked ? "Unlock" : "Re-authentication")} did not take effect: the session reached " +
                $"{ConfigurationKeys.SessionUnlockSecondFactorMinutes} minutes without activity while the password was checked, " +
                "so a second factor is required as well.");
            return ReauthenticationOutcome.CodeRequired;
        }

        logger.LogWarning("A session ended while it was being unlocked or re-authenticated.");
        return ReauthenticationOutcome.SessionEnded;
    }

    /// <summary>
    /// Ends the session because its account locked out or may no longer sign in (D5: locking the account ends the session),
    /// with its one end row, and deletes the cookie through the cookie handler (not a sign-out row).
    /// </summary>
    private async Task EndAsync(ClaimsPrincipal principal, SessionState session, bool lockedOut)
    {
        var reason = lockedOut ? SessionEndReasons.AccountLocked : SessionEndReasons.Revoked;
        if (await sessions.EndAsync(session.Id, reason, CancellationToken.None))
        {
            await audit.RecordAsync(AuthenticationActions.SessionRevoked, AuditingSignInManager.ReauthenticateStep, session,
                lockedOut
                    ? "Session ended by the server: the account is locked out after failed attempts."
                    : "Session ended by the server: the account can no longer sign in.");
        }

        if (signInManager.Context is { } http && http.User.Identity?.IsAuthenticated == true
            && string.Equals(http.User.FindFirstValue(AuditClaims.SessionId), principal.FindFirstValue(AuditClaims.SessionId), StringComparison.Ordinal))
        {
            await http.SignOutAsync(IdentityConstants.ApplicationScheme);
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

    private static bool NeedsCode(SessionState session, DateTime now) => now - session.LastActivityUtc >= SecondFactorAfter;

    private static bool IsDemoSession(SessionState session) =>
        string.Equals(session.AuthenticationMethods, SessionMethods.Demo, StringComparison.Ordinal);

    /// <summary><c>Demo:Enabled</c>, on unless set off, as the demo button itself is offered.</summary>
    private bool DemoOffered => configuration.GetValue("Demo:Enabled", true);
}
