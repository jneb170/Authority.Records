using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.UI.Demo;
using Modules.Records.UI.Tests.Api;
using Modules.Records.UI.Tests.Api.Systems;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Account;

/// <summary>
/// Roadmap 1.5 PR 7a (D17, D18) through the real host: the sign-in, code, unlock and set-password pages, and the API's sign-in and
/// re-authentication in one count with them, refuse a try past the limit before anything it holds is checked; a right password never
/// uses one up; reading a page and the demo's button have no limit. <c>SignInThrottleTests</c> has the counting.
/// </summary>
public sealed class WebSignInThrottleTests(WebSignInThrottleTests.AddressHost host) : IClassFixture<WebSignInThrottleTests.AddressHost>
{
    private const string Wrong = "Wrong-Pass-1!";

    [Fact]
    public async Task The_eleventh_wrong_password_for_a_name_is_refused_with_how_long_to_wait_and_one_row()
    {
        var (client, address) = host.ClientSomewhere();
        using var _client = client;
        var before = (await host.AuthenticationRowsAsync()).Count;
        for (var i = 0; i < SignInThrottle.TriesPerAccount; i++)
            Assert.Equal(HttpStatusCode.OK, (await SignInAsync(client, "nobody@api-tests.example", Wrong)).StatusCode);

        var refused = await SignInAsync(client, "nobody@api-tests.example", Wrong);
        await SignInAsync(client, "nobody@api-tests.example", Wrong);

        await RefusedAsync(refused);
        // Ten rows for ten tries; the two refused are one row, once the minute is over or the host stops.
        await host.RecordRefusalsAsync();
        var rows = (await host.AuthenticationRowsAsync()).Where(r => r.ClientAddress == address).ToList();
        Assert.Equal(SignInThrottle.TriesPerAccount, rows.Count(r => r.ActionType == AuthenticationActions.SignInFailed));
        var row = Assert.Single(rows, r => r.ActionType == AuthenticationActions.SignInThrottled);
        Assert.Equal((AuditOutcomes.Denied, "{\"refused\":2}", (Guid?)null, (Guid?)null, (Guid?)null),
            (row.Outcome, row.Payload, row.UserId, row.AgencyId, row.JurisdictionId));
        Assert.Equal(SignInThrottle.TriesPerAccount + 1, rows.Count);
        Assert.True((await host.AuthenticationRowsAsync()).Count >= before + rows.Count);
    }

    [Fact]
    public async Task A_station_signs_in_from_one_address_however_many_they_are()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, enrolMfa: false);
        var (_, address) = host.ClientSomewhere();
        // One wrong try left there for the address, and for this account.
        host.UseUp(address, SignInTryKind.SignIn, SignInThrottle.TriesPerAddress - 1);

        for (var i = 0; i < SignInThrottle.TriesPerAccount + 5; i++)
        {
            using var client = host.ClientAt(address);
            Assert.Equal(HttpStatusCode.Redirect, (await SignInAsync(client, officer.Email, ApiTestHost.Password)).StatusCode);
        }
    }

    [Theory]
    [InlineData("/account/login-mfa")]
    [InlineData("/api/v1/auth/sign-in/mfa")]
    public async Task A_station_that_signs_in_with_codes_does_not_use_up_its_tries_either(string step)
    {
        var (_, address) = host.ClientSomewhere();
        host.UseUp(address, SignInTryKind.SignIn, SignInThrottle.TriesPerAddress - 1);

        for (var i = 0; i < 2; i++)
        {
            var officer = await host.CreateUserAsync(RoleNames.Officer);
            using var client = host.ClientAt(address);
            if (step.StartsWith("/api", StringComparison.Ordinal))
            {
                Assert.Equal(HttpStatusCode.OK, (await client.SignInAsync(officer)).StatusCode);
            }
            else
            {
                await SignInAsync(client, officer.Email, ApiTestHost.Password);
                Assert.Equal(HttpStatusCode.Redirect,
                    (await SignInPageAuditTests.PostFormAsync(client, step, ("Input.Code", Totp.Code(officer.AuthenticatorKey!)))).StatusCode);
            }
            Assert.Single(await host.SessionsOfAsync(officer.UserId));
        }
    }

    [Fact]
    public async Task A_stranger_s_tries_from_elsewhere_do_not_use_up_the_officer_s()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, enrolMfa: false);
        var (stranger, strangersAddress) = host.ClientSomewhere();
        host.UseUp(strangersAddress, SignInTryKind.SignIn, SignInThrottle.TriesPerAccount, officer.Email);

        await RefusedAsync(await SignInAsync(stranger, officer.Email, Wrong));
        // Refused before the account was looked at, so nothing counts toward its lockout, however long it goes on.
        Assert.Equal(0, await FailedAttemptsAsync(officer));

        var (own, _) = host.ClientSomewhere();
        Assert.Equal(HttpStatusCode.Redirect, (await SignInAsync(own, officer.Email, ApiTestHost.Password)).StatusCode);
        stranger.Dispose();
        own.Dispose();
    }

    /// <summary>
    /// CJIS AC-7 (review round 2): five wrong tries lock an account however many come at the same moment, and from wherever. Each is
    /// checked in its turn, so the sixth finds the account locked; before, most of them were never counted.
    /// </summary>
    [Fact]
    public async Task Wrong_passwords_sent_at_the_same_moment_lock_the_account_at_the_fifth()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, enrolMfa: false);
        var strangers = Enumerable.Range(0, 24).Select(_ => host.ClientSomewhere()).ToList();
        foreach (var (stranger, _) in strangers)
        {
            await stranger.RefreshAntiforgeryTokenAsync();
            await stranger.PostPasswordAsync("nobody@api-tests.example", Wrong); // The notice is read now.
        }

        var answers = await Task.WhenAll(strangers.Select((s, i) => Task.Run(() => i % 2 == 0
            ? s.Client.PostPasswordAsync(officer.Email, Wrong)
            : SignInAsync(s.Client, officer.Email, Wrong))));

        Assert.All(answers, a => Assert.True(a.StatusCode is HttpStatusCode.OK or HttpStatusCode.Unauthorized, $"{a.StatusCode}"));
        var addresses = strangers.Select(s => s.Address).ToHashSet();
        var rows = (await host.AuthenticationRowsAsync()).Where(r => addresses.Contains(r.ClientAddress!) && r.UserId == officer.UserId).ToList();
        Assert.Equal(4, rows.Count(r => r.ActionType == AuthenticationActions.SignInFailed));
        Assert.Single(rows, r => r.Message == "Sign-in refused: wrong password, and the account is now locked out.");
        Assert.Equal(strangers.Count - 5, rows.Count(r => r.Message == "Sign-in refused: the account is locked out."));
        // Locked: the right password signs nobody in.
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(strangers[0].Client, officer.Email, ApiTestHost.Password)).StatusCode);
        Assert.Empty(await host.SessionsOfAsync(officer.UserId));
        strangers.ForEach(s => s.Client.Dispose());
    }

    /// <summary>The same for a code, and for a password given in an open session: every check takes its turn (review round 3).</summary>
    [Theory]
    [InlineData("/account/login-mfa", "Sign-in refused: the authenticator code was wrong")]
    [InlineData("/api/v1/auth/reauthenticate", "Re-authentication refused: wrong password")]
    [InlineData("/account/set-password", "Password change refused: wrong current password")]
    public async Task Wrong_codes_and_confirmations_sent_at_the_same_moment_do_too(string step, string refusal)
    {
        var code = step == "/account/login-mfa";
        var officer = await host.CreateUserAsync(RoleNames.Officer, enrolMfa: code);
        if (step == "/account/set-password") // Otherwise setting up a code comes first.
        {
            using var scope = host.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Users.Where(u => u.Id == officer.UserId.ToString()).ExecuteUpdateAsync(u => u
                .SetProperty(x => x.PasswordChangeRequired, PasswordChangeReasons.Temporary)
                .SetProperty(x => x.TemporaryPasswordExpiresUtc, DateTime.UtcNow.AddDays(7)));
        }
        var clients = Enumerable.Range(0, 16).Select(_ => host.ClientSomewhere().Client).ToList();
        var tries = new List<Func<Task>>();
        foreach (var client in clients)
        {
            Assert.Equal(HttpStatusCode.Redirect, (await SignInAsync(client, officer.Email, ApiTestHost.Password)).StatusCode);
            await client.RefreshAntiforgeryTokenAsync();
            // The page is read first: once the account locks, its sessions end and it shows no form.
            var form = step.StartsWith("/api", StringComparison.Ordinal)
                ? null
                : await SignInPageAuditTests.FormAsync(client, step, code
                    ? [("Input.Code", "000000")]
                    : [("Input.CurrentPassword", Wrong), ("Input.NewPassword", "Copper-Lantern-Quarry-6"), ("Input.ConfirmPassword", "Copper-Lantern-Quarry-6")]);
            tries.Add(() => form is null ? client.PostAsync(step, new { password = Wrong }) : client.Http.PostAsync(step, form));
        }

        await Task.WhenAll(tries.Select(Task.Run));

        var rows = (await host.AuthenticationRowsAsync()).Where(r => r.UserId == officer.UserId).ToList();
        Assert.Equal(4, rows.Count(r => r.Message == refusal + "."));
        Assert.Single(rows, r => r.Message == refusal + ", and the account is now locked out.");
        clients.ForEach(c => c.Dispose());
    }

    /// <summary>A name with a character no name can hold (review round 2) is refused, counted and recorded like any other.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_name_that_is_no_text_is_a_wrong_try_like_any_other(bool api)
    {
        var (client, address) = host.ClientSomewhere();
        using var _client = client;
        await client.RefreshAntiforgeryTokenAsync();
        const string name = "a\uFFFEb@example.test";

        for (var i = 0; i < SignInThrottle.TriesPerAccount; i++)
        {
            if (api)
                Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostPasswordAsync(name, Wrong)).StatusCode);
            else
                Assert.Equal(HttpStatusCode.OK, (await SignInAsync(client, name, Wrong)).StatusCode);
        }

        if (api)
            await ApiRefusedAsync(await client.PostPasswordAsync(name, Wrong));
        else
            await RefusedAsync(await SignInAsync(client, name, Wrong));
        Assert.Equal(SignInThrottle.TriesPerAccount,
            (await host.AuthenticationRowsAsync()).Count(r => r.ClientAddress == address && r.ActionType == AuthenticationActions.SignInFailed));
    }

    [Fact]
    public async Task A_code_past_the_limit_is_not_checked()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        var (client, address) = host.ClientSomewhere();
        using var _client = client;
        await SignInAsync(client, officer.Email, ApiTestHost.Password);
        host.UseUp(address, SignInTryKind.SignIn, SignInThrottle.TriesPerAddress);

        var refused = await SignInPageAuditTests.PostFormAsync(client, "/account/login-mfa", ("Input.Code", Totp.Code(officer.AuthenticatorKey!)));

        await RefusedAsync(refused);
        Assert.Empty(await host.SessionsOfAsync(officer.UserId));
        Assert.Equal(0, await FailedAttemptsAsync(officer));
    }

    [Fact]
    public async Task An_unlock_and_a_confirmation_have_a_limit_of_their_own_that_the_sign_in_page_s_does_not_touch()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        var (client, address) = host.ClientSomewhere();
        using var _client = client;
        Assert.Equal(HttpStatusCode.OK, (await client.SignInAsync(officer)).StatusCode);
        var session = Assert.Single(await host.SessionsOfAsync(officer.UserId));
        await host.IdleAsync(session.Id, TimeSpan.FromMinutes(29));

        // A flood on the sign-in page from the same address: the person at work there unlocks all the same.
        host.UseUp(address, SignInTryKind.SignIn, SignInThrottle.TriesPerAddress);
        Assert.Equal(HttpStatusCode.Redirect, (await SignInPageAuditTests.PostFormAsync(client, "/account/unlock",
            ("Input.Password", ApiTestHost.Password))).StatusCode);

        // Their own wrong tries: the page and the API are one count, and a refused one reaches no password check.
        host.UseUp(address, SignInTryKind.Reauthentication, SignInThrottle.TriesPerAccount, officer.UserId.ToString());
        await RefusedAsync(await SignInPageAuditTests.PostFormAsync(client, "/account/unlock", ("Input.Password", Wrong)));
        await ApiRefusedAsync(await client.PostAsync("/api/v1/auth/reauthenticate", new { password = Wrong }));
        Assert.Equal(0, await FailedAttemptsAsync(officer));
        Assert.Null((await host.SessionsOfAsync(officer.UserId))[0].EndedUtc);
    }

    [Fact]
    public async Task A_right_password_that_unlocks_is_never_used_up_nor_one_with_nothing_typed()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        var (client, _) = host.ClientSomewhere();
        using var _client = client;
        await client.SignInAsync(officer);

        for (var i = 0; i < SignInThrottle.TriesPerAccount + 2; i++)
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/v1/auth/reauthenticate", new { password = "" })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/v1/auth/reauthenticate", new { password = ApiTestHost.Password })).StatusCode);
        }
    }

    [Fact]
    public async Task A_new_password_past_the_limit_is_not_set_and_one_the_rules_refuse_is_no_wrong_try()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        var (client, address) = host.ClientSomewhere();
        using var _client = client;
        await client.SignInAsync(officer);
        Task<HttpResponseMessage> SetAsync(string current, string password) => SignInPageAuditTests.PostFormAsync(client, "/account/set-password",
            ("Input.CurrentPassword", current), ("Input.NewPassword", password), ("Input.ConfirmPassword", password));

        for (var i = 0; i < SignInThrottle.TriesPerAccount + 1; i++)
            Assert.Equal(HttpStatusCode.OK, (await SetAsync(ApiTestHost.Password, "password1234")).StatusCode);

        host.UseUp(address, SignInTryKind.Reauthentication, SignInThrottle.TriesPerAccount, officer.UserId.ToString());
        await RefusedAsync(await SetAsync(ApiTestHost.Password, "Quiet-Meadow-Copper-9"));

        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.True(await users.CheckPasswordAsync((await users.FindByIdAsync(officer.UserId.ToString()))!, ApiTestHost.Password));
    }

    [Fact]
    public async Task Reading_the_pages_is_not_limited()
    {
        var (client, address) = host.ClientSomewhere();
        using var _client = client;
        host.UseUp(address, SignInTryKind.SignIn, SignInThrottle.TriesPerAddress);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/account/login")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/options")).StatusCode);
    }

    /// <summary>The app's sign-in screen has the page's limits, in one count with it (owner, 26 December 2026).</summary>
    [Fact]
    public async Task The_api_s_sign_in_and_the_page_s_are_one_count()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        var (client, address) = host.ClientSomewhere();
        using var _client = client;
        await client.RefreshAntiforgeryTokenAsync();
        for (var i = 0; i < SignInThrottle.TriesPerAccount / 2; i++)
        {
            await SignInAsync(client, "nobody@api-tests.example", Wrong);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostPasswordAsync("nobody@api-tests.example", Wrong)).StatusCode);
        }

        await ApiRefusedAsync(await client.PostPasswordAsync("nobody@api-tests.example", Wrong));
        await RefusedAsync(await SignInAsync(client, "nobody@api-tests.example", Wrong));
        // A colleague at the same station is not held up, password or code.
        Assert.Equal(HttpStatusCode.OK, (await client.SignInAsync(officer)).StatusCode);

        // Nor is anybody's code checked past the address's limit.
        var (second, elsewhere) = host.ClientSomewhere();
        using var _second = second;
        await second.RefreshAntiforgeryTokenAsync();
        Assert.Equal("second-factor-required", await ApiClient.StatusOfAsync(await second.PostPasswordAsync(officer.Email, ApiTestHost.Password)));
        host.UseUp(elsewhere, SignInTryKind.SignIn, SignInThrottle.TriesPerAddress);
        await ApiRefusedAsync(await second.PostAsync("/api/v1/auth/sign-in/mfa", new { code = "000000" }));
        Assert.Equal(0, await FailedAttemptsAsync(officer));
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, null)] // No second factor yet: refused, but the password was right.
    [InlineData(true, PasswordChangeReasons.Temporary)]
    public async Task A_right_password_over_the_api_never_counts_whatever_the_answer(bool enrolled, string? mustChange)
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, enrolMfa: enrolled);
        if (mustChange is not null)
        {
            using var scope = host.Services.CreateScope();
            var accounts = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            Assert.Equal(1, await accounts.Users.Where(u => u.Id == officer.UserId.ToString()).ExecuteUpdateAsync(u => u
                .SetProperty(x => x.PasswordChangeRequired, mustChange).SetProperty(x => x.TemporaryPasswordExpiresUtc, DateTime.UtcNow.AddDays(7))));
        }
        var (client, address) = host.ClientSomewhere();
        using var _client = client;
        host.UseUp(address, SignInTryKind.SignIn, SignInThrottle.TriesPerAddress - 1);
        await client.RefreshAntiforgeryTokenAsync();

        for (var i = 0; i < 3; i++)
            Assert.NotEqual(HttpStatusCode.TooManyRequests, (await client.PostPasswordAsync(officer.Email, ApiTestHost.Password)).StatusCode);
    }

    [Fact]
    public async Task Pressing_the_demo_button_of_a_server_without_the_demo_is_a_wrong_try()
    {
        var (client, address) = host.ClientSomewhere();
        using var _client = client;
        host.UseUp(address, SignInTryKind.SignIn, SignInThrottle.TriesPerAddress - 1);

        Assert.Equal(HttpStatusCode.OK, (await SignInPageAuditTests.PostFormAsync(client, "/account/login?handler=Demo")).StatusCode);
        await RefusedAsync(await SignInPageAuditTests.PostFormAsync(client, "/account/login?handler=Demo"));

        Assert.Single(await host.AuthenticationRowsAsync(), r => r.ClientAddress == address);
    }

    /// <summary>D16: with no exemption left, a demo account must be able to set up the second factor it is asked for.</summary>
    [Fact]
    public async Task With_the_demo_off_a_demo_account_can_set_up_a_second_factor()
    {
        var visitor = await host.CreateUserAsync(RoleNames.Supervisor, enrolMfa: false, demoVisitor: true);
        var (client, _) = host.ClientSomewhere();
        using var _client = client;
        await SignInAsync(client, visitor.Email, ApiTestHost.Password);

        Assert.Contains("aria-label=\"Setup key\"", await client.Http.GetStringAsync("/account/mfa"));
    }

    /// <summary>D16: a demo account an earlier run of the demo left behind, at the start of a host that does not run it.</summary>
    [Fact]
    public async Task With_the_demo_off_its_accounts_lose_their_published_passwords_and_the_shared_one_can_lock()
    {
        async Task<T> WithAsync<T>(Func<UserManager<ApplicationUser>, Task<T>> read)
        {
            using var scope = host.Services.CreateScope();
            return await read(scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>());
        }
        // A start of the whole host on the same databases.
        async Task RetireAsync()
        {
            await using var started = host.WithWebHostBuilder(_ => { });
            _ = started.Services;
        }

        await RetireAsync(); // No such account: nothing to do, and none is made.
        Assert.Null(await WithAsync(users => users.FindByEmailAsync(DemoUserDefaults.Email)));

        async Task LeaveAsync(string email, string password)
        {
            await WithAsync(async users =>
            {
                var left = new ApplicationUser
                {
                    UserName = email, Email = email, EmailConfirmed = true, FirstName = "Demo", LastName = "User",
                    IsActive = true, JurisdictionId = ApiTestHost.JurisdictionId, AgencyId = ApiTestHost.AgencyA,
                };
                left.PasswordHash = users.PasswordHasher.HashPassword(left, password);
                Assert.True((await users.CreateAsync(left)).Succeeded);
                return await users.SetLockoutEnabledAsync(left, email != DemoUserDefaults.Email);
            });
        }
        await LeaveAsync(DemoUserDefaults.Email, DemoUserDefaults.Password);
        await LeaveAsync(DemoUserDefaults.AdminEmail, DemoUserDefaults.LegacyAdminPassword);
        // Whoever signed in with a password everybody can read (review round 2) must not keep the session it gave.
        var (reader, _) = host.ClientSomewhere();
        using var _reader = reader;
        Assert.Equal(HttpStatusCode.Redirect, (await SignInAsync(reader, DemoUserDefaults.Email, DemoUserDefaults.Password)).StatusCode);

        await RetireAsync();

        var shared = await WithAsync(async users => Guid.Parse((await users.FindByEmailAsync(DemoUserDefaults.Email))!.Id));
        Assert.NotNull(Assert.Single(await host.SessionsOfAsync(shared)).EndedUtc);
        Assert.Single(await host.AuthenticationRowsAsync(), r => r.UserId == shared && r.ActionType == AuthenticationActions.SessionRevoked);
        await WithAsync(async users =>
        {
            var account = (await users.FindByEmailAsync(DemoUserDefaults.Email))!;
            Assert.True(await users.GetLockoutEnabledAsync(account));
            Assert.False(await users.CheckPasswordAsync(account, DemoUserDefaults.Password));
            Assert.True(await users.HasPasswordAsync(account));
            var admin = (await users.FindByEmailAsync(DemoUserDefaults.AdminEmail))!;
            Assert.False(await users.CheckPasswordAsync(admin, DemoUserDefaults.LegacyAdminPassword));

            // A password of its own stays through the next start.
            admin.PasswordHash = users.PasswordHasher.HashPassword(admin, ApiTestHost.Password);
            return await users.UpdateAsync(admin);
        });
        await RetireAsync();
        Assert.True(await WithAsync(async users =>
            await users.CheckPasswordAsync((await users.FindByEmailAsync(DemoUserDefaults.AdminEmail))!, ApiTestHost.Password)));
    }

    private static Task<HttpResponseMessage> SignInAsync(ApiClient client, string email, string password) =>
        SignInPageAuditTests.PostFormAsync(client, "/account/login", ("Input.Email", email), ("Input.Password", password));

    /// <summary>429, how long to wait in the header and in words, and nothing about the account.</summary>
    internal static async Task RefusedAsync(HttpResponseMessage response)
    {
        var html = await response.Content.ReadAsStringAsync();
        Assert.True(HttpStatusCode.TooManyRequests == response.StatusCode, $"{(int)response.StatusCode}: {html}");
        Assert.InRange(response.Headers.RetryAfter!.Delta!.Value, TimeSpan.FromSeconds(1), SignInThrottle.Window);
        Assert.Contains("Too many wrong tries have come from this network in the last minute.", html);
        Assert.Contains("it does not count toward locking an account", html);
        Assert.DoesNotContain("Invalid email or password", html);
    }

    private static async Task ApiRefusedAsync(HttpResponseMessage response)
    {
        var problem = await Problem.ReadAsync(response, HttpStatusCode.TooManyRequests);
        Assert.Equal(("rate-limited", "Too many tries"), (Problem.Code(problem), problem.GetProperty("title").GetString()));
        Assert.InRange(response.Headers.RetryAfter!.Delta!.Value, TimeSpan.FromSeconds(1), SignInThrottle.Window);
    }

    private async Task<int> FailedAttemptsAsync(TestAccount account)
    {
        using var scope = host.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Users.AsNoTracking()
            .SingleAsync(u => u.Id == account.UserId.ToString())).AccessFailedCount;
    }

    /// <summary>The real host, with a client address each test chooses, so that no test meets another's count.</summary>
    public class AddressHost : ApiTestHost
    {
        private int _addresses;

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddSingleton<IStartupFilter, SystemsApiHost.ClientAddress>());
        }

        public ApiClient ClientAt(string address)
        {
            var client = NewClient();
            client.Http.DefaultRequestHeaders.Add(SystemsApiHost.AddressHeader, address);
            return client;
        }

        /// <summary>A client at an address nobody else of this host has.</summary>
        public (ApiClient Client, string Address) ClientSomewhere()
        {
            var address = $"203.0.113.{Interlocked.Increment(ref _addresses)}";
            return (ClientAt(address), address);
        }

        /// <summary>Uses up wrong tries at <paramref name="address"/>, as posts would: for one account, or for none in particular.</summary>
        public void UseUp(string address, SignInTryKind kind, int tries, string? account = null)
        {
            var http = new DefaultHttpContext();
            http.Connection.RemoteIpAddress = IPAddress.Parse(address);
            for (var i = 0; i < tries; i++)
            {
                using var attempt = Services.GetRequiredService<SignInThrottle>().Begin(http, kind, account);
                Assert.False(attempt.IsRefused);
            }
        }

        /// <summary>Writes the refusals' rows, as the host does when it stops. Its background services are off here.</summary>
        public Task RecordRefusalsAsync() => new SignInThrottleRecorder(Services.GetRequiredService<IServiceScopeFactory>(),
            Services.GetRequiredService<SignInThrottle>(), TimeProvider.System, NullLogger<SignInThrottleRecorder>.Instance).WriteAsync(all: true);
    }
}

/// <summary>Right passwords while the audit trail takes no row (roadmap 1.5 PR 7a, review round 2).</summary>
public sealed class UnrecordedSignInThrottleTests(UnrecordedSignInThrottleTests.BrokenTrailHost host) : IClassFixture<UnrecordedSignInThrottleTests.BrokenTrailHost>
{
    /// <summary>No session starts unrecorded, and no try was wrong: whoever kept trying signs in as soon as the trail is back.</summary>
    [Fact]
    public async Task Signing_in_is_refused_and_uses_up_no_tries()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, enrolMfa: false);
        var (client, _) = host.ClientSomewhere();
        using var _client = client;

        await WhileBrokenAsync(async () => Assert.Equal(HttpStatusCode.InternalServerError, (await SignInAsync()).StatusCode));

        Assert.All(await host.SessionsOfAsync(officer.UserId), s => Assert.NotNull(s.EndedUtc));
        Assert.Equal(HttpStatusCode.Redirect, (await SignInAsync()).StatusCode);

        Task<HttpResponseMessage> SignInAsync() => SignInPageAuditTests.PostFormAsync(client, "/account/login",
            ("Input.Email", officer.Email), ("Input.Password", ApiTestHost.Password));
    }

    [Fact]
    public async Task Confirming_a_password_is_refused_and_uses_up_no_tries()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));

        await WhileBrokenAsync(async () => Assert.Equal(HttpStatusCode.ServiceUnavailable, (await ConfirmAsync()).StatusCode));

        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync()).StatusCode);

        Task<HttpResponseMessage> ConfirmAsync() => client.PostAsync("/api/v1/auth/reauthenticate", new { password = ApiTestHost.Password });
    }

    /// <summary>More times than an account has tries.</summary>
    private async Task WhileBrokenAsync(Func<Task> tryAsync)
    {
        host.Broken = true;
        try
        {
            for (var i = 0; i < SignInThrottle.TriesPerAccount + 1; i++)
                await tryAsync();
        }
        finally
        {
            host.Broken = false;
        }
    }

    /// <summary>The real host, whose audit trail can be made to take no row.</summary>
    public sealed class BrokenTrailHost : WebSignInThrottleTests.AddressHost
    {
        public volatile bool Broken;

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                var real = services.Last(d => d.ServiceType == typeof(IAuditWriter));
                services.Add(new ServiceDescriptor(typeof(IAuditWriter), sp => new Writer(this,
                    (IAuditWriter)(real.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, real.ImplementationType!))), real.Lifetime));
            });
        }

        private sealed class Writer(BrokenTrailHost host, IAuditWriter trail) : IAuditWriter
        {
            public Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken) =>
                host.Broken ? Task.FromException(new IOException("no disk")) : trail.WriteAsync(entry, cancellationToken);
        }
    }
}

/// <summary>The demo's visitors, who all use the same accounts, often from one address (roadmap 1.5 PR 7a, D17).</summary>
public sealed class DemoSignInThrottleTests(DemoSignInThrottleTests.DemoHost host) : IClassFixture<DemoSignInThrottleTests.DemoHost>
{
    [Fact]
    public async Task The_demo_button_works_where_every_wrong_try_is_used_up_and_uses_none()
    {
        var (_, address) = host.ClientSomewhere();
        host.UseUp(address, SignInTryKind.SignIn, SignInThrottle.TriesPerAddress - 1);
        for (var i = 0; i < 12; i++)
            await PressAsync(address, HttpStatusCode.Redirect);

        host.UseUp(address, SignInTryKind.SignIn, 1);
        await PressAsync(address, HttpStatusCode.Redirect);
    }

    /// <summary>Each refused change of role is an audit row, so an address gets only as many as it has wrong tries.</summary>
    [Fact]
    public async Task Refused_changes_of_role_use_up_the_address_s_tries_and_then_write_no_more_rows()
    {
        var (visitor, address) = host.ClientSomewhere();
        using var _visitor = visitor;
        Assert.Equal(HttpStatusCode.Redirect, (await SignInPageAuditTests.PostFormAsync(visitor, "/account/login?handler=Demo")).StatusCode);
        await visitor.RefreshAntiforgeryTokenAsync();
        host.UseUp(address, SignInTryKind.SignIn, SignInThrottle.TriesPerAddress - 1);
        var before = await RefusedChangesAsync();

        // This host's visitors share one account, so it offers no role.
        await Problem.ReadAsync(await ChangeAsync(), HttpStatusCode.NotFound);
        Assert.Equal(before + 1, await RefusedChangesAsync());
        Assert.Equal("rate-limited", Problem.Code(await Problem.ReadAsync(await ChangeAsync(), HttpStatusCode.TooManyRequests)));
        Assert.Equal(before + 1, await RefusedChangesAsync());

        Task<HttpResponseMessage> ChangeAsync() => visitor.PutAsync("/api/v1/auth/demo-role", new { role = "records" });
        async Task<int> RefusedChangesAsync() => (await host.AuthenticationRowsAsync()).Count(r => r.EventType == DemoEntry.ChangeRoleStep);
    }

    /// <summary>
    /// The start of a server whose demo was just switched off (D16). Otherwise whoever pressed the button before could give the demo
    /// account a second factor of their own and stay.
    /// </summary>
    [Fact]
    public async Task Switching_the_demo_off_ends_the_sessions_its_button_opened_and_no_others()
    {
        var (visitor, _) = host.ClientSomewhere();
        using var _visitor = visitor;
        Assert.Equal(HttpStatusCode.Redirect, (await SignInPageAuditTests.PostFormAsync(visitor, "/account/login?handler=Demo")).StatusCode);
        // One whose holder has proved a second factor since.
        var (enrolled, _) = host.ClientSomewhere();
        using var _enrolled = enrolled;
        Assert.Equal(HttpStatusCode.Redirect, (await SignInPageAuditTests.PostFormAsync(enrolled, "/account/login?handler=Demo")).StatusCode);
        using (var scope = host.Services.CreateScope())
        {
            var open = scope.ServiceProvider.GetRequiredService<AuthDbContext>().UserSessions.Where(s => s.AuthenticationMethods == SessionMethods.Demo);
            var last = await open.OrderByDescending(s => s.SignedInUtc).Select(s => s.Id).FirstAsync();
            Assert.Equal(1, await open.Where(s => s.Id == last).ExecuteUpdateAsync(s => s.SetProperty(x => x.AuthenticationMethods, "demo otp")));
        }
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var atWork = await host.SignedInAsync(officer);
        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync("/api/v1/auth/me")).StatusCode);

        await DemoSeeder.RetireAsync(host.Services, NullLogger.Instance);

        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await enrolled.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await atWork.GetAsync("/api/v1/auth/me")).StatusCode);
        var ended = (await host.AuthenticationRowsAsync()).Where(r => r.Message == "Session ended by the server: the demo is switched off.").ToList();
        Assert.NotEmpty(ended);
        Assert.All(ended, r => Assert.Equal(AuthenticationActions.SessionRevoked, r.ActionType));
        Assert.DoesNotContain(ended, r => r.UserId == officer.UserId);

        await DemoSeeder.RetireAsync(host.Services, NullLogger.Instance);
        Assert.Equal(ended.Count, (await host.AuthenticationRowsAsync()).Count(r => r.Message == ended[0].Message));
    }

    private async Task PressAsync(string address, HttpStatusCode expected)
    {
        using var client = host.ClientAt(address);
        Assert.Equal(expected, (await SignInPageAuditTests.PostFormAsync(client, "/account/login?handler=Demo")).StatusCode);
    }

    public sealed class DemoHost : WebSignInThrottleTests.AddressHost
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Demo:Enabled", "true");
            builder.UseSetting("Demo:Visitors:Enabled", "false");
        }
    }
}

/// <summary>A server that says it asks for no second factor (roadmap 1.5 PR 7a, D18): true only for a browser on that machine.</summary>
public sealed class LooseHostSignInTests(LooseHostSignInTests.LooseHost host) : IClassFixture<LooseHostSignInTests.LooseHost>
{
    [Theory]
    [InlineData("127.0.0.1", HttpStatusCode.OK)]
    [InlineData("203.0.113.9", HttpStatusCode.Forbidden)]
    [InlineData(null, HttpStatusCode.Forbidden)]
    public async Task A_password_alone_signs_in_from_this_machine_only(string? address, HttpStatusCode expected)
    {
        // The client's host is https://localhost, whatever its address.
        var admin = await host.CreateUserAsync(RoleNames.Admin, enrolMfa: false);
        using var client = address is null ? host.NewClient() : host.ClientAt(address);

        Assert.Equal(expected, (await client.SignInAsync(admin)).StatusCode);

        // The pages' own sign-in gives a session that reaches nothing but the enrolment page.
        using var browser = address is null ? host.NewClient() : host.ClientAt(address);
        await SignInPageAuditTests.PostFormAsync(browser, "/account/login", ("Input.Email", admin.Email), ("Input.Password", ApiTestHost.Password));
        Assert.Equal(expected, (await browser.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    /// <summary>
    /// No second factor to wait for, so the API tells of a password found too old at the password itself (roadmap 1.5 PR 6b), at
    /// the sign-in that finds it as at the next: with no session, and no try used up.
    /// </summary>
    [Fact]
    public async Task A_password_alone_that_is_too_old_gets_no_session_from_the_api()
    {
        var admin = await host.CreateUserAsync(RoleNames.Admin, enrolMfa: false);
        using var client = host.ClientAt("127.0.0.1");
        await client.RefreshAntiforgeryTokenAsync();

        // Found at the sign-in more times than the wrong tries an account has in a minute, then held by the account since the last.
        for (var time = 0; time <= SignInThrottle.TriesPerAccount + 1; time++)
        {
            if (time <= SignInThrottle.TriesPerAccount)
            {
                using var scope = host.Services.CreateScope();
                var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var account = (await users.FindByIdAsync(admin.UserId.ToString()))!;
                (account.PasswordChangeRequired, account.PasswordChangedUtc) = (null, DateTime.UtcNow.AddDays(-366));
                Assert.True((await users.UpdateAsync(account)).Succeeded);
            }

            var refused = await client.PostPasswordAsync(admin.Email, ApiTestHost.Password);

            Assert.Equal("password-change-required", Problem.Code(await Problem.ReadAsync(refused, HttpStatusCode.Forbidden)));
            Assert.False(refused.Headers.TryGetValues("Set-Cookie", out var cookies)
                && cookies.Any(c => c.StartsWith(SessionCookies.Application + "=", StringComparison.Ordinal)));
        }
        Assert.Empty(await host.SessionsOfAsync(admin.UserId));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(DemoUserDefaults.AdminEmail)] // Told of every looser setting but the demo itself.
    [InlineData(LooseHost.LoginEmail)] // The demo is off, so the account it would share is an ordinary one.
    public async Task Its_administrators_are_told(string? email)
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, email: email));

        Assert.Contains("\"signInSettingsBelowPolicy\":true", await client.Http.GetStringAsync("/api/v1/auth/me"));
    }

    /// <summary>A Super user, often the first account on a new server, works on pages the host still serves.</summary>
    [Fact]
    public async Task A_Super_user_is_told_on_the_pages_the_host_serves()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Super));

        Assert.Contains("sign-in settings do not meet the CJIS Security Policy", await client.Http.GetStringAsync("/super/jurisdictions"));
    }

    public sealed class LooseHost : WebSignInThrottleTests.AddressHost
    {
        public const string LoginEmail = "chief@loose-host.example";

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Authentication:RequireMfa", "false");
            builder.UseSetting(DemoUserMatching.LoginEmailConfigKey, LoginEmail);
        }
    }
}
