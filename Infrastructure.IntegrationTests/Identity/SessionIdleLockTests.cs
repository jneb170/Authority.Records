using System.Security.Claims;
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
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Application.Common.Privileged;
using Shared.Infrastructure;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// Roadmap 1.5 PR 3a (D4, D5, D16, D21; CJIS AC-11, IA-5 j (11), IA-5 o (2)) through the production Identity wiring: a session
/// locks at exactly its idle limit; only the user's activity moves the lock, decided before it is recorded; the lock is
/// marked once, on the row, never from a cached copy alone; the unlock takes the password, and both factors from 30 minutes;
/// a wrong password counts toward the lockout and locking the account ends the session; and each event has its one row.
/// </summary>
public sealed class SessionIdleLockTests : IDisposable
{
    private const string Password = "Amber-Harbor-Lantern-7";
    private static readonly DateTimeOffset Start = new(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly RecordingAuthentication _auth = new();
    private readonly CapturingAuditWriter _audit = new();
    private readonly MovableClock _clock = new(Start);
    private readonly IdleLimits _limits = new();
    private readonly IConfigurationRoot _configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();

    public SessionIdleLockTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddDbContext<AuthDbContext>(o => o.UseSqlite(_connection));
        services.AddSingleton<TimeProvider>(_clock);
        services.AddRecordsIdentity();
        services.AddSingleton<IConfiguration>(_configuration);
        services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        services.AddAuditIdentifierTokens();
        services.AddSingleton<IAuditWriter>(_audit);
        services.Replace(ServiceDescriptor.Singleton<IAuthenticationService>(_auth));
        services.Replace(ServiceDescriptor.Singleton<ISessionLimits>(_limits));
        // The real store, which a test can have lock a session just before a re-authentication's update.
        services.AddSingleton<SessionStore>();
        services.AddSingleton<RacingStore>();
        services.Replace(ServiceDescriptor.Singleton<ISessionStore>(sp => sp.GetRequiredService<RacingStore>()));
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.EnsureCreated();
    }

    // ---- The lock and what moves it (D4, D5) ------------------------------------------------------------------------

    [Fact]
    public async Task A_session_locks_at_exactly_its_idle_limit_with_one_row()
    {
        var user = await CreateUserAsync("officer@example.com");
        var principal = await SignInAsync("officer@example.com");
        var sid = SessionOf(principal);
        _audit.Clear();

        _clock.Now = Start + _limits.Idle - TimeSpan.FromSeconds(1);
        Assert.Equal(SessionStatus.Open, (await CheckAsync(principal)).Status);
        Assert.Empty(_audit.Entries);

        _clock.Now = Start + _limits.Idle;
        var locked = await CheckAsync(principal);
        Assert.Equal(SessionStatus.Locked, locked.Status);
        Assert.Equal(Start.UtcDateTime + _limits.Idle, locked.LockAtUtc);
        Assert.Equal(_clock.Now.UtcDateTime, (await RowAsync(sid)).LockedUtc);
        // Still open on the server: a locked session has not ended.
        Assert.Null((await RowAsync(sid)).EndedUtc);

        // Every later check finds it locked, and writes nothing more.
        _clock.Now += TimeSpan.FromMinutes(1);
        Assert.Equal(SessionStatus.Locked, (await CheckAsync(principal)).Status);
        var row = Assert.Single(_audit.Entries);
        Assert.Equal(AuthenticationActions.SessionLocked, row.ActionType);
        Assert.Equal(sid, row.SessionId);
        // The session's sign-in agency's chain (#655).
        Assert.Equal(user.AgencyId, row.AgencyId);
        Assert.Equal(user.JurisdictionId, row.JurisdictionId);
    }

    [Fact]
    public async Task Activity_moves_the_lock_and_nothing_else_does()
    {
        await CreateUserAsync("officer@example.com");
        var principal = await SignInAsync("officer@example.com");
        var sid = SessionOf(principal);

        _clock.Now = Start + TimeSpan.FromMinutes(10);
        Assert.True(await ActivityAsync(principal));
        Assert.Equal(_clock.Now.UtcDateTime, (await RowAsync(sid)).LastActivityUtc);

        // A status read, a check (a request, a circuit's revalidation, a lock renewal's pipeline) never moves it.
        _clock.Now = Start + TimeSpan.FromMinutes(20);
        await StatusAsync(principal);
        await CheckAsync(principal);
        Assert.Equal((Start + TimeSpan.FromMinutes(10)).UtcDateTime, (await RowAsync(sid)).LastActivityUtc);

        _clock.Now = Start + TimeSpan.FromMinutes(10) + _limits.Idle - TimeSpan.FromSeconds(1);
        Assert.Equal(SessionStatus.Open, (await CheckAsync(principal)).Status);
        _clock.Now += TimeSpan.FromSeconds(1);
        Assert.Equal(SessionStatus.Locked, (await CheckAsync(principal)).Status);
    }

    [Fact]
    public async Task Activity_after_the_limit_locks_rather_than_counts()
    {
        await CreateUserAsync("officer@example.com");
        var principal = await SignInAsync("officer@example.com");
        var sid = SessionOf(principal);

        // A reload two hours later: the row is past the limit, so the activity is not recorded and the session locks.
        _clock.Now = Start + TimeSpan.FromHours(2);
        Assert.False(await _provider.GetRequiredService<ISessionStore>().RecordActivityAsync(sid, _clock.Now.UtcDateTime - _limits.Idle));
        Assert.Equal(Start.UtcDateTime, (await RowAsync(sid)).LastActivityUtc);
        Assert.False(await ActivityAsync(principal));
        Assert.Equal(SessionStatus.Locked, (await CheckAsync(principal)).Status);

        // And a locked session's activity is never recorded: activity cannot unlock.
        Assert.False(await _provider.GetRequiredService<ISessionStore>().RecordActivityAsync(sid, DateTime.MinValue));
        Assert.Equal(Start.UtcDateTime, (await RowAsync(sid)).LastActivityUtc);
    }

    [Fact]
    public async Task The_strictest_agencys_idle_limit_decides()
    {
        await CreateUserAsync("officer@example.com");
        var principal = await SignInAsync("officer@example.com");
        _limits.Idle = TimeSpan.FromMinutes(5);

        _clock.Now = Start + TimeSpan.FromMinutes(5);
        Assert.Equal(SessionStatus.Locked, (await CheckAsync(principal)).Status);
        Assert.Contains("no activity for 5 minutes", Assert.Single(_audit.Entries, e => e.ActionType == AuthenticationActions.SessionLocked).Message);
    }

    // ---- Never from the cache alone ---------------------------------------------------------------------------------

    [Fact]
    public async Task Activity_recorded_by_another_process_keeps_a_stale_cached_copy_from_locking_the_session()
    {
        await CreateUserAsync("officer@example.com");
        var principal = await SignInAsync("officer@example.com");
        var sid = SessionOf(principal);
        var here = _provider.GetRequiredService<ISessionStore>();
        // This process caches the sign-in's copy, five seconds before the limit.
        _clock.Now = Start + _limits.Idle - TimeSpan.FromSeconds(5);
        Assert.Equal(Start.UtcDateTime, (await here.FindAsync(sid))!.LastActivityUtc);

        // Another process records activity two seconds later: this one's copy still says the sign-in.
        var elsewhere = new SessionStore(_provider.GetRequiredService<IServiceScopeFactory>(), _clock);
        _clock.Now += TimeSpan.FromSeconds(2);
        Assert.True(await elsewhere.RecordActivityAsync(sid, _clock.Now.UtcDateTime - _limits.Idle));

        // Within the cache's lifetime, past the limit by the stale copy: the row decides, and it is open.
        _clock.Now = Start + _limits.Idle + TimeSpan.FromSeconds(1);
        Assert.True(_clock.Now - (Start + _limits.Idle - TimeSpan.FromSeconds(5)) < SessionStore.CacheLifetime);
        Assert.Equal(Start.UtcDateTime, (await here.FindAsync(sid))!.LastActivityUtc);
        Assert.Equal(SessionStatus.Open, (await CheckAsync(principal)).Status);
        Assert.Null((await RowAsync(sid)).LockedUtc);
        Assert.DoesNotContain(_audit.Entries, e => e.ActionType == AuthenticationActions.SessionLocked);
    }

    [Fact]
    public async Task An_unlock_in_another_process_is_seen_at_once_whatever_this_one_cached()
    {
        var user = await CreateUserAsync("officer@example.com");
        var key = await EnrollAsync("officer@example.com");
        var principal = await SignInAsync("officer@example.com", key);
        var sid = SessionOf(principal);
        _limits.Idle = TimeSpan.FromMinutes(10);
        _clock.Now = Start + TimeSpan.FromMinutes(10);
        Assert.Equal(SessionStatus.Locked, (await CheckAsync(principal)).Status);
        var here = _provider.GetRequiredService<ISessionStore>();
        Assert.NotNull((await here.FindAsync(sid))!.LockedUtc); // this process caches the locked copy

        // Another process records the unlock.
        var elsewhere = new SessionStore(_provider.GetRequiredService<IServiceScopeFactory>(), _clock);
        Assert.True(await elsewhere.ReauthenticatedAsync(sid, user.Id, passwordOnlySinceUtc: null));

        Assert.NotNull((await here.FindAsync(sid))!.LockedUtc);
        Assert.Equal(SessionStatus.Open, (await CheckAsync(principal)).Status);
    }

    // ---- Unlocking (D5, D16, D21) -----------------------------------------------------------------------------------

    [Fact]
    public async Task Before_30_minutes_the_password_unlocks_keeping_the_session_and_its_sign_in()
    {
        var user = await CreateUserAsync("officer@example.com");
        var key = await EnrollAsync("officer@example.com");
        var principal = await SignInAsync("officer@example.com", key);
        var sid = SessionOf(principal);
        _limits.Idle = TimeSpan.FromMinutes(10);
        _clock.Now = Start + TimeSpan.FromMinutes(15);
        Assert.Equal(SessionStatus.Locked, (await CheckAsync(principal)).Status);
        var status = await StatusAsync(principal);
        Assert.True(status!.Locked);
        Assert.False(status.UnlockNeedsCode);
        _audit.Clear();

        Assert.Equal(ReauthenticationOutcome.Unlocked, await ReauthenticateAsync(principal, Password, null));

        var row = await RowAsync(sid);
        Assert.Null(row.LockedUtc);
        Assert.Null(row.EndedUtc);
        Assert.Equal(_clock.Now.UtcDateTime, row.LastActivityUtc);
        Assert.Equal(_clock.Now.UtcDateTime, row.LastAuthenticatedUtc);
        // The 12 hours still count from the sign-in (owner decision 1), and the cookie is the same one.
        Assert.Equal(Start.UtcDateTime, row.SignedInUtc);
        Assert.Equal(SessionStatus.Open, (await CheckAsync(principal)).Status);
        var unlocked = Assert.Single(_audit.Entries);
        Assert.Equal(AuthenticationActions.SessionUnlocked, unlocked.ActionType);
        Assert.Equal(AuditingSignInManager.ReauthenticateStep, unlocked.EventType);
        Assert.Equal(sid, unlocked.SessionId);
        Assert.Equal(user.AgencyId, unlocked.AgencyId);
        Assert.Equal("Session unlocked with a password.", unlocked.Message);
    }

    [Fact]
    public async Task From_30_minutes_an_unlock_needs_both_factors()
    {
        await CreateUserAsync("officer@example.com");
        var key = await EnrollAsync("officer@example.com");
        var principal = await SignInAsync("officer@example.com", key);
        var sid = SessionOf(principal);
        _clock.Now = Start + TimeSpan.FromMinutes(30);
        Assert.Equal(SessionStatus.Locked, (await CheckAsync(principal)).Status);
        Assert.True((await StatusAsync(principal))!.UnlockNeedsCode);
        _audit.Clear();

        // The password alone is not checked, so it counts toward nothing.
        Assert.Equal(ReauthenticationOutcome.CodeRequired, await ReauthenticateAsync(principal, Password, null));
        Assert.Empty(_audit.Entries);
        Assert.NotNull((await RowAsync(sid)).LockedUtc);

        // A wrong code is refused and counted.
        Assert.Equal(ReauthenticationOutcome.Refused, await ReauthenticateAsync(principal, Password, WrongCode(key)));
        var wrong = Assert.Single(_audit.Entries);
        Assert.Equal(AuthenticationActions.SecondFactorFailed, wrong.ActionType);
        Assert.Equal(AuditingSignInManager.ReauthenticateStep, wrong.EventType);
        Assert.Equal(sid, wrong.SessionId);
        Assert.Equal(1, await AccessFailedCountAsync("officer@example.com"));

        Assert.Equal(ReauthenticationOutcome.Unlocked, await ReauthenticateAsync(principal, Password, Totp.Next(key)));
        Assert.Null((await RowAsync(sid)).LockedUtc);
        Assert.Equal(0, await AccessFailedCountAsync("officer@example.com"));
        Assert.Equal("Session unlocked with a password and an authenticator code.",
            Assert.Single(_audit.Entries, e => e.ActionType == AuthenticationActions.SessionUnlocked).Message);
    }

    [Fact]
    public async Task A_code_used_to_unlock_one_session_does_not_unlock_another()
    {
        // The same officer locked at the desk and in the car: one code, two unlocks within the half minute it is shown.
        await CreateUserAsync("officer@example.com");
        var key = await EnrollAsync("officer@example.com");
        var desk = await SignInAsync("officer@example.com", key);
        var car = await SignInAsync("officer@example.com", key);
        _clock.Now = Start + TimeSpan.FromMinutes(30);
        await ForgetCodesAsync();
        var code = Totp.Code(key);
        Assert.Equal(ReauthenticationOutcome.Unlocked, await ReauthenticateAsync(desk, Password, code));
        _audit.Clear();

        Assert.Equal(ReauthenticationOutcome.Refused, await ReauthenticateAsync(car, Password, code));

        var refused = Assert.Single(_audit.Entries, e => e.ActionType == AuthenticationActions.SecondFactorFailed);
        Assert.Equal("Unlock refused: the authenticator code, or a later one, had already been used.", refused.Message);
        Assert.Equal(SessionOf(car), refused.SessionId);
        Assert.NotNull((await RowAsync(SessionOf(car))).LockedUtc);
        Assert.Equal(1, await AccessFailedCountAsync("officer@example.com"));
    }

    [Fact]
    public async Task A_wrong_password_leaves_the_code_given_with_it_to_be_used()
    {
        await CreateUserAsync("officer@example.com");
        var key = await EnrollAsync("officer@example.com");
        var principal = await SignInAsync("officer@example.com", key);
        _clock.Now = Start + TimeSpan.FromMinutes(30);
        await ForgetCodesAsync();
        var code = Totp.Code(key);

        Assert.Equal(ReauthenticationOutcome.Refused, await ReauthenticateAsync(principal, "not-the-password", code));
        Assert.Equal(ReauthenticationOutcome.Unlocked, await ReauthenticateAsync(principal, Password, code));
    }

    [Fact]
    public async Task A_recovery_code_is_a_second_factor_too_and_works_once()
    {
        await CreateUserAsync("officer@example.com");
        var key = await EnrollAsync("officer@example.com");
        var code = await RecoveryCodeAsync("officer@example.com");
        var principal = await SignInAsync("officer@example.com", key);
        _clock.Now = Start + TimeSpan.FromMinutes(45);
        Assert.Equal(SessionStatus.Locked, (await CheckAsync(principal)).Status);

        Assert.Equal(ReauthenticationOutcome.Unlocked, await ReauthenticateAsync(principal, Password, code.ToLowerInvariant()));

        _clock.Now += TimeSpan.FromMinutes(45);
        Assert.Equal(SessionStatus.Locked, (await CheckAsync(principal)).Status);
        Assert.Equal(ReauthenticationOutcome.Refused, await ReauthenticateAsync(principal, Password, code));
    }

    [Fact]
    public async Task An_account_with_no_second_factor_cannot_unlock_from_30_minutes()
    {
        await CreateUserAsync("officer@example.com");
        var principal = await SignInAsync("officer@example.com");
        _clock.Now = Start + TimeSpan.FromMinutes(31);
        Assert.Equal(SessionStatus.Locked, (await CheckAsync(principal)).Status);
        var status = await StatusAsync(principal);
        Assert.True(status!.Locked);
        Assert.False(status.CanUnlock);
        _audit.Clear();

        Assert.Equal(ReauthenticationOutcome.CannotUnlock, await ReauthenticateAsync(principal, Password, null));
        var refused = Assert.Single(_audit.Entries);
        Assert.Equal(AuthenticationActions.SecondFactorNotEnrolled, refused.ActionType);
        Assert.Equal(AuditOutcomes.Denied, refused.Outcome);
        Assert.Equal(0, await AccessFailedCountAsync("officer@example.com"));
    }

    [Fact]
    public async Task Five_wrong_passwords_lock_the_account_and_end_the_session()
    {
        await CreateUserAsync("officer@example.com");
        var principal = await SignInAsync("officer@example.com");
        var sid = SessionOf(principal);
        _limits.Idle = TimeSpan.FromMinutes(10);
        _clock.Now = Start + TimeSpan.FromMinutes(12);
        Assert.Equal(SessionStatus.Locked, (await CheckAsync(principal)).Status);
        _audit.Clear();

        for (var attempt = 1; attempt <= 4; attempt++)
            Assert.Equal(ReauthenticationOutcome.Refused, await ReauthenticateAsync(principal, "wrong-password", null));
        Assert.Equal(4, _audit.Entries.Count(e => e.ActionType == AuthenticationActions.SignInFailed));
        Assert.All(_audit.Entries, e => Assert.Equal((AuditingSignInManager.ReauthenticateStep, sid), (e.EventType, e.SessionId)));
        Assert.Null((await RowAsync(sid)).EndedUtc);

        Assert.Equal(ReauthenticationOutcome.SessionEnded, await ReauthenticateAsync(principal, "wrong-password", null));

        var row = await RowAsync(sid);
        Assert.Equal(SessionEndReasons.AccountLocked, row.EndReason);
        Assert.Single(_audit.Entries, e => e.ActionType == AuthenticationActions.LockedOut);
        Assert.Contains("locked out", Assert.Single(_audit.Entries, e => e.ActionType == AuthenticationActions.SessionRevoked).Message);
        Assert.Equal(SessionStatus.Refused, (await CheckAsync(principal)).Status);
        // Not by the right password either, now.
        Assert.Equal(ReauthenticationOutcome.SessionEnded, await ReauthenticateAsync(principal, Password, null));
    }

    [Fact]
    public async Task Wrong_codes_that_reach_the_lockout_end_the_session_too()
    {
        await CreateUserAsync("officer@example.com");
        var key = await EnrollAsync("officer@example.com");
        var principal = await SignInAsync("officer@example.com", key);
        var sid = SessionOf(principal);
        _clock.Now = Start + TimeSpan.FromMinutes(31);
        Assert.Equal(SessionStatus.Locked, (await CheckAsync(principal)).Status);

        for (var attempt = 1; attempt <= 4; attempt++)
            Assert.Equal(ReauthenticationOutcome.Refused, await ReauthenticateAsync(principal, Password, WrongCode(key)));
        Assert.Null((await RowAsync(sid)).EndedUtc);

        Assert.Equal(ReauthenticationOutcome.SessionEnded, await ReauthenticateAsync(principal, Password, WrongCode(key)));
        Assert.Equal(SessionEndReasons.AccountLocked, (await RowAsync(sid)).EndReason);
        Assert.Single(_audit.Entries, e => e.ActionType == AuthenticationActions.LockedOut && e.SessionId == sid);
    }

    [Fact]
    public async Task A_sessions_lock_and_unlock_rows_stay_in_its_sign_in_agency_after_a_switch()
    {
        // The owner's answer on #655: the sign-in agency's chain, whatever agency the session works in.
        var user = await CreateUserAsync("officer@example.com");
        var other = Guid.NewGuid();
        await AddAgenciesAsync(user, other);
        var principal = await SignInAsync("officer@example.com");
        var sid = SessionOf(principal);
        using (var request = CreateRequestScope(principal))
        {
            var switched = await request.ServiceProvider.GetRequiredService<ActiveAgencySwitcher>().SwitchAsync(principal, other, CancellationToken.None);
            Assert.Equal(ActiveAgencySwitchOutcome.Switched, switched.Outcome);
        }
        Assert.Equal(other, (await RowAsync(sid)).ActiveAgencyId);
        _limits.Idle = TimeSpan.FromMinutes(10);
        _audit.Clear();

        _clock.Now = Start + TimeSpan.FromMinutes(12);
        Assert.Equal(SessionStatus.Locked, (await CheckAsync(principal)).Status);
        Assert.Equal(ReauthenticationOutcome.Unlocked, await ReauthenticateAsync(principal, Password, null));
        _clock.Now += TimeSpan.FromMinutes(1);
        Assert.Equal(ReauthenticationOutcome.Reauthenticated, await ReauthenticateAsync(principal, Password, null));

        Assert.Equal(
            [AuthenticationActions.SessionLocked, AuthenticationActions.SessionUnlocked, AuthenticationActions.Reauthenticated],
            _audit.Entries.Select(e => e.ActionType));
        Assert.All(_audit.Entries, e => Assert.Equal((user.AgencyId, user.JurisdictionId, sid), (e.AgencyId!.Value, e.JurisdictionId!.Value, e.SessionId)));
    }

    [Fact]
    public async Task An_unlock_whose_row_cannot_be_written_does_not_happen()
    {
        await CreateUserAsync("officer@example.com");
        var principal = await SignInAsync("officer@example.com");
        var sid = SessionOf(principal);
        _limits.Idle = TimeSpan.FromMinutes(10);
        _clock.Now = Start + TimeSpan.FromMinutes(12);
        Assert.Equal(SessionStatus.Locked, (await CheckAsync(principal)).Status);
        _audit.Fail = e => e.ActionType == AuthenticationActions.SessionUnlocked ? new InvalidOperationException("database is locked") : null;

        await Assert.ThrowsAsync<AuditUnavailableException>(() => ReauthenticateAsync(principal, Password, null));

        Assert.NotNull((await RowAsync(sid)).LockedUtc);
        Assert.Equal(SessionStatus.Locked, (await CheckAsync(principal)).Status);
    }

    [Fact]
    public async Task A_session_locked_while_its_password_was_checked_is_unlocked_and_recorded_as_an_unlock()
    {
        await CreateUserAsync("officer@example.com");
        var principal = await SignInAsync("officer@example.com");
        var sid = SessionOf(principal);
        _clock.Now = Start + TimeSpan.FromMinutes(5);
        _audit.Clear();
        // Another request marks the lock between this one's decision ("open") and its update.
        _provider.GetRequiredService<RacingStore>().LockBeforeReauthentication = true;

        Assert.Equal(ReauthenticationOutcome.Unlocked, await ReauthenticateAsync(principal, Password, null));

        Assert.Null((await RowAsync(sid)).LockedUtc);
        Assert.Equal([AuthenticationActions.Reauthenticated, AuthenticationActions.SessionUnlocked],
            _audit.Entries.Select(e => e.ActionType));
    }

    [Fact]
    public async Task A_recovery_code_is_given_back_when_the_unlock_cannot_be_recorded()
    {
        await CreateUserAsync("officer@example.com");
        var key = await EnrollAsync("officer@example.com");
        var code = await RecoveryCodeAsync("officer@example.com");
        var principal = await SignInAsync("officer@example.com", key);
        _clock.Now = Start + TimeSpan.FromMinutes(45);
        Assert.Equal(SessionStatus.Locked, (await CheckAsync(principal)).Status);
        _audit.Fail = e => e.ActionType == AuthenticationActions.SessionUnlocked ? new InvalidOperationException("database is locked") : null;

        await Assert.ThrowsAsync<AuditUnavailableException>(() => ReauthenticateAsync(principal, Password, code));

        _audit.Fail = null;
        Assert.Equal(ReauthenticationOutcome.Unlocked, await ReauthenticateAsync(principal, Password, code));
    }

    [Fact]
    public async Task In_an_open_session_the_password_re_authenticates_with_its_own_row()
    {
        await CreateUserAsync("officer@example.com");
        var principal = await SignInAsync("officer@example.com");
        var sid = SessionOf(principal);
        _clock.Now = Start + TimeSpan.FromMinutes(5);
        _audit.Clear();

        Assert.Equal(ReauthenticationOutcome.Reauthenticated, await ReauthenticateAsync(principal, Password, null));

        Assert.Equal(_clock.Now.UtcDateTime, (await RowAsync(sid)).LastAuthenticatedUtc);
        var row = Assert.Single(_audit.Entries);
        Assert.Equal(AuthenticationActions.Reauthenticated, row.ActionType);
        Assert.Equal(sid, row.SessionId);
    }

    [Fact]
    public async Task A_demo_visitors_session_continues_without_a_password_while_the_demo_is_on()
    {
        await CreateUserAsync("visitor@example.com");
        var principal = await DemoSessionAsync("visitor@example.com");
        var sid = SessionOf(principal);
        _clock.Now = Start + TimeSpan.FromMinutes(40);
        var status = await StatusAsync(principal);
        Assert.True(status!.Demo);
        Assert.True(status.CanUnlock);
        Assert.False(status.UnlockNeedsCode);

        Assert.Equal(ReauthenticationOutcome.Unlocked, await ReauthenticateAsync(principal, null, null));
        Assert.Null((await RowAsync(sid)).LockedUtc);
        Assert.Equal("Session unlocked: a demo visitor chose Continue.",
            Assert.Single(_audit.Entries, e => e.ActionType == AuthenticationActions.SessionUnlocked).Message);

        // With the demo switched off a visitor's session cannot continue: it signs in again.
        _configuration["Demo:Enabled"] = "false";
        _clock.Now += TimeSpan.FromMinutes(40);
        Assert.False((await StatusAsync(principal))!.CanUnlock);
        Assert.Equal(ReauthenticationOutcome.CannotUnlock, await ReauthenticateAsync(principal, null, null));
        Assert.NotNull((await RowAsync(sid)).LockedUtc);
    }

    // ---- Where else the lock reaches ---------------------------------------------------------------------------------

    [Fact]
    public async Task The_sweeper_marks_an_idle_session_locked_with_its_one_row()
    {
        var user = await CreateUserAsync("officer@example.com");
        var principal = await SignInAsync("officer@example.com");
        var sid = SessionOf(principal);
        _audit.Clear();

        _clock.Now = Start + _limits.Idle - TimeSpan.FromSeconds(1);
        await SweepAsync();
        Assert.Null((await RowAsync(sid)).LockedUtc);

        _clock.Now = Start + _limits.Idle;
        await SweepAsync();
        await SweepAsync();
        Assert.Equal(_clock.Now.UtcDateTime, (await RowAsync(sid)).LockedUtc);
        var row = Assert.Single(_audit.Entries);
        Assert.Equal((AuthenticationActions.SessionLocked, nameof(UserSessionSweeper), sid, user.AgencyId),
            (row.ActionType, row.EventType, row.SessionId, row.AgencyId!.Value));

        // A request after it finds the lock and writes nothing more.
        Assert.Equal(SessionStatus.Locked, (await CheckAsync(principal)).Status);
        Assert.Single(_audit.Entries);
    }

    [Fact]
    public async Task The_gate_refuses_a_locked_browser_session_and_passes_work_with_no_browser()
    {
        await CreateUserAsync("officer@example.com");
        var principal = await SignInAsync("officer@example.com");

        Assert.Equal(SessionGateStatus.Open, (await GateAsync(principal)).Status);
        _clock.Now = Start + _limits.Idle;
        Assert.Equal(SessionGateStatus.Locked, (await GateAsync(principal)).Status);
        using (var scope = CreateRequestScope(principal))
        {
            await Assert.ThrowsAsync<SessionLockedException>(() => new SessionGate(new BrowserRequest(principal), scope.ServiceProvider).EnsureOpenAsync());
        }

        // A browser's user without a session id is refused as ended (D1); work no browser sent is not a session.
        var sidless = new ClaimsPrincipal(new ClaimsIdentity(principal.Claims.Where(c => c.Type != AuditClaims.SessionId), "test"));
        Assert.Equal(SessionGateStatus.Ended, (await GateAsync(sidless)).Status);
        Assert.Equal(SessionGateStatus.NoSession, (await GateAsync(null)).Status);
    }

    [Fact]
    public async Task A_locked_session_cannot_switch_agency_and_nothing_is_written()
    {
        var user = await CreateUserAsync("officer@example.com");
        var other = Guid.NewGuid();
        await AddAgenciesAsync(user, other);
        var principal = await SignInAsync("officer@example.com");
        _clock.Now = Start + _limits.Idle;
        _audit.Clear();

        using var request = CreateRequestScope(principal);
        var result = await request.ServiceProvider.GetRequiredService<ActiveAgencySwitcher>().SwitchAsync(principal, other, CancellationToken.None);

        Assert.Equal(ActiveAgencySwitchOutcome.SessionLocked, result.Outcome);
        Assert.Equal(user.AgencyId, result.Active.AgencyId);
        Assert.Null((await RowAsync(SessionOf(principal))).ActiveAgencyId);
        Assert.Empty(_audit.Entries);
    }

    // ---- Administrator changes (PR 7b, D19): the real session, its row and its password check --------------------------

    [Fact]
    public async Task An_administrators_change_asks_once_the_window_has_passed_and_the_password_opens_it_again()
    {
        await CreateUserAsync("admin@example.com");
        var principal = await SignInAsync("admin@example.com");

        Assert.True(await MayChangeAsync(principal));
        _clock.Now = Start + TimeSpan.FromMinutes(15);
        Assert.False(await MayChangeAsync(principal));
        // Using the application is not giving the password: activity moves the lock, never the window.
        Assert.True(await ActivityAsync(principal));
        Assert.False(await MayChangeAsync(principal));

        Assert.Equal(ReauthenticationOutcome.Refused, await ReauthenticateAsync(principal, "Wrong-Harbor-Lantern-7", null));
        Assert.False(await MayChangeAsync(principal));

        Assert.Equal(ReauthenticationOutcome.Reauthenticated, await ReauthenticateAsync(principal, Password, null));
        Assert.True(await MayChangeAsync(principal));
        _clock.Now += TimeSpan.FromMinutes(14);
        Assert.True(await MayChangeAsync(principal));
        _clock.Now += TimeSpan.FromMinutes(1);
        Assert.False(await MayChangeAsync(principal));
    }

    [Fact]
    public async Task With_a_window_of_zero_the_sign_in_does_not_count_and_each_password_covers_one_change()
    {
        _limits.Privileged = TimeSpan.Zero;
        await CreateUserAsync("admin@example.com");
        // A sign-in in two steps, a minute apart, is still the sign-in.
        var principal = await SignInAsync("admin@example.com");
        Assert.False(await MayChangeAsync(principal));

        _clock.Now = Start + TimeSpan.FromMinutes(1);
        Assert.Equal(ReauthenticationOutcome.Reauthenticated, await ReauthenticateAsync(principal, Password, null));
        Assert.True(await MayChangeAsync(principal));
        Assert.False(await MayChangeAsync(principal));

        _clock.Now = Start + TimeSpan.FromMinutes(2);
        Assert.Equal(ReauthenticationOutcome.Reauthenticated, await ReauthenticateAsync(principal, Password, null));
        Assert.True(await MayChangeAsync(principal));
        Assert.False(await MayChangeAsync(principal));
    }

    [Fact]
    public async Task Unlocking_a_session_counts_as_giving_the_password()
    {
        _limits.Idle = TimeSpan.FromMinutes(20);
        await CreateUserAsync("admin@example.com");
        var principal = await SignInAsync("admin@example.com");
        _clock.Now = Start + TimeSpan.FromMinutes(20);
        using (var scope = CreateRequestScope(principal))
            await Assert.ThrowsAsync<SessionLockedException>(() => Check(scope, principal).RunAsync(() => Task.FromResult(true)));

        Assert.Equal(ReauthenticationOutcome.Unlocked, await ReauthenticateAsync(principal, Password, null));

        Assert.True(await MayChangeAsync(principal));
    }

    [Fact]
    public async Task A_demo_visitors_session_confirms_with_continue()
    {
        // No demo role may administer anything as shipped; an administrator who gives visitors such a role must not strand them.
        _configuration["Demo:Enabled"] = "true";
        await CreateUserAsync("demo@example.com");
        var principal = await DemoSessionAsync("demo@example.com");
        _clock.Now = Start + TimeSpan.FromMinutes(15);
        Assert.False(await MayChangeAsync(principal));

        Assert.Equal(ReauthenticationOutcome.Reauthenticated, await ReauthenticateAsync(principal, null, null));

        Assert.True(await MayChangeAsync(principal));
    }

    // One for all, as the host's singleton is.
    private readonly ReauthenticationUses _uses = new();

    private PrivilegedFunctionCheck Check(IServiceScope scope, ClaimsPrincipal principal) =>
        new(new SessionGate(new BrowserRequest(principal), scope.ServiceProvider), _uses, _clock);

    /// <summary>Whether a privileged function of <paramref name="principal"/>'s session goes ahead now, or asks for the password.</summary>
    private async Task<bool> MayChangeAsync(ClaimsPrincipal principal)
    {
        using var scope = CreateRequestScope(principal);
        try
        {
            return await Check(scope, principal).RunAsync(() => Task.FromResult(true));
        }
        catch (ReauthenticationRequiredException)
        {
            return false;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>The user's own agency and <paramref name="other"/>, active in its jurisdiction, with the user a member of it.</summary>
    private async Task AddAgenciesAsync(ApplicationUser user, Guid other)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        db.Agencies.Add(Agency.CreateWithId(user.AgencyId, user.JurisdictionId, "Home Police", "HOM"));
        db.Agencies.Add(Agency.CreateWithId(other, user.JurisdictionId, "Bay Police", "BAY"));
        db.UserAgencies.Add(ApplicationUserAgency.Create(user.Id, other));
        await db.SaveChangesAsync();
    }

    private async Task<SessionGateResult> GateAsync(ClaimsPrincipal? principal)
    {
        using var scope = CreateRequestScope(principal);
        return await new SessionGate(new BrowserRequest(principal), scope.ServiceProvider).CheckAsync();
    }

    private async Task<SessionCheck> CheckAsync(ClaimsPrincipal principal)
    {
        using var scope = CreateRequestScope(principal);
        return await scope.ServiceProvider.GetRequiredService<SessionValidator>().CheckAsync(principal, "Test");
    }

    /// <summary>What <c>POST /api/v1/auth/session/activity</c> does: the check, then the conditional update.</summary>
    private async Task<bool> ActivityAsync(ClaimsPrincipal principal)
    {
        var check = await CheckAsync(principal);
        return check.Status == SessionStatus.Open
            && await _provider.GetRequiredService<ISessionStore>().RecordActivityAsync(SessionOf(principal), _clock.Now.UtcDateTime - check.IdleLock);
    }

    private async Task<SessionLockStatus?> StatusAsync(ClaimsPrincipal principal)
    {
        using var scope = CreateRequestScope(principal);
        return await scope.ServiceProvider.GetRequiredService<SessionReauthenticator>().StatusAsync(principal);
    }

    private async Task<ReauthenticationOutcome> ReauthenticateAsync(ClaimsPrincipal principal, string? password, string? code)
    {
        using var scope = CreateRequestScope(principal);
        return await scope.ServiceProvider.GetRequiredService<SessionReauthenticator>().ReauthenticateAsync(principal, password, code);
    }

    private Task SweepAsync() => new UserSessionSweeper(
        _provider.GetRequiredService<IServiceScopeFactory>(), _provider.GetRequiredService<ISessionStore>(), _limits, _clock,
        NullLogger<UserSessionSweeper>.Instance).SweepAsync();

    /// <summary>
    /// A six-digit code the authenticator does not show now or in the steps either side, which are accepted too: the
    /// first of four fixed codes that none of those three is.
    /// </summary>
    private static string WrongCode(string key)
    {
        var now = DateTimeOffset.UtcNow;
        var accepted = new[] { now.AddSeconds(-30), now, now.AddSeconds(30) }.Select(at => Totp.Code(key, at)).ToHashSet();
        return new[] { "000000", "111111", "222222", "333333" }.First(code => !accepted.Contains(code));
    }

    private static string SessionOf(ClaimsPrincipal principal) => principal.FindFirst(AuditClaims.SessionId)!.Value;

    private async Task<UserSession> RowAsync(string sessionId)
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AuthDbContext>().UserSessions.AsNoTracking().SingleAsync(s => s.Id == sessionId);
    }

    private async Task<int> AccessFailedCountAsync(string email)
    {
        using var scope = _provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return await users.GetAccessFailedCountAsync((await users.FindByEmailAsync(email))!);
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

    /// <summary>As if the last authenticator code of each account had been used a while ago.</summary>
    private async Task ForgetCodesAsync()
    {
        using var scope = _provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Users
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.LastAuthenticatorStep, (long?)null));
    }

    private async Task<string> RecoveryCodeAsync(string email)
    {
        using var scope = _provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return (await users.GenerateNewTwoFactorRecoveryCodesAsync((await users.FindByEmailAsync(email))!, 1))!.Single();
    }

    /// <summary>Signs in with the password, and the authenticator code when <paramref name="key"/> is given; the cookie's principal.</summary>
    private async Task<ClaimsPrincipal> SignInAsync(string email, string? key = null)
    {
        using (var scope = CreateRequestScope(null))
        {
            var result = await scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>()
                .PasswordSignInAsync(email, Password, isPersistent: false, lockoutOnFailure: true);
            Assert.True(key is null ? result.Succeeded : result.RequiresTwoFactor);
        }
        if (key is not null)
        {
            using var scope = CreateRequestScope(null);
            Assert.True((await scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>()
                .TwoFactorAuthenticatorSignInAsync(Totp.Next(key), false, false)).Succeeded);
        }
        return _auth.Principal(IdentityConstants.ApplicationScheme)!;
    }

    /// <summary>The demo button's sign-in: no password, its session's methods <c>demo</c>.</summary>
    private async Task<ClaimsPrincipal> DemoSessionAsync(string email)
    {
        using var scope = CreateRequestScope(null);
        var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
        var user = (await signIn.UserManager.FindByEmailAsync(email))!;
        await signIn.SignInWithClaimsAsync(user, isPersistent: true,
            [new Claim(ClaimTypes.AuthenticationMethod, AuditingSignInManager.DemoAuthenticationMethod)]);
        return _auth.Principal(IdentityConstants.ApplicationScheme)!;
    }

    private IServiceScope CreateRequestScope(ClaimsPrincipal? user)
    {
        var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext =
            new DefaultHttpContext { RequestServices = scope.ServiceProvider, User = user ?? new ClaimsPrincipal(new ClaimsIdentity()) };
        return scope;
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    /// <summary>The real store; when told, it marks the session locked just before a re-authentication's update, once.</summary>
    private sealed class RacingStore(SessionStore inner) : ISessionStore
    {
        public bool LockBeforeReauthentication { get; set; }

        public async Task<bool> ReauthenticatedAsync(
            string sessionId, string userId, DateTime? passwordOnlySinceUtc, bool onlyUnlocked = false, CancellationToken cancellationToken = default)
        {
            if (LockBeforeReauthentication)
            {
                LockBeforeReauthentication = false;
                Assert.True(await inner.LockAsync(sessionId, DateTime.MaxValue, cancellationToken));
            }
            return await inner.ReauthenticatedAsync(sessionId, userId, passwordOnlySinceUtc, onlyUnlocked, cancellationToken);
        }

        public Task<SessionState?> FindAsync(string sessionId, CancellationToken cancellationToken = default) => inner.FindAsync(sessionId, cancellationToken);
        public Task<SessionState?> ReadAsync(string sessionId, CancellationToken cancellationToken = default) => inner.ReadAsync(sessionId, cancellationToken);
        public Task CreateAsync(UserSession session, CancellationToken cancellationToken = default) => inner.CreateAsync(session, cancellationToken);
        public Task<bool> EndAsync(string sessionId, string reason, CancellationToken cancellationToken = default) => inner.EndAsync(sessionId, reason, cancellationToken);
        public Task<IReadOnlyList<SessionState>> EndUserSessionsAsync(string userId, string reason, string? exceptSessionId = null, CancellationToken cancellationToken = default) =>
            inner.EndUserSessionsAsync(userId, reason, exceptSessionId, cancellationToken);
        public Task<bool> AuthenticatedAsync(string sessionId, string methods, DateTime? authenticatedUtc, CancellationToken cancellationToken = default) =>
            inner.AuthenticatedAsync(sessionId, methods, authenticatedUtc, cancellationToken);
        public Task<bool> SetActiveAgencyAsync(string sessionId, string userId, Guid agencyId, Guid? expected, CancellationToken cancellationToken = default) =>
            inner.SetActiveAgencyAsync(sessionId, userId, agencyId, expected, cancellationToken);
        public Task<bool> ClearActiveAgencyAsync(string sessionId, string userId, Guid stale, CancellationToken cancellationToken = default) =>
            inner.ClearActiveAgencyAsync(sessionId, userId, stale, cancellationToken);
        public Task<bool> RecordActivityAsync(string sessionId, DateTime idleSinceUtc, CancellationToken cancellationToken = default) =>
            inner.RecordActivityAsync(sessionId, idleSinceUtc, cancellationToken);
        public Task<bool> LockAsync(string sessionId, DateTime idleSinceUtc, CancellationToken cancellationToken = default) =>
            inner.LockAsync(sessionId, idleSinceUtc, cancellationToken);
        public Task<IReadOnlyList<SessionState>> OpenSignedInBeforeAsync(DateTime signedInBeforeUtc, int max, string? afterId = null, CancellationToken cancellationToken = default) =>
            inner.OpenSignedInBeforeAsync(signedInBeforeUtc, max, afterId, cancellationToken);
        public Task<IReadOnlyList<SessionState>> UnlockedIdleSinceAsync(DateTime idleSinceUtc, int max, string? afterId = null, CancellationToken cancellationToken = default) =>
            inner.UnlockedIdleSinceAsync(idleSinceUtc, max, afterId, cancellationToken);
        public Task<int> DeleteEndedBeforeAsync(DateTime endedBeforeUtc, CancellationToken cancellationToken = default) =>
            inner.DeleteEndedBeforeAsync(endedBeforeUtc, cancellationToken);
    }

    /// <summary>The user a browser's request carries, or none (work no browser sent).</summary>
    private sealed class BrowserRequest(ClaimsPrincipal? user) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => false;

        public bool IsDemoUser => false;

        public ClaimsPrincipal? BrowserUser => user;
    }

    /// <summary>The idle limit an agency setting gives (30 minutes by default), changed by the test; the absolute limit is 12 hours.</summary>
    private sealed class IdleLimits : ISessionLimits
    {
        public TimeSpan Idle { get; set; } = TimeSpan.FromMinutes(30);

        /// <summary>The window for administrator changes (PR 7b).</summary>
        public TimeSpan Privileged { get; set; } = DefaultSessionLimits.PrivilegedWindow;

        public Task<TimeSpan> AbsoluteLimitAsync(IReadOnlyCollection<AgencyInRegion> agencies, CancellationToken cancellationToken = default) =>
            Task.FromResult(TimeSpan.FromHours(12));

        public Task<TimeSpan> IdleLockAsync(IReadOnlyCollection<AgencyInRegion> agencies, CancellationToken cancellationToken = default) =>
            Task.FromResult(Idle);

        public Task<TimeSpan> PrivilegedWindowAsync(IReadOnlyCollection<AgencyInRegion> agencies, CancellationToken cancellationToken = default) =>
            Task.FromResult(Privileged);
    }

    private sealed class MovableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Keeps the last ticket signed in per scheme, standing in for the browser's cookies.</summary>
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
