using Microsoft.AspNetCore.Diagnostics;

namespace Modules.Records.UI.Api;

/// <summary>
/// Runs for requests under <see cref="ApiRoutes.Root"/> only, outside everything else in the API's part of the
/// pipeline. It turns what the MediatR pipeline throws into problem details (<see cref="ApiProblems"/>), turns
/// anything unexpected into a bare 500 that names no exception, and gives every other error status that arrived
/// without a body (a challenge, a forbid, an unknown route) a problem body too. Every API response is <c>no-store</c>.
/// </summary>
/// <remarks>
/// The app's status code pages re-execute empty error responses to the HTML error and not-found pages, and its
/// exception handler renders <c>/Error</c>; neither suits an API client, so this switches the first off for the
/// request and handles exceptions before the second sees them. Development's exception page never shows either.
/// </remarks>
public sealed class ApiErrorMiddleware(RequestDelegate next, ILogger<ApiErrorMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Features.Get<IStatusCodePagesFeature>() is { } statusPages)
            statusPages.Enabled = false;

        // API responses carry records (criminal justice information): never kept by a browser or proxy cache.
        context.Response.OnStarting(() =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Task.CompletedTask;
        });

        try
        {
            await next(context);
        }
        catch (Exception exception) when (!context.Response.HasStarted && !IsAbort(exception, context))
        {
            var problem = ApiProblems.ForException(exception);
            if (problem is null)
            {
                logger.LogError(exception, "API request {Method} {Path} failed.", context.Request.Method, context.Request.Path);
                problem = ApiProblems.ServerError();
            }
            else if (ApiProblems.LoggedOnlyCode(exception) is { } hidden)
            {
                // Answered as not found, so the client cannot tell it from a missing id; the log keeps why (roadmap 1.8, D12).
                logger.LogInformation("API request {Method} {Path} was answered as not found ({Code}).",
                    context.Request.Method, context.Request.Path, hidden);
            }

            problem = ApiProblems.WithPart(problem, exception);
            context.Response.Clear();
            // A limit that says when to try again says it in the header too, as the sign-in limiter does (RFC 9110).
            if (exception is Modules.Records.Application.Common.Exceptions.AuditLookupLimitExceededException { RetryAfter: { } wait })
                context.Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            await problem.ExecuteAsync(context);
            return;
        }

        if (context.Response.StatusCode >= 400
            && !context.Response.HasStarted
            && context.Response.ContentLength is null
            && string.IsNullOrEmpty(context.Response.ContentType))
        {
            await ApiProblems.ForStatus(context.Response.StatusCode).ExecuteAsync(context);
        }
    }

    // A client that hung up has nobody to tell; let the server log it as it does any aborted request.
    private static bool IsAbort(Exception exception, HttpContext context) =>
        exception is OperationCanceledException && context.RequestAborted.IsCancellationRequested;
}
