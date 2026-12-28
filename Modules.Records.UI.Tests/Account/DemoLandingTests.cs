using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.UI.Pages.Account;
using Modules.Records.UI.Tests.Api;
using global::Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Account;

/// <summary>
/// Where "Explore the live demo" on the classic sign-in page lands (Documents/ui-demo-plan-2026-11.md, Brief F): the
/// React app's home, unless the visitor followed a link to a page, classic or React, which it then opens. Only a page
/// on this site is followed. A sign-in with a password lands where it always has. Driven through the real page, as a
/// browser would: the rendered demo form's own action and antiforgery token are what is posted.
/// </summary>
public sealed partial class DemoLandingTests(DemoLandingTests.DemoHost host) : IClassFixture<DemoLandingTests.DemoHost>
{
    [Fact]
    public async Task The_demo_button_signs_a_new_visitor_in_and_lands_on_the_React_app()
    {
        using var client = host.NewClient();

        var response = await ClickDemoAsync(client, "/account/login");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/app/start", response.Headers.Location?.OriginalString);
        var me = await client.Http.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        var user = await me.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.True(user.GetProperty("isDemoUser").GetBoolean());
        Assert.EndsWith("@" + Modules.Records.UI.Demo.DemoUserDefaults.VisitorEmailDomain, user.GetProperty("email").GetString());
    }

    [Fact]
    public async Task A_signed_out_visit_to_the_bare_address_still_lands_on_the_React_app()
    {
        using var client = host.NewClient();

        // The site root sends a signed-out visitor to sign in with ReturnUrl=/ (the cookie challenge), which names no page.
        var root = await client.Http.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, root.StatusCode);
        var signIn = root.Headers.Location!;
        Assert.Equal("/account/login", signIn.AbsolutePath);
        Assert.Equal("/", System.Web.HttpUtility.ParseQueryString(signIn.Query)["ReturnUrl"]);

        var response = await ClickDemoAsync(client, signIn.PathAndQuery);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/app/start", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task The_project_panel_describes_what_is_built_and_the_stack_in_use()
    {
        using var client = host.NewClient();

        var html = await client.Http.GetStringAsync("/account/login");

        var stack = Regex.Match(html, "class=\"ar-auth-about-stack\"[^>]*>(?<body>.*?)</div>", RegexOptions.Singleline).Groups["body"].Value;
        var chips = Regex.Matches(stack, "<span>(.*?)</span>").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).ToArray();
        Assert.Equal(
            ["C#", ".NET 10", "ASP.NET Core", "React", "TypeScript", "PostgreSQL", "EF Core", "REST API + OpenAPI",
             "CQRS", "Domain-driven design", "Docker", "AWS", "GitHub Actions", "xUnit", "Playwright"],
            chips);

        var list = Regex.Match(html, "class=\"ar-auth-about-list\"[^>]*>(?<body>.*?)</ul>", RegexOptions.Singleline).Groups["body"].Value;
        Assert.InRange(Regex.Matches(list, "<li>").Count, 6, 8);
        Assert.Contains("Warrants and protection orders", list);
        Assert.Contains("audit of every view, search, print and change", list);
        Assert.Contains("One app on every screen", list);
        Assert.Contains("Screens that fit the role", list);
        // Not built yet, so not promised.
        Assert.DoesNotContain("offline", list, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("expun", list, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Explore the live demo", html);
        Assert.Contains("href=\"/app/features\"", html);
        Assert.Contains("href=\"/app/about\"", html);
    }

    /// <summary>The button the public site shows: pressed twice, it is one visit in the list of who tried the demo (roadmap 0.1).</summary>
    [Fact]
    public async Task The_panel_s_demo_button_is_sent_once()
    {
        using var client = host.NewClient();
        Demo.DemoVisitsTests.AssertDemoButtonIsSentOnce(await client.Http.GetStringAsync("/account/login"), "Explore the live demo");
    }

    /// <summary>With nobody named, no empty line and no link out of the site.</summary>
    [Fact]
    public async Task The_page_names_nobody_and_links_to_no_repository_when_nothing_is_configured()
    {
        using var client = host.NewClient();

        var html = await client.Http.GetStringAsync("/account/login");

        Assert.DoesNotContain("ar-auth-about-links", html);
        Assert.DoesNotContain("github.com", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("href=\"http", html, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The picture is the page's first impression, so a renamed or forgotten file must not leave a hole.</summary>
    [Fact]
    public async Task Every_picture_on_the_page_is_served_and_described()
    {
        using var client = host.NewClient();
        var html = await client.Http.GetStringAsync("/account/login");

        var pictures = Regex.Matches(html, "<img[^>]*>").Select(m => m.Value).ToArray();
        Assert.Equal(2, pictures.Length);
        foreach (var picture in pictures)
        {
            Assert.Matches("alt=\"[^\"]{20,}\"", picture);
            var file = await client.Http.GetAsync(Regex.Match(picture, "src=\"([^\"]+)\"").Groups[1].Value);
            Assert.Equal(HttpStatusCode.OK, file.StatusCode);
            Assert.Equal("image/webp", file.Content.Headers.ContentType?.MediaType);
        }
    }

    /// <summary>
    /// The sign-in card is far below the picture, and a phone does not scroll to a focused field, so after a refused sign-in the card
    /// comes first, with the reason; on a first visit it comes last.
    /// </summary>
    [Fact]
    public async Task A_refused_sign_in_puts_the_card_and_the_reason_first()
    {
        using var client = host.NewClient();
        var first = await client.Http.GetStringAsync("/account/login");
        Assert.DoesNotContain("autofocus", first);
        Assert.True(first.IndexOf("id=\"about-more-title\"", StringComparison.Ordinal) < first.IndexOf("id=\"Input_Email\"", StringComparison.Ordinal));

        var response = await SignInPageAuditTests.PostFormAsync(client, "/account/login",
            ("Input.Email", "nobody@example.test"), ("Input.Password", "not-the-password"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Matches("<input(?=[^>]*id=\"Input_Email\")[^>]*autofocus", html);
        // The reason stands before the field that takes the focus, so the field names it for a screen reader.
        Assert.Matches("<input(?=[^>]*id=\"Input_Email\")[^>]*aria-describedby=\"sign-in-message\"", html);
        var message = MessageBox().Match(html);
        Assert.Contains(LoginModel.FailedSignInMessage, message.Value);
        Assert.InRange(message.Index, html.IndexOf("id=\"logon-notice\"", StringComparison.Ordinal), html.IndexOf("id=\"about-title\"", StringComparison.Ordinal));
        Assert.Single(Regex.Matches(html, "id=\"logon-notice\""));
        Assert.Single(Regex.Matches(html, "id=\"Input_Email\""));
    }

    /// <summary>With nothing to say but beside the fields, the email field names its own message, not a box that is not there.</summary>
    [Fact]
    public async Task An_empty_sign_in_form_names_the_message_beside_the_field()
    {
        using var client = host.NewClient();

        var response = await SignInPageAuditTests.PostFormAsync(client, "/account/login", ("Input.Email", ""), ("Input.Password", ""));

        var html = await response.Content.ReadAsStringAsync();
        Assert.Matches("<input(?=[^>]*id=\"Input_Email\")[^>]*aria-describedby=\"Input_Email_error\"", html);
        Assert.Matches("<span[^>]*id=\"Input_Email_error\"[^>]*>[^<]+</span>", html);
    }

    /// <summary>
    /// The notice is in the card, so the page opens on the card, and no field takes the focus: the notice is to be read first. "Read
    /// it, then sign in" stands above the notice, where a small phone shows it.
    /// </summary>
    [Fact]
    public async Task A_sign_in_without_the_present_notice_opens_the_page_on_the_card_with_the_notice_and_the_message()
    {
        using var client = host.NewClient();

        var response = await SignInPageAuditTests.PostFormAsync(client, "/account/login",
            ("Input.Email", "nobody@example.test"), ("Input.Password", "not-the-password"), ("NoticeVersion", "0123456789abcdef"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        var message = MessageBox().Match(html);
        Assert.Contains(LoginModel.NoticeNotShownMessage, message.Value);
        Assert.Contains("role=\"alert\"", message.Value);
        Assert.InRange(message.Index, html.IndexOf("id=\"sign-in\"", StringComparison.Ordinal), html.IndexOf("id=\"logon-notice\"", StringComparison.Ordinal));
        Assert.True(html.IndexOf("id=\"Input_Email\"", StringComparison.Ordinal) < html.IndexOf("id=\"about-title\"", StringComparison.Ordinal));
        Assert.Single(Regex.Matches(html, "id=\"sign-in-message\""));
        Assert.DoesNotContain("autofocus", html);
    }

    [Theory]
    [InlineData("/incidents/3f1c2a0e-5d4b-4c8a-9e7f-1a2b3c4d5e6f")] // a classic page
    [InlineData("/app/incidents?sort=incident&desc=false")] // a React route, with its search parameters
    [InlineData("/app/")]
    public async Task A_demo_sign_in_from_a_link_to_a_page_opens_that_page(string page)
    {
        using var client = host.NewClient();

        var response = await ClickDemoAsync(client, $"/account/login?returnUrl={Uri.EscapeDataString(page)}");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(page, response.Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData("/?utm_source=newsletter")] // the site root with only a query names no page either
    [InlineData("/#top")]
    public async Task A_demo_sign_in_from_the_bare_address_with_a_query_lands_on_the_React_app(string returnUrl)
    {
        using var client = host.NewClient();

        var response = await ClickDemoAsync(client, $"/account/login?returnUrl={Uri.EscapeDataString(returnUrl)}");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/app/start", response.Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData("https://evil.example/incidents")]
    [InlineData("//evil.example/incidents")]
    [InlineData("/\\evil.example/incidents")]
    [InlineData("https:evil.example")]
    [InlineData("javascript:alert(1)")]
    public async Task A_demo_sign_in_never_leaves_the_site(string returnUrl)
    {
        using var client = host.NewClient();

        // A crafted link to the sign-in page: the page carries it to the demo form, and the handler refuses to follow it.
        var response = await ClickDemoAsync(client, $"/account/login?returnUrl={Uri.EscapeDataString(returnUrl)}");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/app/start", response.Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData("/incidents/\u00e9")]
    [InlineData("/names?q=Jos\u00e9")]
    [InlineData("/incidents\r\nX-Injected: 1")]
    [InlineData("/incidents\tx")]
    [InlineData("/incidents\u007f")]
    public async Task A_demo_sign_in_from_a_link_the_server_cannot_redirect_to_lands_on_the_React_app(string returnUrl)
    {
        using var client = host.NewClient();

        // Not percent-encoded, as no link the app or the sign-in challenge makes is: a Location header cannot carry it.
        var response = await ClickDemoAsync(client, $"/account/login?returnUrl={Uri.EscapeDataString(returnUrl)}");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/app/start", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task After_a_wrong_password_the_demo_button_still_opens_the_page_asked_for()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = host.NewClient();

        var refused = await SignInPageAuditTests.PostFormAsync(client, "/account/login?returnUrl=%2Fincidents",
            ("Input.Email", officer.Email), ("Input.Password", "not-the-password"));
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        var response = await SubmitDemoFormAsync(client, await refused.Content.ReadAsStringAsync(), "the refused sign-in page");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/incidents", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task A_demo_sign_in_posted_without_the_page_never_leaves_the_site_either()
    {
        using var client = host.NewClient();

        var response = await SignInPageAuditTests.PostFormAsync(client,
            $"/Account/Login?handler=Demo&returnUrl={Uri.EscapeDataString("https://evil.example/")}");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/app/start", response.Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData(null, "/")]
    [InlineData("/", "/")]
    [InlineData("/incidents", "/incidents")]
    public async Task A_password_sign_in_lands_where_it_always_has(string? returnUrl, string landing)
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = host.NewClient();
        var page = returnUrl is null ? "/account/login" : $"/account/login?returnUrl={Uri.EscapeDataString(returnUrl)}";

        var password = await SignInPageAuditTests.PostFormAsync(client, page,
            ("Input.Email", officer.Email), ("Input.Password", ApiTestHost.Password));
        Assert.Equal(HttpStatusCode.Redirect, password.StatusCode);
        var code = await SignInPageAuditTests.PostFormAsync(client, password.Headers.Location!.OriginalString,
            ("Input.Code", Totp.Code(officer.AuthenticatorKey!)));

        Assert.Equal(HttpStatusCode.Redirect, code.StatusCode);
        Assert.Equal(landing, code.Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData(null, "/")]
    [InlineData("/incidents", "/incidents")]
    public async Task A_password_sign_in_without_a_second_factor_lands_where_it_always_has(string? returnUrl, string landing)
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, enrolMfa: false);
        using var client = host.NewClient();
        var page = returnUrl is null ? "/account/login" : $"/account/login?returnUrl={Uri.EscapeDataString(returnUrl)}";

        var response = await SignInPageAuditTests.PostFormAsync(client, page,
            ("Input.Email", officer.Email), ("Input.Password", ApiTestHost.Password));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(landing, response.Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData("/Account/Login?handler=Demo", "/")]
    [InlineData("/Account/Login?handler=Demo&returnUrl=%2Fincidents", "/incidents")]
    public async Task After_a_refused_demo_button_the_password_form_signs_in_to_the_account_typed(string demo, string landing)
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, enrolMfa: false);
        using var client = host.NewClient();

        // The page that answers a refused demo button is at the demo form's address.
        var refused = await SignInPageAuditTests.PostFormAsync(client, demo, ("DemoRole", "chief"));
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        var html = await refused.Content.ReadAsStringAsync();
        // Why it was refused is said once, at the top: on a phone the sign-in card is below the fold.
        Assert.Equal(2, html.Split(LoginModel.DemoRoleNotOfferedMessage).Length);
        Assert.True(html.IndexOf(LoginModel.DemoRoleNotOfferedMessage, StringComparison.Ordinal) < html.IndexOf("id=\"about-title\"", StringComparison.Ordinal));
        Assert.DoesNotContain("field-validation-error", html); // the empty email and password are not the demo button's
        var response = await SubmitPasswordFormAsync(client, html, demo, officer.Email, ApiTestHost.Password);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(landing, response.Headers.Location?.OriginalString);
        Assert.Equal(AuthenticationActions.SignIn, Assert.Single(await LogonNoticeTests.SignInRowsAsync(host, officer.UserId)).Action);
    }

    /// <summary>
    /// Submits the password form in <paramref name="html"/> as a browser would: to its action, or to the page's own
    /// <paramref name="address"/> when it has none.
    /// </summary>
    private static async Task<HttpResponseMessage> SubmitPasswordFormAsync(
        ApiClient client, string html, string address, string email, string password)
    {
        var form = Assert.Single(Forms().Matches(html), f => f.Value.Contains("name=\"Input.Password\"", StringComparison.Ordinal));
        var action = form.Groups["action"] is { Success: true } own ? WebUtility.HtmlDecode(own.Value) : address;

        return await client.Http.PostAsync(action, new FormUrlEncodedContent(
        [
            new KeyValuePair<string, string>("__RequestVerificationToken", WebUtility.HtmlDecode(Antiforgery().Match(form.Value).Groups[1].Value)),
            new KeyValuePair<string, string>("NoticeVersion", SignInPageAuditTests.NoticeVersionField().Match(form.Value).Groups[1].Value),
            new KeyValuePair<string, string>("Input.Email", email),
            new KeyValuePair<string, string>("Input.Password", password),
        ]));
    }

    /// <summary>Opens the sign-in page at <paramref name="page"/> and submits its "Explore the live demo" form as rendered.</summary>
    internal static async Task<HttpResponseMessage> ClickDemoAsync(ApiClient client, string page)
        => await SubmitDemoFormAsync(client, await client.Http.GetStringAsync(page), page);

    /// <summary>Submits the "Explore the live demo" form in <paramref name="html"/>, with its action and fields as rendered.</summary>
    private static async Task<HttpResponseMessage> SubmitDemoFormAsync(ApiClient client, string html, string page)
    {
        var form = DemoForm().Match(html);
        Assert.True(form.Success, $"{page} rendered no demo form.");
        Assert.Contains("Explore the live demo", form.Groups["body"].Value);
        var token = Antiforgery().Match(form.Groups["body"].Value);
        Assert.True(token.Success, "The demo form has no antiforgery token.");

        return await client.Http.PostAsync(WebUtility.HtmlDecode(form.Groups["action"].Value), new FormUrlEncodedContent(
        [
            new KeyValuePair<string, string>("__RequestVerificationToken", WebUtility.HtmlDecode(token.Groups[1].Value)),
        ]));
    }

    [GeneratedRegex("<div[^>]*id=\"sign-in-message\".*?</div>", RegexOptions.Singleline)]
    private static partial Regex MessageBox();

    [GeneratedRegex("<form[^>]*action=\"(?<action>[^\"]*handler=Demo[^\"]*)\"[^>]*>(?<body>.*?)</form>", RegexOptions.Singleline)]
    internal static partial Regex DemoForm();

    [GeneratedRegex("<form(?:[^>]*?\\saction=\"(?<action>[^\"]*)\")?[^>]*>.*?</form>", RegexOptions.Singleline)]
    private static partial Regex Forms();

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex Antiforgery();

    /// <summary>The demo on, with a visitor account per click and the project panel shown, as on the public site.</summary>
    public sealed class DemoHost : ApiTestHost
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Demo:Enabled", "true");
            builder.UseSetting("About:Enabled", "true");
        }
    }
}

/// <summary>
/// The sign-in card's own demo button, shown when the project panel is hidden, carries the page asked for as the
/// panel's does, and adds no return address when none was asked for.
/// </summary>
public sealed class DemoCardFormTests(DemoCardFormTests.CardHost host) : IClassFixture<DemoCardFormTests.CardHost>
{
    /// <summary>The demo on and the project panel hidden.</summary>
    public sealed class CardHost : ApiTestHost
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Demo:Enabled", "true");
        }
    }

    [Theory]
    [InlineData("/account/login", null)]
    [InlineData("/account/login?returnUrl=%2Fincidents%3Fq%3D1", "/incidents?q=1")]
    public async Task The_card_s_demo_form_carries_the_page_asked_for(string page, string? returnUrl)
    {
        using var client = host.NewClient();

        var html = await client.Http.GetStringAsync(page);

        var form = DemoLandingTests.DemoForm().Match(html);
        Assert.True(form.Success, $"{page} rendered no demo form.");
        Assert.Contains("Try the demo", form.Groups["body"].Value);
        // The notice above it in the card is the sign-in form's: a visitor acknowledges none.
        Assert.DoesNotContain("Notice", form.Groups["body"].Value);
        Assert.DoesNotContain("acknowledges", form.Groups["body"].Value);
        var action = new Uri(new Uri("https://localhost"), WebUtility.HtmlDecode(form.Groups["action"].Value));
        Assert.Equal("/Account/Login", action.AbsolutePath);
        var query = System.Web.HttpUtility.ParseQueryString(action.Query);
        Assert.Equal("Demo", query["handler"]);
        Assert.Equal(returnUrl, query["returnUrl"]);
        Assert.Equal(returnUrl is null ? 1 : 2, query.Count);
    }

    [Fact]
    public async Task A_refused_demo_sign_in_keeps_the_page_asked_for_on_the_demo_form()
    {
        using var client = host.NewClient();

        // The demo has no such role, so the page comes back with its message and the demo form again.
        var refused = await SignInPageAuditTests.PostFormAsync(client, "/Account/Login?handler=Demo&returnUrl=%2Fincidents", ("DemoRole", "chief"));
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);

        var form = DemoLandingTests.DemoForm().Match(await refused.Content.ReadAsStringAsync());
        Assert.True(form.Success, "The refused page rendered no demo form.");
        var action = new Uri(new Uri("https://localhost"), WebUtility.HtmlDecode(form.Groups["action"].Value));
        Assert.Equal("/incidents", System.Web.HttpUtility.ParseQueryString(action.Query)["returnUrl"]);
    }
}

/// <summary>A server without the demo, the project panel hidden: its card offers no demo, which its handler would refuse.</summary>
public sealed class NoDemoCardFormTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task The_card_has_the_sign_in_form_alone()
    {
        using var client = host.NewClient();

        var html = await client.Http.GetStringAsync("/account/login");

        Assert.Contains("name=\"Input.Password\"", html);
        Assert.DoesNotContain("handler=Demo", html);
        Assert.DoesNotContain("Try the demo", html);
    }
}
