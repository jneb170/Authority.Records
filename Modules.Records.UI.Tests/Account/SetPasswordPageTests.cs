using System.Net;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.UI.Tests.Api;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Account;

/// <summary>
/// Roadmap 1.5 PR 6b-1 through the real host (D14, D15; CJIS IA-5 e, IA-5(1)(a)(2) and (4)): an account that must set a
/// new password is refused by the API with 403 <c>password-change-required</c> and no session, before any second factor; the
/// web app's sign-in gives it a session confined to <c>/account/set-password</c>, which shows the rules that apply; the new
/// password releases the session, in the same <c>sid</c>, to enrolment and then the workspace; and the removed Blazor page's
/// address redirects to the page.
/// </summary>
public sealed class SetPasswordPageTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string NewPassword = "Quiet-Meadow-Copper-9";

    [Theory]
    [InlineData(PasswordChangeReasons.Temporary, false)]
    // An enrolled account's password reset by an administrator: refused before its second factor is asked for.
    [InlineData(PasswordChangeReasons.Temporary, true)]
    [InlineData(PasswordChangeReasons.Recovery, false)]
    public async Task The_api_refuses_an_account_that_must_set_a_new_password_with_no_session(string reason, bool enrolled)
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, enrolMfa: enrolled);
        await SetReasonAsync(officer, reason, DateTime.UtcNow.AddDays(7));
        using var client = host.NewClient();
        await client.RefreshAntiforgeryTokenAsync();

        var response = await client.PostAsync("/api/v1/auth/sign-in", new { email = officer.Email, password = ApiTestHost.Password, noticeAcknowledged = true });

        Assert.Equal("password-change-required", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.Forbidden)));
        Assert.DoesNotContain(SetCookies(response), c => c.StartsWith(SessionCookies.Application + "=", StringComparison.Ordinal)
            || c.StartsWith(SessionCookies.TwoFactorUserId + "=", StringComparison.Ordinal));
        Assert.Empty(await host.SessionsOfAsync(officer.UserId));
        var row = (await host.AuditRowsForAsync(officer.UserId)).Last(r => r.Category == AuditCategories.Authentication);
        Assert.Equal((AuthenticationActions.PasswordChangeRequired, AuditOutcomes.Denied), (row.ActionType, row.Outcome));
        Assert.Equal($"Sign-in refused: the account must set a new password first ({reason}).", row.Message);
    }

    [Fact]
    public async Task The_apis_second_step_refuses_such_an_account_after_the_web_apps_first_step_and_spends_no_code()
    {
        // The web app's sign-in issues the same second-step cookie the API's second step reads: the refusal holds there too.
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        await SetReasonAsync(officer, PasswordChangeReasons.Temporary, DateTime.UtcNow.AddDays(7));
        using var client = host.NewClient();
        var password = await SignInPageAuditTests.PostFormAsync(client, "/account/login",
            ("Input.Email", officer.Email), ("Input.Password", ApiTestHost.Password));
        Assert.Contains("/account/login-mfa", password.Headers.Location?.OriginalString ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        await client.RefreshAntiforgeryTokenAsync();

        var code = await client.PostAsync("/api/v1/auth/sign-in/mfa", new { code = Totp.Code(officer.AuthenticatorKey!) });

        Assert.Equal("password-change-required", Problem.Code(await Problem.ReadAsync(code, HttpStatusCode.Forbidden)));
        Assert.DoesNotContain(SetCookies(code), c => c.StartsWith(SessionCookies.Application + "=", StringComparison.Ordinal)
            && !c.StartsWith(SessionCookies.Application + "=;", StringComparison.Ordinal));
        Assert.Empty(await host.SessionsOfAsync(officer.UserId));
        Assert.Equal(AuthenticationActions.PasswordChangeRequired,
            (await host.AuditRowsForAsync(officer.UserId)).Last(r => r.Category == AuditCategories.Authentication).ActionType);
    }

    [Fact]
    public async Task A_wrong_password_for_such_an_account_is_the_ordinary_refusal_and_an_expired_one_is_told_once_right()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, enrolMfa: false);
        await SetReasonAsync(officer, PasswordChangeReasons.Temporary, DateTime.UtcNow.AddDays(-1));
        using var client = host.NewClient();
        await client.RefreshAntiforgeryTokenAsync();

        var wrong = await client.PostAsync("/api/v1/auth/sign-in", new { email = officer.Email, password = "Wrong-Harbor-Lantern-7", noticeAcknowledged = true });
        var right = await client.PostAsync("/api/v1/auth/sign-in", new { email = officer.Email, password = ApiTestHost.Password, noticeAcknowledged = true });

        var refusal = await Problem.ReadAsync(wrong, HttpStatusCode.Unauthorized);
        Assert.Equal(("sign-in-failed", "Sign-in failed"), (Problem.Code(refusal), refusal.GetProperty("title").GetString()));
        var expired = await Problem.ReadAsync(right, HttpStatusCode.Unauthorized);
        Assert.Equal(("sign-in-failed", "Temporary password expired"), (Problem.Code(expired), expired.GetProperty("title").GetString()));
        Assert.Empty(await host.SessionsOfAsync(officer.UserId));
    }

    [Fact]
    public async Task A_web_sign_in_is_confined_to_setting_the_password_then_to_enrolment_in_the_same_session()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, enrolMfa: false);
        await SetReasonAsync(officer, PasswordChangeReasons.Temporary, DateTime.UtcNow.AddDays(7));
        using var client = host.NewClient();

        var signIn = await SignInPageAuditTests.PostFormAsync(client, "/account/login?returnUrl=%2Fapp%2Fincidents",
            ("Input.Email", officer.Email), ("Input.Password", ApiTestHost.Password));
        Assert.Equal("/app/incidents", signIn.Headers.Location?.OriginalString);
        var sid = Assert.Single(await host.SessionsOfAsync(officer.UserId)).Id;

        var page = await client.GetAsync("/app/incidents");
        Assert.Equal("/account/set-password?returnUrl=%2Fapp%2Fincidents", page.Headers.Location?.OriginalString);
        Assert.StartsWith("/account/set-password", (await client.GetAsync("/account/mfa")).Headers.Location?.OriginalString);
        Assert.Equal("password-change-required",
            Problem.Code(await Problem.ReadAsync(await client.GetAsync("/api/v1/auth/me"), HttpStatusCode.Forbidden)));

        var form = await client.Http.GetStringAsync("/account/set-password?returnUrl=%2Fapp%2Fincidents");
        Assert.Contains("Choose a new password", form);
        Assert.Contains("At least 12 characters", form);
        Assert.Contains("Not a common password, and not your name", form);

        var set = await SignInPageAuditTests.PostFormAsync(client, "/account/set-password?returnUrl=%2Fapp%2Fincidents",
            ("Input.CurrentPassword", ApiTestHost.Password), ("Input.NewPassword", NewPassword), ("Input.ConfirmPassword", NewPassword));

        Assert.Equal("/app/incidents", set.Headers.Location?.OriginalString);
        // The same session, issued again; enrolment comes next, then the workspace.
        var session = Assert.Single(await host.SessionsOfAsync(officer.UserId));
        Assert.Equal((sid, null), (session.Id, session.EndedUtc));
        Assert.StartsWith("/account/mfa?returnUrl=", (await client.GetAsync("/app/incidents")).Headers.Location?.OriginalString);
        Assert.Null((await AccountAsync(officer)).PasswordChangeRequired);
    }

    [Fact]
    public async Task A_wrong_current_password_on_the_page_is_refused_and_the_page_keeps_no_password()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, enrolMfa: false);
        await SetReasonAsync(officer, PasswordChangeReasons.Temporary, DateTime.UtcNow.AddDays(7));
        using var client = host.NewClient();
        await SignInPageAuditTests.PostFormAsync(client, "/account/login",
            ("Input.Email", officer.Email), ("Input.Password", ApiTestHost.Password));

        var refused = await SignInPageAuditTests.PostFormAsync(client, "/account/set-password",
            ("Input.CurrentPassword", "Wrong-Harbor-Lantern-7"), ("Input.NewPassword", NewPassword), ("Input.ConfirmPassword", NewPassword));

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        var body = await refused.Content.ReadAsStringAsync();
        Assert.Contains("That is not the temporary password.", body);
        Assert.DoesNotContain(NewPassword, body);
        Assert.Equal(1, (await AccountAsync(officer)).AccessFailedCount);
        Assert.Equal(PasswordChangeReasons.Temporary, (await AccountAsync(officer)).PasswordChangeRequired);
    }

    [Fact]
    public async Task An_own_change_ends_the_accounts_other_sessions_and_the_old_address_leads_to_the_page()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var other = await host.SignedInAsync(officer);
        using var client = await host.SignedInAsync(officer);

        var old = await client.GetAsync("/account/change-password");
        Assert.Equal(HttpStatusCode.Redirect, old.StatusCode);
        Assert.Equal("/account/set-password", old.Headers.Location?.OriginalString);
        Assert.Contains("Change your password", await client.Http.GetStringAsync("/account/set-password"));

        var changed = await SignInPageAuditTests.PostFormAsync(client, "/account/set-password",
            ("Input.CurrentPassword", ApiTestHost.Password), ("Input.NewPassword", NewPassword), ("Input.ConfirmPassword", NewPassword));

        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Contains("Your password is changed, and any other session you had open ends.", await changed.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal("unauthenticated", Problem.Code(await Problem.ReadAsync(await other.GetAsync("/api/v1/auth/me"), HttpStatusCode.Unauthorized)));
        var sessions = await host.SessionsOfAsync(officer.UserId);
        Assert.Equal(SessionEndReasons.PasswordChanged, Assert.Single(sessions, s => s.EndedUtc is not null).EndReason);
        Assert.Single(sessions, s => s.EndedUtc is null);
    }

    private async Task SetReasonAsync(TestAccount account, string reason, DateTime expiresUtc)
    {
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByIdAsync(account.UserId.ToString()))!;
        user.PasswordChangeRequired = reason;
        user.TemporaryPasswordExpiresUtc = reason == PasswordChangeReasons.Temporary ? expiresUtc : null;
        Assert.True((await users.UpdateAsync(user)).Succeeded);
    }

    private async Task<ApplicationUser> AccountAsync(TestAccount account)
    {
        using var scope = host.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(account.UserId.ToString()))!;
    }

    private static IEnumerable<string> SetCookies(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [];
}
