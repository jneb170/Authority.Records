using System.Net;
using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.UI.Services;
using Modules.Records.UI.Tests.Api;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Account;

/// <summary>
/// Roadmap 1.5 PR 2 through the real host: the session lives on the server (D1, D2), so a copy of its cookie stops working
/// at sign-out or replacement, on the API and on pages alike; the cookies are <c>__Host-</c> cookies (D3); signing out is a
/// POST (D23); and an antiforgery token belongs to one session (D22).
/// </summary>
public sealed class ServerSessionTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task The_session_two_factor_and_antiforgery_cookies_are_host_prefixed_secure_and_scoped_to_the_host()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = host.NewClient();

        var antiforgery = await client.Http.GetAsync("/api/v1/auth/antiforgery");
        AssertHostCookie(antiforgery, SessionCookies.Antiforgery);
        client.AntiforgeryToken = await TokenOfAsync(antiforgery);

        var password = await client.PostPasswordAsync(officer.Email, ApiTestHost.Password);
        AssertHostCookie(password, SessionCookies.TwoFactorUserId);

        await client.RefreshAntiforgeryTokenAsync();
        var code = await client.PostAsync("/api/v1/auth/sign-in/mfa", new { code = Totp.Code(officer.AuthenticatorKey!) });
        var session = AssertHostCookie(code, SessionCookies.Application);
        Assert.Contains("; httponly", session);
        Assert.Contains("; samesite=lax", session);
        Assert.DoesNotContain(SetCookies(code), c => c.StartsWith(".AspNetCore.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_cookie_replayed_after_sign_out_is_refused_on_the_api_and_on_pages_and_writes_no_more_rows()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = host.NewClient();
        var signedIn = await client.SignInAsync(officer);
        var cookie = CookieOf(signedIn, SessionCookies.Application);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/v1/auth/sign-out")).StatusCode);
        var rowsAfterSignOut = (await host.AuditRowsForAsync(officer.UserId)).Count;

        using var copy = CopyWith(cookie);
        var me = await copy.GetAsync("/api/v1/auth/me");
        Assert.Equal("unauthenticated", Problem.Code(await Problem.ReadAsync(me, HttpStatusCode.Unauthorized)));
        // The refused cookie is deleted.
        Assert.Contains(SetCookies(me), c => c.StartsWith(SessionCookies.Application + "=;", StringComparison.Ordinal));

        var page = await copy.GetAsync("/incidents");
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.Contains("/account/login", page.Headers.Location!.OriginalString, StringComparison.OrdinalIgnoreCase);

        var rows = await host.AuditRowsForAsync(officer.UserId);
        Assert.Equal(rowsAfterSignOut, rows.Count);
        Assert.Equal(AuthenticationActions.SignOut, rows.Where(r => r.Category == AuditCategories.Authentication).Last().ActionType);
    }

    [Fact]
    public async Task A_cookie_replaced_by_a_new_sign_in_is_refused_and_the_new_one_works()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = host.NewClient();
        var first = CookieOf(await client.SignInAsync(officer), SessionCookies.Application);
        var second = CookieOf(await client.SignInAsync(officer), SessionCookies.Application);

        using var old = CopyWith(first);
        Assert.Equal(HttpStatusCode.Unauthorized, (await old.GetAsync("/api/v1/auth/me")).StatusCode);
        using var current = CopyWith(second);
        Assert.Equal(HttpStatusCode.OK, (await current.GetAsync("/api/v1/auth/me")).StatusCode);

        var replaced = Assert.Single(await host.AuditRowsForAsync(officer.UserId), r => r.ActionType == AuthenticationActions.SessionReplaced);
        Assert.Equal(AuditCategories.Authentication, replaced.Category);
    }

    [Fact]
    public async Task Opening_the_sign_out_page_does_not_sign_out_and_its_post_does()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);

        var page = await client.Http.GetAsync("/account/logout");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("Sign out", await page.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode);

        // Without the page's antiforgery token the post signs nothing out: the page is shown again.
        var forged = await client.Http.PostAsync("/account/logout", new FormUrlEncodedContent([]));
        Assert.Equal(HttpStatusCode.Redirect, forged.StatusCode);
        Assert.Contains("/account/logout", forged.Headers.Location!.OriginalString, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode);

        var signedOut = await SignInPageAuditTests.PostFormAsync(client, "/account/logout");
        Assert.Equal(HttpStatusCode.Redirect, signedOut.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Signing_out_from_a_page_whose_session_ended_meanwhile_goes_to_the_sign_in_page()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var page = await client.Http.GetStringAsync("/account/logout");
        var token = System.Text.RegularExpressions.Regex.Match(page, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(token.Success);

        // Another tab signs the session out while this page is open.
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/v1/auth/sign-out")).StatusCode);

        var late = await client.Http.PostAsync("/account/logout", new FormUrlEncodedContent(
            [new KeyValuePair<string, string>("__RequestVerificationToken", WebUtility.HtmlDecode(token.Groups[1].Value))]));
        Assert.Equal(HttpStatusCode.Redirect, late.StatusCode);
        Assert.Contains("/account/login", late.Headers.Location!.OriginalString, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task An_antiforgery_token_from_another_session_of_the_same_user_is_refused()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var tokenOfFirstSession = client.AntiforgeryToken;

        // The same browser signs in again: the same user and the same antiforgery cookie, but a new session.
        await client.SignInAsync(officer);
        var fresh = client.AntiforgeryToken;

        client.AntiforgeryToken = tokenOfFirstSession;
        var refused = await client.PostAsync("/api/v1/auth/sign-out");
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(refused, HttpStatusCode.BadRequest)));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode);

        client.AntiforgeryToken = fresh;
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/v1/auth/sign-out")).StatusCode);
    }

    [Fact]
    public async Task An_open_circuit_of_an_ended_session_fails_its_next_revalidation()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var principal = await PrincipalOfAsync(officer, await OpenSessionOfAsync(officer));
        var provider = Provider();

        Assert.True(await ValidateAsync(provider, principal));

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/v1/auth/sign-out")).StatusCode);

        Assert.False(await ValidateAsync(provider, principal));
    }

    [Fact]
    public async Task Work_the_host_runs_as_a_user_keeps_its_user_at_each_revalidation_and_writes_no_row()
    {
        // The demo seeder sets the demo administrator on its scope; the provider re-checks that user every minute while it
        // seeds. It never came through a cookie, so it has no session to end.
        var admin = await host.CreateUserAsync(RoleNames.Admin);
        ClaimsPrincipal principal;
        using (var scope = host.Services.CreateScope())
        {
            var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
            principal = await signIn.CreateUserPrincipalAsync((await signIn.UserManager.FindByIdAsync(admin.UserId.ToString()))!);
        }
        var provider = Provider(circuit: false);

        Assert.True(await ValidateAsync(provider, principal));
        Assert.True(await ValidateAsync(provider, principal));
        Assert.DoesNotContain(await host.AuditRowsForAsync(admin.UserId), r => r.Category == AuditCategories.Authentication);
    }

    [Fact]
    public async Task An_open_circuit_whose_account_can_no_longer_sign_in_ends_its_session_on_the_server_with_one_row()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var sessionId = await OpenSessionOfAsync(officer);
        var principal = await PrincipalOfAsync(officer, sessionId);
        var provider = Provider();
        using (var scope = host.Services.CreateScope())
        {
            // Deactivated, as an administrator does on the Users page (here without the stamp it would also rotate).
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByIdAsync(officer.UserId.ToString()))!;
            user.IsActive = false;
            Assert.True((await users.UpdateAsync(user)).Succeeded);
        }

        Assert.False(await ValidateAsync(provider, principal));
        Assert.False(await ValidateAsync(provider, principal));

        // The cookie of the same session is refused too, without waiting for its own stamp check.
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
        var revoked = Assert.Single(await host.AuditRowsForAsync(officer.UserId), r => r.ActionType == AuthenticationActions.SessionRevoked);
        Assert.Equal(sessionId, revoked.SessionId);
        Assert.Equal("CircuitRevalidation", revoked.EventType);
        // From the circuit, with its client's address, not from background work.
        Assert.Equal(AuditSources.Web, revoked.Source);
        Assert.Equal(CircuitAddress, revoked.ClientAddress);
    }

    [Fact]
    public async Task A_circuit_left_behind_by_a_re_issued_cookie_does_not_end_the_session()
    {
        // Tab A's circuit holds the user from the request that opened it. Tab B enrols an authenticator: the stamp moves
        // and the cookie is issued again with the same session id and the new stamp.
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var sessionId = await OpenSessionOfAsync(officer);
        var circuitPrincipal = await PrincipalOfAsync(officer, sessionId);
        using (var scope = host.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            await users.UpdateSecurityStampAsync((await users.FindByIdAsync(officer.UserId.ToString()))!);
        }
        var reissued = await PrincipalOfAsync(officer, sessionId);
        var provider = Provider();

        // The old circuit becomes anonymous; the session, which the new cookie carries, stays open.
        Assert.False(await ValidateAsync(provider, circuitPrincipal));
        Assert.True(await ValidateAsync(provider, reissued));
        Assert.Null(RowOf(sessionId).EndedUtc);
        Assert.DoesNotContain(await host.AuditRowsForAsync(officer.UserId), r => r.ActionType == AuthenticationActions.SessionRevoked);
    }

    [Fact]
    public async Task An_open_circuit_ends_when_another_sign_in_finds_that_its_user_must_set_a_new_password()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var sessionId = await OpenSessionOfAsync(officer);
        var principal = await PrincipalOfAsync(officer, sessionId);
        var provider = Provider();
        Assert.True(await ValidateAsync(provider, principal));
        using (var scope = host.Services.CreateScope())
        {
            // As a sign-in elsewhere saves it (roadmap 1.5, D14): the security stamp stays.
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByIdAsync(officer.UserId.ToString()))!;
            user.PasswordChangeRequired = PasswordChangeReasons.Listed;
            Assert.True((await users.UpdateAsync(user)).Succeeded);
        }

        Assert.False(await ValidateAsync(provider, principal));

        // The session stays: its own requests are confined to the new password, not signed out.
        Assert.Null(RowOf(sessionId).EndedUtc);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_cookie_with_no_session_id_or_an_unknown_one_is_refused_and_deleted_with_one_row(bool unknownId)
    {
        // As a cookie issued before 1.5 (no row) or before 1.4 (no id) would be, made with the host's own keys.
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        var principal = await PrincipalOfAsync(officer, unknownId ? SignInAuditRecorder.NewSessionId() : null);
        ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim(SignInSecurityOptions.AmrClaimType, SignInSecurityOptions.MfaAmrValue));
        var options = host.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<
            Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        var now = DateTimeOffset.UtcNow;
        var ticket = new Microsoft.AspNetCore.Authentication.AuthenticationTicket(principal,
            new Microsoft.AspNetCore.Authentication.AuthenticationProperties { IssuedUtc = now, ExpiresUtc = now.AddHours(1) },
            IdentityConstants.ApplicationScheme);
        using var copy = CopyWith($"{SessionCookies.Application}={options.TicketDataFormat.Protect(ticket)}");

        for (var i = 0; i < 2; i++)
        {
            var me = await copy.GetAsync("/api/v1/auth/me");
            Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
            Assert.Contains(SetCookies(me), c => c.StartsWith(SessionCookies.Application + "=;", StringComparison.Ordinal));
        }

        var row = Assert.Single(await host.AuditRowsForAsync(officer.UserId), r => r.Category == AuditCategories.Authentication);
        Assert.Equal(AuthenticationActions.SessionRevoked, row.ActionType);
        Assert.Equal(unknownId
            ? "Session ended by the server: the server holds no record of it."
            : "Session ended by the server: it has no session id, so the server holds no record of it.", row.Message);
    }

    [Fact]
    public void Identitys_other_cookies_are_host_prefixed_too()
    {
        var cookies = host.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<
            Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>>();
        Assert.Equal(SessionCookies.Application, cookies.Get(IdentityConstants.ApplicationScheme).Cookie.Name);
        Assert.Equal(SessionCookies.TwoFactorUserId, cookies.Get(IdentityConstants.TwoFactorUserIdScheme).Cookie.Name);
        // The code must follow the password within minutes, however often its page is loaded.
        Assert.False(cookies.Get(IdentityConstants.TwoFactorUserIdScheme).SlidingExpiration);
        Assert.Equal(SessionCookies.TwoFactorRememberMe, cookies.Get(IdentityConstants.TwoFactorRememberMeScheme).Cookie.Name);
        Assert.Equal(SessionCookies.External, cookies.Get(IdentityConstants.ExternalScheme).Cookie.Name);
        Assert.Equal(SessionCookies.Antiforgery, host.Services.GetRequiredService<
            Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Antiforgery.AntiforgeryOptions>>().Value.Cookie.Name);
    }

    [Fact]
    public void The_session_cookies_ticket_does_not_slide_and_lasts_twelve_hours()
    {
        // D3 (roadmap 1.5 PR 3a): the session's row decides how long it lasts and when it locks; the ticket is a backstop.
        var application = host.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<
            Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        Assert.False(application.SlidingExpiration);
        Assert.Equal(TimeSpan.FromHours(12), application.ExpireTimeSpan);
    }

    [Fact]
    public async Task Changing_the_session_limit_needs_admin_users_as_well_as_admin_config()
    {
        // D9: a role that may change settings but not users may not decide who stays signed in. (The agency administrator
        // always holds admin.users, so a supervisor's role is given admin.config here.)
        var key = Modules.Records.Domain.Common.ConfigurationKeys.SessionAbsoluteLimitHours;
        var supervisor = await host.CreateUserAsync(RoleNames.Supervisor, ApiTestHost.AgencyB);
        var settingsOnly = RolePermissions.For(RoleNames.Supervisor).Append(Permissions.AdminConfig).ToHashSet();
        await host.SetAgencyRolePermissionsAsync(ApiTestHost.AgencyB, RoleNames.Supervisor, settingsOnly);
        using (var client = await host.SignedInAsync(supervisor))
        {
            Assert.True((await client.PutAsync($"/api/v1/configuration/settings/{Modules.Records.Domain.Common.ConfigurationKeys.CaseStalledAfterDays}",
                new { value = "21" })).IsSuccessStatusCode);
            await Problem.ReadAsync(await client.PutAsync($"/api/v1/configuration/settings/{key}", new { value = "8" }), HttpStatusCode.Forbidden);
        }

        await host.SetAgencyRolePermissionsAsync(ApiTestHost.AgencyB, RoleNames.Supervisor, [.. settingsOnly, Permissions.AdminUsers]);
        using (var client = await host.SignedInAsync(supervisor))
        {
            Assert.True((await client.PutAsync($"/api/v1/configuration/settings/{key}", new { value = "8" })).IsSuccessStatusCode);
            Assert.Equal(HttpStatusCode.BadRequest,
                (await client.PutAsync($"/api/v1/configuration/settings/{key}", new { value = "13" })).StatusCode);
        }
    }

    // ---------------------------------------------------------------------------------------------

    /// <summary>The provider of a circuit opened from <see cref="CircuitAddress"/>, or of a host's own scope.</summary>
    private RevalidatingIdentityAuthenticationStateProvider Provider(bool circuit = true)
    {
        var address = new CircuitClientAddress();
        if (circuit)
            address.Set(CircuitAddress);
        return new RevalidatingIdentityAuthenticationStateProvider(
            host.Services.GetRequiredService<ILoggerFactory>(), host.Services.GetRequiredService<IServiceScopeFactory>(), address);
    }

    private const string CircuitAddress = "203.0.113.9";

    private static async Task<bool> ValidateAsync(RevalidatingIdentityAuthenticationStateProvider provider, ClaimsPrincipal principal)
    {
        // The check the provider runs every minute for an open circuit.
        var method = typeof(RevalidatingIdentityAuthenticationStateProvider).GetMethod(
            "ValidateAuthenticationStateAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return await (Task<bool>)method.Invoke(provider, [new AuthenticationState(principal), CancellationToken.None])!;
    }

    private UserSession RowOf(string sessionId)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<global::Shared.Infrastructure.Persistence.AuthDbContext>();
        return Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AsNoTracking(db.UserSessions).Single(s => s.Id == sessionId);
    }

    private async Task<string> OpenSessionOfAsync(TestAccount account)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<global::Shared.Infrastructure.Persistence.AuthDbContext>();
        return Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AsNoTracking(db.UserSessions)
            .Where(s => s.UserId == account.UserId.ToString() && s.EndedUtc == null)
            .Select(s => s.Id)
            .Single();
    }

    /// <summary>The principal a circuit of <paramref name="sessionId"/> holds: the account's claims and the session's id.</summary>
    private async Task<ClaimsPrincipal> PrincipalOfAsync(TestAccount account, string? sessionId)
    {
        using var scope = host.Services.CreateScope();
        var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
        var principal = await signIn.CreateUserPrincipalAsync((await signIn.UserManager.FindByIdAsync(account.UserId.ToString()))!);
        if (sessionId is not null)
            ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim(AuditClaims.SessionId, sessionId));
        return principal;
    }

    /// <summary>Another browser holding a copy of the cookie.</summary>
    private HttpClient CopyWith(string cookie)
    {
        var copy = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false,
            HandleCookies = false,
        });
        copy.DefaultRequestHeaders.Add("Cookie", cookie);
        return copy;
    }

    private static string AssertHostCookie(HttpResponseMessage response, string name)
    {
        var cookie = Assert.Single(SetCookies(response), c => c.StartsWith(name + "=", StringComparison.Ordinal)).ToLowerInvariant();
        Assert.Contains("; secure", cookie);
        Assert.Contains("; path=/", cookie);
        Assert.DoesNotContain("domain=", cookie);
        return cookie;
    }

    /// <summary>The <c>name=value</c> part of the response's <paramref name="name"/> cookie.</summary>
    private static string CookieOf(HttpResponseMessage response, string name) =>
        Assert.Single(SetCookies(response), c => c.StartsWith(name + "=", StringComparison.Ordinal)).Split(';')[0];

    private static async Task<string?> TokenOfAsync(HttpResponseMessage response) =>
        (await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<System.Text.Json.JsonElement>(response.Content, ApiClient.Json))
            .GetProperty("requestToken").GetString();

    private static IEnumerable<string> SetCookies(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [];
}

/// <summary>
/// <c>Authentication:AllowInsecureCookies</c> (D3, D18): the cookies from before 1.5, over plain HTTP, only for a request to
/// <c>localhost</c> or a loopback address. Any other host gets the <c>__Host-</c> cookies whatever the setting says.
/// </summary>
public sealed class InsecureCookieTests(InsecureCookieTests.InsecureCookieHost host) : IClassFixture<InsecureCookieTests.InsecureCookieHost>
{
    [Theory]
    [InlineData("http://localhost")]
    [InlineData("http://127.0.0.1")]
    [InlineData("http://[::1]")]
    public async Task A_loopback_host_over_plain_http_keeps_the_old_names_and_can_sign_in(string address)
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = Client(address);

        var antiforgery = await client.Http.GetAsync("/api/v1/auth/antiforgery");
        Assert.DoesNotContain(SetCookies(antiforgery), c => c.StartsWith("__Host-", StringComparison.Ordinal));

        var signedIn = await client.SignInAsync(officer);
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        var session = Assert.Single(SetCookies(signedIn), c => c.StartsWith(".AspNetCore.Identity.Application=", StringComparison.Ordinal));
        Assert.DoesNotContain("; secure", session.ToLowerInvariant());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Another_host_gets_the_secure_cookies_whatever_the_setting_says()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = Client("https://records.example");

        var antiforgery = await client.Http.GetAsync("/api/v1/auth/antiforgery");
        Assert.Contains(SetCookies(antiforgery), c => c.StartsWith(SessionCookies.Antiforgery + "=", StringComparison.Ordinal)
            && c.Contains("; secure", StringComparison.OrdinalIgnoreCase));

        var signedIn = await client.SignInAsync(officer);
        var session = Assert.Single(SetCookies(signedIn), c => c.StartsWith(SessionCookies.Application + "=", StringComparison.Ordinal));
        Assert.Contains("; secure", session.ToLowerInvariant());
    }

    [Fact]
    public async Task Another_host_over_plain_http_cannot_keep_a_session()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = Client("http://records.example");

        await client.RefreshAntiforgeryTokenAsync();
        var signIn = await client.PostPasswordAsync(officer.Email, ApiTestHost.Password);

        // The antiforgery cookie is Secure, so a plain-HTTP client never sends it back: the post is refused.
        Assert.Equal(HttpStatusCode.BadRequest, signIn.StatusCode);
    }

    private ApiClient Client(string address) => new(host.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri(address),
        AllowAutoRedirect = false,
        HandleCookies = true,
    }), host.NextCodeAsync);

    private static IEnumerable<string> SetCookies(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [];

    public sealed class InsecureCookieHost : ApiTestHost
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Authentication:AllowInsecureCookies", "true");
        }
    }
}
