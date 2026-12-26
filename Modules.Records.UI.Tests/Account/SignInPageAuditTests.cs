using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.UI.Demo;
using Modules.Records.UI.Tests.Api;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Account;

/// <summary>
/// Roadmap 1.4 (D13, D16) through the real host's sign-in pages: what the pages decide themselves (an invalid form, a
/// blank second-factor code, the demo switched off) is recorded as well as what the sign-in manager decides, every row
/// says it came from the web app, and a sign-in's session id is on its sign-out.
/// </summary>
public sealed partial class SignInPageAuditTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task Each_step_of_a_page_sign_in_is_recorded_from_the_web_with_one_session_id()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = host.NewClient();
        var before = (await host.AuthenticationRowsAsync()).Count;

        // A user name that is not an e-mail address: refused by the form, before the sign-in manager.
        await PostFormAsync(client, "/Account/Login", ("Input.Email", "admin"), ("Input.Password", "whatever"));
        // The password, then a blank code, then the right code.
        Assert.Equal(HttpStatusCode.Redirect,
            (await PostFormAsync(client, "/Account/Login", ("Input.Email", officer.Email), ("Input.Password", ApiTestHost.Password))).StatusCode);
        await PostFormAsync(client, "/account/login-mfa", ("Input.Code", ""));
        Assert.Equal(HttpStatusCode.Redirect,
            (await PostFormAsync(client, "/account/login-mfa", ("Input.Code", Totp.Code(officer.AuthenticatorKey!)))).StatusCode);
        // Signing out is the page's POST (roadmap 1.5, D23).
        await PostFormAsync(client, "/Account/Logout");

        // The page's own row, and nothing from the sign-in manager: the form never reached it.
        var form = Assert.Single((await host.AuthenticationRowsAsync()).Skip(before), r => r.UserId is null);
        Assert.Equal("SignInPage", form.EventType);
        Assert.Equal(AuthenticationActions.SignInFailed, form.ActionType);
        Assert.Equal(AuditSources.Web, form.Source);
        Assert.Null(form.UserId);
        Assert.DoesNotContain("admin", form.Payload);

        var rows = (await host.AuditRowsForAsync(officer.UserId)).Where(r => r.Category == AuditCategories.Authentication).ToList();
        Assert.Equal(
            [AuthenticationActions.SecondFactorRequired, AuthenticationActions.SecondFactorFailed, AuthenticationActions.SignIn, AuthenticationActions.SignOut],
            rows.Select(r => r.ActionType));
        Assert.All(rows, r => Assert.Equal(AuditSources.Web, r.Source));
        Assert.Equal("SecondFactorPage", rows[1].EventType);
        Assert.Matches("^[0-9a-f]{32}$", rows[2].SessionId!);
        Assert.Equal(rows[2].SessionId, rows[3].SessionId);
    }

    [Fact]
    public async Task The_code_page_sends_its_form_once_and_says_what_to_do_about_a_used_code()
    {
        // Roadmap 1.5 PR 5a (D12): the code has just signed the same person in from another browser.
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        var code = await host.NextCodeAsync(officer);
        using var first = host.NewClient();
        await PostFormAsync(first, "/Account/Login", ("Input.Email", officer.Email), ("Input.Password", ApiTestHost.Password));
        Assert.Equal(HttpStatusCode.Redirect, (await PostFormAsync(first, "/account/login-mfa", ("Input.Code", code))).StatusCode);

        using var second = host.NewClient();
        await PostFormAsync(second, "/Account/Login", ("Input.Email", officer.Email), ("Input.Password", ApiTestHost.Password));
        var response = await PostFormAsync(second, "/account/login-mfa", ("Input.Code", code));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("Each code works once", page);
        Assert.DoesNotContain($"value=\"{code}\"", page);
        // Pressed twice, the button must not send the code twice: the second would be refused.
        Assert.Matches("<form[^>]* data-submit-once[ >]", page);
        Assert.Contains("<script src=\"/js/submitOnce.js\"></script>", page);
        Assert.Equal(HttpStatusCode.OK, (await second.Http.GetAsync("/js/submitOnce.js")).StatusCode);
    }

    [Fact]
    public async Task The_demo_button_on_a_server_with_the_demo_off_is_recorded_as_refused()
    {
        using var client = host.NewClient();
        var before = (await host.AuthenticationRowsAsync()).Count;

        await PostFormAsync(client, "/Account/Login?handler=Demo");

        var row = Assert.Single((await host.AuthenticationRowsAsync()).Skip(before));
        Assert.Equal(AuthenticationActions.SignInFailed, row.ActionType);
        Assert.Equal("DemoSignIn", row.EventType);
        Assert.Equal(AuditSources.Web, row.Source);
        Assert.Equal("Sign-in refused: the demo is switched off on this server.", row.Message);
    }

    /// <summary>
    /// Gets the page's form for its antiforgery token and, on the sign-in page, the notice it shows, then posts the fields with
    /// them, as a browser would.
    /// </summary>
    internal static async Task<HttpResponseMessage> PostFormAsync(ApiClient client, string path, params (string Name, string Value)[] fields) =>
        await client.Http.PostAsync(path, await FormAsync(client, path, fields));

    /// <summary>What <see cref="PostFormAsync"/> posts, for a test that posts it later.</summary>
    internal static async Task<FormUrlEncodedContent> FormAsync(ApiClient client, string path, params (string Name, string Value)[] fields)
    {
        var page = await client.Http.GetStringAsync(path.Split('?')[0]);
        var token = AntiforgeryField().Match(page);
        Assert.True(token.Success, $"{path} rendered no antiforgery token.");
        var posted = fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value))
            .Append(new KeyValuePair<string, string>("__RequestVerificationToken", WebUtility.HtmlDecode(token.Groups[1].Value)));
        if (NoticeVersionField().Match(page) is { Success: true } notice && fields.All(f => f.Name != "NoticeVersion"))
            posted = posted.Append(new KeyValuePair<string, string>("NoticeVersion", notice.Groups[1].Value));
        return new FormUrlEncodedContent(posted);
    }

    /// <summary>The sign-in page's hidden field naming the notice it shows (roadmap 1.5 PR 4).</summary>
    [GeneratedRegex("name=\"NoticeVersion\" value=\"([0-9a-f]+)\"")]
    internal static partial Regex NoticeVersionField();

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex AntiforgeryField();
}

/// <summary>
/// The demo's sign-in through the real page, with visitors sharing the demo account: each click is a new session, even
/// in a browser already signed in to that account (D16).
/// </summary>
public sealed class DemoSignInPageAuditTests(DemoSignInPageAuditTests.SharedDemoHost host) : IClassFixture<DemoSignInPageAuditTests.SharedDemoHost>
{
    [Fact]
    public async Task Two_demo_clicks_in_one_browser_are_two_sessions()
    {
        using var client = host.NewClient();
        var before = (await host.AuthenticationRowsAsync()).Count;

        Assert.Equal(HttpStatusCode.Redirect, (await SignInPageAuditTests.PostFormAsync(client, "/Account/Login?handler=Demo")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await SignInPageAuditTests.PostFormAsync(client, "/Account/Login?handler=Demo")).StatusCode);

        // The second session replaces the first in this browser, which gets its one end row (roadmap 1.5, D21).
        var rows = (await host.AuthenticationRowsAsync()).Skip(before).Where(r => r.EventType == "SignInWithClaims").ToList();
        Assert.Equal([AuthenticationActions.SignIn, AuthenticationActions.SignIn, AuthenticationActions.SessionReplaced],
            rows.Select(r => r.ActionType));
        Assert.All(rows.Take(2), r => Assert.Equal("Signed in to the demo without a password.", r.Message));
        Assert.NotEqual(rows[0].SessionId, rows[1].SessionId);
        Assert.Equal(rows[0].SessionId, rows[2].SessionId);
    }

    [Fact]
    public async Task A_demo_visitor_signs_in_over_the_api_without_a_second_factor_while_the_demo_is_on()
    {
        var visitor = await host.CreateUserAsync(RoleNames.Supervisor, enrolMfa: false, demoVisitor: true);
        using var client = host.NewClient();

        Assert.Equal(HttpStatusCode.OK, (await client.SignInAsync(visitor)).StatusCode);

        var me = await client.Http.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/v1/auth/me", ApiClient.Json);
        Assert.True(me.GetProperty("isDemoUser").GetBoolean());
    }

    /// <summary>
    /// Roadmap 1.5 PR 7a (D18): a server that runs the demo is below the CJIS Security Policy, and its administrators are told; never a
    /// demo visitor, whatever role the visitor holds, or anybody who can change nothing about it.
    /// </summary>
    [Theory]
    [InlineData(RoleNames.Admin, false, true)]
    [InlineData(RoleNames.Super, false, true)]
    [InlineData(RoleNames.Officer, false, false)]
    [InlineData(RoleNames.Admin, true, false)]
    public async Task Only_administrators_are_told_that_the_server_is_below_the_policy(string role, bool demoVisitor, bool told)
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(role, demoVisitor: demoVisitor));

        var me = await client.Http.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/v1/auth/me", ApiClient.Json);

        Assert.Equal(told, me.GetProperty("signInSettingsBelowPolicy").GetBoolean());
    }

    /// <summary>The demo is shown without a warning to the account that exists only to run it. <c>LooseHostSignInTests</c>: any other setting still warns it.</summary>
    [Fact]
    public async Task The_demo_s_own_administrator_is_not_told_that_the_demo_is_on()
    {
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var admin = (await users.FindByEmailAsync(DemoUserDefaults.AdminEmail))!; // The seeder's, with a password and a key to sign in with.
        admin.PasswordHash = users.PasswordHasher.HashPassword(admin, ApiTestHost.Password);
        Assert.True((await users.ResetAuthenticatorKeyAsync(admin)).Succeeded);
        Assert.True((await users.SetTwoFactorEnabledAsync(admin, true)).Succeeded);
        using var client = await host.SignedInAsync(new TestAccount(Guid.Parse(admin.Id), admin.Email!, "Demo Admin", await users.GetAuthenticatorKeyAsync(admin)));

        var me = await client.Http.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/v1/auth/me", ApiClient.Json);

        Assert.Contains(Permissions.AdminConfig, me.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()));
        Assert.False(me.GetProperty("signInSettingsBelowPolicy").GetBoolean());
    }

    /// <summary>The demo on, with visitor accounts off: every click signs in to the one demo account.</summary>
    public sealed class SharedDemoHost : ApiTestHost
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Demo:Enabled", "true");
            builder.UseSetting("Demo:Visitors:Enabled", "false");
        }
    }
}
