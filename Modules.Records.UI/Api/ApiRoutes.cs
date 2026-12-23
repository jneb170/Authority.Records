namespace Modules.Records.UI.Api;

/// <summary>
/// Where the HTTP API lives (roadmap 1.25): a versioned route group in this host, so the API and the app share
/// one origin and the Identity cookie (see <c>Documents/frontend-stack-decision.md</c>). A breaking change gets a
/// new version group beside this one; the old group keeps working until its clients have moved.
/// </summary>
public static class ApiRoutes
{
    /// <summary>Every API route starts with this. Requests under it get JSON problem details, never a page or a redirect.</summary>
    public const string Root = "/api";

    public const string V1 = Root + "/v1";

    public const string DocumentName = "v1";

    /// <summary>The OpenAPI document, e.g. <c>/api/v1/openapi.json</c>.</summary>
    public const string OpenApiDocumentPattern = Root + @"/{documentName:regex(^v1\z)}/openapi.json";

    public const string OpenApiDocument = V1 + "/openapi.json";

    /// <summary>The sign-in routes a session that has not passed a second factor may still use.</summary>
    public const string Auth = V1 + "/auth";

    /// <summary>
    /// The routes outside systems call with a key (roadmap 1G.0, D25), under the version like the rest but with nothing of a
    /// signed-in person's session on them (<see cref="Systems.SystemsApi"/>).
    /// </summary>
    public const string Systems = V1 + "/systems";

    /// <summary>
    /// A request on the systems routes. It is an API request too (<see cref="IsApiRequest"/>), so whatever asks that one also
    /// has an answer for a caller who is no person: <c>SystemsRequestCoverageTests</c> lists each and what it does.
    /// </summary>
    public static bool IsSystemsRequest(HttpContext? context) => context is not null && IsSystemsPath(context.Request.Path);

    public static bool IsSystemsPath(PathString path) => path.StartsWithSegments(Systems, StringComparison.OrdinalIgnoreCase);

    public static bool IsApiRequest(HttpContext? context) =>
        context is not null && context.Request.Path.StartsWithSegments(Root, StringComparison.OrdinalIgnoreCase);
}
