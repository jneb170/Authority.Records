using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.UI.Services;
using Modules.Records.UI.Tests.Api;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Account;

/// <summary>
/// Roadmap 1.5 PR 3a through the real host (D4, D5; CJIS AC-11, IA-5 j (11)): a locked session is answered only the
/// unlock page, its status, re-authentication, the antiforgery token and sign-out; every other page load goes to
/// <c>/account/unlock</c>, the API answers 401 <c>session-locked</c> (before <c>agency-changed</c>), no <c>/_blazor</c> request
/// gets through, the management services refuse it; a page the user opened is activity and nothing else a request does is;
/// and the unlock page returns to where the user was.
/// </summary>
public sealed class SessionLockTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private static readonly TimeSpan PastTheLock = TimeSpan.FromMinutes(31);

    [Fact]
    public async Task A_locked_session_is_answered_session_locked_on_the_api_and_sent_to_unlock_from_pages()
    {
        var (client, sessionId, _) = await SignedInAsync();
        using var _client = client;
        await host.IdleAsync(sessionId, PastTheLock);

        // The API: anything but the allowed routes, an unsafe one with a stale agency header too (session-locked first).
        foreach (var path in new[] { "/api/v1/auth/me", "/api/v1/incidents", "/api/v1/auth/options" })
            Assert.Equal("session-locked", Problem.Code(await Problem.ReadAsync(await client.GetAsync(path), HttpStatusCode.Unauthorized)));
        client.StateAgency(Guid.NewGuid());
        Assert.Equal("session-locked", Problem.Code(await Problem.ReadAsync(
            await client.PutAsync("/api/v1/auth/active-agency", new { agencyId = ApiTestHost.AgencyB }), HttpStatusCode.Unauthorized)));
        // Nor does a demo visitor's change of role, which would leave the lock behind with the session.
        Assert.Equal("session-locked", Problem.Code(await Problem.ReadAsync(
            await client.PutAsync("/api/v1/auth/demo-role", new { role = "patrol" }), HttpStatusCode.Unauthorized)));
        // Activity cannot unlock.
        Assert.Equal("session-locked", Problem.Code(await Problem.ReadAsync(
            await client.PostAsync("/api/v1/auth/session/activity"), HttpStatusCode.Unauthorized)));
        client.StateAgency(null);

        // Pages, the sign-in page included, go to the unlock page and back.
        foreach (var path in new[] { "/incidents?status=open", "/account/login", "/app/incidents" })
        {
            var page = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
            Assert.Equal($"/account/unlock?returnUrl={Uri.EscapeDataString(path)}", page.Headers.Location!.OriginalString);
        }

        // No circuit: a new one's negotiation and a reconnect alike.
        foreach (var path in new[] { "/_blazor/negotiate?negotiateVersion=1", "/_blazor?id=abc" })
        {
            var blazor = await client.Http.PostAsync(path, null);
            Assert.Equal(HttpStatusCode.Unauthorized, blazor.StatusCode);
        }

        // The session has not ended: the cookie is kept.
        Assert.Null((await RowAsync(client, sessionId)).EndedUtc);
    }

    [Fact]
    public async Task A_locked_session_reaches_its_status_the_token_the_unlock_page_and_sign_out()
    {
        var (client, sessionId, _) = await SignedInAsync();
        using var _client = client;
        await host.IdleAsync(sessionId, PastTheLock);

        var status = await Json(await client.GetAsync("/api/v1/auth/session"));
        Assert.Equal("locked", status.GetProperty("state").GetString());
        Assert.True(status.GetProperty("unlockNeedsCode").GetBoolean());
        Assert.True(status.GetProperty("canUnlock").GetBoolean());
        Assert.False(status.GetProperty("demo").GetBoolean());
        var now = status.GetProperty("nowUtc").GetDateTime();
        Assert.True(status.GetProperty("lockAtUtc").GetDateTime() <= now);
        Assert.True(status.GetProperty("endsAtUtc").GetDateTime() > now);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/antiforgery")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/account/unlock")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/account/logout")).StatusCode);
        // Static files the unlock page uses.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/css/app.css")).StatusCode);

        await client.RefreshAntiforgeryTokenAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/v1/auth/sign-out")).StatusCode);
        Assert.Equal(SessionEndReasons.SignOut, (await RowAsync(client, sessionId)).EndReason);
    }

    [Fact]
    public async Task The_api_unlocks_with_both_factors_from_30_minutes_and_the_session_works_again()
    {
        var (client, sessionId, officer) = await SignedInAsync();
        using var _client = client;
        await host.IdleAsync(sessionId, PastTheLock);

        var missing = await Problem.ReadAsync(await client.PostAsync("/api/v1/auth/reauthenticate", new { password = ApiTestHost.Password }),
            HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(missing));
        Assert.True(missing.GetProperty("errors").TryGetProperty("Code", out _));

        var unlocked = await client.PostAsync("/api/v1/auth/reauthenticate",
            new { password = ApiTestHost.Password, code = await host.NextCodeAsync(officer) });
        Assert.Equal("active", (await Json(unlocked)).GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Null((await RowAsync(client, sessionId)).LockedUtc);

        var rows = await host.AuditRowsForAsync(officer.UserId);
        var unlock = Assert.Single(rows, r => r.ActionType == AuthenticationActions.SessionUnlocked);
        Assert.Equal(sessionId, unlock.SessionId);
        Assert.Single(rows, r => r.ActionType == AuthenticationActions.SessionLocked && r.SessionId == sessionId);
    }

    [Fact]
    public async Task A_wrong_password_is_refused_and_counted()
    {
        var (client, sessionId, officer) = await SignedInAsync();
        using var _client = client;
        await host.IdleAsync(sessionId, TimeSpan.FromMinutes(31));

        var refused = await Problem.ReadAsync(await client.PostAsync("/api/v1/auth/reauthenticate",
            new { password = "not-the-password", code = await host.NextCodeAsync(officer) }), HttpStatusCode.Unauthorized);
        Assert.Equal("sign-in-failed", Problem.Code(refused));
        Assert.Single(await host.AuditRowsForAsync(officer.UserId), r =>
            r.ActionType == AuthenticationActions.SignInFailed && r.EventType == AuditingSignInManager.ReauthenticateStep && r.SessionId == sessionId);
    }

    [Fact]
    public async Task A_page_the_user_opened_is_activity_and_a_load_without_sec_fetch_user_or_an_api_call_is_not()
    {
        var (client, sessionId, _) = await SignedInAsync();
        using var _client = client;
        await host.IdleAsync(sessionId, TimeSpan.FromMinutes(10));
        var before = (await RowAsync(client, sessionId)).LastActivityUtc;

        // An automatic reload, a prefetch, a status read and an API call: none moves the lock.
        await SendPageAsync(client, "/incidents", userOpened: false);
        await SendPageAsync(client, "/incidents", userOpened: true, prefetch: true);
        await client.GetAsync("/api/v1/auth/session");
        await client.GetAsync("/api/v1/auth/me");
        Assert.Equal(before, (await RowAsync(client, sessionId)).LastActivityUtc);

        // A page the user opened does.
        await SendPageAsync(client, "/incidents", userOpened: true);
        Assert.True((await RowAsync(client, sessionId)).LastActivityUtc > before);

        // As does the page's report of input.
        await host.IdleAsync(sessionId, TimeSpan.FromMinutes(10));
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/v1/auth/session/activity")).StatusCode);
        Assert.True((await RowAsync(client, sessionId)).LastActivityUtc > before);
    }

    [Fact]
    public async Task The_unlock_page_unlocks_and_returns_to_the_page_asked_for_never_another_site()
    {
        var (client, sessionId, officer) = await SignedInAsync();
        using var _client = client;
        await host.IdleAsync(sessionId, PastTheLock);

        // Inactive 31 minutes: the password and the code.
        var form = await client.Http.GetStringAsync("/account/unlock?returnUrl=%2Fincidents%3Fstatus%3Dopen");
        Assert.Contains("Session locked", form);
        Assert.Contains("Input.Code", form);
        var unlocked = await PostFormAsync(client, "/account/unlock?returnUrl=%2Fincidents%3Fstatus%3Dopen", form,
            ("Input.Password", ApiTestHost.Password), ("Input.Code", await host.NextCodeAsync(officer)));
        Assert.Equal(HttpStatusCode.Redirect, unlocked.StatusCode);
        Assert.Equal("/incidents?status=open", unlocked.Headers.Location!.OriginalString);
        Assert.Null((await RowAsync(client, sessionId)).LockedUtc);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode);

        // In an open session the page asks for the password only, and another site is never where it returns to.
        form = await client.Http.GetStringAsync("/account/unlock?returnUrl=https%3A%2F%2Fevil.example%2F");
        Assert.Contains("Confirm it", form);
        Assert.DoesNotContain("Input.Code", form);
        var elsewhere = await PostFormAsync(client, "/account/unlock?returnUrl=https%3A%2F%2Fevil.example%2F", form,
            ("Input.Password", ApiTestHost.Password));
        Assert.Equal(HttpStatusCode.Redirect, elsewhere.StatusCode);
        Assert.Equal("/", elsewhere.Headers.Location!.OriginalString);
        Assert.Single(await host.AuditRowsForAsync(officer.UserId), r => r.ActionType == AuthenticationActions.Reauthenticated);
    }

    [Fact]
    public async Task The_unlock_page_says_what_is_missing_or_wrong_and_signs_out_for_someone_else()
    {
        var (client, sessionId, officer) = await SignedInAsync();
        using var _client = client;
        await host.IdleAsync(sessionId, PastTheLock);

        // Past 30 minutes the password alone is not checked: the code is asked for, beside its field.
        var form = await client.Http.GetStringAsync("/account/unlock");
        var noCode = await PostFormAsync(client, "/account/unlock", form, ("Input.Password", ApiTestHost.Password));
        Assert.Equal(HttpStatusCode.OK, noCode.StatusCode);
        form = await noCode.Content.ReadAsStringAsync();
        Assert.Contains("Enter the code from your authenticator app, or a recovery code.", form);

        var code = await host.NextCodeAsync(officer);
        var wrong = await PostFormAsync(client, "/account/unlock", form, ("Input.Password", "not-the-password"), ("Input.Code", code));
        form = await wrong.Content.ReadAsStringAsync();
        Assert.Contains("That password or code was not accepted.", form);
        Assert.DoesNotContain($"value=\"{code}\"", form);
        Assert.NotNull((await RowAsync(client, sessionId)).LockedUtc);

        // "Sign in as someone else": the session ends as a sign-out, and the sign-in page follows.
        var signOut = await PostFormAsync(client, "/account/unlock?handler=SignOut", form);
        Assert.Equal(HttpStatusCode.Redirect, signOut.StatusCode);
        Assert.Contains("/account/login", signOut.Headers.Location!.OriginalString, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(SessionEndReasons.SignOut, (await RowAsync(client, sessionId)).EndReason);
    }

    [Fact]
    public async Task The_management_services_refuse_a_locked_circuit_with_a_denied_row()
    {
        var (client, sessionId, officer) = await SignedInAsync(RoleNames.Admin);
        using var _client = client;
        await host.IdleAsync(sessionId, PastTheLock);

        await using var circuit = host.Services.CreateAsyncScope();
        circuit.ServiceProvider.GetRequiredService<CircuitClientAddress>().Set("203.0.113.9");
        var users = circuit.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var principal = ApiTestHost.WithSession(
            await circuit.ServiceProvider.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>()
                .CreateAsync((await users.FindByIdAsync(officer.UserId.ToString()))!),
            sessionId);
        ((IHostEnvironmentAuthenticationStateProvider)circuit.ServiceProvider.GetRequiredService<AuthenticationStateProvider>())
            .SetAuthenticationState(Task.FromResult(new AuthenticationState(principal)));

        var service = circuit.ServiceProvider.GetRequiredService<IUserManagementService>();
        await Assert.ThrowsAsync<SessionLockedException>(() => service.GetByIdAsync(officer.UserId.ToString()));

        var row = Assert.Single(await host.AuditRowsForAsync(officer.UserId), r => r.Category == AuditCategories.Of(AuditKind.Admin));
        Assert.Equal(AuditOutcomes.Denied, row.Outcome);
        Assert.StartsWith("Refused (session locked)", row.Message);
    }

    [Fact]
    public async Task A_circuit_keeps_its_user_while_locked_and_loses_it_after_an_hour_without_activity()
    {
        // SC-10 (D7): a circuit left on a locked session does not outlive the hour; the session stays locked, not ended.
        var (client, sessionId, officer) = await SignedInAsync();
        using var _client = client;
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var principal = ApiTestHost.WithSession(
            await scope.ServiceProvider.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>()
                .CreateAsync((await users.FindByIdAsync(officer.UserId.ToString()))!),
            sessionId);
        var address = new CircuitClientAddress();
        address.Set("203.0.113.9");
        var provider = new RevalidatingIdentityAuthenticationStateProvider(
            host.Services.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>(), host.Services.GetRequiredService<IServiceScopeFactory>(), address);

        await host.IdleAsync(sessionId, TimeSpan.FromMinutes(59));
        Assert.True(await ValidateAsync(provider, principal));

        await host.IdleAsync(sessionId, RevalidatingIdentityAuthenticationStateProvider.IdleConnectionLimit);
        Assert.False(await ValidateAsync(provider, principal));
        var row = await RowAsync(client, sessionId);
        Assert.NotNull(row.LockedUtc);
        Assert.Null(row.EndedUtc);
    }

    private static async Task<bool> ValidateAsync(RevalidatingIdentityAuthenticationStateProvider provider, ClaimsPrincipal principal)
    {
        var method = typeof(RevalidatingIdentityAuthenticationStateProvider).GetMethod(
            "ValidateAuthenticationStateAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        return await (Task<bool>)method.Invoke(provider, [new AuthenticationState(principal), CancellationToken.None])!;
    }

    [Fact]
    public async Task The_test_clock_is_not_there_outside_development()
    {
        using var client = host.NewClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.Http.GetAsync("/test/clock")).StatusCode);
        // No route takes the POST (the pages' own GET routes answer it 405): the clock cannot be moved.
        Assert.Contains((await client.Http.PostAsync("/test/clock/advance?minutes=31", null)).StatusCode,
            new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        Assert.Null(host.Services.GetService<Modules.Records.UI.Endpoints.TestClock>());
    }

    // ---------------------------------------------------------------------------------------------

    private async Task<(ApiClient Client, string SessionId, TestAccount Account)> SignedInAsync(string role = RoleNames.Officer)
    {
        var account = await host.CreateUserAsync(role);
        var client = await host.SignedInAsync(account);
        return (client, (await host.SessionsOfAsync(account.UserId)).Last().Id, account);
    }

    private async Task<UserSession> RowAsync(ApiClient _, string sessionId)
    {
        using var scope = host.Services.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<global::Shared.Infrastructure.Persistence.AuthDbContext>();
        return await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(
            Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AsNoTracking(accounts.UserSessions), s => s.Id == sessionId);
    }

    private static async Task SendPageAsync(ApiClient client, string path, bool userOpened, bool prefetch = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Sec-Fetch-Mode", "navigate");
        request.Headers.Add("Sec-Fetch-Dest", "document");
        if (userOpened)
            request.Headers.Add("Sec-Fetch-User", "?1");
        if (prefetch)
            request.Headers.Add("Sec-Purpose", "prefetch");
        await client.Http.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> PostFormAsync(ApiClient client, string url, string page, params (string Name, string Value)[] fields)
    {
        var token = Regex.Match(page, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(token.Success);
        var values = fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value))
            .Append(new KeyValuePair<string, string>("__RequestVerificationToken", WebUtility.HtmlDecode(token.Groups[1].Value)));
        return await client.Http.PostAsync(url, new FormUrlEncodedContent(values));
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"Expected 200, got {(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement;
    }
}
