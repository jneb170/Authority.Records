using FluentValidation;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Roles.Commands.ResetAgencyRole;
using Modules.Records.Application.Roles.Commands.SetAgencyRoleGrants;
using Modules.Records.Application.Roles.Commands.SetAgencyRolePermissions;
using Modules.Records.Application.Roles.Queries.GetAgencyRoles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;
using Infrastructure.IntegrationTests.TestInfrastructure;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// Roadmap 1.3R PR 3a, roles as data, through the real pipeline on SQLite: the checks walk the agency's own roles, default
/// and custom, not the code's list (R12's first step); a retired role grants nothing (R5) and a key the agency does not have
/// holds nothing; the grants and reset requests take custom roles (R2, R8) and refuse a retired one; and a change that
/// widens restricted access needs the request's confirmation, named on its audit row (R10). Custom rows are stored
/// directly: the requests that make them are 1.3R PR 3a's second part.
/// </summary>
public sealed class CustomAgencyRoleTests : IDisposable
{
    private static readonly Guid JurisdictionId = Guid.NewGuid();
    private static readonly Guid AgencyA = Guid.NewGuid();
    private static readonly Guid AgencyB = Guid.NewGuid();
    private const string Reserve = "custom-abcdef123456";

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Actor _actor = new();

    public CustomAgencyRoleTests()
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
        services.AddSingleton<IUserRoleStore, NoAccountsRoleStore>();
        services.AddApplication();

        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task A_custom_role_is_one_of_its_agencys_roles_and_holds_nothing_elsewhere()
    {
        await StoreAsync(AgencyA, AgencyRole.CreateCustom(JurisdictionId, AgencyA, Reserve, "Reserve officer", "Part-time",
            RoleNames.Officer, [Permissions.IncidentRead, $"{Permissions.IncidentWrite}@own"], RoleGrants.StoredDefaults(RoleNames.Officer)));
        var roles = Roles();

        Assert.Equal([.. RoleNames.Agency, Reserve], roles.ActiveRoles(AgencyA));
        Assert.Equal(RoleNames.Agency, roles.ActiveRoles(AgencyB));
        Assert.True(roles.For(AgencyA, Reserve).SetEquals([Permissions.IncidentRead, Permissions.IncidentWrite]));
        Assert.Equal(PermissionScope.Own, roles.GrantsFor(AgencyA, Reserve)[Permissions.IncidentWrite]);
        Assert.Empty(roles.For(AgencyB, Reserve));
        // The reads and refusals name it as the agency does (a permission's holders, the separation rules' roles).
        Assert.Equal("Reserve officer", roles.NameOf(AgencyA, Reserve));
        Assert.Equal(Reserve, roles.NameOf(AgencyB, Reserve));
        Assert.Equal("Patrol officer", roles.NameOf(AgencyA, RoleNames.Officer));

        // The checks walk the agency's roles, so whoever holds it (from 1.3R PR 5b, by assignment) holds what it grants, in
        // that agency only. Today nobody can: no custom key is an Identity role.
        Assert.True(roles.IsGranted(AgencyA, Guid.NewGuid(), Permissions.IncidentRead, r => r == Reserve));
        Assert.Equal(PermissionScope.Own, roles.ScopeOf(AgencyA, Guid.NewGuid(), Permissions.IncidentWrite, r => r == Reserve));
        Assert.False(roles.IsGranted(AgencyA, Guid.NewGuid(), Permissions.CaseWork, r => r == Reserve));
        Assert.False(roles.IsGranted(AgencyB, Guid.NewGuid(), Permissions.IncidentRead, r => r == Reserve));
        Assert.True(roles.GrantedBy(AgencyA, r => r == Reserve).SetEquals([Permissions.IncidentRead, Permissions.IncidentWrite]));
        Assert.Equal([Reserve], UserRoleAssignmentRule.UnknownRoles([Reserve]));

        ActAs(RoleNames.Admin, AgencyA);
        var listed = (await Send(new GetAgencyRolesQuery())).Last();
        Assert.Equal((Reserve, "Reserve officer", "Part-time", "Custom", RoleNames.Officer, false, true),
            (listed.Name, listed.DisplayName, listed.Description, listed.Kind, listed.BasedOn, listed.IsRetired, listed.IsCustomized));
        Assert.Equal([Permissions.IncidentRead, Permissions.IncidentWrite], listed.Permissions);
        Assert.Equal(RolePermissions.For(RoleNames.Officer).Order(StringComparer.Ordinal), listed.DefaultPermissions.Order(StringComparer.Ordinal));
        Assert.Empty(listed.LockedPermissions);

        ActAs(RoleNames.Admin, AgencyB);
        Assert.DoesNotContain(await Send(new GetAgencyRolesQuery()), r => r.Name == Reserve);
        // Another agency's custom key is not one of this agency's roles: not found, to change or to reset.
        var elsewhere = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new SetAgencyRoleGrantsCommand(
            Reserve, [new RoleGrantInput(Permissions.IncidentRead, "agency")], listed.Version, ConfirmRestrictedAccess: false)));
        Assert.Equal("Role not found.", elsewhere.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ResetAgencyRoleCommand(Reserve, listed.Version, false)));
        Assert.Equal(Permissions.IncidentRead + " " + Permissions.IncidentWrite + "@own", (await RowAsync(Reserve)).Permissions);
    }

    [Fact]
    public async Task A_retired_role_grants_nothing_keeps_its_grants_and_refuses_changes()
    {
        var officer = AgencyRole.Create(JurisdictionId, AgencyA, RoleNames.Officer);
        officer.Retire(new DateTime(2026, 12, 10, 15, 0, 0, DateTimeKind.Utc));
        await StoreAsync(AgencyA, officer);
        var roles = Roles();

        Assert.DoesNotContain(RoleNames.Officer, roles.ActiveRoles(AgencyA));
        Assert.Empty(roles.For(AgencyA, RoleNames.Officer));
        Assert.Empty(roles.GrantsFor(AgencyA, RoleNames.Officer));
        Assert.Null(roles.ScopeOf(AgencyA, Guid.NewGuid(), Permissions.IncidentRead, r => r == RoleNames.Officer));
        ActAs(RoleNames.Officer, AgencyA);
        Assert.False(CurrentUserHas(Permissions.IncidentRead));
        // Another agency's Officer role is its own.
        ActAs(RoleNames.Officer, AgencyB);
        Assert.True(CurrentUserHas(Permissions.IncidentRead));

        ActAs(RoleNames.Admin, AgencyA);
        Assert.DoesNotContain(await Send(new GetAgencyRolesQuery()), r => r.Name == RoleNames.Officer);
        var listed = (await Send(new GetAgencyRolesQuery(IncludeRetired: true))).Single(r => r.Name == RoleNames.Officer);
        Assert.True(listed.IsRetired);
        Assert.Equal("Default", listed.Kind);
        Assert.Equal(RolePermissions.For(RoleNames.Officer).Order(StringComparer.Ordinal), listed.Permissions.Order(StringComparer.Ordinal));

        var grants = await Assert.ThrowsAsync<RoleRetiredException>(() => Send(new SetAgencyRoleGrantsCommand(
            RoleNames.Officer, [new RoleGrantInput(Permissions.IncidentRead, "agency")], listed.Version)));
        Assert.Equal(RoleNames.Officer, grants.Role);
        await Assert.ThrowsAsync<RoleRetiredException>(() => Send(new ResetAgencyRoleCommand(RoleNames.Officer, listed.Version)));
    }

    [Fact]
    public async Task A_key_the_agency_does_not_have_holds_nothing_and_is_not_found()
    {
        // A row the code does not know: a key no default role has, and a custom row whose key no custom role can have.
        var ghost = AgencyRole.Create(JurisdictionId, AgencyA, "Ghost");
        ghost.SetPermissions([Permissions.IncidentRead], []);
        var misshapen = AgencyRole.CreateCustom(JurisdictionId, AgencyA, "custom-NOT-A-KEY", "Odd", null, null, [Permissions.IncidentRead], null);
        await StoreAsync(AgencyA, ghost, misshapen);
        var roles = Roles();

        Assert.Equal(RoleNames.Agency, roles.ActiveRoles(AgencyA));
        foreach (var key in new[] { "Ghost", "custom-NOT-A-KEY", "custom-zzzzzzzzzzzz" })
        {
            Assert.Empty(roles.For(AgencyA, key));
            Assert.False(roles.IsGranted(AgencyA, Guid.NewGuid(), Permissions.IncidentRead, r => r == key), key);
        }

        ActAs(RoleNames.Admin, AgencyA);
        Assert.Equal(RoleNames.Agency, (await Send(new GetAgencyRolesQuery(IncludeRetired: true))).Select(r => r.Name));
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new SetAgencyRoleGrantsCommand(
            "custom-zzzzzzzzzzzz", [new RoleGrantInput(Permissions.IncidentRead, "agency")], 0)));
        Assert.Equal("Role not found.", missing.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ResetAgencyRoleCommand("custom-zzzzzzzzzzzz", 0)));
        // A key shaped as neither is refused before anything is read.
        await Assert.ThrowsAsync<ValidationException>(() => Send(new ResetAgencyRoleCommand("Ghost", 0)));
    }

    [Fact]
    public async Task A_custom_roles_grants_always_store_a_list_and_a_reset_stores_its_based_on_default()
    {
        await StoreAsync(AgencyA,
            AgencyRole.CreateCustom(JurisdictionId, AgencyA, Reserve, "Reserve officer", null, RoleNames.Officer,
                [Permissions.IncidentRead, $"{Permissions.IncidentWrite}@own"], RoleGrants.StoredDefaults(RoleNames.Officer)),
            AgencyRole.CreateCustom(JurisdictionId, AgencyA, "custom-000000000001", "Volunteer", null, null, [Permissions.IncidentRead], null));
        ActAs(RoleNames.Admin, AgencyA);
        var reserve = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == Reserve);

        var version = await Send(new SetAgencyRoleGrantsCommand(Reserve, [new RoleGrantInput(Permissions.IncidentRead, "agency")], reserve.Version));
        Assert.True(version > reserve.Version);
        Assert.Equal(Permissions.IncidentRead, (await RowAsync(Reserve)).Permissions);

        // Reset gives it the default it is based on as that is now, stored as its own list: it does not follow it (R2, R8).
        await Send(new ResetAgencyRoleCommand(Reserve, version));
        var row = await RowAsync(Reserve);
        Assert.NotNull(row.Permissions);
        Assert.True(RoleGrants.Held(row).OrderBy(g => g.Key).SequenceEqual(RoleGrants.Defaults(RoleNames.Officer).OrderBy(g => g.Key)));
        Assert.Equal(string.Join(' ', RoleGrants.StoredDefaults(RoleNames.Officer).Order(StringComparer.Ordinal)), row.DefaultsSeen);

        // A role made empty is based on no default: a reset leaves it holding nothing.
        var volunteer = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == "custom-000000000001");
        Assert.Empty(volunteer.DefaultPermissions);
        await Send(new ResetAgencyRoleCommand("custom-000000000001", volunteer.Version));
        Assert.Equal(string.Empty, (await RowAsync("custom-000000000001")).Permissions);
    }

    [Fact]
    public async Task Every_save_of_a_default_role_records_the_default_it_was_made_against()
    {
        ActAs(RoleNames.Admin, AgencyA);
        var officer = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Officer);

        await Send(new SetAgencyRoleGrantsCommand(RoleNames.Officer,
            officer.Grants.Where(g => g.Permission != Permissions.CaseWork).Select(g => new RoleGrantInput(g.Permission, g.Scope)).ToList(),
            officer.Version));

        var row = await RowAsync(RoleNames.Officer);
        Assert.Equal(string.Join(' ', RoleGrants.StoredDefaults(RoleNames.Officer).Order(StringComparer.Ordinal)), row.DefaultsSeen);
        Assert.True(RoleGrants.DefaultsSeen(row).SetEquals(RoleGrants.StoredDefaults(RoleNames.Officer)));
    }

    [Fact]
    public async Task Giving_restricted_access_through_the_grants_needs_the_confirmation_and_its_row_names_it()
    {
        await AdminAlsoHoldsAsync(Permissions.RestrictedJuvenile, Permissions.RestrictedSensitive);
        ActAs(RoleNames.Admin, AgencyA);
        var officer = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Officer);
        List<RoleGrantInput> withJuvenile =
            [.. officer.Grants.Select(g => new RoleGrantInput(g.Permission, g.Scope)), new(Permissions.RestrictedJuvenile, "agency")];

        // The HTTP API always sends the confirmation, false when its body leaves it out.
        var refused = await Assert.ThrowsAsync<ConfirmationRequiredException>(() =>
            Send(new SetAgencyRoleGrantsCommand(RoleNames.Officer, withJuvenile, officer.Version, ConfirmRestrictedAccess: false)));
        Assert.Equal([Permissions.RestrictedJuvenile], refused.Permissions);
        Assert.Null(await RowOrNullAsync(RoleNames.Officer));

        var version = await Send(new SetAgencyRoleGrantsCommand(RoleNames.Officer, withJuvenile, officer.Version, ConfirmRestrictedAccess: true));
        Assert.Contains(Permissions.RestrictedJuvenile, Roles().For(AgencyA, RoleNames.Officer));

        // Taking it away again widens nothing, so needs nothing.
        await Send(new SetAgencyRoleGrantsCommand(RoleNames.Officer, withJuvenile.SkipLast(1).ToList(), version, ConfirmRestrictedAccess: false));

        var messages = await RoleMessagesAsync();
        Assert.Equal(2, messages.Count);
        Assert.StartsWith("Role Officer changed (confirmed as restricted access or limited to units: restricted.juvenile): added restricted.juvenile", messages[0]);
        Assert.DoesNotContain("confirmed", messages[1]);
    }

    [Fact]
    public async Task A_reset_that_gives_restricted_access_back_needs_the_confirmation()
    {
        await AdminAlsoHoldsAsync(Permissions.RestrictedJuvenile, Permissions.RestrictedSensitive);
        ActAs(RoleNames.Admin, AgencyA);
        var command = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Command);
        var version = await Send(new SetAgencyRoleGrantsCommand(RoleNames.Command,
            command.Grants.Where(g => g.Permission != Permissions.RestrictedSensitive).Select(g => new RoleGrantInput(g.Permission, g.Scope)).ToList(),
            command.Version, ConfirmRestrictedAccess: false));

        var refused = await Assert.ThrowsAsync<ConfirmationRequiredException>(() => Send(new ResetAgencyRoleCommand(RoleNames.Command, version, false)));
        Assert.Equal([Permissions.RestrictedSensitive], refused.Permissions);

        await Send(new ResetAgencyRoleCommand(RoleNames.Command, version, ConfirmRestrictedAccess: true));
        Assert.Null((await RowAsync(RoleNames.Command)).Permissions);
        var message = (await RoleMessagesAsync()).Last();
        Assert.Contains("It now follows the default.", message);
        Assert.StartsWith("Role Command changed (confirmed as restricted access or limited to units: restricted.sensitive): added restricted.sensitive", message);
    }

    [Fact]
    public async Task The_blazor_roles_page_asks_no_confirmation_until_the_react_screen_replaces_it()
    {
        await AdminAlsoHoldsAsync(Permissions.RestrictedJuvenile);
        ActAs(RoleNames.Admin, AgencyA);
        var officer = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Officer);

        // The page's three saves send no confirmation (null): its save, its "Use the Default", and "Use the Default" followed
        // by a change. Nothing is checked or recorded as confirmed.
        var version = await Send(new SetAgencyRolePermissionsCommand(RoleNames.Officer, [.. officer.Permissions, Permissions.RestrictedJuvenile], officer.Version));
        Assert.Contains(Permissions.RestrictedJuvenile, Roles().For(AgencyA, RoleNames.Officer));
        version = await Send(new ResetAgencyRoleCommand(RoleNames.Officer, version));
        Assert.DoesNotContain(Permissions.RestrictedJuvenile, Roles().For(AgencyA, RoleNames.Officer));
        await Send(new SetAgencyRoleGrantsCommand(RoleNames.Officer,
            [.. officer.Grants.Select(g => new RoleGrantInput(g.Permission, g.Scope)), new(Permissions.RestrictedJuvenile, "agency")], version));
        Assert.Contains(Permissions.RestrictedJuvenile, Roles().For(AgencyA, RoleNames.Officer));
        Assert.All(await RoleMessagesAsync(), m => Assert.DoesNotContain("confirmed", m));
    }

    [Fact]
    public async Task A_separation_refusal_names_a_custom_role_as_the_agency_does()
    {
        await StoreAsync(AgencyA, AgencyRole.CreateCustom(JurisdictionId, AgencyA, Reserve, "Reserve officer", null, RoleNames.Officer,
            [Permissions.IncidentRead], RoleGrants.StoredDefaults(RoleNames.Officer)));
        ActAs(RoleNames.Admin, AgencyA);
        await Send(new Modules.Records.Application.Roles.Commands.AddPermissionConflict.AddPermissionConflictCommand(
            Permissions.IncidentApprove, Permissions.IncidentVoid, Modules.Records.Domain.Common.SeparationModes.Enforce));
        var reserve = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == Reserve);

        var refused = await Assert.ThrowsAsync<SeparationOfDutiesRefusedException>(() => Send(new SetAgencyRoleGrantsCommand(Reserve,
            [new(Permissions.IncidentRead, "agency"), new(Permissions.IncidentApprove, "agency"), new(Permissions.IncidentVoid, "agency")],
            reserve.Version, ConfirmRestrictedAccess: false)));
        Assert.Contains("the Reserve officer role can't hold", refused.Message);
        Assert.DoesNotContain(Reserve, refused.Message);
    }

    // The agency's Admin role, edited directly (as an earlier release or another path could have), to hold restricted access
    // as well, so its holder may give it (D37) and the confirmation is what is tested.
    private async Task AdminAlsoHoldsAsync(params string[] permissions)
    {
        var admin = AgencyRole.Create(JurisdictionId, AgencyA, RoleNames.Admin);
        admin.SetPermissions([.. RoleGrants.StoredDefaults(RoleNames.Admin), .. permissions], RoleGrants.StoredDefaults(RoleNames.Admin).ToArray());
        admin.ClearDomainEvents();
        await StoreAsync(AgencyA, admin);
    }

    private async Task StoreAsync(Guid agencyId, params AgencyRole[] rows)
    {
        var previous = _actor.AgencyId;
        _actor.AgencyId = agencyId;
        await using (var db = CreateDb())
        {
            foreach (var row in rows)
                row.ClearDomainEvents();
            db.AgencyRoles.AddRange(rows);
            await db.SaveChangesAsync();
        }
        _actor.AgencyId = previous;
        Roles().Invalidate(agencyId);
    }

    private async Task<AgencyRole> RowAsync(string key) => (await RowOrNullAsync(key))!;

    private async Task<AgencyRole?> RowOrNullAsync(string key)
    {
        await using var db = CreateDb();
        return await db.AgencyRoles.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(r => r.AgencyId == AgencyA && r.RoleName == key);
    }

    private async Task<List<string>> RoleMessagesAsync()
    {
        await using var db = CreateDb();
        return (await db.AuditLogReadModels.IgnoreQueryFilters()
                .Where(a => a.RecordType == "Role" && a.ActionType == "PermissionsChanged")
                .Select(a => new { a.OccurredOnUtc, a.Message }).ToListAsync())
            .OrderBy(a => a.OccurredOnUtc).Select(a => a.Message).ToList();
    }

    private IAgencyRolePermissions Roles() => _provider.GetRequiredService<IAgencyRolePermissions>();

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
        public Guid AgencyId { get; set; } = AgencyA;
        public Guid UserId { get; } = Guid.NewGuid();
    }

    private sealed class ActorTenantProvider(Actor actor) : ITenantProvider
    {
        public Guid GetJurisdictionId() => JurisdictionId;
        public Guid GetAgencyId() => actor.AgencyId;
        public Guid GetUserId() => actor.UserId;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    private sealed class AgencyRoleUser(Actor actor, IAgencyRolePermissions roles) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => roleName == actor.Role;
        public bool HasPermission(string permission) => roles.IsGranted(actor.AgencyId, actor.UserId, permission, IsInRole);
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
