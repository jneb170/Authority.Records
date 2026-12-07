using MediatR;
using Microsoft.AspNetCore.Authorization;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Mugshots;
using Modules.Records.Application.Mugshots.Queries.GetMugshotContent;

namespace Modules.Records.UI.Endpoints;

/// <summary>
/// Serves mugshot images to agency staff, the same roles <see cref="GetMugshotContentQuery"/>
/// requires, so a user without one gets a 403 here rather than an error from the pipeline;
/// tenant isolation comes from the query filters behind
/// <see cref="GetMugshotContentQuery"/>, so another jurisdiction's mugshot is a 404.
/// </summary>
public static class MugshotEndpoints
{
    public static IEndpointConventionBuilder MapMugshotEndpoints(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet(MugshotUrls.RouteTemplate, GetMugshotAsync)
            .RequireAuthorization(new AuthorizeAttribute { Policy = Permissions.RecordsRead });

    /// <summary>
    /// Mugshots used to be written to <c>wwwroot/uploads</c> and served as public static
    /// files. They now live outside the web root, but refuse the old path outright in case
    /// files remain there (e.g. a development checkout). Must run before static files.
    /// </summary>
    public static IApplicationBuilder BlockLegacyUploadPaths(this IApplicationBuilder app) =>
        app.Use((context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/uploads", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            }

            return next(context);
        });

    private static async Task<IResult> GetMugshotAsync(
        Guid id,
        ISender sender,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        MugshotContent? mugshot;
        try
        {
            mugshot = await sender.Send(new GetMugshotContentQuery(id), cancellationToken);
        }
        catch (AuditUnavailableException)
        {
            // The view could not be audited, so the image is refused (roadmap 1.4): a 503 the browser may retry, as the
            // API answers audit-unavailable, not a 500.
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        if (mugshot is null)
            return Results.NotFound();

        // Never cached, not even by the browser: nothing of a record stays on a shared computer after sign-out, and a
        // revoked user sees no image again (roadmap 1.5, D24).
        httpContext.Response.Headers.CacheControl = "no-store";
        httpContext.Response.Headers.XContentTypeOptions = "nosniff";

        // Results.File disposes the stream once the response is written.
        return Results.File(mugshot.Content, mugshot.ContentType);
    }
}
