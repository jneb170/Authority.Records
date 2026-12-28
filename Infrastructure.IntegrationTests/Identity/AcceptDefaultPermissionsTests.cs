using FluentValidation;
using Infrastructure.IntegrationTests.Organization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Roles.Commands.AcceptDefaultPermissions;
using Modules.Records.Application.Roles.Commands.ReinstateAgencyRole;
using Modules.Records.Application.Roles.Commands.ResetAgencyRole;
using Modules.Records.Application.Roles.Commands.SetAgencyRoleGrants;
using Modules.Records.Application.Roles.Commands.UpdateAgencyRole;
using Modules.Records.Application.Roles.Queries.GetAgencyRoles;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// Roadmap 1.3R, R8, R9 and R24, through the real pipeline: what a role's default gained since the role was last saved is listed
/// with whether the caller may accept it, and accepted at the default's scope. Accepting is a grant (D37), but for the owner's
/// exception: a permission outside restricted access, administration and audit, into a role the editor does not hold. The list and
/// the command answer the same (<see cref="PendingDefaults"/>). A change to a role the editor holds says so on its audit row.
/// Agency B is a new agency, on the defaults.
/// </summary>
public sealed class AcceptDefaultPermissionsTests : OrganizationHarness
{
    private const string Editor = "custom-editor000001";
    private const string Custom = "custom-custom000001";

    public AcceptDefaultPermissionsTests() => ActAs(AdminB, AgencyB, RoleNames.Admin);

    [Fact]
    public async Task What_the_default_gained_is_pending_and_accepted_at_its_scope_and_the_rest_stays_pending()
    {
        // An edited Officer role, saved before the default held evidence.read (at own scope) and name.write.
        await StoreAsync(Edited(RoleNames.Officer, without: [Permissions.IncidentWrite], unseen: [Permissions.EvidenceRead, Permissions.NameWrite]));

        var officer = await RoleAsync(RoleNames.Officer);
        Assert.Equal([Permissions.NameWrite, Permissions.EvidenceRead], officer.Pending.Select(p => p.Permission));
        var evidence = officer.Pending.Single(p => p.Permission == Permissions.EvidenceRead);
        Assert.Equal(new PendingDefaultDto(Permissions.EvidenceRead, "own", evidence.Needs, true, false, null), evidence);
        Assert.Empty(evidence.Needs);
        // The comparison (R8): the default with its scopes, and what the agency took away is not pending.
        Assert.Contains(new RoleGrantDto(Permissions.IncidentWrite, "own"), officer.DefaultGrants);
        Assert.Equal(officer.DefaultPermissions, officer.DefaultGrants.Select(g => g.Permission));

        var version = await Send(new AcceptDefaultPermissionsCommand(RoleNames.Officer, [Permissions.EvidenceRead], officer.Version, false));

        officer = await RoleAsync(RoleNames.Officer);
        Assert.Equal(version, officer.Version);
        Assert.Contains(new RoleGrantDto(Permissions.EvidenceRead, "own"), officer.Grants);
        Assert.Equal([Permissions.NameWrite], officer.Pending.Select(p => p.Permission));
        Assert.DoesNotContain(Permissions.IncidentWrite, officer.Permissions);
        Assert.Equal(["Role Officer changed, accepted from the default: added evidence.read@own."], await RoleMessagesAsync());

        // It reaches the role's people at once.
        ActAs(OfficerB, AgencyB, RoleNames.Officer);
        Assert.Equal(PermissionScope.Own, CurrentUserScopeOf(Permissions.EvidenceRead));
        Assert.False(CurrentUserHas(Permissions.NameWrite));
    }

    [Fact]
    public async Task A_default_role_that_accepts_everything_follows_its_default_again()
    {
        await StoreAsync(Edited(RoleNames.Officer, without: [], unseen: [Permissions.NameWrite]));
        var officer = await RoleAsync(RoleNames.Officer);
        Assert.True(officer.IsCustomized);

        await Send(new AcceptDefaultPermissionsCommand(RoleNames.Officer, [Permissions.NameWrite], officer.Version, false));

        officer = await RoleAsync(RoleNames.Officer);
        Assert.False(officer.IsCustomized);
        Assert.Empty(officer.Pending);
        Assert.EndsWith("It now follows the default.", Assert.Single(await RoleMessagesAsync()));
    }

    [Fact]
    public async Task A_custom_role_sees_what_the_default_it_is_based_on_gained()
    {
        await StoreAsync(CustomRole(Custom, RoleNames.Records, unseen: [Permissions.NameMerge]));

        var pending = Assert.Single((await RoleAsync(Custom)).Pending);
        Assert.Equal((Permissions.NameMerge, "agency", true, false), (pending.Permission, pending.Scope, pending.CanAccept, pending.WithoutHolding));

        await Send(new AcceptDefaultPermissionsCommand(Custom, [Permissions.NameMerge], (await RowAsync(Custom)).Version, false));

        var role = await RoleAsync(Custom);
        Assert.Contains(Permissions.NameMerge, role.Permissions);
        Assert.Empty(role.Pending);
        Assert.True(role.IsCustomized);
    }

    [Fact]
    public async Task Any_role_editor_accepts_an_ordinary_permission_nobody_need_hold_into_a_role_they_do_not_hold()
    {
        // The editor's role holds nothing but what editing roles takes.
        await StoreAsync(EditorRole(), Edited(RoleNames.Records, without: [], unseen: [Permissions.NameMerge]));
        ActAs(AdminB, AgencyB, Editor);

        var records = await RoleAsync(RoleNames.Records);
        var pending = Assert.Single(records.Pending);
        Assert.Equal((true, true, (string?)null), (pending.CanAccept, pending.WithoutHolding, pending.Refusal));
        // The same grant through the ordinary save is refused (D37): the exception is the acceptance's alone.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SetAgencyRoleGrantsCommand(RoleNames.Records,
            [.. records.Grants.Select(g => new RoleGrantInput(g.Permission, g.Scope)), new(Permissions.NameMerge, "agency")], records.Version, true)));

        await Send(new AcceptDefaultPermissionsCommand(RoleNames.Records, [Permissions.NameMerge], records.Version, false));

        Assert.StartsWith("Role Records changed, accepted from the default (beyond what the editor holds: name.merge): added name.merge.",
            Assert.Single(await RoleMessagesAsync()));
    }

    [Fact]
    public async Task An_editor_who_holds_it_at_a_narrower_scope_uses_the_exception_too()
    {
        // The default holds records.print agency-wide; the editor's role holds it at own scope.
        await StoreAsync(EditorRole("records.print@own"), Edited(RoleNames.Records, without: [], unseen: [Permissions.RecordsPrint]));
        ActAs(AdminB, AgencyB, Editor);

        var records = await RoleAsync(RoleNames.Records);
        Assert.True(Assert.Single(records.Pending).WithoutHolding);
        await Send(new AcceptDefaultPermissionsCommand(RoleNames.Records, [Permissions.RecordsPrint], records.Version, false));
        Assert.Contains("(beyond what the editor holds: records.print)", Assert.Single(await RoleMessagesAsync()));
    }

    [Theory]
    [InlineData(RoleNames.Records, Permissions.ReleasePrepare, "Restricted access is given only by someone who holds it")]
    [InlineData(RoleNames.Admin, Permissions.AdminNameIndex, "A permission of the Administration module is given only by someone who holds it")]
    [InlineData(RoleNames.Command, Permissions.AuditRead, "A permission of the Audit module is given only by someone who holds it")]
    public async Task The_exception_stops_at_restricted_access_administration_and_audit(string role, string permission, string because)
    {
        await StoreAsync(EditorRole(), Edited(role, without: [], unseen: [permission]));
        ActAs(AdminB, AgencyB, Editor);

        var listed = await RoleAsync(role);
        var pending = Assert.Single(listed.Pending);
        Assert.False(pending.CanAccept);
        Assert.False(pending.WithoutHolding);
        Assert.StartsWith(because, pending.Refusal);
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new AcceptDefaultPermissionsCommand(role, [permission], listed.Version, ConfirmRestrictedAccess: true)));
        Assert.Contains($"{permission} at agency scope: {because}", refused.Message);
        Assert.Empty(await RoleMessagesAsync());

        // Somebody who holds it accepts it as any grant.
        await StoreAsync(Holder(permission));
        ActAs(AdminB, AgencyB, Editor, HolderKey);
        listed = await RoleAsync(role);
        Assert.True(Assert.Single(listed.Pending).CanAccept);
        await Send(new AcceptDefaultPermissionsCommand(role, [permission], listed.Version, ConfirmRestrictedAccess: true));
        Assert.DoesNotContain("beyond what the editor holds", Assert.Single(await RoleMessagesAsync()));
    }

    [Fact]
    public async Task Every_restricted_administration_and_audit_permission_is_outside_the_exception_and_nothing_else_is()
    {
        // One reading for all of them, so a permission a later release adds is covered without a test of its own.
        await StoreAsync(EditorRole());
        ActAs(AdminB, AgencyB, Editor);
        foreach (var role in RoleNames.Agency)
        {
            var row = Edited(role, without: [], unseen: RolePermissions.For(role)
                .Where(p => p != Permissions.IncidentRead && !RolePermissions.LockedFor(role).Contains(p)).ToArray());
            foreach (var pending in PendingDefaults.Read(role, row, new Dictionary<string, PermissionScope>(), editorHoldsRole: false))
            {
                var outside = RolePermissions.RestrictedAccess.Contains(pending.Permission)
                              || pending.Permission.StartsWith("admin.", StringComparison.Ordinal)
                              || pending.Permission.StartsWith("audit.", StringComparison.Ordinal);
                Assert.True(outside == (pending.Refusal is not null), $"{role}: {pending.Permission}: {pending.Refusal ?? "accepted"}");
            }
        }
    }

    [Fact]
    public async Task Nobody_uses_the_exception_on_a_role_they_hold()
    {
        await StoreAsync(EditorRole(), Edited(RoleNames.Records, without: [], unseen: [Permissions.NameMerge]));
        ActAs(AdminB, AgencyB, Editor, RoleNames.Records);

        var records = await RoleAsync(RoleNames.Records);
        Assert.Contains("You hold this role", Assert.Single(records.Pending).Refusal);
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new AcceptDefaultPermissionsCommand(RoleNames.Records, [Permissions.NameMerge], records.Version, false)));
        Assert.Contains("name.merge at agency scope: You hold this role", refused.Message);
    }

    [Fact]
    public async Task Someone_who_holds_the_permission_may_accept_it_into_their_own_role_and_the_row_says_so()
    {
        await StoreAsync(EditorRole(), Holder(Permissions.NameMerge), Edited(RoleNames.Records, without: [], unseen: [Permissions.NameMerge]));
        ActAs(AdminB, AgencyB, Editor, HolderKey, RoleNames.Records);

        await Send(new AcceptDefaultPermissionsCommand(RoleNames.Records, [Permissions.NameMerge], (await RowAsync(RoleNames.Records)).Version, false));

        Assert.StartsWith("Role Records changed, accepted from the default (changes the editor's own access): added name.merge.",
            Assert.Single(await RoleMessagesAsync()));
    }

    [Fact]
    public async Task The_exception_does_not_switch_on_restricted_access_the_role_keeps_without_what_it_needs()
    {
        // Stored around the command: evidence.custody without evidence.read, which grants nothing (D34). Accepting the read as
        // the code's grant would switch custody on, which the editor does not hold.
        var technician = Edited(RoleNames.EvidenceTechnician, without: [], unseen: [Permissions.EvidenceRead]);
        Assert.Contains(Permissions.EvidenceCustody, RoleGrants.Held(technician).Keys);
        await StoreAsync(EditorRole(), technician);
        ActAs(AdminB, AgencyB, Editor);

        var listed = await RoleAsync(RoleNames.EvidenceTechnician);
        Assert.Contains("It would switch on evidence.custody", Assert.Single(listed.Pending).Refusal);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new AcceptDefaultPermissionsCommand(RoleNames.EvidenceTechnician, [Permissions.EvidenceRead], listed.Version, true)));
    }

    [Fact]
    public async Task Holding_what_is_accepted_is_not_enough_to_switch_on_restricted_access_the_editor_does_not_hold()
    {
        // As above, by an editor who holds evidence.read and the rest of it: custody would come with it, and they don't hold that.
        await StoreAsync(EditorRole(Permissions.EvidenceRead, Permissions.EvidenceIntake, Permissions.EvidenceManage), Holder(Permissions.EvidenceCustody),
            Edited(RoleNames.EvidenceTechnician, without: [], unseen: [Permissions.EvidenceRead]));
        ActAs(AdminB, AgencyB, Editor);
        var refused = Assert.Single((await RoleAsync(RoleNames.EvidenceTechnician)).Pending);
        Assert.False(refused.CanAccept);
        Assert.Contains("It would switch on evidence.custody", refused.Refusal);

        // Somebody who holds what is switched on as well may accept it.
        ActAs(AdminB, AgencyB, Editor, HolderKey);
        var technician = await RoleAsync(RoleNames.EvidenceTechnician);
        Assert.True(Assert.Single(technician.Pending).CanAccept);
        // What is switched on is restricted access given, so it is confirmed as such, and the row names it (R10).
        var asked = await Assert.ThrowsAsync<ConfirmationRequiredException>(() =>
            Send(new AcceptDefaultPermissionsCommand(RoleNames.EvidenceTechnician, [Permissions.EvidenceRead], technician.Version, false)));
        Assert.Equal([Permissions.EvidenceCustody], asked.Permissions);
        await Send(new AcceptDefaultPermissionsCommand(RoleNames.EvidenceTechnician, [Permissions.EvidenceRead], technician.Version, true));
        Assert.Empty((await RoleAsync(RoleNames.EvidenceTechnician)).Pending);
        Assert.Contains("(confirmed as restricted access or limited to units: evidence.custody): added evidence.read", Assert.Single(await RoleMessagesAsync()));
    }

    [Fact]
    public async Task The_exception_covers_what_the_default_gained_and_no_ordinary_permission_that_would_switch_on()
    {
        // name.write is no restricted access, but the default did not gain it: the role kept it without name.read.
        var records = Edited(RoleNames.Records, without: [], unseen: [Permissions.NameRead]);
        Assert.Contains(Permissions.NameWrite, RoleGrants.Held(records).Keys);
        await StoreAsync(EditorRole(), records);
        ActAs(AdminB, AgencyB, Editor);

        var listed = await RoleAsync(RoleNames.Records);
        var pending = Assert.Single(listed.Pending);
        Assert.False(pending.CanAccept);
        Assert.Contains("name.write", pending.Refusal);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new AcceptDefaultPermissionsCommand(RoleNames.Records, [Permissions.NameRead], listed.Version, true)));
    }

    [Fact]
    public async Task A_permission_of_a_module_limited_to_units_needs_the_confirmation_as_well()
    {
        var patrol = await CreateUnitAsync("Patrol", agencyId: AgencyB);
        var version = (await Send(new Modules.Records.Application.ModuleAccess.Queries.GetAgencyModules.GetAgencyModulesQuery()))
            .Single(m => m.Key == ModuleCatalog.Arrests).Version;
        await Send(new Modules.Records.Application.ModuleAccess.Commands.SetAgencyModuleUnits.SetAgencyModuleUnitsCommand(
            ModuleCatalog.Arrests, Limited: true, [patrol], version, ConfirmRestrictedAccess: true));
        await StoreAsync(Edited(RoleNames.Analyst, without: [], unseen: [Permissions.ArrestRead]));
        var analyst = await RowAsync(RoleNames.Analyst);

        var asked = await Assert.ThrowsAsync<ConfirmationRequiredException>(() =>
            Send(new AcceptDefaultPermissionsCommand(RoleNames.Analyst, [Permissions.ArrestRead], analyst.Version, ConfirmRestrictedAccess: false)));
        Assert.Equal([Permissions.ArrestRead], asked.Permissions);
        await Send(new AcceptDefaultPermissionsCommand(RoleNames.Analyst, [Permissions.ArrestRead], analyst.Version, ConfirmRestrictedAccess: true));
    }

    [Fact]
    public async Task An_ordinary_save_switches_on_what_a_role_keeps_only_for_an_editor_who_holds_it()
    {
        // The same role, given evidence.read by a save of its grants (D37) instead of an acceptance.
        await StoreAsync(EditorRole(Permissions.EvidenceRead, Permissions.EvidenceIntake, Permissions.EvidenceManage), Holder(Permissions.EvidenceCustody),
            Edited(RoleNames.EvidenceTechnician, without: [], unseen: [Permissions.EvidenceRead]));
        ActAs(AdminB, AgencyB, Editor);
        var technician = await RoleAsync(RoleNames.EvidenceTechnician);
        SetAgencyRoleGrantsCommand Save(bool confirm) => new(RoleNames.EvidenceTechnician,
            [.. technician.Grants.Select(g => new RoleGrantInput(g.Permission, g.Scope)), new(Permissions.EvidenceRead, "agency")], technician.Version, confirm);

        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(Save(confirm: true)));
        Assert.EndsWith("You don't hold: evidence.custody.", refused.Message);

        ActAs(AdminB, AgencyB, Editor, HolderKey);
        await Assert.ThrowsAsync<ConfirmationRequiredException>(() => Send(Save(confirm: false)));
        await Send(Save(confirm: true));
        Assert.Contains(Permissions.EvidenceRead, (await RoleAsync(RoleNames.EvidenceTechnician)).Permissions);
    }

    [Fact]
    public async Task What_needs_a_permission_that_cannot_be_accepted_with_it_cannot_be_accepted()
    {
        // The agency took arrests from Supervisor, then the default gained arrest.delete, which needs arrest.read.
        await StoreAsync(Edited(RoleNames.Supervisor, without: [Permissions.ArrestRead, Permissions.ArrestWrite, Permissions.ArrestApprove],
            unseen: [Permissions.ArrestDelete]));

        var supervisor = await RoleAsync(RoleNames.Supervisor);
        var pending = Assert.Single(supervisor.Pending);
        Assert.Equal([Permissions.ArrestRead], pending.Needs);
        Assert.Equal((false, false, "It needs arrest.read, which the role does not hold and you can't accept with it."),
            (pending.CanAccept, pending.WithoutHolding, pending.Refusal));
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new AcceptDefaultPermissionsCommand(RoleNames.Supervisor, [Permissions.ArrestDelete], supervisor.Version, true)));
        Assert.Equal($"You can't accept arrest.delete: {pending.Refusal}", refused.Message);
        Assert.Empty(await RoleMessagesAsync());
    }

    [Fact]
    public async Task What_needs_a_pending_permission_the_editor_may_not_accept_waits_with_it()
    {
        // evidence.read would switch on custody, which the editor does not hold, so what needs evidence.read waits as well.
        await StoreAsync(EditorRole(Permissions.EvidenceRead),
            Edited(RoleNames.EvidenceTechnician, without: [], unseen: [Permissions.EvidenceRead, Permissions.EvidenceManage]));
        ActAs(AdminB, AgencyB, Editor);

        var technician = await RoleAsync(RoleNames.EvidenceTechnician);
        var manage = technician.Pending.Single(p => p.Permission == Permissions.EvidenceManage);
        Assert.False(manage.CanAccept);
        Assert.StartsWith("It needs evidence.read", manage.Refusal);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new AcceptDefaultPermissionsCommand(
            RoleNames.EvidenceTechnician, [Permissions.EvidenceRead, Permissions.EvidenceManage], technician.Version, true)));
    }

    [Fact]
    public async Task A_permission_is_accepted_only_with_what_it_needs()
    {
        await StoreAsync(Edited(RoleNames.Officer, without: [], unseen: [Permissions.ArrestRead, Permissions.ArrestWrite]));
        var officer = await RoleAsync(RoleNames.Officer);
        Assert.Equal([Permissions.ArrestRead], officer.Pending.Single(p => p.Permission == Permissions.ArrestWrite).Needs);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new AcceptDefaultPermissionsCommand(RoleNames.Officer, [Permissions.ArrestWrite], officer.Version, false)));
        Assert.Contains("arrest.write needs arrest.read", refused.Message);

        await Send(new AcceptDefaultPermissionsCommand(RoleNames.Officer, [Permissions.ArrestWrite, Permissions.ArrestRead], officer.Version, false));
        Assert.Contains(new RoleGrantDto(Permissions.ArrestWrite, "own"), (await RoleAsync(RoleNames.Officer)).Grants);
    }

    [Fact]
    public async Task Restricted_access_accepted_needs_the_confirmation_and_the_row_names_it()
    {
        await StoreAsync(Holder(Permissions.ReleasePrepare), Edited(RoleNames.Records, without: [], unseen: [Permissions.ReleasePrepare]));
        ActAs(AdminB, AgencyB, RoleNames.Admin, HolderKey);
        var version = (await RowAsync(RoleNames.Records)).Version;

        var asked = await Assert.ThrowsAsync<ConfirmationRequiredException>(() =>
            Send(new AcceptDefaultPermissionsCommand(RoleNames.Records, [Permissions.ReleasePrepare], version, ConfirmRestrictedAccess: false)));
        Assert.Equal([Permissions.ReleasePrepare], asked.Permissions);

        await Send(new AcceptDefaultPermissionsCommand(RoleNames.Records, [Permissions.ReleasePrepare], version, ConfirmRestrictedAccess: true));
        Assert.Contains("(confirmed as restricted access or limited to units: release.prepare): added release.prepare", Assert.Single(await RoleMessagesAsync()));
    }

    [Fact]
    public async Task An_acceptance_that_adds_to_a_conflict_the_agency_enforces_is_refused()
    {
        // An edited role that already holds admin.users, about to be given restricted access as well.
        var row = Edited(RoleNames.Records, without: [], unseen: [Permissions.ReleasePrepare], also: [Permissions.AdminUsers]);
        // The role's other restricted access is taken off, so the acceptance is what makes the conflict.
        row.SetPermissions([.. RoleGrants.Stored(RoleGrants.Held(row)).Where(g => !RolePermissions.RestrictedAccess.Contains(AgencyRole.PermissionOf(g)))],
            RoleGrants.StoredDefaults(RoleNames.Records));
        await StoreAsync(Holder(Permissions.ReleasePrepare), row);
        ActAs(AdminB, AgencyB, RoleNames.Admin, HolderKey);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.UserAdminRestrictedMode, SeparationModes.Enforce));

        await Assert.ThrowsAsync<SeparationOfDutiesRefusedException>(async () =>
            await Send(new AcceptDefaultPermissionsCommand(RoleNames.Records, [Permissions.ReleasePrepare], (await RowAsync(RoleNames.Records)).Version, true)));
    }

    [Fact]
    public async Task What_is_not_pending_is_refused_whether_held_taken_away_or_never_the_defaults()
    {
        await StoreAsync(Edited(RoleNames.Officer, without: [Permissions.IncidentWrite], unseen: [Permissions.NameWrite]));
        var version = (await RowAsync(RoleNames.Officer)).Version;

        foreach (var permission in new[] { Permissions.IncidentRead, Permissions.IncidentWrite, Permissions.NameMerge })
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Send(new AcceptDefaultPermissionsCommand(RoleNames.Officer, [permission, Permissions.NameWrite], version, true)));
            Assert.EndsWith($"Not one of those: {permission}.", refused.Message);
        }
        Assert.Empty(await RoleMessagesAsync());

        await Assert.ThrowsAsync<ValidationException>(() => Send(new AcceptDefaultPermissionsCommand(RoleNames.Officer, [], version, true)));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new AcceptDefaultPermissionsCommand(RoleNames.Officer, ["super.jurisdictions"], version, true)));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new AcceptDefaultPermissionsCommand(RoleNames.Officer, [Permissions.NameWrite, Permissions.NameWrite], version, true)));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new AcceptDefaultPermissionsCommand(RoleNames.Super, [Permissions.NameWrite], version, true)));
    }

    [Fact]
    public async Task Nothing_is_pending_for_a_role_that_follows_its_default_is_on_its_legacy_basis_or_was_made_empty()
    {
        var empty = AgencyRole.CreateCustom(JurisdictionId, AgencyB, Custom, "Volunteer", null, null, [], null);
        await StoreAsync(empty);
        Assert.All(await Send(new GetAgencyRolesQuery()), r => Assert.Empty(r.Pending));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new AcceptDefaultPermissionsCommand(RoleNames.Officer, [Permissions.NameWrite], 0, true)));

        // Agency A's older roles are kept on their legacy basis (D26), which follows the default too.
        AsAdminA();
        var legacy = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Officer);
        Assert.Equal(AgencyRole.LegacyBasis, legacy.Basis);
        Assert.Empty(legacy.Pending);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new AcceptDefaultPermissionsCommand(RoleNames.Officer, [Permissions.EvidenceRead], legacy.Version, true)));
    }

    [Fact]
    public async Task A_role_saved_before_roles_were_data_is_read_against_the_defaults_of_that_day()
    {
        // No DefaultsSeen: what the agency took away before 3a is not offered back, and only what a release added since is.
        foreach (var role in new[] { RoleNames.Officer, RoleNames.Records, RoleNames.Admin })
        {
            var row = AgencyRole.Create(JurisdictionId, AgencyB, role);
            row.SetPermissions([Permissions.IncidentRead, .. RolePermissions.LockedFor(role)], RoleGrants.StoredDefaults(role));
            Assert.Null(row.DefaultsSeen);

            var pending = PendingDefaults.Of(role, row).Select(p => p.Key).ToList();

            var then = RolePermissions.AsOfRoleEditor(role).Select(AgencyRole.PermissionOf).ToHashSet();
            Assert.Equal(RolePermissions.For(role).Except(then).Except(RoleGrants.Held(row).Keys).Order(), pending.Order());
        }
    }

    [Fact]
    public async Task A_retired_role_a_stale_version_and_a_role_the_agency_does_not_have_are_refused()
    {
        var row = Edited(RoleNames.Officer, without: [], unseen: [Permissions.NameWrite]);
        row.Retire(DateTime.UnixEpoch);
        await StoreAsync(row, Edited(RoleNames.Records, without: [], unseen: [Permissions.NameMerge]));

        Assert.Empty((await RoleAsync(RoleNames.Officer, includeRetired: true)).Pending);
        await Assert.ThrowsAsync<RoleRetiredException>(() => Send(new AcceptDefaultPermissionsCommand(RoleNames.Officer, [Permissions.NameWrite], 0, true)));
        var records = await RowAsync(RoleNames.Records);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new AcceptDefaultPermissionsCommand(RoleNames.Records, [Permissions.NameMerge], records.Version + 1, true)));
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new AcceptDefaultPermissionsCommand("custom-zzzzzzzzzzzz", [Permissions.NameMerge], 0, true)));
        Assert.Equal("Role not found.", missing.Message);

        // Editing roles is admin.roles alone.
        ActAs(OfficerB, AgencyB, RoleNames.Records);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new AcceptDefaultPermissionsCommand(RoleNames.Records, [Permissions.NameMerge], records.Version, true)));
    }

    [Fact]
    public async Task A_change_to_a_role_the_editor_holds_is_marked_and_a_change_to_another_or_to_a_name_is_not()
    {
        // R24: grants, a reset and a reinstatement, on Admin by its holder and on Analyst by somebody who is not one.
        var admin = await RoleAsync(RoleNames.Admin);
        var version = await Send(new SetAgencyRoleGrantsCommand(RoleNames.Admin,
            [.. admin.Grants.Where(g => g.Permission != Permissions.NameMerge).Select(g => new RoleGrantInput(g.Permission, g.Scope))], admin.Version, true));
        await StoreAsync(Holder(Permissions.NameMerge));
        ActAs(AdminB, AgencyB, RoleNames.Admin, HolderKey);
        await Send(new ResetAgencyRoleCommand(RoleNames.Admin, version, true));
        var analyst = await RoleAsync(RoleNames.Analyst);
        await Send(new SetAgencyRoleGrantsCommand(RoleNames.Analyst, [new(Permissions.IncidentRead, "agency")], analyst.Version, true));

        Assert.Equal([
            "Role Admin changed (changes the editor's own access): removed name.merge.",
            "Role Admin changed (changes the editor's own access): added name.merge. It now follows the default.",
        ], (await RoleMessagesAsync()).Take(2));
        Assert.DoesNotContain("own access", (await RoleMessagesAsync())[2]);

        await Send(new UpdateAgencyRoleCommand(RoleNames.Admin, "System administrator", null, (await RowAsync(RoleNames.Admin)).Version));
        Assert.DoesNotContain("own access", Assert.Single(await RoleMessagesAsync("Renamed")));

        var retired = Edited(RoleNames.Dispatcher, without: [], unseen: []);
        retired.Retire(DateTime.UnixEpoch);
        await StoreAsync(retired);
        ActAs(AdminB, AgencyB, RoleNames.Admin);
        await Send(new ReinstateAgencyRoleCommand(RoleNames.Dispatcher, (await RowAsync(RoleNames.Dispatcher)).Version, true));
        Assert.Equal("Role Dispatcher reinstated.", Assert.Single(await RoleMessagesAsync("Reinstated")));

        // Who holds a retired role is asked of the accounts, since nobody is "in" it while it is retired (R12).
        var own = EditorRole();
        own.Retire(DateTime.UnixEpoch);
        await StoreAsync(own);
        _holders[Editor] = AdminB;
        await Send(new ReinstateAgencyRoleCommand(Editor, (await RowAsync(Editor)).Version, true));
        Assert.EndsWith("reinstated (changes the editor's own access).",
            Assert.Single(await RoleMessagesAsync("Reinstated"), m => m != "Role Dispatcher reinstated."));
    }

    /// <summary>One holder a role, where a test names one; the harness has no accounts database.</summary>
    private readonly Dictionary<string, Guid> _holders = new(StringComparer.Ordinal);

    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton<IUserRoleStore>(new OneHolderRoleStore(this));

    private sealed class OneHolderRoleStore(AcceptDefaultPermissionsTests test) : IUserRoleStore
    {
        public Task<UserRoleAccount?> FindAsync(Guid userId, CancellationToken cancellationToken = default) => Task.FromResult<UserRoleAccount?>(null);

        public Task<IReadOnlyList<UserRoleAccount>> GetAgencyAccountsAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<UserRoleAccount>>([]);

        public Task<IReadOnlyList<RoleHolder>> GetRoleHoldersAsync(
            Guid agencyId, string role, DateOnly from, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<RoleHolder>>(agencyId == test.AgencyB && test._holders.TryGetValue(role, out var holder) ? [new(holder, null)] : []);

        public Task<IReadOnlyList<AccountWithoutHomeAgency>> GetAccountsWithoutHomeAgencyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AccountWithoutHomeAgency>>([]);

        public Task<IReadOnlyList<UserAccountRefusal>> SetRolesAsync(
            Guid userId, IReadOnlyCollection<string> remove, IReadOnlyCollection<string> add, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("This harness gives no roles.");
    }

    private const string HolderKey = "custom-holder000001";

    /// <summary>A role holding only what editing roles takes, and <paramref name="also"/>.</summary>
    private AgencyRole EditorRole(params string[] also)
        => AgencyRole.CreateCustom(JurisdictionId, AgencyB, Editor, "Role editor", null, null, [Permissions.AdminRoles, Permissions.ConfigRead, .. also], null);

    /// <summary>A role holding <paramref name="permission"/> and what it needs, for an editor who may give it.</summary>
    private AgencyRole Holder(string permission)
        => AgencyRole.CreateCustom(JurisdictionId, AgencyB, HolderKey, "Holder", null, null, [permission, .. PermissionCatalog.Requires(permission)], null);

    /// <summary>
    /// The default role as the agency edited it: its default less <paramref name="without"/>, which the agency took away, and less
    /// <paramref name="unseen"/>, which the default did not hold yet when the row was saved; and <paramref name="also"/> given.
    /// </summary>
    private AgencyRole Edited(string role, string[] without, string[] unseen, string[]? also = null)
    {
        var defaults = RoleGrants.StoredDefaults(role);
        bool Is(string grant, string[] permissions) => permissions.Contains(AgencyRole.PermissionOf(grant));
        var then = defaults.Where(g => !Is(g, unseen)).ToList();
        var row = AgencyRole.Create(JurisdictionId, AgencyB, role);
        // Saved against the default of the day; a grant more keeps a role edited that held the whole default of that day.
        var extra = without.Length > 0 || also is not null ? [] : new[] { "x.extra" };
        row.SetPermissions([.. then.Where(g => !Is(g, without)), .. also ?? [], .. extra], then, savedByEditor: true);
        row.SetPermissions([.. then.Where(g => !Is(g, without)), .. also ?? []], [.. then, "x.placeholder"], savedByEditor: false);
        row.ClearDomainEvents();
        Assert.True(row.IsCustomized);
        return row;
    }

    private AgencyRole CustomRole(string key, string basedOn, string[] unseen)
    {
        var then = RoleGrants.StoredDefaults(basedOn).Where(g => !unseen.Contains(AgencyRole.PermissionOf(g))).ToList();
        return AgencyRole.CreateCustom(JurisdictionId, AgencyB, key, "Reserve clerk", null, basedOn, then, then);
    }

    private async Task StoreAsync(params AgencyRole[] rows)
    {
        await using var db = CreateDb();
        foreach (var row in rows)
            row.ClearDomainEvents();
        db.AgencyRoles.AddRange(rows);
        await db.SaveChangesAsync();
        ForgetRoles(AgencyB);
    }

    private async Task<AgencyRoleDto> RoleAsync(string key, bool includeRetired = false)
        => (await Send(new GetAgencyRolesQuery(includeRetired))).Single(r => r.Name == key);

    private async Task<AgencyRole> RowAsync(string key)
    {
        await using var db = CreateDb();
        return await db.AgencyRoles.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.AgencyId == AgencyB && r.RoleName == key);
    }

    private async Task<List<string>> RoleMessagesAsync(string action = "PermissionsChanged")
    {
        await using var db = CreateDb();
        return (await db.AuditLogReadModels.IgnoreQueryFilters()
                .Where(a => a.AgencyId == AgencyB && a.RecordType == "Role" && a.ActionType == action)
                .Select(a => new { a.OccurredOnUtc, a.Message }).ToListAsync())
            .OrderBy(a => a.OccurredOnUtc).Select(a => a.Message).ToList();
    }
}
