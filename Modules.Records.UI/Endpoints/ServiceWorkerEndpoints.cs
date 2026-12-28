using System.Reflection;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Modules.Records.UI.Endpoints;

/// <summary>
/// The service worker of the React app and the few files beside it (roadmap 3.10, <c>Documents/specs/3.10-offline-mode.md</c>, D1 and
/// D4). They are the front end's own build (<c>web/src/offline/worker.ts</c>, <c>web/public/offline/</c>), in <c>wwwroot/app/offline/</c>,
/// and are served only while <see cref="OfflineOptions.Trial"/> is on.
/// <list type="bullet">
/// <item><see cref="WorkerPath"/>: switched on, the worker that keeps the app's files on the device. Switched off, one that removes
/// itself and those files (<c>removing-worker.js</c>), so a device that has a worker loses it the next time it opens the app.</item>
/// <item><see cref="TrialPath"/>: what the trial page asks first, to learn whether the trial is on. 404 when it is off.</item>
/// <item>Everything else under <see cref="FilesPath"/> (the web app manifest, its icons): an ordinary static file while the switch is
/// on, 404 when it is off.</item>
/// </list>
/// </summary>
/// <remarks>
/// Middleware, before the static files and before anything that looks at the session, rather than a mapped endpoint: a browser asks
/// for its worker again by itself, with the cookie it has, and a session that is locked or owes a second factor is sent to an account
/// page by the middlewares behind this one. A worker script that answers with a redirect is refused by the browser, which would leave
/// the old worker in place on just the device that has to lose it. Nothing here depends on who asks, and no answer names anybody.
/// </remarks>
public static class ServiceWorkerEndpoints
{
    /// <summary>Its folder is its scope: the worker sees the requests of the app's pages, and no other page of the site.</summary>
    public const string WorkerPath = WebAppEndpoints.BasePath + "/sw.js";

    public const string FilesPath = WebAppEndpoints.BasePath + "/offline";
    public const string TrialPath = FilesPath + "/trial.json";

    /// <summary>
    /// The worker as the front end's build wrote it, served only as <see cref="WorkerPath"/>. The static files know it by more names
    /// (compressed, and with a fingerprint, cached for a year), so everything that begins with <see cref="WorkerFiles"/> is refused.
    /// </summary>
    internal const string BuiltWorkerPath = WorkerFiles + "js";

    private const string WorkerFiles = FilesPath + "/worker.";

    /// <summary>The worker that removes itself, held in the assembly: it must be there even where the front end's build is not.</summary>
    internal static string RemovingWorker { get; } = ReadRemovingWorker();

    /// <summary>What <see cref="TrialPath"/> answers: the commit the host runs, as <c>GET /health</c> names it.</summary>
    public sealed record TrialStatus(string? Revision);

    /// <summary>Call before the static files.</summary>
    public static IApplicationBuilder UseServiceWorker(this IApplicationBuilder app)
    {
        var trial = app.ApplicationServices.GetRequiredService<IOptions<OfflineOptions>>().Value.Trial;
        var status = new TrialStatus(app.ApplicationServices.GetRequiredService<IConfiguration>()[HealthEndpoints.RevisionConfigKey]);
        var files = app.ApplicationServices.GetRequiredService<IWebHostEnvironment>().WebRootFileProvider;

        return app.Use(async (context, next) =>
        {
            var path = SingleSlashes(context.Request.Path);
            if (path.Equals(WorkerPath, StringComparison.OrdinalIgnoreCase))
            {
                if (ReadsOnly(context))
                    await WriteWorkerAsync(context, trial ? files.GetFileInfo(BuiltWorkerPath) : null);
            }
            else if (!path.StartsWithSegments(FilesPath, StringComparison.OrdinalIgnoreCase))
            {
                await next(context);
            }
            else if (!trial || path.Value!.StartsWith(WorkerFiles, StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
            }
            else if (path.Equals(TrialPath, StringComparison.OrdinalIgnoreCase))
            {
                if (ReadsOnly(context))
                {
                    context.Response.Headers[HeaderNames.CacheControl] = "no-store";
                    await context.Response.WriteAsJsonAsync(status, context.RequestAborted);
                }
            }
            else
            {
                await next(context);
            }
        });
    }

    /// <summary>The path as the static files behind this read it: to them <c>/app//offline</c> is the same folder.</summary>
    private static PathString SingleSlashes(PathString path)
    {
        var value = path.Value;
        if (value is null || !value.Contains("//", StringComparison.Ordinal))
            return path;
        while (value.Contains("//", StringComparison.Ordinal))
            value = value.Replace("//", "/", StringComparison.Ordinal);
        return new PathString(value);
    }

    private static bool ReadsOnly(HttpContext context)
    {
        if (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
            return true;
        context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
        context.Response.Headers[HeaderNames.Allow] = "GET, HEAD";
        return false;
    }

    /// <summary>
    /// <c>no-cache</c>: the browser asks the server each time it looks for a new worker, so neither switching off nor a new build waits
    /// for a cached copy to age. Without a front end's build there is no app to keep, and the worker removes itself.
    /// </summary>
    private static async Task WriteWorkerAsync(HttpContext context, Microsoft.Extensions.FileProviders.IFileInfo? built)
    {
        context.Response.ContentType = "text/javascript; charset=utf-8";
        context.Response.Headers[HeaderNames.CacheControl] = "no-cache";
        if (built is { Exists: true })
            await context.Response.SendFileAsync(built, context.RequestAborted);
        else
            await context.Response.WriteAsync(RemovingWorker, context.RequestAborted);
    }

    private static string ReadRemovingWorker()
    {
        const string name = "Modules.Records.UI.Endpoints.removing-worker.js";
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
                           ?? throw new InvalidOperationException($"The assembly does not hold {name}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
