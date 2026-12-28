using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Organization.Commands;
using Modules.Records.Application.Organization.Queries;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Organization;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Organization;

/// <summary>
/// The agency structure (roadmap 1.3, PR 3) over the real MediatR pipeline and a real <see cref="AppDbContext"/> on
/// in-memory SQLite. The database context is transient, as in the hosts, and the current user asks the agency's roles
/// and modules with the user named (the overload the UI host and the API use), so modules limited to units apply. Each
/// test gets a fresh database and fresh agencies.
/// </summary>
public abstract class OrganizationHarness : IDisposable
{
    protected static readonly Guid JurisdictionId = Guid.NewGuid();

    protected readonly Guid AgencyA = Guid.NewGuid();
    protected readonly Guid AgencyB = Guid.NewGuid();

    /// <summary>Agency A's administrator (holds <c>admin.org</c>), never assigned to a unit unless a test does so.</summary>
    protected readonly Guid AdminA = Guid.NewGuid();
    protected readonly Guid AdminB = Guid.NewGuid();
    protected readonly Guid OfficerA = Guid.NewGuid();
    protected readonly Guid OfficerA2 = Guid.NewGuid();
    protected readonly Guid OfficerA3 = Guid.NewGuid();
    protected readonly Guid SupervisorA = Guid.NewGuid();
    protected readonly Guid OfficerB = Guid.NewGuid();

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Actor _actor = new();
    protected readonly FakeUserDirectory Directory = new();

    /// <summary>
    /// Surnames whose Soundex codes all differ, so the duplicate check never takes two people a test creates for one. It
    /// reads letters only, so a number or a random suffix after one surname does not tell two people apart.
    /// </summary>
    private static readonly string[] Surnames =
    [
        "Abbott", "Barnes", "Castillo", "Delgado", "Ellison", "Fletcher", "Garza", "Holloway", "Ibarra", "Jennings",
        "Kowalski", "Lindqvist", "Mercado", "Novak", "Okafor", "Pruitt", "Quintero", "Ramsey", "Salazar", "Thornton",
        "Underwood", "Villarreal", "Whitaker", "Xiong", "Yarbrough", "Zamora"
    ];

    private int _surnamesUsed;

    /// <summary>A surname no other person in this test was given by this method.</summary>
    protected string NextSurname() => Surnames[_surnamesUsed++];

    /// <summary>How many custodians of records the agency has: none until a test says so.</summary>
    protected readonly TestRecordsCustodians Custodians = new();

    protected OrganizationHarness()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(_actor);
        services.AddSingleton<IUserDirectory>(Directory);
        services.AddSingleton<IUserRoleStore, Infrastructure.IntegrationTests.TestInfrastructure.NoAccountsRoleStore>();
        services.AddSingleton<IRoleAssignments, Infrastructure.IntegrationTests.TestInfrastructure.NoRoleAssignments>();
        services.AddScoped<ITenantProvider>(sp => new ActorTenantProvider(sp.GetRequiredService<Actor>()));
        services.AddScoped<IModificationContext>(sp => new UserModificationContext(sp.GetRequiredService<Actor>().UserId));
        services.AddScoped<ICurrentUserContext, AgencyUser>();
        services.AddScoped<IUserLookupService, NoUserNames>();
        services.AddSingleton<IRecordsCustodians>(Custodians);
        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        services.AddScoped<IncidentFactory>();
        services.AddScoped<ArrestFactory>();
        // With the audit interceptor, as AddInfrastructure registers it, so a record's CreatedBy is stamped and its author
        // gets the author grant that own scope reads (roadmap 1.3, PR 5).
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>((sp, o) => o
            .UseSqlite(_connection)
            .AddInterceptors(new Shared.Infrastructure.Audit.AuditInterceptor(sp.GetRequiredService<IModificationContext>())), ServiceLifetime.Transient);
        services.AddTransient<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        ConfigureServices(services);
        services.AddApplication();

        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Database.EnsureCreated();

        // Agency A had data before the default role set (roadmap 1.3 PR 6, D26): its eight older roles are kept on their
        // legacy basis, as the upgrade keeps an existing agency's, so these tests of scopes start from every grant
        // agency-wide. Agency B is a new agency, on the new defaults. No change rows: the upgrade's are its own test's.
        foreach (var role in RoleNames.BeforeDefaultRoleSet)
        {
            var row = AgencyRole.Create(JurisdictionId, AgencyA, role);
            row.KeepOnLegacyBasis([]);
            row.ClearDomainEvents();
            db.AgencyRoles.Add(row);
        }
        db.SaveChanges();

        Directory.Add(AdminA, AgencyA, "Alice Admin", RoleNames.Admin);
        Directory.Add(OfficerA, AgencyA, "Oscar Officer", RoleNames.Officer);
        Directory.Add(OfficerA2, AgencyA, "Olga Officer", RoleNames.Officer);
        Directory.Add(OfficerA3, AgencyA, "Owen Officer", RoleNames.Officer);
        Directory.Add(SupervisorA, AgencyA, "Sam Sergeant", RoleNames.Supervisor);
        Directory.Add(AdminB, AgencyB, "Bea Admin", RoleNames.Admin);
        Directory.Add(OfficerB, AgencyB, "Ben Officer", RoleNames.Officer);

        ActAs(AdminA, AgencyA, RoleNames.Admin);
    }

    /// <summary>Extra services a test class needs (case tests add the case directory and lifecycle policies).</summary>
    protected virtual void ConfigureServices(IServiceCollection services) { }

    protected void ActAs(Guid userId, Guid agencyId, params string[] roles)
    {
        _actor.UserId = userId;
        _actor.AgencyId = agencyId;
        _actor.Roles = roles.ToHashSet(StringComparer.Ordinal);
    }

    protected void AsAdminA() => ActAs(AdminA, AgencyA, RoleNames.Admin);

    protected AppDbContext CreateDb() => _provider.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>();

    /// <summary>
    /// The refusal drain's next pass (roadmap 1.3, D22; #505): refused attempts queued with their "not found" rows are
    /// decided and recorded, as the host's background service does, with no signed-in user. The acting user is put back.
    /// </summary>
    protected async Task<int> DrainRefusalChecksAsync()
    {
        var (userId, agencyId, roles) = (_actor.UserId, _actor.AgencyId, _actor.Roles);
        ActAs(Guid.Empty, Guid.Empty);
        try
        {
            return await _provider.GetRequiredService<Modules.Records.Application.Common.Audit.RestrictedRefusalProcessor>()
                .DrainAsync(CancellationToken.None);
        }
        finally
        {
            ActAs(userId, agencyId, [.. roles]);
        }
    }

    /// <summary>The save at its record's present version (<see cref="TestRecordVersions"/>).</summary>
    protected T Versioned<T>(T command) where T : class => TestRecordVersions.Current(_provider, command);

    protected async Task<T> Send<T>(IRequest<T> request)
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    protected async Task Send(IRequest request)
    {
        using var scope = _provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    protected bool CurrentUserHas(string permission)
    {
        using var scope = _provider.CreateScope();
        return scope.ServiceProvider.GetRequiredService<ICurrentUserContext>().HasPermission(permission);
    }

    /// <summary>The scope at which the current actor holds <paramref name="permission"/>, as the request pipeline asks it.</summary>
    protected PermissionScope? CurrentUserScopeOf(string permission)
    {
        using var scope = _provider.CreateScope();
        return scope.ServiceProvider.GetRequiredService<ICurrentUserContext>().ScopeOf(permission);
    }

    /// <summary>Runs <paramref name="use"/> with the structure service of a fresh request scope.</summary>
    protected T Organization<T>(Func<IUserOrganization, T> use)
    {
        using var scope = _provider.CreateScope();
        return use(scope.ServiceProvider.GetRequiredService<IUserOrganization>());
    }

    /// <summary>Today in agency A's time zone, as the commands see it.</summary>
    protected DateOnly Today => Organization(o => o.TodayIn(AgencyA));

    // ---- arrangement through the real commands, as agency A's administrator unless another actor is named; what the
    // arrangement opens is confirmed (roadmap 1.3R, R10: StructureConfirmationTests test the question) ----

    protected async Task<Guid> CreateUnitAsync(string name, Guid? parentId = null, OrgUnitKind kind = OrgUnitKind.Unit, string? code = null,
        Guid? agencyId = null)
    {
        var previous = Snapshot();
        if (agencyId == AgencyB)
            ActAs(AdminB, AgencyB, RoleNames.Admin);
        else
            AsAdminA();
        try
        {
            return await Send(new CreateOrgUnitCommand(name, code, kind, null, parentId));
        }
        finally
        {
            Restore(previous);
        }
    }

    protected async Task<Guid> AssignAsync(Guid userId, Guid unitId, DateOnly startsOn, DateOnly? endsOn = null,
        AssignmentKind kind = AssignmentKind.Primary, AssignmentPosition position = AssignmentPosition.Member, Guid? shiftId = null)
    {
        var previous = Snapshot();
        AsAdminA();
        try
        {
            return await Send(new AssignUserCommand(userId, unitId, position, kind, shiftId, startsOn, endsOn, ConfirmRestrictedAccess: true));
        }
        finally
        {
            Restore(previous);
        }
    }

    /// <summary>Ends an assignment, from the version its person's assignments have now.</summary>
    protected async Task EndAssignmentAsync(Guid assignmentId, DateOnly endsOn, bool confirm = false) =>
        await Send(new EndAssignmentCommand(assignmentId, endsOn, await AssignmentVersionAsync(assignmentId), confirm));

    /// <summary>Cancels an assignment, from the version its person's assignments have now.</summary>
    protected async Task CancelAssignmentAsync(Guid assignmentId) =>
        await Send(new CancelAssignmentCommand(assignmentId, await AssignmentVersionAsync(assignmentId)));

    /// <summary>The version of whoever's assignment it is, in any agency; 0 for one that is not there.</summary>
    protected async Task<long> AssignmentVersionAsync(Guid assignmentId)
    {
        using var db = CreateDb();
        return await db.Personnel.IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.Assignments.Any(a => a.Id == assignmentId)).Select(p => p.Version).SingleOrDefaultAsync();
    }

    protected async Task<OrgUnitDto> UnitAsync(Guid unitId)
    {
        var previous = Snapshot();
        AsAdminA();
        try
        {
            return (await Send(new GetOrgUnitsQuery(IncludeInactive: true))).Single(u => u.Id == unitId);
        }
        finally
        {
            Restore(previous);
        }
    }

    /// <summary>Creates an incident through its command as the current actor and returns it as stored.</summary>
    protected async Task<Incident> CreateIncidentAsync(string description = "Burglary of a habitation")
    {
        var record = await Send(new CreateIncidentCommand(new IncidentDetails { Description = description, IncidentNum = "", LocalNum = "" }));
        await using var db = CreateDb();
        return await db.Incidents.AsNoTracking().IgnoreQueryFilters().SingleAsync(i => i.RecordNumber == record);
    }

    /// <summary>Changes what a role holds in an agency, as the agency's Roles page stores it.</summary>
    protected async Task SetRolePermissionsAsync(Guid agencyId, string role, IReadOnlyCollection<string> permissions)
    {
        await using var db = CreateDb();
        var row = await db.AgencyRoles.IgnoreQueryFilters().SingleOrDefaultAsync(r => r.AgencyId == agencyId && r.RoleName == role);
        if (row is null)
        {
            row = AgencyRole.Create(JurisdictionId, agencyId, role);
            db.AgencyRoles.Add(row);
        }
        // Against the default grants as stored (1.3 PR 6 narrows some), and what a legacy role holds: a list of names is the
        // role held agency-wide.
        row.SetPermissions(permissions, Modules.Records.Application.Roles.RoleGrants.StoredDefaults(role),
            Modules.Records.Application.Roles.RoleGrants.StoredFallback(row));
        await db.SaveChangesAsync();

        // The roles command drops the agency's cached roles; this arrangement goes around it, so it does the same.
        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<IAgencyRolePermissions>().Invalidate(agencyId);
    }

    /// <summary>Drops the agency's cached roles, as the role commands do, after an arrangement that goes around them.</summary>
    protected void ForgetRoles(Guid agencyId) => Roles(r => { r.Invalidate(agencyId); return true; });

    /// <summary>Runs <paramref name="use"/> with the agencies' roles, as every permission check reads them.</summary>
    protected T Roles<T>(Func<IAgencyRolePermissions, T> use)
    {
        using var scope = _provider.CreateScope();
        return use(scope.ServiceProvider.GetRequiredService<IAgencyRolePermissions>());
    }

    /// <summary>Drops the agency's cached modules, as the module commands do, after an arrangement that goes around them.</summary>
    protected void ForgetModules(Guid agencyId)
    {
        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<IAgencyModules>().Invalidate(agencyId);
    }

    private (Guid, Guid, HashSet<string>) Snapshot() => (_actor.UserId, _actor.AgencyId, _actor.Roles);

    private void Restore((Guid UserId, Guid AgencyId, HashSet<string> Roles) snapshot)
    {
        _actor.UserId = snapshot.UserId;
        _actor.AgencyId = snapshot.AgencyId;
        _actor.Roles = snapshot.Roles;
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
        GC.SuppressFinalize(this);
    }

    private sealed class Actor
    {
        public Guid UserId { get; set; }
        public Guid AgencyId { get; set; }
        public HashSet<string> Roles { get; set; } = [];
    }

    private sealed class ActorTenantProvider(Actor actor) : ITenantProvider
    {
        public Guid GetJurisdictionId() => JurisdictionId;
        public Guid GetAgencyId() => actor.AgencyId;
        public Guid GetUserId() => actor.UserId;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    /// <summary>Asks the active agency's roles and modules for this user, like the UI host's and the API's current user.</summary>
    private sealed class AgencyUser(Actor actor, IAgencyRolePermissions roles) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => actor.Roles.Contains(roleName);
        public bool HasPermission(string permission) => roles.IsGranted(actor.AgencyId, actor.UserId, permission, IsInRole);
        public PermissionScope? ScopeOf(string permission) => roles.ScopeOf(actor.AgencyId, actor.UserId, permission, IsInRole);
        public bool IsDemoUser => false;
    }

    private sealed class NoUserNames : IUserLookupService
    {
        public Task<string?> GetDisplayNameAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task<Dictionary<Guid, string>> GetDisplayNamesAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Dictionary<Guid, string>());
    }

    /// <summary>The agency's users, as the Identity-backed directory would list them.</summary>
    protected sealed class FakeUserDirectory : IUserDirectory
    {
        private readonly List<(Guid UserId, Guid AgencyId, AgencyUserDto User)> _users = [];

        public void Add(Guid userId, Guid agencyId, string name, string role)
            => _users.Add((userId, agencyId, new AgencyUserDto(userId, name, $"{userId:N}@example.test", true, [role], JurisdictionId: JurisdictionId)));

        /// <summary>An account with no name and no email, which the directory lists by its sign-in name.</summary>
        public void AddNameless(Guid userId, Guid agencyId, string signInName, string role)
            => _users.Add((userId, agencyId, new AgencyUserDto(userId, signInName, null, true, [role], HasName: false, JurisdictionId: JurisdictionId)));

        /// <summary>A member of the agency whose account is switched off.</summary>
        public void AddInactive(Guid userId, Guid agencyId, string name, string role)
            => _users.Add((userId, agencyId, new AgencyUserDto(userId, name, null, false, [role], JurisdictionId: JurisdictionId)));

        /// <summary>A member of the agency whose account is of another jurisdiction, which cannot work in it.</summary>
        public void AddFromAnotherJurisdiction(Guid userId, Guid agencyId, string name, string role)
            => _users.Add((userId, agencyId, new AgencyUserDto(userId, name, null, true, [role], JurisdictionId: Guid.NewGuid())));

        /// <summary>
        /// Gives somebody added these roles, in place of the one they were added with; <paramref name="today"/> is the agency's day.
        /// </summary>
        public void Hold(Guid userId, DateOnly today, params HeldRole[] holdings)
        {
            var i = _users.FindIndex(u => u.UserId == userId);
            _users[i] = _users[i] with { User = _users[i].User with { Roles = holdings.Where(h => h.Covers(today)).Select(h => h.Role).Distinct().ToList(), Holdings = holdings } };
        }

        public Task<IReadOnlyList<AgencyUserDto>> GetAgencyUsersAsync(Guid agencyId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<AgencyUserDto>>(_users.Where(u => u.AgencyId == agencyId)
                .Select(u => u.User).OrderBy(u => u.DisplayName, StringComparer.OrdinalIgnoreCase).ToList());

        public Task<bool> BelongsToAgencyAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default)
            => Task.FromResult(_users.Any(u => u.UserId == userId && u.AgencyId == agencyId));
    }
}
