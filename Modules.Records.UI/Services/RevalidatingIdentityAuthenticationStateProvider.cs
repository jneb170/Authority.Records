using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Identity;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.UI.Demo;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Services;

/// <summary>
/// Periodically re-checks the user behind an open Blazor Server circuit.
/// </summary>
/// <remarks>
/// A circuit keeps the principal from the HTTP request that started it, so cookie
/// validation alone would not end a live session. Every
/// <see cref="ActiveUserSecurityStampValidator.ValidationInterval"/> this verifies the
/// security stamp is unchanged, the user can still sign in (i.e. is active), and the server still holds the session open
/// (roadmap 1.5, D1: not signed out, revoked, replaced or past its absolute limit). On failure the circuit becomes
/// anonymous and <c>AuthorizeRouteView</c> sends the user to login.
/// <para>
/// SC-10 (roadmap 1.5 PR 3a, D7): a session without activity for <see cref="IdleConnectionLimit"/> is treated as signed out
/// here too, so a circuit left open on a locked session does not outlive the hour; the session itself stays locked, not
/// ended, and a page load goes to the unlock page. A locked session younger than that keeps its circuit, which gets nothing:
/// the gate refuses its requests and calls (and the classic page has left for <c>/account/unlock</c> at the lock).
/// </para>
/// <para>
/// A user who must set a new password first (roadmap 1.5, D14) opens no circuit (<c>MustChangePasswordMiddleware</c>), and one
/// that was open when another sign-in found it out ends here: that sign-in leaves the security stamp as it is. The page then
/// goes to the sign-in page, and the browser's session to <c>/account/set-password</c>.
/// </para>
/// </remarks>
public sealed class RevalidatingIdentityAuthenticationStateProvider(
    ILoggerFactory loggerFactory,
    IServiceScopeFactory scopeFactory,
    CircuitClientAddress circuit)
    : RevalidatingServerAuthenticationStateProvider(loggerFactory)
{
    protected override TimeSpan RevalidationInterval => ActiveUserSecurityStampValidator.ValidationInterval;

    /// <summary>CJIS SC-10: a network connection is closed after at most an hour of inactivity (D7).</summary>
    public static readonly TimeSpan IdleConnectionLimit = TimeSpan.FromMinutes(60);

    protected override async Task<bool> ValidateAuthenticationStateAsync(
        AuthenticationState authenticationState, CancellationToken cancellationToken)
    {
        // Runs on a timer, concurrently with the circuit's own work, so use a fresh scope
        // (and therefore a fresh AuthDbContext) rather than the circuit's.
        await using var scope = scopeFactory.CreateAsyncScope();
        // A row this check writes (the session expired or revoked) comes from the circuit, with its client's address, as
        // the circuit's own requests' rows do, not from background work.
        if (circuit.IsCircuit)
            scope.ServiceProvider.GetRequiredService<CircuitClientAddress>().Set(circuit.Value);
        var sessions = scope.ServiceProvider.GetRequiredService<SessionValidator>();
        // A circuit's user came through SessionStateMiddleware, which refuses a cookie with no session id, so a user with
        // none is not a browser's session: it is work the host runs as a user (the demo seeder sets one on its scope, and
        // this provider re-checks it every minute too). Its stamp is checked as before; it has no session to check.
        if (authenticationState.User.FindFirst(AuditClaims.SessionId) is { } sid)
        {
            var check = await sessions.CheckAsync(authenticationState.User, "CircuitRevalidation", cancellationToken);
            if (check.Status is not (SessionStatus.Open or SessionStatus.Locked))
                return false;

            // An open session is inside its idle limit (30 minutes at most), so only a locked one can have been idle for the
            // hour; its last activity is read uncached, so activity another process recorded counts (D7).
            if (check.Status == SessionStatus.Locked)
            {
                var store = scope.ServiceProvider.GetRequiredService<ISessionStore>();
                var time = scope.ServiceProvider.GetRequiredService<TimeProvider>();
                if (await store.ReadAsync(sid.Value, cancellationToken) is not { Ended: false } session
                    || time.GetUtcNow().UtcDateTime - session.LastActivityUtc >= IdleConnectionLimit)
                    return false;
            }
        }

        var signInManager = scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
        var user = await signInManager.ValidateSecurityStampAsync(authenticationState.User);
        if (user is not null && await signInManager.CanSignInAsync(user))
            return !await MustSetPasswordAsync(scope.ServiceProvider, signInManager, user);

        // The circuit becomes anonymous. A stamp that no longer matches may be only this circuit's: its user is the one from
        // the request that opened it, and the browser's cookie may have been issued again since, with the same session id
        // and the new stamp (an authenticator enrolled in another tab). The session's row is the cookie's, so it is left to
        // the cookie's own stamp check, which compares the stamp the cookie carries. An account that can no longer sign in
        // (deactivated, deleted, locked out) ends the session now, on the server too (roadmap 1.5, D1).
        var account = user ?? await signInManager.UserManager.GetUserAsync(authenticationState.User);
        if (account is null || !await signInManager.CanSignInAsync(account))
            await sessions.RevokeAsync(authenticationState.User, "CircuitRevalidation");
        return false;
    }

    /// <summary>
    /// What the check asks of the account itself, its security stamp and its session aside: that it can sign in and need not set a new
    /// password first. For work the host does as a user, which has no browser to sign in again (<see cref="DemoSeederSignIn"/>).
    /// </summary>
    internal static async Task<bool> MayStaySignedInAsync(
        IServiceProvider services, SignInManager<ApplicationUser> signInManager, ApplicationUser user) =>
        await signInManager.CanSignInAsync(user) && !await MustSetPasswordAsync(services, signInManager, user);

    /// <summary>As <c>MustChangePasswordMiddleware</c> decides for a request: by the account's reason, a demo account's aside (D16).</summary>
    private static async Task<bool> MustSetPasswordAsync(
        IServiceProvider services, SignInManager<ApplicationUser> signInManager, ApplicationUser user)
    {
        if (string.IsNullOrEmpty(user.PasswordChangeRequired))
            return false;
        var configuration = services.GetRequiredService<IConfiguration>();
        return PasswordChangeReasons.Applying(await signInManager.CreateUserPrincipalAsync(user), DemoSignIn.IsOffered(configuration),
            DemoUserMatching.ResolveDemoEmail(configuration[DemoUserMatching.LoginEmailConfigKey])) is not null;
    }
}
