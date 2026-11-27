using FluentValidation;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Domain.Common;
using Modules.Records.Application.Roles.Commands.SetAgencyRolePermissions;
using Modules.Records.Application.Roles.Queries.GetAgencyRoles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Shared.Infrastructure.Identity;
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
    public async Task Nobody_grants_a_permission_they_do_not_hold_but_anyone_may_take_one_away()
    {
        // D37: agency A's administrators no longer hold audit.read (taking it away is always allowed).
        ActAs(RoleNames.Admin, AgencyA);
        var admin = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Admin);
        var withoutAudit = admin.Permissions.Where(p => p != Permissions.AuditRead).ToList();
        var version = await Send(new SetAgencyRolePermissionsCommand(RoleNames.Admin, withoutAudit, admin.Version));
        Assert.False(CurrentUserHas(Permissions.AuditRead));

        // Nor may they give it to another role, or back to their own, a reset to the default included.
        var dispatcher = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Dispatcher);
        var toDispatcher = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SetAgencyRolePermissionsCommand(
            RoleNames.Dispatcher, [.. dispatcher.Permissions, Permissions.AuditRead, Permissions.RecordsExport], dispatcher.Version)));
        Assert.Contains("You don't hold: audit.read.", toDispatcher.Message);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SetAgencyRolePermissionsCommand(
            RoleNames.Admin, [.. withoutAudit, Permissions.AuditRead], version)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SetAgencyRolePermissionsCommand(
            RoleNames.Admin, RolePermissions.For(RoleNames.Admin).ToList(), version)));
        Assert.False(CurrentUserHas(Permissions.AuditRead));
        ActAs(RoleNames.Dispatcher, AgencyA);
        Assert.False(CurrentUserHas(Permissions.AuditRead));

        // What they hold they may still give, and what a role already has may stay.
        ActAs(RoleNames.Admin, AgencyA);
        await Send(new SetAgencyRolePermissionsCommand(
            RoleNames.Dispatcher, [.. dispatcher.Permissions, Permissions.RecordsExport], dispatcher.Version));
        var command = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Command);
        Assert.Contains(Permissions.AuditRead, command.Permissions);
        await Send(new SetAgencyRolePermissionsCommand(
            RoleNames.Command, command.Permissions.Where(p => p != Permissions.RecordsExport).ToList(), command.Version));
        Assert.Contains(Permissions.AuditRead, (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Command).Permissions);

        // Another agency's administrators are not affected.
        ActAs(RoleNames.Admin, AgencyB);
        var dispatcherB = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Dispatcher);
        await Send(new SetAgencyRolePermissionsCommand(
            RoleNames.Dispatcher, [.. dispatcherB.Permissions, Permissions.AuditRead], dispatcherB.Version));
    }

    [Fact]
    public async Task A_restricted_access_permission_is_never_added_to_a_role_by_an_editor_who_lacks_it()
    {
        // D37 holds for role edits even for restricted access (D27): Admin does not hold protection-order.confidential by
        // default, so it cannot put it on a role, its own or another; only the Records role holds it by default.
        ActAs(RoleNames.Admin, AgencyA);
        var supervisor = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Supervisor);
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SetAgencyRolePermissionsCommand(
            RoleNames.Supervisor, [.. supervisor.Permissions, Permissions.ProtectionOrderConfidential], supervisor.Version)));
        Assert.Contains(Permissions.ProtectionOrderConfidential, refused.Message);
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

    [Fact]
    public async Task A_stored_row_cannot_grant_a_Super_power_an_unknown_name_or_drop_a_locked_permission()
    {
        // Rows written around the command (by hand, or by an older version), which the validator never saw.
        ActAs(RoleNames.Admin, AgencyA);
        await using (var db = CreateDb())
        {
            var admin = AgencyRole.Create(JurisdictionId, AgencyA, RoleNames.Admin);
            admin.SetPermissions([Permissions.IncidentRead, Permissions.SuperJurisdictions], RolePermissions.For(RoleNames.Admin).ToArray());
            var dispatcher = AgencyRole.Create(JurisdictionId, AgencyA, RoleNames.Dispatcher);
            dispatcher.SetPermissions(["bogus.permission", Permissions.AuditRead], RolePermissions.For(RoleNames.Dispatcher).ToArray());
            var officer = AgencyRole.Create(JurisdictionId, AgencyA, RoleNames.Officer);
            officer.SetPermissions([Permissions.IncidentRead], RolePermissions.For(RoleNames.Officer).ToArray());
            officer.SoftDelete(Guid.NewGuid());
            var super = AgencyRole.Create(JurisdictionId, AgencyA, RoleNames.Super);
            super.SetPermissions([Permissions.IncidentRead], RolePermissions.For(RoleNames.Super).ToArray());
            db.AgencyRoles.AddRange(admin, dispatcher, officer, super);
            await db.SaveChangesAsync();
        }

        using var scope = _provider.CreateScope();
        var roles = scope.ServiceProvider.GetRequiredService<IAgencyRolePermissions>();

        Assert.Equal(
            [Permissions.AdminRoles, Permissions.AdminUsers, Permissions.IncidentRead],
            roles.For(AgencyA, RoleNames.Admin).Order(StringComparer.Ordinal));
        Assert.Equal([Permissions.AuditRead], roles.For(AgencyA, RoleNames.Dispatcher));
        Assert.True(roles.For(AgencyA, RoleNames.Officer).SetEquals(RolePermissions.For(RoleNames.Officer)));   // deleted row ignored
        Assert.True(roles.For(AgencyA, RoleNames.Super).SetEquals(RolePermissions.For(RoleNames.Super)));       // never from a row
        Assert.True(roles.For(AgencyB, RoleNames.Admin).SetEquals(RolePermissions.For(RoleNames.Admin)));
        Assert.Empty(roles.For(AgencyA, "Reserve officer"));

        // The Roles page shows what is enforced.
        var shown = await Send(new GetAgencyRolesQuery());
        Assert.Equal([Permissions.AuditRead], shown.Single(r => r.Name == RoleNames.Dispatcher).Permissions);
        Assert.Equal(
            roles.For(AgencyA, RoleNames.Admin).Order(StringComparer.Ordinal),
            shown.Single(r => r.Name == RoleNames.Admin).Permissions.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task An_agencys_Admin_role_neither_grants_nor_takes_away_agency_setup()
    {
        // Roadmap 1.26: a stored Admin row that names jurisdiction.agency-setup, and one that drops everything it can.
        await using (var db = CreateDb())
        {
            var adminA = AgencyRole.Create(JurisdictionId, AgencyA, RoleNames.Admin);
            adminA.SetPermissions([.. RolePermissions.For(RoleNames.Admin), Permissions.AgencySetUp], RolePermissions.For(RoleNames.Admin).ToArray());
            var adminB = AgencyRole.Create(JurisdictionId, AgencyB, RoleNames.Admin);
            adminB.SetPermissions([.. RolePermissions.LockedFor(RoleNames.Admin)], RolePermissions.For(RoleNames.Admin).ToArray());
            db.AgencyRoles.AddRange(adminA, adminB);
            await db.SaveChangesAsync();
        }

        using var scope = _provider.CreateScope();
        var roles = scope.ServiceProvider.GetRequiredService<IAgencyRolePermissions>();
        static bool IsAdmin(string role) => role == RoleNames.Admin;
        var user = Guid.NewGuid();

        Assert.DoesNotContain(Permissions.AgencySetUp, roles.For(AgencyA, RoleNames.Admin));
        // A's own administrator, working in A: the row does not grant it.
        Assert.False(roles.IsGrantedToUser(AgencyA, AgencyA, user, Permissions.AgencySetUp, IsAdmin));
        Assert.False(roles.IsGranted(AgencyA, Permissions.AgencySetUp, IsAdmin));
        // A jurisdiction admin who is a member of both, working in either: decided by the home agency alone.
        Assert.True(roles.IsGrantedToUser(AgencyA, Guid.Empty, user, Permissions.AgencySetUp, IsAdmin));
        Assert.True(roles.IsGrantedToUser(AgencyB, Guid.Empty, user, Permissions.AgencySetUp, IsAdmin));
    }

    [Fact]
    public async Task The_HTTP_current_user_asks_the_agency_in_its_claim_and_Super_keeps_its_own_powers()
    {
        ActAs(RoleNames.Admin, AgencyA);
        await SetOfficer(RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.IncidentRead), expectedVersion: 0);

        using var scope = _provider.CreateScope();
        var roles = scope.ServiceProvider.GetRequiredService<IAgencyRolePermissions>();
        ICurrentUserContext As(params Claim[] claims) => new HttpCurrentUserContext(
            new FixedHttpContext(new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) }),
            roles,
            new ConfigurationBuilder().Build());

        var officerInA = As(new Claim(ClaimTypes.Role, RoleNames.Officer), new Claim("agency", AgencyA.ToString()));
        var officerInB = As(new Claim(ClaimTypes.Role, RoleNames.Officer), new Claim("agency", AgencyB.ToString()));
        var super = As(new Claim(ClaimTypes.Role, RoleNames.Super));   // no agency claim
        var signedOut = new HttpCurrentUserContext(
            new FixedHttpContext(new DefaultHttpContext()), roles, new ConfigurationBuilder().Build());

        Assert.False(officerInA.HasPermission(Permissions.IncidentRead));
        Assert.True(officerInA.HasPermission(Permissions.IncidentWrite));
        Assert.True(officerInB.HasPermission(Permissions.IncidentRead));
        Assert.True(super.HasPermission(Permissions.SuperJurisdictions));
        Assert.False(super.HasPermission(Permissions.IncidentRead));
        Assert.False(signedOut.HasPermission(Permissions.IncidentRead));
    }

    [Fact]
    public async Task Lock_takeover_may_name_a_role_only_once_it_edits_records_in_the_agency()
    {
        ActAs(RoleNames.Admin, AgencyA);
        var setting = new SetAgencyConfigurationCommand(ConfigurationKeys.LockTakeoverRoles, "Supervisor,Dispatcher");

        var ex = await Assert.ThrowsAsync<ValidationException>(() => Send(setting));
        Assert.Contains("Dispatcher cannot edit records or see who holds a lock in this agency", ex.Message);

        var dispatcher = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Dispatcher);
        await Send(new SetAgencyRolePermissionsCommand(
            RoleNames.Dispatcher, [.. dispatcher.Permissions, Permissions.RecordsWrite], dispatcher.Version));

        await Send(setting);

        // A takeover also needs records.read (1.25 PR 15): a role that edits records without it is refused too.
        var supervisor = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Supervisor);
        await Send(new SetAgencyRolePermissionsCommand(
            RoleNames.Supervisor, supervisor.Permissions.Where(p => p != Permissions.RecordsRead).ToList(), supervisor.Version));
        var withoutRead = await Assert.ThrowsAsync<ValidationException>(() => Send(setting));
        Assert.Contains("Supervisor cannot edit records or see who holds a lock in this agency", withoutRead.Message);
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

    /// <summary>One request's context per user; <see cref="HttpContextAccessor"/> shares one across instances.</summary>
    private sealed class FixedHttpContext(HttpContext context) : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get => context; set { } }
    }

    private sealed class NoUserNames : IUserLookupService
    {
        public Task<string?> GetDisplayNameAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task<Dictionary<Guid, string>> GetDisplayNamesAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Dictionary<Guid, string>());
    }
}
