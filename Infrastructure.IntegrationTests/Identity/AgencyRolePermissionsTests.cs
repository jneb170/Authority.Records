using FluentValidation;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Roles.Commands.SetAgencyRolePermissions;
using Modules.Records.Application.Roles.Queries.GetAgencyRoles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;
using Infrastructure.IntegrationTests.TestInfrastructure;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// Roadmap 1.3, migration step 4: roles are stored per agency. Runs the real pipeline against SQLite with a current
/// user that asks the agency's roles, as the UI host's does, so a change on the Roles page decides what the server
/// serves, in that agency only.
/// </summary>
public sealed class AgencyRolePermissionsTests : IDisposable
{
    private static readonly Guid JurisdictionId = Guid.NewGuid();
    private static readonly Guid AgencyA = Guid.NewGuid();
    private static readonly Guid AgencyB = Guid.NewGuid();

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Actor _actor = new();

    public AgencyRolePermissionsTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(o => o.UseSqlite(_connection));
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddSingleton(_actor);
        services.AddScoped<ITenantProvider>(sp => new ActorTenantProvider(sp.GetRequiredService<Actor>()));
        services.AddScoped<IModificationContext>(_ => new UserModificationContext(Guid.NewGuid()));
        services.AddScoped<ICurrentUserContext, AgencyRoleUser>();
        services.AddScoped<IUserLookupService, NoUserNames>();
        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        services.AddApplication();

        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task An_agency_that_changed_nothing_has_the_default_roles()
    {
        ActAs(RoleNames.Admin, AgencyA);

        var roles = await Send(new GetAgencyRolesQuery());

        Assert.Equal(RoleNames.Agency, roles.Select(r => r.Name));
        Assert.DoesNotContain(roles, r => r.IsCustomized);
        foreach (var role in roles)
            Assert.Equal(RolePermissions.For(role.Name).Order(StringComparer.Ordinal), role.Permissions.Order(StringComparer.Ordinal));
        Assert.Equal([Permissions.AdminUsers, Permissions.AdminRoles], roles.Single(r => r.Name == RoleNames.Admin).LockedPermissions);
    }

    [Fact]
    public async Task Taking_a_permission_from_a_role_refuses_it_in_that_agency_only()
    {
        ActAs(RoleNames.Admin, AgencyA);
        await SetOfficer(RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.IncidentRead), expectedVersion: 0);

        ActAs(RoleNames.Officer, AgencyA);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetIncidentByIdQuery(Guid.NewGuid())));

        ActAs(RoleNames.Officer, AgencyB);
        Assert.Null(await Send(new GetIncidentByIdQuery(Guid.NewGuid())));
    }

    [Fact]
    public async Task Giving_a_role_a_permission_takes_effect_at_once()
    {
        ActAs(RoleNames.Dispatcher, AgencyA);
        Assert.False(CurrentUserHas(Permissions.AuditRead)); // also puts agency A's roles in the cache

        ActAs(RoleNames.Admin, AgencyA);
        var dispatcher = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Dispatcher);
        await Send(new SetAgencyRolePermissionsCommand(
            RoleNames.Dispatcher, [.. dispatcher.Permissions, Permissions.AuditRead], dispatcher.Version));

        ActAs(RoleNames.Dispatcher, AgencyA);
        Assert.True(CurrentUserHas(Permissions.AuditRead));
        ActAs(RoleNames.Dispatcher, AgencyB);
        Assert.False(CurrentUserHas(Permissions.AuditRead));
    }

    [Fact]
    public async Task A_change_is_audited_and_choosing_the_default_follows_it_again()
    {
        ActAs(RoleNames.Admin, AgencyA);
        var version = await SetOfficer([.. RolePermissions.For(RoleNames.Officer), Permissions.NameMerge], expectedVersion: 0);

        var officer = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Officer);
        Assert.True(officer.IsCustomized);
        Assert.Contains(Permissions.NameMerge, officer.Permissions);
        Assert.Equal(version, officer.Version);

        await SetOfficer(RolePermissions.For(RoleNames.Officer), version);

        officer = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Officer);
        Assert.False(officer.IsCustomized);
        await using var db = CreateDb();
        var row = await db.AgencyRoles.SingleAsync();
        Assert.Null(row.Permissions);

        var messages = await db.AuditLogReadModels.Where(a => a.RecordType == "Role").OrderBy(a => a.OccurredOnUtc).Select(a => a.Message).ToListAsync();
        Assert.Equal(
            ["Role Officer changed: added name.merge.", "Role Officer changed: removed name.merge. It now follows the default."],
            messages);
    }

    [Fact]
    public async Task A_save_over_someone_elses_change_is_refused()
    {
        ActAs(RoleNames.Admin, AgencyA);
        await SetOfficer([.. RolePermissions.For(RoleNames.Officer), Permissions.NameMerge], expectedVersion: 0);

        // A second editor still holding the page as it was before that save.
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => SetOfficer([.. RolePermissions.For(RoleNames.Officer), Permissions.IncidentDelete], expectedVersion: 0));
        Assert.Contains("Someone else changed this role", ex.Message);
    }

    [Fact]
    public async Task The_administrator_role_keeps_user_and_role_management()
    {
        ActAs(RoleNames.Admin, AgencyA);

        var ex = await Assert.ThrowsAsync<ValidationException>(() => Send(new SetAgencyRolePermissionsCommand(
            RoleNames.Admin, RolePermissions.For(RoleNames.Admin).Where(p => p != Permissions.AdminRoles).ToList(), 0)));
        Assert.Contains("always keeps admin.roles and admin.users", ex.Message);
    }

    [Theory]
    [InlineData(RoleNames.Super, Permissions.IncidentRead)]
    [InlineData(RoleNames.Officer, Permissions.SuperJurisdictions)]
    [InlineData(RoleNames.Officer, "incident.raed")]
    [InlineData("Reserve officer", Permissions.IncidentRead)]
    public async Task Only_agency_roles_and_agency_permissions_can_be_set(string role, string permission)
    {
        ActAs(RoleNames.Admin, AgencyA);

        await Assert.ThrowsAsync<ValidationException>(() => Send(new SetAgencyRolePermissionsCommand(role, [permission], 0)));
    }

    [Theory]
    [InlineData(RoleNames.Supervisor)]
    [InlineData(RoleNames.Officer)]
    [InlineData(RoleNames.Command)]
    public async Task Only_holders_of_admin_roles_can_read_or_change_roles(string role)
    {
        ActAs(role, AgencyA);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetAgencyRolesQuery()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SetOfficer(RolePermissions.For(RoleNames.Officer), 0));
    }

    [Fact]
    public async Task Choosing_the_default_for_a_role_never_changed_stores_nothing()
    {
        ActAs(RoleNames.Admin, AgencyA);

        Assert.Equal(0, await SetOfficer(RolePermissions.For(RoleNames.Officer), 0));

        await using var db = CreateDb();
        Assert.False(await db.AgencyRoles.AnyAsync());
    }

    private Task<long> SetOfficer(IEnumerable<string> permissions, long expectedVersion)
        => Send(new SetAgencyRolePermissionsCommand(RoleNames.Officer, permissions.ToList(), expectedVersion));

    private bool CurrentUserHas(string permission)
    {
        using var scope = _provider.CreateScope();
        return scope.ServiceProvider.GetRequiredService<ICurrentUserContext>().HasPermission(permission);
    }

    private void ActAs(string role, Guid agencyId)
    {
        _actor.Role = role;
        _actor.AgencyId = agencyId;
    }

    private AppDbContext CreateDb() => _provider.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>();

    private async Task<T> Send<T>(IRequest<T> request)
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    private sealed class Actor
    {
        public string Role { get; set; } = RoleNames.Admin;
        public Guid AgencyId { get; set; }
        public Guid UserId { get; } = Guid.NewGuid();
    }

    private sealed class ActorTenantProvider(Actor actor) : ITenantProvider
    {
        public Guid GetJurisdictionId() => JurisdictionId;
        public Guid GetAgencyId() => actor.AgencyId;
        public Guid GetUserId() => actor.UserId;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    /// <summary>Asks the active agency's roles, like the UI host's current user.</summary>
    private sealed class AgencyRoleUser(Actor actor, IAgencyRolePermissions roles) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => roleName == actor.Role;
        public bool HasPermission(string permission) => roles.IsGranted(actor.AgencyId, permission, IsInRole);
        public bool IsDemoUser => false;
    }

    private sealed class NoUserNames : IUserLookupService
    {
        public Task<string?> GetDisplayNameAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task<Dictionary<Guid, string>> GetDisplayNamesAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Dictionary<Guid, string>());
    }
}
