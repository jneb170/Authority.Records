using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.DeleteAgencyConfiguration;
using Modules.Records.Application.Configurations.Commands.ResetAgencySetting;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Application.ModuleAccess.Commands.SetAgencyModule;
using Modules.Records.Application.ModuleAccess.Commands.SetAgencyModuleUnits;
using Modules.Records.Application.ModuleAccess.Queries.GetAgencyModules;
using Modules.Records.Application.Organization.Commands;
using Modules.Records.Application.Organization.Queries;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Roles.Commands.ReinstateAgencyRole;
using Modules.Records.Application.Roles.Commands.RetireAgencyRole;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Organization;

namespace Infrastructure.IntegrationTests.Organization;

/// <summary>
/// Restricted access opened by the structure is confirmed in the request, as a role edit's is (roadmap 1.3R, R10; PR 4a): a
/// module switched on, a unit limit widened or lifted, a unit moved or a person assigned where a limited module is used, and
/// unit scope taken back to the whole agency. Without <c>ConfirmRestrictedAccess</c> the change is refused, naming what it
/// opens, and nothing is stored; with it the audit row names what was confirmed; what opens nothing asks nothing.
/// </summary>
public sealed class StructureConfirmationTests : OrganizationHarness
{
    private const string ArrestPermissions = "arrest.approve, arrest.delete, arrest.read, arrest.write";
    private const string AuditedAs = "confirmed as restricted access or limited to units: ";

    private static readonly string[] Arrests = ArrestPermissions.Split(", ");

    private Guid _patrol;
    private Guid _squad;
    private Guid _investigations;

    protected override void ConfigureServices(IServiceCollection services)
        => services.AddScoped<IAgencyNameLookup, NoAgencyNames>();

    private sealed class NoAgencyNames : IAgencyNameLookup
    {
        public Task<string?> GetNameAsync(Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }

    /// <summary>Patrol &gt; Squad A, and Investigations.</summary>
    private async Task ArrangeAsync()
    {
        _patrol = await CreateUnitAsync("Patrol", kind: OrgUnitKind.Division);
        _squad = await CreateUnitAsync("Squad A", _patrol);
        _investigations = await CreateUnitAsync("Investigations");
        AsAdminA();
    }

    private async Task<long> VersionAsync(string module)
        => (await Send(new GetAgencyModulesQuery())).Single(m => m.Key == module).Version;

    private async Task SwitchAsync(string module, bool on, bool confirm = false)
        => await Send(new SetAgencyModuleCommand(module, on, await VersionAsync(module), confirm));

    private async Task LimitAsync(string module, Guid[]? units, bool confirm = false)
        => await Send(new SetAgencyModuleUnitsCommand(module, units is not null, units ?? [], await VersionAsync(module), confirm));

    private async Task MoveAsync(Guid unitId, Guid? parentId, bool confirm = false)
    {
        var unit = await UnitAsync(unitId);
        await Send(new UpdateOrgUnitCommand(unitId, unit.Name, unit.Code, unit.Kind, unit.TypeLabel, parentId, unit.Version, confirm));
    }

    // Temporary, so one person may be in several units on a day.
    private Task<Guid> PlaceAsync(Guid userId, Guid unitId, DateOnly from, DateOnly? to = null, bool confirm = false)
        => Send(new AssignUserCommand(userId, unitId, AssignmentPosition.Member, AssignmentKind.Temporary, null, from, to, confirm));

    private async Task RefusedAsync(string[] opens, Func<Task> change)
        => Assert.Equal(opens, (await Assert.ThrowsAsync<ConfirmationRequiredException>(change)).Permissions);

    private async Task<string> LastAuditAsync(string recordType, string? action = null)
    {
        await using var db = CreateDb();
        return (await db.AuditLogReadModels.AsNoTracking().Where(a => a.RecordType == recordType && (action == null || a.ActionType == action))
            .OrderByDescending(a => a.OccurredOnUtc).ThenByDescending(a => a.Id).FirstAsync()).Message!;
    }

    // ---- a module switched on or off ----

    [Fact]
    public async Task Switching_on_a_module_with_restricted_access_is_confirmed_naming_only_what_is_restricted()
    {
        await SwitchAsync(ModuleCatalog.Release, on: false);

        var refused = await Assert.ThrowsAsync<ConfirmationRequiredException>(() => SwitchAsync(ModuleCatalog.Release, on: true));
        Assert.NotEmpty(refused.Permissions);
        Assert.All(refused.Permissions, p => Assert.Contains(p, RolePermissions.RestrictedAccess));
        Assert.Contains(Permissions.ReleasePrepare, refused.Permissions);
        // release.read is no restricted access, and the module has no limit.
        Assert.DoesNotContain(Permissions.ReleaseRead, refused.Permissions);
        Assert.False((await Send(new GetAgencyModulesQuery())).Single(m => m.Key == ModuleCatalog.Release).IsSwitchedOn);

        await SwitchAsync(ModuleCatalog.Release, on: true, confirm: true);
        Assert.Equal($"Module Records release switched on ({AuditedAs}{string.Join(", ", refused.Permissions)}).", await LastAuditAsync("Module"));
    }

    [Fact]
    public async Task A_retired_role_counts_for_what_it_grants_again_when_reinstated()
    {
        // Nobody holds it, so its reinstatement asks nothing: what the module opens to it is asked when the module is switched on.
        foreach (var role in RoleNames.Agency.Where(r => r != RoleNames.RecordsSupervisor && r != RoleNames.Admin))
            await SetRolePermissionsAsync(AgencyA, role, [Permissions.IncidentRead]);
        AsAdminA();
        await SwitchAsync(ModuleCatalog.Release, on: false);
        var active = await Assert.ThrowsAsync<ConfirmationRequiredException>(() => SwitchAsync(ModuleCatalog.Release, on: true));
        Assert.Contains(Permissions.ReleasePrepare, active.Permissions);

        var version = await Send(new RetireAgencyRoleCommand(RoleNames.RecordsSupervisor, 0));
        await RefusedAsync([.. active.Permissions], () => SwitchAsync(ModuleCatalog.Release, on: true));
        await Send(new ReinstateAgencyRoleCommand(RoleNames.RecordsSupervisor, version, ConfirmRestrictedAccess: false));
    }

    [Fact]
    public async Task Switching_a_module_off_or_on_one_with_no_restricted_access_and_no_limit_asks_nothing()
    {
        await SwitchAsync(ModuleCatalog.Arrests, on: false);
        Assert.Equal("Module Arrests switched off.", await LastAuditAsync("Module"));
        await SwitchAsync(ModuleCatalog.Arrests, on: true);
        Assert.Equal("Module Arrests switched on.", await LastAuditAsync("Module"));
        // A confirmation nothing needed is not recorded as one.
        await SwitchAsync(ModuleCatalog.Arrests, on: false, confirm: true);
        await SwitchAsync(ModuleCatalog.Arrests, on: true, confirm: true);
        Assert.Equal("Module Arrests switched on.", await LastAuditAsync("Module"));
    }

    [Fact]
    public async Task Switching_on_a_limited_module_is_confirmed_unless_no_unit_uses_it()
    {
        await ArrangeAsync();
        await LimitAsync(ModuleCatalog.Arrests, [_patrol]);
        await SwitchAsync(ModuleCatalog.Arrests, on: false);

        await RefusedAsync(Arrests, () => SwitchAsync(ModuleCatalog.Arrests, on: true));

        // Hidden from everyone, on or off.
        await LimitAsync(ModuleCatalog.Arrests, []);
        await SwitchAsync(ModuleCatalog.Arrests, on: true);
    }

    [Fact]
    public async Task Switching_on_a_module_counts_the_limited_ones_that_need_it()
    {
        await ArrangeAsync();
        await LimitAsync(ModuleCatalog.Cases, [_investigations]);
        await SwitchAsync(ModuleCatalog.Incidents, on: false);

        // Incidents itself is open to all; cases, off while it is, comes back to its unit.
        var refused = await Assert.ThrowsAsync<ConfirmationRequiredException>(() => SwitchAsync(ModuleCatalog.Incidents, on: true));
        Assert.Contains(Permissions.CaseRead, refused.Permissions);
        Assert.DoesNotContain(Permissions.IncidentRead, refused.Permissions);
    }

    // ---- a module's unit limit ----

    [Fact]
    public async Task Lifting_or_widening_a_limit_is_confirmed_and_setting_or_narrowing_one_is_not()
    {
        await ArrangeAsync();
        await LimitAsync(ModuleCatalog.Arrests, [_patrol, _investigations]);
        await LimitAsync(ModuleCatalog.Arrests, [_patrol]);
        // Squad A is beneath Patrol: its members use the module already, and the rest of Patrol stops.
        await LimitAsync(ModuleCatalog.Arrests, [_squad]);

        await RefusedAsync(Arrests, () => LimitAsync(ModuleCatalog.Arrests, [_patrol]));
        await RefusedAsync(Arrests, () => LimitAsync(ModuleCatalog.Arrests, [_squad, _investigations]));
        // As many units as before, but another one.
        await RefusedAsync(Arrests, () => LimitAsync(ModuleCatalog.Arrests, [_investigations]));
        await RefusedAsync(Arrests, () => LimitAsync(ModuleCatalog.Arrests, null));
        Assert.Equal([_squad], (await Send(new GetAgencyModulesQuery())).Single(m => m.Key == ModuleCatalog.Arrests).LimitedToUnitIds!);

        await LimitAsync(ModuleCatalog.Arrests, null, confirm: true);
        Assert.Equal($"Module Arrests no longer limited to units ({AuditedAs}{ArrestPermissions}).", await LastAuditAsync("Module"));
    }

    [Fact]
    public async Task A_limit_lifted_or_widened_while_the_module_is_off_is_confirmed_as_if_it_were_on()
    {
        // Else switching the module off, lifting its limit and switching it on again would open it with nothing asked:
        // without its limit, arrests hold no restricted access.
        await ArrangeAsync();
        await LimitAsync(ModuleCatalog.Arrests, [_patrol]);
        await SwitchAsync(ModuleCatalog.Arrests, on: false);

        await RefusedAsync(Arrests, () => LimitAsync(ModuleCatalog.Arrests, null));
        await RefusedAsync(Arrests, () => LimitAsync(ModuleCatalog.Arrests, [_patrol, _investigations]));
        await LimitAsync(ModuleCatalog.Arrests, [_squad]);

        await LimitAsync(ModuleCatalog.Arrests, null, confirm: true);
        await SwitchAsync(ModuleCatalog.Arrests, on: true);
    }

    [Fact]
    public async Task A_limit_lifted_while_a_module_it_needs_is_off_is_confirmed_too()
    {
        await ArrangeAsync();
        await LimitAsync(ModuleCatalog.Cases, [_investigations]);
        await SwitchAsync(ModuleCatalog.Incidents, on: false);
        var refused = await Assert.ThrowsAsync<ConfirmationRequiredException>(() => LimitAsync(ModuleCatalog.Cases, null));
        Assert.Contains(Permissions.CaseRead, refused.Permissions);

        // And the other way round: a limit of incidents is one of cases, whether cases are on or off.
        await LimitAsync(ModuleCatalog.Cases, null, confirm: true);
        // Switching incidents on gives the records roles their check of approved reports (incident.records-check,
        // restricted access; post-MVP item 14), so it is confirmed.
        await SwitchAsync(ModuleCatalog.Incidents, on: true, confirm: true);
        await SwitchAsync(ModuleCatalog.Cases, on: false);
        await LimitAsync(ModuleCatalog.Incidents, [_patrol]);
        refused = await Assert.ThrowsAsync<ConfirmationRequiredException>(() => LimitAsync(ModuleCatalog.Incidents, null));
        Assert.Contains(Permissions.CaseRead, refused.Permissions);
        Assert.Contains(Permissions.IncidentRead, refused.Permissions);
    }

    /// <summary>
    /// Sends <paramref name="change"/> while another module change holds the gate, which then saves <paramref name="other"/>'s row
    /// as <paramref name="meanwhile"/> leaves it: module changes take turns, so the one waiting is judged against that.
    /// </summary>
    private async Task<IReadOnlyList<string>> AskedAfterAsync(Func<Task> change, string other, Action<AgencyModule> meanwhile)
    {
        Task waiting;
        using (await LastAdministratorRule.SerializeAsync(CancellationToken.None))
        {
            waiting = change();
            await using var db = CreateDb();
            meanwhile(await db.AgencyModules.SingleAsync(m => m.ModuleKey == other));
            await db.SaveChangesAsync();
            ForgetModules(AgencyA);
        }
        return (await Assert.ThrowsAsync<ConfirmationRequiredException>(() => waiting)).Permissions;
    }

    [Fact]
    public async Task Two_module_changes_at_once_each_see_what_the_other_opens()
    {
        // Cases off beside incidents off: switching either on alone opens no case, and both together open cases to their unit.
        await ArrangeAsync();
        await LimitAsync(ModuleCatalog.Cases, [_investigations]);
        await SwitchAsync(ModuleCatalog.Cases, on: false);
        await SwitchAsync(ModuleCatalog.Incidents, on: false);
        var version = await VersionAsync(ModuleCatalog.Cases);
        Assert.Contains(Permissions.CaseRead, await AskedAfterAsync(
            () => Send(new SetAgencyModuleCommand(ModuleCatalog.Cases, true, version)), ModuleCatalog.Incidents, m => m.SetEnabled(true)));

        // Cases and incidents limited to one unit: lifting either limit alone leaves cases to that unit.
        await LimitAsync(ModuleCatalog.Incidents, [_investigations]);
        version = await VersionAsync(ModuleCatalog.Cases);
        Assert.Contains(Permissions.CaseRead, await AskedAfterAsync(
            () => Send(new SetAgencyModuleUnitsCommand(ModuleCatalog.Cases, false, [], version)), ModuleCatalog.Incidents, m => m.LimitToUnits(null)));
    }

    // ---- a unit moved ----

    [Fact]
    public async Task Moving_a_unit_under_one_a_module_is_limited_to_is_confirmed()
    {
        await ArrangeAsync();
        await LimitAsync(ModuleCatalog.Arrests, [_investigations]);

        await RefusedAsync(Arrests, () => MoveAsync(_squad, _investigations));
        Assert.Equal(_patrol, (await UnitAsync(_squad)).ParentId);

        await MoveAsync(_squad, _investigations, confirm: true);
        Assert.Equal(_investigations, (await UnitAsync(_squad)).ParentId);
        Assert.Contains($"({AuditedAs}{ArrestPermissions})", await LastAuditAsync("Unit", OrgUnitChanges.Moved));
    }

    [Fact]
    public async Task A_move_that_opens_no_module_asks_nothing()
    {
        await ArrangeAsync();
        await LimitAsync(ModuleCatalog.Arrests, [_patrol]);
        var watch = await CreateUnitAsync("Watch", _patrol);

        // Out of the limit; within it; and the unit the module is limited to, wherever it goes.
        await MoveAsync(_squad, _investigations);
        await MoveAsync(watch, null);
        await LimitAsync(ModuleCatalog.Arrests, [_patrol, watch], confirm: true);
        await MoveAsync(watch, _patrol);
        // Under a unit whose limit it meets itself: nothing new for its people.
        await MoveAsync(_patrol, _investigations);

        // A rename where it stands opens nothing either.
        var unit = await UnitAsync(watch);
        await Send(new UpdateOrgUnitCommand(watch, "Night watch", unit.Code, unit.Kind, unit.TypeLabel, unit.ParentId, unit.Version));
    }

    [Fact]
    public async Task A_move_under_a_unit_whose_module_is_off_asks_nothing()
    {
        await ArrangeAsync();
        await LimitAsync(ModuleCatalog.Arrests, [_investigations]);
        await SwitchAsync(ModuleCatalog.Arrests, on: false);
        await MoveAsync(_squad, _investigations);
        // Switching it on asks for them.
        await RefusedAsync(Arrests, () => SwitchAsync(ModuleCatalog.Arrests, on: true));
    }

    // ---- a person assigned ----

    [Fact]
    public async Task An_assignment_to_a_unit_with_a_limited_module_or_beneath_it_is_confirmed()
    {
        await ArrangeAsync();
        await LimitAsync(ModuleCatalog.Arrests, [_patrol]);

        await RefusedAsync(Arrests, () => PlaceAsync(OfficerA, _patrol, Today));
        await RefusedAsync(Arrests, () => PlaceAsync(OfficerA, _squad, Today));
        // One that has not started yet opens it when it does.
        await RefusedAsync(Arrests, () => PlaceAsync(OfficerA, _squad, Today.AddDays(7)));
        Assert.Empty(await Send(new GetUserAssignmentsQuery(OfficerA)));

        await PlaceAsync(OfficerA, _squad, Today, confirm: true);
        Assert.Single(await Send(new GetUserAssignmentsQuery(OfficerA)));
        Assert.Contains($"({AuditedAs}{ArrestPermissions})", await LastAuditAsync("Assignment"));
    }

    [Fact]
    public async Task An_assignment_that_opens_nothing_asks_nothing()
    {
        await ArrangeAsync();
        await LimitAsync(ModuleCatalog.Arrests, [_patrol]);

        // A unit outside the limit; days that have passed; a second unit within the limit for days the first covers.
        await PlaceAsync(OfficerA, _investigations, Today);
        await PlaceAsync(OfficerA2, _squad, Today.AddDays(-20), Today.AddDays(-10));
        await PlaceAsync(OfficerA3, _patrol, Today.AddDays(-5), confirm: true);
        await PlaceAsync(OfficerA3, _squad, Today, Today.AddDays(30));
    }

    [Fact]
    public async Task An_assignment_longer_than_the_one_that_opens_the_module_already_is_confirmed()
    {
        await ArrangeAsync();
        await LimitAsync(ModuleCatalog.Arrests, [_patrol]);
        await PlaceAsync(OfficerA, _patrol, Today.AddDays(-5), Today.AddDays(5), confirm: true);

        await RefusedAsync(Arrests, () => PlaceAsync(OfficerA, _squad, Today, Today.AddDays(6)));
        await RefusedAsync(Arrests, () => PlaceAsync(OfficerA, _squad, Today));
        await PlaceAsync(OfficerA, _squad, Today, Today.AddDays(5));
    }

    [Fact]
    public async Task An_assignment_whose_days_two_others_cover_between_them_asks_nothing_and_one_with_a_gap_is_confirmed()
    {
        await ArrangeAsync();
        await LimitAsync(ModuleCatalog.Arrests, [_patrol]);
        await PlaceAsync(OfficerA, _patrol, Today, Today.AddDays(5), confirm: true);
        await PlaceAsync(OfficerA, _squad, Today.AddDays(6), Today.AddDays(10), confirm: true);
        await PlaceAsync(OfficerA, _patrol, Today.AddDays(2), Today.AddDays(9));

        await PlaceAsync(OfficerA2, _patrol, Today, Today.AddDays(5), confirm: true);
        await PlaceAsync(OfficerA2, _squad, Today.AddDays(7), Today.AddDays(10), confirm: true);
        await RefusedAsync(Arrests, () => PlaceAsync(OfficerA2, _patrol, Today.AddDays(2), Today.AddDays(9)));
    }

    [Fact]
    public async Task Where_a_module_and_one_it_needs_are_limited_to_different_units_the_second_assignment_is_confirmed()
    {
        await ArrangeAsync();
        await LimitAsync(ModuleCatalog.Cases, [_investigations]);
        await LimitAsync(ModuleCatalog.Incidents, [_patrol]);

        // Cases need incidents, so Investigations alone opens nothing; nor does Patrol's half on days they share none of.
        await PlaceAsync(OfficerA, _investigations, Today, Today.AddDays(10));
        var refused = await Assert.ThrowsAsync<ConfirmationRequiredException>(() => PlaceAsync(OfficerA, _squad, Today.AddDays(11)));
        Assert.Contains(Permissions.IncidentRead, refused.Permissions);
        Assert.DoesNotContain(Permissions.CaseRead, refused.Permissions);

        // One day under both is enough.
        refused = await Assert.ThrowsAsync<ConfirmationRequiredException>(() => PlaceAsync(OfficerA, _squad, Today.AddDays(10)));
        Assert.Contains(Permissions.IncidentRead, refused.Permissions);
        Assert.Contains(Permissions.CaseRead, refused.Permissions);

        // The other way round, and for a unit moved, whose people may be anywhere else.
        await PlaceAsync(OfficerA2, _patrol, Today, confirm: true);
        refused = await Assert.ThrowsAsync<ConfirmationRequiredException>(() => PlaceAsync(OfficerA2, _investigations, Today));
        Assert.Contains(Permissions.CaseRead, refused.Permissions);
        Assert.DoesNotContain(Permissions.IncidentRead, refused.Permissions);
        refused = await Assert.ThrowsAsync<ConfirmationRequiredException>(() => MoveAsync(_squad, _investigations));
        Assert.Contains(Permissions.CaseRead, refused.Permissions);
    }

    [Fact]
    public async Task A_later_last_day_is_confirmed_and_an_earlier_one_is_not()
    {
        await ArrangeAsync();
        await LimitAsync(ModuleCatalog.Arrests, [_patrol]);
        var assignment = await PlaceAsync(OfficerA, _patrol, Today.AddDays(-5), Today.AddDays(5), confirm: true);

        await RefusedAsync(Arrests, () => EndAssignmentAsync(assignment, Today.AddDays(20)));
        Assert.Equal(Today.AddDays(5), (await Send(new GetUserAssignmentsQuery(OfficerA))).Single().EndsOn);

        await EndAssignmentAsync(assignment, Today.AddDays(20), confirm: true);
        Assert.Contains(AuditedAs, await LastAuditAsync("Assignment"));
        await EndAssignmentAsync(assignment, Today.AddDays(1));
        Assert.DoesNotContain(AuditedAs, await LastAuditAsync("Assignment"));
    }

    // ---- unit scope back to the whole agency ----

    /// <summary>Officers hold juvenile records for their unit only, and nobody else holds restricted access by unit.</summary>
    private async Task JuvenileByUnitAsync()
    {
        foreach (var role in RoleNames.Agency)
            await SetRolePermissionsAsync(AgencyA, role, role == RoleNames.Officer
                ? [Permissions.IncidentRead, PermissionScopes.Grant(Permissions.RestrictedJuvenile, PermissionScope.Unit)]
                : role == RoleNames.Admin ? RolePermissions.For(role) : [Permissions.IncidentRead]);
        AsAdminA();
    }

    private async Task<string?> ScopeAsync()
    {
        await using var db = CreateDb();
        return (await AgencySettings.ReadAsync(db, AgencyA, CancellationToken.None)).Effective(ConfigurationKeys.OrganizationScope);
    }

    private Task<Guid> SetScopeAsync(string scope, bool confirm = false)
        => Send(new SetAgencyConfigurationCommand(ConfigurationKeys.OrganizationScope, scope, ConfirmRestrictedAccess: confirm));

    [Fact]
    public async Task Taking_unit_scope_back_to_the_whole_agency_is_confirmed_while_a_role_holds_restricted_access_by_unit()
    {
        await JuvenileByUnitAsync();
        // To Units narrows.
        await SetScopeAsync(OrganizationScopes.Units);

        string[] juvenile = [Permissions.RestrictedJuvenile];
        await RefusedAsync(juvenile, () => SetScopeAsync(OrganizationScopes.AgencyWide));
        await RefusedAsync(juvenile, () => Send(new ResetAgencySettingCommand(ConfigurationKeys.OrganizationScope)));
        // The older delete has no way to confirm, so it stays refused; the reset is the way.
        await RefusedAsync(juvenile, () => Send(new DeleteAgencyConfigurationCommand(ConfigurationKeys.OrganizationScope)));
        Assert.Equal(OrganizationScopes.Units, await ScopeAsync());

        await SetScopeAsync(OrganizationScopes.AgencyWide, confirm: true);
        Assert.Equal(
            $"Configuration OrganizationScope changed from \"Units\" to \"AgencyWide\" ({AuditedAs}{Permissions.RestrictedJuvenile}).",
            await LastAuditAsync("Configuration"));

        await SetScopeAsync(OrganizationScopes.Units);
        await Send(new ResetAgencySettingCommand(ConfigurationKeys.OrganizationScope, ConfirmRestrictedAccess: true));
        Assert.Equal(
            $"Configuration OrganizationScope reset to the default (was \"Units\") ({AuditedAs}{Permissions.RestrictedJuvenile}).",
            await LastAuditAsync("Configuration"));
        Assert.Equal(OrganizationScopes.AgencyWide, await ScopeAsync());
    }

    [Fact]
    public async Task The_question_cites_the_law_of_the_agencys_own_state_alone()
    {
        await JuvenileByUnitAsync();
        await SetScopeAsync(OrganizationScopes.Units);
        async Task<string> ReasonAsync()
            => (await Assert.ThrowsAsync<ConfirmationRequiredException>(() => SetScopeAsync(OrganizationScopes.AgencyWide)))
                .Reasons[Permissions.RestrictedJuvenile];

        Assert.EndsWith("(Family Code 58.008(b)(2))", await ReasonAsync());

        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.AgencyState, "NM"));
            await db.SaveChangesAsync();
        }
        var elsewhere = await ReasonAsync();
        Assert.StartsWith("Opens records about children", elsewhere);
        Assert.DoesNotContain("Family Code", elsewhere);
    }

    [Fact]
    public async Task Unit_scope_set_by_someone_else_meanwhile_is_not_taken_back_unasked()
    {
        // The setting's changes take turns, so each is judged against the value it replaces. This one waits for the gate held here,
        // while the value goes from the whole agency, from which it would change nothing, to units.
        await JuvenileByUnitAsync();
        await SetScopeAsync(OrganizationScopes.Units);
        await SetScopeAsync(OrganizationScopes.AgencyWide, confirm: true);

        Task<Guid> setting;
        using (await LastAdministratorRule.SerializeAsync(CancellationToken.None))
        {
            setting = SetScopeAsync(OrganizationScopes.AgencyWide);
            await using var db = CreateDb();
            (await db.AgencyConfigurations.SingleAsync(c => c.Key == ConfigurationKeys.OrganizationScope)).Update(OrganizationScopes.Units);
            await db.SaveChangesAsync();
        }
        await RefusedAsync([Permissions.RestrictedJuvenile], () => setting);
        Assert.Equal(OrganizationScopes.Units, await ScopeAsync());
    }

    [Fact]
    public async Task Taking_unit_scope_back_asks_nothing_while_no_role_holds_restricted_access_by_unit()
    {
        await JuvenileByUnitAsync();
        await SetRolePermissionsAsync(AgencyA, RoleNames.Officer,
            [PermissionScopes.Grant(Permissions.IncidentRead, PermissionScope.Unit), Permissions.RestrictedJuvenile]);
        AsAdminA();
        await SetScopeAsync(OrganizationScopes.Units);
        await SetScopeAsync(OrganizationScopes.AgencyWide);
        Assert.Equal(OrganizationScopes.AgencyWide, await ScopeAsync());
    }

    [Fact]
    public async Task Taking_unit_scope_back_counts_a_limited_modules_permissions_held_by_unit()
    {
        await ArrangeAsync();
        await JuvenileByUnitAsync();
        await SetRolePermissionsAsync(AgencyA, RoleNames.Officer, [PermissionScopes.Grant(Permissions.ArrestRead, PermissionScope.Division)]);
        AsAdminA();
        await SetScopeAsync(OrganizationScopes.Units);
        await LimitAsync(ModuleCatalog.Arrests, [_patrol]);
        await RefusedAsync([Permissions.ArrestRead], () => SetScopeAsync(OrganizationScopes.AgencyWide));

        // Limited to no unit, nobody uses it, whatever the scope; giving it a unit again asks.
        await LimitAsync(ModuleCatalog.Arrests, []);
        await SetScopeAsync(OrganizationScopes.AgencyWide);
        await RefusedAsync(Arrests, () => LimitAsync(ModuleCatalog.Arrests, [_patrol]));
    }

    [Fact]
    public async Task An_import_says_in_its_plan_what_it_opens_and_approving_the_plan_confirms_it()
    {
        await ArrangeAsync();
        await JuvenileByUnitAsync();
        await SetRolePermissionsAsync(AgencyA, RoleNames.Officer, [Permissions.IncidentRead,
            PermissionScopes.Grant(Permissions.ArrestRead, PermissionScope.Unit), PermissionScopes.Grant(Permissions.RestrictedJuvenile, PermissionScope.Unit)]);
        AsAdminA();
        await SetScopeAsync(OrganizationScopes.Units);
        var exported = await Send(new ExportAgencyConfigurationQuery());
        var document = exported with
        {
            Settings = [.. exported.Settings!.Where(s => s.Key != ConfigurationKeys.OrganizationScope),
                new ExportedSetting(ConfigurationKeys.OrganizationScope, OrganizationScopes.AgencyWide)],
        };

        var preview = await Send(new PreviewAgencyConfigurationImportQuery(document));
        var row = preview.Rows.Single(r => r.Section == ConfigurationSections.Settings && r.Key == ConfigurationKeys.OrganizationScope);
        Assert.Equal(ImportRowKind.Change, row.Kind);
        Assert.Contains("Importing it confirms restricted access", row.Reason);
        Assert.DoesNotContain(preview.Rows, r => r != row && r.Reason?.Contains("confirms restricted access", StringComparison.Ordinal) == true);

        // A module limited since, which nothing in the agency's configuration tells: the plan would open arrests too, and
        // never said so.
        await LimitAsync(ModuleCatalog.Arrests, [_patrol]);
        var stale = await Assert.ThrowsAsync<DomainException>(
            () => Send(new ImportAgencyConfigurationCommand(document, ConfigurationSections.All, preview.BaseFingerprint)));
        Assert.Equal(ImportAgencyConfigurationCommand.ConfigurationChangedCode, stale.Code);
        Assert.Equal(OrganizationScopes.Units, await ScopeAsync());
        await LimitAsync(ModuleCatalog.Arrests, null, confirm: true);

        await Send(new ImportAgencyConfigurationCommand(document, ConfigurationSections.All, preview.BaseFingerprint));
        Assert.Equal(OrganizationScopes.AgencyWide, await ScopeAsync());
        await using var db = CreateDb();
        Assert.Contains(await db.AuditLogReadModels.AsNoTracking().Where(a => a.RecordType == "Configuration").Select(a => a.Message).ToListAsync(),
            m => m!.Contains($"{ConfigurationKeys.OrganizationScope} ", StringComparison.Ordinal)
                 && m.Contains($"({AuditedAs}{Permissions.RestrictedJuvenile})", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_import_that_leaves_unit_scope_out_resets_it_and_says_what_that_opens()
    {
        await JuvenileByUnitAsync();
        await SetScopeAsync(OrganizationScopes.Units);
        var exported = await Send(new ExportAgencyConfigurationQuery());
        var document = exported with { Settings = [.. exported.Settings!.Where(s => s.Key != ConfigurationKeys.OrganizationScope)] };

        var preview = await Send(new PreviewAgencyConfigurationImportQuery(document));
        var row = preview.Rows.Single(r => r.Section == ConfigurationSections.Settings && r.Key == ConfigurationKeys.OrganizationScope);
        Assert.Equal(ImportRowKind.ResetToDefault, row.Kind);
        Assert.Contains("Importing it confirms restricted access", row.Reason);

        await Send(new ImportAgencyConfigurationCommand(document, ConfigurationSections.All, preview.BaseFingerprint));
        Assert.Equal(OrganizationScopes.AgencyWide, await ScopeAsync());
        await using var db = CreateDb();
        Assert.Contains(await db.AuditLogReadModels.AsNoTracking().Where(a => a.RecordType == "Configuration").Select(a => a.Message).ToListAsync(),
            m => m!.StartsWith($"Configuration {ConfigurationKeys.OrganizationScope} reset", StringComparison.Ordinal)
                 && m.Contains($"({AuditedAs}{Permissions.RestrictedJuvenile})", StringComparison.Ordinal));
    }
}
