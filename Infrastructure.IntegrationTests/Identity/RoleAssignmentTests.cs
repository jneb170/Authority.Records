using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Tests.Roles;
using Modules.Records.Domain.Common.Exceptions;
using Shared.Infrastructure;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// Roadmap 1.3R PR 5b (R11, R12, R29) over the real accounts tables: what the dates of a role given in an agency allow, on which
/// days it is held, and that a change of one counts at the next check. Who may give or end one is <c>RoleAssignmentApiTests</c>'.
/// </summary>
public sealed class RoleAssignmentTests : IDisposable
{
    private const string Reserve = "custom-abc123def456";

    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid North = Guid.NewGuid();
    private static readonly Guid South = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly DateOnly Monday = new(2026, 12, 14);
    private static readonly RoleAssignmentNote Note = new("Reserve officer", []);

    private readonly AgencyDays _days = new() { Today = Monday };
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;

    public RoleAssignmentTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddHttpContextAccessor();
        services.AddDbContext<AuthDbContext>(o => o.UseSqlite(_connection));
        services.AddRecordsIdentity();
        services.AddSingleton<IAgencyRolePermissions>(new RolesWithReserve());
        services.AddSingleton<IUserOrganization>(_days);
        services.AddScoped<IUserRoleStore, UserRoleStore>();
        services.AddScoped<IRoleAssignments, RoleAssignments>();
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        db.Database.EnsureCreated();
        // HoldersAsync reads the agency's jurisdiction, as every list of an agency's people does.
        foreach (var (id, code) in new[] { (North, "NPD"), (South, "SPD") })
        {
            var agency = Agency.Create(Jurisdiction, $"{code} Police", code);
            db.Entry(agency).Property(a => a.Id).CurrentValue = id;
            db.Agencies.Add(agency);
        }
        db.SaveChanges();
    }

    // ---- When it is held ----

    [Fact]
    public async Task A_role_is_held_from_the_agencys_midnight_of_its_first_day_to_the_end_of_its_last_in_that_agency_alone()
    {
        var user = await CreateUserAsync(North, [RoleNames.Dispatcher], memberOf: South);
        await GiveAsync(user, Reserve, Monday.AddDays(1), Monday.AddDays(3));

        Assert.Equal([RoleNames.Dispatcher], RolesOf(North, user));
        // Nothing is saved and nothing dropped at midnight: the same kept account answers for the day it is.
        for (var day = 1; day <= 3; day++)
        {
            _days.Today = Monday.AddDays(day);
            Assert.Equal([RoleNames.Dispatcher, Reserve], RolesOf(North, user));
            Assert.Equal([RoleNames.Dispatcher], RolesOf(South, user));
        }
        _days.Today = Monday.AddDays(4);
        Assert.Equal([RoleNames.Dispatcher], RolesOf(North, user));

        // Each agency by its own day: midnight comes later further west.
        _days.In[North] = Monday.AddDays(3);
        Assert.Contains(Reserve, RolesOf(North, user));
    }

    [Fact]
    public async Task A_role_until_a_date_or_from_a_later_one_is_not_held_for_good_and_one_to_come_counts_as_held_later()
    {
        var standing = await CreateUserAsync(North, [RoleNames.Officer]);
        var acting = await CreateUserAsync(North, []);
        var coming = await CreateUserAsync(North, []);
        var lasting = await CreateUserAsync(North, []);
        await GiveAsync(acting, RoleNames.Officer, Monday, Monday.AddDays(13));
        await GiveAsync(coming, RoleNames.Officer, Monday.AddDays(7), null);
        await GiveAsync(lasting, RoleNames.Officer, Monday, null);

        using var scope = _provider.CreateScope();
        var roles = scope.ServiceProvider.GetRequiredService<IUserAgencyRoles>();
        Assert.Equal([true, false, false, true], Held(roles.RolesForGood));
        Assert.Equal([true, true, false, true], Held(roles.RolesOf));
        Assert.Equal([true, true, true, true], Held(roles.RolesNowOrLater));

        // Two runs that meet are for good together; a day between them is not.
        await GiveAsync(acting, RoleNames.Officer, Monday.AddDays(14), null);
        Assert.Equal([RoleNames.Officer], roles.RolesForGood(North, acting));
        var gap = await CreateUserAsync(North, []);
        await GiveAsync(gap, RoleNames.Officer, Monday, Monday.AddDays(13));
        await GiveAsync(gap, RoleNames.Officer, Monday.AddDays(15), null);
        Assert.Empty(roles.RolesForGood(North, gap));

        bool[] Held(Func<Guid, Guid, IReadOnlyList<string>> read) =>
            [.. new[] { standing, acting, coming, lasting }.Select(user => read(North, user).Contains(RoleNames.Officer))];
    }

    [Fact]
    public async Task A_role_the_agency_does_not_have_grants_nothing_whoever_holds_it()
    {
        // The demo's reset empties the agency's roles and keeps the accounts: a key left on an assignment is nobody's role.
        var user = await CreateUserAsync(North, [RoleNames.Officer]);
        await GiveAsync(user, "custom-zzz999zzz999", Monday, null);

        Assert.Equal([RoleNames.Officer], RolesOf(North, user));
        Assert.Equal(["custom-zzz999zzz999"], await On(a => a.KeysNamedAsync(North)));
        Assert.Empty(await On(a => a.KeysNamedAsync(South)));
    }

    [Fact]
    public async Task Giving_ending_and_revoking_count_at_the_next_check()
    {
        var user = await CreateUserAsync(North, [RoleNames.Dispatcher]);
        Assert.DoesNotContain(Reserve, RolesOf(North, user));

        var given = await GiveAsync(user, Reserve, Monday, Monday.AddDays(30));
        Assert.Contains(Reserve, RolesOf(North, user));

        var ended = await On(a => a.EndAsync(North, given.Id, given.Version, Monday, Change()));
        Assert.Equal((Monday, Admin, 2L), (ended.EndsOn, ended.EndedByUserId!.Value, ended.Version));
        Assert.Contains(Reserve, RolesOf(North, user)); // its last day

        // At once, not at midnight.
        await On(a => a.RevokeAsync(North, given.Id, ended.Version, Change()));
        Assert.DoesNotContain(Reserve, RolesOf(North, user));
        Assert.Equal([RoleNames.Dispatcher], RolesOf(North, user));
    }

    [Fact]
    public async Task Changing_what_somebody_holds_today_ends_their_sessions_and_a_date_does_not()
    {
        // IA-11, the owner's ruling of 9 December (1.5, question 3): as a standing role given or taken does.
        var user = await CreateUserAsync(North, [RoleNames.Officer]);
        var stamp = await StampAsync();

        var coming = await GiveAsync(user, RoleNames.Supervisor, Monday.AddDays(1), null);
        await On(a => a.CancelAsync(North, coming.Id, coming.Version, Change()));
        Assert.Equal(stamp, await StampAsync());

        var given = await GiveAsync(user, Reserve, Monday, null);
        stamp = await MovedAsync(stamp);
        var ended = await On(a => a.EndAsync(North, given.Id, given.Version, Monday, Change()));
        Assert.Equal(stamp, await StampAsync());
        await On(a => a.RevokeAsync(North, given.Id, ended.Version, Change()));
        stamp = await MovedAsync(stamp);

        var mistaken = await GiveAsync(user, Reserve, Monday, null);
        stamp = await MovedAsync(stamp);
        await On(a => a.CancelAsync(North, mistaken.Id, mistaken.Version, Change()));
        await MovedAsync(stamp);

        async Task<string> MovedAsync(string from)
        {
            var now = await StampAsync();
            Assert.NotEqual(from, now);
            return now;
        }

        async Task<string> StampAsync()
        {
            using var scope = _provider.CreateScope();
            var stored = await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Users.AsNoTracking().SingleAsync(u => u.Id == user.ToString("D"));
            return stored.SecurityStamp!;
        }
    }

    // ---- What its dates allow ----

    [Fact]
    public async Task A_role_starts_today_or_later_ends_on_or_after_its_first_day_and_never_twice_on_one_day()
    {
        var user = await CreateUserAsync(North, [RoleNames.Officer]);
        await RefusedAsync("role-assignment.past-start", () => GiveAsync(user, Reserve, Monday.AddDays(-1), null));
        await RefusedAsync("role-assignment.dates", () => GiveAsync(user, Reserve, Monday, Monday.AddDays(-1)));

        await GiveAsync(user, Reserve, Monday, Monday); // one day
        await GiveAsync(user, Reserve, Monday.AddDays(10), Monday.AddDays(20));
        await RefusedAsync("role-assignment.overlap", () => GiveAsync(user, Reserve, Monday, null));
        await RefusedAsync("role-assignment.overlap", () => GiveAsync(user, Reserve, Monday.AddDays(20), Monday.AddDays(30)));
        await RefusedAsync("role-assignment.overlap", () => GiveAsync(user, Reserve, Monday.AddDays(5), Monday.AddDays(10)));
        await GiveAsync(user, Reserve, Monday.AddDays(1), Monday.AddDays(9));
        await GiveAsync(user, Reserve, Monday.AddDays(21), null);

        // The same check that writes nothing, which is asked before a confirmation is.
        await RefusedAsync("role-assignment.overlap", () => On(async a =>
        {
            await a.CheckDaysAsync(new NewRoleAssignment(North, user, Reserve, Monday.AddDays(25), null), Monday);
            return 0;
        }));

        // Another role, another agency or another person is no overlap; nor is a standing role of the same name.
        await GiveAsync(user, RoleNames.Officer, Monday, null);
        await GiveAsync(user, Reserve, Monday, null, agency: South);
        await GiveAsync(await CreateUserAsync(North, []), Reserve, Monday, null);
        Assert.Equal(6, (await On(a => a.OfUserAsync(North, user))).Count + (await On(a => a.OfUserAsync(South, user))).Count);
    }

    [Fact]
    public async Task An_end_only_comes_nearer_and_what_is_over_is_not_changed()
    {
        var user = await CreateUserAsync(North, [RoleNames.Officer]);
        var given = await GiveAsync(user, Reserve, Monday, Monday.AddDays(20));

        await RefusedAsync("role-assignment.later-end", () => EndAsync(given, Monday.AddDays(21)));
        await RefusedAsync("role-assignment.past-end", () => EndAsync(given, Monday.AddDays(-1)));
        var ended = await EndAsync(given, Monday.AddDays(5));
        Assert.Equal(Monday.AddDays(5), ended.EndsOn);
        await RefusedAsync("role-assignment.later-end", () => EndAsync(ended, Monday.AddDays(6)));
        // The same day again changes nothing, so it is no new version.
        Assert.Equal(ended.Version, (await EndAsync(ended, Monday.AddDays(5))).Version);

        // An open end can be set, to a day still to come.
        var open = await GiveAsync(user, RoleNames.Records, Monday.AddDays(3), null);
        await RefusedAsync("role-assignment.dates", () => EndAsync(open, Monday.AddDays(2)));
        Assert.Equal(Monday.AddDays(3), (await EndAsync(open, Monday.AddDays(3))).EndsOn);

        _days.Today = Monday.AddDays(6);
        await RefusedAsync("role-assignment.over", () => EndAsync(ended, Monday.AddDays(6)));
        await RefusedAsync("role-assignment.over", () => On(a => a.RevokeAsync(North, ended.Id, ended.Version, Change())));
        await RefusedAsync("role-assignment.over", () => On(a => a.CancelAsync(North, ended.Id, ended.Version, Change())));
    }

    [Fact]
    public async Task One_is_cancelled_up_to_its_first_day_and_revoked_from_then_on_and_can_be_given_again()
    {
        var user = await CreateUserAsync(North, [RoleNames.Officer]);
        var later = await GiveAsync(user, Reserve, Monday.AddDays(2), null);
        await RefusedAsync("role-assignment.not-started", () => On(a => a.RevokeAsync(North, later.Id, later.Version, Change())));
        var cancelled = await On(a => a.CancelAsync(North, later.Id, later.Version, Change()));
        Assert.Equal(Admin, cancelled.CancelledByUserId);
        await RefusedAsync("role-assignment.over", () => On(a => a.CancelAsync(North, later.Id, cancelled.Version, Change())));

        // Given by mistake today: called off the same day, and nothing of it is left to be in the way.
        var today = await GiveAsync(user, Reserve, Monday, null);
        Assert.Contains(Reserve, RolesOf(North, user));
        await On(a => a.CancelAsync(North, today.Id, today.Version, Change()));
        Assert.DoesNotContain(Reserve, RolesOf(North, user));

        var again = await GiveAsync(user, Reserve, Monday, null);
        _days.Today = Monday.AddDays(1);
        await RefusedAsync("role-assignment.started", () => On(a => a.CancelAsync(North, again.Id, again.Version, Change())));
        var revoked = await On(a => a.RevokeAsync(North, again.Id, again.Version, Change()));
        Assert.Equal((Monday.AddDays(1), Admin), (revoked.EndsOn, revoked.RevokedByUserId!.Value));
        await RefusedAsync("role-assignment.over", () => On(a => a.RevokeAsync(North, again.Id, revoked.Version, Change())));

        // Every one of them stays in the history, latest start first.
        var history = (await On(a => a.OfUserAsync(North, user))).Select(a => a.Id).ToList();
        Assert.Equal(later.Id, history[0]);
        Assert.Equal(new[] { later.Id, today.Id, again.Id }.Order(), history.Order());
        await GiveAsync(user, Reserve, Monday.AddDays(1), null);
    }

    [Fact]
    public async Task A_change_from_another_agency_or_from_an_older_version_is_refused_and_changes_nothing()
    {
        var user = await CreateUserAsync(North, [RoleNames.Officer], memberOf: South);
        var given = await GiveAsync(user, Reserve, Monday, null);

        // The accounts have no tenant filter: the agency is asked for with every id.
        Assert.Null(await On(a => a.FindAsync(South, given.Id)));
        Assert.Empty(await On(a => a.OfUserAsync(South, user)));
        var elsewhere = await Assert.ThrowsAsync<InvalidOperationException>(
            () => On(a => a.RevokeAsync(South, given.Id, given.Version, Change())));
        Assert.Equal("Role assignment not found.", elsewhere.Message);

        var ended = await EndAsync(given, Monday.AddDays(9));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => On(a => a.RevokeAsync(North, given.Id, given.Version, Change())));
        Assert.Equal(ended, await On(a => a.FindAsync(North, given.Id)));
        Assert.Contains(Reserve, RolesOf(North, user));
    }

    [Fact]
    public async Task Leaving_an_agency_stops_what_was_given_there_and_an_account_deleted_what_was_given_anywhere()
    {
        var user = await CreateUserAsync(North, [RoleNames.Officer], memberOf: South);
        var current = await GiveAsync(user, Reserve, Monday, null);
        var coming = await GiveAsync(user, RoleNames.Records, Monday.AddDays(5), null);
        var south = await GiveAsync(user, Reserve, Monday, Monday.AddDays(5), agency: South);
        _days.Today = Monday.AddDays(1);
        // One that is over is history and stays as it was.
        var other = await CreateUserAsync(North, [RoleNames.Officer]);
        var others = await GiveAsync(other, Reserve, Monday.AddDays(1), null);

        await WithdrawAsync(user, [North]);
        var byId = (await On(a => a.OfUserAsync(North, user))).ToDictionary(a => a.Id);
        Assert.Equal((Monday.AddDays(1), Admin), (byId[current.Id].EndsOn, byId[current.Id].RevokedByUserId!.Value));
        Assert.Equal(Admin, byId[coming.Id].CancelledByUserId);
        Assert.Null(byId[coming.Id].RevokedByUserId);
        Assert.Equal(south, await On(a => a.FindAsync(South, south.Id)));
        Assert.Equal(others, await On(a => a.FindAsync(North, others.Id)));

        await WithdrawAsync(user, agencies: null);
        Assert.Equal(Admin, (await On(a => a.FindAsync(South, south.Id)))!.RevokedByUserId);
        Assert.Equal(others, await On(a => a.FindAsync(North, others.Id)));
        await WithdrawAsync(other, []);
        Assert.Equal(others, await On(a => a.FindAsync(North, others.Id)));
    }

    // ---- Who holds it ----

    [Fact]
    public async Task A_roles_holders_on_a_day_are_those_who_hold_it_for_good_and_those_given_it_for_that_day_each_said_apart()
    {
        var standing = await CreateUserAsync(North, [RoleNames.Records]);
        var member = await CreateUserAsync(South, [RoleNames.Records], memberOf: North);
        var acting = await CreateUserAsync(North, [RoleNames.Officer]);
        var both = await CreateUserAsync(North, [RoleNames.Records]);
        var gone = await CreateUserAsync(North, [RoleNames.Officer]);
        await CreateUserAsync(South, [RoleNames.Records]);
        var given = await GiveAsync(acting, RoleNames.Records, Monday, Monday.AddDays(2));
        var beside = await GiveAsync(both, RoleNames.Records, Monday.AddDays(1), null);
        var revoked = await GiveAsync(gone, RoleNames.Records, Monday, null);
        await On(a => a.RevokeAsync(North, revoked.Id, revoked.Version, Change()));
        // In the other agency alone, though a member here.
        await GiveAsync(member, RoleNames.Officer, Monday, null, agency: South);

        Assert.Equal(
            new[] { (standing, (Guid?)null), (member, null), (acting, given.Id), (both, null) }.Order(),
            (await On(a => a.HoldersAsync(North, RoleNames.Records, Monday))).Select(h => (h.UserId, h.AssignmentId)).Order());
        Assert.Equal(
            new[] { (standing, (Guid?)null), (member, null), (both, null), (both, beside.Id) }.Order(),
            (await On(a => a.HoldersAsync(North, RoleNames.Records, Monday.AddDays(3)))).Select(h => (h.UserId, h.AssignmentId)).Order());
        Assert.All(await On(a => a.HoldersAsync(North, RoleNames.Records, Monday)), h => Assert.Equal("Pat Lee", h.Name));
        Assert.DoesNotContain(await On(a => a.HoldersAsync(North, RoleNames.Officer, Monday)), h => h.UserId == member);

        // What keeps a role from being retired counts whoever has it to come (R5).
        using var scope = _provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IUserRoleStore>();
        var coming = await CreateUserAsync(North, []);
        await GiveAsync(coming, Reserve, Monday.AddDays(40), Monday.AddDays(41));
        Assert.Equal([coming], (await store.GetRoleHoldersAsync(North, Reserve, Monday)).Select(h => h.UserId));
        Assert.Empty(await store.GetRoleHoldersAsync(North, Reserve, Monday.AddDays(42)));
        Assert.Empty(await store.GetRoleHoldersAsync(South, Reserve, Monday));
    }

    // ---- Set-up ----

    private static RoleAssignmentChange ChangeOn(DateOnly today) => new(Admin, today, Note);

    private RoleAssignmentChange Change() => ChangeOn(_days.Today);

    private Task<RoleAssignmentDetails> GiveAsync(Guid user, string role, DateOnly from, DateOnly? to, Guid? agency = null) =>
        On(a => a.GiveAsync(new NewRoleAssignment(agency ?? North, user, role, from, to), Change()));

    private Task<RoleAssignmentDetails> EndAsync(RoleAssignmentDetails assignment, DateOnly on) =>
        On(a => a.EndAsync(North, assignment.Id, assignment.Version, on, Change()));

    private static async Task RefusedAsync<T>(string code, Func<Task<T>> act) =>
        Assert.Equal(code, (await Assert.ThrowsAsync<DomainException>(act)).Code);

    private async Task<T> On<T>(Func<IRoleAssignments, Task<T>> act)
    {
        using var scope = _provider.CreateScope();
        return await act(scope.ServiceProvider.GetRequiredService<IRoleAssignments>());
    }

    private async Task WithdrawAsync(Guid user, IReadOnlyCollection<Guid>? agencies)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        await RoleAssignments.WithdrawAllAsync(db, user.ToString("D"), agencies, _days.TodayIn, (_, role) => $"Named {role}", Admin, new DateTime(2026, 12, 15, 18, 0, 0, DateTimeKind.Utc));
        await db.SaveChangesAsync();
    }

    private IReadOnlyList<string> RolesOf(Guid agencyId, Guid userId)
    {
        using var scope = _provider.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IUserAgencyRoles>().RolesOf(agencyId, userId);
    }

    private async Task<Guid> CreateUserAsync(Guid home, string[] roleNames, Guid? memberOf = null)
    {
        using var scope = _provider.CreateScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var email = $"{Guid.NewGuid():N}@example.com";
        var user = new ApplicationUser
        {
            UserName = email, Email = email, FirstName = "Pat", LastName = "Lee", IsActive = true, AgencyId = home, JurisdictionId = Jurisdiction,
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

    /// <summary>Every agency has the default roles with their defaults, and one of its own.</summary>
    private sealed class RolesWithReserve : IAgencyRolePermissions
    {
        public IReadOnlyList<string> ActiveRoles(Guid agencyId) => [.. RoleNames.Agency, Reserve];

        public IReadOnlySet<string> For(Guid agencyId, string role) => RolePermissions.For(role);

        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) => RolePermissions.IsGranted(permission, isInRole);

        public void Invalidate(Guid agencyId) { }
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }
}
