using System.Security.Claims;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// Whether a signed-in principal's session is still open on the server (roadmap 1.5, D1, D2, D6): the one check behind
/// the UI host's <c>SessionStateMiddleware</c> (every request) and its circuit revalidation (every minute).
/// </summary>
/// <remarks>
/// <para>
/// Refused: a principal with no <c>sid</c>, a <c>sid</c> the server holds no row for (a session issued before 1.5, or one
/// whose row went with its account), a row of another account, an ended row, and a row past its absolute limit, which is
/// ended here (<see cref="SessionEndReasons.Expired"/>). Only work with no user is not checked, and that never comes here.
/// </para>
/// <para>
/// Each session gets one end row (D21): a row the check itself ends is recorded by the one call that ended it; a session
/// with no row is recorded the first time this process refuses it; an ended row was recorded when it ended.
/// </para>
/// </remarks>
public sealed class SessionValidator(
    ISessionStore sessions,
    ISessionLimits limits,
    SignInAuditRecorder audit,
    TimeProvider time,
    ILogger<SessionValidator> logger)
{
    /// <summary>True while <paramref name="principal"/>'s session is open. <paramref name="step"/> names the check in a row it writes.</summary>
    public async Task<bool> IsOpenAsync(ClaimsPrincipal principal, string step, CancellationToken cancellationToken = default) =>
        await OpenSessionAsync(principal, step, cancellationToken) is not null;

    /// <summary>
    /// <paramref name="principal"/>'s session as this check read it, while it is open; null otherwise, as
    /// <see cref="IsOpenAsync"/> answers false. The caller works out the request's agency from it (classic B0, D4) without
    /// reading it again.
    /// </summary>
    public async Task<SessionState?> OpenSessionAsync(ClaimsPrincipal principal, string step, CancellationToken cancellationToken = default)
    {
        if (principal.Identity?.IsAuthenticated != true)
            return null;

        var sessionId = principal.FindFirstValue(AuditClaims.SessionId);
        if (sessionId is null)
        {
            await RefusedUnknownAsync(principal, step, "it has no session id, so the server holds no record of it");
            return null;
        }

        var session = await sessions.FindAsync(sessionId, cancellationToken);
        if (session is null || !string.Equals(session.UserId, principal.FindFirstValue(ClaimTypes.NameIdentifier), StringComparison.Ordinal))
        {
            await RefusedUnknownAsync(principal, step, "the server holds no record of it");
            return null;
        }

        if (session.Ended)
            return null;

        var limit = await limits.AbsoluteLimitAsync(session.AgencyIds, cancellationToken);
        if (time.GetUtcNow().UtcDateTime < session.SignedInUtc + limit)
            return session;

        // Not the request's token: a client that goes away does not leave the session ended without its row.
        if (await sessions.EndAsync(sessionId, SessionEndReasons.Expired, CancellationToken.None))
        {
            await audit.RecordAsync(AuthenticationActions.SessionExpired, step, principal,
                $"Session ended by the server: it reached its limit of {limit.TotalHours:0} hours after sign-in.");
        }
        return null;
    }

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
