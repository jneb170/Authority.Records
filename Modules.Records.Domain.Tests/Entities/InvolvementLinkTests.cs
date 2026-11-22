using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

public sealed class InvolvementLinkTests
{
    private static readonly Guid JurisdictionId = Guid.NewGuid();
    private static readonly Guid AgencyId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly Guid IncidentId = Guid.NewGuid();
    private static readonly Guid VictimRoleId = Guid.NewGuid();
    private static readonly Guid WitnessRoleId = Guid.NewGuid();

    private static NameInvolvement CreateName(Guid? nameId = null, DateTime? involvedOn = null) =>
        new(JurisdictionId, AgencyId, InvolvementOwnerTypes.Incident, IncidentId,
            nameId ?? Guid.NewGuid(), VictimRoleId, involvedOn, sequenceNumber: 1, UserId);

    [Fact]
    public void NameInvolvement_SetsState_AndRaisesLinkedEventWithIdsOnly()
    {
        var nameId = Guid.NewGuid();
        var on = new DateTime(2026, 11, 1);

        var involvement = CreateName(nameId, on);

        Assert.Equal(MasterIndexTypes.Name, involvement.IndexType);
        Assert.Equal(nameId, involvement.IndexEntryId);
        Assert.Equal(nameId, involvement.NameId);
        Assert.Equal(AgencyId, involvement.AgencyId);
        Assert.Equal(1, involvement.SequenceNumber);
        Assert.False(involvement.IsDeleted);

        var linked = Assert.IsType<InvolvementLinkedDomainEvent>(Assert.Single(involvement.DomainEvents));
        Assert.Equal(involvement.Id, linked.InvolvementId);
        Assert.Equal(involvement.Id, linked.AggregateId);
        Assert.Equal(MasterIndexTypes.Name, linked.IndexType);
        Assert.Equal(nameId, linked.IndexEntryId);
        Assert.Equal(AgencyId, linked.AgencyId);
        Assert.Equal(InvolvementOwnerTypes.Incident, linked.OwnerType);
        Assert.Equal(IncidentId, linked.OwnerId);
        Assert.Equal(VictimRoleId, linked.RoleId);
        Assert.Equal(on, linked.InvolvedOn);
        Assert.Equal(UserId, linked.LinkedByUserId);
    }

    [Fact]
    public void LocationInvolvement_PointsAtTheLocationIndex()
    {
        var locationId = Guid.NewGuid();
        var involvement = new LocationInvolvement(
            JurisdictionId, AgencyId, InvolvementOwnerTypes.Arrest, Guid.NewGuid(),
            locationId, Guid.NewGuid(), null, 1, UserId);

        Assert.Equal(MasterIndexTypes.Location, involvement.IndexType);
        Assert.Equal(locationId, involvement.IndexEntryId);
        var linked = Assert.IsType<InvolvementLinkedDomainEvent>(Assert.Single(involvement.DomainEvents));
        Assert.Equal(MasterIndexTypes.Location, linked.IndexType);
        Assert.Equal(locationId, linked.IndexEntryId);
    }

    [Theory]
    [InlineData("Name")]
    [InlineData("Narrative")]
    [InlineData("")]
    public void Constructor_RejectsOwnerTypesThatAreNotReports(string ownerType)
    {
        Assert.Throws<InvalidOperationException>(() => new NameInvolvement(
            JurisdictionId, AgencyId, ownerType, IncidentId, Guid.NewGuid(), VictimRoleId, null, 1, UserId));
    }

    [Fact]
    public void Constructor_RequiresRoleAgencyEntryAndPositiveSequence()
    {
        Assert.Throws<ArgumentException>(() => new NameInvolvement(
            JurisdictionId, AgencyId, InvolvementOwnerTypes.Incident, IncidentId, Guid.NewGuid(), Guid.Empty, null, 1, UserId));
        Assert.Throws<ArgumentException>(() => new NameInvolvement(
            JurisdictionId, Guid.Empty, InvolvementOwnerTypes.Incident, IncidentId, Guid.NewGuid(), VictimRoleId, null, 1, UserId));
        Assert.Throws<InvalidOperationException>(() => new NameInvolvement(
            JurisdictionId, AgencyId, InvolvementOwnerTypes.Incident, IncidentId, Guid.Empty, VictimRoleId, null, 1, UserId));
        Assert.Throws<ArgumentOutOfRangeException>(() => new NameInvolvement(
            JurisdictionId, AgencyId, InvolvementOwnerTypes.Incident, IncidentId, Guid.NewGuid(), VictimRoleId, null, 0, UserId));
    }

    [Fact]
    public void ChangeRole_TakesTheNewSequenceNumber_AndRaisesUpdated()
    {
        var involvement = CreateName();
        involvement.ClearDomainEvents();

        involvement.ChangeRole(WitnessRoleId, sequenceNumber: 3, UserId);

        Assert.Equal(WitnessRoleId, involvement.RoleId);
        Assert.Equal(3, involvement.SequenceNumber);
        var updated = Assert.IsType<InvolvementUpdatedDomainEvent>(Assert.Single(involvement.DomainEvents));
        Assert.Equal(WitnessRoleId, updated.RoleId);
        Assert.Equal(3, updated.SequenceNumber);
        Assert.Equal(UserId, updated.UserId);
    }

    [Fact]
    public void ChangeRole_And_ChangeInvolvedOn_AreNoOpsWhenNothingChanges()
    {
        var on = new DateTime(2026, 10, 5);
        var involvement = CreateName(involvedOn: on);
        involvement.ClearDomainEvents();

        involvement.ChangeRole(VictimRoleId, 7, UserId);
        involvement.ChangeInvolvedOn(on, UserId);

        Assert.Empty(involvement.DomainEvents);
        Assert.Equal(1, involvement.SequenceNumber);
    }

    [Fact]
    public void ChangeInvolvedOn_RaisesUpdated()
    {
        var involvement = CreateName();
        involvement.ClearDomainEvents();
        var on = new DateTime(2026, 9, 9);

        involvement.ChangeInvolvedOn(on, UserId);

        Assert.Equal(on, involvement.InvolvedOn);
        var updated = Assert.IsType<InvolvementUpdatedDomainEvent>(Assert.Single(involvement.DomainEvents));
        Assert.Equal(on, updated.InvolvedOn);
    }

    [Fact]
    public void Unlink_KeepsTheRowAsHistory_AndIsIdempotent()
    {
        var involvement = CreateName();
        involvement.ClearDomainEvents();

        involvement.Unlink(UserId);
        involvement.Unlink(UserId);

        Assert.True(involvement.IsDeleted);
        Assert.Equal(UserId, involvement.UnlinkedByUserId);
        Assert.NotNull(involvement.UnlinkedAtUtc);
        var unlinked = Assert.IsType<InvolvementUnlinkedDomainEvent>(Assert.Single(involvement.DomainEvents));
        Assert.Equal(involvement.NameId, unlinked.IndexEntryId);
        Assert.Equal(IncidentId, unlinked.OwnerId);
    }

    [Fact]
    public void SoftDelete_IsAnUnlink_AndRestoreIsRefused()
    {
        var involvement = CreateName();
        involvement.ClearDomainEvents();

        involvement.SoftDelete(UserId);

        Assert.True(involvement.IsDeleted);
        Assert.IsType<InvolvementUnlinkedDomainEvent>(Assert.Single(involvement.DomainEvents));
        Assert.Throws<InvalidOperationException>(() => involvement.Restore(UserId));
        Assert.True(involvement.IsDeleted);
    }

    [Fact]
    public void Changes_AfterUnlink_AreRefused()
    {
        var involvement = CreateName();
        involvement.Unlink(UserId);

        Assert.Throws<InvalidOperationException>(() => involvement.ChangeRole(WitnessRoleId, 1, UserId));
        Assert.Throws<InvalidOperationException>(() => involvement.ChangeInvolvedOn(DateTime.Today, UserId));
    }

    [Fact]
    public void MasterIndexTypes_MapToTheirRolePicklists()
    {
        Assert.Equal(PicklistTypes.NameInvolvementRole, MasterIndexTypes.RolePicklistType(MasterIndexTypes.Name));
        Assert.Equal(PicklistTypes.LocationInvolvementRole, MasterIndexTypes.RolePicklistType(MasterIndexTypes.Location));
        Assert.Throws<ArgumentOutOfRangeException>(() => MasterIndexTypes.RolePicklistType("Vehicle"));
    }
}
