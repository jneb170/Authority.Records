using System.Security.Claims;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;

namespace Shared.Infrastructure.Identity;

/// <summary>What <see cref="SessionValidator.CheckAsync"/> found.</summary>
public enum SessionStatus
{
    /// <summary>Not signed in: nothing to check.</summary>
    Anonymous,

    /// <summary>Refused: no <c>sid</c>, no row, another account's row, ended, or past the absolute limit (D1, D2, D6).</summary>
    Refused,

    /// <summary>Open and unlocked.</summary>
    Open,

    /// <summary>Open, but locked for inactivity (roadmap 1.5 PR 3a, D5): only unlocking and signing out are answered.</summary>
    Locked,
}

/// <summary>
/// A session as one check found it: <paramref name="Session"/> is the row the decision rests on, for
/// <see cref="SessionStatus.Open"/> and <see cref="SessionStatus.Locked"/>; <paramref name="IdleLock"/> the idle limit it was
/// decided with (D8: the strictest of the account's agencies).
/// </summary>
public sealed record SessionCheck(SessionStatus Status, SessionState? Session = null, TimeSpan IdleLock = default)
{
    public static readonly SessionCheck Anonymous = new(SessionStatus.Anonymous);
    public static readonly SessionCheck Refused = new(SessionStatus.Refused);

    /// <summary>
    /// Refused, and the browser that sent the cookie has the cookie of the session that took its place by now: a demo visitor changed
    /// role (<see cref="SessionEndReasons.DemoRoleChanged"/>) while the request was on its way. An answer that deletes the cookie
    /// would delete that one, and sign the visitor out.
    /// </summary>
    public bool CookieIsAnothers { get; private init; }

    /// <summary>The refusal of <paramref name="session"/>, which has ended.</summary>
    internal static SessionCheck RefusedEnded(SessionState session) =>
        session.EndReason == SessionEndReasons.DemoRoleChanged ? Refused with { CookieIsAnothers = true } : Refused;

    /// <summary>When the session locks, or locked, by its last activity (D5).</summary>
    public DateTime? LockAtUtc => Session is { } session ? session.LastActivityUtc + IdleLock : null;
}

/// <summary>
/// Whether a signed-in principal's session is still open on the server, and whether it is locked (roadmap 1.5, D1, D2, D5,
/// D6): the one check behind the UI host's <c>SessionStateMiddleware</c> (every request), its circuit revalidation (every
/// minute) and the session gate (every MediatR request and management-service call, <see cref="SessionGate"/>).
/// </summary>
/// <remarks>
/// <para>
/// Refused: a principal with no <c>sid</c>, a <c>sid</c> the server holds no row for (a session issued before 1.5, or one
/// whose row went with its account), a row of another account, an ended row, and a row past its absolute limit, which is
/// ended here (<see cref="SessionEndReasons.Expired"/>). Only work with no user is not checked, and that never comes here.
/// </para>
/// <para>
/// Locked (PR 3a): a session inactive for its idle limit is locked from exactly that moment. The lock is never decided from
/// the store's cached copy alone (another process may have recorded activity, or unlocked it, in the last
/// <see cref="SessionStore.CacheLifetime"/>): it is marked by a conditional update of the row, and when that changes nothing,
/// or the copy says locked, the row is read again, uncached, and decides.
/// </para>
/// <para>
/// Each session gets one end row (D21): a row the check itself ends is recorded by the one call that ended it; a session
/// with no row is recorded the first time this process refuses it; an ended row was recorded when it ended. Likewise one
/// <see cref="AuthenticationActions.SessionLocked"/> row per lock, by the one call that marked it.
/// </para>
/// </remarks>
public sealed class SessionValidator(
    ISessionStore sessions,
    ISessionLimits limits,
    SignInAuditRecorder audit,
    TimeProvider time,
    ILogger<SessionValidator> logger)
{
    /// <summary>
    /// True while <paramref name="principal"/>'s session is open on the server, locked or not (a locked session has not
    /// ended). <paramref name="step"/> names the check in a row it writes.
    /// </summary>
    public async Task<bool> IsOpenAsync(ClaimsPrincipal principal, string step, CancellationToken cancellationToken = default) =>
        (await CheckAsync(principal, step, cancellationToken)).Status is SessionStatus.Open or SessionStatus.Locked;

    /// <summary>
    /// <paramref name="principal"/>'s session as this check found it: refused, open or locked, with the row it read so the
    /// caller works out the request's agency from it (classic B0, D4) without reading it again.
    /// </summary>
    public async Task<SessionCheck> CheckAsync(ClaimsPrincipal principal, string step, CancellationToken cancellationToken = default)
    {
        if (principal.Identity?.IsAuthenticated != true)
            return SessionCheck.Anonymous;

        var sessionId = principal.FindFirstValue(AuditClaims.SessionId);
        if (sessionId is null)
        {
            await RefusedUnknownAsync(principal, step, "it has no session id, so the server holds no record of it");
            return SessionCheck.Refused;
        }

        var session = await sessions.FindAsync(sessionId, cancellationToken);
        if (session is null || !string.Equals(session.UserId, principal.FindFirstValue(ClaimTypes.NameIdentifier), StringComparison.Ordinal))
        {
            await RefusedUnknownAsync(principal, step, "the server holds no record of it");
            return SessionCheck.Refused;
        }

        if (session.Ended)
            return SessionCheck.RefusedEnded(session);

        var limit = await limits.AbsoluteLimitAsync(session.LimitedBy, cancellationToken);
        if (time.GetUtcNow().UtcDateTime >= session.SignedInUtc + limit)
        {
            // Not the request's token: a client that goes away does not leave the session ended without its row.
            if (await sessions.EndAsync(sessionId, SessionEndReasons.Expired, CancellationToken.None))
            {
                await audit.RecordAsync(AuthenticationActions.SessionExpired, step, principal,
                    $"Session ended by the server: it reached its limit of {limit.TotalHours:0} hours after sign-in.");
            }
            return SessionCheck.Refused;
        }

        var idle = await limits.IdleLockAsync(session.LimitedBy, cancellationToken);
        return await DecideLockAsync(session, idle, step);
    }

    /// <summary>
    /// Open or locked, for an open <paramref name="session"/> (D5). An unlocked copy still inside the limit is open, whatever
    /// its age: activity only moves the limit later, so the row cannot be locked yet. Anything else is decided on the row:
    /// marked by a conditional update, or read again uncached.
    /// </summary>
    private async Task<SessionCheck> DecideLockAsync(SessionState session, TimeSpan idle, string step)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var current = session;
        for (var fresh = false; ; fresh = true)
        {
            if (current.LockedUtc is null)
            {
                if (now < current.LastActivityUtc + idle)
                    return new SessionCheck(SessionStatus.Open, current, idle);

                // Not the request's token: a client that goes away does not leave the session marked without its row.
                if (await sessions.LockAsync(current.Id, now - idle, CancellationToken.None))
                {
                    var locked = current with { LockedUtc = now };
                    await audit.RecordAsync(AuthenticationActions.SessionLocked, step, locked,
                        $"Session locked: no activity for {Minutes(idle)} minutes.");
                    return new SessionCheck(SessionStatus.Locked, locked, idle);
                }
            }

            if (fresh)
            {
                // Read uncached and locked: locked.
                if (current.LockedUtc is not null)
                    return new SessionCheck(SessionStatus.Locked, current, idle);

                // Read uncached, unlocked and past the limit, yet the mark changed nothing: the row moved since that read
                // (locked by another call, unlocked, or ended). The row as it is now decides.
                var latest = await sessions.ReadAsync(current.Id, CancellationToken.None);
                if (latest is null || latest.Ended)
                    return latest is null ? SessionCheck.Refused : SessionCheck.RefusedEnded(latest);
                return latest.LockedUtc is null && now < latest.LastActivityUtc + idle
                    ? new SessionCheck(SessionStatus.Open, latest, idle)
                    : new SessionCheck(SessionStatus.Locked, latest, idle);
            }

            var reread = await sessions.ReadAsync(current.Id, CancellationToken.None);
            if (reread is null || reread.Ended)
                return reread is null ? SessionCheck.Refused : SessionCheck.RefusedEnded(reread);
            current = reread;
        }
    }

    private static string Minutes(TimeSpan span) => span.TotalMinutes.ToString("0", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Ends <paramref name="principal"/>'s session because its account may no longer sign in, found by a check that does not
    /// sign out (an open circuit's revalidation), with its one <see cref="AuthenticationActions.SessionRevoked"/> row. Not for a
    /// security stamp that merely differs from a circuit's: the cookie may carry the new one (see the circuit's revalidation).
    /// </summary>
    public async Task RevokeAsync(ClaimsPrincipal principal, string step)
    {
        if (principal.FindFirstValue(AuditClaims.SessionId) is not { } sessionId)
            return;
        if (await sessions.EndAsync(sessionId, SessionEndReasons.Revoked, CancellationToken.None))
            await audit.RecordAsync(AuthenticationActions.SessionRevoked, step, principal,
                "Session ended by the server: the account can no longer sign in.");
    }

    private async Task RefusedUnknownAsync(ClaimsPrincipal principal, string step, string why)
    {
        logger.LogInformation("A session cookie was refused: {Reason}.", why);
        if (AuditingSignInManager.FirstRefusal(principal))
            await audit.RecordAsync(AuthenticationActions.SessionRevoked, step, principal, $"Session ended by the server: {why}.");
    }
}
