using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Roles.Commands.SetUserRoles;
using Modules.Records.Application.Users;
using Modules.Records.Application.Users.Commands.CreateUserAccount;
using Modules.Records.Application.Users.Commands.DeleteUserAccount;
using Modules.Records.Application.Users.Commands.UpdateUserAccount;

namespace Modules.Records.Application.Tests.Users;

/// <summary>
/// Roadmap 1.3 PR 7b: a user's roles through the role writer (<see cref="SetUserRolesCommand"/>, and the create and update
/// requests through <see cref="UserRoleAssignment"/>), the last-administrator rule, and the owner's rulings of 13 December
/// (#702): user administration reaches only the agencies where the caller holds <c>admin.users</c> (Q1); a user whose roles
/// grant more than the caller holds is not deactivated or deleted (Q2); nor is the caller's own account (Q6). Each refusal is
/// thrown before anything is written. The same cases run against the real host in <c>UserRolesApiTests</c>.
/// </summary>
public sealed class UserRolesRequestTests
{
    private static readonly Guid North = Guid.Parse("40000000-0000-0000-0000-000000000001");
    private static readonly Guid South = Guid.Parse("40000000-0000-0000-0000-000000000002");
    private static readonly Guid Caller = Guid.Parse("50000000-0000-0000-0000-000000000001");
    private static readonly Guid Target = Guid.Parse("50000000-0000-0000-0000-000000000002");
    private static readonly Guid Other = Guid.Parse("50000000-0000-0000-0000-000000000003");

    /// <summary>The caller is Admin of North, the target an Officer of North; both agencies' roles hold their defaults.</summary>
    private static UserAdministrationFakes Fakes(string[]? targetRoles = null, Guid[]? targetAgencies = null)
    {
        var f = new UserAdministrationFakes(Caller);
        f.AgencyNames.Names[North] = "North Agency";
        f.AgencyNames.Names[South] = "South Agency";
        f.Account(Caller, [RoleNames.Admin], [North]);
        f.Account(Target, targetRoles ?? [RoleNames.Officer], targetAgencies ?? [North]);
        f.Users.Manageable = new ManagedUserDto(Target, "target@agency.example", "Tara", "Get", "Tara Get", true, North,
            targetRoles ?? [RoleNames.Officer], [], false, true);
        return f;
    }

    private static SetUserRolesHandler SetRoles(UserAdministrationFakes f) =>
        new(f.Users, f.Roles, f.Assignment(), f.Permissions, f.AgencyNames);

    private static UpdateUserAccountHandler Update(UserAdministrationFakes f) =>
        new(f.Users, f.Roles, f.Assignment(), f.Permissions, f.AgencyNames);

    private static DeleteUserAccountHandler Delete(UserAdministrationFakes f) =>
        new(f.Users, f.Roles, f.Assignment(), f.Permissions, f.AgencyNames);

    private static UpdateUserAccountCommand Save(Guid id, string[] roles, bool isActive = true, Guid[]? agencies = null) =>
        new(id, "Tara", "Get", "target@agency.example", isActive, North, roles, agencies ?? []);

    /// <summary>Command in North holds every permission Admin holds there but admin.roles: it reaches North, and is not one of its administrators.</summary>
    private static void CommandManagesUsersOnly(UserAdministrationFakes f, Guid agency) =>
        f.Permissions.Set(agency, RoleNames.Command, RolePermissions.For(RoleNames.Admin).Where(p => p != Permissions.AdminRoles).ToArray());

    [Fact]
    public async Task A_role_whose_permissions_the_caller_holds_is_given_after_the_check_and_the_users_sessions_end_with_it()
    {
        var f = Fakes();

        await SetRoles(f).Handle(new SetUserRolesCommand(Target, [RoleNames.Officer, RoleNames.Records]), default);

        var write = Assert.Single(f.Roles.RoleWrites);
        Assert.Equal(Target, write.UserId);
        Assert.Empty(write.Removed);
        Assert.Equal([RoleNames.Records], write.Added);

        // The same roles again change nothing and write nothing.
        await SetRoles(f).Handle(new SetUserRolesCommand(Target, [RoleNames.Records, RoleNames.Officer]), default);
        Assert.Single(f.Roles.RoleWrites);
    }

    [Fact]
    public async Task Nobody_changes_their_own_roles_and_only_the_agency_roles_spelled_exactly_can_be_given()
    {
        var f = Fakes();
        f.Users.Manageable = f.Users.Manageable! with { Id = Caller };

        var own = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            SetRoles(f).Handle(new SetUserRolesCommand(Caller, [RoleNames.Admin, RoleNames.Records]), default));
        Assert.Equal(UserRoleAssignmentRule.OwnRoles, own.Message);

        var unknown = await Assert.ThrowsAsync<ValidationException>(() =>
            SetRoles(f).Handle(new SetUserRolesCommand(Target, ["officer", RoleNames.Super]), default));
        Assert.All(unknown.Errors, e => Assert.Equal(("Roles", UserRoleAssignmentRule.UnknownRoleCode), (e.PropertyName, e.ErrorCode)));
        Assert.Empty(f.Roles.RoleWrites);
    }

    [Fact]
    public async Task A_role_granting_a_permission_the_caller_lacks_in_one_of_the_users_agencies_is_refused()
    {
        var f = Fakes();
        f.Permissions.Set(North, RoleNames.Admin, RolePermissions.For(RoleNames.Admin).Where(p => p != Permissions.CaseSupervise).ToArray());

        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            SetRoles(f).Handle(new SetUserRolesCommand(Target, [RoleNames.Officer, RoleNames.InvestigationsSupervisor]), default));

        Assert.Contains($"The {RoleNames.InvestigationsSupervisor} role grants permissions you don't hold: {Permissions.CaseSupervise}", refused.Message);
        Assert.Empty(f.Roles.RoleWrites);
    }

    [Fact]
    public async Task User_administration_reaches_only_the_agencies_where_the_caller_holds_admin_users()
    {
        // Q1: the caller (Command, which manages users in North) belongs to South too, where Command keeps its default and
        // does not hold admin.users, so South is out of their reach: a role given to a user who also belongs to South is
        // refused there, as for an agency they are not in. (Admin always holds admin.users, RolePermissions.LockedFor.)
        Assert.DoesNotContain(Permissions.AdminUsers, RolePermissions.For(RoleNames.Command));
        var f = Fakes(targetAgencies: [North, South]);
        f.Account(Caller, [RoleNames.Command], [North, South], home: North);
        f.Permissions.Set(North, RoleNames.Command, RolePermissions.For(RoleNames.Admin).ToArray());

        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            SetRoles(f).Handle(new SetUserRolesCommand(Target, [RoleNames.Officer, RoleNames.Records]), default));
        Assert.Contains("an agency where you don't manage users", refused.Message);
        Assert.Empty(f.Roles.RoleWrites);

        // Where they manage users in both, the same role is given.
        f.Permissions.Set(South, RoleNames.Command, RolePermissions.For(RoleNames.Admin).ToArray());
        await SetRoles(f).Handle(new SetUserRolesCommand(Target, [RoleNames.Officer, RoleNames.Records]), default);
        Assert.Single(f.Roles.RoleWrites);
    }

    [Fact]
    public async Task Restricted_access_the_caller_lacks_is_recorded_first_and_not_given_when_the_row_cannot_be_written()
    {
        var f = Fakes();
        f.Audit.Fail = true;

        await Assert.ThrowsAsync<AuditUnavailableException>(() =>
            SetRoles(f).Handle(new SetUserRolesCommand(Target, [RoleNames.Officer, RoleNames.InternalAffairs]), default));
        Assert.Empty(f.Roles.RoleWrites);

        f.Audit.Fail = false;
        await SetRoles(f).Handle(new SetUserRolesCommand(Target, [RoleNames.Officer, RoleNames.InternalAffairs]), default);

        var row = Assert.Single(f.Audit.Entries);
        Assert.Equal((AuditCategories.Account, UserRoleAssignmentRule.RestrictedAccessGivenAction, "Warning", North, Caller),
            (row.Category, row.ActionType, row.Severity, row.AgencyId, row.UserId));
        Assert.Contains(Permissions.RestrictedInternal, row.Message);
        Assert.Single(f.Roles.RoleWrites);
    }

    [Fact]
    public async Task Taking_the_role_of_an_agencys_last_administrator_away_is_refused_naming_the_agency()
    {
        // The caller manages users in North (Command, holding admin.users) but is not one of its administrators.
        var f = Fakes(targetRoles: [RoleNames.Admin, RoleNames.Officer]);
        f.Account(Caller, [RoleNames.Command], [North]);
        CommandManagesUsersOnly(f, North);

        // Neither a jurisdiction admin (no home agency) nor an inactive Admin counts.
        f.Account(Other, [RoleNames.Admin], [North], home: Guid.Empty);
        f.Account(Guid.Parse("50000000-0000-0000-0000-000000000004"), [RoleNames.Admin], [North], active: false);

        var refused = await Assert.ThrowsAsync<LastAdministratorRefusedException>(() =>
            SetRoles(f).Handle(new SetUserRolesCommand(Target, [RoleNames.Officer]), default));
        Assert.StartsWith("North Agency would be left with no administrator", refused.Message);
        Assert.Empty(f.Roles.RoleWrites);

        // Another active administrator with a home agency, whose home is elsewhere, counts: the role is taken away.
        f.Account(Other, [RoleNames.Admin], [South, North], home: South);
        await SetRoles(f).Handle(new SetUserRolesCommand(Target, [RoleNames.Officer]), default);
        Assert.Equal([RoleNames.Admin], Assert.Single(f.Roles.RoleWrites).Removed);
    }

    [Fact]
    public async Task The_rule_is_checked_in_each_agency_the_user_belongs_to_since_a_role_is_global()
    {
        var f = Fakes(targetRoles: [RoleNames.Admin, RoleNames.Officer], targetAgencies: [North, South]);
        f.Account(Other, [RoleNames.Admin], [North]);

        // North keeps the caller and Other; South has the target alone.
        var refused = await Assert.ThrowsAsync<LastAdministratorRefusedException>(() =>
            SetRoles(f).Handle(new SetUserRolesCommand(Target, [RoleNames.Officer]), default));
        Assert.StartsWith("South Agency would be left", refused.Message);

        // A role taken away from someone who is not an administrator anywhere is always allowed.
        f.Account(Target, [RoleNames.Records, RoleNames.Officer], [North, South]);
        await SetRoles(f).Handle(new SetUserRolesCommand(Target, [RoleNames.Officer]), default);
        Assert.Single(f.Roles.RoleWrites);
    }

    [Fact]
    public async Task Deactivating_or_deleting_an_agencys_last_administrator_is_refused()
    {
        // The caller is a jurisdiction admin (Admin, no home agency): they hold what the target holds (Q2) and are not one of
        // North's administrators (R14), so the target is its last.
        var f = Fakes(targetRoles: [RoleNames.Admin]);
        f.Account(Caller, [RoleNames.Admin], [North], home: Guid.Empty);

        await Assert.ThrowsAsync<LastAdministratorRefusedException>(() =>
            Update(f).Handle(Save(Target, [RoleNames.Admin], isActive: false), default));
        await Assert.ThrowsAsync<LastAdministratorRefusedException>(() =>
            Delete(f).Handle(new DeleteUserAccountCommand(Target), default));
        Assert.Empty(f.Users.Calls);

        // With a second administrator both are made.
        f.Account(Other, [RoleNames.Admin], [North]);
        await Update(f).Handle(Save(Target, [RoleNames.Admin], isActive: false), default);
        await Delete(f).Handle(new DeleteUserAccountCommand(Target), default);
        Assert.Equal(["Update", "Delete"], f.Users.Calls);
    }

    [Fact]
    public async Task The_checks_and_writes_the_rule_covers_wait_for_one_another()
    {
        // Two administrators who are each other's only fellow administrator must not take each other's role away at once:
        // a request covered by the rule does not start its checks while another holds the gate.
        var f = Fakes();
        Task<MediatR.Unit> waiting;
        using (await LastAdministratorRule.SerializeAsync(default))
        {
            waiting = SetRoles(f).Handle(new SetUserRolesCommand(Target, [RoleNames.Officer, RoleNames.Records]), default);
            Assert.False(waiting.IsCompleted);
            Assert.Empty(f.Roles.RoleWrites);
        }

        await waiting.WaitAsync(TimeSpan.FromMinutes(1));
        Assert.Single(f.Roles.RoleWrites);
    }

    [Fact]
    public async Task A_user_whose_roles_grant_more_than_the_caller_holds_is_not_deactivated_or_deleted_restricted_access_aside()
    {
        // Q2: North's Admin no longer holds case.supervise, which the target's role does.
        var f = Fakes(targetRoles: [RoleNames.InvestigationsSupervisor]);
        f.Permissions.Set(North, RoleNames.Admin, RolePermissions.For(RoleNames.Admin).Where(p => p != Permissions.CaseSupervise).ToArray());

        Assert.Equal(UserRoleAssignmentRule.HoldsMore, (await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Update(f).Handle(Save(Target, [RoleNames.InvestigationsSupervisor], isActive: false), default))).Message);
        Assert.Equal(UserRoleAssignmentRule.HoldsMore, (await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Delete(f).Handle(new DeleteUserAccountCommand(Target), default))).Message);

        // Nor one who also belongs to an agency the caller does not reach, where their roles grant anything.
        var elsewhere = Fakes(targetAgencies: [North, South]);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Delete(elsewhere).Handle(new DeleteUserAccountCommand(Target), default));
        Assert.Empty(f.Users.Calls.Concat(elsewhere.Users.Calls));

        // Restricted access is a separate duty (D27): a user who holds only that beyond the caller is deactivated and deleted.
        var restricted = Fakes(targetRoles: [RoleNames.InternalAffairs]);
        await Update(restricted).Handle(Save(Target, [RoleNames.InternalAffairs], isActive: false), default);
        await Delete(restricted).Handle(new DeleteUserAccountCommand(Target), default);
        Assert.Equal(["Update", "Delete"], restricted.Users.Calls);
    }

    [Fact]
    public async Task An_administrator_cannot_deactivate_or_delete_their_own_account_but_may_edit_the_rest_of_it()
    {
        var f = Fakes();
        f.Users.Manageable = f.Users.Manageable! with { Id = Caller, Roles = [RoleNames.Admin] };

        Assert.Equal(UserAccountRefusals.OwnDeactivation, (await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Update(f).Handle(Save(Caller, [RoleNames.Admin], isActive: false), default))).Message);
        Assert.Equal(UserAccountRefusals.OwnDeletion, (await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Delete(f).Handle(new DeleteUserAccountCommand(Caller), default))).Message);
        Assert.Empty(f.Users.Calls);

        await Update(f).Handle(Save(Caller, [RoleNames.Admin]), default);
        Assert.Equal(["Update"], f.Users.Calls);
        Assert.Empty(f.Roles.RoleWrites);
    }

    [Fact]
    public async Task An_update_checks_its_roles_in_the_agencies_it_adds_before_saving_and_writes_them_after_the_account()
    {
        // The body adds South, which the caller reaches but where their Admin role does not hold case.supervise.
        var f = Fakes();
        f.Account(Caller, [RoleNames.Admin], [North, South], home: North);
        f.Permissions.Set(South, RoleNames.Admin, RolePermissions.For(RoleNames.Admin).Where(p => p != Permissions.CaseSupervise).ToArray());

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Update(f).Handle(
            Save(Target, [RoleNames.Officer, RoleNames.InvestigationsSupervisor], agencies: [South]), default));
        Assert.Empty(f.Users.Calls);
        Assert.Empty(f.Roles.RoleWrites);

        // A role held in both is saved: the account first, then the role.
        f.Users.Calls.Clear();
        await Update(f).Handle(Save(Target, [RoleNames.Officer, RoleNames.Records], agencies: [South]), default);
        Assert.Equal(["Update"], f.Users.Calls);
        Assert.Equal([RoleNames.Records], Assert.Single(f.Roles.RoleWrites).Added);
        Assert.Equal([South], f.Users.Saved!.AgencyIds);
    }

    [Fact]
    public async Task An_update_whose_warning_row_cannot_be_written_saves_the_account_but_gives_no_role()
    {
        // Every rule is checked before the account is saved; the warning row is written with the roles, after it, so a row
        // never names a grant the account's own refusals stopped. When it cannot be written, the grant is not made.
        var f = Fakes();
        f.Audit.Fail = true;

        await Assert.ThrowsAsync<AuditUnavailableException>(() =>
            Update(f).Handle(Save(Target, [RoleNames.Officer, RoleNames.InternalAffairs]), default));

        Assert.Equal(["Update"], f.Users.Calls);
        Assert.Empty(f.Roles.RoleWrites);
        Assert.Empty(f.Audit.Entries);
    }

    [Fact]
    public async Task A_new_account_gets_its_roles_through_the_role_writer_and_is_not_left_behind_when_they_cannot_be_given()
    {
        var f = Fakes();
        var created = f.Users.CreatedId;
        f.Users.OnCreate = id => f.Account(id, [], [North]);
        var handler = new CreateUserAccountHandler(f.Users, f.Roles, f.Assignment(), f.Tenant);
        var command = new CreateUserAccountCommand("Dana", "Rivera", "dana@agency.example", North, [RoleNames.InternalAffairs], []);

        // The warning row cannot be written: the account made is deleted again, and the refusal says nothing was made.
        f.Audit.Fail = true;
        await Assert.ThrowsAsync<AuditUnavailableException>(() => handler.Handle(command, default));
        Assert.Equal(["Create", "Delete"], f.Users.Calls);
        Assert.Empty(f.Roles.RoleWrites);

        // A role the caller cannot give is refused before the account is made.
        f.Users.Calls.Clear();
        f.Permissions.Set(North, RoleNames.Admin, RolePermissions.For(RoleNames.Admin).Where(p => p != Permissions.CaseSupervise).ToArray());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => handler.Handle(
            command with { Roles = [RoleNames.InvestigationsSupervisor] }, default));
        Assert.Empty(f.Users.Calls);

        // When the account cannot be removed either, the answer says so rather than that nothing was made.
        f.Users.Calls.Clear();
        f.Permissions.Set(North, RoleNames.Admin, RolePermissions.For(RoleNames.Admin).ToArray());
        f.Users.DeleteRefusals = [new UserAccountRefusal("ConcurrencyFailure", "Changed meanwhile.")];
        var left = await Assert.ThrowsAsync<InvalidOperationException>(() => handler.Handle(command, default));
        Assert.Equal(CreateUserAccountHandler.AccountLeftWithoutRoles, left.Message);
        Assert.IsType<AuditUnavailableException>(left.InnerException);
        Assert.Equal(["Create", "Delete"], f.Users.Calls);
        f.Users.DeleteRefusals = [];
        f.Users.Calls.Clear();

        f.Audit.Fail = false;
        var made = await handler.Handle(command, default);
        Assert.Equal(created, made.Id);
        Assert.Equal(["Create"], f.Users.Calls);
        var write = Assert.Single(f.Roles.RoleWrites);
        Assert.Equal(created, write.UserId);
        Assert.Equal([RoleNames.InternalAffairs], write.Added);
        Assert.Single(f.Audit.Entries);
    }
}
