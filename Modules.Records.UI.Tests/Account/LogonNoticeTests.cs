using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.UI.Pages.Account;
using Modules.Records.UI.Tests.Api;
using global::Shared.Infrastructure.Identity;
using global::Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Account;

/// <summary>
/// The logon notice (roadmap 1.5 PR 4, D10, D11; CJIS AC-8) through the real host, as an installation gets it with nothing
/// configured: each surface shows the four statements before any credential is accepted, selecting the button acknowledges
/// them, and the row of the step that took the acknowledgement names the version.
/// </summary>
public sealed partial class LogonNoticeTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task The_sign_in_page_shows_the_four_statements_before_any_field_or_button()
    {
        using var client = host.NewClient();

        var html = await client.Http.GetStringAsync("/account/login");

        var notice = html.IndexOf(LogonNotice.Statements, StringComparison.Ordinal);
        Assert.True(notice > 0, "The page does not show the notice.");
        Assert.True(notice < html.IndexOf("name=\"Input.Email\"", StringComparison.Ordinal));
        Assert.True(notice < html.IndexOf("<button", StringComparison.Ordinal));
        // Selecting the button is the acknowledgement, and the page says so by the button's own name. No box to tick.
        Assert.Contains("Selecting Sign in acknowledges the notice above.", html);
        Assert.DoesNotContain("name=\"NoticeAcknowledged\"", html);
        // This server offers no demo.
        Assert.DoesNotContain(LogonNotice.DemoStatement, html);
    }

    [Theory]
    [InlineData("restricted information system")]
    [InlineData("may be monitored, recorded and subject to audit")]
    [InlineData("Unauthorized use is prohibited and subject to criminal and civil penalties")]
    [InlineData("indicates consent to monitoring and recording")]
    public async Task The_api_gives_the_statement_and_the_version_the_page_shows(string statement)
    {
        using var client = host.NewClient();

        var options = await OptionsAsync(client);
        var page = SignInPageAuditTests.NoticeVersionField().Match(await client.Http.GetStringAsync("/account/login"));

        Assert.Contains(statement, options.GetProperty("notice").GetString());
        Assert.Equal(page.Groups[1].Value, options.GetProperty("noticeVersion").GetString());
        Assert.Equal("sign-in", options.GetProperty("noticeAcknowledgement").GetString());
    }

    [Theory]
    [InlineData("not said")]
    [InlineData("said no")]
    [InlineData("no version")]
    [InlineData("another version")]
    public async Task The_api_refuses_a_sign_in_that_does_not_acknowledge_the_notice_before_checking_anything(string how)
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = host.NewClient();
        var version = (await OptionsAsync(client)).GetProperty("noticeVersion").GetString();
        await client.RefreshAntiforgeryTokenAsync();
        var before = (await host.AuthenticationRowsAsync()).Count;

        var response = await client.PostAsync("/api/v1/auth/sign-in", how switch
        {
            "not said" => new { email = officer.Email, password = "Wrong-Pass-1!" },
            "said no" => (object)new { email = officer.Email, password = "Wrong-Pass-1!", noticeAcknowledged = false, noticeVersion = version },
            "no version" => new { email = officer.Email, password = "Wrong-Pass-1!", noticeAcknowledged = true },
            _ => new { email = officer.Email, password = "Wrong-Pass-1!", noticeAcknowledged = true, noticeVersion = "0123456789abcdef" },
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("notice-not-acknowledged",
            (await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("code").GetString());

        // One row, a refusal with no account on it, and the wrong password was not counted: it was never looked at.
        var row = Assert.Single((await host.AuthenticationRowsAsync()).Skip(before));
        Assert.Equal((AuthenticationActions.NoticeNotAcknowledged, AuditOutcomes.Denied, "ApiSignIn"), (row.ActionType, row.Outcome, row.EventType));
        Assert.Null(row.UserId);
        Assert.DoesNotContain(officer.Email, row.Payload);
        Assert.Equal(0, await FailedAttemptsAsync(host, officer));
    }

    [Fact]
    public async Task An_api_sign_in_names_the_notice_on_its_first_step_s_row_only()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = host.NewClient();
        var version = (await OptionsAsync(client)).GetProperty("noticeVersion").GetString();
        await client.RefreshAntiforgeryTokenAsync();

        var password = await client.PostAsync("/api/v1/auth/sign-in",
            new { email = officer.Email, password = ApiTestHost.Password, noticeAcknowledged = true, noticeVersion = version });
        Assert.Equal(HttpStatusCode.OK, password.StatusCode);
        await client.RefreshAntiforgeryTokenAsync();
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync("/api/v1/auth/sign-in/mfa", new { code = Totp.Code(officer.AuthenticatorKey!) })).StatusCode);

        var rows = await SignInRowsAsync(host, officer.UserId);
        Assert.Equal([AuthenticationActions.SecondFactorRequired, AuthenticationActions.SignIn], rows.Select(r => r.Action));
        Assert.Equal([version, null], rows.Select(r => r.NoticeVersion));
    }

    [Fact]
    public async Task A_page_sign_in_names_the_notice_on_its_first_step_s_row_only()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = host.NewClient();
        var version = (await OptionsAsync(client)).GetProperty("noticeVersion").GetString();

        await SignInPageAuditTests.PostFormAsync(client, "/account/login", ("Input.Email", officer.Email), ("Input.Password", ApiTestHost.Password));
        await SignInPageAuditTests.PostFormAsync(client, "/account/login-mfa", ("Input.Code", Totp.Code(officer.AuthenticatorKey!)));

        var rows = await SignInRowsAsync(host, officer.UserId);
        Assert.Equal([AuthenticationActions.SecondFactorRequired, AuthenticationActions.SignIn], rows.Select(r => r.Action));
        Assert.Equal([version, null], rows.Select(r => r.NoticeVersion));
    }

    [Fact]
    public async Task With_no_code_to_follow_the_session_s_own_row_names_the_notice()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, enrolMfa: false);
        using var client = host.NewClient();
        var version = (await OptionsAsync(client)).GetProperty("noticeVersion").GetString();

        var response = await SignInPageAuditTests.PostFormAsync(client, "/account/login",
            ("Input.Email", officer.Email), ("Input.Password", ApiTestHost.Password));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        Assert.Equal([(AuthenticationActions.SignIn, version)], await SignInRowsAsync(host, officer.UserId));
    }

    [Theory]
    [InlineData("")] // a page left open since before there was a notice
    [InlineData("0123456789abcdef")] // or since before its wording changed
    public async Task A_page_that_showed_another_notice_is_shown_this_one_and_signs_in_the_next_time(string shown)
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = host.NewClient();
        var before = (await host.AuthenticationRowsAsync()).Count;

        var refused = await SignInPageAuditTests.PostFormAsync(client, "/account/login",
            ("Input.Email", officer.Email), ("Input.Password", ApiTestHost.Password), ("NoticeVersion", shown));

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        var html = WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync());
        Assert.Contains(LogonNotice.Statements, html);
        Assert.Contains(LoginModel.NoticeNotShownMessage, html);
        Assert.Contains($"value=\"{officer.Email}\"", html); // only the password is typed again
        var row = Assert.Single((await host.AuthenticationRowsAsync()).Skip(before));
        Assert.Equal((AuthenticationActions.NoticeNotAcknowledged, AuditOutcomes.Denied, "SignInPage"), (row.ActionType, row.Outcome, row.EventType));

        // The page it came back with names the present notice, not the one that was posted.
        var version = SignInPageAuditTests.NoticeVersionField().Match(html);
        Assert.Equal((await OptionsAsync(client)).GetProperty("noticeVersion").GetString(), version.Groups[1].Value);
        var again = await SignInPageAuditTests.PostFormAsync(client, "/account/login",
            ("Input.Email", officer.Email), ("Input.Password", ApiTestHost.Password), ("NoticeVersion", version.Groups[1].Value));
        Assert.Equal(HttpStatusCode.Redirect, again.StatusCode);
    }

    internal static async Task<JsonElement> OptionsAsync(ApiClient client) =>
        await (await client.GetAsync("/api/v1/auth/options")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);

    /// <summary>The account's sign-in rows in order, each with the notice it names.</summary>
    internal static async Task<List<(string Action, string? NoticeVersion)>> SignInRowsAsync(ApiTestHost host, Guid userId) =>
        [.. (await host.AuditRowsForAsync(userId))
            .Where(r => r.Category == AuditCategories.Authentication)
            .Select(r => (r.ActionType, NoticeVersionOf(r.Payload)))];

    internal static string? NoticeVersionOf(string payload) =>
        JsonDocument.Parse(payload).RootElement.TryGetProperty("noticeVersion", out var version) ? version.GetString() : null;

    private static async Task<int> FailedAttemptsAsync(ApiTestHost host, TestAccount account)
    {
        using var scope = host.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Users.AsNoTracking()
            .SingleAsync(u => u.Id == account.UserId.ToString())).AccessFailedCount;
    }

    /// <summary>The text itself, with no host.</summary>
    [Fact]
    public void The_installation_s_paragraph_follows_the_statements_and_the_demo_line_comes_last()
    {
        var notice = LogonNotice.Compose(new LogonNoticeOptions { Text = "  Contact the CSO.\r\n\r\n \r\nLine one\r\nline two  " }, demoOffered: true);

        Assert.Equal([LogonNotice.Statements, "Contact the CSO.", "Line one\nline two", LogonNotice.DemoStatement], notice.Paragraphs);
        Assert.False(notice.NeedsTick);
    }

    [Fact]
    public void The_version_is_the_shown_text_s_alone()
    {
        var plain = LogonNotice.Compose(new LogonNoticeOptions(), demoOffered: false);

        Assert.Matches("^[0-9a-f]{16}$", plain.Version);
        Assert.Equal(plain.Version, LogonNotice.Compose(new LogonNoticeOptions { Text = "  ", Acknowledgement = "Checkbox" }, demoOffered: false).Version);
        Assert.NotEqual(plain.Version, LogonNotice.Compose(new LogonNoticeOptions(), demoOffered: true).Version);
        Assert.NotEqual(plain.Version, LogonNotice.Compose(new LogonNoticeOptions { Text = "x" }, demoOffered: false).Version);
        // As Documents/aws-deployment-guide.md tells an administrator to work it out from a kept copy of the wording.
        Assert.Equal(
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(LogonNotice.Statements)))[..16],
            plain.Version);
    }

    [Theory]
    [InlineData(null, false, false)]
    [InlineData(" ", false, false)]
    [InlineData("signin", false, false)]
    [InlineData(" Checkbox ", true, false)]
    [InlineData("tick", true, true)] // mistyped: never less than the installation meant
    public void An_acknowledgement_setting_that_is_not_known_asks_for_the_tick_and_is_said_at_start(string? value, bool needsTick, bool problem)
    {
        var options = new LogonNoticeOptions { Acknowledgement = value };

        Assert.Equal(needsTick, options.NeedsTick);
        Assert.Equal(problem ? 1 : 0, options.Problems().Count());
    }

    [Fact]
    public void A_text_over_the_limit_is_shown_whole_and_said_at_start()
    {
        var text = new string('a', LogonNoticeOptions.MaxTextLength + 1);
        var options = new LogonNoticeOptions { Text = text };

        Assert.Contains(text, LogonNotice.Compose(options, demoOffered: false).Paragraphs);
        Assert.Contains("2001 characters", Assert.Single(options.Problems()));
        Assert.Empty(new LogonNoticeOptions { Text = text[1..] }.Problems());
    }
}

/// <summary>The public demo with nothing configured: its button needs no extra click, and its line says what the site is.</summary>
public sealed class LogonNoticeDemoTests(DemoLandingTests.DemoHost host) : IClassFixture<DemoLandingTests.DemoHost>
{
    [Fact]
    public async Task The_notice_stands_in_the_sign_in_card_before_its_fields_and_nowhere_near_the_demo_button()
    {
        using var client = host.NewClient();

        var html = await client.Http.GetStringAsync("/account/login");

        var card = html.IndexOf("id=\"sign-in\"", StringComparison.Ordinal);
        var notice = html.IndexOf(LogonNotice.Statements, StringComparison.Ordinal);
        Assert.InRange(html.IndexOf("Explore the live demo", StringComparison.Ordinal), 1, card);
        Assert.InRange(notice, card, html.IndexOf("name=\"Input.Email\"", StringComparison.Ordinal));
        Assert.True(html.IndexOf(LogonNotice.DemoStatement, StringComparison.Ordinal) > notice);
        Assert.Equal(1, html.Split(LogonNotice.Statements).Length - 1);
        // The bar's link goes to the card, so that the notice is not scrolled past on the way to the fields.
        Assert.Contains("href=\"#sign-in\"", html);
        // One sentence says what a button acknowledges, and it is the sign-in button's.
        Assert.Contains("Selecting Sign in acknowledges the notice above.", html);
        Assert.Equal(1, html.Split("acknowledges the notice").Length - 1);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0123456789abcdef")] // a page left open since before, whose form still sent one
    public async Task A_visitor_comes_in_without_the_notice_and_the_session_s_row_names_none(string? sent)
    {
        using var client = host.NewClient();
        Assert.EndsWith(LogonNotice.DemoStatement, (await LogonNoticeTests.OptionsAsync(client)).GetProperty("notice").GetString());
        var before = (await host.AuthenticationRowsAsync()).Count;

        var response = sent is null
            ? await DemoLandingTests.ClickDemoAsync(client, "/account/login")
            : await SignInPageAuditTests.PostFormAsync(client, "/Account/Login?handler=Demo", ("NoticeVersion", sent));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var row = Assert.Single((await host.AuthenticationRowsAsync()).Skip(before));
        Assert.Equal(AuthenticationActions.SignIn, row.ActionType);
        Assert.Null(LogonNoticeTests.NoticeVersionOf(row.Payload));
    }

    [Fact]
    public async Task Signing_in_with_an_account_there_still_needs_the_notice_and_names_it()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, enrolMfa: false);
        using var client = host.NewClient();
        var version = (await LogonNoticeTests.OptionsAsync(client)).GetProperty("noticeVersion").GetString();

        var refused = await SignInPageAuditTests.PostFormAsync(client, "/account/login",
            ("Input.Email", officer.Email), ("Input.Password", ApiTestHost.Password), ("NoticeVersion", ""));
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Empty(await host.SessionsOfAsync(officer.UserId));

        var response = await SignInPageAuditTests.PostFormAsync(client, "/account/login",
            ("Input.Email", officer.Email), ("Input.Password", ApiTestHost.Password));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal([(AuthenticationActions.SignIn, version)], await LogonNoticeTests.SignInRowsAsync(host, officer.UserId));
    }
}

/// <summary>An agency's own server with the project panel left on: the notice is across the top, above the panel and the card.</summary>
public sealed class LogonNoticeWithoutTheDemoTests(BuiltByWithoutTheDemoTests.AgencyHost host) : IClassFixture<BuiltByWithoutTheDemoTests.AgencyHost>
{
    [Fact]
    public async Task The_notice_comes_before_the_page_s_first_button()
    {
        using var client = host.NewClient();

        var html = await client.Http.GetStringAsync("/account/login");

        Assert.InRange(html.IndexOf(LogonNotice.Statements, StringComparison.Ordinal), 1, html.IndexOf("<button", StringComparison.Ordinal));
        Assert.Equal(1, html.Split(LogonNotice.Statements).Length - 1);
        Assert.Contains("id=\"about-title\"", html);
    }

    /// <summary>Such a server refuses the demo's form, and its officers enter real information.</summary>
    [Fact]
    public async Task The_panel_has_neither_the_demo_s_button_nor_its_words()
    {
        using var client = host.NewClient();

        var html = await client.Http.GetStringAsync("/account/login");

        Assert.Contains("id=\"about-title\"", html);
        Assert.DoesNotContain("handler=Demo", html);
        Assert.DoesNotContain("live demo", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("real information", html);
        Assert.Contains("<title>Sign in — Authority Records</title>", html);
    }

    [Fact]
    public async Task A_form_without_the_present_notice_opens_the_page_at_its_top_with_the_message_above_the_notice()
    {
        using var client = host.NewClient();

        var response = await SignInPageAuditTests.PostFormAsync(client, "/account/login",
            ("Input.Email", "nobody@example.test"), ("Input.Password", "not-the-password"), ("NoticeVersion", "0123456789abcdef"));

        var html = await response.Content.ReadAsStringAsync();
        Assert.InRange(html.IndexOf(LoginModel.NoticeNotShownMessage, StringComparison.Ordinal), 1, html.IndexOf(LogonNotice.Statements, StringComparison.Ordinal));
        Assert.True(html.IndexOf("id=\"about-title\"", StringComparison.Ordinal) < html.IndexOf("id=\"sign-in\"", StringComparison.Ordinal));
    }
}

/// <summary>An installation whose CSA asks for a separate act (<c>Checkbox</c>) and for its own paragraph.</summary>
public sealed partial class LogonNoticeCheckboxTests(LogonNoticeCheckboxTests.CheckboxHost host) : IClassFixture<LogonNoticeCheckboxTests.CheckboxHost>
{
    private const string Paragraph = "Report misuse to the CSO <cso@example.test> & the watch commander.";

    [Fact]
    public async Task The_sign_in_form_alone_asks_for_the_tick_and_the_installation_s_paragraph_is_shown_as_text()
    {
        using var client = host.NewClient();

        var html = await client.Http.GetStringAsync("/account/login");

        Assert.DoesNotContain("<cso@example.test>", html);
        Assert.Contains(Paragraph, WebUtility.HtmlDecode(html));
        var forms = Forms().Matches(html);
        Assert.Equal(2, forms.Count);
        var asking = Assert.Single(forms, form => form.Value.Contains("name=\"NoticeAcknowledged\"", StringComparison.Ordinal));
        Assert.Matches("type=\"checkbox\" name=\"NoticeAcknowledged\" value=\"true\"[^>]* required", asking.Value);
        Assert.Contains("name=\"Input.Password\"", asking.Value);
        Assert.DoesNotContain("acknowledges the notice above", html);

        var options = await LogonNoticeTests.OptionsAsync(client);
        Assert.Contains(Paragraph, options.GetProperty("notice").GetString());
        Assert.Equal("checkbox", options.GetProperty("noticeAcknowledgement").GetString());
    }

    [Theory]
    [InlineData("/account/login")]
    [InlineData("/account/login?NoticeAcknowledged=true")] // a link does not tick the box
    public async Task An_unticked_sign_in_form_is_refused_with_the_notice_still_shown_and_a_ticked_one_signs_in(string address)
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, enrolMfa: false);
        using var client = host.NewClient();
        var before = (await host.AuthenticationRowsAsync()).Count;

        var unticked = await SignInPageAuditTests.PostFormAsync(client, address,
            ("Input.Email", officer.Email), ("Input.Password", ApiTestHost.Password));

        Assert.Equal(HttpStatusCode.OK, unticked.StatusCode);
        var html = await unticked.Content.ReadAsStringAsync();
        Assert.Contains(LogonNotice.Statements, html);
        Assert.Contains(LoginModel.NoticeNotTickedMessage, html);
        Assert.Equal(AuthenticationActions.NoticeNotAcknowledged, Assert.Single((await host.AuthenticationRowsAsync()).Skip(before)).ActionType);
        Assert.Empty(await host.SessionsOfAsync(officer.UserId));

        var ticked = await SignInPageAuditTests.PostFormAsync(client, address,
            ("Input.Email", officer.Email), ("Input.Password", ApiTestHost.Password), ("NoticeAcknowledged", "true"));

        Assert.Equal(HttpStatusCode.Redirect, ticked.StatusCode);
        var version = (await LogonNoticeTests.OptionsAsync(client)).GetProperty("noticeVersion").GetString();
        Assert.Equal([(AuthenticationActions.SignIn, version)], await LogonNoticeTests.SignInRowsAsync(host, officer.UserId));
    }

    [Fact]
    public async Task The_demo_button_needs_no_tick()
    {
        using var client = host.NewClient();

        Assert.Equal(HttpStatusCode.Redirect, (await DemoLandingTests.ClickDemoAsync(client, "/account/login")).StatusCode);
    }

    [GeneratedRegex("<form.*?</form>", RegexOptions.Singleline)]
    private static partial Regex Forms();

    public sealed class CheckboxHost : ApiTestHost
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Demo:Enabled", "true");
            builder.UseSetting("About:Enabled", "true");
            builder.UseSetting("Authentication:LogonNotice:Acknowledgement", "Checkbox");
            builder.UseSetting("Authentication:LogonNotice:Text", Paragraph);
        }
    }
}
