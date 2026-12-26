using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Tests.Roles;
using Shared.Infrastructure;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1.3R, R14, on PostgreSQL: changes of who holds what in an agency take turns across every instance of the application, by an
/// advisory lock of the accounts database (<see cref="AccessChangeLock"/>), so of the last two administrators ended at once from two
/// instances one stays. Within one process they take turns before the database is asked (<c>LastAdministratorApiTests</c>).
/// </summary>
public sealed class PostgresAccessChangeLockTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly DateOnly Monday = new(2026, 12, 14);
    private static readonly RoleAssignmentNote Note = new("Administrator", []);

    /// <summary>Longer than anything here takes: a guard against a test that hangs, not a time to wait.</summary>
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(60);

    /// <summary>How many this test's own database has: the server lists those of every database, and other tests run beside this one.</summary>
    private const string AdvisoryLocks =
        "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND database = (SELECT oid FROM pg_database WHERE datname = current_database())";

    [PostgresFact]
    public async Task Of_the_last_two_administrators_ended_at_once_from_two_instances_one_is_refused()
    {
        using var database = new PostgresTestDatabase();
        await using var here = Instance(database);
        await using var there = Instance(database);
        var agency = await AgencyAsync(database);
        var first = await AdministratorAsync(here, agency);
        var second = await AdministratorAsync(here, agency);

        // The other instance has its turn, and this one asks for one meanwhile.
        await using var theirs = there.CreateAsyncScope();
        var turn = await theirs.ServiceProvider.GetRequiredService<IAccessChangeLock>().TakeAsync([agency]);
        Assert.NotNull(turn);
        var ending = EndAsync(here, agency, first);
        await WaitedForAsync(database);
        Assert.False(ending.IsCompleted);

        // Theirs is allowed, on the strength of the first, and saved before the turn is over.
        await EndInTurnAsync(theirs.ServiceProvider, agency, second);
        await turn.DisposeAsync();

        // This one sees it, and is refused from the day after both would have gone.
        var refused = await Assert.ThrowsAsync<LastAdministratorRefusedException>(() => ending.WaitAsync(Guard));
        Assert.Equal(Monday.AddDays(4), refused.Date);
        await using var check = database.CreateAuthContext();
        Assert.Equal([(first, null), (second, Monday.AddDays(3))],
            (await check.RoleAssignments.AsNoTracking().ToListAsync()).OrderBy(a => a.UserId == second.ToString("D"))
                .Select(a => (Guid.Parse(a.UserId), a.EndsOn)));
    }

    [PostgresFact]
    public async Task A_turn_is_the_agencys_own_until_it_is_disposed_and_a_failed_wait_leaves_none_behind()
    {
        using var database = new PostgresTestDatabase();
        await using var here = Instance(database);
        await using var there = Instance(database);
        // Two agencies whose keys differ; the southern one's is taken first.
        var (north, south) = (new Guid("00000000-0000-0000-0000-000000000002"), new Guid("00000000-0000-0000-0000-000000000001"));
        await using var scope = here.CreateAsyncScope();
        await using var other = there.CreateAsyncScope();
        var (ours, theirs) = (scope.ServiceProvider.GetRequiredService<IAccessChangeLock>(), other.ServiceProvider.GetRequiredService<IAccessChangeLock>());

        var held = await ours.TakeAsync([north]);
        await using (await theirs.TakeAsync([south]).WaitAsync(Guard))
        {
        }

        // Whoever gives up waiting holds nothing, of the other agency's either.
        using (var stop = new CancellationTokenSource())
        {
            var waiting = theirs.TakeAsync([south, north], stop.Token);
            await WaitedForAsync(database);
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(Guard));
        }
        await using (await ours.TakeAsync([south]).WaitAsync(Guard))
        {
        }

        // Nor does whoever waited too long, whose change the rule then refuses (LastAdministratorRuleTests).
        var hurried = new AccessChangeLock(there.GetRequiredService<IServiceScopeFactory>()) { Longest = TimeSpan.FromMilliseconds(200) };
        await Assert.ThrowsAsync<TimeoutException>(() => hurried.TakeAsync([south, north]).WaitAsync(Guard));
        await using (await ours.TakeAsync([south]).WaitAsync(Guard))
        {
        }

        var next = theirs.TakeAsync([north]);
        await WaitedForAsync(database);
        await held!.DisposeAsync();
        await (await next.WaitAsync(Guard))!.DisposeAsync();
        Assert.Equal(["0"], database.Query(AdvisoryLocks));

        // Nothing named, no turn to wait for; the people of no agency share one.
        Assert.Null(await ours.TakeAsync([]));
        var shared = await ours.TakeAsync([Guid.Empty]);
        var meanwhile = theirs.TakeAsync([Guid.Empty, north]);
        await WaitedForAsync(database);
        Assert.False(meanwhile.IsCompleted);
        await shared!.DisposeAsync();
        await (await meanwhile.WaitAsync(Guard))!.DisposeAsync();
    }

    // ---- Set-up ----

    /// <summary>What an end does (<c>RoleAssignmentChange</c>), in a turn of its own.</summary>
    private static async Task EndAsync(ServiceProvider instance, Guid agency, Guid user)
    {
        await using var scope = instance.CreateAsyncScope();
        await using var turn = await scope.ServiceProvider.GetRequiredService<LastAdministratorRule>().EnterAsync(agency, CancellationToken.None);
        await EndInTurnAsync(scope.ServiceProvider, agency, user);
    }

    /// <summary>Ends <paramref name="user"/>'s assignment on Thursday, if an administrator is left on every day.</summary>
    private static async Task EndInTurnAsync(IServiceProvider services, Guid agency, Guid user)
    {
        var before = (await services.GetRequiredService<IUserRoleStore>().FindAsync(user))!;
        var assignments = services.GetRequiredService<IRoleAssignments>();
        var given = Assert.Single(await assignments.OfUserAsync(agency, user));
        await assignments.EndAsync(agency, given.Id, given.Version, Monday.AddDays(3), new RoleAssignmentChange(Guid.NewGuid(), Monday, Note)
        {
            Allow = left => services.GetRequiredService<LastAdministratorRule>().ThrowIfLeftWithoutAsync(
                before, before with { Assignments = left is null ? [] : [left] }, CancellationToken.None),
        });
    }

    /// <summary>Returns once a session of the database waits for an advisory lock.</summary>
    private static async Task WaitedForAsync(PostgresTestDatabase database)
    {
        using var guard = new CancellationTokenSource(Guard);
        while (database.Query($"{AdvisoryLocks} AND NOT granted") is ["0"])
            await Task.Delay(25, guard.Token);
    }

    /// <summary>The accounts side of one instance of the application, over the shared database.</summary>
    private static ServiceProvider Instance(PostgresTestDatabase database)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddHttpContextAccessor();
        services.AddDbContext<AuthDbContext>(o => o.UseNpgsql(database.ConnectionString));
        services.AddRecordsIdentity();
        services.AddSingleton<IAgencyRolePermissions>(new DefaultRoles());
        services.AddSingleton<IUserOrganization>(new AgencyDays { Today = Monday });
        services.AddScoped<IUserRoleStore, UserRoleStore>();
        services.AddScoped<IRoleAssignments, RoleAssignments>();
        services.AddScoped<IAgencyDirectory, AgencyDirectory>();
        services.AddScoped<IAccessChangeLock, AccessChangeLock>();
        services.AddTransient<LastAdministratorRule>();
        return services.BuildServiceProvider();
    }

    private static async Task<Guid> AgencyAsync(PostgresTestDatabase database)
    {
        await using var accounts = database.CreateAuthContext();
        await accounts.Database.MigrateAsync();
        var agency = Agency.Create(Jurisdiction, "North Police", "NPD");
        accounts.Agencies.Add(agency);
        await accounts.SaveChangesAsync();
        return agency.Id;
    }

    /// <summary>An officer who is an administrator from today, with no last day.</summary>
    private static async Task<Guid> AdministratorAsync(ServiceProvider instance, Guid agency)
    {
        await using var scope = instance.CreateAsyncScope();
        var email = $"{Guid.NewGuid():N}@example.com";
        var user = new ApplicationUser
        {
            UserName = email, Email = email, FirstName = "Pat", LastName = "Lee", IsActive = true, AgencyId = agency, JurisdictionId = Jurisdiction,
        };
        Assert.True((await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().CreateAsync(user)).Succeeded);
        var id = Guid.Parse(user.Id);
        await scope.ServiceProvider.GetRequiredService<IRoleAssignments>().GiveAsync(
            new NewRoleAssignment(agency, id, RoleNames.Admin, Monday, null), new RoleAssignmentChange(Guid.NewGuid(), Monday, Note));
        return id;
    }

    /// <summary>Every agency has the default roles with their defaults.</summary>
    private sealed class DefaultRoles : IAgencyRolePermissions
    {
        public IReadOnlySet<string> For(Guid agencyId, string role) => RolePermissions.For(role);

        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) => RolePermissions.IsGranted(permission, isInRole);

        public void Invalidate(Guid agencyId) { }
    }
}
