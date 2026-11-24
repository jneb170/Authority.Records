using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Modules.Records.UI.Middleware;
using Modules.Records.UI.Pages;

namespace Modules.Records.UI.Tests.Security;

/// <summary>
/// Issue #133: responses had no Content-Security-Policy, X-Content-Type-Options or
/// Referrer-Policy, and Bootstrap came from a public CDN without integrity checks. These run
/// the middleware as Program.cs registers it, in front of the real Pages/Error.cshtml.
/// </summary>
public sealed class SecurityHeadersTests : IAsyncDisposable
{
    private WebApplication? _app;

    [Fact]
    public async Task HtmlPage_CarriesEverySecurityHeader()
    {
        var client = await StartAsync();

        var response = await client.GetAsync("/Error/404");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(SecurityHeadersMiddleware.DefaultContentSecurityPolicy, Header(response, "Content-Security-Policy"));
        Assert.Equal("nosniff", Header(response, "X-Content-Type-Options"));
        Assert.Equal("strict-origin-when-cross-origin", Header(response, "Referrer-Policy"));
        Assert.Equal(SecurityHeadersMiddleware.PermissionsPolicy, Header(response, "Permissions-Policy"));
        Assert.Equal("SAMEORIGIN", Header(response, "X-Frame-Options"));
    }

    [Fact]
    public async Task UnhandledException_ErrorPageStillCarriesHeaders()
    {
        var client = await StartAsync();

        var response = await client.GetAsync("/boom");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.NotNull(Header(response, "Content-Security-Policy"));
        Assert.Equal("nosniff", Header(response, "X-Content-Type-Options"));
    }

    [Fact]
    public async Task NonHtmlResponse_GetsNosniffButNoPolicy()
    {
        // The browser's PDF viewer renders print frames; a document policy has no business there.
        var client = await StartAsync();

        var response = await client.GetAsync("/pdf");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("nosniff", Header(response, "X-Content-Type-Options"));
        Assert.Equal("strict-origin-when-cross-origin", Header(response, "Referrer-Policy"));
        Assert.Null(Header(response, "Content-Security-Policy"));
    }

    [Fact]
    public async Task ExistingFrameOptions_AreNotOverwritten()
    {
        var client = await StartAsync();

        var response = await client.GetAsync("/deny-frames");

        Assert.Equal("DENY", Header(response, "X-Frame-Options"));
    }

    [Fact]
    public async Task ConfiguredPolicy_ReplacesTheDefault()
    {
        var client = await StartAsync(config: new()
        {
            ["SecurityHeaders:ContentSecurityPolicy"] = "default-src 'none'",
        });

        var response = await client.GetAsync("/Error/404");

        Assert.Equal("default-src 'none'", Header(response, "Content-Security-Policy"));
    }

    [Fact]
    public async Task ReportOnly_SendsTheReportOnlyHeaderInstead()
    {
        var client = await StartAsync(config: new()
        {
            ["SecurityHeaders:ContentSecurityPolicyReportOnly"] = "true",
        });

        var response = await client.GetAsync("/Error/404");

        Assert.Null(Header(response, "Content-Security-Policy"));
        Assert.Equal(SecurityHeadersMiddleware.DefaultContentSecurityPolicy, Header(response, "Content-Security-Policy-Report-Only"));
    }

    [Fact]
    public async Task Development_AllowsTheBrowserRefreshSocket()
    {
        var client = await StartAsync(environment: Environments.Development);

        var policy = Header(await client.GetAsync("/Error/404"), "Content-Security-Policy");

        Assert.Contains("connect-src 'self' https://*.googleapis.com https://*.google.com https://*.gstatic.com data: blob: ws://localhost:* wss://localhost:*", policy);
    }

    [Fact]
    public void AddDevelopmentConnectSources_AddsDirectiveWhenMissing()
    {
        Assert.Equal(
            "default-src 'self'; connect-src 'self' ws://localhost:* wss://localhost:*",
            SecurityHeadersMiddleware.AddDevelopmentConnectSources("default-src 'self';"));
    }

    [Fact]
    public void DefaultPolicy_AllowsNoInlineOrEvaluatedScript()
    {
        var scriptSrc = Directive(SecurityHeadersMiddleware.DefaultContentSecurityPolicy, "script-src");

        Assert.DoesNotContain("'unsafe-inline'", scriptSrc);
        Assert.DoesNotContain("'unsafe-eval'", scriptSrc);
        Assert.DoesNotContain("cdn.jsdelivr.net", SecurityHeadersMiddleware.DefaultContentSecurityPolicy);
        Assert.Equal("object-src 'none'", Directive(SecurityHeadersMiddleware.DefaultContentSecurityPolicy, "object-src"));
    }

    private static string Directive(string policy, string name) =>
        policy.Split(';', StringSplitOptions.TrimEntries).Single(d => d.StartsWith(name + " ", StringComparison.Ordinal));

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values)
            ? string.Join(",", values)
            : null;

    private async Task<HttpClient> StartAsync(
        Dictionary<string, string?>? config = null,
        string environment = "Production")
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        if (config is not null)
            builder.Configuration.AddInMemoryCollection(config);
        builder.Services.AddRazorPages().AddApplicationPart(typeof(ErrorModel).Assembly);
        builder.Services.AddAuthorization();
        builder.Services.AddOptions<SecurityHeadersOptions>().BindConfiguration(SecurityHeadersOptions.SectionName);

        _app = builder.Build();
        _app.UseMiddleware<SecurityHeadersMiddleware>();
        _app.UseExceptionHandler("/Error");
        _app.UseStatusCodePagesWithReExecute("/Error/{0}");
        _app.UseRouting();
        _app.UseAuthorization();
        _app.MapGet("/boom", (HttpContext _) => { throw new InvalidOperationException("kaboom"); });
        _app.MapGet("/pdf", () => Results.Bytes("%PDF-1.7"u8.ToArray(), "application/pdf"));
        _app.MapGet("/deny-frames", (HttpContext context) =>
        {
            context.Response.Headers.XFrameOptions = "DENY";
            return Results.Content("<p>framed</p>", "text/html");
        });
        _app.MapRazorPages();

        await _app.StartAsync();
        return _app.GetTestClient();
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
            await _app.DisposeAsync();
    }
}

/// <summary>
/// Issue #133: pages loaded Bootstrap from cdn.jsdelivr.net with no integrity check, and
/// rendered unstyled where public CDNs are blocked. Every stylesheet and script must now come
/// from this site, and the self-hosted files must exist.
/// </summary>
public sealed class SelfHostedAssetsTests
{
    private static readonly Regex ExternalAsset = new(
        """<(?:link|script)\b[^>]*\b(?:href|src)\s*=\s*["'](?:https?:)?//""",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex LocalLibAsset = new(
        """\b(?:href|src)\s*=\s*["']/(lib/[^"'?#]+)""",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    [Fact]
    public void NoPageLoadsStylesOrScriptsFromAnotherHost()
    {
        var offenders = MarkupFiles()
            .Where(f => ExternalAsset.IsMatch(File.ReadAllText(f)))
            .Select(f => Path.GetRelativePath(UiProjectDirectory(), f))
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void EveryReferencedLibraryFileExists()
    {
        var wwwroot = Path.Combine(UiProjectDirectory(), "wwwroot");
        var references = MarkupFiles()
            .SelectMany(f => LocalLibAsset.Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value))
            .Distinct()
            .ToList();

        Assert.Contains("lib/bootstrap/css/bootstrap.min.css", references);
        Assert.Contains("lib/bootstrap-icons/font/bootstrap-icons.min.css", references);
        Assert.All(references, r => Assert.True(File.Exists(Path.Combine(wwwroot, r)), $"wwwroot/{r} is missing"));

        // bootstrap-icons.min.css loads its font relative to itself.
        Assert.True(File.Exists(Path.Combine(wwwroot, "lib/bootstrap-icons/font/fonts/bootstrap-icons.woff2")));
        Assert.True(File.Exists(Path.Combine(wwwroot, "lib/bootstrap-icons/font/fonts/bootstrap-icons.woff")));
    }

    [Fact]
    public void NoMarkupUsesInlineEventHandlers()
    {
        // The policy has no script-src 'unsafe-inline', so onclick="..." and friends would be
        // blocked. Blazor's @onclick is fine: it is wired up by blazor.server.js, not inline.
        var inlineHandler = new Regex("""(?<![@\w-])on[a-z]+\s*=\s*["']""", RegexOptions.Compiled);
        var offenders = MarkupFiles()
            .Where(f => inlineHandler.IsMatch(File.ReadAllText(f)))
            .Select(f => Path.GetRelativePath(UiProjectDirectory(), f))
            .ToList();

        Assert.Empty(offenders);
    }

    private static IEnumerable<string> MarkupFiles()
    {
        var root = UiProjectDirectory();
        return Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cshtml", StringComparison.Ordinal))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
    }

    private static string UiProjectDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Authority.Records.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "Modules.Records.UI");
    }
}
