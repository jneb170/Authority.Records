using System.Security.Claims;
using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// Roadmap 1.5 PR 2 (D1, D2, D6, D21; CJIS IA-5 o (1) h and o, AC-12, IA-5 j (10)) through the production Identity wiring:
/// every session has a row written before its cookie; signing out, revocation, replacement and the absolute limit end it,
/// after which no copy of the cookie is accepted; and each ending writes the session's one end row.
/// </summary>
public sealed class UserSessionTests : IDisposable
{
    private const string Password = "Passw0rd!";
    private static readonly DateTimeOffset Start = new(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly RecordingAuthentication _auth = new();
    private readonly CapturingAuditWriter _audit = new();
    private readonly Clock _clock = new(Start);
    private readonly SettableLimits _limits = new();
    private readonly SwitchableStore _store;

    public UserSessionTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddDbContext<AuthDbContext>(o => o.UseSqlite(_connection));
        services.AddSingleton<TimeProvider>(_clock);
        services.AddRecordsIdentity();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        services.AddAuditIdentifierTokens();
        services.AddSingleton<IAuditWriter>(_audit);
        services.Replace(ServiceDescriptor.Singleton<IAuthenticationService>(_auth));
        // The real store, behind a switch that can make its writes fail.
        services.AddSingleton<SessionStore>();
        services.AddSingleton<SwitchableStore>();
        services.Replace(ServiceDescriptor.Singleton<ISessionStore>(sp => sp.GetRequiredService<SwitchableStore>()));
        services.Replace(ServiceDescriptor.Singleton<ISessionLimits>(_limits));
        _provider = services.BuildServiceProvider();
        _store = _provider.GetRequiredService<SwitchableStore>();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task A_sign_in_writes_the_sessions_row_with_the_id_its_cookie_carries()
    {
        var user = await CreateUserAsync("officer@example.com");

        await PasswordSignInAsync("officer@example.com");

        var sid = SessionOf(Cookie());
        var row = await RowAsync(sid!);
        Assert.Equal(user.Id, row.UserId);
        Assert.Equal(user.AgencyId, row.AgencyId);
        Assert.Equal(user.JurisdictionId, row.JurisdictionId);
        Assert.Equal(SessionMethods.Password, row.AuthenticationMethods);
        Assert.Equal(Start.UtcDateTime, row.SignedInUtc);
        Assert.Equal(Start.UtcDateTime, row.LastAuthenticatedUtc);
        Assert.Equal(Start.UtcDateTime, row.LastActivityUtc);
        Assert.Null(row.LockedUtc);
        Assert.Null(row.EndedUtc);
        Assert.Equal(sid, Assert.Single(_audit.Entries).SessionId);
        Assert.True(await IsOpenAsync(Cookie()!));
    }

    [Fact]
    public async Task A_session_whose_row_cannot_be_written_is_not_issued()
    {
        await CreateUserAsync("officer@example.com");
        _store.FailCreate = true;

        await Assert.ThrowsAsync<AuditUnavailableException>(() => PasswordSignInAsync("officer@example.com"));

        Assert.Null(Cookie());
        Assert.Empty(_audit.Entries);
        Assert.Empty(await RowsAsync());
    }

    [Fact]
    public async Task A_session_whose_audit_row_cannot_be_written_is_not_issued_and_its_row_is_ended()
    {
        await CreateUserAsync("officer@example.com");
        _audit.Fail = e => e.ActionType == AuthenticationActions.SignIn ? new InvalidOperationException("database is locked") : null;

        await Assert.ThrowsAsync<AuditUnavailableException>(() => PasswordSignInAsync("officer@example.com"));

        Assert.Null(Cookie());
        var row = Assert.Single(await RowsAsync());
        Assert.Equal(SessionEndReasons.Revoked, row.EndReason);
    }

    [Fact]
    public async Task The_sessions_methods_say_which_factors_signed_it_in()
    {
        await CreateUserAsync("officer@example.com");
        var key = await EnrollAsync("officer@example.com");
        Assert.True((await PasswordSignInAsync("officer@example.com")).RequiresTwoFactor);
        Assert.Empty(await RowsAsync());

        Assert.True((await WithRequestAsync(null, s => s.TwoFactorAuthenticatorSignInAsync(Totp.Code(key), false, false))).Succeeded);

        Assert.Equal("pwd otp", (await RowAsync(SessionOf(Cookie())!)).AuthenticationMethods);
    }

    [Fact]
    public async Task A_cookie_replayed_after_sign_out_is_refused_with_no_further_row()
    {
        await CreateUserAsync("officer@example.com");
        await PasswordSignInAsync("officer@example.com");
        var signedIn = Cookie()!;

        await WithRequestAsync(signedIn, async s => { await s.SignOutAsync(); return 0; });

        Assert.Equal(SessionEndReasons.SignOut, (await RowAsync(SessionOf(signedIn)!)).EndReason);
        Assert.False(await IsOpenAsync(signedIn));
        Assert.False(await IsOpenAsync(signedIn));
        Assert.Equal([AuthenticationActions.SignIn, AuthenticationActions.SignOut], _audit.Entries.Select(e => e.ActionType));
    }

    [Fact]
    public async Task A_revoked_session_is_ended_once_and_its_cookie_refused()
    {
        var user = await CreateUserAsync("officer@example.com");
        await PasswordSignInAsync("officer@example.com");
        var signedIn = Cookie()!;
        using (var scope = _provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            await users.UpdateSecurityStampAsync((await users.FindByIdAsync(user.Id))!);
        }

        for (var i = 0; i < 3; i++)
            Assert.Null(await RevalidateCookieAsync(signedIn));

        Assert.Equal(SessionEndReasons.Revoked, (await RowAsync(SessionOf(signedIn)!)).EndReason);
        Assert.False(await IsOpenAsync(signedIn));
        Assert.Single(_audit.Entries, e => e.ActionType == AuthenticationActions.SessionRevoked);
    }

    [Fact]
    public async Task A_new_sign_in_in_the_same_browser_replaces_the_session_it_had()
    {
        await CreateUserAsync("officer@example.com");
        await CreateUserAsync("sergeant@example.com");
        await PasswordSignInAsync("officer@example.com");
        var first = Cookie()!;

        // The same browser, still signed in, signs in as someone else.
        await WithRequestAsync(first, s => s.PasswordSignInAsync("sergeant@example.com", Password, false, true));
        var second = Cookie()!;

        Assert.NotEqual(SessionOf(first), SessionOf(second));
        Assert.Equal(SessionEndReasons.Replaced, (await RowAsync(SessionOf(first)!)).EndReason);
        Assert.Null((await RowAsync(SessionOf(second)!)).EndedUtc);
        Assert.False(await IsOpenAsync(first));
        Assert.True(await IsOpenAsync(second));

        var replaced = Assert.Single(_audit.Entries, e => e.ActionType == AuthenticationActions.SessionReplaced);
        Assert.Equal(SessionOf(first), replaced.SessionId);
        Assert.Equal("Session ended: a new sign-in in the same browser took its place.", replaced.Message);
    }

    [Fact]
    public async Task A_session_ends_at_its_absolute_limit_whatever_the_activity_with_one_row()
    {
        var user = await CreateUserAsync("officer@example.com");
        await PasswordSignInAsync("officer@example.com");
        var signedIn = Cookie()!;

        _clock.Now = Start.AddHours(12).AddSeconds(-1);
        Assert.True(await IsOpenAsync(signedIn));

        _clock.Now = Start.AddHours(12);
        Assert.False(await IsOpenAsync(signedIn));
        Assert.False(await IsOpenAsync(signedIn));

        Assert.Equal(SessionEndReasons.Expired, (await RowAsync(SessionOf(signedIn)!)).EndReason);
        var row = Assert.Single(_audit.Entries, e => e.ActionType == AuthenticationActions.SessionExpired);
        Assert.Equal(SessionOf(signedIn), row.SessionId);
        Assert.Equal(Guid.Parse(user.Id), row.UserId);
        Assert.Equal(user.AgencyId, row.AgencyId);
        Assert.Equal("Session ended by the server: it reached its limit of 12 hours after sign-in.", row.Message);
    }

    [Fact]
    public async Task A_principal_with_no_session_id_is_refused_with_one_row()
    {
        var user = await CreateUserAsync("officer@example.com");
        ClaimsPrincipal old;
        using (var scope = CreateRequestScope(null))
        {
            var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
            old = await signIn.CreateUserPrincipalAsync((await signIn.UserManager.FindByIdAsync(user.Id))!);
        }

        Assert.False(await IsOpenAsync(old));
        Assert.False(await IsOpenAsync(old));

        var row = Assert.Single(_audit.Entries);
        Assert.Equal(AuthenticationActions.SessionRevoked, row.ActionType);
        Assert.Equal("Session ended by the server: it has no session id, so the server holds no record of it.", row.Message);
        Assert.Equal(Guid.Parse(user.Id), row.UserId);
    }

    [Fact]
    public async Task A_session_the_server_holds_no_row_for_is_refused_with_one_row()
    {
        await CreateUserAsync("officer@example.com");
        await PasswordSignInAsync("officer@example.com");
        var signedIn = Cookie()!;
        // As a session issued before sessions were recorded: its id, and no row.
        using (var scope = _provider.CreateScope())
            await scope.ServiceProvider.GetRequiredService<AuthDbContext>().UserSessions.ExecuteDeleteAsync();
        _clock.Now = Start.AddMinutes(1);
        _audit.Clear();

        Assert.False(await IsOpenAsync(signedIn));
        Assert.False(await IsOpenAsync(signedIn));

        var row = Assert.Single(_audit.Entries);
        Assert.Equal(AuthenticationActions.SessionRevoked, row.ActionType);
        Assert.Equal(SessionOf(signedIn), row.SessionId);
        Assert.Equal("Session ended by the server: the server holds no record of it.", row.Message);
    }

    [Fact]
    public async Task A_re_check_does_not_give_a_session_with_no_id_one()
    {
        var user = await CreateUserAsync("officer@example.com");
        ClaimsPrincipal old;
        using (var scope = CreateRequestScope(null))
        {
            var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
            old = await signIn.CreateUserPrincipalAsync((await signIn.UserManager.FindByIdAsync(user.Id))!);
        }

        var revalidated = await RevalidateCookieAsync(old);

        Assert.NotNull(revalidated);
        Assert.Null(SessionOf(revalidated));
    }

    [Fact]
    public async Task Enrolling_an_authenticator_keeps_the_session_and_records_the_factor()
    {
        await CreateUserAsync("officer@example.com");
        await PasswordSignInAsync("officer@example.com");
        var signedIn = Cookie()!;
        _clock.Now = Start.AddMinutes(5);

        // What Pages/Account/Mfa does once the new authenticator's code is accepted.
        await EnrollAsync("officer@example.com");
        await WithRequestAsync(signedIn, async s =>
        {
            var user = (await s.UserManager.FindByEmailAsync("officer@example.com"))!;
            await s.SignInWithClaimsAsync(user, isPersistent: false, [new Claim(SignInSecurityOptions.AmrClaimType, SignInSecurityOptions.MfaAmrValue)]);
            return 0;
        });

        Assert.Equal(SessionOf(signedIn), SessionOf(Cookie()));
        var row = await RowAsync(SessionOf(signedIn)!);
        Assert.Equal("pwd otp", row.AuthenticationMethods);
        Assert.Equal(Start.AddMinutes(5).UtcDateTime, row.LastAuthenticatedUtc);
        Assert.Equal(Start.UtcDateTime, row.SignedInUtc);
    }

    [Fact]
    public async Task Resetting_the_authenticator_keeps_the_session_and_drops_the_factor()
    {
        await CreateUserAsync("officer@example.com");
        var key = await EnrollAsync("officer@example.com");
        await PasswordSignInAsync("officer@example.com");
        Assert.True((await WithRequestAsync(null, s => s.TwoFactorAuthenticatorSignInAsync(Totp.Code(key), false, false))).Succeeded);
        var signedIn = Cookie()!;
        _clock.Now = Start.AddMinutes(5);

        // What Pages/Account/Mfa does to reset the authenticator: the same user's cookie, issued again without a second factor.
        await WithRequestAsync(signedIn, async s =>
        {
            await s.SignInAsync((await s.UserManager.FindByEmailAsync("officer@example.com"))!, isPersistent: false);
            return 0;
        });

        Assert.Equal(SessionOf(signedIn), SessionOf(Cookie()));
        var row = await RowAsync(SessionOf(signedIn)!);
        Assert.Equal(SessionMethods.Password, row.AuthenticationMethods);
        // Losing a factor is no re-authentication.
        Assert.Equal(Start.UtcDateTime, row.LastAuthenticatedUtc);
        Assert.Equal("Session issued again for the same sign-in, now without a second factor.", _audit.Entries[^1].Message);
    }

    [Fact]
    public async Task A_session_that_ended_is_not_issued_again()
    {
        await CreateUserAsync("officer@example.com");
        await PasswordSignInAsync("officer@example.com");
        var signedIn = Cookie()!;
        await _store.EndAsync(SessionOf(signedIn)!, SessionEndReasons.SignOut);
        _auth.Clear();
        _audit.Clear();

        await WithRequestAsync(signedIn, async s =>
        {
            await s.RefreshSignInAsync((await s.UserManager.FindByEmailAsync("officer@example.com"))!);
            return 0;
        });

        Assert.Null(Cookie());
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task The_sweeper_ends_sessions_past_their_limit_and_removes_old_ended_rows()
    {
        var user = await CreateUserAsync("officer@example.com");
        await CreateUserAsync("sergeant@example.com");
        await PasswordSignInAsync("officer@example.com");
        var old = SessionOf(Cookie())!;
        _clock.Now = Start.AddHours(6);
        _auth.Clear();
        await PasswordSignInAsync("sergeant@example.com");
        var recent = SessionOf(Cookie())!;
        _audit.Clear();

        _clock.Now = Start.AddHours(12);
        await SweepAsync();

        Assert.Equal(SessionEndReasons.Expired, (await RowAsync(old)).EndReason);
        Assert.Null((await RowAsync(recent)).EndedUtc);
        var row = Assert.Single(_audit.Entries);
        Assert.Equal(AuthenticationActions.SessionExpired, row.ActionType);
        Assert.Equal(nameof(UserSessionSweeper), row.EventType);
        Assert.Equal(AuditSources.System, row.Source);
        Assert.Equal(old, row.SessionId);
        Assert.Equal(Guid.Parse(user.Id), row.UserId);
        Assert.Equal(user.AgencyId, row.AgencyId);
        Assert.Equal(user.JurisdictionId, row.JurisdictionId);

        // A second pass, or a request finding it, writes nothing more.
        await SweepAsync();
        Assert.Single(_audit.Entries);

        // Ended rows go 30 days after they ended.
        _clock.Now = Start.AddHours(12).AddDays(30).AddMinutes(1);
        await SweepAsync();
        Assert.DoesNotContain(await RowsAsync(), r => r.Id == old);
        Assert.Contains(await RowsAsync(), r => r.Id == recent);
    }

    [Fact]
    public async Task The_sweeper_pages_through_every_candidate_and_resumes_where_a_pass_stopped()
    {
        foreach (var name in new[] { "a", "b", "c" })
        {
            await CreateUserAsync($"{name}@example.com");
            _auth.Clear();
            await PasswordSignInAsync($"{name}@example.com");
        }
        _audit.Clear();
        _clock.Now = Start.AddHours(12);
        var sweeper = new UserSessionSweeper(
            _provider.GetRequiredService<IServiceScopeFactory>(), _store, _provider.GetRequiredService<ISessionLimits>(), _clock,
            NullLogger<UserSessionSweeper>.Instance) { PageSize = 1, MaxPagesPerPass = 2 };

        await sweeper.SweepAsync();
        Assert.Equal(2, _audit.Entries.Count(e => e.ActionType == AuthenticationActions.SessionExpired));

        // The next pass starts after the last session the first one read, not from the first again.
        await sweeper.SweepAsync();
        Assert.Equal(3, _audit.Entries.Count(e => e.ActionType == AuthenticationActions.SessionExpired));
        Assert.All(await RowsAsync(), r => Assert.Equal(SessionEndReasons.Expired, r.EndReason));
    }

    [Fact]
    public async Task A_read_overtaken_by_a_sign_out_does_not_keep_the_session_open_in_the_cache()
    {
        await CreateUserAsync("officer@example.com");
        await PasswordSignInAsync("officer@example.com");
        var sessionId = SessionOf(Cookie())!;
        var raced = false;
        SessionStore store = null!;
        store = new SessionStore(_provider.GetRequiredService<IServiceScopeFactory>(), _clock)
        {
            // Another request in this process signs the session out after this read loaded it open and before it is cached.
            AfterLoad = async id =>
            {
                if (raced)
                    return;
                raced = true;
                await store.EndAsync(id, SessionEndReasons.SignOut);
            },
        };
        var readWhileOpen = await store.FindAsync(sessionId);
        Assert.False(readWhileOpen!.Ended);

        // The first read raced, so it was not cached: the next one reads the ended row.
        Assert.True((await store.FindAsync(sessionId))!.Ended);
    }

    [Fact]
    public async Task A_sign_out_whose_record_cannot_be_ended_still_signs_out_and_says_so()
    {
        await CreateUserAsync("officer@example.com");
        await PasswordSignInAsync("officer@example.com");
        var signedIn = Cookie()!;
        _store.FailEnd = true;

        await WithRequestAsync(signedIn, async s => { await s.SignOutAsync(); return 0; });

        Assert.Null(Cookie());
        var row = _audit.Entries[^1];
        Assert.Equal(AuthenticationActions.SignOut, row.ActionType);
        Assert.Equal("Signed out. The server could not end its record, so a copy of its cookie works until the record ends.", row.Message);
        Assert.Null((await RowAsync(SessionOf(signedIn)!)).EndedUtc);
    }

    [Fact]
    public async Task A_re_issue_whose_audit_row_cannot_be_written_leaves_the_session_as_it_was()
    {
        await CreateUserAsync("officer@example.com");
        await PasswordSignInAsync("officer@example.com");
        var signedIn = Cookie()!;
        _clock.Now = Start.AddMinutes(5);
        await EnrollAsync("officer@example.com");
        _audit.Fail = e => e.ActionType == AuthenticationActions.SessionReissued ? new InvalidOperationException("database is locked") : null;

        await Assert.ThrowsAsync<AuditUnavailableException>(() => WithRequestAsync(signedIn, async s =>
        {
            var user = (await s.UserManager.FindByEmailAsync("officer@example.com"))!;
            await s.SignInWithClaimsAsync(user, isPersistent: false, [new Claim(SignInSecurityOptions.AmrClaimType, SignInSecurityOptions.MfaAmrValue)]);
            return 0;
        }));

        var row = await RowAsync(SessionOf(signedIn)!);
        Assert.Equal(SessionMethods.Password, row.AuthenticationMethods);
        Assert.Equal(Start.UtcDateTime, row.LastAuthenticatedUtc);
    }

    [Fact]
    public async Task A_lowered_limit_ends_an_open_session_at_its_next_check()
    {
        await CreateUserAsync("officer@example.com");
        await PasswordSignInAsync("officer@example.com");
        var signedIn = Cookie()!;
        _clock.Now = Start.AddHours(3);
        Assert.True(await IsOpenAsync(signedIn));

        // The agency lowers its limit to two hours (AgencySessionLimitsTests: read within a minute of the change).
        _limits.Hours = 2;

        Assert.False(await IsOpenAsync(signedIn));
        Assert.Equal(SessionEndReasons.Expired, (await RowAsync(SessionOf(signedIn)!)).EndReason);
        Assert.Equal("Session ended by the server: it reached its limit of 2 hours after sign-in.",
            Assert.Single(_audit.Entries, e => e.ActionType == AuthenticationActions.SessionExpired).Message);
    }

    [Fact]
    public async Task A_deleted_accounts_rows_go_with_it()
    {
        var user = await CreateUserAsync("officer@example.com");
        await PasswordSignInAsync("officer@example.com");

        using (var scope = _provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await users.DeleteAsync((await users.FindByIdAsync(user.Id))!)).Succeeded);
        }

        Assert.Empty(await RowsAsync());
    }

    // ---------------------------------------------------------------------------------------------

    private static string? SessionOf(ClaimsPrincipal? principal) => principal?.FindFirst(AuditClaims.SessionId)?.Value;

    private ClaimsPrincipal? Cookie() => _auth.Principal(IdentityConstants.ApplicationScheme);

    private async Task<bool> IsOpenAsync(ClaimsPrincipal principal)
    {
        using var scope = CreateRequestScope(principal);
        return await scope.ServiceProvider.GetRequiredService<SessionValidator>().IsOpenAsync(principal, "Test");
    }

    private Task SweepAsync() => new UserSessionSweeper(
        _provider.GetRequiredService<IServiceScopeFactory>(), _store, _provider.GetRequiredService<ISessionLimits>(), _clock,
        NullLogger<UserSessionSweeper>.Instance).SweepAsync();

    private async Task<UserSession> RowAsync(string sessionId) =>
        Assert.Single(await RowsAsync(), r => r.Id == sessionId);

    private async Task<List<UserSession>> RowsAsync()
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AuthDbContext>().UserSessions.AsNoTracking().ToListAsync();
    }

    private async Task<ApplicationUser> CreateUserAsync(string email)
    {
        using var scope = _provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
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
        };
        Assert.True((await users.CreateAsync(user, Password)).Succeeded);
        return user;
    }

    private async Task<string> EnrollAsync(string email)
    {
        using var scope = _provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByEmailAsync(email))!;
        await users.ResetAuthenticatorKeyAsync(user);
        var key = (await users.GetAuthenticatorKeyAsync(user))!;
        await users.SetTwoFactorEnabledAsync(user, true);
        return key;
    }

    private Task<SignInResult> PasswordSignInAsync(string email) =>
        WithRequestAsync(null, s => s.PasswordSignInAsync(email, Password, isPersistent: false, lockoutOnFailure: true));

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

    /// <summary>Runs the application cookie's OnValidatePrincipal on a ticket due for re-validation.</summary>
    private async Task<ClaimsPrincipal?> RevalidateCookieAsync(ClaimsPrincipal principal)
    {
        using var scope = CreateRequestScope(null);
        var httpContext = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext!;
        var scheme = await scope.ServiceProvider.GetRequiredService<IAuthenticationSchemeProvider>()
            .GetSchemeAsync(IdentityConstants.ApplicationScheme);
        var cookieOptions = scope.ServiceProvider
            .GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(IdentityConstants.ApplicationScheme);

        // The validator reads the host's clock, which is this test's.
        var issued = _clock.Now - ActiveUserSecurityStampValidator.ValidationInterval - TimeSpan.FromSeconds(1);
        var properties = new AuthenticationProperties { IssuedUtc = issued, ExpiresUtc = issued.AddHours(8) };
        var context = new CookieValidatePrincipalContext(
            httpContext, scheme!, cookieOptions, new AuthenticationTicket(principal, properties, IdentityConstants.ApplicationScheme));
        await cookieOptions.Events.ValidatePrincipal(context);
        return context.Principal;
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    /// <summary>The limit an agency setting gives, changed by the test.</summary>
    private sealed class SettableLimits : ISessionLimits
    {
        public int Hours { get; set; } = 12;

        public Task<TimeSpan> AbsoluteLimitAsync(IReadOnlyCollection<Guid> agencyIds, CancellationToken cancellationToken = default) =>
            Task.FromResult(TimeSpan.FromHours(Hours));
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>The real store, whose new rows can be made to fail.</summary>
    private sealed class SwitchableStore(SessionStore inner) : ISessionStore
    {
        public bool FailCreate { get; set; }

        public Task<SessionState?> FindAsync(string sessionId, CancellationToken cancellationToken = default) =>
            inner.FindAsync(sessionId, cancellationToken);

        public Task CreateAsync(UserSession session, CancellationToken cancellationToken = default) =>
            FailCreate ? throw new InvalidOperationException("database is locked") : inner.CreateAsync(session, cancellationToken);

        public bool FailEnd { get; set; }

        public Task<bool> EndAsync(string sessionId, string reason, CancellationToken cancellationToken = default) =>
            FailEnd ? throw new InvalidOperationException("database is locked") : inner.EndAsync(sessionId, reason, cancellationToken);

        public Task<bool> AuthenticatedAsync(string sessionId, string methods, DateTime? authenticatedUtc, CancellationToken cancellationToken = default) =>
            inner.AuthenticatedAsync(sessionId, methods, authenticatedUtc, cancellationToken);

        public Task<bool> SetActiveAgencyAsync(string sessionId, string userId, Guid agencyId, CancellationToken cancellationToken = default) =>
            inner.SetActiveAgencyAsync(sessionId, userId, agencyId, cancellationToken);

        public Task<bool> ClearActiveAgencyAsync(string sessionId, string userId, Guid stale, CancellationToken cancellationToken = default) =>
            inner.ClearActiveAgencyAsync(sessionId, userId, stale, cancellationToken);

        public Task<IReadOnlyList<SessionState>> OpenSignedInBeforeAsync(
            DateTime signedInBeforeUtc, int max, string? afterId = null, CancellationToken cancellationToken = default) =>
            inner.OpenSignedInBeforeAsync(signedInBeforeUtc, max, afterId, cancellationToken);

        public Task<int> DeleteEndedBeforeAsync(DateTime endedBeforeUtc, CancellationToken cancellationToken = default) =>
            inner.DeleteEndedBeforeAsync(endedBeforeUtc, cancellationToken);
    }

    /// <summary>Keeps the last ticket signed in per scheme, standing in for the browser's cookies.</summary>
    private sealed class RecordingAuthentication : IAuthenticationService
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

/// <summary>
/// D8: a session's limit is the strictest among its account's agencies, read from their settings, and a change reaches open
/// sessions at their next check.
/// </summary>
public sealed class AgencySessionLimitsTests : IDisposable
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid AgencyA = Guid.NewGuid();
    private static readonly Guid AgencyB = Guid.NewGuid();
    private static readonly Guid AgencyC = Guid.NewGuid();

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly MovableClock _clock = new(new DateTimeOffset(2026, 12, 7, 8, 0, 0, TimeSpan.Zero));

    public AgencySessionLimitsTests()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();
        var services = new ServiceCollection();
        services.AddSingleton<ITenantProvider>(new TestTenantProvider(Jurisdiction));
        services.AddSingleton<IDomainEventDispatcher, TestDomainEventDispatcher>();
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(o => o.UseSqlite(_connection));
        _provider = services.BuildServiceProvider();
        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task The_strictest_agency_decides_and_an_agency_with_no_value_has_the_default()
    {
        await SetAsync(AgencyA, "8");
        await SetAsync(AgencyB, "4");
        var limits = new AgencySessionLimits(_provider.GetRequiredService<IServiceScopeFactory>(), _clock);

        Assert.Equal(TimeSpan.FromHours(4), await limits.AbsoluteLimitAsync([AgencyA, AgencyB, AgencyC]));
        Assert.Equal(TimeSpan.FromHours(8), await limits.AbsoluteLimitAsync([AgencyA, AgencyC]));
        Assert.Equal(TimeSpan.FromHours(12), await limits.AbsoluteLimitAsync([AgencyC]));
        // An account in no agency (Super) gets the default.
        Assert.Equal(TimeSpan.FromHours(12), await limits.AbsoluteLimitAsync([]));
    }

    [Fact]
    public async Task A_stored_value_past_the_policys_bound_is_not_used()
    {
        await SetAsync(AgencyA, "24");
        var limits = new AgencySessionLimits(_provider.GetRequiredService<IServiceScopeFactory>(), _clock);

        Assert.Equal(TimeSpan.FromHours(12), await limits.AbsoluteLimitAsync([AgencyA]));
    }

    [Fact]
    public async Task A_change_reaches_open_sessions_within_a_minute()
    {
        await SetAsync(AgencyA, "8");
        var limits = new AgencySessionLimits(_provider.GetRequiredService<IServiceScopeFactory>(), _clock);
        Assert.Equal(TimeSpan.FromHours(8), await limits.AbsoluteLimitAsync([AgencyA]));

        await SetAsync(AgencyA, "2");
        _clock.Now += AgencySessionLimits.CacheLifetime;

        Assert.Equal(TimeSpan.FromHours(2), await limits.AbsoluteLimitAsync([AgencyA]));
    }

    private async Task SetAsync(Guid agency, string value)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var existing = await db.AgencyConfigurations.IgnoreQueryFilters()
            .SingleOrDefaultAsync(c => c.AgencyId == agency && c.Key == ConfigurationKeys.SessionAbsoluteLimitHours);
        if (existing is not null)
            existing.Update(value);
        else
            db.AgencyConfigurations.Add(new AgencyConfiguration(Jurisdiction, agency, ConfigurationKeys.SessionAbsoluteLimitHours, value));
        await db.SaveChangesAsync();
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    private sealed class MovableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
