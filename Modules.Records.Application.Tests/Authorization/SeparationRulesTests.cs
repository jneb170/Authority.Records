using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Roles.Queries.GetSeparationRules;
using Modules.Records.Application.Tests.Users;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Roadmap 1.3 PR 7c (D27): the separation-of-duties catalogue, the modes each rule has in an agency, and the checks of the
/// rules that keep permissions apart (<see cref="ISeparationOfDuties"/>) on role changes, with the real rules over fakes of
/// the store and the roles. The user saves are <see cref="Users.SeparationOfDutiesRequestTests"/>; the routes and the role
/// commands against the real host, <c>SeparationApiTests</c>.
/// </summary>
public sealed class SeparationRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 14);
    private static readonly Guid North = Guid.Parse("40000000-0000-0000-0000-000000000001");
    private static readonly Guid Caller = Guid.Parse("50000000-0000-0000-0000-000000000001");
    private static readonly Guid Holder = Guid.Parse("50000000-0000-0000-0000-000000000002");

    private static IReadOnlySet<string> Set(params string[] permissions) => permissions.ToHashSet(StringComparer.Ordinal);

    // ---- The catalogue ----

    [Fact]
    public void The_catalogue_lists_the_specs_rules_in_order_with_their_kinds_settings_and_defaults()
    {
        Assert.Equal(
            [
                (SeparationRules.NoSelfAssignment, SeparationRuleKind.Fixed, (string?)null, SeparationRules.Always),
                (SeparationRules.AuthorApprover, SeparationRuleKind.OnOff, ConfigurationKeys.ReportApprovalMode, SeparationRules.On),
                (SeparationRules.ClosureRequesterApprover, SeparationRuleKind.OnOff, ConfigurationKeys.CaseClosureApproval, SeparationRules.On),
                (SeparationRules.UserAdminRestricted, SeparationRuleKind.Mode, ConfigurationKeys.UserAdminRestrictedMode, SeparationModes.Warn),
            ],
            SeparationRules.Named.Select(r => (r.Id, r.Kind, r.SettingKey, r.DefaultMode)).ToList());
        Assert.All(SeparationRules.Named, r => Assert.Contains(r.DefaultMode, r.Modes));
        Assert.Equal(SeparationModes.All, SeparationRules.Find(SeparationRules.UserAdminRestricted)!.Modes);
    }

    [Fact]
    public void User_admin_restricted_keeps_user_and_role_administration_apart_from_every_restricted_access_permission()
    {
        var rule = SeparationRules.UserAdminRestrictedIn(SeparationModes.Enforce);
        Assert.Equal(Set(Permissions.AdminUsers, Permissions.AdminRoles), rule.SideA);
        Assert.Equal(RolePermissions.RestrictedAccess, rule.SideB);
        Assert.True(rule.IsEnforced);
    }

    [Theory]
    [InlineData(null, null, null, "On", "On", "Warn")]
    [InlineData("SelfApproval", "SelfApproval", "Enforce", "Off", "Off", "Enforce")]
    [InlineData("Supervisor", "Supervisor", " Off ", "On", "On", "Off")]
    [InlineData("Anyone", "Anyone", "Strict", "On", "On", "Warn")]
    public void Each_rule_has_the_mode_its_setting_gives_it(
        string? reportApproval, string? caseClosure, string? userAdmin, string author, string closure, string restricted)
    {
        var settings = AgencySettings.From(new[]
            {
                (ConfigurationKeys.ReportApprovalMode, reportApproval),
                (ConfigurationKeys.CaseClosureApproval, caseClosure),
                (ConfigurationKeys.UserAdminRestrictedMode, userAdmin),
            }
            .Where(x => x.Item2 is not null)
            .Select(x => new StoredSetting(x.Item1, x.Item2!, null)));

        Assert.Equal(SeparationRules.Always, SeparationRules.ModeOf(SeparationRules.Find(SeparationRules.NoSelfAssignment)!, settings));
        Assert.Equal(author, SeparationRules.ModeOf(SeparationRules.Find(SeparationRules.AuthorApprover)!, settings));
        Assert.Equal(closure, SeparationRules.ModeOf(SeparationRules.Find(SeparationRules.ClosureRequesterApprover)!, settings));
        Assert.Equal(restricted, SeparationRules.ModeOf(SeparationRules.Find(SeparationRules.UserAdminRestricted)!, settings));
    }

    [Fact]
    public void A_mode_set_through_a_rule_is_the_setting_value_that_reads_back_as_that_mode()
    {
        foreach (var rule in SeparationRules.Named.Where(r => r.Kind != SeparationRuleKind.Fixed))
            foreach (var mode in rule.Modes)
            {
                var settings = AgencySettings.From([new StoredSetting(rule.SettingKey!, SeparationRules.SettingValueFor(rule, mode), null)]);
                Assert.Equal(mode, SeparationRules.ModeOf(rule, settings));
                Assert.Null(SettingsCatalog.Get(rule.SettingKey!).Validate(SeparationRules.SettingValueFor(rule, mode)));
            }
    }

    // ---- What a conflict is ----

    [Fact]
    public void A_holder_of_a_permission_of_each_side_is_in_conflict_and_a_save_adds_to_it_only_by_giving_one_of_them()
    {
        var rule = SeparationRules.UserAdminRestrictedIn(SeparationModes.Enforce);

        Assert.Null(rule.ConflictIn(Set(Permissions.AdminUsers, Permissions.IncidentRead)));
        var conflict = rule.ConflictIn(Set(Permissions.AdminUsers, Permissions.AdminRoles, Permissions.RestrictedJuvenile))!.Value;
        Assert.Equal([Permissions.AdminRoles, Permissions.AdminUsers], conflict.A);
        Assert.Equal([Permissions.RestrictedJuvenile], conflict.B);

        // Giving either side to the other adds to a conflict; giving a second permission of a side already held does too.
        Assert.True(rule.AddsTo(Set(Permissions.AdminUsers), Set(Permissions.AdminUsers, Permissions.RestrictedJuvenile)));
        Assert.True(rule.AddsTo(Set(Permissions.AdminUsers, Permissions.RestrictedJuvenile),
            Set(Permissions.AdminUsers, Permissions.RestrictedJuvenile, Permissions.RestrictedSensitive)));
        // A conflict already there is left as it is by a save that gives something else, or takes a side away.
        Assert.False(rule.AddsTo(Set(Permissions.AdminUsers, Permissions.RestrictedJuvenile),
            Set(Permissions.AdminUsers, Permissions.RestrictedJuvenile, Permissions.IncidentRead)));
        Assert.False(rule.AddsTo(Set(Permissions.AdminUsers, Permissions.RestrictedJuvenile, Permissions.RestrictedSensitive),
            Set(Permissions.AdminUsers, Permissions.RestrictedJuvenile)));
    }

    [Fact]
    public void No_default_role_is_in_conflict_under_user_admin_restricted()
    {
        var rule = SeparationRules.UserAdminRestrictedIn(SeparationModes.Enforce);
        Assert.All(RoleNames.Agency, role => Assert.Null(rule.ConflictIn(RolePermissions.For(role))));
    }

    // ---- Role changes ----

    private static UserAdministrationFakes Fakes(string mode = SeparationModes.Enforce)
    {
        var f = new UserAdministrationFakes(Caller);
        f.RestrictedModes[North] = mode;
        return f;
    }

    private static Dictionary<string, RolePermissionChange> Change(string role, params string[] added) =>
        new() { [role] = new(RolePermissions.For(role), RolePermissions.For(role).Concat(added).ToHashSet(StringComparer.Ordinal)) };

    [Fact]
    public async Task Under_Enforce_a_role_is_not_given_both_sides_and_under_Warn_or_Off_it_is()
    {
        var refused = await Assert.ThrowsAsync<SeparationOfDutiesRefusedException>(() =>
            Fakes().Separation().ThrowIfRoleChangesConflictAsync(North, Change(RoleNames.Admin, Permissions.RestrictedJuvenile)));
        Assert.Equal(SeparationRules.UserAdminRestricted, refused.Rule);
        Assert.Contains("the Agency administrator role can't hold admin.roles, admin.users together with restricted.juvenile", refused.Message);

        await Fakes(SeparationModes.Warn).Separation().ThrowIfRoleChangesConflictAsync(North, Change(RoleNames.Admin, Permissions.RestrictedJuvenile));
        await Fakes(SeparationModes.Off).Separation().ThrowIfRoleChangesConflictAsync(North, Change(RoleNames.Admin, Permissions.RestrictedJuvenile));
    }

    [Fact]
    public async Task Under_Enforce_a_role_change_that_puts_an_active_holder_in_conflict_through_their_other_roles_is_refused()
    {
        // The holder is Admin and Supervisor: adding restricted.juvenile to Supervisor (no admin permission of its own) would
        // put them in conflict. An inactive holder is not counted: a reactivation is held to the rule.
        var f = Fakes();
        f.Account(Holder, [RoleNames.Admin, RoleNames.Supervisor], [North]);
        var supervisorWithout = RolePermissions.For(RoleNames.Supervisor).Where(p => !RolePermissions.RestrictedAccess.Contains(p)).ToArray();
        var change = new Dictionary<string, RolePermissionChange>
        {
            [RoleNames.Supervisor] = new(Set(supervisorWithout), Set([.. supervisorWithout, Permissions.RestrictedJuvenile])),
        };

        var refused = await Assert.ThrowsAsync<SeparationOfDutiesRefusedException>(() =>
            f.Separation().ThrowIfRoleChangesConflictAsync(North, change));
        Assert.Contains("1 user who holds the Patrol supervisor role would then hold, with their other roles,", refused.Message);
        Assert.Contains("together with restricted.juvenile", refused.Message);

        f.Account(Holder, [RoleNames.Admin, RoleNames.Supervisor], [North], active: false);
        await f.Separation().ThrowIfRoleChangesConflictAsync(North, change);
    }

    [Fact]
    public async Task An_agency_pair_is_checked_as_user_admin_restricted_is_and_only_when_enforced()
    {
        var f = Fakes(SeparationModes.Off);
        f.Pairs[North] = [(Permissions.IncidentApprove, Permissions.IncidentWrite, SeparationModes.Enforce)];
        var officer = RolePermissions.For(RoleNames.Officer);
        Assert.Contains(Permissions.IncidentWrite, officer);
        Assert.DoesNotContain(Permissions.IncidentApprove, officer);

        var refused = await Assert.ThrowsAsync<SeparationOfDutiesRefusedException>(() =>
            f.Separation().ThrowIfRoleChangesConflictAsync(North, Change(RoleNames.Officer, Permissions.IncidentApprove)));
        Assert.Equal("pair-0", refused.Rule);

        f.Pairs[North] = [(Permissions.IncidentApprove, Permissions.IncidentWrite, SeparationModes.Warn)];
        await f.Separation().ThrowIfRoleChangesConflictAsync(North, Change(RoleNames.Officer, Permissions.IncidentApprove));
    }

    [Fact]
    public async Task Several_role_changes_are_checked_together_for_a_holder_of_both_roles()
    {
        // The configuration import changes roles together: the Dispatcher's role given admin.users and the Officer's given
        // restricted.juvenile put a holder of both in conflict, though neither change does alone.
        var f = Fakes();
        f.Account(Holder, [RoleNames.Dispatcher, RoleNames.Officer], [North]);
        // Neither holds restricted access here: this agency lets nobody ask the state and national files (1G.1, D6), which both defaults may.
        foreach (var role in new[] { RoleNames.Dispatcher, RoleNames.Officer })
            f.Permissions.Set(North, role, Held(role).ToArray());
        Assert.Empty(Held(RoleNames.Officer).Where(RolePermissions.RestrictedAccess.Contains));
        Assert.Empty(Held(RoleNames.Dispatcher).Where(p => SeparationRules.UserAdministration.Contains(p) || RolePermissions.RestrictedAccess.Contains(p)));
        var dispatcher = new RolePermissionChange(Held(RoleNames.Dispatcher), Held(RoleNames.Dispatcher, Permissions.AdminUsers));
        var officer = new RolePermissionChange(Held(RoleNames.Officer), Held(RoleNames.Officer, Permissions.RestrictedJuvenile));

        await f.Separation().ThrowIfRoleChangesConflictAsync(North, new Dictionary<string, RolePermissionChange> { [RoleNames.Dispatcher] = dispatcher });
        await f.Separation().ThrowIfRoleChangesConflictAsync(North, new Dictionary<string, RolePermissionChange> { [RoleNames.Officer] = officer });
        var refused = await Assert.ThrowsAsync<SeparationOfDutiesRefusedException>(() => f.Separation().ThrowIfRoleChangesConflictAsync(North,
            new Dictionary<string, RolePermissionChange> { [RoleNames.Dispatcher] = dispatcher, [RoleNames.Officer] = officer }));
        Assert.Contains("1 user who holds one of the Patrol officer, Dispatcher roles would then hold", refused.Message);

        static HashSet<string> Held(string role, params string[] added) =>
            RolePermissions.For(role).Where(p => !p.StartsWith("lookup.", StringComparison.Ordinal)).Concat(added).ToHashSet(StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_role_the_agency_made_counts_as_a_default_one_does_for_whoever_holds_it()
    {
        // The rules walk every role held in the agency, not the product's own list (1.3R PR 5a).
        const string custom = "custom-abc123def456";
        var f = Fakes();
        f.Permissions.Set(North, custom, Permissions.RestrictedJuvenile);
        var before = f.Account(Holder, [RoleNames.Admin], [North]);
        var holder = f.Account(Holder, [RoleNames.Admin, custom], [North]);
        var separation = f.Separation();

        // Given to an administrator, it puts them in conflict.
        var given = await Assert.ThrowsAsync<SeparationOfDutiesRefusedException>(() => separation.ThrowIfUserChangeConflictsAsync(before, holder));
        Assert.Contains("together with restricted.juvenile", given.Message);

        // So does a permission added to it while an administrator holds it, and one added to another role of its holder's.
        var changed = await Assert.ThrowsAsync<SeparationOfDutiesRefusedException>(() => separation.ThrowIfRoleChangesConflictAsync(North,
            new Dictionary<string, RolePermissionChange> { [custom] = new(Set(), Set(Permissions.RestrictedJuvenile)) }));
        Assert.Contains("1 user who holds", changed.Message);
        f.Account(Holder, [RoleNames.Dispatcher, custom], [North]);
        await Assert.ThrowsAsync<SeparationOfDutiesRefusedException>(() =>
            separation.ThrowIfRoleChangesConflictAsync(North, Change(RoleNames.Dispatcher, Permissions.AdminUsers)));

        // And the review of who is in conflict lists them.
        var user = new AgencyUserDto(Holder, "Holder", null, true, [RoleNames.Admin, custom]);
        var listed = Assert.Single(SeparationConflictReading.Users(
            SeparationRules.UserAdminRestrictedIn(SeparationModes.Enforce), North, f.Permissions, [user], Today));
        Assert.Equal([Permissions.RestrictedJuvenile], listed.B);
        Assert.Equal(Today, listed.From);
    }

    [Fact]
    public void The_review_lists_a_conflict_that_begins_with_a_role_still_to_start_from_its_first_day()
    {
        const string custom = "custom-abc123def456";
        var f = Fakes();
        f.Permissions.Set(North, custom, Permissions.RestrictedJuvenile);
        AgencyUserDto Person(params HeldRole[] holdings) => new(Guid.NewGuid(), "Person", null, true,
            holdings.Where(h => h.Covers(Today)).Select(h => h.Role).ToList(), Holdings: holdings);
        IReadOnlyList<SeparationUserConflict> Listed(AgencyUserDto person) => SeparationConflictReading.Users(
            SeparationRules.UserAdminRestrictedIn(SeparationModes.Warn), North, f.Permissions, [person], Today);

        var admin = HeldRole.Standing(RoleNames.Admin);
        var later = Assert.Single(Listed(Person(admin, new HeldRole(custom, Today.AddDays(4), Today.AddDays(8)))));
        Assert.Equal(Today.AddDays(4), later.From);
        Assert.Equal([RoleNames.Admin, custom], later.Roles);
        Assert.Equal([Permissions.RestrictedJuvenile], later.B);

        // Two roles that never hold on one day are no conflict.
        Assert.Empty(Listed(Person(new HeldRole(RoleNames.Admin, Today, Today.AddDays(3)), new HeldRole(custom, Today.AddDays(4), null))));
    }

    [Fact]
    public async Task A_role_already_in_conflict_may_still_lose_a_side_or_change_otherwise()
    {
        var f = Fakes();
        var inConflict = Set([.. RolePermissions.For(RoleNames.Admin), Permissions.RestrictedJuvenile]);
        await f.Separation().ThrowIfRoleChangesConflictAsync(North, new Dictionary<string, RolePermissionChange>
        {
            [RoleNames.Admin] = new(inConflict, Set([.. inConflict.Where(p => p != Permissions.NameMerge)])),
        });
        await f.Separation().ThrowIfRoleChangesConflictAsync(North, new Dictionary<string, RolePermissionChange>
        {
            [RoleNames.Admin] = new(inConflict, RolePermissions.For(RoleNames.Admin)),
        });
    }
}
