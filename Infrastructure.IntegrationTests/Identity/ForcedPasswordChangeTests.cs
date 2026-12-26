using System.Security.Claims;
using System.Text.RegularExpressions;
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
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Common;
using Shared.Infrastructure;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// Roadmap 1.5 PR 6b-1 (D14, D15; CJIS IA-5 e, IA-5(1)(a)(2), IA-11, AC-7) through the production Identity wiring: a
/// temporary password works for 7 days and is refused, once right, after them; the session it opens carries its reason; a new
/// password set with the current one clears the reason in the save that sets it, keeps the session's <c>sid</c> as its
/// latest authentication and ends the account's other sessions with one row each; a wrong current password counts toward
/// the lockout, and the fifth ends the session; a demo account is refused; and the account rows say all of it.
/// </summary>
public sealed class ForcedPasswordChangeTests : IDisposable
{
    private const string Password = "Amber-Harbor-Lantern-7";
    private const string NewPassword = "Quiet-Meadow-Copper-9";
    private const string DemoEmail = "demo@example.test";
    private static readonly DateTimeOffset Start = new(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly RecordingAuthentication _auth = new();
    private readonly CapturingAuditWriter _audit = new();
    private readonly Clock _clock = new(Start);

    public ForcedPasswordChangeTests()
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
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [DemoUserMatching.LoginEmailConfigKey] = DemoEmail })
            .Build());
        services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        services.AddAuditIdentifierTokens();
        services.AddSingleton<IAuditWriter>(_audit);
        services.Replace(ServiceDescriptor.Singleton<IAuthenticationService>(_auth));
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task A_generated_temporary_password_meets_the_rules_and_the_agencys_minimum()
    {
        using var scope = _provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = NewUser("anna.lee@example.test");

        var password = await TemporaryPasswords.GenerateAsync(users, scope.ServiceProvider.GetRequiredService<IAccountRules>(), user);
        var longest = await TemporaryPasswords.GenerateAsync(users, new FixedMinimum(ConfigurationKeys.MaxPasswordMinimumLength), user);

        // Groups of four from an alphabet without the characters read as one another (i, l, o, 0, 1).
        Assert.Matches(new Regex("^[a-hjkmnp-z2-9]{4}(-[a-hjkmnp-z2-9]{4}){4,}$"), password);
        Assert.True(password.Length >= ConfigurationKeys.DefaultPasswordMinimumLength);
        Assert.True(longest.Length >= ConfigurationKeys.MaxPasswordMinimumLength);
        foreach (var candidate in new[] { password, longest })
        {
            foreach (var validator in users.PasswordValidators)
                Assert.True((await validator.ValidateAsync(users, user, candidate)).Succeeded);
        }
    }

    [Fact]
    public async Task A_temporary_password_opens_a_session_that_carries_its_reason_until_its_seventh_day()
    {
        await CreateUserAsync("officer@example.test", temporary: true);
        _clock.Now = Start + TemporaryPasswords.Lifetime - TimeSpan.FromSeconds(1);

        Assert.True((await PasswordSignInAsync("officer@example.test", Password)).Succeeded);

        Assert.Equal(PasswordChangeReasons.Temporary, PasswordChangeReasons.Of(Cookie()));
        Assert.Equal(AuthenticationActions.SignIn, Assert.Single(_audit.Entries, e => e.Category == AuditCategories.Authentication).ActionType);
    }

    [Fact]
    public async Task An_expired_temporary_password_is_refused_once_it_is_right_and_a_wrong_one_counts_as_before()
    {
        var user = await CreateUserAsync("officer@example.test", temporary: true);
        _clock.Now = Start + TemporaryPasswords.Lifetime;

        var right = await PasswordSignInAsync("officer@example.test", Password);

        Assert.Same(AuditingSignInManager.TemporaryPasswordExpired, right);
        Assert.True(right.IsNotAllowed);
        Assert.Null(Cookie());
        Assert.Empty(await RowsAsync());
        var refused = Assert.Single(_audit.Entries, e => e.Category == AuditCategories.Authentication);
        Assert.Equal((AuthenticationActions.NotAllowed, AuditOutcomes.Denied), (refused.ActionType, refused.Outcome));
        Assert.Contains("temporary password has expired", refused.Message);

        var wrong = await PasswordSignInAsync("officer@example.test", "Wrong-Harbor-Lantern-7");

        Assert.False(wrong.Succeeded);
        Assert.False(wrong.IsNotAllowed);
        Assert.Equal(1, (await FindAsync(user.Id)).AccessFailedCount);
    }

    [Fact]
    public async Task An_expired_temporary_password_does_not_re_authenticate_the_session_it_opened_and_the_session_ends()
    {
        await CreateUserAsync("officer@example.test", temporary: true);
        _clock.Now = Start + TemporaryPasswords.Lifetime - TimeSpan.FromMinutes(10);
        await PasswordSignInAsync("officer@example.test", Password);
        var session = Cookie()!;
        var sid = SessionOf(session)!;
        _clock.Now = Start + TemporaryPasswords.Lifetime + TimeSpan.FromMinutes(5);
        _audit.Clear();

        ReauthenticationOutcome outcome;
        using (var scope = CreateRequestScope(session))
            outcome = await scope.ServiceProvider.GetRequiredService<SessionReauthenticator>().ReauthenticateAsync(session, Password, null);

        Assert.Equal(ReauthenticationOutcome.SessionEnded, outcome);
        Assert.NotNull((await RowAsync(sid)).EndedUtc);
        var refused = Assert.Single(_audit.Entries, e => e.ActionType == AuthenticationActions.NotAllowed);
        Assert.Equal(AuditingSignInManager.ReauthenticateStep, refused.EventType);
        Assert.Contains("temporary password has expired", refused.Message);
        Assert.DoesNotContain(_audit.Entries, e => e.ActionType is AuthenticationActions.Reauthenticated or AuthenticationActions.SessionUnlocked);
    }

    [Fact]
    public async Task A_new_password_clears_the_reason_keeps_the_sid_and_ends_every_other_session_with_one_row_each()
    {
        var user = await CreateUserAsync("officer@example.test", temporary: true);
        await PasswordSignInAsync("officer@example.test", Password);
        var first = SessionOf(Cookie())!;
        await PasswordSignInAsync("officer@example.test", Password);
        var second = SessionOf(Cookie())!;
        await PasswordSignInAsync("officer@example.test", Password);
        var current = Cookie()!;
        var sid = SessionOf(current)!;
        _clock.Now = Start + TimeSpan.FromMinutes(5);
        _audit.Clear();

        var result = await ChangeAsync(current, Password, NewPassword);

        Assert.Equal(OwnPasswordChangeOutcome.Changed, result.Outcome);
        var changed = await FindAsync(user.Id);
        Assert.Null(changed.PasswordChangeRequired);
        Assert.Null(changed.TemporaryPasswordExpiresUtc);
        Assert.Equal(_clock.Now.UtcDateTime, changed.PasswordChangedUtc);
        Assert.True(await CheckPasswordAsync(user.Id, NewPassword));

        // The cookie issued again: the same session, no forced-change claim, the new password as its latest authentication.
        var reissued = Cookie()!;
        Assert.Equal(sid, SessionOf(reissued));
        Assert.Null(PasswordChangeReasons.Of(reissued));
        var row = await RowAsync(sid);
        Assert.Null(row.EndedUtc);
        Assert.Equal(_clock.Now.UtcDateTime, row.LastAuthenticatedUtc);
        Assert.Equal(Start.UtcDateTime, row.SignedInUtc);

        foreach (var other in new[] { first, second })
            Assert.Equal(SessionEndReasons.PasswordChanged, (await RowAsync(other)).EndReason);
        var ended = _audit.Entries.Where(e => e.ActionType == AuthenticationActions.SessionRevoked).ToList();
        Assert.Equal(new[] { first, second }.Order(StringComparer.Ordinal), ended.Select(e => e.SessionId!).Order(StringComparer.Ordinal));
        Assert.All(ended, e => Assert.Equal(AuditingSignInManager.SetPasswordStep, e.EventType));
        var reissue = Assert.Single(_audit.Entries, e => e.ActionType == AuthenticationActions.SessionReissued);
        Assert.Equal(sid, reissue.SessionId);
        Assert.Equal("Session issued again for the same sign-in, after its user changed the password; 2 other sessions of the account ended.",
            reissue.Message);

        // Ending the others again finds nothing to end, so writes nothing.
        using var scope = _provider.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<ISessionStore>()
            .EndUserSessionsAsync(user.Id, SessionEndReasons.PasswordChanged, sid));
    }

    [Fact]
    public async Task The_store_ends_every_session_of_an_account_when_none_is_excepted_and_no_one_elses()
    {
        var user = await CreateUserAsync("officer@example.test");
        var other = await CreateUserAsync("analyst@example.test");
        await PasswordSignInAsync("officer@example.test", Password);
        var first = SessionOf(Cookie())!;
        await PasswordSignInAsync("officer@example.test", Password);
        var second = SessionOf(Cookie())!;
        await PasswordSignInAsync("analyst@example.test", Password);
        var theirs = SessionOf(Cookie())!;

        using var scope = _provider.CreateScope();
        var ended = await scope.ServiceProvider.GetRequiredService<ISessionStore>()
            .EndUserSessionsAsync(user.Id, SessionEndReasons.Deactivated);

        Assert.Equal(new[] { first, second }.Order(StringComparer.Ordinal), ended.Select(s => s.Id).Order(StringComparer.Ordinal));
        Assert.Null((await RowAsync(theirs)).EndedUtc);
        Assert.Equal(other.Id, (await RowAsync(theirs)).UserId);
    }

    [Fact]
    public async Task A_change_by_choice_keeps_the_sessions_second_factor()
    {
        await CreateUserAsync("officer@example.test");
        await PasswordSignInAsync("officer@example.test", Password);
        var signedIn = Cookie()!;
        var withSecondFactor = new ClaimsPrincipal(new ClaimsIdentity(
            signedIn.Claims.Append(new Claim(SignInSecurityOptions.AmrClaimType, SignInSecurityOptions.MfaAmrValue)),
            signedIn.Identity!.AuthenticationType));

        Assert.Equal(OwnPasswordChangeOutcome.Changed, (await ChangeAsync(withSecondFactor, Password, NewPassword)).Outcome);

        Assert.True(SignInSecurityOptions.IsMultiFactorSession(Cookie()));
    }

    [Fact]
    public async Task Five_wrong_current_passwords_lock_the_account_and_end_the_session()
    {
        var user = await CreateUserAsync("officer@example.test");
        await PasswordSignInAsync("officer@example.test", Password);
        var session = Cookie()!;
        var sid = SessionOf(session)!;
        _audit.Clear();

        for (var attempt = 1; attempt < 5; attempt++)
            Assert.Equal(OwnPasswordChangeOutcome.WrongPassword, (await ChangeAsync(session, "Wrong-Harbor-Lantern-7", NewPassword)).Outcome);
        var fifth = await ChangeAsync(session, "Wrong-Harbor-Lantern-7", NewPassword);

        Assert.Equal(OwnPasswordChangeOutcome.LockedOut, fifth.Outcome);
        Assert.Equal(SessionEndReasons.AccountLocked, (await RowAsync(sid)).EndReason);
        Assert.True(await CheckPasswordAsync(user.Id, Password));
        var rows = _audit.Entries.Where(e => e.Category == AuditCategories.Authentication).ToList();
        Assert.Equal(
            [AuthenticationActions.SignInFailed, AuthenticationActions.SignInFailed, AuthenticationActions.SignInFailed,
             AuthenticationActions.SignInFailed, AuthenticationActions.LockedOut, AuthenticationActions.SessionRevoked],
            rows.Select(r => r.ActionType));
        Assert.All(rows, r => Assert.Equal((AuditingSignInManager.SetPasswordStep, sid), (r.EventType, r.SessionId)));
        // The check ran in the credential scope: its failed-attempt count and lockout are the sign-in rows', not account rows.
        Assert.DoesNotContain(_audit.Entries, e => e.Category == AuditCategories.Account);
    }

    [Fact]
    public async Task An_expired_temporary_password_cannot_set_a_new_one()
    {
        var user = await CreateUserAsync("officer@example.test", temporary: true);
        await PasswordSignInAsync("officer@example.test", Password);
        var session = Cookie()!;
        _clock.Now = Start + TemporaryPasswords.Lifetime;

        Assert.Equal(OwnPasswordChangeOutcome.TemporaryExpired, (await ChangeAsync(session, Password, NewPassword)).Outcome);

        var after = await FindAsync(user.Id);
        Assert.Equal(PasswordChangeReasons.Temporary, after.PasswordChangeRequired);
        Assert.True(await CheckPasswordAsync(user.Id, Password));
        Assert.Contains(_audit.Entries, e => e.ActionType == AuthenticationActions.NotAllowed
            && e.EventType == AuditingSignInManager.SetPasswordStep && e.Message.Contains("expired", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_new_password_is_neither_the_current_one_nor_one_the_rules_refuse()
    {
        var user = await CreateUserAsync("officer@example.test", temporary: true);
        await PasswordSignInAsync("officer@example.test", Password);
        var session = Cookie()!;

        Assert.Equal(OwnPasswordChangeOutcome.SamePassword, (await ChangeAsync(session, Password, Password)).Outcome);
        var same = Assert.Single(_audit.Entries, e => e.ActionType == AccountActions.PasswordChangeFailed);
        Assert.Equal(("Password change refused (SamePassword).", AuditOutcomes.Rejected), (same.Message, same.Outcome));
        var refused = await ChangeAsync(session, Password, "password");

        Assert.Equal(OwnPasswordChangeOutcome.Refused, refused.Outcome);
        Assert.Contains(refused.Errors, e => e.Code == RecordsPasswordValidator.Codes.TooShort);
        Assert.Equal(PasswordChangeReasons.Temporary, (await FindAsync(user.Id)).PasswordChangeRequired);
        Assert.True(await CheckPasswordAsync(user.Id, Password));
        Assert.Equal(SessionOf(session), SessionOf(Cookie()));
    }

    [Fact]
    public async Task A_demo_account_cannot_change_its_password()
    {
        var demo = await CreateUserAsync(DemoEmail);
        await PasswordSignInAsync(DemoEmail, Password);
        var stamp = (await FindAsync(demo.Id)).SecurityStamp;

        Assert.Equal(OwnPasswordChangeOutcome.DemoAccount, (await ChangeAsync(Cookie()!, Password, NewPassword)).Outcome);

        Assert.Equal(stamp, (await FindAsync(demo.Id)).SecurityStamp);
        Assert.True(await CheckPasswordAsync(demo.Id, Password));
        var refused = Assert.Single(_audit.Entries, e => e.ActionType == AccountActions.PasswordChangeFailed);
        Assert.Equal(("Password change refused (DemoAccount).", AuditOutcomes.Denied), (refused.Message, refused.Outcome));
    }

    [Fact]
    public async Task A_session_that_has_ended_changes_nothing()
    {
        var user = await CreateUserAsync("officer@example.test");
        await PasswordSignInAsync("officer@example.test", Password);
        var session = Cookie()!;
        await WithRequestAsync(session, s => s.SignOutAsync());

        Assert.Equal(OwnPasswordChangeOutcome.SessionEnded, (await ChangeAsync(session, Password, NewPassword)).Outcome);
        Assert.True(await CheckPasswordAsync(user.Id, Password));
    }

    [Fact]
    public async Task The_reason_is_set_and_cleared_as_account_rows_and_the_change_names_no_date_of_its_own()
    {
        var user = await CreateUserAsync("officer@example.test");
        using (var scope = _provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var account = (await users.FindByIdAsync(user.Id))!;
            TemporaryPasswords.Mark(account, _clock.Now.UtcDateTime);
            Assert.True((await users.ResetPasswordAsync(account, await users.GeneratePasswordResetTokenAsync(account), Password)).Succeeded);
        }
        var set = _audit.Entries.Where(e => e.Category == AuditCategories.Account).ToList();
        Assert.Contains(set, e => e.ActionType == AccountActions.PasswordChanged && e.Message == "Password reset.");
        var reason = Assert.Single(set, e => e.ActionType == AccountActions.AccountChanged);
        Assert.Equal("A new password is required at the next sign-in (Temporary).", reason.Message);
        Assert.Contains(nameof(ApplicationUser.TemporaryPasswordExpiresUtc), reason.Payload);

        await PasswordSignInAsync("officer@example.test", Password);
        _audit.Clear();
        Assert.Equal(OwnPasswordChangeOutcome.Changed, (await ChangeAsync(Cookie()!, Password, NewPassword)).Outcome);

        var cleared = _audit.Entries.Where(e => e.Category == AuditCategories.Account).ToList();
        Assert.Equal(2, cleared.Count);
        Assert.Contains(cleared, e => e.ActionType == AccountActions.PasswordChanged && e.Message == "Password changed, with the current password.");
        Assert.Equal("The required password change is done.", Assert.Single(cleared, e => e.ActionType == AccountActions.AccountChanged).Message);

        // Cleared by someone else, with no new password (the demo seeder for the demo administrator): said so.
        using (var scope = _provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var account = (await users.FindByIdAsync(user.Id))!;
            TemporaryPasswords.Mark(account, _clock.Now.UtcDateTime);
            Assert.True((await users.UpdateAsync(account)).Succeeded);
            _audit.Clear();
            account.PasswordChangeRequired = null;
            account.TemporaryPasswordExpiresUtc = null;
            Assert.True((await users.UpdateAsync(account)).Succeeded);
        }
        Assert.Equal("The required password change was cleared without a new password.",
            Assert.Single(_audit.Entries, e => e.ActionType == AccountActions.AccountChanged).Message);
    }

    private static ApplicationUser NewUser(string email) => new()
    {
        UserName = email,
        Email = email,
        EmailConfirmed = true,
        FirstName = "Anna",
        LastName = "Lee",
        IsActive = true,
        JurisdictionId = Guid.NewGuid(),
        AgencyId = Guid.NewGuid(),
    };

    private async Task<ApplicationUser> CreateUserAsync(string email, bool temporary = false)
    {
        using var scope = _provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = NewUser(email);
        user.FirstName = "Test";
        user.LastName = "User";
        if (temporary)
            TemporaryPasswords.Mark(user, _clock.Now.UtcDateTime);
        Assert.True((await users.CreateAsync(user, Password)).Succeeded);
        return user;
    }

    private async Task<ApplicationUser> FindAsync(string userId)
    {
        using var scope = _provider.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(userId))!;
    }

    private async Task<bool> CheckPasswordAsync(string userId, string password)
    {
        using var scope = _provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return await users.CheckPasswordAsync((await users.FindByIdAsync(userId))!, password);
    }

    private Task<OwnPasswordChangeResult> ChangeAsync(ClaimsPrincipal session, string current, string next)
    {
        var scope = CreateRequestScope(session);
        return ChangeInAsync(scope, session, current, next);
    }

    private static async Task<OwnPasswordChangeResult> ChangeInAsync(IServiceScope scope, ClaimsPrincipal session, string current, string next)
    {
        using (scope)
            return await scope.ServiceProvider.GetRequiredService<OwnPasswordChange>().ChangeAsync(session, current, next);
    }

    private Task<SignInResult> PasswordSignInAsync(string email, string password) =>
        WithRequestAsync(null, s => s.PasswordSignInAsync(email, password, isPersistent: false, lockoutOnFailure: true));

    private async Task WithRequestAsync(ClaimsPrincipal? user, Func<SignInManager<ApplicationUser>, Task> act)
    {
        using var scope = CreateRequestScope(user);
        await act(scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>());
    }

    private async Task<T> WithRequestAsync<T>(ClaimsPrincipal? user, Func<SignInManager<ApplicationUser>, Task<T>> act)
    {
        using var scope = CreateRequestScope(user);
        return await act(scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>());
    }

    private IServiceScope CreateRequestScope(ClaimsPrincipal? user)
    {
        var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext =
            new DefaultHttpContext { RequestServices = scope.ServiceProvider, User = user ?? new ClaimsPrincipal(new ClaimsIdentity()) };
        return scope;
    }

    private static string? SessionOf(ClaimsPrincipal? principal) => principal?.FindFirst(AuditClaims.SessionId)?.Value;

    private ClaimsPrincipal? Cookie() => _auth.Principal(IdentityConstants.ApplicationScheme);

    private async Task<UserSession> RowAsync(string sessionId) => Assert.Single(await RowsAsync(), r => r.Id == sessionId);

    private async Task<List<UserSession>> RowsAsync()
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AuthDbContext>().UserSessions.AsNoTracking().ToListAsync();
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    private sealed class FixedMinimum(int minimum) : IAccountRules
    {
        public Task<int> PasswordMinimumLengthAsync(Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult(minimum);

        public Task<int> PasswordMaxAgeDaysAsync(Guid agencyId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class RecordingAuthentication : IAuthenticationService
    {
        private readonly Dictionary<string, AuthenticationTicket> _tickets = [];

        public ClaimsPrincipal? Principal(string scheme) => _tickets.GetValueOrDefault(scheme)?.Principal;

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
