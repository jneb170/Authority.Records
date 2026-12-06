using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities.Organization;

namespace Modules.Records.Domain.Tests.Entities.Organization;

/// <summary>
/// Roadmap 1.3, agency structure: the unit tree's own rules (no cycles, parent active and of the same agency, a move
/// rewrites the subtree's path), deactivation and reactivation, and the event each change raises. Uniqueness of names
/// and codes needs other rows and is checked by the application layer (integration tests).
/// </summary>
public sealed class OrgUnitTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid OtherAgency = Guid.NewGuid();

    private static OrgUnit Unit(string name, OrgUnit? parent = null, OrgUnitKind kind = OrgUnitKind.Unit, Guid? agency = null)
    {
        var unit = OrgUnit.Create(Jurisdiction, agency ?? Agency, name, null, kind, null, parent);
        unit.ClearDomainEvents();
        return unit;
    }

    [Fact]
    public void A_top_level_unit_is_active_its_path_is_its_own_segment_and_its_creation_is_recorded()
    {
        var unit = OrgUnit.Create(Jurisdiction, Agency, "  Patrol Division ", " PD ", OrgUnitKind.Division, " Division ", parent: null);

        Assert.Equal(("Patrol Division", "PD", OrgUnitKind.Division, "Division", (Guid?)null, true),
            (unit.Name, unit.Code, unit.Kind, unit.TypeLabel, unit.ParentId, unit.IsActive));
        Assert.Equal(OrgUnit.Segment(unit.Id), unit.Path);
        Assert.Equal(unit.Id.ToString("N") + "/", unit.Path);
        Assert.Equal([unit.Id], unit.AncestorsAndSelf());

        var created = Assert.IsType<OrgUnitChangedDomainEvent>(Assert.Single(unit.DomainEvents));
        Assert.Equal((unit.Id, Jurisdiction, Agency, OrgUnitChanges.Created, "Patrol Division"),
            (created.OrgUnitId, created.JurisdictionId, created.AgencyId, created.Change, created.Description));
    }

    [Fact]
    public void Blank_code_and_label_are_stored_as_none()
    {
        var unit = OrgUnit.Create(Jurisdiction, Agency, "Traffic", "  ", OrgUnitKind.Unit, "", parent: null);
        Assert.Null(unit.Code);
        Assert.Null(unit.TypeLabel);
    }

    [Fact]
    public void A_unit_can_take_over_a_given_id_and_an_empty_one_gets_a_new_id()
    {
        var given = Guid.NewGuid();
        Assert.Equal(given, OrgUnit.Create(Jurisdiction, Agency, "Vice", null, OrgUnitKind.Unit, null, null, given).Id);
        Assert.NotEqual(Guid.Empty, OrgUnit.Create(Jurisdiction, Agency, "Vice", null, OrgUnitKind.Unit, null, null, Guid.Empty).Id);
    }

    [Fact]
    public void A_child_path_extends_its_parents_path()
    {
        var division = Unit("Patrol", kind: OrgUnitKind.Division);
        var squad = Unit("Squad A", division);
        var team = Unit("Team 1", squad);

        Assert.Equal(division.Id, squad.ParentId);
        Assert.Equal(division.Path + OrgUnit.Segment(squad.Id), squad.Path);
        Assert.Equal([division.Id, squad.Id, team.Id], team.AncestorsAndSelf());
        Assert.True(division.Contains(team));
        Assert.True(squad.Contains(squad));
        Assert.False(team.Contains(division));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_unit_needs_a_name(string name)
    {
        var refused = Assert.Throws<DomainException>(() => OrgUnit.Create(Jurisdiction, Agency, name, null, OrgUnitKind.Unit, null, null));
        Assert.Equal("unit.name", refused.Code);
    }

    [Fact]
    public void Field_lengths_and_the_kind_are_checked()
    {
        Assert.Equal("unit.name", Assert.Throws<DomainException>(() => OrgUnit.Create(
            Jurisdiction, Agency, new string('n', OrgUnit.NameMaxLength + 1), null, OrgUnitKind.Unit, null, null)).Code);
        Assert.Equal("unit.code", Assert.Throws<DomainException>(() => OrgUnit.Create(
            Jurisdiction, Agency, "Unit", new string('c', OrgUnit.CodeMaxLength + 1), OrgUnitKind.Unit, null, null)).Code);
        Assert.Equal("unit.type-label", Assert.Throws<DomainException>(() => OrgUnit.Create(
            Jurisdiction, Agency, "Unit", null, OrgUnitKind.Unit, new string('l', OrgUnit.TypeLabelMaxLength + 1), null)).Code);
        Assert.Equal("unit.kind", Assert.Throws<DomainException>(() => OrgUnit.Create(
            Jurisdiction, Agency, "Unit", null, (OrgUnitKind)7, null, null)).Code);

        // At the limits, accepted.
        OrgUnit.Create(Jurisdiction, Agency, new string('n', OrgUnit.NameMaxLength), new string('c', OrgUnit.CodeMaxLength),
            OrgUnitKind.Unit, new string('l', OrgUnit.TypeLabelMaxLength), null);
    }

    [Fact]
    public void A_unit_belongs_to_a_jurisdiction_and_an_agency()
    {
        Assert.Equal("unit.jurisdiction", Assert.Throws<DomainException>(() =>
            OrgUnit.Create(Guid.Empty, Agency, "Unit", null, OrgUnitKind.Unit, null, null)).Code);
        Assert.Equal("unit.agency", Assert.Throws<DomainException>(() =>
            OrgUnit.Create(Jurisdiction, Guid.Empty, "Unit", null, OrgUnitKind.Unit, null, null)).Code);
    }

    [Fact]
    public void A_parent_from_another_agency_or_jurisdiction_is_refused()
    {
        var foreign = Unit("Their patrol", agency: OtherAgency);
        Assert.Equal("unit.parent-agency", Assert.Throws<DomainException>(() =>
            OrgUnit.Create(Jurisdiction, Agency, "Squad", null, OrgUnitKind.Unit, null, foreign)).Code);

        var otherJurisdiction = OrgUnit.Create(Guid.NewGuid(), Agency, "Elsewhere", null, OrgUnitKind.Unit, null, null);
        Assert.Equal("unit.parent-agency", Assert.Throws<DomainException>(() =>
            OrgUnit.Create(Jurisdiction, Agency, "Squad", null, OrgUnitKind.Unit, null, otherJurisdiction)).Code);
    }

    [Fact]
    public void An_inactive_parent_is_refused()
    {
        var parent = Unit("Retired division");
        parent.Deactivate(hasActiveChildren: false, hasCurrentOrFutureAssignments: false);

        var refused = Assert.Throws<DomainException>(() => OrgUnit.Create(Jurisdiction, Agency, "Squad", null, OrgUnitKind.Unit, null, parent));
        Assert.Equal("unit.parent-inactive", refused.Code);
    }

    [Fact]
    public void The_tree_has_a_depth_limit()
    {
        var maxDepth = OrgUnit.PathMaxLength / OrgUnit.Segment(Guid.Empty).Length;
        OrgUnit? parent = null;
        for (var depth = 1; depth <= maxDepth; depth++)
            parent = Unit($"Level {depth}", parent);

        Assert.Equal(maxDepth, parent!.AncestorsAndSelf().Count);
        Assert.Equal("unit.depth", Assert.Throws<DomainException>(() =>
            OrgUnit.Create(Jurisdiction, Agency, "Too deep", null, OrgUnitKind.Unit, null, parent)).Code);
    }

    [Fact]
    public void An_update_is_recorded_and_one_that_changes_nothing_is_not()
    {
        var unit = Unit("Property Crimes");

        unit.Update(" Property Crimes ", null, OrgUnitKind.Unit, null);
        Assert.Empty(unit.DomainEvents);

        unit.Update("Burglary", "BUR", OrgUnitKind.Division, "Section");
        Assert.Equal(("Burglary", "BUR", OrgUnitKind.Division, "Section"), (unit.Name, unit.Code, unit.Kind, unit.TypeLabel));
        var updated = Assert.IsType<OrgUnitChangedDomainEvent>(Assert.Single(unit.DomainEvents));
        Assert.Equal((OrgUnitChanges.Updated,
                "Burglary (name \"Property Crimes\" to \"Burglary\", code none to \"BUR\", kind Unit to Division, label none to \"Section\")"),
            (updated.Change, updated.Description));
    }

    [Fact]
    public void An_update_with_a_bad_name_changes_nothing()
    {
        var unit = Unit("Narcotics");
        Assert.Throws<DomainException>(() => unit.Update(" ", "N", OrgUnitKind.Division, null));
        Assert.Equal(("Narcotics", (string?)null, OrgUnitKind.Unit), (unit.Name, unit.Code, unit.Kind));
        Assert.Empty(unit.DomainEvents);
    }

    [Fact]
    public void A_move_rewrites_the_path_of_the_unit_and_of_everything_beneath_it()
    {
        var patrol = Unit("Patrol", kind: OrgUnitKind.Division);
        var investigations = Unit("Investigations", kind: OrgUnitKind.Division);
        var squad = Unit("Squad A", patrol);
        var team = Unit("Team 1", squad);
        var sibling = Unit("Squad B", patrol);
        var outsider = Unit("Records");

        squad.MoveTo(investigations, [team, sibling, outsider]);

        Assert.Equal(investigations.Id, squad.ParentId);
        Assert.Equal(investigations.Path + OrgUnit.Segment(squad.Id), squad.Path);
        Assert.Equal([investigations.Id, squad.Id, team.Id], team.AncestorsAndSelf());
        Assert.Equal(squad.Id, team.ParentId); // the descendant keeps its parent; only its path changes
        Assert.True(investigations.Contains(team));
        Assert.False(patrol.Contains(team));

        // Units that were not beneath the moved one are left alone.
        Assert.Equal(patrol.Path + OrgUnit.Segment(sibling.Id), sibling.Path);
        Assert.Equal(OrgUnit.Segment(outsider.Id), outsider.Path);

        var moved = Assert.IsType<OrgUnitChangedDomainEvent>(Assert.Single(squad.DomainEvents));
        Assert.Equal((OrgUnitChanges.Moved, "Squad A moved under Investigations"), (moved.Change, moved.Description));
        Assert.Empty(team.DomainEvents);
    }

    [Fact]
    public void A_move_to_the_top_clears_the_parent()
    {
        var patrol = Unit("Patrol");
        var squad = Unit("Squad A", patrol);
        var team = Unit("Team 1", squad);

        squad.MoveTo(null, [team]);

        Assert.Null(squad.ParentId);
        Assert.Equal(OrgUnit.Segment(squad.Id), squad.Path);
        Assert.Equal([squad.Id, team.Id], team.AncestorsAndSelf());
        Assert.Equal("Squad A moved to the top of the structure",
            Assert.IsType<OrgUnitChangedDomainEvent>(Assert.Single(squad.DomainEvents)).Description);
    }

    [Fact]
    public void A_move_says_where_the_unit_came_from_when_that_is_known()
    {
        var patrol = Unit("Patrol");
        var investigations = Unit("Investigations");
        var records = Unit("Records");
        var squad = Unit("Squad A", patrol);

        records.MoveTo(investigations, []);
        squad.MoveTo(investigations, [], previousParentName: "Patrol");

        // A unit at the top had no parent to name: the audit says it came from the top rather than nothing.
        Assert.Equal("Records moved under Investigations, from the top of the structure",
            Assert.IsType<OrgUnitChangedDomainEvent>(Assert.Single(records.DomainEvents)).Description);
        Assert.Equal("Squad A moved under Investigations, from under Patrol",
            Assert.IsType<OrgUnitChangedDomainEvent>(Assert.Single(squad.DomainEvents)).Description);
    }

    [Fact]
    public void A_move_to_the_same_parent_records_nothing()
    {
        var patrol = Unit("Patrol");
        var squad = Unit("Squad A", patrol);

        squad.MoveTo(patrol, []);
        Unit("Top").MoveTo(null, []);

        Assert.Empty(squad.DomainEvents);
        Assert.Equal(patrol.Path + OrgUnit.Segment(squad.Id), squad.Path);
    }

    [Fact]
    public void A_unit_cannot_be_moved_under_itself_or_a_unit_beneath_it()
    {
        var patrol = Unit("Patrol");
        var squad = Unit("Squad A", patrol);
        var team = Unit("Team 1", squad);
        var pathBefore = (patrol.Path, squad.Path, team.Path);

        Assert.Equal("unit.cycle", Assert.Throws<DomainException>(() => patrol.MoveTo(patrol, [squad, team])).Code);
        Assert.Equal("unit.cycle", Assert.Throws<DomainException>(() => patrol.MoveTo(squad, [squad, team])).Code);
        Assert.Equal("unit.cycle", Assert.Throws<DomainException>(() => patrol.MoveTo(team, [squad, team])).Code);

        Assert.Equal(pathBefore, (patrol.Path, squad.Path, team.Path));
        Assert.Null(patrol.ParentId);
        Assert.Empty(patrol.DomainEvents);
    }

    [Fact]
    public void A_unit_cannot_be_moved_under_an_inactive_unit_or_another_agencys_unit()
    {
        var squad = Unit("Squad A");
        var retired = Unit("Retired");
        retired.Deactivate(false, false);
        var foreign = Unit("Their patrol", agency: OtherAgency);

        Assert.Equal("unit.parent-inactive", Assert.Throws<DomainException>(() => squad.MoveTo(retired, [])).Code);
        Assert.Equal("unit.parent-agency", Assert.Throws<DomainException>(() => squad.MoveTo(foreign, [])).Code);
        Assert.Null(squad.ParentId);
        Assert.Equal(OrgUnit.Segment(squad.Id), squad.Path);
    }

    [Fact]
    public void A_move_that_would_push_a_unit_beneath_it_past_the_depth_limit_is_refused()
    {
        var maxDepth = OrgUnit.PathMaxLength / OrgUnit.Segment(Guid.Empty).Length;

        // A chain as deep as the limit allows, and a separate unit with one unit beneath it.
        OrgUnit? deepest = null;
        for (var depth = 1; depth < maxDepth; depth++)
            deepest = Unit($"Level {depth}", deepest);
        var moving = Unit("Moving");
        var beneath = Unit("Beneath", moving);

        // The moved unit itself would fit at the last level, but the unit beneath it would not.
        var refused = Assert.Throws<DomainException>(() => moving.MoveTo(deepest, [beneath]));
        Assert.Equal("unit.depth", refused.Code);
        Assert.Null(moving.ParentId);
        Assert.Equal(moving.Path + OrgUnit.Segment(beneath.Id), beneath.Path);
        Assert.True(beneath.Path.Length <= OrgUnit.PathMaxLength);
    }

    [Fact]
    public void Deactivation_is_refused_while_a_unit_beneath_is_active_or_someone_is_assigned()
    {
        var unit = Unit("Patrol");

        Assert.Equal("unit.active-children", Assert.Throws<DomainException>(() => unit.Deactivate(true, false)).Code);
        Assert.Equal("unit.assigned", Assert.Throws<DomainException>(() => unit.Deactivate(false, true)).Code);
        Assert.True(unit.IsActive);
        Assert.Empty(unit.DomainEvents);

        unit.Deactivate(false, false);
        Assert.False(unit.IsActive);
        var deactivated = Assert.IsType<OrgUnitChangedDomainEvent>(Assert.Single(unit.DomainEvents));
        Assert.Equal((OrgUnitChanges.Deactivated, "Patrol"), (deactivated.Change, deactivated.Description));

        // Deactivating again changes nothing, even with facts that would refuse it.
        unit.Deactivate(true, true);
        Assert.Single(unit.DomainEvents);
    }

    [Fact]
    public void Reactivation_is_refused_under_an_inactive_parent()
    {
        var parent = Unit("Investigations");
        var child = Unit("Vice", parent);
        child.Deactivate(false, false);
        parent.Deactivate(false, false);
        child.ClearDomainEvents();

        Assert.Equal("unit.parent-inactive", Assert.Throws<DomainException>(() => child.Reactivate(parent)).Code);
        Assert.False(child.IsActive);
        Assert.Empty(child.DomainEvents);

        parent.Reactivate(null);
        child.Reactivate(parent);
        Assert.True(child.IsActive);
        Assert.Equal(OrgUnitChanges.Reactivated, Assert.IsType<OrgUnitChangedDomainEvent>(Assert.Single(child.DomainEvents)).Change);

        // Reactivating an active unit changes nothing.
        child.Reactivate(parent);
        Assert.Single(child.DomainEvents);
    }

    // ---- The unit's default restriction (roadmap 1.3, PR 4c) ----

    private static readonly Guid Setter = Guid.NewGuid();

    [Fact]
    public void A_default_restriction_is_set_with_its_reason_and_who_set_it_and_recorded_as_a_change_naming_it()
    {
        var unit = Unit("Internal Affairs");

        unit.SetDefaultRestriction(RecordRestrictions.Internal, "  Complaints against officers  ", Setter);

        Assert.Equal((RecordRestrictions.Internal, "Complaints against officers", (Guid?)Setter),
            (unit.DefaultRestriction, unit.DefaultRestrictionReason, unit.DefaultRestrictionSetBy));
        var changed = Assert.IsType<OrgUnitChangedDomainEvent>(Assert.Single(unit.DomainEvents));
        Assert.Equal((OrgUnitChanges.DefaultRestriction, "Complaints against officers"), (changed.Change, changed.Reason));
        Assert.Equal("Internal Affairs's records are Internal from their creation", changed.Description);
    }

    [Fact]
    public void Replacing_and_clearing_a_default_name_what_it_was_and_clearing_forgets_the_reason_and_the_setter()
    {
        var unit = Unit("Vice");
        unit.SetDefaultRestriction(RecordRestrictions.Sensitive, "Informants", Setter);
        unit.ClearDomainEvents();

        unit.SetDefaultRestriction(RecordRestrictions.Internal, "Informants", Setter);
        Assert.Equal("Vice's records are Internal from their creation, no longer Sensitive",
            Assert.IsType<OrgUnitChangedDomainEvent>(Assert.Single(unit.DomainEvents)).Description);
        unit.ClearDomainEvents();

        unit.SetDefaultRestriction(RecordRestrictions.None, "Unit disbanded", Setter);
        Assert.Equal((RecordRestrictions.None, (string?)null, (Guid?)null),
            (unit.DefaultRestriction, unit.DefaultRestrictionReason, unit.DefaultRestrictionSetBy));
        var cleared = Assert.IsType<OrgUnitChangedDomainEvent>(Assert.Single(unit.DomainEvents));
        Assert.Equal(("Vice's records are no longer Internal from their creation", "Unit disbanded"), (cleared.Description, cleared.Reason));
    }

    [Fact]
    public void Setting_the_same_default_again_records_nothing()
    {
        var unit = Unit("Vice");
        unit.SetDefaultRestriction(RecordRestrictions.Sensitive, "Informants", Setter);
        unit.ClearDomainEvents();

        unit.SetDefaultRestriction(RecordRestrictions.Sensitive, "Informants ", Guid.NewGuid());
        Assert.Empty(unit.DomainEvents);
        Assert.Equal(Setter, unit.DefaultRestrictionSetBy);

        unit.SetDefaultRestriction(RecordRestrictions.None, "Done", Setter);
        unit.ClearDomainEvents();
        unit.SetDefaultRestriction(RecordRestrictions.None, null, Setter);
        Assert.Empty(unit.DomainEvents);
    }

    [Theory]
    [InlineData(RecordRestrictions.Juvenile)]
    [InlineData(RecordRestrictions.Sealed)]
    [InlineData(RecordRestrictions.Sensitive | RecordRestrictions.Internal)]
    public void Only_Sensitive_or_Internal_can_be_a_units_default(RecordRestrictions category)
    {
        var unit = Unit("Juvenile");

        var refused = Assert.Throws<DomainException>(() => unit.SetDefaultRestriction(category, "Because", Setter));

        Assert.Equal(OrgUnit.DefaultRestrictionCategoryCode, refused.Code);
        Assert.Equal(RecordRestrictions.None, unit.DefaultRestriction);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void Setting_or_clearing_a_default_needs_a_reason(string? reason)
    {
        var unit = Unit("Vice");

        Assert.Equal(OrgUnit.DefaultRestrictionReasonCode,
            Assert.Throws<DomainException>(() => unit.SetDefaultRestriction(RecordRestrictions.Sensitive, reason, Setter)).Code);
        Assert.Equal(OrgUnit.DefaultRestrictionReasonCode,
            Assert.Throws<DomainException>(() => unit.SetDefaultRestriction(
                RecordRestrictions.Sensitive, new string('x', OrgUnit.DefaultRestrictionReasonMaxLength + 1), Setter)).Code);

        unit.SetDefaultRestriction(RecordRestrictions.Sensitive, "Informants", Setter);
        Assert.Equal(OrgUnit.DefaultRestrictionReasonCode,
            Assert.Throws<DomainException>(() => unit.SetDefaultRestriction(RecordRestrictions.None, reason, Setter)).Code);
        Assert.Throws<ArgumentException>(() => unit.SetDefaultRestriction(RecordRestrictions.Internal, "Complaints", Guid.Empty));
    }
}
