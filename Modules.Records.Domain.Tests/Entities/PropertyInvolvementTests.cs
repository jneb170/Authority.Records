using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

public sealed class PropertyInvolvementTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly Guid Gram = Guid.NewGuid(), Pound = Guid.NewGuid(), Liter = Guid.NewGuid(),
        Plants = Guid.NewGuid(), Lab = Guid.NewGuid(), Cocaine = Guid.NewGuid(), Marijuana = Guid.NewGuid(), Unknown = Guid.NewGuid();

    private static PropertyItem Item(string code = "07") => new(Jurisdiction, Agency, new PropertyItemDetails
    {
        PropertyDescriptionCode = code,
        IsIdentifiable = code != "10",
        SerialNumberState = PropertySerialStates.Unknown
    });

    private static PropertyInvolvement Involvement(PropertyItem item) =>
        new(Jurisdiction, Agency, InvolvementOwnerTypes.Incident, Guid.NewGuid(), item, Guid.NewGuid(), null, 1, 1, User);

    private static PropertyDrugLine Line(string type, decimal? quantity, string measurement)
    {
        var typeId = type switch { "B" => Cocaine, "E" => Marijuana, "U" => Unknown, _ => Guid.NewGuid() };
        var measurementId = measurement switch { "GM" => Gram, "LB" => Pound, "LT" => Liter, "NP" => Plants, "XX" => Lab, _ => Guid.NewGuid() };
        return new PropertyDrugLine(typeId, type, quantity, measurementId, measurement);
    }

    private static void AssertRefused(PropertyInvolvementFacts facts, string code = "10") =>
        Assert.Throws<DomainException>(() => PropertyInvolvement.Validate(facts, code));

    [Fact]
    public void Link_CopiesTheItemAndNumbersIt()
    {
        var item = Item();
        var involvement = Involvement(item);

        Assert.Equal(item.Id, involvement.PropertyItemId);
        Assert.Equal(1, involvement.ItemNumber);
        Assert.Equal("07", involvement.Snapshot!.PropertyDescriptionCode);
        Assert.Single(involvement.DomainEvents.OfType<InvolvementLinkedDomainEvent>());
    }

    [Fact]
    public void UpdateDetails_NamesTheChangedFieldsAndKeepsRemarksOutOfTheEvent()
    {
        var involvement = Involvement(Item());
        var changed = involvement.UpdatePropertyDetails(new PropertyInvolvementFacts
        {
            Value = 1200, Quantity = 1, Remarks = "Screen cracked; found under the porch"
        }, "07", User);

        Assert.Equal([nameof(PropertyInvolvement.Quantity), nameof(PropertyInvolvement.Value), nameof(PropertyInvolvement.Remarks)], changed);
        var updated = Assert.Single(involvement.DomainEvents.OfType<PropertyInvolvementDetailsUpdatedDomainEvent>());
        Assert.DoesNotContain("porch", System.Text.Json.JsonSerializer.Serialize(updated));
        Assert.Empty(involvement.UpdatePropertyDetails(new PropertyInvolvementFacts
        {
            Value = 1200, Quantity = 1, Remarks = "Screen cracked; found under the porch"
        }, "07", User));
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(PropertyInvolvement.ValueMax + 1)]
    public void AValue_IsWholeDollarsFromZeroToNineDigits(long value)
    {
        // An item's DE 16 fits its nine digits and is never negative (FBI error 302); a description's total is RMS-016's.
        AssertRefused(new PropertyInvolvementFacts { Value = value }, "07");
        PropertyInvolvement.Validate(new PropertyInvolvementFacts { Value = 0 }, "07");
        PropertyInvolvement.Validate(new PropertyInvolvementFacts { Value = PropertyInvolvement.ValueMax }, "07");
    }

    [Fact]
    public void AValueAndUnknown_AreNotBoth() =>
        AssertRefused(new PropertyInvolvementFacts { Value = 5, IsValueUnknown = true }, "07");

    [Fact]
    public void AVehicle_IsOneVehicle() =>
        AssertRefused(new PropertyInvolvementFacts { Quantity = 2 }, "03");

    [Fact]
    public void DrugLines_OnlyOnDrugs() =>
        AssertRefused(new PropertyInvolvementFacts { DrugLines = [Line("B", 3.5m, "GM")] }, "07");

    [Fact]
    public void DrugLines_AcceptTheSameDrugInDifferentKindsOfMeasure()
    {
        PropertyInvolvement.Validate(new PropertyInvolvementFacts
        {
            DrugLines = [Line("B", 3.5m, "GM"), Line("B", 0.25m, "LT"), Line("E", 12, "NP"), Line("U", null, "XX")]
        }, "10");
    }

    [Fact]
    public void DrugLines_RefuseTheSameDrugInTheSameKindOfMeasure() =>
        AssertRefused(new PropertyInvolvementFacts { DrugLines = [Line("B", 3.5m, "GM"), Line("B", 1, "LB")] });

    [Fact]
    public void DrugLines_RefuseOverThreeTypes() =>
        AssertRefused(new PropertyInvolvementFacts { DrugLines = [Line("X", 1, "GM")] });

    [Fact]
    public void DrugLines_RefusePlantsForADrugThatIsNotAPlant() =>
        AssertRefused(new PropertyInvolvementFacts { DrugLines = [Line("B", 4, "NP")] });

    [Fact]
    public void DrugLines_SentToTheLab_HaveNoQuantity() =>
        AssertRefused(new PropertyInvolvementFacts { DrugLines = [Line("B", 1, "XX")] });

    [Fact]
    public void DrugLines_NeedAQuantityOtherwise() =>
        AssertRefused(new PropertyInvolvementFacts { DrugLines = [Line("B", null, "GM")] });

    [Fact]
    public void DrugLines_TakeUnknownOnce() =>
        AssertRefused(new PropertyInvolvementFacts { DrugLines = [Line("U", 1, "GM"), Line("U", 1, "LT")] });

    [Fact]
    public void DrugLines_HaveAtMostThreeDecimals() =>
        AssertRefused(new PropertyInvolvementFacts { DrugLines = [Line("B", 0.0001m, "GM")] });

    [Fact]
    public void MovingToAnotherRole_KeepsTheItemNumberFactsAndDrugLines()
    {
        var item = Item("10");
        var involvement = new PropertyInvolvement(Jurisdiction, Agency, InvolvementOwnerTypes.Incident, Guid.NewGuid(), item,
            Guid.NewGuid(), null, 1, 3, User);
        involvement.UpdatePropertyDetails(new PropertyInvolvementFacts
        {
            Value = 40, DrugLines = [Line("B", 3.5m, "GM")]
        }, "10", User);

        var moved = (PropertyInvolvement)involvement.MoveToRole(Guid.NewGuid(), 1, DateTime.UtcNow.Date, User);

        Assert.True(involvement.IsDeleted);
        Assert.Equal(3, moved.ItemNumber);
        Assert.Equal(40, moved.Value);
        Assert.Equal("B", Assert.Single(moved.DrugLines).DrugTypeCode);
        Assert.Equal(moved.Id, moved.DrugLines[0].PropertyInvolvementId);
    }

    [Fact]
    public void TheReportsCopy_KeepsTheWholeDescriptionAndBothNumbersAsMarked()
    {
        var description = new string('d', PropertyItem.DescriptionMaxLength);
        var item = new PropertyItem(Jurisdiction, Agency, new PropertyItemDetails
        {
            PropertyDescriptionCode = "07",
            SerialNumberState = PropertySerialStates.Known,
            SerialNumber = "ab-123 x",
            OwnerAppliedNumber = "tx dl 555",
            Description = description
        });

        var copy = Involvement(item).Snapshot!;

        Assert.Equal(description, copy.Description);
        Assert.Equal("ab-123 x", copy.SerialNumberAsMarked);
        Assert.Equal("tx dl 555", copy.OwnerAppliedNumberAsMarked);
        Assert.Equal("TXDL555", copy.OwnerAppliedNumber);
    }

    [Fact]
    public void UpdateDetails_TakesFactsWithNoDrugLineList()
    {
        var involvement = Involvement(Item());

        var changed = involvement.UpdatePropertyDetails(new PropertyInvolvementFacts { Value = 5, DrugLines = null! }, "07", User);

        Assert.Equal([nameof(PropertyInvolvement.Value)], changed);
        Assert.Empty(involvement.DrugLines);
    }

    [Fact]
    public void AnItemNumber_StartsAtOne() =>
        Assert.Throws<DomainException>(() => new PropertyReportItemNumber(InvolvementOwnerTypes.Incident, Guid.NewGuid(), Guid.NewGuid(), 0));

    [Fact]
    public void RefreshSnapshot_TakesTheItemAsItIsNow()
    {
        var item = Item();
        var involvement = Involvement(item);
        item.UpdateDetails(new PropertyItemDetails
        {
            PropertyDescriptionCode = "07", SerialNumberState = PropertySerialStates.Known, SerialNumber = "ABCD1234"
        }, new TestContext(User));

        involvement.RefreshSnapshot(item, User);

        Assert.Equal("ABCD1234", involvement.Snapshot!.SerialNumber);
        Assert.Throws<DomainException>(() => involvement.RefreshSnapshot(Item(), User));
    }

    [Fact]
    public void TheReportsCopy_OfAnItemNamingAVehicle_TakesTheVehiclesIdentity()
    {
        var vehicle = new Vehicle(Jurisdiction, Agency, new VehicleDetails
        {
            VinState = VehicleVinStates.Known,
            Vin = "1ftew1e56kfa12345",
            ModelYear = 2019,
            MakeCode = "FORD",
            Model = "F-150",
            PrimaryColorCode = "WHI",
            SecondaryColorCode = "BLK",
            OwnerAppliedNumber = "TX-44"
        }, DateTime.UtcNow.Date);
        var item = new PropertyItem(Jurisdiction, Agency, new PropertyItemDetails
        {
            PropertyDescriptionCode = "37", SerialNumberState = PropertySerialStates.Unknown, Description = "Pickup", VehicleId = vehicle.Id
        });

        var involvement = new PropertyInvolvement(Jurisdiction, Agency, InvolvementOwnerTypes.Incident, Guid.NewGuid(), item,
            Guid.NewGuid(), null, 1, 1, User, vehicle);

        var copy = involvement.Snapshot!;
        Assert.Equal(PropertySerialStates.Known, copy.SerialNumberState);
        Assert.Equal("1FTEW1E56KFA12345", copy.SerialNumber);
        Assert.Equal("FORD", copy.Make);
        Assert.Equal("F-150", copy.Model);
        Assert.Equal("WHI/BLK", copy.Color);
        Assert.Equal("TX44", copy.OwnerAppliedNumber);
        Assert.Equal("Pickup", copy.Description);

        Assert.True(copy.TakenFromVehicle);

        // A vehicle the copier cannot see (deleted, or another agency's only) gives nothing: the copy is the item's own.
        involvement.RefreshSnapshot(item, User, vehicle: null);
        Assert.False(involvement.Snapshot!.TakenFromVehicle);
        Assert.Equal(PropertySerialStates.Unknown, involvement.Snapshot.SerialNumberState);
        Assert.Null(involvement.Snapshot.SerialNumber);
        Assert.Null(involvement.Snapshot.Make);
    }

    [Fact]
    public void TheReportsCopy_KeepsTheItemsColour_WhenTheVehicleHasNone_AndAnUnreadVinIsUnknown()
    {
        var vehicle = new Vehicle(Jurisdiction, Agency, new VehicleDetails
        {
            VinState = VehicleVinStates.Unknown, MakeCode = "FORD", Model = "F-150", OwnerAppliedNumber = "TX-44"
        }, DateTime.UtcNow.Date);
        var item = new PropertyItem(Jurisdiction, Agency, new PropertyItemDetails
        {
            PropertyDescriptionCode = "37", SerialNumberState = PropertySerialStates.None, Color = "Primer grey", VehicleId = vehicle.Id
        });

        var copy = ReportPropertySnapshot.Of(item, User, vehicle);

        Assert.True(copy.TakenFromVehicle);
        Assert.Equal("Primer grey", copy.Color);
        Assert.Equal(PropertySerialStates.Unknown, copy.SerialNumberState);
        Assert.Null(copy.SerialNumber);

        // One colour alone is that code, with no separator.
        vehicle.UpdateDetails(new VehicleDetails
        {
            VinState = VehicleVinStates.Unknown, MakeCode = "FORD", Model = "F-150", OwnerAppliedNumber = "TX-44", PrimaryColorCode = "RED"
        }, new TestContext(User), DateTime.UtcNow.Date);
        Assert.Equal("RED", ReportPropertySnapshot.Of(item, User, vehicle).Color);

        // A VIN state of None (no vehicle record holds one today) is copied as None, not Unknown.
        typeof(Vehicle).GetProperty(nameof(Vehicle.VinState))!.SetValue(vehicle, PropertySerialStates.None);
        Assert.Equal(PropertySerialStates.None, ReportPropertySnapshot.Of(item, User, vehicle).SerialNumberState);

        // Not the vehicle the item names: nothing of it is taken.
        var other = new Vehicle(Jurisdiction, Agency, new VehicleDetails { VinState = VehicleVinStates.Unknown, MakeCode = "HOND", OwnerAppliedNumber = "X1" }, DateTime.UtcNow.Date);
        var unrelated = ReportPropertySnapshot.Of(item, User, other);
        Assert.False(unrelated.TakenFromVehicle);
        Assert.Null(unrelated.Make);
        Assert.Equal(PropertySerialStates.None, unrelated.SerialNumberState);
    }

    [Theory]
    [InlineData("7", true)]
    [InlineData("2", true)]
    [InlineData("FOUND", false)]
    [InlineData("1", false)]
    public void OnlyTheSixOfficialRoles_CannotBeSwitchedOff(string value, bool locked)
    {
        var role = new PicklistItem(Jurisdiction, Agency, PicklistTypes.PropertyInvolvementRole, value, value, 1);

        Assert.Equal(locked, role.CannotBeSwitchedOff);
        if (locked)
            Assert.Throws<DomainException>(role.Deactivate);
        else
            role.Deactivate();
    }

    private sealed class TestContext(Guid userId) : Modules.Records.Domain.Abstractions.IModificationContext
    {
        public Guid UserId { get; } = userId;
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
