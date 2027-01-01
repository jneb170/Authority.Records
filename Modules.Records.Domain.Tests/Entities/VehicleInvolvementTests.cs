using System.Text.Json;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>A vehicle on a report (roadmap 1.9, PR 4): the copy with the plate seen, the facts, numbers and events.</summary>
public sealed class VehicleInvolvementTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly DateTime Today = new(2026, 11, 26);
    private const string Vin = "1HGCM82633A004352";

    private static Vehicle Accord()
    {
        var vehicle = new Vehicle(Jurisdiction, Agency, new VehicleDetails
        {
            VinState = VehicleVinStates.Known,
            Vin = Vin,
            ModelYear = 2003,
            MakeCode = "HOND",
            Model = "Accord",
            StyleCode = "4D",
            PrimaryColorCode = "SIL",
            Features = "Dent in the rear bumper"
        }, Today);
        vehicle.RecordPlate(new VehiclePlateDetails { Number = "ABC1234", StateCode = "TX", ExpiryYear = 2027, PlateTypeCode = "PC" },
            Context(), Agency, Today);
        return vehicle;
    }

    private static IModificationContext Context() => new TestModificationContext(User);

    private static VehicleInvolvement Link(Vehicle vehicle, VehiclePlate? plate, string ownerType = InvolvementOwnerTypes.Incident) =>
        new(Jurisdiction, Agency, ownerType, Guid.NewGuid(), vehicle, plate, Guid.NewGuid(), null, 1, 2, User);

    [Fact]
    public void Link_CopiesTheVehicleAndThePlateSeen_AndRaisesTheLinkedEvent()
    {
        var vehicle = Accord();
        var plate = vehicle.Plates[0];

        var involvement = Link(vehicle, plate);

        Assert.Equal(MasterIndexTypes.Vehicle, involvement.IndexType);
        Assert.Equal(vehicle.Id, involvement.IndexEntryId);
        Assert.Equal(2, involvement.VehicleNumber);
        Assert.Equal(plate.Id, involvement.PlateId);
        var copy = involvement.Snapshot!;
        Assert.Equal(Vin, copy.Vin);
        Assert.Equal("HOND", copy.MakeCode);
        Assert.Equal("Dent in the rear bumper", copy.Features);
        Assert.Equal("ABC1234", copy.PlateNumber);
        Assert.Equal("TX", copy.PlateStateCode);
        Assert.Equal(plate.Id, copy.PlateId);
        Assert.Equal(User, copy.CopiedByUserId);
        Assert.IsType<InvolvementLinkedDomainEvent>(Assert.Single(involvement.DomainEvents));
    }

    [Fact]
    public void ACitation_TakesNoVehicleInvolvement()
    {
        var refused = Assert.Throws<DomainException>(() => Link(Accord(), null, InvolvementOwnerTypes.Citation));
        Assert.Equal("report.vehicle.owner-type", refused.Code);
    }

    [Fact]
    public void ThePlateSeen_MustBeTheVehiclesOwn_AndNotRemoved()
    {
        var vehicle = Accord();
        var other = Accord();
        var anotherVehicles = Assert.Throws<DomainException>(() => Link(vehicle, other.Plates[0]));

        var plate = vehicle.Plates[0];
        vehicle.RemovePlate(plate.Id, Context());
        var removed = Assert.Throws<DomainException>(() => Link(vehicle, plate));
        // One refusal for both, so it never tells a caller that a plate it cannot see was removed (#515).
        Assert.Equal((anotherVehicles.Code, anotherVehicles.Message), (removed.Code, removed.Message));
        Assert.Equal(VehicleInvolvement.PlateRefusal, removed.Message);
    }

    [Fact]
    public void TheCopy_KeepsThePlateSeen_WhenTheVehicleChangesPlates_UntilRefreshed()
    {
        var vehicle = Accord();
        var first = vehicle.Plates[0];
        var involvement = Link(vehicle, first);

        vehicle.EndPlate(first.Id, Today, Context(), Today);
        vehicle.RecordPlate(new VehiclePlateDetails { Number = "XYZ9876", StateCode = "TX", ExpiryYear = 2028 }, Context(), Agency, Today);
        vehicle.UpdateDetails(new VehicleDetails
        {
            VinState = VehicleVinStates.Known, Vin = Vin, ModelYear = 2003, MakeCode = "HOND", Model = "Accord", PrimaryColorCode = "BLU"
        }, Context(), Today);

        Assert.Equal("ABC1234", involvement.Snapshot!.PlateNumber);
        Assert.Equal("SIL", involvement.Snapshot.PrimaryColorCode);

        involvement.ClearDomainEvents();
        involvement.RefreshSnapshot(vehicle, User);
        // The plate seen is still the one seen; the rest of the copy is the vehicle as it is now.
        Assert.Equal("ABC1234", involvement.Snapshot!.PlateNumber);
        Assert.Equal("BLU", involvement.Snapshot.PrimaryColorCode);
        Assert.IsType<ReportVehicleSnapshotRefreshedDomainEvent>(Assert.Single(involvement.DomainEvents));
    }

    [Fact]
    public void UpdateVehicleDetails_ReplacesEveryFact_AndNamesOnlyTheChangedFields()
    {
        var vehicle = Accord();
        var involvement = Link(vehicle, null);
        involvement.ClearDomainEvents();
        var driver = Guid.NewGuid();
        var plate = vehicle.Plates[0];

        var changed = involvement.UpdateVehicleDetails(new VehicleInvolvementFacts
        {
            PlateId = plate.Id, DriverNameId = driver, IsCommercial = true, Damage = "  Front bumper  ", Remarks = "Seen leaving"
        }, plate, User);

        Assert.Equal(["PlateId", "DriverNameId", "IsCommercial", "Damage", "Remarks"], changed);
        Assert.Equal("Front bumper", involvement.Damage);
        Assert.Equal("ABC1234", involvement.Snapshot!.PlateNumber);
        var updated = Assert.IsType<VehicleInvolvementDetailsUpdatedDomainEvent>(Assert.Single(involvement.DomainEvents));
        var json = JsonSerializer.Serialize(updated);
        Assert.DoesNotContain("Front bumper", json);
        Assert.DoesNotContain("Seen leaving", json);
        Assert.DoesNotContain("ABC1234", json);
        Assert.DoesNotContain(driver.ToString(), json);

        // The same facts again change nothing and raise nothing; a save without them clears them.
        involvement.ClearDomainEvents();
        Assert.Empty(involvement.UpdateVehicleDetails(new VehicleInvolvementFacts
        {
            PlateId = plate.Id, DriverNameId = driver, IsCommercial = true, Damage = "Front bumper", Remarks = "Seen leaving"
        }, plate, User));
        Assert.Empty(involvement.DomainEvents);
        involvement.UpdateVehicleDetails(new VehicleInvolvementFacts(), null, User);
        Assert.Null(involvement.DriverNameId);
        Assert.Null(involvement.PlateId);
        Assert.Null(involvement.Snapshot!.PlateNumber);
        Assert.False(involvement.IsCommercial);
    }

    [Fact]
    public void Facts_AreChecked()
    {
        var vehicle = Accord();
        var involvement = Link(vehicle, null);
        Assert.Throws<DomainException>(() => involvement.UpdateVehicleDetails(
            new VehicleInvolvementFacts { Damage = new string('x', VehicleInvolvement.DamageMaxLength + 1) }, null, User));
        Assert.Throws<DomainException>(() => involvement.UpdateVehicleDetails(
            new VehicleInvolvementFacts { Remarks = new string('x', VehicleInvolvement.RemarksMaxLength + 1) }, null, User));
        // The plate given must be the plate the facts name.
        Assert.Throws<DomainException>(() => involvement.UpdateVehicleDetails(new VehicleInvolvementFacts(), vehicle.Plates[0], User));
    }

    [Fact]
    public void ARoleMove_KeepsTheNumberTheCopyAndTheFacts()
    {
        var vehicle = Accord();
        var plate = vehicle.Plates[0];
        var involvement = Link(vehicle, plate);
        var owner = Guid.NewGuid();
        involvement.UpdateVehicleDetails(new VehicleInvolvementFacts
        {
            PlateId = plate.Id, OwnerNameId = owner, CarriesHazardousMaterial = true, Damage = "Scrape"
        }, plate, User);

        var moved = Assert.IsType<VehicleInvolvement>(involvement.MoveToRole(Guid.NewGuid(), 1, null, User));

        Assert.True(involvement.IsDeleted);
        Assert.Equal(involvement.VehicleNumber, moved.VehicleNumber);
        Assert.Equal(plate.Id, moved.PlateId);
        Assert.Equal(owner, moved.OwnerNameId);
        Assert.True(moved.CarriesHazardousMaterial);
        Assert.Equal("Scrape", moved.Damage);
        Assert.Equal("ABC1234", moved.Snapshot!.PlateNumber);
        Assert.NotSame(involvement.Snapshot, moved.Snapshot);
    }

    [Fact]
    public void DriverAndOwnerLinks_MoveFromTheNameTheyPointAt()
    {
        var involvement = Link(Accord(), null);
        var retired = Guid.NewGuid();
        var survivor = Guid.NewGuid();
        involvement.UpdateVehicleDetails(new VehicleInvolvementFacts { DriverNameId = retired, OwnerNameId = retired }, null, User);
        involvement.ClearDomainEvents();

        involvement.MoveDriverLink(retired, survivor, Guid.NewGuid(), null, User);
        involvement.MoveOwnerLink(retired, survivor, Guid.NewGuid(), null, User);

        Assert.Equal(survivor, involvement.DriverNameId);
        Assert.Equal(survivor, involvement.OwnerNameId);
        Assert.Equal([NameLinkRecordTypes.VehicleDriver, NameLinkRecordTypes.VehicleOwner],
            involvement.DomainEvents.OfType<NameLinkMovedDomainEvent>().Select(e => e.RecordType));
        // A stale move is refused.
        Assert.Throws<DomainException>(() => involvement.MoveDriverLink(retired, survivor, null, null, User));
    }

    [Theory]
    [InlineData("Stolen", true)]
    [InlineData(" recovered ", true)]
    [InlineData("Towed", false)]
    [InlineData("SuspectVehicle", false)]
    public void StolenAndRecovered_ArePropertyLosses_NotVehicleRoles(string value, bool loss) =>
        Assert.Equal(loss, VehicleInvolvementRoles.IsPropertyLoss(value));

    [Fact]
    public void TheRoleDefaults_HoldNoPropertyLoss()
    {
        var defaults = PicklistDefaults.For(PicklistTypes.VehicleInvolvementRole);
        Assert.NotEmpty(defaults);
        Assert.DoesNotContain(defaults, d => VehicleInvolvementRoles.IsPropertyLoss(d.Value));
    }

    private sealed class TestModificationContext(Guid userId) : IModificationContext
    {
        public Guid UserId { get; } = userId;
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
