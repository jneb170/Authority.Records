using System.Security.Claims;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions.Audit;
using Shared.Infrastructure;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// Roadmap 1.5 PR 5a (D12; CJIS IA-2(8), IA-5(1)(d), AC-7): an authenticator code is accepted once, for the current step and one
/// either side, and a wrong recovery code counts toward the lockout, through the production Identity wiring over in-memory
/// SQLite. The authenticator's clock is the test's, so each step is exact. Requests truly at once are
/// <c>PostgresSecondFactorTests</c>'.
/// </summary>
public sealed class SecondFactorHardeningTests : IDisposable
{
    private const string Password = "Amber-Harbor-Lantern-7";
    private const string Email = "officer@example.com";
    private const string RightButUsed = "Sign-in refused: the authenticator code, or a later one, had already been used.";

    /// <summary>The start of a step, so a second more or less stays in it or leaves it.</summary>
    private static readonly DateTimeOffset Start = new(2026, 12, 26, 15, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Step = TimeSpan.FromSeconds(30);

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly ServiceProvider _provider;
    private readonly RecordingAuthenticationService _auth = new();
    private readonly CapturingAuditWriter _audit = new();
    private readonly PhoneClock _clock = new() { Now = Start };
    private readonly AroundASave _save = new();

    public SecondFactorHardeningTests()
    {
        _connection.Open();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddDbContext<AuthDbContext>(o => o.UseSqlite(_connection).AddInterceptors(_save));
        services.AddKeyedSingleton<TimeProvider>(RecordsAuthenticatorTokenProvider.ClockKey, _clock);
        services.AddRecordsIdentity();
        services.AddSingleton<IAuditWriter>(_audit);
        services.Replace(ServiceDescriptor.Singleton<IAuthenticationService>(_auth));
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task A_code_signs_in_once()
    {
        var key = await EnrolledAsync();
        var code = Totp.Code(key, _clock.Now);

        Assert.True((await SignInAsync(code)).Succeeded);
        _auth.Clear();
        _audit.Clear();

        // Somebody who saw it typed, with the password too, twenty seconds later.
        _clock.Now += TimeSpan.FromSeconds(20);
        Assert.False((await SignInAsync(code)).Succeeded);
        Assert.Null(_auth.Principal(IdentityConstants.ApplicationScheme));

        var refusal = _audit.Entries[^1];
        Assert.Equal((AuthenticationActions.SecondFactorFailed, RightButUsed), (refusal.ActionType, refusal.Message));
        Assert.Equal(1, (await StoredAsync()).AccessFailedCount);

        // The next one signs in, and the count starts again.
        _clock.Now = Start + Step;
        Assert.True((await SignInAsync(Totp.Code(key, _clock.Now))).Succeeded);
        Assert.Equal(0, (await StoredAsync()).AccessFailedCount);
    }

    [Fact]
    public async Task Of_two_requests_that_read_the_account_before_either_used_the_code_one_is_accepted()
    {
        var key = await EnrolledAsync();
        var code = Totp.Code(key, _clock.Now);
        using var one = _provider.CreateScope();
        using var other = _provider.CreateScope();
        var (oneUsers, oneUser) = await LoadAsync(one);
        var (otherUsers, otherUser) = await LoadAsync(other);

        Assert.True(await VerifyAsync(oneUsers, oneUser, code));
        Assert.False(await VerifyAsync(otherUsers, otherUser, code));
    }

    [Fact]
    public async Task An_account_saved_as_it_was_before_the_code_was_used_does_not_bring_the_code_back()
    {
        var key = await EnrolledAsync();
        var code = Totp.Code(key, _clock.Now);
        using var early = _provider.CreateScope();
        var (earlyUsers, earlyUser) = await LoadAsync(early);
        Assert.Null(earlyUser.LastAuthenticatorStep);

        using (var scope = _provider.CreateScope())
        {
            var (users, user) = await LoadAsync(scope);
            Assert.True(await VerifyAsync(users, user, code));
        }

        // Identity saves every column as it read it (an administrator renames the officer, a wrong password is counted).
        earlyUser.LastName = "Renamed";
        Assert.True((await earlyUsers.UpdateAsync(earlyUser)).Succeeded);

        Assert.Equal("Renamed", (await StoredAsync()).LastName);
        Assert.Equal(StepAt(Start), (await StoredAsync()).LastAuthenticatorStep);
        Assert.False((await SignInAsync(code)).Succeeded);
    }

    [Theory]
    [InlineData(-2, false)]
    [InlineData(-1, true)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public async Task A_code_is_accepted_for_the_current_step_and_one_either_side(int steps, bool accepted)
    {
        var key = await EnrolledAsync();

        Assert.Equal(accepted, (await SignInAsync(Totp.Code(key, Start + steps * Step))).Succeeded);
        Assert.Equal(accepted ? StepAt(Start) + steps : null, (await StoredAsync()).LastAuthenticatorStep);
    }

    [Fact]
    public async Task An_older_code_is_refused_once_a_newer_one_was_used()
    {
        var key = await EnrolledAsync();
        Assert.True((await SignInAsync(Totp.Code(key, Start))).Succeeded);

        // Inside the window, and never used itself.
        Assert.False((await SignInAsync(Totp.Code(key, Start - Step))).Succeeded);
        Assert.Equal(RightButUsed, _audit.Entries[^1].Message);
        Assert.Equal(StepAt(Start), (await StoredAsync()).LastAuthenticatorStep);
        Assert.True((await SignInAsync(Totp.Code(key, Start + Step))).Succeeded);
    }

    [Fact]
    public async Task A_wrong_code_uses_no_step_and_its_row_says_it_was_wrong()
    {
        var key = await EnrolledAsync();

        Assert.False((await SignInAsync(WrongCode(key))).Succeeded);

        Assert.Equal("Sign-in refused: the authenticator code was wrong.", _audit.Entries[^1].Message);
        Assert.Null((await StoredAsync()).LastAuthenticatorStep);
        Assert.True((await SignInAsync(Totp.Code(key, Start))).Succeeded);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{0} ")]
    [InlineData("+{0}")]
    [InlineData("0{0}")]
    [InlineData("{0}0")]
    public async Task Only_the_six_digits_are_a_code(string format)
    {
        var key = await EnrolledAsync();
        using var scope = _provider.CreateScope();
        var (users, user) = await LoadAsync(scope);

        Assert.False(await VerifyAsync(users, user, string.Format(format, Totp.Code(key, Start))));
        Assert.Null((await StoredAsync()).LastAuthenticatorStep);
    }

    [Fact]
    public async Task The_code_an_authenticator_was_enrolled_with_does_not_sign_in()
    {
        var key = await EnrolledAsync();
        var code = Totp.Code(key, Start);
        using (var scope = _provider.CreateScope())
        {
            // What Pages/Account/Mfa does with the code typed there.
            var (users, user) = await LoadAsync(scope);
            Assert.True(await VerifyAsync(users, user, code));
        }

        Assert.False((await SignInAsync(code)).Succeeded);
    }

    [Fact]
    public async Task A_new_authenticators_first_code_works_at_once_and_only_once()
    {
        var key = await EnrolledAsync();
        Assert.True((await SignInAsync(Totp.Code(key, Start))).Succeeded);

        // The user sets up a different app within the same half minute.
        var renewed = await EnrolAsync();
        Assert.Null((await StoredAsync()).LastAuthenticatorStep);
        Assert.False((await SignInAsync(Totp.Code(key, Start + Step))).Succeeded);
        Assert.True((await SignInAsync(Totp.Code(renewed, Start))).Succeeded);
        Assert.False((await SignInAsync(Totp.Code(renewed, Start))).Succeeded);
    }

    [Fact]
    public async Task A_code_used_while_the_key_was_replaced_stays_used()
    {
        await EnrolledAsync();
        using var scope = _provider.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var user = await accounts.Users.AsNoTracking().SingleAsync();
        var (before, meanwhile) = (StepAt(Start), StepAt(Start) + 1);
        await SetStepAsync(meanwhile);

        await RecordsAuthenticatorTokenProvider.ForgetStepAsync(accounts, user.Id, before);

        Assert.Equal(meanwhile, (await StoredAsync()).LastAuthenticatorStep);
    }

    [Fact]
    public async Task A_used_code_checked_while_the_key_is_replaced_is_refused()
    {
        var key = await EnrolledAsync();
        var code = Totp.Code(key, Start);
        Assert.True((await SignInAsync(code)).Succeeded);
        _auth.Clear();
        await PasswordStepAsync();

        // The key is replaced, and its last step forgotten, once this request has read the old key and before it stores the step.
        _clock.Meanwhile = () => EnrolAsync();
        Assert.False((await CodeStepAsync(code)).Succeeded);

        Assert.Null(_clock.Meanwhile);
        Assert.Null(_auth.Principal(IdentityConstants.ApplicationScheme));
        Assert.Null((await StoredAsync()).LastAuthenticatorStep);
        Assert.Equal("Sign-in refused: the code was right, but the account changed while it was checked.", _audit.Entries[^1].Message);
    }

    [Fact]
    public async Task A_reset_that_fails_leaves_the_used_code_used()
    {
        var key = await EnrolledAsync();
        using var early = _provider.CreateScope();
        var (earlyUsers, earlyUser) = await LoadAsync(early);
        Assert.True((await SignInAsync(Totp.Code(key, Start))).Succeeded);
        await RecoveryCodeAsync();

        // The account was saved since it was read, so Identity refuses the reset.
        Assert.False((await earlyUsers.ResetAuthenticatorKeyAsync(earlyUser)).Succeeded);

        Assert.Equal(StepAt(Start), (await StoredAsync()).LastAuthenticatorStep);
        Assert.False((await SignInAsync(Totp.Code(key, Start))).Succeeded);
    }

    [Fact]
    public async Task A_step_ahead_of_the_servers_clock_refuses_codes_until_a_new_authenticator()
    {
        // The server's clock ran an hour ahead, then was put right.
        var key = await EnrolledAsync();
        _clock.Now = Start.AddHours(1);
        Assert.True((await SignInAsync(Totp.Code(key, _clock.Now))).Succeeded);
        _clock.Now = Start;

        Assert.False((await SignInAsync(Totp.Code(key, Start))).Succeeded);

        // An administrator's reset, and the enrolment after it.
        Assert.True((await SignInAsync(Totp.Code(await EnrolAsync(), Start))).Succeeded);
    }

    [Fact]
    public async Task A_key_that_cannot_be_read_refuses_every_code()
    {
        var key = await EnrolledAsync();
        using (var scope = _provider.CreateScope())
        {
            var (users, user) = await LoadAsync(scope);
            Assert.True((await users.SetAuthenticationTokenAsync(user, "[AspNetUserStore]", "AuthenticatorKey", "not base32!")).Succeeded);
        }

        Assert.False((await SignInAsync(Totp.Code(key, Start))).Succeeded);
        Assert.True((await StoredAsync()).TwoFactorEnabled);
    }

    [Fact]
    public async Task Five_wrong_recovery_codes_lock_the_account_and_then_the_right_one_is_refused_and_kept()
    {
        var key = await EnrolledAsync();
        var code = await RecoveryCodeAsync();
        await PasswordStepAsync();

        for (var i = 0; i < 4; i++)
            Assert.False((await RecoverAsync("WRONG-CODE0")).IsLockedOut);
        Assert.Equal(4, (await StoredAsync()).AccessFailedCount);
        Assert.Equal("Sign-in refused: the recovery code was wrong.", _audit.Entries[^1].Message);
        Assert.True((await RecoverAsync("WRONG-CODE0")).IsLockedOut);
        Assert.Equal("Sign-in refused: the recovery code was wrong, and the account is now locked out.", _audit.Entries[^1].Message);

        // The browser still holds the password step: neither factor gets past the lock, and neither is used up by trying.
        Assert.True((await RecoverAsync(code)).IsLockedOut);
        Assert.Equal("Sign-in refused: the account is locked out.", _audit.Entries[^1].Message);
        Assert.True((await CodeStepAsync(Totp.Code(key, Start))).IsLockedOut);
        Assert.Null(_auth.Principal(IdentityConstants.ApplicationScheme));

        await UnlockAsync();
        await PasswordStepAsync();
        Assert.True((await RecoverAsync(code)).Succeeded);
    }

    [Fact]
    public async Task Wrong_codes_of_both_kinds_count_together_and_a_sign_in_starts_the_count_again()
    {
        var key = await EnrolledAsync();
        var code = await RecoveryCodeAsync();
        await PasswordStepAsync();

        await CodeStepAsync(WrongCode(key));
        await CodeStepAsync(WrongCode(key));
        await RecoverAsync("WRONG-CODE0");
        await RecoverAsync("WRONG-CODE0");
        Assert.Equal(4, (await StoredAsync()).AccessFailedCount);

        Assert.True((await RecoverAsync(code)).Succeeded);
        Assert.Equal(0, (await StoredAsync()).AccessFailedCount);
    }

    [Fact]
    public async Task An_account_deactivated_after_its_password_does_not_get_in_with_a_recovery_code()
    {
        await EnrolledAsync();
        var code = await RecoveryCodeAsync();
        await PasswordStepAsync();
        await SetActiveAsync(false);

        var refused = await RecoverAsync(code);

        Assert.True(refused.IsNotAllowed);
        Assert.Null(_auth.Principal(IdentityConstants.ApplicationScheme));
        Assert.Equal(0, (await StoredAsync()).AccessFailedCount);

        await SetActiveAsync(true);
        await PasswordStepAsync();
        Assert.True((await RecoverAsync(code)).Succeeded);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task A_right_recovery_code_refused_because_the_account_changed_is_not_recorded_as_wrong(bool onceUsed, int left)
    {
        await EnrolledAsync();
        var code = await RecoveryCodeAsync();
        await PasswordStepAsync();
        await RecoverAsync("WRONG-CODE0");

        // Another save (somebody's wrong password for the account) lands just before the save that uses the code up, or between
        // it and the one that starts the count of tries again. Identity refuses the save that comes second.
        async Task Other()
        {
            using var scope = _provider.CreateScope();
            await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Users
                .ExecuteUpdateAsync(set => set.SetProperty(u => u.ConcurrencyStamp, "saved meanwhile"));
        }
        if (onceUsed)
            _save.After = Other;
        else
            _save.Before = Other;
        Assert.False((await RecoverAsync(code)).Succeeded);

        Assert.Null(_save.Before);
        Assert.Null(_save.After);
        Assert.Null(_auth.Principal(IdentityConstants.ApplicationScheme));
        Assert.Equal("Sign-in refused: the code was right, but the account changed while it was checked.", _audit.Entries[^1].Message);
        using var scope = _provider.CreateScope();
        var (users, user) = await LoadAsync(scope);
        Assert.Equal(left, await users.CountRecoveryCodesAsync(user));
    }

    // ---------------------------------------------------------------------------------------------

    private static long StepAt(DateTimeOffset time) => time.ToUnixTimeSeconds() / 30;

    /// <summary>Six digits the authenticator shows in none of the steps accepted at the start.</summary>
    private static string WrongCode(string key)
    {
        var right = new[] { Start - Step, Start, Start + Step }.Select(at => Totp.Code(key, at)).ToHashSet();
        return new[] { "000000", "111111", "222222", "333333" }.First(code => !right.Contains(code));
    }

    /// <summary>An officer with an authenticator none of whose codes was used; its key.</summary>
    private async Task<string> EnrolledAsync()
    {
        using (var scope = _provider.CreateScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().CreateAsync(new ApplicationUser
            {
                UserName = Email,
                Email = Email,
                EmailConfirmed = true,
                FirstName = "Test",
                LastName = "Officer",
                JurisdictionId = Guid.NewGuid(),
                AgencyId = Guid.NewGuid(),
            }, Password);
            Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Description)));
        }
        return await EnrolAsync();
    }

    private async Task<string> EnrolAsync()
    {
        using var scope = _provider.CreateScope();
        var (users, user) = await LoadAsync(scope);
        Assert.True((await users.ResetAuthenticatorKeyAsync(user)).Succeeded);
        Assert.True((await users.SetTwoFactorEnabledAsync(user, true)).Succeeded);
        return (await users.GetAuthenticatorKeyAsync(user))!;
    }

    private async Task<string> RecoveryCodeAsync()
    {
        using var scope = _provider.CreateScope();
        var (users, user) = await LoadAsync(scope);
        return (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 1))!.Single();
    }

    private async Task UnlockAsync()
    {
        using var scope = _provider.CreateScope();
        var (users, user) = await LoadAsync(scope);
        Assert.True((await users.SetLockoutEndDateAsync(user, null)).Succeeded);
    }

    private async Task SetActiveAsync(bool active)
    {
        using var scope = _provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Users.ExecuteUpdateAsync(set => set.SetProperty(u => u.IsActive, active));
    }

    private async Task SetStepAsync(long step)
    {
        using var scope = _provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Users
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.LastAuthenticatorStep, (long?)step));
    }

    private async Task<ApplicationUser> StoredAsync()
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Users.AsNoTracking().SingleAsync();
    }

    private static async Task<(UserManager<ApplicationUser> Users, ApplicationUser User)> LoadAsync(IServiceScope scope)
    {
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return (users, (await users.FindByEmailAsync(Email))!);
    }

    private static Task<bool> VerifyAsync(UserManager<ApplicationUser> users, ApplicationUser user, string code) =>
        users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, code);

    /// <summary>Both steps, as somebody with the password and <paramref name="code"/>.</summary>
    private async Task<SignInResult> SignInAsync(string code)
    {
        await PasswordStepAsync();
        return await CodeStepAsync(code);
    }

    private async Task PasswordStepAsync()
    {
        using var scope = CreateRequestScope();
        Assert.True((await SignInManager(scope).PasswordSignInAsync(Email, Password, isPersistent: false, lockoutOnFailure: true)).RequiresTwoFactor);
    }

    private async Task<SignInResult> CodeStepAsync(string code)
    {
        using var scope = CreateRequestScope();
        return await SignInManager(scope).TwoFactorAuthenticatorSignInAsync(code, isPersistent: false, rememberClient: false);
    }

    private async Task<SignInResult> RecoverAsync(string code)
    {
        using var scope = CreateRequestScope();
        return await SignInManager(scope).TwoFactorRecoveryCodeSignInAsync(code);
    }

    private static SignInManager<ApplicationUser> SignInManager(IServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();

    private IServiceScope CreateRequestScope()
    {
        var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext =
            new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        return scope;
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    private sealed class PhoneClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        /// <summary>What another request does, once, at the moment a code is checked: its key was read, its step is not stored.</summary>
        public Func<Task>? Meanwhile { get; set; }

        public override DateTimeOffset GetUtcNow()
        {
            if (Meanwhile is { } other)
            {
                Meanwhile = null;
                Task.Run(other).GetAwaiter().GetResult();
            }
            return Now;
        }
    }

    /// <summary>What another request does, once, right before or right after the next save.</summary>
    private sealed class AroundASave : SaveChangesInterceptor
    {
        public Func<Task>? Before { get; set; }

        public Func<Task>? After { get; set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var other = Before;
            Before = null;
            if (other is not null)
                await other();
            return result;
        }

        public override async ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            var other = After;
            After = null;
            if (other is not null)
                await other();
            return result;
        }
    }

    /// <summary>Keeps the last ticket signed in per scheme, standing in for the browser's cookies.</summary>
    private sealed class RecordingAuthenticationService : IAuthenticationService
    {
        private readonly Dictionary<string, AuthenticationTicket> _tickets = [];

        public ClaimsPrincipal? Principal(string scheme) => _tickets.GetValueOrDefault(scheme)?.Principal;

        public void Clear() => _tickets.Clear();

        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme)
            => Task.FromResult(scheme is not null && _tickets.TryGetValue(scheme, out var ticket)
                ? AuthenticateResult.Success(ticket)
                : AuthenticateResult.NoResult());

        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties)
        {
            _tickets[scheme!] = new AuthenticationTicket(principal, properties, scheme!);
            return Task.CompletedTask;
        }

        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
        {
            _tickets.Remove(scheme!);
            return Task.CompletedTask;
        }

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;

        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
    }
}
