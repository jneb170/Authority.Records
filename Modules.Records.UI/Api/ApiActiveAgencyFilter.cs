namespace Modules.Records.UI.Api;

/// <summary>
/// A page states the agency it was loaded for, and the server refuses a request that disagrees (classic B0, D12). The
/// React app sends <see cref="HeaderName"/> with the agency <c>GET /api/v1/auth/me</c> gave it on every request; when the
/// session has since moved to another agency (another tab switched), the request is refused before anything runs with
/// 409 <c>agency-changed</c>, so a form left open in one agency never saves into another.
/// </summary>
/// <remarks>
/// <para>
/// The header is an assertion, never a choice: the agency comes from the session alone
/// (<see cref="ActiveAgencyFeature"/>), and a header can only cause a refusal, so a forged one gains nothing. It is
/// optional on safe methods. On an unsafe one (POST, PUT, PATCH, DELETE) it is required when the account may work in more
/// than one agency (400 <c>bad-request</c> without it), so a client that does not send it cannot write into an agency it
/// did not mean; a one-agency account's clients need not send it.
/// </para>
/// <para>
/// Runs ahead of <see cref="ApiAntiforgeryFilter"/>, so a stale page gets this code, which a client never replays, rather
/// than <c>antiforgery</c>, which it answers by fetching a token and sending the request again (D13). The
/// <c>/auth/*</c> routes are exempt: signing out and the switch itself must work from any page.
/// </para>
/// </remarks>
public sealed class ApiActiveAgencyFilter : IEndpointFilter
{
    /// <summary>The header a page states its agency in.</summary>
    public const string HeaderName = "X-Active-Agency";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (http.Request.Path.StartsWithSegments(ApiRoutes.Auth, StringComparison.OrdinalIgnoreCase))
            return await next(context);

        var active = http.Features.Get<ActiveAgencyFeature>();
        var stated = http.Request.Headers[HeaderName];
        if (stated.Count == 0)
        {
            if (!IsSafe(http.Request.Method) && active is { Agencies.Count: > 1 })
            {
                return ApiProblems.Problem(StatusCodes.Status400BadRequest, ApiProblems.BadRequestCode, "Agency not stated",
                    $"This account works in more than one agency: send the agency the page was loaded for (agencyId from GET {ApiRoutes.Auth}/me) in the {HeaderName} header.");
            }
            return await next(context);
        }

        if (stated.Count > 1 || !Guid.TryParse(stated[0], out var agencyId))
        {
            return ApiProblems.Problem(StatusCodes.Status400BadRequest, ApiProblems.BadRequestCode, "Agency not readable",
                $"Send one agency id in the {HeaderName} header.");
        }

        if (active is null || agencyId != active.AgencyId)
        {
            return ApiProblems.Problem(StatusCodes.Status409Conflict, ApiProblems.AgencyChangedCode, "Agency changed",
                "This session now works in another agency than the one this page was loaded for, so nothing was done. Reload to continue in the session's agency, or switch back first.");
        }

        return await next(context);
    }

    private static bool IsSafe(string method) =>
        HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method);
}
