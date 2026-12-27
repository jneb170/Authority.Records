using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Pages.Account;
using Modules.Records.UI.Tests.Api;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Account;

/// <summary>
/// Roadmap 1.5 PR 6b through the real host (D14, D15; CJIS IA-5 e and f, IA-5(1)(a)(1), (2), (4) and (7)): an account that must
/// set a new password is refused by the API with 403 <c>password-change-required</c> and no session, before any second factor,
/// but for a password that is listed or too old, which is told only after a right code; the web app's sign-in gives it a session confined to <c>/account/set-password</c>, which shows the rules that apply; the new
/// password releases the session, in the same <c>sid</c>, to enrolment and then the workspace; and the removed Blazor page's
/// address redirects to the page.
/// </summary>
public sealed class SetPasswordPageTests(SetPasswordPageTests.Host host) : IClassFixture<SetPasswordPageTests.Host>
{
    private const string NewPassword = "Quiet-Meadow-Copper-9";

    [Theory]
    [InlineData(PasswordChangeReasons.Temporary, false)]
    // An enrolled account's password reset by an administrator: refused before its second factor is asked for.
    [InlineData(PasswordChangeReasons.Temporary, true)]
    [InlineData(PasswordChangeReasons.Recovery, false)]
    // Found at an earlier sign-in, and no second factor to wait for.
    [InlineData(PasswordChangeReasons.Listed, false)]
    [InlineData(PasswordChangeReasons.Expired, false)]
    public async Task The_api_refuses_an_account_that_must_set_a_new_password_with_no_session(string reason, bool enrolled)
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, enrolMfa: enrolled);
        await SetReasonAsync(officer, reason, DateTime.UtcNow.AddDays(7));
        using var client = host.NewClient();
        await client.RefreshAntiforgeryTokenAsync();

        var response = await client.PostPasswordAsync(officer.Email, ApiTestHost.Password);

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

    [Theory]
    [InlineData(PasswordChangeReasons.Listed)]
    [InlineData(PasswordChangeReasons.Expired)]
    public async Task The_api_tells_of_a_listed_or_old_password_only_after_a_right_code_and_gives_no_session(string reason)
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        var password = await PutPasswordAsync(officer, reason);
        using var client = host.NewClient();
        // Twice: found at this sign-in, then held by the account since the last.
        for (var time = 1; time <= 2; time++)
        {
            await client.RefreshAntiforgeryTokenAsync();
            var first = await client.PostPasswordAsync(officer.Email, password);
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            Assert.Equal("second-factor-required", (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());

            var wrong = await client.PostAsync("/api/v1/auth/sign-in/mfa", new { code = "000000" });
            Assert.Equal("sign-in-failed", Problem.Code(await Problem.ReadAsync(wrong, HttpStatusCode.Unauthorized)));
            Assert.Equal(time == 1 ? null : reason, (await AccountAsync(officer)).PasswordChangeRequired);

            var right = await client.PostAsync("/api/v1/auth/sign-in/mfa", new { code = await host.NextCodeAsync(officer) });

            Assert.Equal("password-change-required", Problem.Code(await Problem.ReadAsync(right, HttpStatusCode.Forbidden)));
            Assert.DoesNotContain(SetCookies(right), c => c.StartsWith(SessionCookies.Application + "=", StringComparison.Ordinal));
            Assert.Equal(reason, (await AccountAsync(officer)).PasswordChangeRequired);
            var row = (await host.AuditRowsForAsync(officer.UserId)).Last(r => r.Category == AuditCategories.Authentication);
            Assert.Equal((AuthenticationActions.PasswordChangeRequired, AuditOutcomes.Denied, $"Sign-in refused: the account must set a new password first ({reason})."),
                (row.ActionType, row.Outcome, row.Message));
            // The second step is over: another code needs the password again.
            Assert.Equal("Sign in again", (await Problem.ReadAsync(
                await client.PostAsync("/api/v1/auth/sign-in/mfa", new { code = "000000" }), HttpStatusCode.Unauthorized)).GetProperty("title").GetString());
        }
        Assert.Empty(await host.SessionsOfAsync(officer.UserId));
    }

    [Fact]
    public async Task Right_codes_answered_with_the_need_for_a_new_password_use_up_no_tries()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        var password = await PutPasswordAsync(officer, PasswordChangeReasons.Expired);
        string recovery;
        using (var scope = host.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            recovery = (await users.GenerateNewTwoFactorRecoveryCodesAsync((await users.FindByIdAsync(officer.UserId.ToString()))!, 1))!.Single();
        }
        using var client = host.NewClient();

        // The one recovery code is given back each time, and more times than the wrong tries an account has in a minute.
        for (var time = 0; time <= SignInThrottle.TriesPerAccount; time++)
        {
            await client.RefreshAntiforgeryTokenAsync();
            Assert.Equal(HttpStatusCode.OK, (await client.PostPasswordAsync(officer.Email, password)).StatusCode);
            var told = await client.PostAsync("/api/v1/auth/sign-in/mfa", new { code = recovery, useRecoveryCode = true });
            Assert.Equal("password-change-required", Problem.Code(await Problem.ReadAsync(told, HttpStatusCode.Forbidden)));
        }
    }

    [Theory]
    [InlineData(PasswordChangeReasons.Listed, "Your password is on the list of common or leaked passwords")]
    [InlineData(PasswordChangeReasons.Expired, "Passwords here are changed every 365 days, and yours is due.")]
    public async Task A_web_sign_in_with_a_listed_or_old_password_leads_to_the_page_and_a_new_one_opens_the_workspace(string reason, string why)
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        var password = await PutPasswordAsync(officer, reason);
        using var client = host.NewClient();
        var first = await SignInPageAuditTests.PostFormAsync(client, "/account/login?returnUrl=%2Fapp%2Fincidents",
            ("Input.Email", officer.Email), ("Input.Password", password));
        Assert.Contains("/account/login-mfa", first.Headers.Location?.OriginalString ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        var code = await SignInPageAuditTests.PostFormAsync(client, "/account/login-mfa?returnUrl=%2Fapp%2Fincidents",
            ("Input.Code", await host.NextCodeAsync(officer)));
        Assert.Equal("/app/incidents", code.Headers.Location?.OriginalString);
        Assert.Equal("/account/set-password?returnUrl=%2Fapp%2Fincidents", (await client.GetAsync("/app/incidents")).Headers.Location?.OriginalString);

        Assert.Contains(why, await client.Http.GetStringAsync("/account/set-password"));
        var set = await SignInPageAuditTests.PostFormAsync(client, "/account/set-password?returnUrl=%2Fapp%2Fincidents",
            ("Input.CurrentPassword", password), ("Input.NewPassword", NewPassword), ("Input.ConfirmPassword", NewPassword));

        Assert.Equal("/app/incidents", set.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
        var account = await AccountAsync(officer);
        Assert.Null(account.PasswordChangeRequired);
        Assert.InRange(account.PasswordChangedUtc!.Value, DateTime.UtcNow.AddMinutes(-10), DateTime.UtcNow.AddMinutes(1));
    }

    [Fact]
    public async Task The_page_says_the_agencys_own_longest_age()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, enrolMfa: false);
        var password = await PutPasswordAsync(officer, PasswordChangeReasons.Expired);
        using var client = host.NewClient();
        await SignInPageAuditTests.PostFormAsync(client, "/account/login", ("Input.Email", officer.Email), ("Input.Password", password));
        var session = Assert.Single(await host.SessionsOfAsync(officer.UserId));

        using var scope = host.Services.CreateScope();
        var principal = await scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>()
            .CreateUserPrincipalAsync((await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(officer.UserId.ToString()))!);
        principal.Identities.First().AddClaim(new Claim(AuditClaims.SessionId, session.Id));
        var page = ActivatorUtilities.CreateInstance<SetPasswordModel>(scope.ServiceProvider, new NinetyDays());
        page.PageContext = new PageContext { HttpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider, User = principal } };

        await page.OnGetAsync();

        Assert.Equal((PasswordChangeReasons.Expired, 90), (page.Reason, page.MaxAgeDays));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_code_that_comes_after_the_account_was_reset_is_refused_and_recorded_of_the_account(bool api)
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = host.NewClient();
        await SignInPageAuditTests.PostFormAsync(client, "/account/login", ("Input.Email", officer.Email), ("Input.Password", ApiTestHost.Password));
        var code = await host.NextCodeAsync(officer);
        // The page as it was open before the reset: loaded again it leads back to the password.
        var form = await SignInPageAuditTests.FormAsync(client, "/account/login-mfa", ("Input.Code", code));
        using (var scope = host.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await users.UpdateSecurityStampAsync((await users.FindByIdAsync(officer.UserId.ToString()))!)).Succeeded);
        }

        if (api)
        {
            await client.RefreshAntiforgeryTokenAsync();
            Assert.Equal("Sign in again", (await Problem.ReadAsync(
                await client.PostAsync("/api/v1/auth/sign-in/mfa", new { code }), HttpStatusCode.Unauthorized)).GetProperty("title").GetString());
        }
        else
        {
            var refused = await client.Http.PostAsync("/account/login-mfa", form);
            Assert.StartsWith("/account/login?", refused.Headers.Location?.OriginalString, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Empty(await host.SessionsOfAsync(officer.UserId));
        var row = (await host.AuditRowsForAsync(officer.UserId)).Last(r => r.Category == AuditCategories.Authentication);
        Assert.Equal((AuthenticationActions.SecondFactorFailed, AuditOutcomes.Denied,
                "Sign-in refused: the account's password, sign-in or access changed after the password step, which has to be done again."),
            (row.ActionType, row.Outcome, row.Message));
    }

    /// <summary>
    /// The narrowest moment: the code was right, and the account changed before the session was made. The next step is the password,
    /// not another code, and the page and the API say so. The recovery code is given back, and the try does not count.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_right_code_whose_account_changes_before_the_session_leads_back_to_the_password(bool api)
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        var password = await PutPasswordAsync(officer, PasswordChangeReasons.Expired);
        string recovery;
        using (var scope = host.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            recovery = (await users.GenerateNewTwoFactorRecoveryCodesAsync((await users.FindByIdAsync(officer.UserId.ToString()))!, 1))!.Single();
        }
        using var client = host.NewClient();

        for (var time = 0; time <= SignInThrottle.TriesPerAccount; time++)
        {
            host.Ages.WhenRead = async () =>
            {
                using var scope = host.Services.CreateScope();
                var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                Assert.True((await users.UpdateSecurityStampAsync((await users.FindByIdAsync(officer.UserId.ToString()))!)).Succeeded);
            };
            if (api)
            {
                await client.RefreshAntiforgeryTokenAsync();
                Assert.Equal(HttpStatusCode.OK, (await client.PostPasswordAsync(officer.Email, password)).StatusCode);
                var told = await Problem.ReadAsync(
                    await client.PostAsync("/api/v1/auth/sign-in/mfa", new { code = recovery, useRecoveryCode = true }), HttpStatusCode.Unauthorized);
                Assert.Equal(("Sign in again", LoginModel.AccountChangedMessage), (told.GetProperty("title").GetString(), told.GetProperty("detail").GetString()));
            }
            else
            {
                await SignInPageAuditTests.PostFormAsync(client, "/account/login?returnUrl=%2Fapp%2Fincidents", ("Input.Email", officer.Email), ("Input.Password", password));
                var refused = await SignInPageAuditTests.PostFormAsync(client, "/account/login-mfa?returnUrl=%2Fapp%2Fincidents&useRecoveryCode=true", ("Input.Code", recovery));
                Assert.Equal("/account/login?returnUrl=%2Fapp%2Fincidents", refused.Headers.Location?.OriginalString, ignoreCase: true);
                Assert.Contains(LoginModel.AccountChangedMessage, await client.Http.GetStringAsync("/account/login"));
            }
            Assert.Null(host.Ages.WhenRead);
        }

        Assert.Empty(await host.SessionsOfAsync(officer.UserId));
        Assert.Null((await AccountAsync(officer)).PasswordChangeRequired);
        var row = (await host.AuditRowsForAsync(officer.UserId)).Last(r => r.Category == AuditCategories.Authentication);
        Assert.Equal((AuthenticationActions.SecondFactorFailed, AuditOutcomes.Denied), (row.ActionType, row.Outcome));
    }

    /// <summary>
    /// A shared computer: one officer is still signed in when the next signs in, whose password is due. The next one's account got
    /// its reason from the sign-in, not from the officer before (CJIS AU-3).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_reason_a_sign_in_finds_is_not_recorded_as_done_by_whoever_was_signed_in_before(bool api)
    {
        var before = await host.CreateUserAsync(RoleNames.Officer);
        var next = await host.CreateUserAsync(RoleNames.Officer);
        var password = await PutPasswordAsync(next, PasswordChangeReasons.Expired);
        using var client = await host.SignedInAsync(before);

        if (api)
        {
            await client.RefreshAntiforgeryTokenAsync();
            await client.PostPasswordAsync(next.Email, password);
            await client.PostAsync("/api/v1/auth/sign-in/mfa", new { code = await host.NextCodeAsync(next) });
        }
        else
        {
            await SignInPageAuditTests.PostFormAsync(client, "/account/login", ("Input.Email", next.Email), ("Input.Password", password));
            await SignInPageAuditTests.PostFormAsync(client, "/account/login-mfa", ("Input.Code", await host.NextCodeAsync(next)));
        }

        Assert.Equal(PasswordChangeReasons.Expired, (await AccountAsync(next)).PasswordChangeRequired);
        var row = Assert.Single(await host.AccountRowsAboutAsync(next.UserId), r => r.Message.EndsWith("(Expired).", StringComparison.Ordinal));
        Assert.Equal((null, null, api ? AuditSources.Api : AuditSources.Web, ApiTestHost.AgencyA), (row.UserId, row.SessionId, row.Source, row.AgencyId));
    }

    [Fact]
    public async Task The_new_password_fields_cut_nothing_and_the_server_says_when_a_password_is_too_long()
    {
        // IA-5(1)(a)(7): a browser holds a field to its maxlength by cutting what is pasted, without a word.
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var page = await client.Http.GetStringAsync("/account/set-password");
        Assert.DoesNotContain("maxlength", page, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("data-password-maximum=\"256\"", page);

        var tooLong = string.Concat(Enumerable.Repeat("harbor lantern ", 18))[..257];
        var refused = await SignInPageAuditTests.PostFormAsync(client, "/account/set-password",
            ("Input.CurrentPassword", ApiTestHost.Password), ("Input.NewPassword", tooLong), ("Input.ConfirmPassword", tooLong));

        Assert.Contains("Use at most 256 characters.", await refused.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_wrong_password_for_such_an_account_is_the_ordinary_refusal_and_an_expired_one_is_told_once_right()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, enrolMfa: false);
        await SetReasonAsync(officer, PasswordChangeReasons.Temporary, DateTime.UtcNow.AddDays(-1));
        using var client = host.NewClient();
        await client.RefreshAntiforgeryTokenAsync();

        var wrong = await client.PostPasswordAsync(officer.Email, "Wrong-Harbor-Lantern-7");
        var right = await client.PostPasswordAsync(officer.Email, ApiTestHost.Password);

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

    /// <summary>
    /// Gives the account a password a sign-in finds listed, or too old, and returns it: a listed one is stored without asking the
    /// rules, which would refuse it, as one set before the list held it.
    /// </summary>
    private async Task<string> PutPasswordAsync(TestAccount account, string reason)
    {
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByIdAsync(account.UserId.ToString()))!;
        var password = reason == PasswordChangeReasons.Listed ? "Change-Me-1!" : ApiTestHost.Password;
        user.PasswordHash = users.PasswordHasher.HashPassword(user, password);
        user.PasswordChangedUtc = reason == PasswordChangeReasons.Expired ? DateTime.UtcNow.AddDays(-366) : DateTime.UtcNow;
        Assert.True((await users.UpdateAsync(user)).Succeeded);
        return password;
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

    /// <summary>The real host, where a test can do something just when a sign-in asks for the agency's longest password age.</summary>
    public sealed class Host : ApiTestHost
    {
        internal HookedAges Ages { get; private set; } = null!;

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                var real = services.Last(d => d.ServiceType == typeof(IAccountRules));
                services.AddSingleton<IAccountRules>(sp =>
                    Ages = new HookedAges((IAccountRules)ActivatorUtilities.CreateInstance(sp, real.ImplementationType!)));
            });
        }
    }

    internal sealed class HookedAges(IAccountRules real) : IAccountRules
    {
        /// <summary>Done once, before the next answer.</summary>
        public Func<Task>? WhenRead { get; set; }

        public Task<int> PasswordMinimumLengthAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            real.PasswordMinimumLengthAsync(agencyId, cancellationToken);

        public async Task<int> PasswordMaxAgeDaysAsync(Guid agencyId, CancellationToken cancellationToken = default)
        {
            if (WhenRead is { } first)
            {
                WhenRead = null;
                await first();
            }
            return await real.PasswordMaxAgeDaysAsync(agencyId, cancellationToken);
        }
    }

    /// <summary>An agency whose passwords last ninety days.</summary>
    private sealed class NinetyDays : IAccountRules
    {
        public Task<int> PasswordMinimumLengthAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(ConfigurationKeys.DefaultPasswordMinimumLength);

        public Task<int> PasswordMaxAgeDaysAsync(Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult(90);
    }
}
