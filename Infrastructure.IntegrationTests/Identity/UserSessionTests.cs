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
using Modules.Records.Application.Lookups;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Lookups;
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
    private const string Password = "Amber-Harbor-Lantern-7";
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
        services.AddSingleton<LookupHold>();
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

        Assert.True((await WithRequestAsync(null, s => s.TwoFactorAuthenticatorSignInAsync(Totp.Next(key), false, false))).Succeeded);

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
        // The page that enrolls one asks for no password, so it is no re-authentication (PR 7b, D19): it would open the
        // administrator's changes to whoever sits down at an unlocked session.
        Assert.Equal(Start.UtcDateTime, row.LastAuthenticatedUtc);
        Assert.Equal(Start.UtcDateTime, row.SignedInUtc);
    }

    [Fact]
    public async Task Resetting_the_authenticator_keeps_the_session_and_drops_the_factor()
    {
        await CreateUserAsync("officer@example.com");
        var key = await EnrollAsync("officer@example.com");
        await PasswordSignInAsync("officer@example.com");
        Assert.True((await WithRequestAsync(null, s => s.TwoFactorAuthenticatorSignInAsync(Totp.Next(key), false, false))).Succeeded);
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

    [Fact]
    public async Task A_sessions_agency_is_stored_only_on_its_own_open_row_and_the_stores_copy_follows_at_once()
    {
        var user = await CreateUserAsync("officer@example.com");
        var other = await CreateUserAsync("clerk@example.com");
        await PasswordSignInAsync("officer@example.com");
        var sid = SessionOf(Cookie())!;
        var agency = Guid.Parse("3f1e2d4c-5b6a-4987-a6b5-c4d3e2f1a0b9");
        Assert.Null((await _store.FindAsync(sid))!.ActiveAgencyId); // now in this process's copy

        // Classic B0, D6: one conditional update of the open row of that user, and the cached copy goes with it.
        Assert.True(await _store.SetActiveAgencyAsync(sid, user.Id, agency, expected: null));
        Assert.Equal(agency, (await _store.FindAsync(sid))!.ActiveAgencyId);
        Assert.Equal(agency, (await RowAsync(sid)).ActiveAgencyId);

        // Another account's session id moves nothing (D7, case 7), nor does an empty agency.
        Assert.False(await _store.SetActiveAgencyAsync(sid, other.Id, Guid.NewGuid(), expected: agency));
        Assert.False(await _store.SetActiveAgencyAsync(sid, user.Id, Guid.Empty, expected: agency));
        // Nor a switch that read another choice than the row holds now: one made meanwhile is never overwritten.
        Assert.False(await _store.SetActiveAgencyAsync(sid, user.Id, Guid.NewGuid(), expected: null));
        Assert.False(await _store.SetActiveAgencyAsync(sid, user.Id, Guid.NewGuid(), expected: Guid.NewGuid()));
        Assert.Equal(agency, (await RowAsync(sid)).ActiveAgencyId);

        // A reset (D5) happens once, and only while the row still holds the stale value.
        Assert.False(await _store.ClearActiveAgencyAsync(sid, user.Id, Guid.NewGuid()));
        Assert.False(await _store.ClearActiveAgencyAsync(sid, other.Id, agency));
        Assert.True(await _store.ClearActiveAgencyAsync(sid, user.Id, agency));
        Assert.False(await _store.ClearActiveAgencyAsync(sid, user.Id, agency));
        Assert.Null((await _store.FindAsync(sid))!.ActiveAgencyId);

        // An ended session cannot be switched or reset.
        Assert.True(await _store.SetActiveAgencyAsync(sid, user.Id, agency, expected: null));
        Assert.True(await _store.EndAsync(sid, SessionEndReasons.SignOut));
        Assert.False(await _store.SetActiveAgencyAsync(sid, user.Id, Guid.NewGuid(), expected: agency));
        Assert.False(await _store.ClearActiveAgencyAsync(sid, user.Id, agency));
        Assert.Equal(agency, (await RowAsync(sid)).ActiveAgencyId);
        // The uncached read sees the row as it is.
        Assert.True((await _store.ReadAsync(sid))!.Ended);
    }

    /// <summary>The state system's answers that this host holds go at the session's end and at its switch of agency, not at a later pass of anything (roadmap 1G.1, D12).</summary>
    [Fact]
    public async Task A_session_that_ends_or_works_elsewhere_lets_go_of_the_state_systems_answers_at_once()
    {
        var user = await CreateUserAsync("officer@example.com");
        await PasswordSignInAsync("officer@example.com");
        var sid = SessionOf(Cookie())!;
        await PasswordSignInAsync("officer@example.com");
        var other = SessionOf(Cookie())!;
        Assert.NotEqual(sid, other);
        var hold = _provider.GetRequiredService<LookupHold>();
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        var me = Guid.Parse(user.Id);

        Assert.True(await _store.SetActiveAgencyAsync(sid, user.Id, first, expected: null));
        var (here, elsewhere) = (Held(sid, first), Held(other, first));
        // Not one's own session, or a switch that did not happen.
        Assert.False(await _store.SetActiveAgencyAsync(sid, user.Id, second, expected: Guid.NewGuid()));
        Assert.False(here.Dropped);
        Assert.True(await _store.SetActiveAgencyAsync(sid, user.Id, second, expected: first));
        Assert.Equal((true, false), (here.Dropped, elsewhere.Dropped));

        var after = Held(sid, second);
        Assert.True(await _store.ClearActiveAgencyAsync(sid, user.Id, second));
        Assert.Equal((true, false), (after.Dropped, elsewhere.Dropped));

        after = Held(sid, first);
        await _store.EndUserSessionsAsync(user.Id, SessionEndReasons.SignOut, exceptSessionId: other);
        Assert.Equal((true, false), (after.Dropped, elsewhere.Dropped));
        Assert.True(await _store.EndAsync(other, SessionEndReasons.SignOut));
        Assert.True(elsewhere.Dropped);

        HeldLookup Held(string session, Guid agency)
        {
            var held = new HeldLookup(Guid.NewGuid(), user.JurisdictionId, new LookupOwner(me, session, agency), LookupKind.Vehicle, StateProfile.Texas, Start.UtcDateTime,
                TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(15), [new LookupSourceName("national", "NCIC")]);
            Assert.True(hold.TryTake(held));
            return held;
        }
    }

    [Fact]
    public async Task A_new_session_starts_in_no_chosen_agency_and_the_state_says_where_it_may_work()
    {
        var user = await CreateUserAsync("officer@example.com");
        var inactive = Guid.NewGuid();
        var elsewhere = Guid.NewGuid();
        var elsewhereRegion = Guid.NewGuid();
        var member = Guid.NewGuid();
        await AddAgenciesAsync(user,
            (user.AgencyId, user.JurisdictionId, "home Police", true),
            (member, user.JurisdictionId, "Bay Police", true),
            (inactive, user.JurisdictionId, "Aspen Police", false),
            (elsewhere, elsewhereRegion, "Apex Police", true));
        await PasswordSignInAsync("officer@example.com");

        var state = (await _store.FindAsync(SessionOf(Cookie())!))!;
        Assert.Null(state.ActiveAgencyId);
        Assert.Equal(user.AgencyId, state.HomeAgencyId);
        // Active and in the account's jurisdiction, by name ignoring case; the timer still counts every agency (1.5 D8).
        Assert.Equal([member, user.AgencyId], state.UsableAgencies.Select(a => a.Id));
        Assert.Equal(new[] { user.AgencyId, member, inactive, elsewhere }.Order(), state.LimitedBy.Select(a => a.AgencyId).Order());
        // Each with its own region (roadmap 3.11, D8): the one elsewhere is limited by its region, not by the account's.
        Assert.Equal([(elsewhere, elsewhereRegion)], state.LimitedBy.Where(a => a.JurisdictionId != user.JurisdictionId).Select(a => (a.AgencyId, a.JurisdictionId)));
        Assert.Equal(user.AgencyId, ActiveAgency.Resolve(state));
    }

    /// <summary>
    /// Roadmap 3.11 PR 5 (D9): the store says whose limits a session keeps to. A jurisdiction administrator, in no agency, has
    /// the region's own; an account with no region either (a Super user) has none, which is the product's.
    /// </summary>
    [Fact]
    public async Task An_account_in_no_agency_is_limited_by_its_region_and_one_in_neither_by_the_product()
    {
        var region = Guid.NewGuid();
        await CreateUserAsync("region@example.com", region, Guid.Empty);
        await PasswordSignInAsync("region@example.com");
        Assert.Equal([new AgencyInRegion(region, Guid.Empty)], (await _store.FindAsync(SessionOf(Cookie())!))!.LimitedBy);

        await CreateUserAsync("super@example.com", Guid.Empty, Guid.Empty);
        await PasswordSignInAsync("super@example.com");
        Assert.Empty((await _store.FindAsync(SessionOf(Cookie())!))!.LimitedBy);
    }

    [Fact]
    public async Task A_switch_that_cannot_be_recorded_in_both_agencies_leaves_the_session_where_it_was_and_says_so()
    {
        var user = await CreateUserAsync("officer@example.com");
        var other = Guid.NewGuid();
        var third = Guid.NewGuid();
        await AddAgenciesAsync(user, (user.AgencyId, user.JurisdictionId, "Home Police", true), (other, user.JurisdictionId, "Bay Police", true),
            (third, user.JurisdictionId, "Cove Police", true));
        await PasswordSignInAsync("officer@example.com");
        var principal = Cookie()!;
        var sid = SessionOf(principal)!;
        using var scope = CreateRequestScope(principal);
        var switcher = scope.ServiceProvider.GetRequiredService<ActiveAgencySwitcher>();
        _audit.Clear();

        // The row in the agency entered fails after the one in the agency left was written: nothing moves (D8), and the
        // agency left is told the move it was told of did not happen.
        _audit.Fail = e => e.ActionType == AuthenticationActions.ActiveAgencyChanged && e.AgencyId == other
            ? new InvalidOperationException("database is locked")
            : null;
        await Assert.ThrowsAsync<AuditUnavailableException>(() => switcher.SwitchAsync(principal, other, CancellationToken.None));
        Assert.Null((await RowAsync(sid)).ActiveAgencyId);
        Assert.Equal(
            [(AuthenticationActions.ActiveAgencyChanged, user.AgencyId), (AuthenticationActions.ActiveAgencyNotChanged, user.AgencyId)],
            _audit.Entries.Select(e => (e.ActionType, e.AgencyId!.Value)));
        Assert.StartsWith("The switch of agency did not take effect", _audit.Entries[1].Message);

        // The accounts database fails at the update, after both rows: both agencies are told it may not have happened.
        _audit.Fail = null;
        _audit.Clear();
        _store.FailSetActiveAgency = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => switcher.SwitchAsync(principal, other, CancellationToken.None));
        _store.FailSetActiveAgency = false;
        Assert.Null((await RowAsync(sid)).ActiveAgencyId);
        Assert.Equal(new[] { user.AgencyId, other }.Order(), _audit.Entries
            .Where(e => e.Message == "The switch of agency did not take effect: the session could not be updated.")
            .Select(e => e.AgencyId!.Value).Order());

        _audit.Clear();
        var result = await switcher.SwitchAsync(principal, other, CancellationToken.None);
        Assert.Equal(ActiveAgencySwitchOutcome.Switched, result.Outcome);
        Assert.Equal(other, (await RowAsync(sid)).ActiveAgencyId);
        Assert.Equal(new[] { user.AgencyId, other }.Order(), _audit.Entries.Select(e => e.AgencyId!.Value).Order());
        Assert.All(_audit.Entries, e => Assert.Equal(sid, e.SessionId));
        // The rows name where the session was and where it went, read from the row, not from a cached copy.
        Assert.All(_audit.Entries, e => Assert.Contains($"\"fromAgencyId\":\"{user.AgencyId}\"", e.Payload));

        // A switch made meanwhile (another process, another tab) between this one's read and its update: this one does not
        // overwrite it, and both agencies it wrote to are told it did not take effect.
        _audit.Clear();
        var meanwhile = new ActiveAgencySwitcher(new MovingStore(_store, sid, user.Id, third),
            scope.ServiceProvider.GetRequiredService<SignInAuditRecorder>(), _provider.GetRequiredService<IServiceScopeFactory>(), _limits, _clock);
        var raced = await meanwhile.SwitchAsync(principal, user.AgencyId, CancellationToken.None);
        Assert.Equal(ActiveAgencySwitchOutcome.ChangedMeanwhile, raced.Outcome);
        Assert.Equal(third, raced.Active.AgencyId);
        Assert.Equal(third, (await RowAsync(sid)).ActiveAgencyId);
        Assert.Equal(2, _audit.Entries.Count(e => e.ActionType == AuthenticationActions.ActiveAgencyNotChanged));
        Assert.Equal(new[] { user.AgencyId, other }.Order(),
            _audit.Entries.Where(e => e.ActionType == AuthenticationActions.ActiveAgencyNotChanged).Select(e => e.AgencyId!.Value).Order());

        // Two requests for the same agency at once (a double click, two tabs): the one whose update loses answers as if it
        // had come second, and says its own rows did not take effect.
        Assert.True(await _store.SetActiveAgencyAsync(sid, user.Id, user.AgencyId, expected: third));
        _audit.Clear();
        var twice = new ActiveAgencySwitcher(new MovingStore(_store, sid, user.Id, third),
            scope.ServiceProvider.GetRequiredService<SignInAuditRecorder>(), _provider.GetRequiredService<IServiceScopeFactory>(), _limits, _clock);
        var same = await twice.SwitchAsync(principal, third, CancellationToken.None);
        Assert.Equal(ActiveAgencySwitchOutcome.AlreadyActive, same.Outcome);
        Assert.Equal(third, same.Active.AgencyId);
        Assert.Equal(third, (await RowAsync(sid)).ActiveAgencyId);
        Assert.All(_audit.Entries.Where(e => e.ActionType == AuthenticationActions.ActiveAgencyNotChanged),
            e => Assert.Equal("The switch of agency did not take effect: another request had already moved the session there.", e.Message));
        Assert.Equal(2, _audit.Entries.Count(e => e.ActionType == AuthenticationActions.ActiveAgencyNotChanged));

        // Ending the session's membership of the agency it is in sends the next request home, with one row (D5).
        Assert.True(await _store.SetActiveAgencyAsync(sid, user.Id, other, expected: third));
        _audit.Clear();
        using (var accounts = _provider.CreateScope())
        {
            var db = accounts.ServiceProvider.GetRequiredService<AuthDbContext>();
            await db.UserAgencies.Where(m => m.AgencyId == other).ExecuteDeleteAsync();
        }
        Assert.False(await _store.ClearActiveAgencyAsync(sid, user.Id, Guid.NewGuid())); // drops the cached copy
        var state = (await _store.FindAsync(sid))!;
        Assert.Equal(user.AgencyId, (await switcher.ResolveAsync(principal, state, "Test"))!.AgencyId);
        Assert.Equal(user.AgencyId, (await switcher.ResolveAsync(principal, state, "Test"))!.AgencyId); // the same stale read again
        Assert.Null((await RowAsync(sid)).ActiveAgencyId);
        var reset = Assert.Single(_audit.Entries);
        Assert.Equal(AuthenticationActions.ActiveAgencyReset, reset.ActionType);
        Assert.Equal(user.AgencyId, reset.AgencyId);
    }

    /// <summary>The real store, where another switch moves the session to <paramref name="elsewhere"/> just after a read.</summary>
    private sealed class MovingStore(ISessionStore inner, string sessionId, string userId, Guid elsewhere) : ISessionStore
    {
        public Task<SessionState?> FindAsync(string id, CancellationToken cancellationToken = default) => inner.FindAsync(id, cancellationToken);

        public async Task<SessionState?> ReadAsync(string id, CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadAsync(id, cancellationToken);
            if (read is not null && id == sessionId && read.ActiveAgencyId != elsewhere)
                Assert.True(await inner.SetActiveAgencyAsync(sessionId, userId, elsewhere, read.ActiveAgencyId, cancellationToken));
            return read;
        }

        public Task CreateAsync(UserSession session, CancellationToken cancellationToken = default) => inner.CreateAsync(session, cancellationToken);
        public Task<bool> EndAsync(string id, string reason, CancellationToken cancellationToken = default) => inner.EndAsync(id, reason, cancellationToken);
        public Task<IReadOnlyList<SessionState>> EndUserSessionsAsync(string userId, string reason, string? exceptSessionId = null, CancellationToken cancellationToken = default) =>
            inner.EndUserSessionsAsync(userId, reason, exceptSessionId, cancellationToken);
        public Task<bool> AuthenticatedAsync(string id, string methods, DateTime? at, CancellationToken cancellationToken = default) =>
            inner.AuthenticatedAsync(id, methods, at, cancellationToken);
        public Task<bool> SetActiveAgencyAsync(string id, string user, Guid agency, Guid? expected, CancellationToken cancellationToken = default) =>
            inner.SetActiveAgencyAsync(id, user, agency, expected, cancellationToken);
        public Task<bool> ClearActiveAgencyAsync(string id, string user, Guid stale, CancellationToken cancellationToken = default) =>
            inner.ClearActiveAgencyAsync(id, user, stale, cancellationToken);
        public Task<IReadOnlyList<SessionState>> OpenSignedInBeforeAsync(DateTime before, int max, string? afterId = null, CancellationToken cancellationToken = default) =>
            inner.OpenSignedInBeforeAsync(before, max, afterId, cancellationToken);
        public Task<int> DeleteEndedBeforeAsync(DateTime before, CancellationToken cancellationToken = default) =>
            inner.DeleteEndedBeforeAsync(before, cancellationToken);
        public Task<bool> RecordActivityAsync(string id, DateTime idleSince, CancellationToken cancellationToken = default) =>
            inner.RecordActivityAsync(id, idleSince, cancellationToken);
        public Task<bool> LockAsync(string id, DateTime idleSince, CancellationToken cancellationToken = default) =>
            inner.LockAsync(id, idleSince, cancellationToken);
        public Task<bool> ReauthenticatedAsync(string id, string user, DateTime? passwordOnlySince, bool onlyUnlocked = false, CancellationToken cancellationToken = default) =>
            inner.ReauthenticatedAsync(id, user, passwordOnlySince, onlyUnlocked, cancellationToken);
        public Task<IReadOnlyList<SessionState>> UnlockedIdleSinceAsync(DateTime idleSince, int max, string? afterId = null, CancellationToken cancellationToken = default) =>
            inner.UnlockedIdleSinceAsync(idleSince, max, afterId, cancellationToken);
    }

    /// <summary>The accounts database's agencies, and <paramref name="user"/>'s memberships of each but its own.</summary>
    private async Task AddAgenciesAsync(ApplicationUser user, params (Guid Id, Guid Jurisdiction, string Name, bool Active)[] agencies)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        foreach (var (id, jurisdiction, name, active) in agencies)
        {
            var agency = Shared.Infrastructure.Identity.Agency.CreateWithId(id, jurisdiction, name, name[..3].ToUpperInvariant());
            agency.SetActive(active);
            db.Agencies.Add(agency);
            if (id != user.AgencyId)
                db.UserAgencies.Add(ApplicationUserAgency.Create(user.Id, id));
        }
        await db.SaveChangesAsync();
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

    private async Task<ApplicationUser> CreateUserAsync(string email, Guid? jurisdiction = null, Guid? agency = null)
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
            JurisdictionId = jurisdiction ?? Guid.NewGuid(),
            AgencyId = agency ?? Guid.NewGuid(),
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

    [Fact]
    public async Task A_stamp_checks_renewal_keeps_the_tickets_expiry_so_it_never_slides()
    {
        // D3 (roadmap 1.5 PR 3a): the stamp check asks the cookie handler to renew the ticket each minute; with sliding off it
        // restarts the ticket's clock at the renewal, so the handler's new expiry (now plus expiry less issue) is the old one.
        await CreateUserAsync("officer@example.com");
        await PasswordSignInAsync("officer@example.com");
        var signedIn = Cookie()!;
        _clock.Now += TimeSpan.FromHours(3);

        var (context, expires) = await StampCheckAsync(signedIn);

        Assert.True(context.ShouldRenew);
        Assert.False(context.Options.SlidingExpiration);
        var renewedExpiry = _clock.Now + (context.Properties.ExpiresUtc!.Value - context.Properties.IssuedUtc!.Value);
        Assert.Equal(expires, renewedExpiry);
    }

    /// <summary>The stamp check on a 12-hour ticket issued at the session's sign-in; the context and the ticket's expiry.</summary>
    private async Task<(CookieValidatePrincipalContext Context, DateTimeOffset Expires)> StampCheckAsync(ClaimsPrincipal principal)
    {
        using var scope = CreateRequestScope(null);
        var httpContext = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext!;
        var scheme = await scope.ServiceProvider.GetRequiredService<IAuthenticationSchemeProvider>()
            .GetSchemeAsync(IdentityConstants.ApplicationScheme);
        var cookieOptions = scope.ServiceProvider
            .GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(IdentityConstants.ApplicationScheme);
        var expires = Start + cookieOptions.ExpireTimeSpan;
        var properties = new AuthenticationProperties { IssuedUtc = Start, ExpiresUtc = expires };
        var context = new CookieValidatePrincipalContext(
            httpContext, scheme!, cookieOptions, new AuthenticationTicket(principal, properties, IdentityConstants.ApplicationScheme));
        await cookieOptions.Events.ValidatePrincipal(context);
        return (context, expires);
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

        public Task<TimeSpan> AbsoluteLimitAsync(IReadOnlyCollection<AgencyInRegion> agencies, CancellationToken cancellationToken = default) =>
            Task.FromResult(TimeSpan.FromHours(Hours));

        /// <summary>
        /// Longer than any test here runs between requests, so PR 2's tests, which move the clock by hours, see no idle lock;
        /// the idle lock's own tests (<c>SessionIdleLockTests</c>) use the real limits.
        /// </summary>
        public TimeSpan IdleLock { get; set; } = TimeSpan.FromDays(1);

        public Task<TimeSpan> IdleLockAsync(IReadOnlyCollection<AgencyInRegion> agencies, CancellationToken cancellationToken = default) =>
            Task.FromResult(IdleLock);

        public Task<TimeSpan> PrivilegedWindowAsync(IReadOnlyCollection<AgencyInRegion> agencies, CancellationToken cancellationToken = default) =>
            Task.FromResult(DefaultSessionLimits.PrivilegedWindow);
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
        public Task<IReadOnlyList<SessionState>> EndUserSessionsAsync(string userId, string reason, string? exceptSessionId = null, CancellationToken cancellationToken = default) =>
            inner.EndUserSessionsAsync(userId, reason, exceptSessionId, cancellationToken);

        public Task<bool> AuthenticatedAsync(string sessionId, string methods, DateTime? authenticatedUtc, CancellationToken cancellationToken = default) =>
            inner.AuthenticatedAsync(sessionId, methods, authenticatedUtc, cancellationToken);

        public Task<SessionState?> ReadAsync(string sessionId, CancellationToken cancellationToken = default) =>
            inner.ReadAsync(sessionId, cancellationToken);

        public bool FailSetActiveAgency { get; set; }

        public Task<bool> SetActiveAgencyAsync(
            string sessionId, string userId, Guid agencyId, Guid? expected, CancellationToken cancellationToken = default) =>
            FailSetActiveAgency
                ? throw new InvalidOperationException("database is locked")
                : inner.SetActiveAgencyAsync(sessionId, userId, agencyId, expected, cancellationToken);

        public Task<bool> ClearActiveAgencyAsync(string sessionId, string userId, Guid stale, CancellationToken cancellationToken = default) =>
            inner.ClearActiveAgencyAsync(sessionId, userId, stale, cancellationToken);

        public Task<IReadOnlyList<SessionState>> OpenSignedInBeforeAsync(
            DateTime signedInBeforeUtc, int max, string? afterId = null, CancellationToken cancellationToken = default) =>
            inner.OpenSignedInBeforeAsync(signedInBeforeUtc, max, afterId, cancellationToken);

        public Task<int> DeleteEndedBeforeAsync(DateTime endedBeforeUtc, CancellationToken cancellationToken = default) =>
            inner.DeleteEndedBeforeAsync(endedBeforeUtc, cancellationToken);

        public Task<bool> RecordActivityAsync(string sessionId, DateTime idleSinceUtc, CancellationToken cancellationToken = default) =>
            inner.RecordActivityAsync(sessionId, idleSinceUtc, cancellationToken);

        public Task<bool> LockAsync(string sessionId, DateTime idleSinceUtc, CancellationToken cancellationToken = default) =>
            inner.LockAsync(sessionId, idleSinceUtc, cancellationToken);

        public Task<bool> ReauthenticatedAsync(
            string sessionId, string userId, DateTime? passwordOnlySinceUtc, bool onlyUnlocked = false, CancellationToken cancellationToken = default) =>
            inner.ReauthenticatedAsync(sessionId, userId, passwordOnlySinceUtc, onlyUnlocked, cancellationToken);

        public Task<IReadOnlyList<SessionState>> UnlockedIdleSinceAsync(
            DateTime idleSinceUtc, int max, string? afterId = null, CancellationToken cancellationToken = default) =>
            inner.UnlockedIdleSinceAsync(idleSinceUtc, max, afterId, cancellationToken);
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

        Assert.Equal(TimeSpan.FromHours(4), await limits.AbsoluteLimitAsync(Of(AgencyA, AgencyB, AgencyC)));
        Assert.Equal(TimeSpan.FromHours(8), await limits.AbsoluteLimitAsync(Of(AgencyA, AgencyC)));
        Assert.Equal(TimeSpan.FromHours(12), await limits.AbsoluteLimitAsync(Of(AgencyC)));
        // An account in no agency (Super) gets the default.
        Assert.Equal(TimeSpan.FromHours(12), await limits.AbsoluteLimitAsync([]));
    }

    [Fact]
    public async Task A_stored_value_past_the_policys_bound_is_not_used()
    {
        await SetAsync(AgencyA, "24");
        var limits = new AgencySessionLimits(_provider.GetRequiredService<IServiceScopeFactory>(), _clock);

        Assert.Equal(TimeSpan.FromHours(12), await limits.AbsoluteLimitAsync(Of(AgencyA)));
    }

    [Fact]
    public async Task A_change_reaches_open_sessions_within_a_minute()
    {
        await SetAsync(AgencyA, "8");
        var limits = new AgencySessionLimits(_provider.GetRequiredService<IServiceScopeFactory>(), _clock);
        Assert.Equal(TimeSpan.FromHours(8), await limits.AbsoluteLimitAsync(Of(AgencyA)));

        await SetAsync(AgencyA, "2");
        _clock.Now += AgencySessionLimits.CacheLifetime;

        Assert.Equal(TimeSpan.FromHours(2), await limits.AbsoluteLimitAsync(Of(AgencyA)));
    }

    [Fact]
    public async Task The_idle_lock_is_the_strictest_agencys_beside_the_limit_and_bounded_by_the_policy()
    {
        // Roadmap 1.5 PR 3a (D5, D8): read with the absolute limit, each from its own setting.
        await SetAsync(AgencyA, "15", ConfigurationKeys.SessionIdleLockMinutes);
        await SetAsync(AgencyB, "10", ConfigurationKeys.SessionIdleLockMinutes);
        await SetAsync(AgencyC, "45", ConfigurationKeys.SessionIdleLockMinutes);
        await SetAsync(AgencyA, "6");
        var limits = new AgencySessionLimits(_provider.GetRequiredService<IServiceScopeFactory>(), _clock);

        Assert.Equal(TimeSpan.FromMinutes(10), await limits.IdleLockAsync(Of(AgencyA, AgencyB, AgencyC)));
        Assert.Equal(TimeSpan.FromMinutes(15), await limits.IdleLockAsync(Of(AgencyA)));
        // 45 is past the CJIS 30 minutes, so it is not used: the default is.
        Assert.Equal(TimeSpan.FromMinutes(30), await limits.IdleLockAsync(Of(AgencyC)));
        Assert.Equal(TimeSpan.FromMinutes(30), await limits.IdleLockAsync([]));
        Assert.Equal(TimeSpan.FromHours(6), await limits.AbsoluteLimitAsync(Of(AgencyA, AgencyB)));
    }

    [Fact]
    public async Task The_window_for_administrator_changes_is_the_strictest_agencys_and_zero_is_the_strictest()
    {
        // Roadmap 1.5 PR 7b (D8, D19).
        const string key = ConfigurationKeys.PrivilegedReauthenticationMinutes;
        await SetAsync(AgencyA, "10", key);
        await SetAsync(AgencyB, "0", key);
        await SetAsync(AgencyC, "60", key);
        var limits = new AgencySessionLimits(_provider.GetRequiredService<IServiceScopeFactory>(), _clock);

        Assert.Equal(TimeSpan.FromMinutes(10), await limits.PrivilegedWindowAsync(Of(AgencyA, AgencyC)));
        Assert.Equal(TimeSpan.Zero, await limits.PrivilegedWindowAsync(Of(AgencyA, AgencyB, AgencyC)));
        // 60 is past the longest, so it is not used: the default is. Somebody in no agency (Super) gets the default too.
        Assert.Equal(TimeSpan.FromMinutes(15), await limits.PrivilegedWindowAsync(Of(AgencyC)));
        Assert.Equal(TimeSpan.FromMinutes(15), await limits.PrivilegedWindowAsync([]));
    }

    /// <summary>
    /// Roadmap 3.11 PR 5 (D8): a region's limit is what its agencies start from, one with nothing stored included; locked, a
    /// looser agency's own is put aside and a stricter one's stays. A jurisdiction administrator, in no agency, is held to the
    /// region's; an account in neither, and another region's, are not. The limits never pass the product's bound.
    /// </summary>
    [Fact]
    public async Task A_regions_limit_reaches_its_agencies_and_its_administrators_and_nobody_else()
    {
        var elsewhere = new AgencyInRegion(Guid.NewGuid(), AgencyC);
        var administrator = new AgencyInRegion(Jurisdiction, Guid.Empty);
        const string key = ConfigurationKeys.SessionIdleLockMinutes;
        await SetAsync(AgencyA, "10", key);
        await SetAsync(AgencyB, "25", key);
        // A row stored for no agency (by hand) is nobody's choice.
        await SetAsync(Guid.Empty, "30", key);

        foreach (var (locked, looser) in new[] { (false, 25), (true, 15) })
        {
            await SetRegionAsync(key, "15", locked);
            var limits = new AgencySessionLimits(_provider.GetRequiredService<IServiceScopeFactory>(), _clock);
            Assert.Equal(10, await IdleAsync(limits, Of(AgencyA)));
            Assert.Equal(looser, await IdleAsync(limits, Of(AgencyB)));
            Assert.Equal(15, await IdleAsync(limits, Of(AgencyC)));
            Assert.Equal(15, await IdleAsync(limits, Of(AgencyB, AgencyC)));
            Assert.Equal(15, await IdleAsync(limits, [administrator]));
            Assert.Equal(30, await IdleAsync(limits, [elsewhere]));
            Assert.Equal(30, await IdleAsync(limits, []));
            // The other limit has no region value.
            Assert.Equal(TimeSpan.FromHours(12), await limits.AbsoluteLimitAsync(Of(AgencyC)));
        }

        // One stored by hand past the policy's bound is not used, lock and all.
        await SetRegionAsync(key, "90", locked: true);
        var refused = new AgencySessionLimits(_provider.GetRequiredService<IServiceScopeFactory>(), _clock);
        Assert.Equal((25, 30, 30), (await IdleAsync(refused, Of(AgencyB)), await IdleAsync(refused, Of(AgencyC)), await IdleAsync(refused, [administrator])));

        static async Task<int> IdleAsync(AgencySessionLimits limits, IReadOnlyCollection<AgencyInRegion> agencies) =>
            (int)(await limits.IdleLockAsync(agencies)).TotalMinutes;
    }

    private static AgencyInRegion[] Of(params Guid[] agencies) => [.. agencies.Select(a => new AgencyInRegion(Jurisdiction, a))];

    private async Task SetRegionAsync(string key, string value, bool locked)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (await db.JurisdictionSettings.SingleOrDefaultAsync(s => s.Key == key) is { } existing)
            existing.SetValue(value, locked, Guid.NewGuid());
        else
            db.JurisdictionSettings.Add(new JurisdictionSetting(Jurisdiction, key, value, locked));
        await db.SaveChangesAsync();
    }

    private async Task SetAsync(Guid agency, string value, string key = ConfigurationKeys.SessionAbsoluteLimitHours)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var existing = await db.AgencyConfigurations.IgnoreQueryFilters()
            .SingleOrDefaultAsync(c => c.AgencyId == agency && c.Key == key);
        if (existing is not null)
            existing.Update(value);
        else
            db.AgencyConfigurations.Add(new AgencyConfiguration(Jurisdiction, agency, key, value));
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
