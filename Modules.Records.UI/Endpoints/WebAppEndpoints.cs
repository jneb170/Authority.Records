using Microsoft.Net.Http.Headers;

namespace Modules.Records.UI.Endpoints;

/// <summary>
/// The React front end (<c>web/</c>, Documents/specs/frontend-shell.md), built by Vite into <c>wwwroot/app/</c> and
/// served at <see cref="BasePath"/> beside the Blazor pages. Its hashed scripts, styles and fonts are ordinary static
/// web assets (<c>MapStaticAssets</c>); every other path under it is a client route and gets the app's
/// <c>index.html</c>, which then calls the API.
/// </summary>
/// <remarks>
/// The page itself holds no data, so it is anonymous; the API decides who sees what. It is served
/// <c>no-store</c> so a deploy is picked up on the next load and a signed-out browser's Back button cannot restore
/// a page with records on it from the back/forward cache. Client routes never contain a dot: <c>:nonfile</c> leaves
/// paths that look like files (a missing chunk) to the 404 handling. Without a front-end build
/// (<c>wwwroot/app/index.html</c> missing) <see cref="BasePath"/> is a 404, which is also where a demo sign-in lands
/// (<c>LoginModel.DemoLandingUrl</c>); nothing else changes.
/// </remarks>
public static class WebAppEndpoints
{
    public const string BasePath = "/app";

    /// <summary>
    /// Where signing in lands when no page was asked for (roadmap 3.11 PR 11): the React app sends the person on from here to their
    /// starting screen, which is its home (<c>/app/</c>) unless they, their role or their agency chose another.
    /// </summary>
    public const string StartPath = BasePath + "/start";

    /// <summary>
    /// <c>/app/index.html</c> asked for by name is a static asset (<c>:nonfile</c> leaves it to <c>MapStaticAssets</c>),
    /// which would be cacheable. It gets the same <c>no-store</c> as the fallback. Call before the static files.
    /// </summary>
    public static IApplicationBuilder UseWebAppIndexNoStore(this IApplicationBuilder app) =>
        app.Use((context, next) =>
        {
            if (context.Request.Path.Equals(BasePath + "/index.html", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers[HeaderNames.CacheControl] = "no-store";
                    context.Response.Headers.Remove(HeaderNames.ETag);
                    context.Response.Headers.Remove(HeaderNames.LastModified);
                    return Task.CompletedTask;
                });
            }
            return next(context);
        });

    public static IEndpointRouteBuilder MapWebApp(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapFallbackToFile(BasePath + "/{**path:nonfile}", "app/index.html", new StaticFileOptions
        {
            OnPrepareResponse = context =>
            {
                context.Context.Response.Headers[HeaderNames.CacheControl] = "no-store";
                context.Context.Response.Headers.Remove(HeaderNames.ETag);
                context.Context.Response.Headers.Remove(HeaderNames.LastModified);
            },
        });
        return endpoints;
    }
}
