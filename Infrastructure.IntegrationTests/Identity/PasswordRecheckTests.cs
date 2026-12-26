using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Common;
using Shared.Infrastructure;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Identity.BannedPasswords;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// Roadmap 1.5 PR 6b-2 (D14, D16; CJIS IA-5(1)(a)(1), (15) and IA-5 f) through the production Identity wiring: a sign-in with a
/// password that has come onto the banned list, or that is older than the primary agency allows, gives the account a reason to
/// set a new one; an account with a second factor is told only after its code, and nothing before that says so; a password not
/// listed is looked up again with another list or after 90 days; a password of unknown age starts to age; the API's sign-in
/// gets no session; and the demo's accounts are asked for nothing while the demo runs.
/// </summary>
public sealed class PasswordRecheckTests : IDisposable
{
    private const string Officer = "officer@example.test";
    private const string Password = "Amber-Harbor-Lantern-7";
    private const string NewPassword = "Quiet-Meadow-Copper-9";
    /// <summary>On the list whatever its version (<see cref="BannedPasswordList.PublishedHere"/>), so no rule lets it be set.</summary>
    private const string Listed = "Change-Me-1!";
    private const string DemoEmail = "demo@example.test";
    private const string FirstStepOutdated =
        "Sign-in refused: the account's password, sign-in or access changed after the password step, which has to be done again.";
    private static readonly DateTimeOffset Start = new(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly BrowserCookies _auth = new();
    private readonly CapturingAuditWriter _audit = new();
    private readonly Clock _clock = new(Start);
    private readonly Ages _ages = new();
    private readonly RangeApi _api = new();

    public PasswordRecheckTests() : this(demo: false, rangeCheck: null) { }

    private PasswordRecheckTests(bool demo, string? rangeCheck)
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddScoped<AccountAuditInterceptor>();
        services.AddDbContext<AuthDbContext>((sp, o) => o.UseSqlite(_connection).AddInterceptors(sp.GetRequiredService<AccountAuditInterceptor>()));
        services.AddSingleton<TimeProvider>(_clock);
        services.AddRecordsIdentity();
        services.Configure<DemoModeOptions>(o => o.Enabled = demo);
        services.Configure<SignInSecurityOptions>(o => o.PasswordRangeCheck = rangeCheck);
        services.AddHttpClient(PwnedPasswordsRangeCheck.ClientName).ConfigurePrimaryHttpMessageHandler(() => _api);
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [DemoUserMatching.LoginEmailConfigKey] = DemoEmail })
            .Build());
        services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        services.AddAuditIdentifierTokens();
        services.AddSingleton<IAuditWriter>(_audit);
        services.Replace(ServiceDescriptor.Singleton<IAccountRules>(_ages));
        services.Replace(ServiceDescriptor.Singleton<IAuthenticationService>(_auth));
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.EnsureCreated();
    }

    // ---- The list ----

    [Fact]
    public async Task A_password_found_on_the_list_at_a_sign_in_must_be_changed_and_the_session_says_so_from_its_start()
    {
        var user = await CreateUserAsync(Officer, Listed);
        _audit.Clear();

        Assert.True((await PasswordSignInAsync(Officer, Listed)).Succeeded);

        Assert.Equal(PasswordChangeReasons.Listed, PasswordChangeReasons.Of(Session()));
        var account = await FindAsync(user.Id);
        Assert.Equal((PasswordChangeReasons.Listed, null, null),
            (account.PasswordChangeRequired, account.PasswordListCheckedUtc, account.PasswordListVersion));
        Assert.Equal(
            [
                (AuditCategories.Account, "A new password is required: a sign-in found the password on the list of common or leaked ones (Listed)."),
                (AuditCategories.Authentication, "Signed in with a password."),
            ],
            _audit.Entries.Select(e => (e.Category, e.Message)));
        Assert.All(_audit.Entries, e => Assert.DoesNotContain("Change-Me", e.Payload + e.Message, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task An_account_with_a_second_factor_is_told_only_after_its_code_and_nothing_before_says_so()
    {
        var user = await CreateUserAsync(Officer, Listed);
        var key = await EnrolAsync(user.Id);
        var clean = await CreateUserAsync("clean@example.test", Password);
        await EnrolAsync(clean.Id);
        _audit.Clear();

        Assert.True((await PasswordSignInAsync("clean@example.test", Password)).RequiresTwoFactor);
        var cleanCookie = _auth.CookieLength(IdentityConstants.TwoFactorUserIdScheme);
        var cleanRow = Assert.Single(_audit.Entries);
        Assert.True((await PasswordSignInAsync(Officer, Listed)).RequiresTwoFactor);

        // The same answer, the same row, a cookie of the same length, and nothing on the account.
        Assert.Equal(cleanCookie, _auth.CookieLength(IdentityConstants.TwoFactorUserIdScheme));
        Assert.Equal(cleanRow.Message, _audit.Entries[^1].Message);
        Assert.Equal(2, _audit.Entries.Count);
        Assert.Null((await FindAsync(user.Id)).PasswordChangeRequired);
        Assert.DoesNotContain(_auth.Principal(IdentityConstants.TwoFactorUserIdScheme)!.Claims, c => c.Value.Contains("Change-Me", StringComparison.OrdinalIgnoreCase));

        Assert.False((await CodeAsync("000000")).Succeeded);
        Assert.Null((await FindAsync(user.Id)).PasswordChangeRequired);

        Assert.True((await CodeAsync(Totp.Next(key))).Succeeded);
        Assert.Equal(PasswordChangeReasons.Listed, PasswordChangeReasons.Of(Session()));
        Assert.Equal(PasswordChangeReasons.Listed, (await FindAsync(user.Id)).PasswordChangeRequired);
        Assert.Null((await FindAsync(clean.Id)).PasswordChangeRequired);
    }

    [Theory]
    [InlineData(Listed)]
    [InlineData(NewPassword)]
    public async Task A_password_changed_before_the_code_ends_the_sign_in_that_gave_the_old_one(string old)
    {
        var user = await CreateUserAsync(Officer, old);
        var key = await EnrolAsync(user.Id);
        Assert.True((await PasswordSignInAsync(Officer, old)).RequiresTwoFactor);
        using (var scope = _provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var account = (await users.FindByIdAsync(user.Id))!;
            Assert.True((await users.ResetPasswordAsync(account, await users.GeneratePasswordResetTokenAsync(account), Password)).Succeeded);
        }

        // The right code of the account, after a password that is no longer its own: no session, and no code spent.
        var code = Totp.Next(key);
        Assert.Same(SignInResult.Failed, await CodeAsync(code));
        Assert.Null(Session());
        Assert.Null(await WithRequestAsync(s => s.GetTwoFactorAuthenticationUserAsync()));
        // Of the account, not of nobody: somebody tried its old password.
        Assert.Equal((AuthenticationActions.SecondFactorFailed, Guid.Parse(user.Id), FirstStepOutdated),
            (_audit.Entries[^1].ActionType, _audit.Entries[^1].UserId, _audit.Entries[^1].Message));

        Assert.True((await PasswordSignInAsync(Officer, Password)).RequiresTwoFactor);
        Assert.True((await CodeAsync(code)).Succeeded);
        Assert.NotNull(Session());
        Assert.Null((await FindAsync(user.Id)).PasswordChangeRequired);
    }

    [Theory]
    [InlineData(89, false, null)]
    [InlineData(90, false, PasswordChangeReasons.Listed)]
    [InlineData(1, true, PasswordChangeReasons.Listed)]
    public async Task A_password_not_on_the_list_is_looked_up_again_after_ninety_days_or_with_another_list(
        int days, bool anotherList, string? reason)
    {
        var user = await CreateUserAsync(Officer, Password);
        _audit.Clear();
        await PasswordSignInAsync(Officer, Password);
        var looked = await FindAsync(user.Id);
        Assert.Equal((Start.UtcDateTime, BannedPasswordList.Instance.Version), (looked.PasswordListCheckedUtc!.Value, looked.PasswordListVersion));
        // Housekeeping: no row but the sign-in's.
        Assert.Equal(AuthenticationActions.SignIn, Assert.Single(_audit.Entries).ActionType);

        // The password comes onto the list, as a new leak would put it there: only a new look finds out.
        await PutPasswordAsync(user.Id, Listed);
        if (anotherList)
            await WithAccountsAsync(db => db.Users.ExecuteUpdateAsync(set => set.SetProperty(u => u.PasswordListVersion, "2026-09-11")));
        _clock.Now = Start.AddDays(days);
        await PasswordSignInAsync(Officer, Listed);

        Assert.Equal(reason, (await FindAsync(user.Id)).PasswordChangeRequired);
    }

    [Fact]
    public async Task The_range_check_is_asked_where_the_host_turned_it_on_and_an_outage_asks_nothing_of_the_user()
    {
        using var host = new PasswordRecheckTests(demo: false, SignInSecurityOptions.PwnedPasswordsRangeCheckName);
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(Password)));
        host._api.Body = null;
        var user = await host.CreateUserAsync(Officer, Password);
        await host.PasswordSignInAsync(Officer, Password);
        Assert.Null((await host.FindAsync(user.Id)).PasswordChangeRequired);
        Assert.Equal(BannedPasswordList.Instance.Version, (await host.FindAsync(user.Id)).PasswordListVersion);

        // Asked again at the next sign-in, and not after it has answered.
        host._api.Body = $"{new string('A', hash.Length - 5)}:7";
        host._api.Asked.Clear();
        await host.PasswordSignInAsync(Officer, Password);
        await host.PasswordSignInAsync(Officer, Password);
        Assert.Single(host._api.Asked);
        Assert.Equal(BannedPasswordList.Instance.Version + PasswordRecheck.WithRangeCheck, (await host.FindAsync(user.Id)).PasswordListVersion);

        // Leaked since: found at the next look, a quarter later, which sends five characters of the hash.
        host._api.Body = $"{hash[5..]}:42";
        host._api.Asked.Clear();
        host._clock.Now += PasswordRecheck.RecheckAfter;
        await host.PasswordSignInAsync(Officer, Password);

        Assert.Equal(PasswordChangeReasons.Listed, (await host.FindAsync(user.Id)).PasswordChangeRequired);
        Assert.Equal([new Uri(PwnedPasswordsRangeCheck.Endpoint, hash[..5])], host._api.Asked);
    }

    [Fact]
    public async Task A_new_password_is_looked_up_though_the_one_before_it_was_a_day_ago()
    {
        using var host = new PasswordRecheckTests(demo: false, SignInSecurityOptions.PwnedPasswordsRangeCheckName);
        host._api.Body = $"{new string('A', 35)}:7";
        var user = await host.CreateUserAsync(Officer, Password);
        await host.PasswordSignInAsync(Officer, Password);
        Assert.Equal(BannedPasswordList.Instance.Version + PasswordRecheck.WithRangeCheck, (await host.FindAsync(user.Id)).PasswordListVersion);

        // Set while the range API could not be reached, so nobody has asked about this one.
        host._clock.Now += TimeSpan.FromDays(1);
        host._api.Body = null;
        using (var scope = host.CreateRequestScope(host.Session()))
        {
            Assert.Equal(OwnPasswordChangeOutcome.Changed,
                (await scope.ServiceProvider.GetRequiredService<OwnPasswordChange>().ChangeAsync(host.Session()!, Password, NewPassword)).Outcome);
        }
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(NewPassword)));
        host._api.Body = $"{hash[5..]}:42";
        host._clock.Now += TimeSpan.FromDays(1);
        await host.PasswordSignInAsync(Officer, NewPassword);

        Assert.Equal(PasswordChangeReasons.Listed, (await host.FindAsync(user.Id)).PasswordChangeRequired);
    }

    // ---- The age ----

    [Fact]
    public async Task A_password_older_than_the_agency_allows_must_be_changed_and_one_a_second_younger_need_not()
    {
        var user = await CreateUserAsync(Officer, Password, changed: Start);
        _ages.Days[user.AgencyId] = 90;
        _audit.Clear();

        _clock.Now = Start.AddDays(90).AddSeconds(-1);
        await PasswordSignInAsync(Officer, Password);
        Assert.Null(PasswordChangeReasons.Of(Session()));

        _clock.Now = Start.AddDays(90);
        await PasswordSignInAsync(Officer, Password);
        Assert.Equal(PasswordChangeReasons.Expired, PasswordChangeReasons.Of(Session()));
        Assert.Equal((PasswordChangeReasons.Expired, Start.UtcDateTime),
            ((await FindAsync(user.Id)).PasswordChangeRequired, (await FindAsync(user.Id)).PasswordChangedUtc!.Value));
        Assert.Equal("A new password is required: a sign-in found the password older than the agency allows (Expired).",
            Assert.Single(_audit.Entries, e => e.Category == AuditCategories.Account).Message);
    }

    [Fact]
    public async Task An_enrolled_accounts_old_password_is_told_after_the_code_and_a_new_one_clears_it()
    {
        var user = await CreateUserAsync(Officer, Password, changed: Start);
        var key = await EnrolAsync(user.Id);
        _clock.Now = Start.AddDays(ConfigurationKeys.DefaultPasswordMaxAgeDays);

        Assert.True((await PasswordSignInAsync(Officer, Password)).RequiresTwoFactor);
        Assert.Null((await FindAsync(user.Id)).PasswordChangeRequired);
        Assert.True((await CodeAsync(Totp.Next(key))).Succeeded);
        Assert.Equal(PasswordChangeReasons.Expired, PasswordChangeReasons.Of(Session()));

        using (var scope = CreateRequestScope(Session()))
        {
            Assert.Equal(OwnPasswordChangeOutcome.Changed,
                (await scope.ServiceProvider.GetRequiredService<OwnPasswordChange>().ChangeAsync(Session()!, Password, NewPassword)).Outcome);
        }
        Assert.Null(PasswordChangeReasons.Of(Session()));
        var changed = await FindAsync(user.Id);
        Assert.Equal((null, _clock.Now.UtcDateTime), (changed.PasswordChangeRequired, changed.PasswordChangedUtc!.Value));

        // The age counts from the new password.
        _clock.Now = _clock.Now.AddDays(ConfigurationKeys.DefaultPasswordMaxAgeDays - 1);
        await PasswordSignInAsync(Officer, NewPassword);
        await CodeAsync(Totp.Next(key));
        Assert.Null(PasswordChangeReasons.Of(Session()));
    }

    [Fact]
    public async Task A_password_of_unknown_age_starts_to_age_at_its_next_sign_in_with_no_row_of_its_own()
    {
        var user = await CreateUserAsync(Officer, Password, changed: null);
        Assert.Null((await FindAsync(user.Id)).PasswordChangedUtc);
        _audit.Clear();

        await PasswordSignInAsync(Officer, Password);
        Assert.Null(PasswordChangeReasons.Of(Session()));
        Assert.Equal(Start.UtcDateTime, (await FindAsync(user.Id)).PasswordChangedUtc);
        Assert.Equal(AuthenticationActions.SignIn, Assert.Single(_audit.Entries).ActionType);

        // Not moved by later sign-ins.
        _clock.Now = Start.AddDays(ConfigurationKeys.DefaultPasswordMaxAgeDays);
        await PasswordSignInAsync(Officer, Password);
        Assert.Equal(PasswordChangeReasons.Expired, PasswordChangeReasons.Of(Session()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_age_starts_at_the_look_at_the_password_so_the_next_sign_in_does_not_look_again(bool enrolled)
    {
        using var host = new PasswordRecheckTests(demo: false, SignInSecurityOptions.PwnedPasswordsRangeCheckName);
        host._api.Body = $"{new string('A', 35)}:7";
        var user = await host.CreateUserAsync(Officer, Password, changed: null);
        var key = enrolled ? await host.EnrolAsync(user.Id) : null;
        host._api.Asked.Clear();

        // The clock moves on with every look at it, as it does between the two steps.
        host._clock.Step = TimeSpan.FromSeconds(1);
        for (var time = 0; time < 2; time++)
        {
            await host.PasswordSignInAsync(Officer, Password);
            if (key is not null)
                Assert.True((await host.CodeAsync(Totp.Next(key))).Succeeded);
        }

        Assert.Single(host._api.Asked);
        var account = await host.FindAsync(user.Id);
        Assert.NotNull(account.PasswordChangedUtc);
        Assert.Equal(account.PasswordListCheckedUtc, account.PasswordChangedUtc);
    }

    [Theory]
    [InlineData(PasswordChangeReasons.Temporary)]
    [InlineData(PasswordChangeReasons.Recovery)]
    public async Task An_administrators_reason_stays_as_it_is(string reason)
    {
        var user = await CreateUserAsync(Officer, Listed, changed: Start.AddYears(-3));
        await WithAccountsAsync(db => db.Users.ExecuteUpdateAsync(set => set.SetProperty(u => u.PasswordChangeRequired, reason)));

        await PasswordSignInAsync(Officer, Listed);

        Assert.Equal(reason, PasswordChangeReasons.Of(Session()));
        Assert.Equal(reason, (await FindAsync(user.Id)).PasswordChangeRequired);
    }

    [Fact]
    public async Task A_password_both_listed_and_old_is_told_as_listed()
    {
        await CreateUserAsync(Officer, Listed, changed: Start.AddYears(-3));
        await PasswordSignInAsync(Officer, Listed);
        Assert.Equal(PasswordChangeReasons.Listed, PasswordChangeReasons.Of(Session()));
    }

    // ---- The API: no session ----

    [Fact]
    public async Task A_caller_that_issues_no_confined_session_gets_the_reason_instead_and_a_recovery_code_is_given_back()
    {
        var user = await CreateUserAsync(Officer, Listed);
        await EnrolAsync(user.Id);
        var recovery = await RecoveryCodesAsync(user.Id);
        _audit.Clear();

        using (AuditingSignInManager.IssuingNoConfinedSession())
        {
            Assert.True((await PasswordSignInAsync(Officer, Listed)).RequiresTwoFactor);
            var refused = Assert.IsType<AuditingSignInManager.NewPasswordFirst>(
                await WithRequestAsync(s => s.TwoFactorRecoveryCodeSignInAsync(recovery[0])));
            Assert.Equal((PasswordChangeReasons.Listed, false, true), (refused.Reason, refused.Succeeded, refused.IsNotAllowed));
        }

        Assert.Null(Session());
        Assert.Null(_auth.Principal(IdentityConstants.TwoFactorUserIdScheme));
        await WithAccountsAsync(async db => Assert.Empty(await db.UserSessions.ToListAsync()));
        Assert.Equal(PasswordChangeReasons.Listed, (await FindAsync(user.Id)).PasswordChangeRequired);
        // No session row, no refusal of the code: the caller writes the refusal's own row.
        Assert.Equal([AuthenticationActions.SecondFactorRequired, AccountActions.AccountChanged], _audit.Entries.Select(e => e.ActionType));

        // The same code then signs in where the password is set.
        await PasswordSignInAsync(Officer, Listed);
        Assert.True((await WithRequestAsync(s => s.TwoFactorRecoveryCodeSignInAsync(recovery[0]))).Succeeded);
        Assert.Equal(PasswordChangeReasons.Listed, PasswordChangeReasons.Of(Session()));
    }

    [Fact]
    public async Task A_sign_in_whose_agencys_longest_age_cannot_be_read_is_refused_and_its_recovery_code_is_given_back()
    {
        var user = await CreateUserAsync(Officer, Password);
        await EnrolAsync(user.Id);
        var recovery = await RecoveryCodesAsync(user.Id);
        Assert.True((await PasswordSignInAsync(Officer, Password)).RequiresTwoFactor);

        _ages.Fail = true;
        await Assert.ThrowsAsync<AuditUnavailableException>(() => WithRequestAsync(s => s.TwoFactorRecoveryCodeSignInAsync(recovery[0])));
        Assert.Null(Session());
        await WithAccountsAsync(async db => Assert.Empty(await db.UserSessions.ToListAsync()));

        _ages.Fail = false;
        await PasswordSignInAsync(Officer, Password);
        Assert.True((await WithRequestAsync(s => s.TwoFactorRecoveryCodeSignInAsync(recovery[0]))).Succeeded);
    }

    [Fact]
    public async Task A_check_of_a_password_that_is_no_sign_in_looks_nothing_up()
    {
        var user = await CreateUserAsync(Officer, Password, changed: null);

        Assert.True((await WithRequestAsync(async s =>
            await s.CheckPasswordSignInAsync((await s.UserManager.FindByIdAsync(user.Id))!, Password, lockoutOnFailure: true))).Succeeded);

        var account = await FindAsync(user.Id);
        Assert.Equal((null, null, null), (account.PasswordListVersion, account.PasswordListCheckedUtc, account.PasswordChangedUtc));
    }

    // ---- The demo (D16) ----

    [Theory]
    [InlineData(DemoEmail, false, true, true)]
    [InlineData("visitor@example.test", true, true, true)]
    [InlineData(DemoUserMatching.DemoAdministratorEmail, false, true, true)]
    [InlineData(Officer, false, true, false)]
    [InlineData(DemoEmail, false, false, false)]
    [InlineData("visitor@example.test", true, false, false)]
    [InlineData(DemoUserMatching.DemoAdministratorEmail, false, false, false)]
    public async Task The_demos_accounts_are_asked_for_nothing_while_the_demo_runs_and_as_any_other_with_it_off(
        string email, bool visitor, bool demo, bool exempt)
    {
        using var host = new PasswordRecheckTests(demo, rangeCheck: null);
        var user = await host.CreateUserAsync(email, Listed, changed: Start.AddYears(-3));
        if (visitor)
        {
            using var scope = host._provider.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            await users.AddClaimAsync((await users.FindByIdAsync(user.Id))!, new Claim(DemoUserMatching.DemoVisitorClaimType, "1"));
        }

        Assert.True((await host.PasswordSignInAsync(email, Listed)).Succeeded);

        Assert.Equal(exempt ? null : PasswordChangeReasons.Listed, (await host.FindAsync(user.Id)).PasswordChangeRequired);
        Assert.Equal(exempt ? null : PasswordChangeReasons.Listed, PasswordChangeReasons.Of(host.Session()));
    }

    // ---- Another request at the same moment ----

    [Fact]
    public async Task A_save_another_request_got_ahead_of_is_made_again()
    {
        var user = await CreateUserAsync(Officer, Password, changed: Start);
        using var scope = CreateRequestScope(null);
        var read = (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(user.Id))!;
        await UpdateAsync(user.Id, account => account.LastName = "Changed");

        Assert.Equal(PasswordChangeReasons.Listed, await scope.ServiceProvider.GetRequiredService<PasswordRecheck>().RequireAsync(read, listed: true));

        var account = await FindAsync(user.Id);
        Assert.Equal((PasswordChangeReasons.Listed, "Changed"), (account.PasswordChangeRequired, account.LastName));
    }

    /// <summary>The sign-in waits for its turn at the account, and the account is another when it comes.</summary>
    [Fact]
    public async Task A_password_changed_while_a_code_waits_its_turn_ends_the_sign_in()
    {
        var user = await CreateUserAsync(Officer, Password, changed: Start);
        var key = await EnrolAsync(user.Id);
        Assert.True((await PasswordSignInAsync(Officer, Password)).RequiresTwoFactor);

        Task<SignInResult> code;
        using (await _provider.GetRequiredService<AccountCheckGate>().EnterAsync(user.Id, CancellationToken.None))
        {
            code = CodeAsync(Totp.Next(key));
            Assert.False(code.IsCompleted);
            await PutPasswordAsync(user.Id, NewPassword, newStamp: true);
        }

        Assert.Same(SignInResult.Failed, await code);
        Assert.Null(Session());
        Assert.Equal((AuthenticationActions.SecondFactorFailed, Guid.Parse(user.Id), FirstStepOutdated),
            (_audit.Entries[^1].ActionType, _audit.Entries[^1].UserId, _audit.Entries[^1].Message));
    }

    /// <summary>The last moment: the credentials were right, and the account's longest password age is being read.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_password_changed_after_the_credentials_were_checked_ends_the_sign_in_with_a_row_and_a_recovery_code_kept(bool enrolled)
    {
        var user = await CreateUserAsync(Officer, Password, changed: Start.AddYears(-3));
        IReadOnlyList<string> recovery = [];
        if (enrolled)
        {
            await EnrolAsync(user.Id);
            recovery = await RecoveryCodesAsync(user.Id);
            Assert.True((await PasswordSignInAsync(Officer, Password)).RequiresTwoFactor);
        }

        _ages.Meanwhile = () => PutPasswordAsync(user.Id, NewPassword, newStamp: true);
        var refused = enrolled
            ? await WithRequestAsync(s => s.TwoFactorRecoveryCodeSignInAsync(recovery[0]))
            : await PasswordSignInAsync(Officer, Password);

        Assert.Equal((false, false, false), (refused.Succeeded, refused.IsNotAllowed, refused.IsLockedOut));
        Assert.Null(Session());
        await WithAccountsAsync(async db => Assert.Empty(await db.UserSessions.ToListAsync()));
        Assert.Null((await FindAsync(user.Id)).PasswordChangeRequired);
        Assert.Equal((enrolled ? AuthenticationActions.SecondFactorFailed : AuthenticationActions.SignInFailed, Guid.Parse(user.Id), FirstStepOutdated),
            (_audit.Entries[^1].ActionType, _audit.Entries[^1].UserId, _audit.Entries[^1].Message));

        // With the password the account has now, and the same code.
        Assert.Equal(enrolled, (await PasswordSignInAsync(Officer, NewPassword)).RequiresTwoFactor);
        if (enrolled)
            Assert.True((await WithRequestAsync(s => s.TwoFactorRecoveryCodeSignInAsync(recovery[0]))).Succeeded);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_recovery_code_is_not_given_back_over_codes_made_meanwhile(bool enrolledAgain)
    {
        var user = await CreateUserAsync(Officer, Password, changed: Start.AddYears(-3));
        await EnrolAsync(user.Id);
        var old = await RecoveryCodesAsync(user.Id);
        IReadOnlyList<string> made = [];
        Assert.True((await PasswordSignInAsync(Officer, Password)).RequiresTwoFactor);

        _ages.Meanwhile = async () =>
        {
            if (enrolledAgain)
                await EnrolAsync(user.Id);
            made = await RecoveryCodesAsync(user.Id);
        };
        using (AuditingSignInManager.IssuingNoConfinedSession())
            Assert.False((await WithRequestAsync(s => s.TwoFactorRecoveryCodeSignInAsync(old[0]))).Succeeded);

        Assert.Equal(3, made.Count);
        await WithAccountsAsync(async db => Assert.Equal(made.Order(),
            (await db.UserTokens.SingleAsync(t => t.UserId == user.Id && t.Name == "RecoveryCodes")).Value!.Split(';').Order()));
    }

    [Fact]
    public async Task A_look_at_a_password_the_account_no_longer_has_is_not_recorded()
    {
        using var host = new PasswordRecheckTests(demo: false, SignInSecurityOptions.PwnedPasswordsRangeCheckName);
        host._api.Body = $"{new string('A', 35)}:7";
        var user = await host.CreateUserAsync(Officer, Password);
        host._api.Asked.Clear();
        host._api.Meanwhile = () => host.PutPasswordAsync(user.Id, NewPassword, newStamp: true);

        await host.PasswordSignInAsync(Officer, Password);

        Assert.Single(host._api.Asked);
        var account = await host.FindAsync(user.Id);
        Assert.Equal((null, null), (account.PasswordListCheckedUtc, account.PasswordListVersion));
    }

    /// <summary>A cookie the version before this issued, for a sign-in under way at a deploy.</summary>
    [Fact]
    public async Task A_second_step_begun_before_the_server_was_updated_starts_again_and_its_row_says_so()
    {
        var user = await CreateUserAsync(Officer, Password);
        var key = await EnrolAsync(user.Id);
        Assert.True((await PasswordSignInAsync(Officer, Password)).RequiresTwoFactor);
        var identity = (ClaimsIdentity)_auth.Principal(IdentityConstants.TwoFactorUserIdScheme)!.Identity!;
        identity.RemoveClaim(identity.FindFirst(PasswordRecheck.CarriedClaimType));

        Assert.Same(SignInResult.Failed, await CodeAsync(Totp.Next(key)));

        Assert.Equal((Guid.Parse(user.Id), "Sign-in refused: the password step was done before the server was updated, and has to be done again."),
            (_audit.Entries[^1].UserId, _audit.Entries[^1].Message));
    }

    [Fact]
    public async Task A_sign_in_whose_password_was_changed_meanwhile_gets_no_session()
    {
        var user = await CreateUserAsync(Officer, Password, changed: Start);
        using var scope = CreateRequestScope(null);
        var read = (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(user.Id))!;
        await PutPasswordAsync(user.Id, NewPassword, newStamp: true);

        // The new stamp would keep a session begun with the old password alive.
        await Assert.ThrowsAsync<PasswordRecheck.AccountChangedException>(() =>
            scope.ServiceProvider.GetRequiredService<PasswordRecheck>().RequireAsync(read, listed: true));

        Assert.Null((await FindAsync(user.Id)).PasswordChangeRequired);
    }

    // ---------------------------------------------------------------------------------------------

    /// <summary>An account with <paramref name="password"/>, listed or not, set <paramref name="changed"/> (the start by default).</summary>
    private Task<ApplicationUser> CreateUserAsync(string email, string password) => CreateUserAsync(email, password, Start);

    private async Task<ApplicationUser> CreateUserAsync(string email, string password, DateTimeOffset? changed)
    {
        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            FirstName = "Test",
            LastName = "User",
            IsActive = true,
            JurisdictionId = Guid.NewGuid(),
            AgencyId = Guid.NewGuid(),
            PasswordChangedUtc = changed?.UtcDateTime,
        };
        using (var scope = _provider.CreateScope())
            Assert.True((await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().CreateAsync(user, Password)).Succeeded);
        if (password != Password)
            await PutPasswordAsync(user.Id, password);
        return user;
    }

    /// <summary>Gives the account a password without asking the rules, as one set before the list held it.</summary>
    private Task PutPasswordAsync(string userId, string password, bool newStamp = false) => UpdateAsync(userId, account =>
    {
        account.PasswordHash = new PasswordHasher<ApplicationUser>().HashPassword(account, password);
        if (newStamp)
            account.SecurityStamp = Guid.NewGuid().ToString("N").ToUpperInvariant();
    });

    private async Task UpdateAsync(string userId, Action<ApplicationUser> change)
    {
        using var scope = _provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var account = (await users.FindByIdAsync(userId))!;
        change(account);
        Assert.True((await users.UpdateAsync(account)).Succeeded);
    }

    private async Task<string> EnrolAsync(string userId)
    {
        using var scope = _provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var account = (await users.FindByIdAsync(userId))!;
        await users.ResetAuthenticatorKeyAsync(account);
        Assert.True((await users.SetTwoFactorEnabledAsync(account, true)).Succeeded);
        return (await users.GetAuthenticatorKeyAsync(account))!;
    }

    private async Task<IReadOnlyList<string>> RecoveryCodesAsync(string userId)
    {
        using var scope = _provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return (await users.GenerateNewTwoFactorRecoveryCodesAsync((await users.FindByIdAsync(userId))!, 3))!.ToList();
    }

    private async Task<ApplicationUser> FindAsync(string userId)
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Users.AsNoTracking().SingleAsync(u => u.Id == userId);
    }

    private async Task WithAccountsAsync(Func<AuthDbContext, Task> act)
    {
        using var scope = _provider.CreateScope();
        await act(scope.ServiceProvider.GetRequiredService<AuthDbContext>());
    }

    private Task<SignInResult> PasswordSignInAsync(string email, string password) =>
        WithRequestAsync(s => s.PasswordSignInAsync(email, password, isPersistent: false, lockoutOnFailure: true));

    private Task<SignInResult> CodeAsync(string code) =>
        WithRequestAsync(s => s.TwoFactorAuthenticatorSignInAsync(code, isPersistent: false, rememberClient: false));

    /// <summary>One request of a signed-out browser: a scope of its own, as each step of a sign-in has.</summary>
    private async Task<T> WithRequestAsync<T>(Func<SignInManager<ApplicationUser>, Task<T>> act)
    {
        using var scope = CreateRequestScope(null);
        return await act(scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>());
    }

    private IServiceScope CreateRequestScope(ClaimsPrincipal? user)
    {
        var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext =
            new DefaultHttpContext { RequestServices = scope.ServiceProvider, User = user ?? new ClaimsPrincipal(new ClaimsIdentity()) };
        return scope;
    }

    private ClaimsPrincipal? Session() => _auth.Principal(IdentityConstants.ApplicationScheme);

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    /// <summary>Each agency's longest age, the default for one not named.</summary>
    private sealed class Ages : IAccountRules
    {
        public Dictionary<Guid, int> Days { get; } = [];

        /// <summary>The records database, where the agencies' settings are, does not answer.</summary>
        public bool Fail { get; set; }

        public Task<int> PasswordMinimumLengthAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(ConfigurationKeys.DefaultPasswordMinimumLength);

        /// <summary>What another request does while the setting is read, once.</summary>
        public Func<Task>? Meanwhile { get; set; }

        public async Task<int> PasswordMaxAgeDaysAsync(Guid agencyId, CancellationToken cancellationToken = default)
        {
            if (Fail)
                throw new InvalidOperationException("The records database does not answer.");
            if (Meanwhile is { } other)
            {
                Meanwhile = null;
                await other();
            }
            return Days.GetValueOrDefault(agencyId, ConfigurationKeys.DefaultPasswordMaxAgeDays);
        }
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        /// <summary>How far it goes on at each look at it.</summary>
        public TimeSpan Step { get; set; }

        public override DateTimeOffset GetUtcNow() => Now += Step;
    }

    /// <summary>The range API: <see cref="Body"/> as its answer, or unreachable without one.</summary>
    private sealed class RangeApi : HttpMessageHandler
    {
        public string? Body { get; set; }

        public List<Uri> Asked { get; } = [];

        /// <summary>What another request does while the API is asked, once.</summary>
        public Func<Task>? Meanwhile { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request.RequestUri!);
            if (Meanwhile is { } other)
            {
                Meanwhile = null;
                await other();
            }
            return Body is null
                ? throw new HttpRequestException("No such host is known.")
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Body) };
        }
    }

    /// <summary>
    /// The browser's cookies, issued as the cookie handler issues them (<see cref="CookieTickets"/>); a ticket's length is that of
    /// the text it is written as.
    /// </summary>
    private sealed class BrowserCookies : IAuthenticationService
    {
        private readonly Dictionary<string, AuthenticationTicket> _tickets = [];

        public ClaimsPrincipal? Principal(string scheme) => _tickets.GetValueOrDefault(scheme)?.Principal;

        public int CookieLength(string scheme) => TicketSerializer.Default.Serialize(_tickets[scheme]).Length;

        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme)
            => Task.FromResult(scheme is not null && _tickets.TryGetValue(scheme, out var ticket)
                ? AuthenticateResult.Success(ticket)
                : AuthenticateResult.NoResult());

        public async Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) =>
            _tickets[scheme!] = await CookieTickets.IssueAsync(context, scheme!, principal, properties);

        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
        {
            _tickets.Remove(scheme!);
            return Task.CompletedTask;
        }

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;

        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
    }
}
