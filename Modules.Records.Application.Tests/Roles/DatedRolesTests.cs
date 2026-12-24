using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Tests.Users;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Roles;

/// <summary>
/// Roadmap 1.3R PR 5b (R13): the rules on giving and taking roles over days. What somebody holds on one day, on every day of a
/// span or from a day on (<see cref="UserRoleAccount"/>); what they may give for those days (D37); and that two sides of a
/// separation rule are kept apart on each day, a role assigned from later included.
/// </summary>
public sealed class DatedRolesTests
{
    private const string Desk = "custom-abc123def456";
    private static readonly Guid North = Guid.Parse("40000000-0000-0000-0000-000000000001");
    private static readonly Guid South = Guid.Parse("40000000-0000-0000-0000-000000000002");
    private static readonly Guid Caller = Guid.Parse("50000000-0000-0000-0000-000000000001");
    private static readonly Guid Target = Guid.Parse("50000000-0000-0000-0000-000000000002");
    private static readonly DateOnly Today = new(2026, 12, 14);

    private static UserRoleAccount Account(string[] standing, params AssignedRole[] assignments) =>
        new(Caller, UserAdministrationFakes.Jurisdiction, North, true, standing, [North, South]) { Assignments = assignments };

    private static AssignedRole For(string role, int from, int? to = null, Guid? agency = null) =>
        new(agency ?? North, role, Today.AddDays(from), to is { } last ? Today.AddDays(last) : null);

    // ---- What somebody holds, by day ----

    [Fact]
    public void A_role_is_held_on_its_days_in_its_agency_beside_the_standing_ones()
    {
        var account = Account([RoleNames.Officer], For(Desk, 1, 3), For(RoleNames.Supervisor, 0, agency: South));

        Assert.Equal([RoleNames.Officer], account.RolesIn(North, Today));
        Assert.Equal([RoleNames.Officer, Desk], account.RolesIn(North, Today.AddDays(1)));
        Assert.Equal([RoleNames.Officer, Desk], account.RolesIn(North, Today.AddDays(3)));
        Assert.Equal([RoleNames.Officer], account.RolesIn(North, Today.AddDays(4)));
        Assert.Equal([RoleNames.Officer, RoleNames.Supervisor], account.RolesIn(South, Today.AddDays(400)));
        // Another agency, though somebody wrote an assignment there; and none at all, where only standing roles count.
        Assert.Empty((account with { Agencies = [South] }).RolesIn(North, Today.AddDays(2)));
        Assert.Equal([RoleNames.Officer], account.RolesIn(Guid.Empty, Today.AddDays(2)));

        // From a day on: what is still to come counts, what is over does not.
        Assert.Equal([RoleNames.Officer, Desk], account.RolesFrom(North, Today));
        Assert.Equal([RoleNames.Officer], account.RolesFrom(North, Today.AddDays(4)));
        Assert.False(account.IsInStandingRole(South, RoleNames.Supervisor));
    }

    [Fact]
    public void A_role_held_throughout_is_held_on_every_day_and_two_periods_side_by_side_make_one()
    {
        var account = Account([], For(Desk, 0, 4), For(Desk, 5, 9), For(RoleNames.Officer, 0, 4), For(RoleNames.Officer, 6));

        Assert.Equal([Desk], account.RolesThroughout(North, Today, Today.AddDays(9)));
        Assert.Equal([Desk, RoleNames.Officer], account.RolesThroughout(North, Today, Today.AddDays(4)).Order(StringComparer.OrdinalIgnoreCase));
        Assert.Empty(account.RolesThroughout(North, Today, null));
        Assert.Equal([RoleNames.Officer], account.RolesThroughout(North, Today.AddDays(6), null));
        // The days on which it changes, the first one always among them.
        Assert.Equal([0, 5, 6, 10], account.ChangesIn(North, Today, null).Select(d => d.DayNumber - Today.DayNumber));
        Assert.Equal([5, 6], account.ChangesIn(North, Today.AddDays(5), Today.AddDays(9)).Select(d => d.DayNumber - Today.DayNumber));
    }

    // ---- What they may give ----

    [Fact]
    public void What_somebody_can_give_is_what_they_hold_on_every_day_at_the_narrowest_reach_of_any()
    {
        var roles = new Reaches();
        // Incidents agency-wide by one role until the fifth day, and at unit scope by the other for good.
        var account = Account([Reaches.Narrow], For(Reaches.Wide, 0, 5));

        PermissionScope? Held(int from, int? to) =>
            UserRoleAssignmentRule.HeldThroughout(roles, account, North, new RoleDays(Today.AddDays(from), to is { } last ? Today.AddDays(last) : null))
                .TryGetValue(Permissions.IncidentRead, out var scope) ? scope : null;

        Assert.Equal(PermissionScope.Agency, Held(0, 5));
        Assert.Equal(PermissionScope.Unit, Held(0, 6));
        Assert.Equal(PermissionScope.Unit, Held(0, null));
        Assert.Empty(UserRoleAssignmentRule.HeldThroughout(roles, null, North, new RoleDays(Today, null)));

        string? Refusal(int from, int? to) => UserRoleAssignmentRule.Refusal(roles, new AgencyDays(), account, new HashSet<Guid> { North }, [(Reaches.Wide, North)],
            _ => new RoleDays(Today.AddDays(from), to is { } last ? Today.AddDays(last) : null), inOneAgency: true);
        Assert.Null(Refusal(0, 5));
        foreach (var refused in new[] { Refusal(0, 6), Refusal(0, null), Refusal(6, 7) })
        {
            Assert.Contains("The Wide role grants permissions you don't hold: ", refused);
            Assert.EndsWith("A role you hold until a date can't be given for longer than you hold it.", refused);
        }
        // Somebody whose own roles have no last day is told nothing about one.
        // Nor somebody whose dated role is over, or grants none of what is missing.
        foreach (var own in new[] { Account([Reaches.Narrow]), Account([Reaches.Narrow], For(Reaches.Wide, -9, -1)), Account([Reaches.Narrow], For(Reaches.Narrow, 0, 5)) })
            Assert.DoesNotContain("until a date", UserRoleAssignmentRule.Refusal(roles, new AgencyDays(), own, new HashSet<Guid> { North },
                [(Reaches.Wide, North)], _ => new RoleDays(Today, null), inOneAgency: true));
    }

    [Fact]
    public void An_administrators_account_is_not_taken_over_by_somebody_who_holds_as_much_only_until_a_date()
    {
        var f = new UserAdministrationFakes(Caller);
        f.Days.Today = Today;
        foreach (var role in new[] { RoleNames.Officer, RoleNames.Admin, Desk })
            f.Permissions.Set(North, role, role switch
            {
                RoleNames.Admin => [Permissions.IncidentRead, Permissions.IncidentApprove, Permissions.AdminUsers, Permissions.AdminRoles],
                // Whoever changes a role can make themselves an administrator.
                Desk => [Permissions.AdminRoles],
                _ => [Permissions.IncidentRead, Permissions.IncidentApprove],
            });
        UserRoleAccount Target(string[] standing, params AssignedRole[] assignments) =>
            f.Account(DatedRolesTests.Target, standing, [North]) with { Assignments = assignments };
        bool TakenOver(UserRoleAccount caller, UserRoleAccount target) =>
            !UserRoleAssignmentRule.RefusesAccountTakeover(f.Permissions, f.Days, caller, new HashSet<Guid> { North }, target);
        bool ActedOn(UserRoleAccount caller, UserRoleAccount target) =>
            !UserRoleAssignmentRule.HoldsMoreThanCaller(f.Permissions, f.Days, caller, new HashSet<Guid> { North }, target);

        var acting = Account([], For(RoleNames.Admin, 0, 14));
        var standing = Account([RoleNames.Admin]);
        var forGood = Account([], For(RoleNames.Admin, -3));
        // Two weeks as an administrator are enough to help everybody else, and to take an administrator's access away.
        Assert.True(TakenOver(acting, Target([RoleNames.Officer])));
        Assert.True(ActedOn(acting, Target([RoleNames.Admin])));
        foreach (var administrator in new[] { Target([RoleNames.Admin]), Target([Desk]), Target([RoleNames.Officer], For(RoleNames.Admin, 30)) })
        {
            Assert.False(TakenOver(acting, administrator));
            Assert.True(TakenOver(standing, administrator));
            Assert.True(TakenOver(forGood, administrator));
        }
        // One whose own time is over is nobody's way to stay an administrator.
        Assert.True(TakenOver(acting, Target([RoleNames.Officer], For(RoleNames.Admin, -30, -1))));
    }

    // ---- Kept apart ----

    [Fact]
    public async Task Two_sides_of_an_enforced_rule_never_meet_in_one_person_on_any_day()
    {
        var f = Kept();
        var officer = f.Account(Target, [RoleNames.Officer], [North]);
        UserRoleAccount With(params AssignedRole[] assignments) => officer with { Assignments = assignments };

        // From next month: refused today, and the refusal says from when.
        var refused = await Assert.ThrowsAsync<SeparationOfDutiesRefusedException>(() =>
            f.Separation().ThrowIfUserChangeConflictsAsync(officer, With(For(RoleNames.Supervisor, 30, 40))));
        Assert.Contains($"(from {Today.AddDays(30):yyyy-MM-dd})", refused.Message);
        await Assert.ThrowsAsync<SeparationOfDutiesRefusedException>(() =>
            f.Separation().ThrowIfUserChangeConflictsAsync(officer, With(For(RoleNames.Supervisor, 0))));
        // Over, or in another agency: they never meet.
        await f.Separation().ThrowIfUserChangeConflictsAsync(officer, With(For(RoleNames.Supervisor, -9, -1)));
        await f.Separation().ThrowIfUserChangeConflictsAsync(officer, With(For(RoleNames.Supervisor, 0, agency: South)));

        // Two assignments one after the other never meet; on one shared day they do.
        var none = f.Account(Target, [], [North]);
        await f.Separation().ThrowIfUserChangeConflictsAsync(none,
            none with { Assignments = [For(RoleNames.Officer, 0, 4), For(RoleNames.Supervisor, 5)] });
        await Assert.ThrowsAsync<SeparationOfDutiesRefusedException>(() => f.Separation().ThrowIfUserChangeConflictsAsync(none,
            none with { Assignments = [For(RoleNames.Officer, 0, 5), For(RoleNames.Supervisor, 5)] }));
    }

    [Fact]
    public async Task A_role_changed_is_checked_for_whoever_has_it_by_an_assignment_too()
    {
        // The role of the agency's own gains one side; its holder from next week has the other by a standing role.
        var f = Kept();
        f.Permissions.Set(North, Desk, Permissions.IncidentRead);
        f.Roles.Accounts[Target] = f.Account(Target, [RoleNames.Officer], [North]) with { Assignments = [For(Desk, 7, 8)] };
        var change = new Dictionary<string, RolePermissionChange>
        {
            [Desk] = new(new HashSet<string> { Permissions.IncidentRead }, new HashSet<string> { Permissions.IncidentRead, Permissions.IncidentApprove }),
        };

        var refused = await Assert.ThrowsAsync<SeparationOfDutiesRefusedException>(() =>
            f.Separation().ThrowIfRoleChangesConflictAsync(North, change));
        Assert.Contains("1 user who holds", refused.Message);

        f.Roles.Accounts[Target] = f.Roles.Accounts[Target] with { Assignments = [For(Desk, -8, -1)] };
        await f.Separation().ThrowIfRoleChangesConflictAsync(North, change);
    }

    /// <summary>North keeps writing an incident report and approving one apart, which Officer and Supervisor do.</summary>
    private static UserAdministrationFakes Kept()
    {
        var f = new UserAdministrationFakes(Caller);
        f.Days.Today = Today;
        f.Permissions.Set(North, RoleNames.Officer, Permissions.IncidentRead, Permissions.IncidentWrite);
        f.Permissions.Set(North, RoleNames.Supervisor, Permissions.IncidentRead, Permissions.IncidentApprove);
        f.Pairs[North] = [(Permissions.IncidentWrite, Permissions.IncidentApprove, SeparationModes.Enforce)];
        return f;
    }

    /// <summary>Two roles that read incidents, one across the agency and one in the holder's unit.</summary>
    private sealed class Reaches : IAgencyRolePermissions
    {
        public const string Wide = "Wide";
        public const string Narrow = "Narrow";

        public IReadOnlyList<string> ActiveRoles(Guid agencyId) => [Wide, Narrow];

        public IReadOnlySet<string> For(Guid agencyId, string role) => new HashSet<string> { Permissions.IncidentRead };

        public IReadOnlyDictionary<string, PermissionScope> GrantsFor(Guid agencyId, string role) =>
            new Dictionary<string, PermissionScope> { [Permissions.IncidentRead] = role == Wide ? PermissionScope.Agency : PermissionScope.Unit };

        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) =>
            permission == Permissions.IncidentRead && (isInRole(Wide) || isInRole(Narrow));

        public void Invalidate(Guid agencyId) { }
    }
}
