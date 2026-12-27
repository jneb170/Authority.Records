using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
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
/// Roadmap 1.5 (CJIS IA-5 n) through the real host: somebody replaces their own authenticator app, or gets new recovery codes, only
/// when they gave their password within the last 15 minutes, by the rule of an administrator's change (PR 7b). Setting up the first
/// app, and finishing a replacement that was begun, never asks again.
/// </summary>
public sealed partial class ReplaceAuthenticatorTests(RefusingAccountsHost host) : IClassFixture<RefusingAccountsHost>
{
    private const string Page = "/account/mfa";
    private const string Reset = Page + "?handler=Reset";
    private const string NewCodes = Page + "?handler=RecoveryCodes";
    private const string ResetButton = "Set up a different authenticator app</button>";
    private const string NewCodesButton = "Generate new recovery codes</button>";
    private const string FromSettings = "&returnUrl=%2Fapp%2Fsettings";

    [Theory]
    [InlineData(RoleNames.Officer)]
    [InlineData(RoleNames.Admin)]
    public async Task Long_after_the_password_the_page_asks_for_it_first_and_brings_the_person_back_to_the_change(string role)
    {
        var person = await host.CreateUserAsync(role);
        using var client = await host.SignedInAsync(person);
        await host.AgeSignInAsync(person, TimeSpan.FromMinutes(16));

        var page = await client.Http.GetStringAsync(Page + "?returnUrl=%2Fapp%2Fsettings");

        Assert.DoesNotContain(ResetButton, page);
        Assert.DoesNotContain(NewCodesButton, page);
        Assert.DoesNotContain("Nothing has been changed yet", page);
        var address = PasswordLink(page);
        Assert.Equal("/account/unlock?returnUrl=%2Faccount%2Fmfa%3FreturnUrl%3D%252Fapp%252Fsettings", address);

        Assert.Contains("Confirm it&#x27;s you", await client.Http.GetStringAsync(address));
        // A wrong password counts toward the lockout and opens nothing.
        await SignInPageAuditTests.PostFormAsync(client, address, ("Input.Password", "Wrong-Harbor-Lantern-7"));
        Assert.Equal(1, (await AccountAsync(person)).AccessFailedCount);
        Assert.DoesNotContain(ResetButton, await client.Http.GetStringAsync(Page));

        var confirmed = await SignInPageAuditTests.PostFormAsync(client, address, ("Input.Password", ApiTestHost.Password));
        Assert.Equal("/account/mfa?returnUrl=%2Fapp%2Fsettings", confirmed.Headers.Location?.OriginalString);
        page = await client.Http.GetStringAsync(confirmed.Headers.Location!.OriginalString);
        Assert.Contains(ResetButton, page);
        Assert.Contains(NewCodesButton, page);
    }

    [Theory]
    [InlineData(Reset, "a different authenticator app")]
    [InlineData(NewCodes, "new recovery codes")]
    public async Task A_change_sent_from_a_page_left_open_changes_nothing_and_is_recorded(string change, string asked)
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var codes = await GiveRecoveryCodesAsync(officer);
        // Opened while the password was still recent, with both buttons.
        var form = await SignInPageAuditTests.FormAsync(client, Page);
        await host.AgeSignInAsync(officer, TimeSpan.FromMinutes(16));
        var before = await AccountAsync(officer);

        var refused = await client.Http.PostAsync(change + FromSettings, form);

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        var page = await refused.Content.ReadAsStringAsync();
        Assert.Contains("<strong>Nothing has been changed yet.</strong>", page);
        Assert.DoesNotContain("aria-label=\"Recovery codes\"", page);
        Assert.Equal("/account/unlock?returnUrl=%2Faccount%2Fmfa%3FreturnUrl%3D%252Fapp%252Fsettings", PasswordLink(page));
        var after = await AccountAsync(officer);
        Assert.Equal((true, before.SecurityStamp), (after.TwoFactorEnabled, after.SecurityStamp));
        Assert.Equal((officer.AuthenticatorKey, codes), await AuthenticatorAsync(officer));
        // The session is the one it was, second factor and all.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode);

        var row = Assert.Single(await host.AuditRowsForAsync(officer.UserId), r => r.ActionType == AuthenticationActions.ReauthenticationRequired);
        Assert.Equal((AuditCategories.Authentication, MfaModel.AuditStep, AuditOutcomes.Denied, AuditSources.Web),
            (row.Category, row.EventType, row.Outcome, row.Source));
        Assert.Equal($"Refused (password not confirmed): {asked}.", row.Message);
        Assert.Equal(Assert.Single(await host.SessionsOfAsync(officer.UserId)).Id, row.SessionId);
    }

    [Fact]
    public async Task With_the_password_just_given_the_app_is_replaced_and_setting_up_the_new_one_never_asks_for_it()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);

        var reset = await SignInPageAuditTests.PostFormAsync(client, Reset);

        Assert.Equal(HttpStatusCode.Redirect, reset.StatusCode);
        Assert.False((await AccountAsync(officer)).TwoFactorEnabled);
        var (key, _) = await AuthenticatorAsync(officer);
        Assert.NotEqual(officer.AuthenticatorKey, key);

        // The phone is in the car. The session has no second factor now, so this page is all it reaches, and it asks for nothing more.
        await host.AgeSignInAsync(officer, TimeSpan.FromHours(2));
        Assert.StartsWith(Page, (await client.GetAsync("/app/incidents")).Headers.Location?.OriginalString);
        var page = await client.Http.GetStringAsync(Page);
        Assert.Contains("aria-label=\"Setup key\"", page);
        Assert.DoesNotContain("/account/unlock", page);
        var enabled = await SignInPageAuditTests.PostFormAsync(client, Page + "?handler=Enable", ("Input.Code", Totp.Code(key!)));

        Assert.Contains("aria-label=\"Recovery codes\"", await enabled.Content.ReadAsStringAsync());
        Assert.True((await AccountAsync(officer)).TwoFactorEnabled);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
        // Setting up the app is not giving the password: replacing it again asks.
        Assert.DoesNotContain(ResetButton, await client.Http.GetStringAsync(Page));
        Assert.DoesNotContain(await host.AuditRowsForAsync(officer.UserId), r => r.ActionType == AuthenticationActions.ReauthenticationRequired);
    }

    [Fact]
    public async Task With_the_password_just_given_new_recovery_codes_replace_the_old_ones()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var old = await GiveRecoveryCodesAsync(officer);

        var shown = await SignInPageAuditTests.PostFormAsync(client, NewCodes);

        // Shown once: the browser keeps no copy for its Back button.
        Assert.True(shown.Headers.CacheControl?.NoStore);
        var page = await shown.Content.ReadAsStringAsync();
        Assert.Contains("New recovery codes generated.", page);
        var (key, codes) = await AuthenticatorAsync(officer);
        Assert.Equal(officer.AuthenticatorKey, key);
        Assert.NotEqual(old, codes);
        Assert.All(codes!.Split(';'), code => Assert.Contains($"<li class=\"col\">{code}</li>", page));
    }

    [Fact]
    public async Task An_account_that_must_set_up_its_first_app_is_never_asked_for_the_password_again()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, enrolMfa: false);
        using var client = host.NewClient();
        Assert.Equal(HttpStatusCode.Redirect, (await SignInPageAuditTests.PostFormAsync(client, "/account/login",
            ("Input.Email", officer.Email), ("Input.Password", ApiTestHost.Password))).StatusCode);
        await host.AgeSignInAsync(officer, TimeSpan.FromMinutes(25));

        Assert.DoesNotContain("/account/unlock", await client.Http.GetStringAsync(Page));
        var (key, _) = await AuthenticatorAsync(officer);
        // A replacement asked for with no app set up is none: the key on the screen, perhaps scanned by now, stays.
        Assert.Equal(HttpStatusCode.Redirect, (await SignInPageAuditTests.PostFormAsync(client, Reset)).StatusCode);
        Assert.Equal((key, null), await AuthenticatorAsync(officer));

        var enabled = await SignInPageAuditTests.PostFormAsync(client, Page + "?handler=Enable", ("Input.Code", Totp.Code(key!)));

        Assert.Contains("aria-label=\"Recovery codes\"", await enabled.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Theory]
    [InlineData(Reset, "a different authenticator app", "That change could not be saved.")]
    [InlineData(NewCodes, "new recovery codes", "New recovery codes could not be saved.")]
    public async Task A_change_that_could_not_be_saved_says_so_and_leaves_the_password_good_for_another_try(string change, string asked, string said)
    {
        // At 0 minutes each password covers one change, so one spent on nothing would show.
        var officer = await host.CreateUserAsync(RoleNames.Officer, RefusingAccountsHost.StrictAgency);
        using var client = await host.SignedInAsync(officer);
        var codes = await GiveRecoveryCodesAsync(officer);
        var address = PasswordLink(await client.Http.GetStringAsync(Page));
        Assert.Equal(HttpStatusCode.Redirect,
            (await SignInPageAuditTests.PostFormAsync(client, address, ("Input.Password", ApiTestHost.Password))).StatusCode);
        var form = await SignInPageAuditTests.FormAsync(client, Page);

        host.RefuseSave();
        var refused = await client.Http.PostAsync(change + FromSettings, form);

        Assert.Equal("/account/mfa?returnUrl=%2Fapp%2Fsettings", refused.Headers.Location?.OriginalString);
        var page = await client.Http.GetStringAsync(refused.Headers.Location!.OriginalString);
        Assert.Contains(said, page);
        Assert.DoesNotContain("New recovery codes generated.", page);
        Assert.True((await AccountAsync(officer)).TwoFactorEnabled);
        Assert.Equal((officer.AuthenticatorKey, codes), await AuthenticatorAsync(officer));
        var row = Assert.Single(await host.AuditRowsForAsync(officer.UserId), r => r.ActionType == AuthenticationActions.AuthenticatorNotChanged);
        Assert.Equal((AuditCategories.Authentication, AuditOutcomes.Failed, $"Not saved: {asked}."), (row.Category, row.Outcome, row.Message));
        // Said once, and the change can be made now.
        Assert.DoesNotContain(said, await client.Http.GetStringAsync(Page));
        await SignInPageAuditTests.PostFormAsync(client, change);
        Assert.NotEqual((officer.AuthenticatorKey, codes), await AuthenticatorAsync(officer));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task An_app_that_could_not_be_set_up_gives_no_second_factor_and_the_replaced_apps_recovery_codes_never_come_back(int savesBefore)
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var old = await GiveRecoveryCodesAsync(officer);
        await SignInPageAuditTests.PostFormAsync(client, Reset);
        var renewed = officer with { AuthenticatorKey = (await AuthenticatorAsync(officer)).Key };
        var form = await SignInPageAuditTests.FormAsync(client, Page, ("Input.Code", await host.NextCodeAsync(renewed)));

        host.RefuseSave(savesBefore);
        var refused = await client.Http.PostAsync(Page + "?handler=Enable", form);

        Assert.Equal(HttpStatusCode.Redirect, refused.StatusCode);
        Assert.Contains("Your authenticator app could not be set up.", await client.Http.GetStringAsync(Page));
        Assert.False((await AccountAsync(officer)).TwoFactorEnabled);
        // Still confined to the page.
        Assert.StartsWith(Page, (await client.GetAsync("/app/incidents")).Headers.Location?.OriginalString);

        var enabled = await SignInPageAuditTests.PostFormAsync(client, Page + "?handler=Enable", ("Input.Code", await host.NextCodeAsync(renewed)));

        var page = await enabled.Content.ReadAsStringAsync();
        var (key, codes) = await AuthenticatorAsync(officer);
        Assert.Equal(renewed.AuthenticatorKey, key);
        Assert.Empty(codes!.Split(';').Intersect(old!.Split(';')));
        Assert.All(codes.Split(';'), code => Assert.Contains($"<li class=\"col\">{code}</li>", page));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task A_first_key_that_could_not_be_saved_is_not_shown()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, enrolMfa: false);
        using var client = host.NewClient();
        await SignInPageAuditTests.PostFormAsync(client, "/account/login", ("Input.Email", officer.Email), ("Input.Password", ApiTestHost.Password));

        host.RefuseSave();
        var page = await client.Http.GetStringAsync(Page);

        Assert.Contains("The key to set up your authenticator app could not be saved.", page);
        Assert.DoesNotContain("aria-label=\"Setup key\"", page);
        page = await client.Http.GetStringAsync(Page);
        Assert.Contains($"aria-label=\"Setup key\">{MfaModel.FormatKey((await AuthenticatorAsync(officer)).Key!)}<", page);
    }

    /// <summary>
    /// The other session's cookie passes its check for up to a minute after the replacement. In that time the page neither shows it
    /// the new key nor sets the app up for it, and it signs in again.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Another_open_session_can_not_finish_a_replacement(bool post)
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var other = await host.SignedInAsync(officer);
        using var client = await host.SignedInAsync(officer);
        var token = await SignInPageAuditTests.FormAsync(other, Page);
        await SignInPageAuditTests.PostFormAsync(client, Reset);
        var (key, _) = await AuthenticatorAsync(officer);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("/api/v1/auth/me")).StatusCode);

        var answer = post
            ? await other.Http.PostAsync(Page + "?handler=Enable&Input.Code=" + Totp.Code(key!), token)
            : await other.Http.GetAsync(Page);

        Assert.StartsWith("/account/login", answer.Headers.Location?.OriginalString, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Your authenticator app is no longer set up.", await other.Http.GetStringAsync(answer.Headers.Location!.OriginalString));
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.False((await AccountAsync(officer)).TwoFactorEnabled);
        // The one the replacement was asked for in finishes it.
        var enabled = await SignInPageAuditTests.PostFormAsync(client, Page + "?handler=Enable", ("Input.Code", Totp.Code(key!)));
        Assert.Contains("aria-label=\"Recovery codes\"", await enabled.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// Once the new app is set up, the other session's second factor looks like the account's again. Its security stamp does not, so
    /// the page neither replaces the app or the codes for it nor issues it again.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData(Reset)]
    [InlineData(NewCodes)]
    public async Task Another_open_session_can_not_undo_a_finished_replacement(string? change)
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var other = await host.SignedInAsync(officer);
        using var client = await host.SignedInAsync(officer);
        var form = await SignInPageAuditTests.FormAsync(other, Page);
        await SignInPageAuditTests.PostFormAsync(client, Reset);
        await SignInPageAuditTests.PostFormAsync(client, Page + "?handler=Enable",
            ("Input.Code", Totp.Code((await AuthenticatorAsync(officer)).Key!)));
        var made = await AuthenticatorAsync(officer);
        Assert.NotNull(made.RecoveryCodes);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("/api/v1/auth/me")).StatusCode);

        var answer = change is null ? await other.Http.GetAsync(Page) : await other.Http.PostAsync(change, form);

        Assert.StartsWith("/account/login", answer.Headers.Location?.OriginalString, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Your account changed after you signed in.", await other.Http.GetStringAsync(answer.Headers.Location!.OriginalString));
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.True((await AccountAsync(officer)).TwoFactorEnabled);
        Assert.Equal(made, await AuthenticatorAsync(officer));
        // The one that made the replacement goes on, with the page as it was.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Contains(ResetButton, await client.Http.GetStringAsync(Page));
    }

    /// <summary>
    /// Two-step sign-in goes off and the new key is made in one save. With two, the second one refused would leave the account with
    /// no second factor and the old key.
    /// </summary>
    [Fact]
    public async Task A_replacement_is_one_save()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var form = await SignInPageAuditTests.FormAsync(client, Page);

        host.RefuseSave(after: 1);
        await client.Http.PostAsync(Reset, form);

        Assert.True(host.StopRefusing(), "The replacement saved the account a second time.");
        Assert.False((await AccountAsync(officer)).TwoFactorEnabled);
        Assert.NotEqual(officer.AuthenticatorKey, (await AuthenticatorAsync(officer)).Key);
    }

    [Theory]
    [InlineData(false, "Your old authenticator app no longer works, but your session could not be renewed.")]
    [InlineData(true, "Your authenticator app is set up, but your session could not be renewed, so your recovery codes were not shown.")]
    public async Task A_session_that_can_not_be_issued_again_ends_and_the_sign_in_page_says_what_was_changed(bool finishing, string said)
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        if (finishing)
            await SignInPageAuditTests.PostFormAsync(client, Reset);
        var before = (await AuthenticatorAsync(officer)).Key!;
        var form = finishing
            ? await SignInPageAuditTests.FormAsync(client, Page, ("Input.Code", Totp.Code(before)))
            : await SignInPageAuditTests.FormAsync(client, Page);

        HttpResponseMessage answer;
        host.RefuseReissues = true;
        try
        {
            answer = await client.Http.PostAsync(finishing ? Page + "?handler=Enable" : Reset, form);
        }
        finally
        {
            host.RefuseReissues = false;
        }

        Assert.StartsWith("/account/login", answer.Headers.Location?.OriginalString, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(said, await client.Http.GetStringAsync(answer.Headers.Location!.OriginalString));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(finishing, (await AccountAsync(officer)).TwoFactorEnabled);
        Assert.Equal(finishing, before == (await AuthenticatorAsync(officer)).Key);
        Assert.All(await host.SessionsOfAsync(officer.UserId), session => Assert.NotNull(session.EndedUtc));
    }

    [Theory]
    [InlineData(SessionGateStatus.Locked, "session locked")]
    [InlineData(SessionGateStatus.Ended, "session ended")]
    public async Task A_session_that_locked_or_ended_since_the_request_began_changes_nothing_and_its_row_says_which(SessionGateStatus found, string why)
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var form = await SignInPageAuditTests.FormAsync(client, Page);

        host.FindSession(found);
        var refused = await client.Http.PostAsync(Reset, form);

        Assert.Contains("<strong>Nothing has been changed yet.</strong>", await refused.Content.ReadAsStringAsync());
        Assert.Equal(officer.AuthenticatorKey, (await AuthenticatorAsync(officer)).Key);
        var row = Assert.Single(await host.AuditRowsForAsync(officer.UserId), r => r.ActionType == AuthenticationActions.ReauthenticationRequired);
        Assert.Equal((AuditOutcomes.Denied, $"Refused ({why}): a different authenticator app."), (row.Outcome, row.Message));
    }

    /// <summary>
    /// Somebody else's authenticator is reset by the user service, an administrator's change that asks for the password; one's own on
    /// the page. A new place that touches either must ask too, and then joins the list.
    /// </summary>
    [Fact]
    public void Only_the_page_and_user_administration_replace_an_authenticator()
    {
        var root = ProductSource.Root();

        var places = ProductSource.Files(root, ".cs", ".razor", ".cshtml")
            .Where(path => ReplacesAuthenticator().IsMatch(File.ReadAllText(Path.Combine(root, path))));

        Assert.Equal(
            [
                "Modules.Records.UI/Pages/Account/Mfa.cshtml.cs",
                "Modules.Records.UI/Services/UserManagementService.cs",
                "Shared.Infrastructure/Identity/AuditingUserManager.cs",
            ],
            places.Order(StringComparer.Ordinal));
    }

    [GeneratedRegex(@"\b(ResetAuthenticatorKeyAsync|SetTwoFactorEnabledAsync|GenerateNewTwoFactorRecoveryCodesAsync)\s*\(|\.TwoFactorEnabled\s*=[^=]")]
    private static partial Regex ReplacesAuthenticator();

    private static string PasswordLink(string page)
    {
        var link = Regex.Match(page, "<a href=\"([^\"]+)\"[^>]*>Enter your password</a>");
        Assert.True(link.Success, "The page offers no way to give the password.");
        return WebUtility.HtmlDecode(link.Groups[1].Value);
    }

    private async Task<ApplicationUser> AccountAsync(TestAccount account)
    {
        using var scope = host.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(account.UserId.ToString()))!;
    }

    /// <summary>The account's key and its stored recovery codes.</summary>
    private async Task<(string? Key, string? RecoveryCodes)> AuthenticatorAsync(TestAccount account)
    {
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByIdAsync(account.UserId.ToString()))!;
        return (await users.GetAuthenticatorKeyAsync(user), await users.GetAuthenticationTokenAsync(user, "[AspNetUserStore]", "RecoveryCodes"));
    }

    private async Task<string?> GiveRecoveryCodesAsync(TestAccount account)
    {
        using (var scope = host.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            await users.GenerateNewTwoFactorRecoveryCodesAsync((await users.FindByIdAsync(account.UserId.ToString()))!, 10);
        }
        return (await AuthenticatorAsync(account)).RecoveryCodes;
    }
}

/// <summary>
/// A host where one save of an account can be refused, as Identity refuses it when another request saved the account first; where
/// the session can be found locked or ended by a request that began before; where the audit row of a session issued again can be
/// refused; and where one agency asks for the password before every privileged change.
/// </summary>
public sealed class RefusingAccountsHost : ApiTestHost, IAsyncLifetime
{
    public static readonly Guid StrictAgency = Guid.NewGuid();

    private int _allowed = -1;
    private SessionGateStatus? _found;

    /// <summary>Before the first sign-in, which reads every agency's window and keeps it for half a minute.</summary>
    async Task IAsyncLifetime.InitializeAsync()
    {
        await InitializeAsync();
        await EnsureAgencyAsync(StrictAgency, name: "Strict Police", code: "STR");
        await SetAgencySettingAsync(StrictAgency, ConfigurationKeys.PrivilegedReauthenticationMinutes, "0");
    }

    /// <summary>Refuses one save of an account, after <paramref name="after"/> more that go through.</summary>
    public void RefuseSave(int after = 0) => _allowed = after;

    /// <summary>Refuses nothing from here on. True when what <see cref="RefuseSave"/> asked for never came.</summary>
    public bool StopRefusing()
    {
        var waiting = _allowed >= 0;
        _allowed = -1;
        return waiting;
    }

    /// <summary>Whether the audit row of a session issued again can not be written.</summary>
    public bool RefuseReissues { get; set; }

    /// <summary>What the next check of a session inside a request finds.</summary>
    public void FindSession(SessionGateStatus status) => _found = status;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.AddScoped<IUserValidator<ApplicationUser>>(_ => new Validator(this));
            var inner = services.Last(d => d.ServiceType == typeof(ISessionGate));
            services.Remove(inner);
            services.AddScoped<ISessionGate>(sp => new Gate(
                (ISessionGate)(inner.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, inner.ImplementationType!)), this));
            var trail = services.Last(d => d.ServiceType == typeof(IAuditWriter));
            services.Remove(trail);
            services.Add(new ServiceDescriptor(typeof(IAuditWriter), sp => new Trail(
                (IAuditWriter)(trail.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, trail.ImplementationType!)), this), trail.Lifetime));
        });
    }

    private sealed class Validator(RefusingAccountsHost host) : IUserValidator<ApplicationUser>
    {
        public Task<IdentityResult> ValidateAsync(UserManager<ApplicationUser> manager, ApplicationUser user) =>
            Task.FromResult(host._allowed >= 0 && host._allowed-- == 0
                ? IdentityResult.Failed(new IdentityErrorDescriber().ConcurrencyFailure())
                : IdentityResult.Success);
    }

    private sealed class Trail(IAuditWriter inner, RefusingAccountsHost host) : IAuditWriter
    {
        public Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken) =>
            host.RefuseReissues && entry.ActionType == AuthenticationActions.SessionReissued
                ? throw new InvalidOperationException("The audit database is unavailable.")
                : inner.WriteAsync(entry, cancellationToken);
    }

    private sealed class Gate(ISessionGate inner, RefusingAccountsHost host) : ISessionGate
    {
        public Task<SessionGateResult> CheckAsync(CancellationToken cancellationToken = default)
        {
            if (host._found is not { } status)
                return inner.CheckAsync(cancellationToken);
            host._found = null;
            return Task.FromResult(new SessionGateResult(status));
        }
    }
}
