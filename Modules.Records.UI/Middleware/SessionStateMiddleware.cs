using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.StaticAssets;
using Modules.Records.UI.Api;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Middleware;

/// <summary>
/// Checks every signed-in request against the server's record of its session (roadmap 1.5, D1, D2, D5): a cookie whose
/// session has ended, has no record, has no id, or has reached its absolute limit is rejected, deleted, and the request
/// goes on as anonymous. A page then works as for anyone signed out (the sign-in page included); an API call that needs a
/// user gets 401 <c>unauthenticated</c>; a Blazor circuit is not opened for the session.
/// </summary>
/// <remarks>
/// <para>
/// Runs after authentication and before <see cref="MfaEnforcementMiddleware"/>. The cookie is deleted through the cookie
/// handler, not <see cref="SignInManager{TUser}.SignOutAsync"/>, which would write a sign-out row for each request that
/// sends it; <see cref="SessionValidator"/> writes the session's one end row (D21). It is not deleted for a session that ended because
/// a visitor of the public demo changed role: the browser holds the new session's cookie, of the same name, by the time the answer
/// arrives (<see cref="SessionCheck.CookieIsAnothers"/>). Nor is it issued again (<see cref="ActiveUserSecurityStampValidator"/>).
/// </para>
/// <para>
/// A session locked for inactivity (PR 3a, D5) is answered only <see cref="AllowedWhileLocked"/>: the session status,
/// re-authentication, the antiforgery token and sign-out under the API, the unlock, sign-out, access-denied and error pages,
/// and static files. Any other page load, the sign-in page included, goes to <c>/account/unlock</c>; the API answers 401
/// <c>session-locked</c> (before anything else, <c>agency-changed</c> included); and every <c>/_blazor</c> request, a new
/// circuit's or a reconnect's, is refused, so a locked classic page has nothing left to talk to (the owner's ruling on #655).
/// </para>
/// <para>
/// A page the user opened (a navigation carrying <c>Sec-Fetch-User: ?1</c>, not a prefetch) in an open session is activity
/// (D4), recorded after the lock was decided, in one conditional update, so a reload after the limit locks rather than
/// counts. Nothing else a request does is activity: <c>POST /api/v1/auth/session/activity</c> reports the user's input.
/// </para>
/// <para>
/// An open or locked session's request gets the agency it works in (classic B0, D4): <see cref="ActiveAgencySwitcher.ResolveAsync"/>
/// answers it from the session just read, checked against the account's agencies now, and it goes on the request as
/// <see cref="ActiveAgencyFeature"/>, which <see cref="HttpTenantProvider"/> reads. A locked session needs it too: the unlock
/// page and its rows. A Super user's request gets none.
/// </para>
/// </remarks>
public sealed class SessionStateMiddleware(RequestDelegate next)
{
    /// <summary>Where a locked session's page loads go.</summary>
    public const string UnlockPath = "/account/unlock";

    /// <summary>Paths a locked session may reach, each with what lies under it (D5).</summary>
    private static readonly string[] AllowedWhileLockedPrefixes =
    [
        UnlockPath,
        "/account/logout",
        "/account/access-denied",
        "/error",
    ];

    /// <summary>API routes a locked session may reach, exactly: <c>session/activity</c> under the status is not one (D5).</summary>
    private static readonly string[] AllowedWhileLockedApi =
    [
        AuthApiEndpoints.SessionPath,
        AuthApiEndpoints.ReauthenticatePath,
        ApiRoutes.Auth + "/antiforgery",
        ApiRoutes.Auth + "/sign-out",
    ];

    public async Task InvokeAsync(
        HttpContext context, SessionValidator sessions, ActiveAgencySwitcher agencies, ISessionStore store, TimeProvider time)
    {
        if (context.User.Identity?.IsAuthenticated == true)
        {
            var check = await sessions.CheckAsync(context.User, "SessionState", context.RequestAborted);
            if (check.Session is not { } session)
            {
                if (!check.CookieIsAnothers)
                    await context.SignOutAsync(IdentityConstants.ApplicationScheme);
                // Setting the user also clears the authentication result the authorization middleware would otherwise reuse.
                context.User = new ClaimsPrincipal(new ClaimsIdentity());
            }
            else
            {
                if (await agencies.ResolveAsync(context.User, session, "SessionState") is { } active)
                    context.Features.Set<ActiveAgencyFeature>(active);

                if (check.Status == SessionStatus.Locked)
                {
                    if (!AllowedWhileLocked(context))
                    {
                        await RefuseLockedAsync(context);
                        return;
                    }
                }
                else if (IsUserOpenedPage(context.Request))
                {
                    // Not the request's token: the page is on its way either way.
                    await store.RecordActivityAsync(session.Id, time.GetUtcNow().UtcDateTime - check.IdleLock, CancellationToken.None);
                }
            }
        }

        await next(context);
    }

    /// <summary>Whether a locked session may make this request (D5).</summary>
    public static bool AllowedWhileLocked(HttpContext context)
    {
        // Stylesheets, scripts and images are public (anonymous visitors get them too) and the unlock page needs them.
        // MapStaticAssets serves them as endpoints, after this middleware.
        if (context.GetEndpoint()?.Metadata.GetMetadata<StaticAssetDescriptor>() is not null)
            return true;

        var path = context.Request.Path;
        if (ApiRoutes.IsApiRequest(context))
            return AllowedWhileLockedApi.Any(p => path.Equals(p, StringComparison.OrdinalIgnoreCase));
        return AllowedWhileLockedPrefixes.Any(p => path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase));
    }

    private static Task RefuseLockedAsync(HttpContext context)
    {
        if (ApiRoutes.IsApiRequest(context))
            return ApiProblems.SessionLocked().ExecuteAsync(context);

        var request = context.Request;
        if (request.Path.StartsWithSegments("/_blazor"))
        {
            // A circuit's negotiation, connection or reconnect: nothing reaches a locked page (#655). The page itself has
            // already left for the unlock page, or leaves when it next loads.
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        }

        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
        {
            var returnUrl = request.PathBase + request.Path + request.QueryString;
            context.Response.Redirect($"{UnlockPath}?returnUrl={Uri.EscapeDataString(returnUrl)}");
        }
        else
        {
            // A form posted from a page shown before the lock: nothing it sent is used.
            context.Response.StatusCode = StatusCodes.Status303SeeOther;
            context.Response.Headers.Location = UnlockPath;
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// A page the user opened (D4): a top-level navigation the user made (<c>Sec-Fetch-User: ?1</c>, which browsers send only
    /// for a navigation a user activated), not a prefetch or prerender, and not the API.
    /// </summary>
    public static bool IsUserOpenedPage(HttpRequest request) =>
        HttpMethods.IsGet(request.Method)
        && request.Headers["Sec-Fetch-User"] == "?1"
        && request.Headers["Sec-Fetch-Mode"] == "navigate"
        && !IsPrefetch(request)
        && !ApiRoutes.IsApiRequest(request.HttpContext);

    private static bool IsPrefetch(HttpRequest request) =>
        request.Headers["Sec-Purpose"].Any(v => v?.Contains("prefetch", StringComparison.OrdinalIgnoreCase) == true)
        || request.Headers["Purpose"].Any(v => v?.Contains("prefetch", StringComparison.OrdinalIgnoreCase) == true);
}
