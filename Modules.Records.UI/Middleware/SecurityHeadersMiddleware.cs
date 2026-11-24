using Microsoft.Extensions.Options;

namespace Modules.Records.UI.Middleware;

/// <summary>
/// Adds browser security headers to every response (issue #133). HSTS is not set here: the app
/// sits behind Caddy and sees plain HTTP, so <c>UseHsts</c> never fires; Caddy adds it instead
/// (<c>deploy/aws/Caddyfile</c>).
/// </summary>
public sealed class SecurityHeadersMiddleware
{
    /// <summary>
    /// The policy for HTML documents.
    /// <list type="bullet">
    /// <item>Scripts, styles and fonts come from this site (Bootstrap is self-hosted under
    /// <c>wwwroot/lib</c>). No inline scripts and no <c>eval</c>; Blazor Server needs neither.</item>
    /// <item><c>style-src 'unsafe-inline'</c> is needed for <c>style</c> attributes, which the
    /// Razor markup and Blazor's own reconnect UI use.</item>
    /// <item><c>img-src data:</c> covers Bootstrap's embedded SVG icons and the MFA QR code.</item>
    /// <item><c>connect-src 'self'</c> covers the Blazor Server websocket (CSP Level 3 matches
    /// same-host <c>wss:</c> against <c>'self'</c>).</item>
    /// <item><c>frame-src 'self'</c> is for the PDF print frames.</item>
    /// <item>The Google hosts, and <c>blob:</c> and <c>data:</c> for scripts, workers and fetches, follow
    /// Google's allowlist for the Maps JavaScript API and Places Autocomplete, which load only when a
    /// jurisdiction has a Maps API key.</item>
    /// </list>
    /// </summary>
    public const string DefaultContentSecurityPolicy =
        "default-src 'self'; " +
        "base-uri 'self'; " +
        "object-src 'none'; " +
        "frame-ancestors 'self'; " +
        "form-action 'self'; " +
        "script-src 'self' https://*.googleapis.com https://*.gstatic.com https://*.google.com https://*.ggpht.com https://*.googleusercontent.com blob:; " +
        "style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; " +
        "img-src 'self' data: blob: https://*.googleapis.com https://*.gstatic.com https://*.google.com https://*.googleusercontent.com https://*.ggpht.com; " +
        "font-src 'self' https://fonts.gstatic.com; " +
        "connect-src 'self' https://*.googleapis.com https://*.google.com https://*.gstatic.com data: blob:; " +
        "frame-src 'self' https://*.google.com; " +
        "worker-src 'self' blob:";

    /// <summary>
    /// Development only: Visual Studio and <c>dotnet watch</c> inject a browser-refresh script that
    /// opens a websocket to localhost on another port, which <c>'self'</c> does not match.
    /// </summary>
    internal const string DevelopmentConnectSources = " ws://localhost:* wss://localhost:*";

    /// <summary>
    /// The app uses no camera, microphone, location or payment APIs. A feature that needs one
    /// (for example a licence barcode scan with the camera) has to relax this.
    /// </summary>
    public const string PermissionsPolicy = "camera=(), microphone=(), geolocation=(), payment=(), usb=()";

    public const string ReferrerPolicy = "strict-origin-when-cross-origin";

    private readonly RequestDelegate _next;
    private readonly string _policy;
    private readonly string _policyHeaderName;

    public SecurityHeadersMiddleware(
        RequestDelegate next,
        IOptions<SecurityHeadersOptions> options,
        IWebHostEnvironment environment)
    {
        _next = next;
        var configured = options.Value.ContentSecurityPolicy;
        var policy = string.IsNullOrWhiteSpace(configured) ? DefaultContentSecurityPolicy : configured.Trim();
        if (environment.IsDevelopment())
            policy = AddDevelopmentConnectSources(policy);
        _policy = policy;
        _policyHeaderName = options.Value.ContentSecurityPolicyReportOnly
            ? "Content-Security-Policy-Report-Only"
            : "Content-Security-Policy";
    }

    public Task InvokeAsync(HttpContext context)
    {
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = ReferrerPolicy;
            headers["Permissions-Policy"] = PermissionsPolicy;
            if (string.IsNullOrEmpty(headers.XFrameOptions))
                headers.XFrameOptions = "SAMEORIGIN";

            // A policy only means something for documents. Leaving it off PDFs, images and
            // scripts keeps the browser's built-in PDF viewer out of its reach.
            if (IsHtml(context.Response.ContentType))
                headers[_policyHeaderName] = _policy;

            return Task.CompletedTask;
        });

        return _next(context);
    }

    private static bool IsHtml(string? contentType) =>
        contentType is not null && contentType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase);

    internal static string AddDevelopmentConnectSources(string policy)
    {
        const string directive = "connect-src";
        var parts = policy.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        var index = parts.FindIndex(p => p.StartsWith(directive + " ", StringComparison.OrdinalIgnoreCase)
                                         || p.Equals(directive, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
            parts[index] += DevelopmentConnectSources;
        else
            parts.Add("connect-src 'self'" + DevelopmentConnectSources);
        return string.Join("; ", parts);
    }
}
