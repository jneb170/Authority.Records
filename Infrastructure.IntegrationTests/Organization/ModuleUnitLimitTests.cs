using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.ModuleAccess.Commands.SetAgencyModule;
using Modules.Records.Application.ModuleAccess.Commands.SetAgencyModuleUnits;
using Modules.Records.Application.ModuleAccess.Queries.GetAgencyModules;
using Modules.Records.Application.Organization.Commands;
using Infrastructure.IntegrationTests.Identity;
using Modules.Records.Application.Roles.Queries.GetAgencyRoles;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Organization;

namespace Infrastructure.IntegrationTests.Organization;

/// <summary>
/// Roadmap 1.3, "Module limited to units": once an agency limits a module to some units, only members of those units
/// (and of the units beneath them) hold the module's permissions, through the same check every guard asks; everyone
/// else in the agency, administrators included, holds none of them. Lifting the limit restores them; core modules cannot
/// be limited. The limit applies whatever <c>OrganizationScope</c> says (decision D8).
/// </summary>
public sealed class ModuleUnitLimitTests : OrganizationHarness
{
    private Guid _patrol;
    private Guid _squad;
    private Guid _investigations;

    /// <summary>Patrol &gt; Squad A, and Investigations. OfficerA is in Squad A, OfficerA2 in Investigations, OfficerA3 nowhere.</summary>
    private async Task ArrangeAsync()
    {
        _patrol = await CreateUnitAsync("Patrol", kind: OrgUnitKind.Division);
        _squad = await CreateUnitAsync("Squad A", _patrol);
        _investigations = await CreateUnitAsync("Investigations");
        await AssignAsync(OfficerA, _squad, Today.AddDays(-10));
        await AssignAsync(OfficerA2, _investigations, Today.AddDays(-10));
    }

    private async Task<long> LimitAsync(string module, params Guid[] units)
    {
        AsAdminA();
        var version = (await Send(new GetAgencyModulesQuery())).Single(m => m.Key == module).Version;
        return await Send(new SetAgencyModuleUnitsCommand(module, Limited: true, units, version, ConfirmRestrictedAccess: true));
    }

    private async Task LiftAsync(string module)
    {
        AsAdminA();
        var version = (await Send(new GetAgencyModulesQuery())).Single(m => m.Key == module).Version;
        await Send(new SetAgencyModuleUnitsCommand(module, Limited: false, [], version, ConfirmRestrictedAccess: true));
    }

    private bool Holds(Guid user, string role, string permission)
    {
        ActAs(user, AgencyA, role);
        return CurrentUserHas(permission);
    }

    [Fact]
    public async Task Members_of_a_listed_unit_or_a_unit_beneath_it_hold_the_module_and_nobody_else_does()
    {
        await ArrangeAsync();
        await LimitAsync(ModuleCatalog.Arrests, _patrol);

        // OfficerA is in Squad A, beneath Patrol.
        Assert.True(Holds(OfficerA, RoleNames.Officer, Permissions.ArrestRead));
        Assert.True(Holds(OfficerA, RoleNames.Officer, Permissions.ArrestWrite));
        Assert.Null(await Send(new GetArrestByIdQuery(Guid.NewGuid())));

        // Everyone else in the agency, its administrator included, holds none of the module.
        foreach (var (user, role) in new[] { (OfficerA2, RoleNames.Officer), (OfficerA3, RoleNames.Officer), (AdminA, RoleNames.Admin) })
        {
            Assert.False(Holds(user, role, Permissions.ArrestRead));
            Assert.False(Holds(user, role, Permissions.ArrestWrite));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetArrestByIdQuery(Guid.NewGuid())));

            // Other modules are untouched.
            Assert.True(Holds(user, role, Permissions.IncidentRead));
        }
    }

    [Fact]
    public async Task Membership_of_a_unit_above_a_listed_one_does_not_count()
    {
        await ArrangeAsync();
        await AssignAsync(OfficerA3, _patrol, Today.AddDays(-1));
        await LimitAsync(ModuleCatalog.Citations, _squad);

        Assert.True(Holds(OfficerA, RoleNames.Officer, Permissions.CitationRead));
        Assert.False(Holds(OfficerA3, RoleNames.Officer, Permissions.CitationRead));
    }

    [Fact]
    public async Task A_temporary_assignment_counts_and_one_not_yet_started_does_not()
    {
        await ArrangeAsync();
        await AssignAsync(OfficerA3, _investigations, Today.AddDays(3), kind: AssignmentKind.Temporary);
        await LimitAsync(ModuleCatalog.Arrests, _investigations);

        Assert.False(Holds(OfficerA3, RoleNames.Officer, Permissions.ArrestRead));

        await AssignAsync(OfficerA3, _investigations, Today.AddDays(-1), Today.AddDays(1), AssignmentKind.Temporary);
        Assert.True(Holds(OfficerA3, RoleNames.Officer, Permissions.ArrestRead));
    }

    [Fact]
    public async Task Nobody_moves_their_own_unit_under_a_limited_one_or_changes_its_kind()
    {
        // Separation of duties (D27): OfficerA holds admin.org through a role the agency edited, and is in Squad A.
        await ArrangeAsync();
        var internalAffairs = await CreateUnitAsync("Internal Affairs");
        await LimitAsync(ModuleCatalog.Arrests, internalAffairs);
        Assert.False(Holds(OfficerA, RoleNames.Admin, Permissions.ArrestRead));

        var squad = await UnitAsync(_squad);
        ActAs(OfficerA, AgencyA, RoleNames.Admin);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new UpdateOrgUnitCommand(
            _squad, squad.Name, squad.Code, squad.Kind, squad.TypeLabel, internalAffairs, squad.Version)));
        var patrolVersion = (await UnitAsync(_patrol)).Version;
        ActAs(OfficerA, AgencyA, RoleNames.Admin);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new UpdateOrgUnitCommand(
            _patrol, "Patrol", null, OrgUnitKind.Unit, null, null, patrolVersion)));
        Assert.False(Holds(OfficerA, RoleNames.Admin, Permissions.ArrestRead));

        // Nor may they bring another unit under their own (it would enter their unit and division scopes).
        var investigations = await UnitAsync(_investigations);
        ActAs(OfficerA, AgencyA, RoleNames.Admin);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new UpdateOrgUnitCommand(
            _investigations, investigations.Name, investigations.Code, investigations.Kind, investigations.TypeLabel, _patrol, investigations.Version)));

        // A rename is not a change of reach, and an administrator outside the unit may move it.
        ActAs(OfficerA, AgencyA, RoleNames.Admin);
        var renamed = await Send(new UpdateOrgUnitCommand(_squad, "Squad A1", squad.Code, squad.Kind, squad.TypeLabel, _patrol, squad.Version));
        AsAdminA();
        await Send(new UpdateOrgUnitCommand(_squad, "Squad A1", squad.Code, squad.Kind, squad.TypeLabel, internalAffairs, renamed, ConfirmRestrictedAccess: true));
        Assert.True(Holds(OfficerA, RoleNames.Officer, Permissions.ArrestRead));
    }

    [Fact]
    public async Task A_unit_a_module_is_limited_to_cannot_be_deactivated_until_the_limit_changes()
    {
        await ArrangeAsync();
        var vice = await CreateUnitAsync("Vice");
        await LimitAsync(ModuleCatalog.Arrests, vice, _investigations);

        // Deactivating it would silently take the module from everyone who holds it through that unit.
        AsAdminA();
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new DeactivateOrgUnitCommand(vice)));
        Assert.Equal("unit.module-limit", refused.Code);

        await LimitAsync(ModuleCatalog.Arrests, _investigations);
        AsAdminA();
        await Send(new DeactivateOrgUnitCommand(vice));
        await using var db = CreateDb();
        Assert.False((await db.OrgUnits.SingleAsync(u => u.Id == vice)).IsActive);
    }

    [Fact]
    public async Task Lifting_the_limit_restores_the_module_for_everyone()
    {
        await ArrangeAsync();
        await LimitAsync(ModuleCatalog.Arrests, _patrol);
        Assert.False(Holds(OfficerA2, RoleNames.Officer, Permissions.ArrestRead));

        await LiftAsync(ModuleCatalog.Arrests);

        Assert.True(Holds(OfficerA2, RoleNames.Officer, Permissions.ArrestRead));
        Assert.True(Holds(OfficerA3, RoleNames.Officer, Permissions.ArrestRead));
        Assert.True(Holds(AdminA, RoleNames.Admin, Permissions.ArrestWrite));
        AsAdminA();
        Assert.Null((await Send(new GetAgencyModulesQuery())).Single(m => m.Key == ModuleCatalog.Arrests).LimitedToUnitIds);
    }

    [Fact]
    public async Task A_limit_to_no_unit_hides_the_module_from_everyone()
    {
        await ArrangeAsync();
        await LimitAsync(ModuleCatalog.Arrests);

        Assert.False(Holds(OfficerA, RoleNames.Officer, Permissions.ArrestRead));
        Assert.False(Holds(AdminA, RoleNames.Admin, Permissions.ArrestRead));
        AsAdminA();
        Assert.Empty((await Send(new GetAgencyModulesQuery())).Single(m => m.Key == ModuleCatalog.Arrests).LimitedToUnitIds!);
    }

    [Fact]
    public async Task Ending_a_users_last_assignment_to_the_listed_units_removes_the_module_at_once()
    {
        await ArrangeAsync();
        await LimitAsync(ModuleCatalog.Arrests, _investigations);
        Assert.True(Holds(OfficerA2, RoleNames.Officer, Permissions.ArrestRead));

        AsAdminA();
        var assignment = (await Send(new Modules.Records.Application.Organization.Queries.GetUserAssignmentsQuery(OfficerA2))).Single().Id;
        await Send(new EndAssignmentCommand(assignment, Today.AddDays(-1)));

        Assert.False(Holds(OfficerA2, RoleNames.Officer, Permissions.ArrestRead));
    }

    [Fact]
    public async Task Limiting_incidents_limits_cases_which_depend_on_them()
    {
        await ArrangeAsync();
        await LimitAsync(ModuleCatalog.Incidents, _patrol);

        Assert.True(Holds(OfficerA, RoleNames.Officer, Permissions.CaseRead));
        Assert.False(Holds(OfficerA2, RoleNames.Officer, Permissions.CaseRead));
        Assert.False(Holds(OfficerA2, RoleNames.Officer, Permissions.IncidentRead));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetIncidentByIdQuery(Guid.NewGuid())));

        // Limiting cases alone leaves incidents alone.
        await LiftAsync(ModuleCatalog.Incidents);
        await LimitAsync(ModuleCatalog.Cases, _patrol);
        Assert.True(Holds(OfficerA2, RoleNames.Officer, Permissions.IncidentRead));
        Assert.False(Holds(OfficerA2, RoleNames.Officer, Permissions.CaseRead));
    }

    [Fact]
    public async Task The_limit_applies_whether_or_not_unit_scope_is_switched_on()
    {
        await ArrangeAsync();
        await LimitAsync(ModuleCatalog.Arrests, _patrol);
        Assert.False(Holds(OfficerA2, RoleNames.Officer, Permissions.ArrestRead));

        AsAdminA();
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.OrganizationScope, OrganizationScopes.Units));
        Assert.False(Holds(OfficerA2, RoleNames.Officer, Permissions.ArrestRead));
        Assert.True(Holds(OfficerA, RoleNames.Officer, Permissions.ArrestRead));
    }

    [Fact]
    public async Task The_limit_is_the_agencys_own()
    {
        await ArrangeAsync();
        await LimitAsync(ModuleCatalog.Arrests, _patrol);

        ActAs(OfficerB, AgencyB, RoleNames.Officer);
        Assert.True(CurrentUserHas(Permissions.ArrestRead));
        Assert.Null(await Send(new GetArrestByIdQuery(Guid.NewGuid())));
    }

    [Theory]
    [InlineData(ModuleCatalog.Administration)]
    [InlineData(ModuleCatalog.Names)]
    [InlineData(ModuleCatalog.Records)]
    [InlineData(ModuleCatalog.Reference)]
    [InlineData(ModuleCatalog.Audit)]
    public async Task A_core_module_cannot_be_limited(string module)
    {
        await ArrangeAsync();
        AsAdminA();

        var refused = await Assert.ThrowsAsync<ValidationException>(() => Send(new SetAgencyModuleUnitsCommand(module, true, [_patrol], 0)));
        Assert.Contains("core module", refused.Message);
        Assert.True(CurrentUserHas(Permissions.AdminRoles));
    }

    [Fact]
    public async Task A_stored_limit_on_a_core_module_is_ignored()
    {
        // A hand-edited row must not lock the agency out of its own administration.
        await using (var db = CreateDb())
        {
            var row = AgencyModule.Create(JurisdictionId, AgencyA, ModuleCatalog.Administration);
            row.LimitToUnits([]);
            db.AgencyModules.Add(row);
            await db.SaveChangesAsync();
        }

        Assert.True(Holds(AdminA, RoleNames.Admin, Permissions.AdminRoles));
        Assert.True(Holds(AdminA, RoleNames.Admin, Permissions.AdminOrg));
        AsAdminA();
        Assert.Null((await Send(new GetAgencyModulesQuery())).Single(m => m.Key == ModuleCatalog.Administration).LimitedToUnitIds);
    }

    [Fact]
    public async Task Only_active_units_of_the_agency_can_be_listed()
    {
        await ArrangeAsync();
        var retired = await CreateUnitAsync("Retired");
        AsAdminA();
        await Send(new DeactivateOrgUnitCommand(retired));
        var theirs = await CreateUnitAsync("Their patrol", agencyId: AgencyB);

        foreach (var bad in new[] { retired, theirs, Guid.NewGuid() })
        {
            AsAdminA();
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Send(new SetAgencyModuleUnitsCommand(ModuleCatalog.Arrests, true, [_patrol, bad], 0)));
            Assert.Equal("Limit a module only to active units of the agency.", refused.Message);
        }

        // Naming units while lifting the limit is a mistake the validator catches.
        await Assert.ThrowsAsync<ValidationException>(() => Send(new SetAgencyModuleUnitsCommand(ModuleCatalog.Arrests, false, [_patrol], 0)));
        Assert.True(Holds(OfficerA3, RoleNames.Officer, Permissions.ArrestRead));
    }

    [Fact]
    public async Task An_import_that_gives_a_role_a_permission_of_a_limited_module_says_so_and_confirms_it()
    {
        // Roadmap 1.3R, R10 and R17: citations are no restricted access by themselves. The importer is in the unit that has them.
        await ArrangeAsync();
        ActAs(Guid.NewGuid(), AgencyA, RoleNames.Admin);
        await Send(new AssignUserCommand(AdminA, _squad, AssignmentPosition.Member, AssignmentKind.Primary, null, Today.AddDays(-1), null));
        AsAdminA();
        var file = new AgencyConfigurationDocument(AgencyConfigurationDocument.FormatName, AgencyConfigurationDocument.CurrentVersion,
            new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc), new ConfigurationSource("Source PD", "TX"), [ConfigurationSections.Roles], null,
            Roles: [new ExportedRole("custom-abcdef123456", [Permissions.CitationRead], "Traffic desk")]);
        var open = await Send(new PreviewAgencyConfigurationImportQuery(file));
        Assert.Equal("A new role of your agency. Nobody holds it until somebody is given it.", open.Rows.Single(r => r.Title == "Traffic desk").Reason);

        await LimitAsync(ModuleCatalog.Citations, _squad);

        // The module was limited after that preview, which said nothing of it, so it no longer stands for what the import does.
        AsAdminA();
        var stale = await Assert.ThrowsAsync<DomainException>(() => Send(new ImportAgencyConfigurationCommand(file, file.Sections, open.BaseFingerprint)));
        Assert.Equal(ImportAgencyConfigurationCommand.ConfigurationChangedCode, stale.Code);
        var preview = await Send(new PreviewAgencyConfigurationImportQuery(file));
        Assert.StartsWith($"Importing it confirms restricted access, or access to a module limited to some units, that this role is given: {PermissionCatalog.Describe(Permissions.CitationRead).Description}.",
            preview.Rows.Single(r => r.Title == "Traffic desk").Reason);
        await Send(new ImportAgencyConfigurationCommand(file, file.Sections, preview.BaseFingerprint));

        await using var db = CreateDb();
        Assert.Contains(await db.AuditLogReadModels.AsNoTracking().Where(a => a.RecordType == "Role").Select(a => a.Message).ToListAsync(),
            m => m.Contains("Traffic desk") && m.Contains($"confirmed as restricted access or limited to units: {Permissions.CitationRead}"));
    }

    [Fact]
    public async Task A_change_is_audited_and_a_stale_version_is_refused()
    {
        await ArrangeAsync();
        var version = await LimitAsync(ModuleCatalog.Arrests, _patrol, _squad, _patrol);
        Assert.True(version > 0);

        AsAdminA();
        var stale = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new SetAgencyModuleUnitsCommand(ModuleCatalog.Arrests, false, [], 0)));
        Assert.Contains("Someone else changed this module", stale.Message);

        // The limit and the on/off switch share the module's version.
        var off = await Send(new SetAgencyModuleCommand(ModuleCatalog.Arrests, Enabled: false, ExpectedVersion: version));
        await Send(new SetAgencyModuleCommand(ModuleCatalog.Arrests, Enabled: true, ExpectedVersion: off, ConfirmRestrictedAccess: true));
        await LiftAsync(ModuleCatalog.Arrests);

        await using var db = CreateDb();
        var messages = await db.AuditLogReadModels.AsNoTracking()
            .Where(a => a.RecordType == "Module" && a.ActionType == "UnitsChanged")
            .OrderBy(a => a.OccurredOnUtc).Select(a => a.Message).ToListAsync();
        Assert.Equal(["Module Arrests limited to 2 unit(s).",
            "Module Arrests no longer limited to units (confirmed as restricted access or limited to units: arrest.approve, arrest.delete, arrest.read, arrest.write)."], messages);
    }

    [Fact]
    public async Task Lifting_a_limit_a_module_never_had_stores_nothing()
    {
        AsAdminA();
        Assert.Equal(0, await Send(new SetAgencyModuleUnitsCommand(ModuleCatalog.Arrests, false, [], 0)));
        await using var db = CreateDb();
        Assert.False(await db.AgencyModules.AnyAsync());
    }

    [Fact]
    public async Task Only_admin_roles_holders_limit_a_module()
    {
        await ArrangeAsync();
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new SetAgencyModuleUnitsCommand(ModuleCatalog.Arrests, true, [_patrol], 0)));
    }

    [Fact]
    public async Task An_administrator_outside_the_unit_a_module_is_limited_to_still_grants_its_permissions_by_role()
    {
        // D37 compares a grant with what the editor's roles grant in the agency, not with what the module limit leaves
        // them today: the administrator, in no unit, prepares the investigators' role for the unit's work.
        await ArrangeAsync();
        AsAdminA();
        var investigator = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Investigator);
        var withoutCaseWork = investigator.Permissions.Where(p => p != Permissions.CaseWork).ToList();
        var version = await Send(RoleSaves.Of(RoleNames.Investigator, withoutCaseWork, investigator.Version));

        await LimitAsync(ModuleCatalog.Cases, _investigations);
        Assert.False(Holds(AdminA, RoleNames.Admin, Permissions.CaseWork));

        AsAdminA();
        await Send(RoleSaves.Of(RoleNames.Investigator, [.. withoutCaseWork, Permissions.CaseWork], version));
        Assert.Contains(Permissions.CaseWork, (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Investigator).Permissions);

        // A permission no role of theirs grants is still refused.
        var dispatcher = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Dispatcher);
        await SetRolePermissionsAsync(AgencyA, RoleNames.Admin, RolePermissions.For(RoleNames.Admin).Where(p => p != Permissions.AuditRead).ToList());
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(RoleSaves.Of(
            RoleNames.Dispatcher, [.. dispatcher.Permissions, Permissions.AuditRead], dispatcher.Version)));
        Assert.Contains("You don't hold: audit.read.", refused.Message);
    }

    [Fact]
    public async Task An_administrator_may_reset_a_role_while_its_module_is_switched_off()
    {
        // With cases switched off nobody holds case.work today, but the administrator's role grants it: resetting the
        // investigators' role to its default, which adds it back, is not a grant of something they do not hold.
        AsAdminA();
        var investigator = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Investigator);
        var version = await Send(RoleSaves.Of(
            RoleNames.Investigator, investigator.Permissions.Where(p => p != Permissions.CaseWork).ToList(), investigator.Version));

        var modules = (await Send(new GetAgencyModulesQuery())).Single(m => m.Key == ModuleCatalog.Cases).Version;
        await Send(new SetAgencyModuleCommand(ModuleCatalog.Cases, Enabled: false, ExpectedVersion: modules));
        Assert.False(CurrentUserHas(Permissions.CaseWork));

        await Send(RoleSaves.Of(RoleNames.Investigator, RolePermissions.For(RoleNames.Investigator).ToList(), version));
        var reset = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Investigator);
        Assert.Contains(Permissions.CaseWork, reset.Permissions);
    }
}
