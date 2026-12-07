using Modules.Records.UI.Services;

namespace Modules.Records.UI.Middleware;

/// <summary>
/// Waits for the MediatR requests still running in an HTTP request's DI scope before ASP.NET Core disposes the scope
/// (roadmap 1.6D), as <see cref="CircuitCloseHandler"/> does for a closing Blazor circuit. Placed right after
/// <c>UseStatusCodePagesWithReExecute</c>, it runs both in the request's own scope and in the scope the status page is
/// re-executed in, which <c>StatusCodePagesExtensions</c> disposes as soon as the re-execution returns.
/// </summary>
/// <remarks>
/// <para>
/// A prerendered page does not always wait for its components: the not-found page re-executed for a 404 returned while the layout's maintenance notice (<c>MaintenanceBanner</c>) was
/// still reading the agency's settings. The scope was then disposed with the records context it read through, and on
/// PostgreSQL the connection went back to the pool under the running reader. That was the start-up race the
/// PostgreSQL smoke and the crawl hit: "Cannot access a disposed context instance" in a split query, then other
/// requests failing on the poisoned connection ("another read operation is pending" on an <c>AgencyConfiguration</c>
/// read, an index out of range while iterating a query). It showed most right after a fresh start, when every first
/// query is slow.
/// </para>
/// <para>
/// When the pipeline completes, the scope's <see cref="CircuitRequests"/> is closed: a request sent from it after this
/// is refused as cancelled, which a component ignores. After an exception it is only waited on, not closed, because
/// the exception handler re-executes the error page in the same scope. That scope may already be closed: a 404's first
/// pass completed and closed it, and then the re-executed status page threw. The error page (<c>Pages/Error.cshtml</c>)
/// sends no request, so nothing is refused there; one that did would be. The wait is bounded by
/// <see cref="CircuitRequests.DrainTimeout"/>; it is not taken when nothing is running, which is every API request and
/// almost every page.
/// </para>
/// </remarks>
public sealed class RequestScopeDrainMiddleware(RequestDelegate next, ILogger<RequestScopeDrainMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        // The scope this invocation runs in: a re-executed status page replaces RequestServices for its own pass.
        var requests = context.RequestServices.GetService<CircuitRequests>();
        if (requests is null)
        {
            await next(context);
            return;
        }

        try
        {
            await next(context);
        }
        catch
        {
            await WaitAsync(requests, close: false);
            throw;
        }

        await WaitAsync(requests, close: true);
    }

    private async Task WaitAsync(CircuitRequests requests, bool close)
    {
        var drained = close
            ? await requests.CloseAsync(CircuitRequests.DrainTimeout)
            : await requests.IdleAsync(CircuitRequests.DrainTimeout);
        if (!drained)
        {
            logger.LogWarning(
                "A finished HTTP request still had {Count} request(s) running in its scope after {Timeout}; the scope is disposed under them.",
                requests.Running, CircuitRequests.DrainTimeout);
        }
    }
}
