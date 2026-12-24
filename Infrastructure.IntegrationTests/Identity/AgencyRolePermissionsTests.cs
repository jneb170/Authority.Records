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
using Modules.Records.Application.Roles.Commands.SetAgencyRoleGrants;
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
    private readonly TestRecordsCustodians _custodians = new();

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
        services.AddSingleton<IRecordsCustodians>(_custodians);
        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        services.AddSingleton<IUserRoleStore, Infrastructure.IntegrationTests.TestInfrastructure.NoAccountsRoleStore>();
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
        Assert.Equal([Permissions.ConfigRead, Permissions.AdminUsers, Permissions.AdminRoles], roles.Single(r => r.Name == RoleNames.Admin).LockedPermissions);
    }

    [Fact]
    public void A_new_agency_resolves_every_role_to_the_default_role_set()
    {
        // Roadmap 1.3 PR 6: an agency with no role rows (a new one, or the demo after its reset) holds the new defaults,
        // with their scopes.
        var agency = Guid.NewGuid();
        using var scope = _provider.CreateScope();
        var roles = scope.ServiceProvider.GetRequiredService<IAgencyRolePermissions>();

        Assert.Equal(14, RoleNames.Agency.Count);
        foreach (var role in RoleNames.Agency)
        {
            Assert.True(roles.For(agency, role).SetEquals(RolePermissions.For(role)), role);
            Assert.Equal(
                Modules.Records.Application.Roles.RoleGrants.Defaults(role).OrderBy(g => g.Key, StringComparer.Ordinal),
                roles.GrantsFor(agency, role).OrderBy(g => g.Key, StringComparer.Ordinal));
        }
        Assert.Equal(PermissionScope.Own, roles.ScopeOf(agency, Guid.NewGuid(), Permissions.IncidentWrite, r => r == RoleNames.Officer));
        Assert.Equal(PermissionScope.Unit, roles.ScopeOf(agency, Guid.NewGuid(), Permissions.CaseSupervise, r => r == RoleNames.InvestigationsSupervisor));
        Assert.Null(roles.ScopeOf(agency, Guid.NewGuid(), Permissions.CaseSupervise, r => r == RoleNames.Supervisor));
        Assert.False(roles.IsGranted(agency, Permissions.IncidentRead, r => r == RoleNames.Dispatcher));
        // The demo account holds both supervisors, so it still screens cases (the demo script).
        Assert.True(roles.IsGranted(agency, Permissions.CaseSupervise, r => r is RoleNames.Supervisor or RoleNames.InvestigationsSupervisor));
    }

    [Fact]
    public async Task A_legacy_role_holds_what_it_held_before_the_default_role_set_until_it_is_reset()
    {
        // D26: kept on its legacy basis by the upgrade (LegacyRoleBasis), with no list of its own.
        long version;
        await using (var db = CreateDb())
        {
            foreach (var role in new[] { RoleNames.Officer, RoleNames.Supervisor, RoleNames.Dispatcher })
            {
                var row = AgencyRole.Create(JurisdictionId, AgencyA, role);
                Assert.True(row.KeepOnLegacyBasis(Modules.Records.Application.Roles.RoleGrants.KeptByLegacyBasis(role)));
                db.AgencyRoles.Add(row);
            }
            await db.SaveChangesAsync();
            version = (await db.AgencyRoles.SingleAsync(r => r.RoleName == RoleNames.Officer)).Version;
        }

        using (var scope = _provider.CreateScope())
        {
            var roles = scope.ServiceProvider.GetRequiredService<IAgencyRolePermissions>();
            Assert.True(roles.For(AgencyA, RoleNames.Officer).SetEquals(RolePermissions.Legacy(RoleNames.Officer).Union(RolePermissions.For(RoleNames.Officer))));
            Assert.Equal(PermissionScope.Agency, roles.ScopeOf(AgencyA, Guid.NewGuid(), Permissions.IncidentWrite, r => r == RoleNames.Officer));
            Assert.Equal(PermissionScope.Agency, roles.ScopeOf(AgencyA, Guid.NewGuid(), Permissions.CaseSupervise, r => r == RoleNames.Supervisor));
            Assert.True(roles.IsGranted(AgencyA, Permissions.IncidentRead, r => r == RoleNames.Dispatcher));
            // Another agency, with no rows, has the new defaults.
            Assert.Equal(PermissionScope.Own, roles.ScopeOf(AgencyB, Guid.NewGuid(), Permissions.IncidentWrite, r => r == RoleNames.Officer));
            Assert.False(roles.IsGranted(AgencyB, Permissions.IncidentRead, r => r == RoleNames.Dispatcher));
        }

        // The Roles screens show it as changed, on its legacy basis; saving it as it stands keeps it so.
        ActAs(RoleNames.Admin, AgencyA);
        var officer = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Officer);
        Assert.True(officer.IsCustomized);
        Assert.Equal(AgencyRole.LegacyBasis, officer.Basis);
        Assert.Equal("Patrol officer", officer.DisplayName);
        Assert.Contains(new RoleGrantDto(Permissions.IncidentWrite, "agency"), officer.Grants);
        Assert.Equal(version, await Send(new SetAgencyRoleGrantsCommand(
            RoleNames.Officer, [.. officer.Grants.Select(g => new RoleGrantInput(g.Permission, g.Scope))], version, false)));
        await using (var db = CreateDb())
            Assert.True((await db.AgencyRoles.SingleAsync(r => r.RoleName == RoleNames.Officer)).IsLegacy);

        // A reset puts it on the new default, recorded as removing what it kept.
        await Send(new Modules.Records.Application.Roles.Commands.ResetAgencyRole.ResetAgencyRoleCommand(RoleNames.Officer, version, true));
        officer = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Officer);
        Assert.False(officer.IsCustomized);
        Assert.Null(officer.Basis);
        Assert.Contains(new RoleGrantDto(Permissions.IncidentWrite, "own"), officer.Grants);
        await using (var db = CreateDb())
        {
            var message = await db.AuditLogReadModels.Where(a => a.RecordType == "Role" && a.ActionType == "PermissionsChanged")
                .Select(a => a.Message).SingleAsync();
            Assert.StartsWith("Role Officer changed: added arrest.write@own", message);
            Assert.Contains("removed arrest.write", message);
            Assert.EndsWith("It now follows the default.", message);
        }
    }

    [Fact]
    public async Task A_permission_is_held_only_with_what_it_requires_and_a_role_is_saved_only_with_it()
    {
        // D34: a row stored around the command (by hand, or before D34) with incident.write and no incident.read.
        await using (var db = CreateDb())
        {
            var officer = AgencyRole.Create(JurisdictionId, AgencyA, RoleNames.Officer);
            officer.SetPermissions([Permissions.IncidentWrite, Permissions.NameRead, Permissions.NameWrite], RolePermissions.For(RoleNames.Officer).ToArray());
            db.AgencyRoles.Add(officer);
            await db.SaveChangesAsync();
        }

        ActAs(RoleNames.Officer, AgencyA);
        Assert.False(CurrentUserHas(Permissions.IncidentWrite)); // only the dependent permission is lost
        Assert.True(CurrentUserHas(Permissions.NameWrite));
        Assert.True(CurrentUserHas(Permissions.NameRead));

        // No save stores such a role; the refusal names both.
        ActAs(RoleNames.Admin, AgencyB);
        var refused = await Assert.ThrowsAsync<ValidationException>(() => SetOfficer([Permissions.IncidentWrite, Permissions.NameRead], 0));
        Assert.Contains("incident.write needs incident.read", refused.Message);
    }

    [Fact]
    public async Task An_editor_who_holds_a_write_without_its_read_does_not_hold_it_to_give()
    {
        // D34 with D37: the editor's own role, stored around the command, holds name.write without name.read, so the editor
        // holds no name.write and may not give it.
        await using (var db = CreateDb())
        {
            var admin = AgencyRole.Create(JurisdictionId, AgencyA, RoleNames.Admin);
            admin.SetPermissions([Permissions.AdminRoles, Permissions.AdminUsers, Permissions.NameWrite], RolePermissions.For(RoleNames.Admin).ToArray());
            db.AgencyRoles.Add(admin);
            await db.SaveChangesAsync();
        }

        ActAs(RoleNames.Admin, AgencyA);
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(RoleSaves.Of(
            RoleNames.Dispatcher, [.. RolePermissions.For(RoleNames.Dispatcher).Where(p => p is Permissions.NameRead), Permissions.NameWrite], 0)));
        Assert.Contains(Permissions.NameWrite, refused.Message);
    }

    [Fact]
    public async Task Taking_a_permission_from_a_role_refuses_it_in_that_agency_only()
    {
        ActAs(RoleNames.Admin, AgencyA);
        // incident.write goes with it: a role holds it only with incident.read (D34).
        await SetOfficer(RolePermissions.For(RoleNames.Officer).Where(p => p is not (Permissions.IncidentRead or Permissions.IncidentWrite)), expectedVersion: 0);

        ActAs(RoleNames.Officer, AgencyA);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetIncidentByIdQuery(Guid.NewGuid())));

        ActAs(RoleNames.Officer, AgencyB);
        Assert.Null(await Send(new GetIncidentByIdQuery(Guid.NewGuid())));
    }

    [Fact]
    public async Task A_role_save_waits_for_the_gate_the_user_saves_hold()
    {
        // Roadmap 1.3 PR 7c: a role save's separation check and its write do not start while a user save holds the gate, so
        // neither passes the check on the other's old state.
        ActAs(RoleNames.Admin, AgencyA);
        var dispatcher = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Dispatcher);
        Task<long> waiting;
        using (await Modules.Records.Application.Roles.LastAdministratorRule.SerializeAsync(default))
        {
            waiting = Send(RoleSaves.Of(
                RoleNames.Dispatcher, [.. dispatcher.Permissions, Permissions.AuditRead], dispatcher.Version));
            var during = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Dispatcher);
            Assert.DoesNotContain(Permissions.AuditRead, during.Permissions);
            Assert.False(waiting.IsCompleted);
        }

        await waiting.WaitAsync(TimeSpan.FromMinutes(1));
        ActAs(RoleNames.Dispatcher, AgencyA);
        Assert.True(CurrentUserHas(Permissions.AuditRead));
    }

    [Fact]
    public async Task Giving_a_role_a_permission_takes_effect_at_once()
    {
        ActAs(RoleNames.Dispatcher, AgencyA);
        Assert.False(CurrentUserHas(Permissions.AuditRead)); // also puts agency A's roles in the cache

        ActAs(RoleNames.Admin, AgencyA);
        var dispatcher = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Dispatcher);
        await Send(RoleSaves.Of(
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
        var version = await Send(RoleSaves.Of(RoleNames.Admin, withoutAudit, admin.Version));
        Assert.False(CurrentUserHas(Permissions.AuditRead));

        // Nor may they give it to another role, or back to their own, a reset to the default included.
        var dispatcher = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Dispatcher);
        var toDispatcher = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(RoleSaves.Of(
            RoleNames.Dispatcher, [.. dispatcher.Permissions, Permissions.AuditRead, Permissions.RecordsExport], dispatcher.Version)));
        Assert.Contains("You don't hold: audit.read.", toDispatcher.Message);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(RoleSaves.Of(
            RoleNames.Admin, [.. withoutAudit, Permissions.AuditRead], version)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(RoleSaves.Of(
            RoleNames.Admin, RolePermissions.For(RoleNames.Admin).ToList(), version)));
        Assert.False(CurrentUserHas(Permissions.AuditRead));
        ActAs(RoleNames.Dispatcher, AgencyA);
        Assert.False(CurrentUserHas(Permissions.AuditRead));

        // What they hold they may still give, and what a role already has may stay.
        ActAs(RoleNames.Admin, AgencyA);
        await Send(RoleSaves.Of(
            RoleNames.Dispatcher, [.. dispatcher.Permissions, Permissions.RecordsExport], dispatcher.Version));
        var command = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Command);
        Assert.Contains(Permissions.AuditRead, command.Permissions);
        await Send(RoleSaves.Of(
            RoleNames.Command, command.Permissions.Where(p => p != Permissions.RecordsExport).ToList(), command.Version));
        Assert.Contains(Permissions.AuditRead, (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Command).Permissions);

        // Another agency's administrators are not affected.
        ActAs(RoleNames.Admin, AgencyB);
        var dispatcherB = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Dispatcher);
        await Send(RoleSaves.Of(
            RoleNames.Dispatcher, [.. dispatcherB.Permissions, Permissions.AuditRead], dispatcherB.Version));
    }

    [Fact]
    public async Task A_restricted_access_permission_is_never_added_to_a_role_by_an_editor_who_lacks_it()
    {
        // D37 holds for role edits even for restricted access (D27): Admin does not hold protection-order.confidential by
        // default, so it cannot put it on a role, its own or another; only the Records role holds it by default.
        ActAs(RoleNames.Admin, AgencyA);
        var supervisor = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Supervisor);
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(RoleSaves.Of(
            RoleNames.Supervisor, [.. supervisor.Permissions, Permissions.ProtectionOrderConfidential], supervisor.Version)));
        Assert.Contains(Permissions.ProtectionOrderConfidential, refused.Message);
    }

    /// <summary>Roadmap 1.20 PR 7b (3.3, B1 and B2): what stops for want of a custodian of records is said on the role, and on no other.</summary>
    [Fact]
    public async Task The_custodian_of_records_role_says_what_stops_while_nobody_or_one_person_holds_it()
    {
        ActAs(RoleNames.Admin, AgencyA);
        async Task<string?> NoticeAsync()
        {
            var roles = await Send(new GetAgencyRolesQuery());
            Assert.All(roles, r => Assert.True(r.Notice is null || r.Name == RoleNames.CustodianOfRecords));
            return roles.Single(r => r.Name == RoleNames.CustodianOfRecords).Notice;
        }
        // An agency that sealed nothing is told nothing.
        Assert.Null(await NoticeAsync());

        await using (var db = CreateDb())
        {
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(
                Guid.NewGuid(), JurisdictionId, AgencyB, RestrictableRecordTypes.Arrest, RecordRestrictions.Sealed, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        Assert.Null(await NoticeAsync()); // another agency's
        await using (var db = CreateDb())
        {
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(
                Guid.NewGuid(), JurisdictionId, AgencyA, RestrictableRecordTypes.Arrest, RecordRestrictions.Sealed, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        Assert.StartsWith("This agency holds records a court sealed, and nobody in it holds the Custodian of records role.", await NoticeAsync());

        _custodians.Count = 1;
        Assert.StartsWith("One person holds this role.", await NoticeAsync());
        _custodians.Count = 2;
        Assert.Null(await NoticeAsync());
    }

    /// <summary>Roadmap 1.20 PR 7a (3.3 D18): the law leaves a sealed record to the custodian of records, so no other role takes the permission.</summary>
    [Fact]
    public async Task Only_the_custodian_of_records_role_holds_what_opens_a_sealed_record_and_it_always_does()
    {
        ActAs(RoleNames.Admin, AgencyA);
        var custodian = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.CustodianOfRecords);
        Assert.Contains(Permissions.RestrictedSealed, custodian.Permissions);
        var kept = await Assert.ThrowsAsync<ValidationException>(() => Send(RoleSaves.Of(
            RoleNames.CustodianOfRecords, custodian.Permissions.Where(p => p != Permissions.RestrictedSealed).ToList(), custodian.Version)));
        Assert.Contains("always keeps restricted.sealed, agency-wide, so someone in the agency can always open a sealed record", kept.Message);

        // An editor who holds it, and may change roles, still gives it to nobody else (D37 would let them give what they hold). A
        // row written around the command gives another role nothing either.
        await using (var db = CreateDb())
        {
            var editor = AgencyRole.Create(JurisdictionId, AgencyA, RoleNames.CustodianOfRecords);
            editor.SetPermissions([.. RolePermissions.For(RoleNames.CustodianOfRecords), Permissions.AdminRoles, Permissions.ConfigRead], RolePermissions.For(RoleNames.CustodianOfRecords).ToArray());
            var dispatcher = AgencyRole.Create(JurisdictionId, AgencyA, RoleNames.Dispatcher);
            dispatcher.SetPermissions([Permissions.IncidentRead, Permissions.RestrictedSealed], RolePermissions.For(RoleNames.Dispatcher).ToArray());
            db.AgencyRoles.AddRange(editor, dispatcher);
            await db.SaveChangesAsync();
        }
        using var scope = _provider.CreateScope();
        var stored = scope.ServiceProvider.GetRequiredService<IAgencyRolePermissions>();
        stored.Invalidate(AgencyA);
        ActAs(RoleNames.CustodianOfRecords, AgencyA);
        var roles = await Send(new GetAgencyRolesQuery());
        foreach (var name in new[] { RoleNames.RecordsSupervisor, RoleNames.Records, RoleNames.Command, RoleNames.Admin })
        {
            var role = roles.Single(r => r.Name == name);
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(RoleSaves.Of(
                name, [.. role.Permissions, Permissions.RestrictedSealed], role.Version)));
            Assert.Contains("Only the Custodian of records role can hold restricted.sealed", refused.Message);
        }
        Assert.Equal([Permissions.IncidentRead], roles.Single(r => r.Name == RoleNames.Dispatcher).Permissions);
        Assert.Equal([Permissions.IncidentRead], stored.For(AgencyA, RoleNames.Dispatcher));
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

        var ex = await Assert.ThrowsAsync<ValidationException>(() => Send(RoleSaves.Of(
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

        await Assert.ThrowsAsync<ValidationException>(() => Send(RoleSaves.Of(role, [permission], 0)));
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
            [Permissions.AdminRoles, Permissions.AdminUsers, Permissions.ConfigRead, Permissions.IncidentRead],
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
    public async Task The_HTTP_current_user_asks_the_active_agency_and_Super_keeps_its_own_powers()
    {
        ActAs(RoleNames.Admin, AgencyA);
        await SetOfficer(RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.RecordsPrint), expectedVersion: 0);

        using var scope = _provider.CreateScope();
        var roles = scope.ServiceProvider.GetRequiredService<IAgencyRolePermissions>();
        // The request's agency is the one SessionStateMiddleware resolved (classic B0, D4, D10); the claim is the home agency.
        ICurrentUserContext As(Guid? active, params Claim[] claims)
        {
            var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) };
            if (active is { } agency)
                http.Features.Set(new ActiveAgencyFeature(agency, []));
            return new HttpCurrentUserContext(new FixedHttpContext(http), roles, new ConfigurationBuilder().Build());
        }

        var officerInA = As(AgencyA, new Claim(ClaimTypes.Role, RoleNames.Officer), new Claim("agency", AgencyA.ToString()));
        var officerInB = As(AgencyB, new Claim(ClaimTypes.Role, RoleNames.Officer), new Claim("agency", AgencyB.ToString()));
        var officerOfAInB = As(AgencyB, new Claim(ClaimTypes.Role, RoleNames.Officer), new Claim("agency", AgencyA.ToString()));
        var officerOfBInA = As(AgencyA, new Claim(ClaimTypes.Role, RoleNames.Officer), new Claim("agency", AgencyB.ToString()));
        var super = As(null, new Claim(ClaimTypes.Role, RoleNames.Super));   // no agency claim, no active agency
        var signedOut = new HttpCurrentUserContext(
            new FixedHttpContext(new DefaultHttpContext()), roles, new ConfigurationBuilder().Build());

        Assert.False(officerInA.HasPermission(Permissions.RecordsPrint));
        Assert.True(officerInA.HasPermission(Permissions.IncidentWrite));
        Assert.True(officerInB.HasPermission(Permissions.RecordsPrint));
        // The active agency's version of the role decides, not the home agency's.
        Assert.True(officerOfAInB.HasPermission(Permissions.RecordsPrint));
        Assert.False(officerOfBInA.HasPermission(Permissions.RecordsPrint));
        Assert.True(super.HasPermission(Permissions.SuperJurisdictions));
        Assert.False(super.HasPermission(Permissions.IncidentRead));
        Assert.False(signedOut.HasPermission(Permissions.IncidentRead));
    }

    [Fact]
    public void The_HTTP_current_user_takes_a_jurisdiction_level_power_from_the_home_agency_wherever_it_works()
    {
        using var scope = _provider.CreateScope();
        var roles = scope.ServiceProvider.GetRequiredService<IAgencyRolePermissions>();
        ICurrentUserContext AdminOf(Guid home, Guid active)
        {
            var http = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.Role, RoleNames.Admin), new Claim("agency", home.ToString())], "test")),
            };
            http.Features.Set(new ActiveAgencyFeature(active, []));
            return new HttpCurrentUserContext(new FixedHttpContext(http), roles, new ConfigurationBuilder().Build());
        }

        // A jurisdiction administrator (no home agency) holds it in whichever member agency it works in; an agency's own
        // administrator holds it in none, its own included (RolePermissions.IsGrantedInJurisdiction).
        Assert.True(AdminOf(Guid.Empty, AgencyA).HasPermission(Permissions.AgencySetUp));
        Assert.True(AdminOf(Guid.Empty, AgencyB).HasPermission(Permissions.AgencySetUp));
        Assert.False(AdminOf(AgencyA, AgencyA).HasPermission(Permissions.AgencySetUp));
        Assert.False(AdminOf(AgencyA, AgencyB).HasPermission(Permissions.AgencySetUp));
    }

    [Fact]
    public async Task Lock_takeover_may_name_a_role_only_once_it_edits_records_in_the_agency()
    {
        ActAs(RoleNames.Admin, AgencyA);
        var setting = new SetAgencyConfigurationCommand(ConfigurationKeys.LockTakeoverRoles, "Supervisor,Dispatcher");

        var ex = await Assert.ThrowsAsync<ValidationException>(() => Send(setting));
        Assert.Contains("Dispatcher cannot edit records or see who holds a lock in this agency", ex.Message);

        var dispatcher = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Dispatcher);
        await Send(RoleSaves.Of(
            RoleNames.Dispatcher, [.. dispatcher.Permissions, Permissions.RecordsWrite], dispatcher.Version));

        await Send(setting);

        // A takeover also needs records.read (1.25 PR 15): a role that edits records without it is refused too.
        var supervisor = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Supervisor);
        // records.write and records.delete go with it: a role holds them only with records.read (D34).
        await Send(RoleSaves.Of(
            RoleNames.Supervisor,
            supervisor.Permissions.Where(p => p is not (Permissions.RecordsRead or Permissions.RecordsWrite or Permissions.RecordsDelete)).ToList(),
            supervisor.Version));
        var withoutRead = await Assert.ThrowsAsync<ValidationException>(() => Send(setting));
        Assert.Contains("Patrol supervisor cannot edit records or see who holds a lock in this agency", withoutRead.Message);
    }

    private Task<long> SetOfficer(IEnumerable<string> permissions, long expectedVersion)
        => Send(RoleSaves.Of(RoleNames.Officer, permissions.ToList(), expectedVersion));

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
