using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1.5 PR 2 on PostgreSQL: the accounts migration set builds <c>UserSessions</c>, and the store's conditional
/// updates end a session once however many requests try at the same moment (D21), with its instants kept as UTC.
/// </summary>
public sealed class PostgresUserSessionTests
{
    private static readonly DateTime SignedIn = new(2026, 12, 7, 8, 0, 0, DateTimeKind.Utc);

    [PostgresFact]
    public async Task The_migration_builds_the_table_and_the_store_ends_a_session_once()
    {
        using var database = new PostgresTestDatabase();
        await using var services = Services(database);
        var userId = await MigrateAndAddUserAsync(services);
        var store = new SessionStore(services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);
        var sessionId = SignInAuditRecorder.NewSessionId();

        await store.CreateAsync(new UserSession
        {
            Id = sessionId,
            UserId = userId,
            AuthenticationMethods = "pwd otp",
            SignedInUtc = SignedIn,
            LastAuthenticatedUtc = SignedIn,
            LastActivityUtc = SignedIn,
        });

        var open = await store.FindAsync(sessionId);
        Assert.NotNull(open);
        Assert.False(open.Ended);
        Assert.Equal(DateTimeKind.Utc, open.SignedInUtc.Kind);
        Assert.Equal(SignedIn, open.SignedInUtc);
        var candidate = Assert.Single(await store.OpenSignedInBeforeAsync(SignedIn.AddHours(1), 10));
        Assert.Equal(sessionId, candidate.Id);
        Assert.Contains(candidate.LimitedBy, a => a.AgencyId != Guid.Empty);
        // Paging past the last id finds nothing more.
        Assert.Empty(await store.OpenSignedInBeforeAsync(SignedIn.AddHours(1), 10, afterId: sessionId));

        // Ten requests with the same cookie find it past its limit at once: one ends it.
        var ended = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => store.EndAsync(sessionId, SessionEndReasons.Expired)));
        Assert.Single(ended, e => e);

        var closed = await store.FindAsync(sessionId);
        Assert.True(closed!.Ended);
        Assert.Equal(SessionEndReasons.Expired, closed.EndReason);
        Assert.Equal(DateTimeKind.Utc, closed.EndedUtc!.Value.Kind);
        Assert.False(await store.AuthenticatedAsync(sessionId, "pwd", DateTime.UtcNow));
        Assert.Empty(await store.OpenSignedInBeforeAsync(SignedIn.AddHours(1), 10));

        Assert.Equal(0, await store.DeleteEndedBeforeAsync(closed.EndedUtc.Value));
        Assert.Equal(1, await store.DeleteEndedBeforeAsync(closed.EndedUtc.Value.AddSeconds(1)));
    }

    [PostgresFact]
    public async Task The_idle_lock_is_decided_on_the_row_once_and_unlocked_keeping_the_sign_in()
    {
        // Roadmap 1.5 PR 3a (D4, D5): activity, the lock and the unlock are conditional updates of the row.
        using var database = new PostgresTestDatabase();
        await using var services = Services(database);
        var userId = await MigrateAndAddUserAsync(services);
        var clock = new FixedClock(SignedIn);
        var store = new SessionStore(services.GetRequiredService<IServiceScopeFactory>(), clock);
        var sessionId = SignInAuditRecorder.NewSessionId();
        await store.CreateAsync(new UserSession
        {
            Id = sessionId,
            UserId = userId,
            AuthenticationMethods = "pwd otp",
            SignedInUtc = SignedIn,
            LastAuthenticatedUtc = SignedIn,
            LastActivityUtc = SignedIn,
        });
        var idle = TimeSpan.FromMinutes(30);

        // Activity inside the limit moves it; a lock asked for before the limit changes nothing.
        clock.Now = SignedIn.AddMinutes(10);
        Assert.True(await store.RecordActivityAsync(sessionId, clock.Now - idle));
        Assert.False(await store.LockAsync(sessionId, clock.Now - idle));
        Assert.Empty(await store.UnlockedIdleSinceAsync(clock.Now.AddMinutes(-5), 10));

        // Past the limit activity is not recorded, and ten requests at once mark the lock once.
        clock.Now = SignedIn.AddMinutes(40);
        Assert.False(await store.RecordActivityAsync(sessionId, clock.Now - idle));
        Assert.Equal(sessionId, Assert.Single(await store.UnlockedIdleSinceAsync(clock.Now.AddMinutes(-5), 10)).Id);
        var locked = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => store.LockAsync(sessionId, clock.Now - idle)));
        Assert.Single(locked, l => l);
        var row = await store.ReadAsync(sessionId);
        Assert.Equal(clock.Now, row!.LockedUtc);
        Assert.Equal(DateTimeKind.Utc, row.LockedUtc!.Value.Kind);
        Assert.Equal(SignedIn.AddMinutes(10), row.LastActivityUtc);
        Assert.Empty(await store.UnlockedIdleSinceAsync(clock.Now, 10));
        Assert.False(await store.RecordActivityAsync(sessionId, DateTime.MinValue.ToUniversalTime()));

        // A password alone does not unlock once the 30 minutes have passed; both factors do, keeping the sign-in.
        Assert.False(await store.ReauthenticatedAsync(sessionId, userId, passwordOnlySinceUtc: clock.Now.AddMinutes(-30)));
        Assert.False(await store.ReauthenticatedAsync(sessionId, "someone-else", passwordOnlySinceUtc: null));
        Assert.True(await store.ReauthenticatedAsync(sessionId, userId, passwordOnlySinceUtc: null));
        var unlocked = await store.ReadAsync(sessionId);
        Assert.Null(unlocked!.LockedUtc);
        Assert.Equal((clock.Now, clock.Now, SignedIn), (unlocked.LastActivityUtc, unlocked.LastAuthenticatedUtc, unlocked.SignedInUtc));
    }

    [PostgresFact]
    public async Task A_password_change_ends_the_accounts_other_sessions_once_and_the_columns_hold_utc()
    {
        // Roadmap 1.5 PR 6b-1 (D14, D15): the migration's columns, and the store's end of an account's other sessions, each
        // ended by one call only however many try at once.
        using var database = new PostgresTestDatabase();
        await using var services = Services(database);
        var userId = await MigrateAndAddUserAsync(services);
        var store = new SessionStore(services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);
        var ids = Enumerable.Range(0, 3).Select(_ => SignInAuditRecorder.NewSessionId()).ToList();
        foreach (var id in ids)
        {
            await store.CreateAsync(new UserSession
            {
                Id = id,
                UserId = userId,
                AuthenticationMethods = "pwd",
                SignedInUtc = SignedIn,
                LastAuthenticatedUtc = SignedIn,
                LastActivityUtc = SignedIn,
            });
        }

        var runs = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            store.EndUserSessionsAsync(userId, SessionEndReasons.PasswordChanged, exceptSessionId: ids[0])));

        Assert.Equal(ids.Skip(1).Order(StringComparer.Ordinal), runs.SelectMany(r => r).Select(s => s.Id).Order(StringComparer.Ordinal));
        Assert.False((await store.ReadAsync(ids[0]))!.Ended);
        foreach (var id in ids.Skip(1))
            Assert.Equal(SessionEndReasons.PasswordChanged, (await store.ReadAsync(id))!.EndReason);

        await using (var accounts = database.CreateAuthContext())
        {
            var user = await accounts.Users.SingleAsync(u => u.Id == userId);
            user.PasswordChangeRequired = PasswordChangeReasons.Temporary;
            user.TemporaryPasswordExpiresUtc = SignedIn + TemporaryPasswords.Lifetime;
            user.PasswordChangedUtc = SignedIn;
            await accounts.SaveChangesAsync();
        }
        await using (var accounts = database.CreateAuthContext())
        {
            var user = await accounts.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
            Assert.Equal(PasswordChangeReasons.Temporary, user.PasswordChangeRequired);
            Assert.Equal((SignedIn + TemporaryPasswords.Lifetime, DateTimeKind.Utc),
                (user.TemporaryPasswordExpiresUtc!.Value, user.TemporaryPasswordExpiresUtc.Value.Kind));
            Assert.Equal(DateTimeKind.Utc, user.PasswordChangedUtc!.Value.Kind);
        }
    }

    [PostgresFact]
    public async Task When_a_password_was_last_compared_with_the_list_is_kept_by_its_own_update_and_by_no_save_of_the_account()
    {
        using var database = new PostgresTestDatabase();
        await using var services = Services(database);
        var userId = await MigrateAndAddUserAsync(services);

        await using (var accounts = database.CreateAuthContext())
        {
            var before = await accounts.Users.SingleAsync(u => u.Id == userId);
            // As PasswordRecheck writes them.
            Assert.Equal(1, await accounts.Users.Where(u => u.Id == userId && u.SecurityStamp == before.SecurityStamp)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(u => u.PasswordListCheckedUtc, (DateTime?)SignedIn)
                    .SetProperty(u => u.PasswordListVersion, "2026-12-12")));
            // Read before the update and saved whole after it, as Identity saves an account.
            before.FirstName = "Renamed";
            accounts.Update(before);
            await accounts.SaveChangesAsync();
        }

        await using (var accounts = database.CreateAuthContext())
        {
            var user = await accounts.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
            Assert.Equal(("Renamed", SignedIn, DateTimeKind.Utc, "2026-12-12"),
                (user.FirstName, user.PasswordListCheckedUtc!.Value, user.PasswordListCheckedUtc.Value.Kind, user.PasswordListVersion));
        }
    }

    [PostgresFact]
    public async Task A_sessions_rows_go_with_its_account()
    {
        using var database = new PostgresTestDatabase();
        await using var services = Services(database);
        var userId = await MigrateAndAddUserAsync(services);
        var store = new SessionStore(services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);
        await store.CreateAsync(new UserSession
        {
            Id = SignInAuditRecorder.NewSessionId(),
            UserId = userId,
            AuthenticationMethods = "pwd",
            SignedInUtc = SignedIn,
            LastAuthenticatedUtc = SignedIn,
            LastActivityUtc = SignedIn,
        });

        await using (var accounts = database.CreateAuthContext())
            await accounts.Users.Where(u => u.Id == userId).ExecuteDeleteAsync();

        Assert.Equal("0", database.Query("SELECT count(*) FROM auth.\"UserSessions\"").Single());
    }

    private sealed class FixedClock(DateTime now) : TimeProvider
    {
        public DateTime Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    private static ServiceProvider Services(PostgresTestDatabase database)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:PostgresAuthConnection"] = database.ConnectionString })
            .Build();
        var services = new ServiceCollection();
        services.AddScoped(_ =>
        {
            var options = new DbContextOptionsBuilder<AuthDbContext>();
            Shared.Infrastructure.DependencyInjection.ConfigureProvider(options, DatabaseProvider.Postgres, isAuth: true, configuration);
            return new AuthDbContext(options.Options);
        });
        return services.BuildServiceProvider();
    }

    /// <summary>Applies the accounts migration set, as the host does at start, and adds one account.</summary>
    private static async Task<string> MigrateAndAddUserAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        await accounts.Database.MigrateAsync();
        var user = new ApplicationUser
        {
            UserName = "officer@example.test",
            NormalizedUserName = "OFFICER@EXAMPLE.TEST",
            Email = "officer@example.test",
            NormalizedEmail = "OFFICER@EXAMPLE.TEST",
            FirstName = "Test",
            LastName = "Officer",
            IsActive = true,
            JurisdictionId = Guid.NewGuid(),
            AgencyId = Guid.NewGuid(),
        };
        accounts.Users.Add(user);
        await accounts.SaveChangesAsync();
        return user.Id;
    }
}
