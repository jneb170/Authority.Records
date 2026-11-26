using Microsoft.AspNetCore.Antiforgery;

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
/// </remarks>
public sealed class ApiAntiforgeryFilter(IAntiforgery antiforgery) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (!IsSafe(http.Request.Method))
        {
            try
            {
                await antiforgery.ValidateRequestAsync(http);
            }
            catch (AntiforgeryValidationException)
            {
                return ApiProblems.Problem(StatusCodes.Status400BadRequest, ApiProblems.AntiforgeryCode,
                    "Antiforgery token missing or invalid",
                    $"Send the token from GET {ApiRoutes.Auth}/antiforgery in the {AntiforgeryHeader.Name} header. " +
                    "Fetch a new one after signing in or out.");
            }
        }

        return await next(context);
    }

    private static bool IsSafe(string method) =>
        HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method);
}

/// <summary>The header the antiforgery request token travels in (the ASP.NET Core default, set explicitly here).</summary>
public static class AntiforgeryHeader
{
    public const string Name = "RequestVerificationToken";
}
