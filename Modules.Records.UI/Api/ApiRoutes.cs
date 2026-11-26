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
    public const string OpenApiDocumentPattern = Root + "/{documentName}/openapi.json";

    public const string OpenApiDocument = V1 + "/openapi.json";

    /// <summary>The sign-in routes a session that has not passed a second factor may still use.</summary>
    public const string Auth = V1 + "/auth";

    public static bool IsApiRequest(HttpContext? context) =>
        context is not null && context.Request.Path.StartsWithSegments(Root, StringComparison.OrdinalIgnoreCase);
}
