using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Extensions.Primitives;

namespace Modules.Records.UI.Api;

/// <summary>
/// CSRF protection for the API. The API is authenticated by the same cookie as the web app, which a browser sends
/// on any request to the site, so every unsafe method (POST, PUT, PATCH, DELETE) must also carry the antiforgery
/// request token in the <c>RequestVerificationToken</c> header. A page on another site can make the browser send
/// the cookie but cannot read the token. Sign-in is covered too, so another site cannot sign a visitor in to an
/// account of its choosing.
/// </summary>
/// <remarks>
/// The client gets the token from <c>GET /api/v1/auth/antiforgery</c> and keeps it in memory, never in browser
/// storage. The token is bound to the signed-in user, so it is fetched again after signing in or out. The cookie
/// half of the pair is HttpOnly. The same-site cookie and the JSON-only bodies are a second line of defence, not
/// the only one.
/// <para>The token is taken from the header only. A request without it is refused before the framework is asked,
/// which would otherwise read a form body in full looking for a form field (roadmap 1.8, A5): an upload of 100 MB
/// with no token is refused before a byte of it is read.</para>
/// </remarks>
public sealed class ApiAntiforgeryFilter(IAntiforgery antiforgery) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (!IsSafe(http.Request.Method))
        {
            if (StringValues.IsNullOrEmpty(http.Request.Headers[AntiforgeryHeader.Name]))
                return Refused();
            try
            {
                await antiforgery.ValidateRequestAsync(http);
            }
            catch (AntiforgeryValidationException)
            {
                return Refused();
            }
        }

        return await next(context);
    }

    private static IResult Refused() =>
        ApiProblems.Problem(StatusCodes.Status400BadRequest, ApiProblems.AntiforgeryCode,
            "Antiforgery token missing or invalid",
            $"Send the token from GET {ApiRoutes.Auth}/antiforgery in the {AntiforgeryHeader.Name} header. " +
            "Fetch a new one after signing in or out.");

    private static bool IsSafe(string method) =>
        HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method);
}

/// <summary>The header the antiforgery request token travels in (the ASP.NET Core default, set explicitly here).</summary>
public static class AntiforgeryHeader
{
    public const string Name = "RequestVerificationToken";
}
