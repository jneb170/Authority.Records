using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Identity;
using Modules.Records.Application.Abstractions.Audit;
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
/// </remarks>
public sealed class RevalidatingIdentityAuthenticationStateProvider(
    ILoggerFactory loggerFactory,
    IServiceScopeFactory scopeFactory,
    CircuitClientAddress circuit)
    : RevalidatingServerAuthenticationStateProvider(loggerFactory)
{
    protected override TimeSpan RevalidationInterval => ActiveUserSecurityStampValidator.ValidationInterval;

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
        if (authenticationState.User.FindFirst(AuditClaims.SessionId) is not null
            && !await sessions.IsOpenAsync(authenticationState.User, "CircuitRevalidation", cancellationToken))
            return false;

        var signInManager = scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
        var user = await signInManager.ValidateSecurityStampAsync(authenticationState.User);
        if (user is not null && await signInManager.CanSignInAsync(user))
            return true;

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
}
