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

    // Roadmap 1.3R PR 3a: roles as data.

    private static readonly string[] PatrolDefaults = ["case.work", "incident.read", "incident.write@own"];

    private static AgencyRole NewCustom(string? basedOn = "Officer", string[]? grants = null)
        => AgencyRole.CreateCustom(Guid.NewGuid(), Guid.NewGuid(), "custom-abcdef123456", "  Reserve officer ", " Part-time ",
            basedOn, grants ?? ["incident.read", "incident.write@own"], PatrolDefaults, copiedFrom: "Officer");

    [Fact]
    public void A_row_stored_before_roles_as_data_is_a_default_role_with_none_of_the_new_columns()
    {
        var role = NewRole();

        Assert.Equal(AgencyRoleKind.Default, role.Kind);
        Assert.False(role.IsCustom);
        Assert.False(role.IsRetired);
        Assert.Null(role.DisplayName);
        Assert.Null(role.Description);
        Assert.Null(role.BasedOn);
        Assert.Null(role.DefaultsSeen);
        Assert.Null(role.DefaultsSeenGrants);
    }

    [Fact]
    public void A_custom_role_stores_its_grants_its_names_and_the_default_it_was_made_against()
    {
        var role = NewCustom();

        Assert.Equal(AgencyRoleKind.Custom, role.Kind);
        Assert.True(role.IsCustom);
        Assert.True(role.IsCustomized);
        Assert.Equal("custom-abcdef123456", role.RoleName);
        Assert.Equal("Reserve officer", role.DisplayName);
        Assert.Equal("Part-time", role.Description);
        Assert.Equal("Officer", role.BasedOn);
        Assert.Equal("incident.read incident.write@own", role.Permissions);
        Assert.Equal("case.work incident.read incident.write@own", role.DefaultsSeen);
        var created = Assert.IsType<AgencyRoleCreatedDomainEvent>(Assert.Single(role.DomainEvents));
        Assert.Equal(role.Id, created.AgencyRoleId);
        Assert.Equal("custom-abcdef123456", created.RoleName);
        Assert.Equal("Reserve officer", created.RoleDisplayName);
        Assert.Equal("Officer", created.BasedOn);
        Assert.Equal("Officer", created.CopiedFrom);
        Assert.Equal(["incident.read", "incident.write@own"], created.Grants);
        Assert.Empty(created.Confirmed);
    }

    [Fact]
    public void A_custom_role_made_empty_stores_an_empty_list_and_records_no_default()
    {
        var role = AgencyRole.CreateCustom(Guid.NewGuid(), Guid.NewGuid(), "custom-000000000001", "Volunteer", null, null, [], null,
            confirmed: ["restricted.juvenile", "restricted.juvenile"]);

        Assert.Equal(string.Empty, role.Permissions);
        Assert.True(role.IsCustomized);
        Assert.Empty(role.EffectiveGrants(Defaults));
        Assert.Null(role.BasedOn);
        Assert.Null(role.DefaultsSeen);
        var created = Assert.IsType<AgencyRoleCreatedDomainEvent>(Assert.Single(role.DomainEvents));
        Assert.Null(created.CopiedFrom);
        Assert.Empty(created.Grants);
        Assert.Equal(["restricted.juvenile"], created.Confirmed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void A_custom_role_has_a_name(string? name)
        => Assert.Throws<ArgumentException>(() =>
            AgencyRole.CreateCustom(Guid.NewGuid(), Guid.NewGuid(), "custom-000000000001", name!, null, null, [], null));

    [Fact]
    public void A_name_or_description_too_long_is_refused()
    {
        Assert.Throws<ArgumentException>(() => AgencyRole.CreateCustom(Guid.NewGuid(), Guid.NewGuid(), "custom-000000000001",
            new string('a', AgencyRole.DisplayNameMaxLength + 1), null, null, [], null));
        Assert.Throws<ArgumentException>(() => AgencyRole.CreateCustom(Guid.NewGuid(), Guid.NewGuid(), "custom-000000000001",
            "Volunteer", new string('a', AgencyRole.DescriptionMaxLength + 1), null, [], null));
        Assert.Throws<ArgumentException>(() => NewRole().Rename(new string('a', AgencyRole.DisplayNameMaxLength + 1), null));
    }

    [Fact]
    public void A_custom_role_given_its_default_set_keeps_it_as_its_own_list_and_never_follows_the_default()
    {
        var role = NewCustom();
        role.ClearDomainEvents();

        role.SetPermissions(PatrolDefaults, PatrolDefaults);

        Assert.Equal("case.work incident.read incident.write@own", role.Permissions);
        Assert.True(role.IsCustomized);
        var changed = Assert.IsType<AgencyRolePermissionsChangedDomainEvent>(Assert.Single(role.DomainEvents));
        Assert.Equal(["case.work"], changed.Added);
        Assert.False(changed.FollowsDefault);
        Assert.Equal("Reserve officer", changed.RoleDisplayName);

        // A permission later added to the default does not reach it (R2).
        Assert.False(role.EffectiveGrants([.. PatrolDefaults, "records.route"]).Contains("records.route"));
    }

    [Fact]
    public void A_custom_role_left_holding_nothing_stores_an_empty_list()
    {
        var role = NewCustom();

        role.SetPermissions([], PatrolDefaults);

        Assert.Equal(string.Empty, role.Permissions);
        Assert.True(role.IsCustomized);
    }

    [Fact]
    public void Every_save_records_the_default_it_was_made_against()
    {
        var role = NewRole();

        role.SetPermissions(["incident.read"], Defaults, confirmed: ["restricted.sensitive"], savedByEditor: true);
        Assert.Equal("incident.read incident.write", role.DefaultsSeen);
        var changed = Assert.IsType<AgencyRolePermissionsChangedDomainEvent>(Assert.Single(role.DomainEvents));
        Assert.Equal(["restricted.sensitive"], changed.Confirmed);
        Assert.Null(changed.RoleDisplayName);

        // A later release added to the default: the next save is against that one, a reset too.
        string[] later = [.. Defaults, "records.route"];
        role.SetPermissions(["incident.read", "name.read"], later, savedByEditor: true);
        Assert.Equal("incident.read incident.write records.route", role.DefaultsSeen);
        Assert.True(role.DefaultsSeenGrants!.SetEquals(later));
        role.SetPermissions(later, later, savedByEditor: true);
        Assert.Null(role.Permissions);
        Assert.Equal("incident.read incident.write records.route", role.DefaultsSeen);

        // A custom role based on none records none.
        var empty = AgencyRole.CreateCustom(Guid.NewGuid(), Guid.NewGuid(), "custom-000000000001", "Volunteer", null, null, [], null);
        empty.SetPermissions(["incident.read"], [], savedByEditor: true);
        Assert.Null(empty.DefaultsSeen);
    }

    [Fact]
    public void A_change_no_editor_saw_the_defaults_for_leaves_the_default_seen_as_it_was()
    {
        // A data step, the demo or an import: what the row was last saved against stays, so what the default gained since is
        // still shown as pending (R9).
        var role = NewRole();
        role.SetPermissions(["incident.read", "name.read"], [.. Defaults, "records.route"]);

        Assert.Null(role.DefaultsSeen);
        Assert.Single(role.DomainEvents);
    }

    [Fact]
    public void A_save_that_changes_nothing_leaves_the_default_seen_as_it_was()
    {
        var role = NewRole();
        role.SetPermissions(["incident.read"], Defaults, savedByEditor: true);
        role.ClearDomainEvents();

        role.SetPermissions(["incident.read"], [.. Defaults, "records.route"], savedByEditor: true);

        Assert.Equal("incident.read incident.write", role.DefaultsSeen);
        Assert.Empty(role.DomainEvents);
    }

    [Fact]
    public void What_a_change_without_an_editor_takes_from_the_default_counts_as_seen_and_what_the_role_never_held_does_not()
    {
        // Roadmap 1.3R, R9: an import. The role followed its default, which had gained evidence.read; then it is changed.
        string[] later = [.. Defaults, "evidence.read@own"];
        var role = NewRole();
        role.SetPermissions(["incident.read@own"], later, defaultsSeen: Defaults);
        Assert.Equal("evidence.read@own incident.read incident.write", role.DefaultsSeen);

        // A default that gains one more, which the role does not hold: a change that takes nothing of it leaves it unseen.
        string[] latest = [.. later, "records.route"];
        role.SetPermissions(["incident.read", "name.read"], latest, defaultsSeen: role.DefaultsSeenGrants);
        Assert.Equal("evidence.read@own incident.read incident.write", role.DefaultsSeen);

        // Without it (a data step), what the row was saved against stays as it was.
        role.SetPermissions(["name.read"], latest);
        Assert.Equal("evidence.read@own incident.read incident.write", role.DefaultsSeen);
    }

    [Fact]
    public void Accepting_a_default_permission_adds_it_at_the_defaults_scope_and_leaves_the_rest_pending()
    {
        // Roadmap 1.3R, R9: a release added two permissions to the default after the agency edited the role.
        var role = NewRole();
        role.SetPermissions(["incident.read", "name.read"], Defaults, savedByEditor: true);
        role.ClearDomainEvents();
        string[] later = [.. Defaults, "evidence.read@own", "records.route"];

        role.AcceptDefaults(["evidence.read@own"], later, stillPending: ["records.route"], withoutHolding: ["evidence.read"]);

        Assert.Equal("evidence.read@own incident.read name.read", role.Permissions);
        // What was not accepted stays unseen, so it stays pending; what the agency took away before is not asked about again.
        Assert.Equal("evidence.read@own incident.read incident.write", role.DefaultsSeen);
        var changed = Assert.IsType<AgencyRolePermissionsChangedDomainEvent>(Assert.Single(role.DomainEvents));
        Assert.Equal(["evidence.read@own"], changed.Added);
        Assert.Empty(changed.Removed);
        Assert.True(changed.AcceptedFromDefault);
        Assert.Equal(["evidence.read"], changed.AcceptedWithoutHolding);
        Assert.False(changed.FollowsDefault);
        Assert.False(changed.ChangesEditorsOwnAccess);
        Assert.Empty(changed.Confirmed!);
    }

    [Fact]
    public void A_default_role_that_accepts_its_way_back_to_the_default_follows_it_and_a_custom_role_never_does()
    {
        string[] later = [.. Defaults, "records.route"];
        // A role saved with a permission more than its default then held, which a later default holds with another.
        var role = NewRole();
        role.SetPermissions(Defaults, ["incident.read"], savedByEditor: true);
        role.ClearDomainEvents();
        role.AcceptDefaults(["records.route"], later, [], confirmed: ["records.route"], changesEditorsOwnAccess: true);
        Assert.Null(role.Permissions);
        var changed = Assert.IsType<AgencyRolePermissionsChangedDomainEvent>(Assert.Single(role.DomainEvents));
        Assert.True(changed.FollowsDefault);
        Assert.True(changed.ChangesEditorsOwnAccess);
        Assert.Equal(["records.route"], changed.Confirmed);
        Assert.Empty(changed.AcceptedWithoutHolding!);

        var custom = AgencyRole.CreateCustom(Guid.NewGuid(), Guid.NewGuid(), "custom-000000000001", "Reserve", null, "Officer", Defaults, Defaults);
        custom.AcceptDefaults(["records.route"], later, []);
        Assert.Equal("incident.read incident.write records.route", custom.Permissions);
        Assert.Equal("incident.read incident.write records.route", custom.DefaultsSeen);
    }

    [Fact]
    public void Accepting_refuses_a_role_that_follows_its_default_and_a_grant_the_default_does_not_hold()
    {
        Assert.Throws<InvalidOperationException>(() => NewRole().AcceptDefaults(["incident.read"], Defaults, []));

        var role = NewRole();
        role.SetPermissions(["incident.read"], Defaults, savedByEditor: true);
        Assert.Throws<ArgumentException>(() => role.AcceptDefaults([], Defaults, []));
        Assert.Throws<ArgumentException>(() => role.AcceptDefaults(["admin.users"], Defaults, []));
        Assert.Throws<ArgumentException>(() => role.AcceptDefaults(["incident.write@own"], Defaults, []));
        Assert.Equal("incident.read", role.Permissions);
    }

    [Fact]
    public void A_stored_grant_no_scope_reads_gives_way_to_the_accepted_one()
    {
        // A grant at a scope a release no longer allows is not held, so the default's may be accepted in its place.
        var role = NewRole();
        role.SetPermissions(["incident.read", "records.route@own"], Defaults, savedByEditor: true);
        role.ClearDomainEvents();

        role.AcceptDefaults(["records.route"], [.. Defaults, "records.route"], []);

        Assert.Equal("incident.read records.route", role.Permissions);
        var changed = Assert.IsType<AgencyRolePermissionsChangedDomainEvent>(Assert.Single(role.DomainEvents));
        Assert.Equal(["records.route"], changed.Added);
        Assert.Equal(["records.route@own"], changed.Removed);
    }

    [Fact]
    public void A_custom_role_is_never_kept_on_the_legacy_basis()
    {
        var role = NewCustom();
        role.ClearDomainEvents();

        Assert.False(role.KeepOnLegacyBasis(["records.route"]));
        Assert.Null(role.Basis);
        Assert.Empty(role.DomainEvents);
    }

    [Fact]
    public void Renaming_records_the_name_and_description_before_and_after_and_a_default_role_restores_the_codes()
    {
        var role = NewRole();

        role.Rename("  Deputy ", "Sworn patrol");
        var renamed = Assert.IsType<AgencyRoleRenamedDomainEvent>(Assert.Single(role.DomainEvents));
        Assert.Equal(("Officer", null, "Deputy", null, "Sworn patrol"),
            (renamed.RoleName, renamed.PreviousRoleDisplayName, renamed.RoleDisplayName, renamed.PreviousRoleDescription, renamed.RoleDescription));
        Assert.Equal("Officer", role.RoleName);
        Assert.Null(role.Permissions);

        role.ClearDomainEvents();
        role.Rename("Deputy", "Sworn patrol");
        Assert.Empty(role.DomainEvents);

        role.Rename(" ", null);
        Assert.Null(role.DisplayName);
        Assert.Null(role.Description);
        renamed = Assert.IsType<AgencyRoleRenamedDomainEvent>(Assert.Single(role.DomainEvents));
        Assert.Equal(("Deputy", null, "Sworn patrol", null),
            (renamed.PreviousRoleDisplayName, renamed.RoleDisplayName, renamed.PreviousRoleDescription, renamed.RoleDescription));
    }

    [Fact]
    public void A_custom_role_cannot_lose_its_name()
        => Assert.Throws<ArgumentException>(() => NewCustom().Rename(null, "Part-time"));

    [Fact]
    public void Retiring_and_reinstating_keep_the_grants_and_record_the_key_and_name()
    {
        var role = NewCustom();
        role.ClearDomainEvents();
        var at = new DateTime(2026, 12, 10, 15, 0, 0, DateTimeKind.Utc);

        role.Retire(at);
        Assert.True(role.IsRetired);
        Assert.Equal(at, role.RetiredAtUtc);
        Assert.Equal("incident.read incident.write@own", role.Permissions);
        var retired = Assert.IsType<AgencyRoleRetiredDomainEvent>(Assert.Single(role.DomainEvents));
        Assert.Equal(("custom-abcdef123456", "Reserve officer"), (retired.RoleName, retired.RoleDisplayName));
        Assert.Throws<InvalidOperationException>(() => role.Retire(at));

        role.ClearDomainEvents();
        role.Reinstate(["restricted.juvenile"], changesEditorsOwnAccess: true);
        Assert.False(role.IsRetired);
        Assert.Null(role.RetiredAtUtc);
        var reinstated = Assert.IsType<AgencyRoleReinstatedDomainEvent>(Assert.Single(role.DomainEvents));
        Assert.True(reinstated.ChangesEditorsOwnAccess);
        Assert.Equal(("custom-abcdef123456", "Reserve officer"), (reinstated.RoleName, reinstated.RoleDisplayName));
        Assert.Equal(["restricted.juvenile"], reinstated.Confirmed);
        Assert.Throws<InvalidOperationException>(() => role.Reinstate());
    }

    [Fact]
    public void A_retirement_is_a_utc_instant()
        => Assert.Throws<ArgumentException>(() => NewRole().Retire(new DateTime(2026, 12, 10, 15, 0, 0, DateTimeKind.Local)));

    // Roadmap 1.3R PR 3a, second part: the name rule's characters (R4) and the reset of a custom role (R8).

    [Theory]
    [InlineData("Reserve \"officer\"")]
    [InlineData("Reserve\nofficer")]
    [InlineData("Reserve\tofficer")]
    [InlineData("Reserve\u202Eofficer")]
    [InlineData("Reserve\u200Bofficer")]
    [InlineData("Reserve\u2028officer")]
    [InlineData("Reserve\uE000officer")]
    [InlineData("Reserve \u201Dofficer")]
    [InlineData("Reserve \u2036officer")]
    [InlineData("Reserve \uFF02officer")]
    [InlineData("Reserve \u02EEofficer")]
    [InlineData("Reserve \u05F4officer")]
    [InlineData("Reserve \u275Eofficer")]
    [InlineData("Reserve \U0001F677officer")]
    [InlineData("Reserve \u030Eofficer")]
    [InlineData("\u0301Reserve officer")]
    [InlineData("\u3164\u3164")]
    [InlineData("Admin\u3164")]
    [InlineData("Admin\u034F")]
    [InlineData("Reserve\u2800officer")]
    public void A_name_or_description_holding_a_quote_or_a_control_or_formatting_character_is_refused(string text)
    {
        Assert.NotNull(AgencyRole.UnsafeCharacter(text));
        Assert.Throws<ArgumentException>(() => AgencyRole.CreateCustom(Guid.NewGuid(), Guid.NewGuid(), "custom-000000000001",
            text, null, null, [], null));
        Assert.Throws<ArgumentException>(() => AgencyRole.CreateCustom(Guid.NewGuid(), Guid.NewGuid(), "custom-000000000001",
            "Volunteer", text, null, [], null));
        Assert.Throws<ArgumentException>(() => NewRole().Rename(text, null));
        Assert.Throws<ArgumentException>(() => NewRole().Rename(null, text));
    }

    [Fact]
    public void Half_of_a_character_outside_the_basic_plane_is_refused()
        => Assert.Equal("half of a character", AgencyRole.UnsafeCharacter("Reserve " + '\uD800' + "officer"));

    [Theory]
    [InlineData("Reserve officer")]
    [InlineData("Officier de réserve")]
    [InlineData("Reserve officer (part-time) 'B' shift")]
    [InlineData("Reserve \U0001F46E officer")]
    [InlineData("The chief\u2019s \u2018reserve\u2019 officers")]
    [InlineData("Officier de re\u0301serve")]
    public void Ordinary_text_with_accents_apostrophes_and_a_character_outside_the_basic_plane_is_accepted(string text)
    {
        Assert.Null(AgencyRole.UnsafeCharacter(text));
        Assert.Equal(text, AgencyRole.CreateCustom(Guid.NewGuid(), Guid.NewGuid(), "custom-000000000001", text, text, null, [], null).DisplayName);
    }

    [Fact]
    public void A_custom_roles_reset_is_marked_with_the_default_it_was_given_and_a_default_roles_is_not()
    {
        var custom = NewCustom(grants: ["incident.read"]);
        custom.ClearDomainEvents();
        custom.SetPermissions(PatrolDefaults, PatrolDefaults, savedByEditor: true, reset: true);
        var reset = Assert.IsType<AgencyRolePermissionsChangedDomainEvent>(Assert.Single(custom.DomainEvents));
        Assert.True(reset.Reset);
        Assert.Equal("Officer", reset.BasedOn);
        Assert.False(reset.FollowsDefault);
        Assert.Equal(["case.work", "incident.write@own"], reset.Added);

        var made = AgencyRole.CreateCustom(Guid.NewGuid(), Guid.NewGuid(), "custom-000000000001", "Volunteer", null, null,
            ["incident.read"], null);
        made.ClearDomainEvents();
        made.SetPermissions([], [], savedByEditor: true, reset: true);
        var emptied = Assert.IsType<AgencyRolePermissionsChangedDomainEvent>(Assert.Single(made.DomainEvents));
        Assert.True(emptied.Reset);
        Assert.Null(emptied.BasedOn);

        var officer = NewRole();
        officer.SetPermissions(["incident.read"], Defaults, savedByEditor: true);
        officer.ClearDomainEvents();
        officer.SetPermissions(Defaults, Defaults, savedByEditor: true, reset: true);
        var followed = Assert.IsType<AgencyRolePermissionsChangedDomainEvent>(Assert.Single(officer.DomainEvents));
        Assert.True(followed.FollowsDefault);
        Assert.False(followed.Reset);
        Assert.Null(followed.BasedOn);

        var changed = NewCustom();
        changed.ClearDomainEvents();
        changed.SetPermissions(["incident.read"], PatrolDefaults, savedByEditor: true);
        Assert.False(Assert.IsType<AgencyRolePermissionsChangedDomainEvent>(Assert.Single(changed.DomainEvents)).Reset);
    }
}
