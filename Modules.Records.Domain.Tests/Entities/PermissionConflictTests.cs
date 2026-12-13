using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>An agency's pair of permissions kept apart (roadmap 1.3 PR 7c): its order, its mode and the events it records.</summary>
public sealed class PermissionConflictTests
{
    private static readonly Guid Jurisdiction = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid Agency = Guid.Parse("40000000-0000-0000-0000-000000000001");

    [Fact]
    public void A_pair_is_stored_in_ordinal_order_whichever_way_it_was_given_and_its_addition_is_recorded()
    {
        var pair = PermissionConflict.Create(Jurisdiction, Agency, " incident.write ", "incident.approve", SeparationModes.Enforce);

        Assert.Equal(("incident.approve", "incident.write", SeparationModes.Enforce), (pair.First, pair.Second, pair.Mode));
        Assert.Equal((Jurisdiction, Agency), (pair.JurisdictionId, pair.AgencyId));
        var added = Assert.IsType<PermissionConflictAddedDomainEvent>(Assert.Single(pair.DomainEvents));
        Assert.Equal((pair.Id, Agency, "incident.approve", "incident.write", SeparationModes.Enforce),
            (added.PermissionConflictId, added.AgencyId, added.First, added.Second, added.Mode));
        Assert.Equal(PermissionConflict.Ordered("incident.approve", "incident.write"), PermissionConflict.Ordered("incident.write", "incident.approve"));
    }

    [Theory]
    [InlineData("incident.read", "incident.read", "Warn")]
    [InlineData(" incident.read", "incident.read ", "Warn")]
    [InlineData("", "incident.read", "Warn")]
    [InlineData("incident.read", "   ", "Warn")]
    [InlineData("incident.read", "incident.write", "Always")]
    [InlineData("incident.read", "incident.write", "")]
    public void A_pair_of_one_permission_an_empty_name_or_an_unknown_mode_is_refused(string one, string other, string mode) =>
        Assert.Throws<ArgumentException>(() => PermissionConflict.Create(Jurisdiction, Agency, one, other, mode));

    [Fact]
    public void A_name_longer_than_the_column_and_an_empty_agency_or_jurisdiction_are_refused()
    {
        var tooLong = new string('p', PermissionConflict.PermissionMaxLength + 1);
        Assert.Throws<ArgumentException>(() => PermissionConflict.Create(Jurisdiction, Agency, tooLong, "incident.read", SeparationModes.Warn));
        Assert.Throws<ArgumentException>(() => PermissionConflict.Create(Guid.Empty, Agency, "incident.write", "incident.read", SeparationModes.Warn));
        Assert.Throws<ArgumentException>(() => PermissionConflict.Create(Jurisdiction, Guid.Empty, "incident.write", "incident.read", SeparationModes.Warn));
    }

    [Fact]
    public void A_mode_change_is_recorded_with_the_one_before_and_a_choice_that_changes_nothing_records_nothing()
    {
        var pair = PermissionConflict.Create(Jurisdiction, Agency, "incident.write", "incident.approve", SeparationModes.Warn);
        pair.ClearDomainEvents();

        pair.SetMode(SeparationModes.Warn);
        Assert.Empty(pair.DomainEvents);

        pair.SetMode(SeparationModes.Enforce);
        var changed = Assert.IsType<PermissionConflictModeChangedDomainEvent>(Assert.Single(pair.DomainEvents));
        Assert.Equal((SeparationModes.Warn, SeparationModes.Enforce), (changed.PreviousMode, changed.Mode));
        Assert.Equal(SeparationModes.Enforce, pair.Mode);
        Assert.Throws<ArgumentException>(() => pair.SetMode("Strict"));
    }

    [Fact]
    public void Its_removal_is_recorded_with_the_mode_it_had()
    {
        var pair = PermissionConflict.Create(Jurisdiction, Agency, "incident.write", "incident.approve", SeparationModes.Enforce);
        pair.ClearDomainEvents();

        pair.MarkRemoved();

        var removed = Assert.IsType<PermissionConflictRemovedDomainEvent>(Assert.Single(pair.DomainEvents));
        Assert.Equal(("incident.approve", "incident.write", SeparationModes.Enforce), (removed.First, removed.Second, removed.Mode));
    }
}
