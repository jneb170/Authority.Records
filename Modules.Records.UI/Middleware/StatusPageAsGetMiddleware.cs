using Microsoft.AspNetCore.Diagnostics;

namespace Modules.Records.UI.Middleware;

/// <summary>
/// Renders a re-executed status page (UseStatusCodePagesWithReExecute) as a GET, whatever the method of
/// the request that failed. A form posted to an address with no endpoint was re-executed as a POST to
/// the not-found page, a component endpoint, which then asked for an antiforgery token and answered 400
/// instead of 404; a POST without a form body made it read a form that was not there and answer 500. The
/// status page only shows a message, so it has nothing to do with the posted body. The request's own
/// method is put back afterwards. Exceptions re-executed to /Error are left alone (Pages/Error.cshtml
/// handles any method).
/// </summary>
public sealed class StatusPageAsGetMiddleware
{
    private readonly RequestDelegate _next;

    public StatusPageAsGetMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var method = context.Request.Method;
        if (context.Features.Get<IStatusCodeReExecuteFeature>() is null
            || HttpMethods.IsGet(method)
            || HttpMethods.IsHead(method))
        {
            await _next(context);
            return;
        }

        context.Request.Method = HttpMethods.Get;
        try
        {
            await _next(context);
        }
        finally
        {
            context.Request.Method = method;
        }
    }
}
