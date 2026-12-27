using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Common;
using Modules.Records.UI.Middleware;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Account;

/// <summary>
/// Roadmap 1.5 (D14, D16): a session whose account must set a new password reaches only <c>/account/set-password</c> and the
/// sign-in pages; pages elsewhere are redirected there, the hub and other requests are refused, the API answers 403
/// <c>password-change-required</c>; enrolment waits until the password is set; demo accounts are exempt only while the
/// demo is on.
/// </summary>
public sealed class MustChangePasswordMiddlewareTests
{
    private const string DemoEmail = "demo@example.test";

    [Fact]
    public async Task A_page_request_is_sent_to_set_the_password_with_its_return_address()
    {
        var (context, reachedNext) = await RunAsync(Confined("officer@example.test"), "GET", "/incidents/42", "?tab=people");

        Assert.False(reachedNext);
        Assert.Equal(StatusCodes.Status302Found, context.Response.StatusCode);
        Assert.Equal("/account/set-password?returnUrl=%2Fincidents%2F42%3Ftab%3Dpeople", context.Response.Headers.Location.ToString());
    }

    [Theory]
    [InlineData("POST", "/mugshots/upload")]
    [InlineData("GET", "/_blazor")]
    [InlineData("POST", "/_blazor/negotiate")]
    [InlineData("POST", "/account/mfa")]
    public async Task Anything_but_a_page_is_refused(string method, string path)
    {
        var (context, reachedNext) = await RunAsync(Confined("officer@example.test"), method, path);

        Assert.False(reachedNext);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    [Theory]
    [InlineData("/account/set-password")]
    [InlineData("/Account/Login")]
    [InlineData("/account/login-mfa")]
    [InlineData("/account/logout")]
    [InlineData("/account/unlock")]
    [InlineData("/Error/403")]
    public async Task The_set_password_and_sign_in_pages_are_reached(string path)
    {
        var (_, reachedNext) = await RunAsync(Confined("officer@example.test"), "GET", path);

        Assert.True(reachedNext);
    }

    [Fact]
    public async Task The_pages_stylesheets_and_scripts_are_served()
    {
        var asset = new Endpoint(_ => Task.CompletedTask,
            new EndpointMetadataCollection(new Microsoft.AspNetCore.StaticAssets.StaticAssetDescriptor
            {
                Route = "js/passwordRules.js", AssetPath = "js/passwordRules.js", Selectors = [], Properties = [], ResponseHeaders = [],
            }), "js/passwordRules.js");
        var context = Request(Confined("officer@example.test"), "GET", "/js/passwordRules.js");
        context.SetEndpoint(asset);
        var reachedNext = false;

        await new MustChangePasswordMiddleware(_ => { reachedNext = true; return Task.CompletedTask; }, Configuration(demoEnabled: true))
            .InvokeAsync(context);

        Assert.True(reachedNext);
    }

    [Fact]
    public async Task Enrolment_waits_until_the_password_is_set()
    {
        var (context, reachedNext) = await RunAsync(Confined("officer@example.test"), "GET", "/account/mfa");

        Assert.False(reachedNext);
        Assert.StartsWith("/account/set-password?returnUrl=", context.Response.Headers.Location.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("GET", "/api/v1/incidents")]
    [InlineData("GET", "/api/v1/auth/me")]
    [InlineData("POST", "/api/v1/incidents")]
    [InlineData("PUT", "/api/v1/auth/active-agency")]
    [InlineData("PUT", "/api/v1/auth/demo-role")]
    public async Task An_api_request_gets_the_problem_never_a_redirect(string method, string path)
    {
        var (context, reachedNext) = await RunAsync(Confined("officer@example.test"), method, path);

        Assert.False(reachedNext);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        Assert.Equal("application/problem+json", context.Response.ContentType);
        context.Response.Body.Position = 0;
        Assert.Contains("\"code\":\"password-change-required\"", await new StreamReader(context.Response.Body).ReadToEndAsync());
    }

    [Theory]
    [InlineData("POST", "/api/v1/auth/sign-in")]
    [InlineData("POST", "/api/v1/auth/sign-out")]
    [InlineData("GET", "/api/v1/auth/antiforgery")]
    [InlineData("GET", "/api/v1/auth/session")]
    public async Task Signing_in_and_out_and_the_sessions_own_routes_are_reached(string method, string path)
    {
        var (_, reachedNext) = await RunAsync(Confined("officer@example.test"), method, path);

        Assert.True(reachedNext);
    }

    [Fact]
    public async Task A_session_with_no_reason_passes_through()
    {
        var (_, reachedNext) = await RunAsync(Signed("officer@example.test"), "GET", "/incidents");

        Assert.True(reachedNext);
    }

    [Fact]
    public async Task Demo_accounts_are_exempt_only_while_the_demo_is_on()
    {
        var shared = Confined(DemoEmail);
        var visitor = Confined("visitor-7@visitors.example.test");
        visitor.Identities.First().AddClaim(new Claim(DemoUserMatching.DemoVisitorClaimType, "true"));

        Assert.True((await RunAsync(shared, "GET", "/incidents")).ReachedNext);
        Assert.True((await RunAsync(visitor, "GET", "/incidents")).ReachedNext);
        Assert.False((await RunAsync(shared, "GET", "/incidents", demoEnabled: false)).ReachedNext);
        Assert.False((await RunAsync(visitor, "GET", "/incidents", demoEnabled: false)).ReachedNext);
    }

    [Fact]
    public async Task An_anonymous_request_passes_through_for_authorization_to_handle()
    {
        var (_, reachedNext) = await RunAsync(new ClaimsPrincipal(new ClaimsIdentity()), "GET", "/incidents");

        Assert.True(reachedNext);
    }

    [Fact]
    public async Task The_enrolment_check_lets_a_confined_session_set_its_password_and_nothing_else()
    {
        // MfaEnforcementMiddleware runs after this one: an unenrolled session that must set a password reaches the page; one
        // that need not still enrols first.
        Assert.True(await MfaAllowsAsync(Confined("officer@example.test"), "/account/set-password"));
        Assert.False(await MfaAllowsAsync(Signed("officer@example.test"), "/account/set-password"));
        Assert.False(await MfaAllowsAsync(Confined("officer@example.test"), "/incidents"));
    }

    private static ClaimsPrincipal Signed(string email) => new(new ClaimsIdentity(
    [
        new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
        new Claim(ClaimTypes.Name, email),
        new Claim(ClaimTypes.Email, email),
        new Claim(SignInSecurityOptions.AmrClaimType, "pwd"),
    ], "Identity.Application"));

    private static ClaimsPrincipal Confined(string email)
    {
        var principal = Signed(email);
        principal.Identities.First().AddClaim(new Claim(PasswordChangeReasons.ClaimType, PasswordChangeReasons.Temporary));
        return principal;
    }

    private static IConfiguration Configuration(bool demoEnabled) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            [DemoUserMatching.LoginEmailConfigKey] = DemoEmail,
            ["Demo:Enabled"] = demoEnabled ? "true" : "false",
        })
        .Build();

    private static HttpContext Request(ClaimsPrincipal user, string method, string path, string query = "")
    {
        var context = new DefaultHttpContext
        {
            User = user,
            RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider(),
        };
        context.Response.Body = new MemoryStream();
        context.Request.Method = method;
        context.Request.Path = path;
        context.Request.QueryString = new QueryString(string.IsNullOrEmpty(query) ? null : query);
        return context;
    }

    private static async Task<(HttpContext Context, bool ReachedNext)> RunAsync(
        ClaimsPrincipal user, string method, string path, string query = "", bool demoEnabled = true)
    {
        var reachedNext = false;
        var middleware = new MustChangePasswordMiddleware(_ => { reachedNext = true; return Task.CompletedTask; }, Configuration(demoEnabled));
        var context = Request(user, method, path, query);
        await middleware.InvokeAsync(context);
        return (context, reachedNext);
    }

    private static async Task<bool> MfaAllowsAsync(ClaimsPrincipal user, string path)
    {
        var reachedNext = false;
        var middleware = new MfaEnforcementMiddleware(_ => { reachedNext = true; return Task.CompletedTask; },
            Options.Create(new SignInSecurityOptions { RequireMfa = true }), Configuration(demoEnabled: true));
        await middleware.InvokeAsync(Request(user, "GET", path));
        return reachedNext;
    }
}
