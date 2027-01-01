using System.Text.Json;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>Person links on a vehicle (roadmap 1.9, D5) and its status entries (D6, D7, D8).</summary>
public sealed class VehicleOwnersAndStatusTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly DateTime Today = new(2026, 11, 26);

    private static Vehicle Accord() => new(Jurisdiction, Agency, new VehicleDetails
    {
        VinState = VehicleVinStates.Known,
        Vin = "1HGCM82633A004352",
        MakeCode = "HOND",
        ModelYear = 2003
    }, Today);

    private static VehiclePersonLinkDetails Owner(Guid nameId, string role = VehiclePersonRoles.RegisteredOwner) => new()
    {
        NameId = nameId,
        Role = role,
        Basis = VehiclePersonBases.Registration,
        FromDate = Today.AddYears(-2),
        Source = new SourceReport(InvolvementOwnerTypes.Incident, Guid.NewGuid())
    };

    [Fact]
    public void LinkPerson_NormalisesRoleAndBasis_AndRaisesAnEventWithIdsOnly()
    {
        var vehicle = Accord();
        vehicle.ClearDomainEvents();
        var nameId = Guid.NewGuid();

        var link = vehicle.LinkPerson(Owner(nameId) with { Role = "registeredowner", Basis = "registration" }, Context(), Agency, Today);

        Assert.Equal(VehiclePersonRoles.RegisteredOwner, link.Role);
        Assert.Equal(VehiclePersonBases.Registration, link.Basis);
        Assert.True(link.IsCurrent);
        Assert.Equal(Agency, link.RecordedByAgencyId);
        var raised = Assert.IsType<VehiclePersonLinkedDomainEvent>(Assert.Single(vehicle.DomainEvents));
        Assert.Equal(nameId, raised.NameId);
        // The source report never travels in an event (D20).
        Assert.DoesNotContain(link.SourceOwnerId!.Value.ToString(), JsonSerializer.Serialize<object>(raised));
    }

    [Fact]
    public void OnePersonOnceInARole_WhileCurrent_ButAgainAfterTheLinkEnded_OrInAnotherRole()
    {
        var vehicle = Accord();
        var nameId = Guid.NewGuid();
        var first = vehicle.LinkPerson(Owner(nameId), Context(), Agency, Today);

        Assert.Equal("vehicle.person.duplicate",
            Assert.Throws<DomainException>(() => vehicle.LinkPerson(Owner(nameId), Context(), Agency, Today)).Code);
        vehicle.LinkPerson(Owner(nameId, VehiclePersonRoles.KnownUser), Context(), Agency, Today);

        vehicle.EndPersonLink(first.Id, Today, Context(), Today);
        vehicle.LinkPerson(Owner(nameId), Context(), Agency, Today);
        Assert.Equal(3, vehicle.PersonLinks.Count);
    }

    [Fact]
    public void RolesAndBasesAreFixed_AndDatesAreChecked()
    {
        var vehicle = Accord();
        var nameId = Guid.NewGuid();

        Assert.Equal("vehicle.person.role",
            Assert.Throws<DomainException>(() => vehicle.LinkPerson(Owner(nameId, "Driver"), Context(), Agency, Today)).Code);
        Assert.Equal("vehicle.person.basis",
            Assert.Throws<DomainException>(() => vehicle.LinkPerson(Owner(nameId) with { Basis = "Rumour" }, Context(), Agency, Today)).Code);
        Assert.Equal("vehicle.person.dates",
            Assert.Throws<DomainException>(() => vehicle.LinkPerson(Owner(nameId) with { FromDate = Today.AddDays(1) }, Context(), Agency, Today)).Code);
        Assert.Equal("vehicle.person.dates",
            Assert.Throws<DomainException>(() => vehicle.LinkPerson(Owner(nameId) with { ToDate = Today.AddYears(-3) }, Context(), Agency, Today)).Code);
        Assert.Equal("vehicle.person.name",
            Assert.Throws<DomainException>(() => vehicle.LinkPerson(Owner(Guid.Empty), Context(), Agency, Today)).Code);
    }

    [Fact]
    public void AnEndDateIsNeverRewritten_AndARemovedLinkIsKept()
    {
        var vehicle = Accord();
        var link = vehicle.LinkPerson(Owner(Guid.NewGuid()), Context(), Agency, Today);

        vehicle.EndPersonLink(link.Id, Today.AddDays(-1), Context(), Today);
        Assert.Equal("vehicle.person.ended",
            Assert.Throws<DomainException>(() => vehicle.EndPersonLink(link.Id, Today, Context(), Today)).Code);

        vehicle.RemovePersonLink(link.Id, Context());
        Assert.True(link.IsRemoved);
        Assert.False(link.IsCurrent);
        Assert.Single(vehicle.PersonLinks);
        Assert.Equal("vehicle.person.removed",
            Assert.Throws<DomainException>(() => vehicle.EndPersonLink(link.Id, Today, Context(), Today)).Code);
    }

    [Fact]
    public void ALinkMovesBetweenNames_OnlyFromTheNameItHolds()
    {
        var vehicle = Accord();
        var retired = Guid.NewGuid();
        var survivor = Guid.NewGuid();
        var link = vehicle.LinkPerson(Owner(retired), Context(), Agency, Today);
        vehicle.ClearDomainEvents();
        var mergeId = Guid.NewGuid();

        Assert.Throws<DomainException>(() => vehicle.MovePersonLink(link.Id, survivor, retired, mergeId, Guid.NewGuid()));
        vehicle.MovePersonLink(link.Id, retired, survivor, mergeId, Guid.NewGuid());

        Assert.Equal(survivor, link.NameId);
        var moved = Assert.IsType<VehiclePersonLinkMovedDomainEvent>(Assert.Single(vehicle.DomainEvents));
        Assert.Equal(mergeId, moved.MergeId);
        Assert.False(vehicle.HasCurrentPersonLink(survivor, VehiclePersonRoles.RegisteredOwner, link.Id));
        Assert.True(vehicle.HasCurrentPersonLink(survivor, VehiclePersonRoles.RegisteredOwner, Guid.Empty));
    }

    [Fact]
    public void PersonLinks_NeverMakeAVehicleIdentified()
    {
        var vehicle = new Vehicle(Jurisdiction, Agency, new VehicleDetails { MakeCode = "HOND" }, Today);
        vehicle.LinkPerson(Owner(Guid.NewGuid()), Context(), Agency, Today);
        Assert.False(vehicle.IsIdentified);
    }

    [Fact]
    public void AStatusEntry_IsDated_NeverAfterToday_AndItsEventsCarryNoRemarks_OnlyARemovalsReason()
    {
        var statusId = Guid.NewGuid();
        var source = new SourceReport(InvolvementOwnerTypes.Incident, Guid.NewGuid());

        var entry = new VehicleStatusEntry(Jurisdiction, Agency, Guid.NewGuid(), statusId, Today.AddHours(15), source,
            "  Taken from the driveway overnight  ", Guid.NewGuid(), Today);
        Assert.Equal(Today, entry.EffectiveDate);
        Assert.Equal("Taken from the driveway overnight", entry.Remarks);
        Assert.False(entry.IsRemoved);

        entry.Remove("Entered on the wrong vehicle", Guid.NewGuid());
        Assert.True(entry.IsRemoved);
        Assert.Equal("vehicle.status.removed", Assert.Throws<DomainException>(() => entry.Remove("again", Guid.NewGuid())).Code);

        var events = string.Join("\n", entry.DomainEvents.Select(e => JsonSerializer.Serialize<object>(e)));
        Assert.Equal(2, entry.DomainEvents.Count);
        Assert.DoesNotContain("driveway", events);
        Assert.DoesNotContain(source.OwnerId.ToString(), events);
        // The removal carries its reason, as a void does, for the agency's audit trail.
        Assert.Equal("Entered on the wrong vehicle", Assert.IsType<VehicleStatusRemovedDomainEvent>(entry.DomainEvents.Last()).Reason);

        Assert.Equal("vehicle.status.date", Assert.Throws<DomainException>(() => new VehicleStatusEntry(
            Jurisdiction, Agency, Guid.NewGuid(), statusId, Today.AddDays(1), null, null, Guid.NewGuid(), Today)).Code);
        Assert.Equal("vehicle.status.reason", Assert.Throws<DomainException>(() => new VehicleStatusEntry(
            Jurisdiction, Agency, Guid.NewGuid(), statusId, Today, null, null, Guid.NewGuid(), Today).Remove(" ", Guid.NewGuid())).Code);
        Assert.Throws<DomainException>(() => entry.SoftDelete(Guid.NewGuid()));
    }

    [Fact]
    public void TheStatusSettings_ParseTheStandardValues_AndTheDefaultsMatchThePicklists()
    {
        Assert.True(VehicleStatusValues.TryParse(" released , impounded ", out var values, out _));
        Assert.Equal([VehicleStatusValues.Impounded, VehicleStatusValues.Released], values);
        Assert.True(VehicleStatusValues.TryParse("None", out var none, out _));
        Assert.Empty(none);
        Assert.False(VehicleStatusValues.TryParse("Seized", out _, out _));
        Assert.Equal(VehicleStatusValues.SupervisedDefault, VehicleStatusValues.FromSetting("garbage", VehicleStatusValues.SupervisedDefault));

        // The settings name the picklist's default values, and the person roles are exactly the picklist's defaults.
        Assert.Equal(VehicleStatusValues.All, PicklistDefaults.For(PicklistTypes.VehicleStatus).Select(d => d.Value));
        Assert.Equal(VehiclePersonRoles.All, PicklistDefaults.For(PicklistTypes.VehiclePersonRole).Select(d => d.Value));
    }

    private static IModificationContext Context(Guid? userId = null) => new TestModificationContext(userId ?? Guid.NewGuid());

    private sealed class TestModificationContext(Guid userId) : IModificationContext
    {
        public Guid UserId { get; } = userId;
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
