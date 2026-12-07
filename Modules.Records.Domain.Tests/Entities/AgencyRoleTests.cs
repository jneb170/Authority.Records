using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

public sealed class AgencyRoleTests
{
    private static readonly string[] Defaults = ["incident.read", "incident.write"];

    private static AgencyRole NewRole() => AgencyRole.Create(Guid.NewGuid(), Guid.NewGuid(), "Officer");

    [Fact]
    public void A_new_role_follows_the_default()
    {
        var role = NewRole();

        Assert.False(role.IsCustomized);
        Assert.Null(role.Permissions);
        Assert.True(role.EffectivePermissions(Defaults).SetEquals(Defaults));
        Assert.Empty(role.DomainEvents);
    }

    [Fact]
    public void Setting_permissions_stores_them_sorted_and_records_what_changed()
    {
        var role = NewRole();

        role.SetPermissions(["name.merge", "incident.read"], Defaults);

        Assert.True(role.IsCustomized);
        Assert.Equal("incident.read name.merge", role.Permissions);
        var changed = Assert.IsType<AgencyRolePermissionsChangedDomainEvent>(Assert.Single(role.DomainEvents));
        Assert.Equal(["name.merge"], changed.Added);
        Assert.Equal(["incident.write"], changed.Removed);
        Assert.False(changed.FollowsDefault);
        Assert.Equal(role.Id, changed.AggregateId);
        Assert.Equal("Officer", changed.RoleName);
    }

    [Fact]
    public void Choosing_the_default_set_follows_the_default_again()
    {
        var role = NewRole();
        role.SetPermissions(["incident.read"], Defaults);
        role.ClearDomainEvents();

        role.SetPermissions(["incident.write", "incident.read"], Defaults);

        Assert.False(role.IsCustomized);
        Assert.Null(role.Permissions);
        var changed = Assert.IsType<AgencyRolePermissionsChangedDomainEvent>(Assert.Single(role.DomainEvents));
        Assert.Equal(["incident.write"], changed.Added);
        Assert.Empty(changed.Removed);
        Assert.True(changed.FollowsDefault);

        // Following the default means a permission later added to it is held too.
        Assert.Contains("case.read", role.EffectivePermissions([.. Defaults, "case.read"]));
    }

    [Fact]
    public void A_choice_that_changes_nothing_records_nothing()
    {
        var role = NewRole();
        role.SetPermissions(["incident.read"], Defaults);
        var version = role.Version;
        role.ClearDomainEvents();

        role.SetPermissions(["incident.read", " incident.read"], Defaults);

        Assert.Empty(role.DomainEvents);
        Assert.Equal(version, role.Version);

        var untouched = NewRole();
        untouched.SetPermissions(Defaults, Defaults);
        Assert.Empty(untouched.DomainEvents);
    }

    [Fact]
    public void A_role_may_hold_nothing()
    {
        var role = NewRole();

        role.SetPermissions([], Defaults);

        Assert.True(role.IsCustomized);
        Assert.Equal("", role.Permissions);
        Assert.Empty(role.EffectivePermissions(Defaults));
    }

    [Fact]
    public void A_grant_may_carry_a_scope_which_the_permissions_leave_out()
    {
        var role = NewRole();

        role.SetPermissions(["incident.read@unit", "incident.write"], Defaults);

        Assert.Equal("incident.read@unit incident.write", role.Permissions);
        Assert.Equal(["incident.read@unit", "incident.write"], role.EffectiveGrants(Defaults).Order());
        Assert.Equal(["incident.read", "incident.write"], role.EffectivePermissions(Defaults).Order());
        // A scope changed is the old grant removed and the new one added, so the audit row says how far it reaches now.
        var changed = Assert.IsType<AgencyRolePermissionsChangedDomainEvent>(Assert.Single(role.DomainEvents));
        Assert.Equal(["incident.read@unit"], changed.Added);
        Assert.Equal(["incident.read"], changed.Removed);
    }

    [Theory]
    [InlineData("incident.read@unit", "incident.read")]
    [InlineData("incident.read@unit", "incident.read@division")]
    [InlineData("incident.read@division", "incident.read@own")]
    public void Changing_only_a_scope_is_recorded_as_the_old_grant_removed_and_the_new_one_added(string from, string to)
    {
        var role = NewRole();
        role.SetPermissions([from, "name.merge"], Defaults);
        role.ClearDomainEvents();

        role.SetPermissions([to, "name.merge"], Defaults);

        var changed = Assert.IsType<AgencyRolePermissionsChangedDomainEvent>(Assert.Single(role.DomainEvents));
        Assert.Equal([to], changed.Added);
        Assert.Equal([from], changed.Removed);
    }

    [Fact]
    public void A_row_stored_before_scopes_reads_exactly_as_it_did()
    {
        var role = NewRole();
        role.SetPermissions(["incident.read", "name.merge"], Defaults);

        Assert.Equal(["incident.read", "name.merge"], role.EffectiveGrants(Defaults).Order());
        Assert.Equal(["incident.read", "name.merge"], role.EffectivePermissions(Defaults).Order());
    }

    [Fact]
    public void A_permission_is_granted_at_one_scope()
    {
        Assert.Throws<ArgumentException>(() => NewRole().SetPermissions(["incident.read", "incident.read@own"], Defaults));
        Assert.Throws<ArgumentException>(() => NewRole().SetPermissions(["@unit"], Defaults));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("incident.read incident.write")]
    public void A_permission_name_must_be_one_word(string permission)
    {
        Assert.Throws<ArgumentException>(() => NewRole().SetPermissions([permission], Defaults));
    }

    [Fact]
    public void A_role_belongs_to_an_agency_and_has_a_name()
    {
        Assert.Throws<ArgumentException>(() => AgencyRole.Create(Guid.Empty, Guid.NewGuid(), "Officer"));
        Assert.Throws<ArgumentException>(() => AgencyRole.Create(Guid.NewGuid(), Guid.Empty, "Officer"));
        Assert.Throws<ArgumentException>(() => AgencyRole.Create(Guid.NewGuid(), Guid.NewGuid(), " "));
    }

    // ---- The legacy basis (roadmap 1.3 PR 6, D26) ----

    private static readonly string[] LegacyFallback = ["incident.read", "incident.write", "case.supervise"];

    [Fact]
    public void A_role_that_follows_its_default_is_kept_on_its_legacy_basis_once_and_records_what_it_keeps()
    {
        var role = NewRole();

        Assert.True(role.KeepOnLegacyBasis(["case.supervise", "incident.write"]));

        Assert.True(role.IsLegacy);
        Assert.False(role.IsCustomized);
        Assert.Null(role.Permissions);
        Assert.Equal(AgencyRole.LegacyBasis, role.Basis);
        var kept = Assert.IsType<AgencyRoleKeptOnLegacyBasisDomainEvent>(Assert.Single(role.DomainEvents));
        Assert.Equal(["case.supervise", "incident.write"], kept.Kept);
        Assert.Equal("Officer", kept.RoleName);
        Assert.True(role.EffectiveGrants(LegacyFallback).SetEquals(LegacyFallback));

        Assert.False(role.KeepOnLegacyBasis([]));
        Assert.Single(role.DomainEvents);
    }

    [Fact]
    public void A_role_with_a_list_of_its_own_is_not_kept_on_the_legacy_basis()
    {
        var role = NewRole();
        role.SetPermissions(["incident.read"], Defaults);

        Assert.False(role.KeepOnLegacyBasis(["incident.write"]));
        Assert.False(role.IsLegacy);
        Assert.Null(role.Basis);
    }

    [Fact]
    public void Saving_a_legacy_role_as_it_stands_keeps_it_on_its_basis()
    {
        var role = NewRole();
        role.KeepOnLegacyBasis(["case.supervise"]);
        role.ClearDomainEvents();

        role.SetPermissions(LegacyFallback, Defaults, LegacyFallback);

        Assert.True(role.IsLegacy);
        Assert.Null(role.Permissions);
        Assert.Empty(role.DomainEvents);
    }

    [Fact]
    public void Resetting_a_legacy_role_puts_it_on_the_default_and_records_what_it_loses()
    {
        var role = NewRole();
        role.KeepOnLegacyBasis(["case.supervise"]);
        role.ClearDomainEvents();

        role.SetPermissions(Defaults, Defaults, LegacyFallback);

        Assert.False(role.IsLegacy);
        Assert.Null(role.Basis);
        Assert.Null(role.Permissions);
        var changed = Assert.IsType<AgencyRolePermissionsChangedDomainEvent>(Assert.Single(role.DomainEvents));
        Assert.Empty(changed.Added);
        Assert.Equal(["case.supervise"], changed.Removed);
        Assert.True(changed.FollowsDefault);
    }

    [Fact]
    public void Changing_a_legacy_role_stores_its_own_list_against_what_it_held()
    {
        var role = NewRole();
        role.KeepOnLegacyBasis(["case.supervise"]);
        role.ClearDomainEvents();

        role.SetPermissions(["incident.read", "case.supervise"], Defaults, LegacyFallback);

        Assert.False(role.IsLegacy);
        Assert.Null(role.Basis);
        Assert.Equal("case.supervise incident.read", role.Permissions);
        var changed = Assert.IsType<AgencyRolePermissionsChangedDomainEvent>(Assert.Single(role.DomainEvents));
        Assert.Empty(changed.Added);
        Assert.Equal(["incident.write"], changed.Removed);
    }

    [Fact]
    public void Resetting_a_legacy_role_whose_legacy_set_adds_nothing_still_puts_it_on_the_default()
    {
        // Admin, Command, Records and Analyst: their legacy set is today's default, so a reset changes no grant.
        var role = NewRole();
        role.KeepOnLegacyBasis([]);
        role.ClearDomainEvents();

        role.SetPermissions(Defaults, Defaults, Defaults);

        Assert.False(role.IsLegacy);
        Assert.Null(role.Basis);
        Assert.Null(role.Permissions);
        var changed = Assert.IsType<AgencyRolePermissionsChangedDomainEvent>(Assert.Single(role.DomainEvents));
        Assert.Empty(changed.Added);
        Assert.Empty(changed.Removed);
        Assert.True(changed.FollowsDefault);
    }
}
