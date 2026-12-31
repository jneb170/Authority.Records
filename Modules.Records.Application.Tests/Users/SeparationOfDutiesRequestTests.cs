using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Roles.Commands.SetUserRoles;
using Modules.Records.Application.Users;
using Modules.Records.Application.Users.Commands.CreateUserAccount;
using Modules.Records.Application.Users.Commands.UpdateUserAccount;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Users;

/// <summary>
/// Roadmap 1.3 PR 7c (D27) on the user saves, and the owner's rulings of 13 December, about 16:09 (#706): under
/// <c>user-admin-restricted</c>'s Enforce a grant of restricted access the administrator does not hold is refused (Warn records
/// it first, Off neither), and no save leaves a user holding both sides of a rule an agency of theirs enforces; a reactivation
/// that gives back restricted access is recorded as a role given is (Q3); and a demo account's agencies and home agency are not
/// changed while the demo runs (Q4). Each refusal is thrown before anything is written. The same cases against the real host:
/// <c>SeparationApiTests</c>.
/// </summary>
public sealed class SeparationOfDutiesRequestTests
{
    private static readonly Guid North = Guid.Parse("40000000-0000-0000-0000-000000000001");
    private static readonly Guid South = Guid.Parse("40000000-0000-0000-0000-000000000002");
    private static readonly Guid Caller = Guid.Parse("50000000-0000-0000-0000-000000000001");
    private static readonly Guid Target = Guid.Parse("50000000-0000-0000-0000-000000000002");

    /// <summary>The caller is Admin of North (and South, when asked), the target a user of North; the roles hold their defaults.</summary>
    private static UserAdministrationFakes Fakes(
        string[] targetRoles, string mode = SeparationModes.Warn, bool targetActive = true, Guid[]? callerAgencies = null)
    {
        var f = new UserAdministrationFakes(Caller);
        f.AgencyNames.Names[North] = "North Agency";
        f.AgencyNames.Names[South] = "South Agency";
        f.RestrictedModes[North] = mode;
        f.RestrictedModes[South] = mode;
        f.Account(Caller, [RoleNames.Admin], callerAgencies ?? [North], home: North);
        f.Account(Target, targetRoles, [North], targetActive);
        f.Users.Manageable = new ManagedUserDto(Target, "target@agency.example", "Tara", "Get", "Tara Get", targetActive, North,
            targetRoles, [], false, true);
        return f;
    }

    private static SetUserRolesHandler SetRoles(UserAdministrationFakes f) =>
        new(f.Users, f.Roles, f.Assignment(), f.Administrators());

    private static UpdateUserAccountHandler Update(UserAdministrationFakes f) =>
        new(f.Users, f.Roles, f.Assignment(), f.Days, f.Administrators());

    private static UpdateUserAccountCommand Save(string[] roles, bool isActive = true, Guid? home = null, Guid[]? agencies = null) =>
        new(Target, "Tara", "Get", "target@agency.example", isActive, home ?? North, roles, agencies ?? []);

    private static IReadOnlyList<AuditAccessEntry> Warnings(UserAdministrationFakes f) =>
        f.Audit.Entries.Where(e => e.ActionType == UserRoleAssignmentRule.RestrictedAccessGivenAction).ToList();

    // ---- A role given with restricted access the administrator does not hold ----

    [Fact]
    public async Task Under_Warn_a_role_with_restricted_access_is_given_and_recorded_first()
    {
        Assert.Contains(Permissions.RestrictedJuvenile, RolePermissions.For(RoleNames.Records));
        var f = Fakes([RoleNames.Officer]);

        await SetRoles(f).Handle(new SetUserRolesCommand(Target, [RoleNames.Officer, RoleNames.Records]), default);

        var warning = Assert.Single(Warnings(f));
        Assert.Equal(("UserRoleAssigned", North, "Warning"), (warning.EventType, warning.AgencyId, warning.Severity));
        Assert.Single(f.Roles.RoleWrites);
    }

    [Fact]
    public async Task Under_Enforce_it_is_refused_and_nothing_is_written()
    {
        var f = Fakes([RoleNames.Officer], SeparationModes.Enforce);

        var refused = await Assert.ThrowsAsync<SeparationOfDutiesRefusedException>(() =>
            SetRoles(f).Handle(new SetUserRolesCommand(Target, [RoleNames.Officer, RoleNames.Records]), default));

        Assert.Equal(SeparationRules.UserAdminRestricted, refused.Rule);
        Assert.Contains("you can't give restricted access you don't hold yourself: the Records role grants", refused.Message);
        Assert.Contains(Permissions.RestrictedJuvenile, refused.Message);
        Assert.Empty(f.Roles.RoleWrites);
        Assert.Empty(f.Audit.Entries);
    }

    [Fact]
    public async Task Under_Off_it_is_given_with_no_warning_row()
    {
        var f = Fakes([RoleNames.Officer], SeparationModes.Off);

        await SetRoles(f).Handle(new SetUserRolesCommand(Target, [RoleNames.Officer, RoleNames.Records]), default);

        Assert.Empty(Warnings(f));
        Assert.Single(f.Roles.RoleWrites);
    }

    [Fact]
    public async Task Under_Enforce_a_new_account_is_not_opened_with_restricted_access_the_administrator_does_not_hold()
    {
        var f = Fakes([RoleNames.Officer], SeparationModes.Enforce);

        await Assert.ThrowsAsync<SeparationOfDutiesRefusedException>(() =>
            new CreateUserAccountHandler(f.Opening(), f.Assignment(), f.Administrators(), f.Tenant).Handle(
                new CreateUserAccountCommand("New", "Clerk", "new.clerk@agency.example", North, [RoleNames.Records], []), default));

        Assert.Null(f.Users.Created);
        Assert.Empty(f.Audit.Entries);
    }

    [Fact]
    public async Task A_new_accounts_roles_wait_for_the_gate_the_role_and_user_saves_share()
    {
        // Roadmap 1.3 PR 7c: the create request's separation check sees every role change made before it.
        var f = Fakes([RoleNames.Officer]);
        f.Users.OnCreate = id => f.Account(id, [], [North]);
        Task<CreatedUserAccount> waiting;
        using (await LastAdministratorRule.SerializeAsync(default))
        {
            waiting = new CreateUserAccountHandler(f.Opening(), f.Assignment(), f.Administrators(), f.Tenant).Handle(
                new CreateUserAccountCommand("New", "Officer", "new.officer@agency.example", North, [RoleNames.Officer], []), default);
            Assert.False(waiting.IsCompleted);
            Assert.Null(f.Users.Created);
        }

        await waiting.WaitAsync(TimeSpan.FromMinutes(1));
        Assert.NotNull(f.Users.Created);
    }

    [Fact]
    public async Task Enforce_in_one_of_the_users_agencies_refuses_the_role_everywhere_and_records_nothing()
    {
        // The caller holds admin.users in both; South enforces, North warns. A role is global, so giving Records is refused in
        // both, and North's warning row is not written for a grant that is not made.
        var f = Fakes([RoleNames.Officer], callerAgencies: [North, South]);
        f.Account(Target, [RoleNames.Officer], [North, South]);
        f.RestrictedModes[South] = SeparationModes.Enforce;

        await Assert.ThrowsAsync<SeparationOfDutiesRefusedException>(() =>
            SetRoles(f).Handle(new SetUserRolesCommand(Target, [RoleNames.Officer, RoleNames.Records]), default));
        Assert.Empty(f.Audit.Entries);
        Assert.Empty(f.Roles.RoleWrites);
    }

    // ---- A conflict added ----

    [Fact]
    public async Task Under_Enforce_no_user_is_given_both_sides_even_by_a_caller_who_holds_the_restricted_access()
    {
        // The caller holds Admin and Records (in conflict already, from before the agency enforced), so the grant itself is
        // theirs to make; giving Admin to a records clerk would put the clerk in conflict.
        var f = Fakes([RoleNames.Records], SeparationModes.Enforce);
        f.Account(Caller, [RoleNames.Admin, RoleNames.Records], [North]);

        var refused = await Assert.ThrowsAsync<SeparationOfDutiesRefusedException>(() =>
            SetRoles(f).Handle(new SetUserRolesCommand(Target, [RoleNames.Records, RoleNames.Admin]), default));

        Assert.Equal(SeparationRules.UserAdminRestricted, refused.Rule);
        Assert.Contains("so they can't hold admin.roles, admin.users together with", refused.Message);
        Assert.Empty(f.Roles.RoleWrites);

        // Under Warn the same change is made: the conflict is listed, not refused.
        f.RestrictedModes[North] = SeparationModes.Warn;
        await SetRoles(f).Handle(new SetUserRolesCommand(Target, [RoleNames.Records, RoleNames.Admin]), default);
        Assert.Single(f.Roles.RoleWrites);
    }

    [Fact]
    public async Task An_agency_pair_under_Enforce_refuses_a_role_that_would_give_both_and_taking_a_role_away_never_does()
    {
        var f = Fakes([RoleNames.Officer, RoleNames.Supervisor], SeparationModes.Off);
        f.Pairs[North] = [(Permissions.IncidentApprove, Permissions.IncidentWrite, SeparationModes.Enforce)];

        // The target holds both through Supervisor already (from before the pair): taking a role away is allowed.
        await SetRoles(f).Handle(new SetUserRolesCommand(Target, [RoleNames.Officer]), default);

        var refused = await Assert.ThrowsAsync<SeparationOfDutiesRefusedException>(() =>
            SetRoles(f).Handle(new SetUserRolesCommand(Target, [RoleNames.Officer, RoleNames.Supervisor]), default));
        Assert.Equal("pair-0", refused.Rule);
        Assert.Single(f.Roles.RoleWrites);
    }

    [Fact]
    public async Task An_agency_added_to_a_user_is_held_to_the_rules_of_that_agency_before_anything_is_saved()
    {
        var f = Fakes([RoleNames.Records], callerAgencies: [North, South]);
        f.RestrictedModes[South] = SeparationModes.Enforce;

        await Assert.ThrowsAsync<SeparationOfDutiesRefusedException>(() =>
            Update(f).Handle(Save([RoleNames.Records], agencies: [South]), default));

        Assert.DoesNotContain("Update", f.Users.Calls);
    }

    // ---- A reactivation (Q3) ----

    [Fact]
    public async Task A_reactivation_that_gives_back_restricted_access_is_recorded_first_under_Warn()
    {
        var f = Fakes([RoleNames.Records], targetActive: false);

        await Update(f).Handle(Save([RoleNames.Records]), default);

        var warning = Assert.Single(Warnings(f));
        Assert.Equal(("UserReactivated", "UserManagement.Reactivate", North), (warning.EventType, warning.RequestName, warning.AgencyId));
        Assert.Contains("Account reactivated for a user whose role Records holds restricted access", warning.Message);
        Assert.Contains("Update", f.Users.Calls);
    }

    [Fact]
    public async Task A_reactivation_whose_row_cannot_be_written_is_refused_before_the_save()
    {
        var f = Fakes([RoleNames.Records], targetActive: false);
        f.Audit.Fail = true;

        var refused = await Assert.ThrowsAsync<AuditUnavailableException>(() => Update(f).Handle(Save([RoleNames.Records]), default));

        Assert.Equal(RestrictedAccessGivenAudit.ReactivationNotRecorded, refused.Message);
        Assert.DoesNotContain("Update", f.Users.Calls);
    }

    [Fact]
    public async Task A_reactivation_is_refused_under_Enforce_and_unrecorded_under_Off()
    {
        var enforced = Fakes([RoleNames.Records], SeparationModes.Enforce, targetActive: false);
        var refused = await Assert.ThrowsAsync<SeparationOfDutiesRefusedException>(() =>
            Update(enforced).Handle(Save([RoleNames.Records]), default));
        Assert.Contains("you can't reactivate a user whose role Records grants restricted access", refused.Message);
        Assert.DoesNotContain("Update", enforced.Users.Calls);
        Assert.Empty(enforced.Audit.Entries);

        var off = Fakes([RoleNames.Records], SeparationModes.Off, targetActive: false);
        await Update(off).Handle(Save([RoleNames.Records]), default);
        Assert.Empty(Warnings(off));
        Assert.Contains("Update", off.Users.Calls);
    }

    [Fact]
    public async Task A_reactivation_of_a_user_without_restricted_access_or_a_save_of_an_active_one_writes_no_row()
    {
        // The analyst's: an officer's has carried restricted access since officers may ask the state and national files (1G.1, D6).
        var analyst = Fakes([RoleNames.Analyst], SeparationModes.Enforce, targetActive: false);
        await Update(analyst).Handle(Save([RoleNames.Analyst]), default);
        Assert.Empty(analyst.Audit.Entries);

        var active = Fakes([RoleNames.Records], SeparationModes.Enforce);
        await Update(active).Handle(Save([RoleNames.Records]), default);
        Assert.Empty(active.Audit.Entries);
        Assert.Contains("Update", active.Users.Calls);
    }

    // ---- A demo account's agencies (Q4) ----

    [Fact]
    public async Task A_demo_accounts_agencies_and_home_agency_are_not_changed_while_the_demo_runs()
    {
        var f = Fakes([RoleNames.Officer], callerAgencies: [North, South]);
        f.Users.Demo = true;

        var added = await Assert.ThrowsAsync<DemoAccountRefusedException>(() =>
            Update(f).Handle(Save([RoleNames.Officer], agencies: [South]), default));
        Assert.Equal(UserAccountRefusals.DemoAccountAgenciesNotChanged, added.Message);

        var moved = await Assert.ThrowsAsync<DemoAccountRefusedException>(() =>
            Update(f).Handle(Save([RoleNames.Officer], home: South), default));
        Assert.Equal(UserAccountRefusals.DemoAccountAgenciesNotChanged, moved.Message);
        Assert.DoesNotContain("Update", f.Users.Calls);

        // The rest of a demo account's save, its agencies as they are, is allowed.
        await Update(f).Handle(Save([RoleNames.Officer]), default);
        Assert.Contains("Update", f.Users.Calls);
    }

    [Fact]
    public async Task An_agency_taken_away_from_a_demo_account_is_refused_too_and_an_agency_outside_the_callers_reach_counts()
    {
        var f = Fakes([RoleNames.Officer], callerAgencies: [North, South]);
        f.Users.Manageable = f.Users.Manageable! with { AgencyIds = [South] };
        f.Account(Target, [RoleNames.Officer], [North, South], home: North);
        f.Users.Demo = true;

        await Assert.ThrowsAsync<DemoAccountRefusedException>(() => Update(f).Handle(Save([RoleNames.Officer]), default));

        var outside = Fakes([RoleNames.Officer]);
        outside.Users.Demo = true;
        await Assert.ThrowsAsync<DemoAccountRefusedException>(() =>
            Update(outside).Handle(Save([RoleNames.Officer], agencies: [South]), default));
        Assert.DoesNotContain("Update", f.Users.Calls.Concat(outside.Users.Calls));
    }
}
