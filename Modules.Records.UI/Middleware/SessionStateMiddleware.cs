using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Middleware;

/// <summary>
/// Checks every signed-in request against the server's record of its session (roadmap 1.5, D1, D2): a cookie whose
/// session has ended, has no record, has no id, or has reached its absolute limit is rejected, deleted, and the request
/// goes on as anonymous. A page then works as for anyone signed out (the sign-in page included); an API call that needs a
/// user gets 401 <c>unauthenticated</c>; a Blazor circuit is not opened for the session.
/// </summary>
/// <remarks>
/// <para>
/// Runs after authentication and before <see cref="MfaEnforcementMiddleware"/>. The cookie is deleted through the cookie
/// handler, not <see cref="SignInManager{TUser}.SignOutAsync"/>, which would write a sign-out row for each request that
/// sends it; <see cref="SessionValidator"/> writes the session's one end row (D21). Signing out through the handler also
/// stops it re-issuing a sliding cookie for the rejected ticket when the response starts.
/// </para>
/// <para>
/// An open session's request gets the agency it works in (classic B0, D4): <see cref="ActiveAgencySwitcher.ResolveAsync"/>
/// answers it from the session just read, checked against the account's agencies now, and it goes on the request as
/// <see cref="ActiveAgencyFeature"/>, which <see cref="HttpTenantProvider"/> reads. A Super user's request gets none.
/// </para>
/// </remarks>
public sealed class SessionStateMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, SessionValidator sessions, ActiveAgencySwitcher agencies)
    {
        if (context.User.Identity?.IsAuthenticated == true)
        {
            var session = await sessions.OpenSessionAsync(context.User, "SessionState", context.RequestAborted);
            if (session is null)
            {
                await context.SignOutAsync(IdentityConstants.ApplicationScheme);
                // Setting the user also clears the authentication result the authorization middleware would otherwise reuse.
                context.User = new ClaimsPrincipal(new ClaimsIdentity());
            }
            else if (await agencies.ResolveAsync(context.User, session, "SessionState") is { } active)
            {
                context.Features.Set<ActiveAgencyFeature>(active);
            }
        }

        await next(context);
    }
}
