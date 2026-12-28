using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Common;
using Modules.Records.UI.Middleware;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Account;

public sealed class MfaEnforcementMiddlewareTests
{
    private const string DemoEmail = "demo@example.test";

    [Fact]
    public async Task PasswordOnlySession_PageRequest_IsSentToEnrollment()
    {
        var (context, reachedNext) = await RunAsync(PasswordOnly("officer@example.test"), "GET", "/incidents/42", "?tab=people");

        Assert.False(reachedNext);
        Assert.Equal(StatusCodes.Status302Found, context.Response.StatusCode);
        Assert.Equal("/account/mfa?returnUrl=%2Fincidents%2F42%3Ftab%3Dpeople", context.Response.Headers.Location.ToString());
    }

    [Theory]
    [InlineData("POST", "/mugshots/upload")]
    [InlineData("GET", "/_blazor")]
    [InlineData("POST", "/_blazor/negotiate")]
    public async Task PasswordOnlySession_NonPageRequest_IsForbidden(string method, string path)
    {
        var (context, reachedNext) = await RunAsync(PasswordOnly("officer@example.test"), method, path);

        Assert.False(reachedNext);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    [Theory]
    [InlineData("/account/mfa")]
    [InlineData("/Account/Login")]
    [InlineData("/account/login-mfa")]
    [InlineData("/account/logout")]
    [InlineData("/account/unlock")]
    [InlineData("/Error/403")]
    public async Task PasswordOnlySession_CanReachSignInAndEnrollmentPages(string path)
    {
        var (_, reachedNext) = await RunAsync(PasswordOnly("officer@example.test"), "GET", path);

        Assert.True(reachedNext);
    }

    [Fact]
    public async Task PasswordOnlySession_CanLoadStaticAssets()
    {
        var asset = new Microsoft.AspNetCore.Http.Endpoint(_ => Task.CompletedTask,
            new EndpointMetadataCollection(new Microsoft.AspNetCore.StaticAssets.StaticAssetDescriptor
            {
                Route = "css/app.css", AssetPath = "css/app.css", Selectors = [], Properties = [], ResponseHeaders = [],
            }), "css/app.css");

        var (_, reachedNext) = await RunAsync(PasswordOnly("officer@example.test"), "GET", "/css/app.css", endpoint: asset);

        Assert.True(reachedNext);
    }

    [Theory]
    [InlineData("GET", "/api/v1/incidents")]
    [InlineData("GET", "/api/v1/auth/me")]
    [InlineData("POST", "/api/v1/incidents")]
    // Choosing the session's agency (classic B0, D6) needs the second factor, as every other signed-in route does.
    [InlineData("PUT", "/api/v1/auth/active-agency")]
    [InlineData("PUT", "/api/v1/auth/demo-role")]
    public async Task PasswordOnlySession_ApiRequest_IsForbiddenWithProblem_NeverRedirected(string method, string path)
    {
        var (context, reachedNext) = await RunAsync(PasswordOnly("officer@example.test"), method, path);

        Assert.False(reachedNext);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        Assert.Equal("application/problem+json", context.Response.ContentType);
        context.Response.Body.Position = 0;
        Assert.Contains("\"code\":\"mfa-required\"", await new StreamReader(context.Response.Body).ReadToEndAsync());
    }

    [Theory]
    [InlineData("POST", "/api/v1/auth/sign-in")]
    [InlineData("POST", "/api/v1/auth/sign-in/mfa")]
    [InlineData("POST", "/api/v1/auth/sign-out")]
    [InlineData("GET", "/api/v1/auth/antiforgery")]
    public async Task PasswordOnlySession_CanReachApiSignInAndSignOut(string method, string path)
    {
        var (_, reachedNext) = await RunAsync(PasswordOnly("officer@example.test"), method, path);

        Assert.True(reachedNext);
    }

    [Fact]
    public async Task PasswordOnlySession_CannotReachOtherAccountPages()
    {
        var (_, reachedNext) = await RunAsync(PasswordOnly("officer@example.test"), "GET", "/account/change-password");

        Assert.False(reachedNext);
    }

    [Fact]
    public async Task MultiFactorSession_PassesThrough()
    {
        var principal = PasswordOnly("officer@example.test");
        principal.Identities.First().AddClaim(new Claim(SignInSecurityOptions.AmrClaimType, SignInSecurityOptions.MfaAmrValue));

        var (_, reachedNext) = await RunAsync(principal, "GET", "/incidents");

        Assert.True(reachedNext);
    }

    [Fact]
    public async Task SharedDemoAccount_IsExempt()
    {
        var (_, reachedNext) = await RunAsync(PasswordOnly(DemoEmail), "GET", "/incidents");

        Assert.True(reachedNext);
    }

    [Fact]
    public async Task DemoVisitorAccount_IsExempt()
    {
        var principal = PasswordOnly("visitor-7@visitors.example.test");
        principal.Identities.First().AddClaim(new Claim(DemoUserMatching.DemoVisitorClaimType, "true"));

        var (_, reachedNext) = await RunAsync(principal, "GET", "/incidents");

        Assert.True(reachedNext);
    }

    [Fact]
    public async Task AnonymousRequest_PassesThrough_ForAuthorizationToHandle()
    {
        var (_, reachedNext) = await RunAsync(new ClaimsPrincipal(new ClaimsIdentity()), "GET", "/incidents");

        Assert.True(reachedNext);
    }

    /// <summary>Roadmap 1.5 (D16): no exemption reaches a server that does not run the demo.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DemoAccounts_AreOrdinary_WithTheDemoOff(bool visitor)
    {
        var principal = PasswordOnly(visitor ? "visitor-7@visitors.example.test" : DemoEmail);
        if (visitor)
            principal.Identities.First().AddClaim(new Claim(DemoUserMatching.DemoVisitorClaimType, "true"));

        var (context, reachedNext) = await RunAsync(principal, "GET", "/incidents", demoEnabled: false);

        Assert.False(reachedNext);
        Assert.Equal(StatusCodes.Status302Found, context.Response.StatusCode);
    }

    [Fact]
    public async Task EnforcementOff_PassesThrough_ForABrowserOnThisMachine()
    {
        var (_, reachedNext) = await RunAsync(PasswordOnly("officer@example.test"), "GET", "/incidents", requireMfa: false,
            request: http => (http.Request.Host, http.Connection.RemoteIpAddress) = (new HostString("localhost", 8080), IPAddress.Loopback));

        Assert.True(reachedNext);
    }

    /// <summary>Roadmap 1.5 PR 7a (D18): over a network the setting is ignored, whatever the request says of itself.</summary>
    [Theory]
    [InlineData("rms.example.gov", "203.0.113.9", null)]
    [InlineData("localhost", "203.0.113.9", null)]
    [InlineData("localhost", "127.0.0.1", "X-Original-For")]
    [InlineData("localhost", "127.0.0.1", "X-Forwarded-For")]
    [InlineData("localhost", null, null)]
    public async Task EnforcementOff_IsIgnored_OverANetwork(string host, string? address, string? proxyHeader)
    {
        var (_, reachedNext) = await RunAsync(PasswordOnly("officer@example.test"), "GET", "/incidents", requireMfa: false, request: http =>
        {
            http.Request.Host = new HostString(host);
            http.Connection.RemoteIpAddress = address is null ? null : IPAddress.Parse(address);
            if (proxyHeader is not null)
                http.Request.Headers[proxyHeader] = "127.0.0.1";
        });

        Assert.False(reachedNext);
    }

    private static ClaimsPrincipal PasswordOnly(string email) => new(new ClaimsIdentity(
    [
        new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
        new Claim(ClaimTypes.Name, email),
        new Claim(ClaimTypes.Email, email),
        new Claim(SignInSecurityOptions.AmrClaimType, "pwd"),
    ], "Identity.Application"));

    private static async Task<(HttpContext Context, bool ReachedNext)> RunAsync(
        ClaimsPrincipal user, string method, string path, string query = "", bool requireMfa = true, Endpoint? endpoint = null,
        bool demoEnabled = true, Action<HttpContext>? request = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DemoUserMatching.LoginEmailConfigKey] = DemoEmail,
                ["Demo:Enabled"] = demoEnabled ? "true" : "false",
            })
            .Build();
        var reachedNext = false;
        var middleware = new MfaEnforcementMiddleware(
            _ => { reachedNext = true; return Task.CompletedTask; },
            Options.Create(new SignInSecurityOptions { RequireMfa = requireMfa }),
            configuration);

        var context = new DefaultHttpContext
        {
            User = user,
            RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider(),
        };
        context.Response.Body = new MemoryStream();
        context.Request.Method = method;
        context.Request.Path = path;
        context.Request.QueryString = new QueryString(string.IsNullOrEmpty(query) ? null : query);
        if (endpoint is not null)
            context.SetEndpoint(endpoint);

        request?.Invoke(context);

        await middleware.InvokeAsync(context);
        return (context, reachedNext);
    }
}
