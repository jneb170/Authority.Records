using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Tests.Roles;
using Modules.Records.Domain.Common;
using Shared.Infrastructure;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// Roadmap 1.3R PR 5a (R12, R15): which roles a user holds in an agency, read from the real Identity tables, and that what is
/// kept of it is dropped by every save that changes it, whichever service makes the save.
/// </summary>
public sealed class UserAgencyRolesTests : IDisposable
{
    private const string Custom = "custom-abc123def456";

    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid OtherAgency = Guid.NewGuid();

    private readonly MovableTime _time = new();
    private readonly AgencyRoles _roles = new();
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;

    public UserAgencyRolesTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddSingleton<TimeProvider>(_time);
        services.AddHttpContextAccessor();
        services.AddDbContext<AuthDbContext>(o => o.UseSqlite(_connection));
        services.AddRecordsIdentity();
        services.AddSingleton<IAgencyRolePermissions>(_roles);
        services.AddSingleton<IUserOrganization>(new AgencyDays());
        services.AddScoped<IUserRoleStore, UserRoleStore>();
        services.AddScoped<IAgencyDirectory, AgencyDirectory>();
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.EnsureCreated();
    }

    // ---- Who holds what ----

    [Fact]
    public async Task A_users_roles_are_held_in_their_home_agency_and_wherever_they_are_a_member_and_nowhere_else()
    {
        var officer = await CreateUserAsync(Agency, RoleNames.Officer);
        var member = await CreateUserAsync(OtherAgency, [RoleNames.Officer, RoleNames.Supervisor], memberOf: Agency);

        Assert.Equal([RoleNames.Officer], RolesOf(Agency, officer));
        Assert.Empty(RolesOf(OtherAgency, officer));
        // In the agency's order of its roles, whatever order they were given in.
        Assert.Equal(new[] { RoleNames.Officer, RoleNames.Supervisor }.Order(), RolesOf(Agency, member).Order());
        Assert.Equal(_roles.ActiveRoles(Agency).Where(RolesOf(Agency, member).Contains), RolesOf(Agency, member));
        Assert.Equal(RolesOf(Agency, member), RolesOf(OtherAgency, member));
        Assert.Empty(RolesOf(Guid.NewGuid(), member));
    }

    [Fact]
    public async Task A_jurisdiction_admin_holds_admin_in_the_agencies_they_belong_to_and_where_no_agency_is_worked_in()
    {
        var admin = await CreateUserAsync(Guid.Empty, [RoleNames.Admin], memberOf: Agency);

        Assert.Equal([RoleNames.Admin], RolesOf(Agency, admin));
        Assert.Empty(RolesOf(OtherAgency, admin));
        // As their sign-in's claims say it: on /api a jurisdiction admin may work in no agency.
        Assert.Equal([RoleNames.Admin], RolesOf(Guid.Empty, admin));
    }

    [Fact]
    public async Task A_super_user_is_super_wherever_they_belong_though_no_agency_lists_the_role()
    {
        var super = await CreateUserAsync(Guid.Empty, [RoleNames.Super], memberOf: Agency);

        Assert.Equal([RoleNames.Super], RolesOf(Guid.Empty, super));
        Assert.Equal([RoleNames.Super], RolesOf(Agency, super));
        Assert.Empty(RolesOf(OtherAgency, super));
    }

    [Fact]
    public async Task A_role_the_agency_retired_or_does_not_have_is_not_held_there_until_it_is()
    {
        var user = await CreateUserAsync(OtherAgency, [RoleNames.Officer, RoleNames.Records, Custom], memberOf: Agency);
        Assert.Equal(new[] { RoleNames.Officer, RoleNames.Records }.Order(), RolesOf(Agency, user).Order());

        // Retired in one agency only; answered from the agency's own roles, so nothing kept of the user is in the way.
        _roles.Retired[Agency] = [RoleNames.Records];
        Assert.Equal([RoleNames.Officer], RolesOf(Agency, user));
        Assert.Equal(new[] { RoleNames.Officer, RoleNames.Records }.Order(), RolesOf(OtherAgency, user).Order());

        _roles.Retired.Clear();
        _roles.Made[Agency] = [Custom];
        Assert.Equal(new[] { RoleNames.Officer, RoleNames.Records, Custom }.Order(StringComparer.Ordinal), RolesOf(Agency, user).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(Custom, RolesOf(OtherAgency, user));
    }

    [Fact]
    public async Task Nobody_and_an_unknown_user_hold_nothing_and_a_role_name_in_another_casing_is_no_role()
    {
        Assert.Empty(RolesOf(Agency, Guid.Empty));
        Assert.Empty(RolesOf(Guid.Empty, Guid.Empty));
        Assert.Empty(RolesOf(Agency, Guid.NewGuid()));

        var lower = await CreateUserAsync(Agency, RoleNames.Officer.ToLowerInvariant());
        Assert.Empty(RolesOf(Agency, lower));
    }

    [Fact]
    public async Task An_inactive_account_still_holds_its_roles_and_the_callers_check_the_account()
    {
        // As before: the sign-in and UserRecordAccess refuse an inactive account; which roles it holds is another question.
        var inactive = await CreateUserAsync(Agency, [RoleNames.Officer], active: false);
        Assert.Equal([RoleNames.Officer], RolesOf(Agency, inactive));
    }

    [Fact]
    public async Task Several_users_are_answered_together_as_each_is_alone_and_on_any_day_alike()
    {
        var officer = await CreateUserAsync(Agency, RoleNames.Officer);
        var clerk = await CreateUserAsync(Agency, RoleNames.Records);
        var unknown = Guid.NewGuid();
        RolesOf(Agency, officer); // one of them kept already

        using var scope = _provider.CreateScope();
        var roles = scope.ServiceProvider.GetRequiredService<IUserAgencyRoles>();
        var all = roles.RolesOf(Agency, [officer, clerk, unknown, officer]);

        Assert.Equal(3, all.Count);
        Assert.Equal([RoleNames.Officer], all[officer]);
        Assert.Equal([RoleNames.Records], all[clerk]);
        Assert.Empty(all[unknown]);
        Assert.Empty(roles.RolesOf(Agency, []));
        // Standing roles have no dates; those given for dates are RoleAssignmentTests'.
        Assert.Equal([RoleNames.Officer], roles.RolesOf(Agency, officer, new DateOnly(2020, 1, 1)));
    }

    // ---- What is kept, and what drops it ----

    [Fact]
    public async Task An_answer_is_kept_for_a_minute_and_then_read_again()
    {
        var user = await CreateUserAsync(Agency, RoleNames.Officer);
        Assert.Equal([RoleNames.Officer], RolesOf(Agency, user));

        // A change this process did not make, as another copy of the host or a repair by hand would.
        await ExecuteAsync("DELETE FROM \"AspNetUserRoles\"");
        _time.Advance(UserAgencyRoleCache.Lifetime - TimeSpan.FromSeconds(1));
        Assert.Equal([RoleNames.Officer], RolesOf(Agency, user));

        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty(RolesOf(Agency, user));
        // No longer than an open session's own check, so a role taken by another process stops as soon as it did before.
        Assert.Equal(ActiveUserSecurityStampValidator.ValidationInterval, UserAgencyRoleCache.Lifetime);
    }

    [Fact]
    public async Task A_role_given_or_taken_by_the_role_writer_counts_at_the_next_check()
    {
        var user = await CreateUserAsync(Agency, [RoleNames.Officer, RoleNames.Records]);
        await CreateUserAsync(Agency, RoleNames.Supervisor);
        Assert.Equal(2, RolesOf(Agency, user).Count);

        using (var scope = _provider.CreateScope())
            Assert.Empty(await scope.ServiceProvider.GetRequiredService<IUserRoleStore>()
                .SetRolesAsync(user, remove: [RoleNames.Officer, RoleNames.Records], add: [RoleNames.Supervisor]));

        Assert.Equal([RoleNames.Supervisor], RolesOf(Agency, user));
    }

    [Fact]
    public async Task An_agency_joined_left_or_changed_counts_at_the_next_check()
    {
        var user = await CreateUserAsync(OtherAgency, RoleNames.Officer);
        Assert.Empty(RolesOf(Agency, user));

        await SaveAsync(db => db.UserAgencies.Add(ApplicationUserAgency.Create(user.ToString(), Agency)));
        Assert.Equal([RoleNames.Officer], RolesOf(Agency, user));

        await SaveAsync(db => db.UserAgencies.RemoveRange(db.UserAgencies.Where(a => a.UserId == user.ToString() && a.AgencyId == Agency)));
        Assert.Empty(RolesOf(Agency, user));

        // The home agency is on the account itself.
        await SaveAsync(db => db.Users.Single(u => u.Id == user.ToString()).AgencyId = Agency);
        Assert.Equal([RoleNames.Officer], RolesOf(Agency, user));
        Assert.Empty(RolesOf(OtherAgency, user));
    }

    [Fact]
    public async Task Whoever_sets_up_an_agency_holds_their_role_there_at_the_next_check()
    {
        var admin = await CreateUserAsync(Guid.Empty, RoleNames.Admin);
        var newAgency = Guid.NewGuid();
        var jurisdiction = Shared.Infrastructure.Identity.Jurisdiction.Create("Test County", "TX", "TC");
        await SaveAsync(db => db.Jurisdictions.Add(jurisdiction));
        Assert.Empty(RolesOf(newAgency, admin));

        using (var scope = _provider.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IAgencyDirectory>()
                .CreateAsync(newAgency, jurisdiction.Id, "New Police", "NP", admin.ToString());

        Assert.Equal([RoleNames.Admin], RolesOf(newAgency, admin));
    }

    [Fact]
    public async Task An_account_made_or_deleted_counts_at_the_next_check()
    {
        // Asked about before it was there: that there is no such account is kept too.
        var id = Guid.NewGuid();
        Assert.Empty(RolesOf(Agency, id));

        await CreateUserAsync(Agency, [RoleNames.Officer], id: id);
        Assert.Equal([RoleNames.Officer], RolesOf(Agency, id));

        using (var scope = _provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await users.DeleteAsync((await users.FindByIdAsync(id.ToString()))!)).Succeeded);
        }
        Assert.Empty(RolesOf(Agency, id));
    }

    [Fact]
    public async Task An_identity_role_deleted_drops_everybody()
    {
        var officer = await CreateUserAsync(Agency, RoleNames.Officer);
        var clerk = await CreateUserAsync(Agency, [RoleNames.Records, RoleNames.Officer]);
        Assert.Equal([RoleNames.Officer], RolesOf(Agency, officer));
        Assert.Equal(2, RolesOf(Agency, clerk).Count);

        using (var scope = _provider.CreateScope())
        {
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            Assert.True((await roles.DeleteAsync((await roles.FindByNameAsync(RoleNames.Officer))!)).Succeeded);
        }

        Assert.Empty(RolesOf(Agency, officer));
        Assert.Equal([RoleNames.Records], RolesOf(Agency, clerk));
    }

    [Fact]
    public async Task What_another_check_reads_while_a_transaction_is_open_goes_when_it_commits()
    {
        var user = await CreateUserAsync(Agency, RoleNames.Officer);
        var cache = _provider.GetRequiredService<UserAgencyRoleCache>();
        var before = new UserRoleAccount(user, Jurisdiction, Agency, true, [RoleNames.Officer], [Agency]);

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            db.UserRoles.RemoveRange(db.UserRoles.Where(r => r.UserId == user.ToString()));
            await db.SaveChangesAsync();
            // Another request asks now: the database still shows it the role, and it is kept.
            cache.Get([user], _ => new Dictionary<Guid, UserRoleAccount> { [user] = before });
            Assert.Same(before, cache.Get([user], _ => throw new InvalidOperationException("It was not kept."))[user]);

            await transaction.CommitAsync();
        }

        Assert.Empty(RolesOf(Agency, user));
    }

    [Fact]
    public async Task A_save_that_failed_or_was_cancelled_drops_what_was_kept_since_the_database_may_have_it()
    {
        var user = await CreateUserAsync(Agency, RoleNames.Officer, memberOf: OtherAgency);
        var cache = _provider.GetRequiredService<UserAgencyRoleCache>();

        Keep(cache, user);
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(db => db.UserAgencies.Add(ApplicationUserAgency.Create(user.ToString(), OtherAgency))));
        AssertNotKept(cache, user);

        Keep(cache, user);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SaveAsync(
            db => db.Users.Single(u => u.Id == user.ToString()).IsActive = false, new CancellationToken(canceled: true)));
        AssertNotKept(cache, user);
    }

    [Fact]
    public async Task A_transaction_whose_commit_failed_drops_what_was_kept_meanwhile()
    {
        var user = await CreateUserAsync(Agency, RoleNames.Officer);
        var cache = _provider.GetRequiredService<UserAgencyRoleCache>();

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        // A role there is not, which SQLite then refuses at the commit and not at the save.
        await db.Database.ExecuteSqlRawAsync("PRAGMA defer_foreign_keys = ON");
        db.UserRoles.Add(new IdentityUserRole<string> { UserId = user.ToString(), RoleId = "no-such-role" });
        await db.SaveChangesAsync();
        Keep(cache, user);

        await Assert.ThrowsAsync<SqliteException>(() => transaction.CommitAsync());
        AssertNotKept(cache, user);
    }

    [Fact]
    public void An_answer_read_while_an_account_changed_is_given_but_not_kept()
    {
        var user = Guid.NewGuid();
        var cache = new UserAgencyRoleCache(_time);
        var stale = new UserRoleAccount(user, Jurisdiction, Agency, true, [RoleNames.Officer], [Agency]);
        var current = stale with { Roles = [RoleNames.Records] };

        var given = cache.Get([user], _ =>
        {
            cache.Invalidate([Guid.NewGuid()]); // a save while this one was reading
            return new Dictionary<Guid, UserRoleAccount> { [user] = stale };
        });

        Assert.Same(stale, given[user]);
        Assert.Same(current, cache.Get([user], _ => new Dictionary<Guid, UserRoleAccount> { [user] = current })[user]);
    }

    [Fact]
    public async Task A_change_to_one_user_leaves_what_is_kept_of_another()
    {
        var changed = await CreateUserAsync(Agency, RoleNames.Officer);
        var kept = await CreateUserAsync(Agency, RoleNames.Records);
        RolesOf(Agency, changed);
        RolesOf(Agency, kept);
        await ExecuteAsync("DELETE FROM \"AspNetUserRoles\"");

        await SaveAsync(db => db.Users.Single(u => u.Id == changed.ToString()).IsActive = false);

        Assert.Empty(RolesOf(Agency, changed));
        Assert.Equal([RoleNames.Records], RolesOf(Agency, kept));
    }

    // ---- Set-up ----

    private IReadOnlyList<string> RolesOf(Guid agencyId, Guid userId)
    {
        using var scope = _provider.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IUserAgencyRoles>().RolesOf(agencyId, userId);
    }

    private async Task SaveAsync(Action<AuthDbContext> change, CancellationToken cancellationToken = default)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        change(db);
        await db.SaveChangesAsync(cancellationToken);
    }

    private static UserRoleAccount Officer(Guid user) => new(user, Jurisdiction, Agency, true, [RoleNames.Officer], [Agency]);

    private static void Keep(UserAgencyRoleCache cache, Guid user)
    {
        cache.Get([user], _ => new Dictionary<Guid, UserRoleAccount> { [user] = Officer(user) });
        cache.Get([user], _ => throw new InvalidOperationException("It was not kept."));
    }

    private static void AssertNotKept(UserAgencyRoleCache cache, Guid user)
    {
        var read = false;
        cache.Get([user], _ =>
        {
            read = true;
            return new Dictionary<Guid, UserRoleAccount> { [user] = Officer(user) };
        });
        Assert.True(read, "What was kept of the user was not dropped.");
    }

    /// <summary>Behind the context's back, so nothing hears of it.</summary>
    private async Task ExecuteAsync(string sql)
    {
        await using var command = _connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private Task<Guid> CreateUserAsync(Guid home, string role, Guid? memberOf = null) => CreateUserAsync(home, [role], memberOf);

    private async Task<Guid> CreateUserAsync(Guid home, string[] roleNames, Guid? memberOf = null, bool active = true, Guid? id = null)
    {
        using var scope = _provider.CreateScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var email = $"{Guid.NewGuid():N}@example.com";
        var user = new ApplicationUser
        {
            Id = (id ?? Guid.NewGuid()).ToString(), UserName = email, Email = email, FirstName = "Pat", LastName = "Lee",
            IsActive = active, AgencyId = home, JurisdictionId = Jurisdiction,
        };
        Assert.True((await users.CreateAsync(user)).Succeeded);
        foreach (var role in roleNames)
        {
            if (!await roles.RoleExistsAsync(role))
                Assert.True((await roles.CreateAsync(new IdentityRole(role))).Succeeded);
            Assert.True((await users.AddToRoleAsync(user, role)).Succeeded);
        }
        if (memberOf is { } agency)
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            db.UserAgencies.Add(ApplicationUserAgency.Create(user.Id, agency));
            await db.SaveChangesAsync();
        }
        return Guid.Parse(user.Id);
    }

    /// <summary>Every agency has the default roles with their defaults, less those a test retired there and with those it made.</summary>
    private sealed class AgencyRoles : IAgencyRolePermissions
    {
        public Dictionary<Guid, string[]> Retired { get; } = [];
        public Dictionary<Guid, string[]> Made { get; } = [];

        public IReadOnlyList<string> ActiveRoles(Guid agencyId) =>
            [.. RoleNames.Agency.Except(Retired.GetValueOrDefault(agencyId) ?? []), .. Made.GetValueOrDefault(agencyId) ?? []];

        public IReadOnlySet<string> For(Guid agencyId, string role) => RolePermissions.For(role);

        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) => RolePermissions.IsGranted(permission, isInRole);

        public void Invalidate(Guid agencyId) { }
    }

    private sealed class MovableTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }
}
