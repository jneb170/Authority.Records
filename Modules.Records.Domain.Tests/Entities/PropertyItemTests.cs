using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

public sealed class PropertyItemTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();

    private static PropertyItemDetails Laptop(string? serial = "c02-xk 1234") => new()
    {
        PropertyDescriptionCode = "07",
        Make = "Apple",
        Model = "MacBook Pro",
        SerialNumberState = serial is null ? PropertySerialStates.Unknown : PropertySerialStates.Known,
        SerialNumber = serial,
        Color = "Silver"
    };

    private static PropertyItemDetails Pistol() => new()
    {
        PropertyDescriptionCode = "13",
        Make = "Glock",
        Model = "19",
        SerialNumberState = PropertySerialStates.Known,
        SerialNumber = "ABC123",
        GunTypeCode = "pi",
        GunMakeCode = "GLC",
        Caliber = "9",
        BarrelLength = 4.02m
    };

    [Fact]
    public void Create_NormalisesTheSerialAndKeepsItAsMarked()
    {
        var item = new PropertyItem(Jurisdiction, Agency, Laptop());

        Assert.Equal("C02XK1234", item.SerialNumber);
        Assert.Equal("c02-xk 1234", item.SerialNumberAsMarked);
        Assert.Equal(PropertySerialStates.Known, item.SerialNumberState);
        Assert.True(item.IsIdentifiable);
        var created = Assert.Single(item.DomainEvents.OfType<PropertyItemCreatedDomainEvent>());
        Assert.Equal(item.Id, created.PropertyItemId);
        Assert.Equal(Jurisdiction, created.JurisdictionId);
    }

    [Theory]
    [InlineData(PropertySerialStates.None)]
    [InlineData(PropertySerialStates.Unknown)]
    public void Create_WithoutAKnownSerial_RefusesANumber(string state)
    {
        var details = Laptop() with { SerialNumberState = state };

        var ex = Assert.Throws<DomainException>(() => new PropertyItem(Jurisdiction, Agency, details));
        Assert.Equal("property.serial", ex.Code);
    }

    [Fact]
    public void Create_KnownSerialWithOnlyPunctuation_IsRefused()
    {
        var ex = Assert.Throws<DomainException>(() => new PropertyItem(Jurisdiction, Agency, Laptop("--- ")));
        Assert.Equal("property.serial", ex.Code);
    }

    [Fact]
    public void Create_RefusesADescriptionThatIsNotANibrsCode()
    {
        var ex = Assert.Throws<DomainException>(() =>
            new PropertyItem(Jurisdiction, Agency, Laptop() with { PropertyDescriptionCode = "99" }));
        Assert.Equal("property.description", ex.Code);
    }

    [Fact]
    public void Create_FirearmFieldsOnAnItemThatIsNotAFirearm_AreRefused()
    {
        var ex = Assert.Throws<DomainException>(() =>
            new PropertyItem(Jurisdiction, Agency, Laptop() with { Caliber = "9" }));
        Assert.Equal("property.firearm", ex.Code);
    }

    [Fact]
    public void Create_Firearm_KeepsItsCodesUpperCaseAndBarrelToATenth()
    {
        var item = new PropertyItem(Jurisdiction, Agency, Pistol());

        Assert.True(item.IsFirearm);
        Assert.Equal("PI", item.GunTypeCode);
        Assert.Equal(4.0m, item.BarrelLength);
    }

    [Theory]
    [InlineData("9mm")]
    [InlineData(".45")]
    public void Create_CaliberNotInDigits_IsRefused(string caliber)
    {
        var ex = Assert.Throws<DomainException>(() =>
            new PropertyItem(Jurisdiction, Agency, Pistol() with { Caliber = caliber }));
        Assert.Equal("property.firearm", ex.Code);
    }

    [Fact]
    public void Create_GunWithUnknownSerial_IsAccepted()
    {
        // NCIC needs a serial to enter a gun; the RMS records what a witness saw.
        var item = new PropertyItem(Jurisdiction, Agency,
            Pistol() with { SerialNumberState = PropertySerialStates.Unknown, SerialNumber = null });

        Assert.Null(item.SerialNumber);
    }

    [Fact]
    public void Create_NotIdentifiableWithANumber_IsRefused()
    {
        var ex = Assert.Throws<DomainException>(() =>
            new PropertyItem(Jurisdiction, Agency, Laptop() with { IsIdentifiable = false }));
        Assert.Equal("property.identifiable", ex.Code);

        ex = Assert.Throws<DomainException>(() => new PropertyItem(Jurisdiction, Agency,
            Laptop(serial: null) with { IsIdentifiable = false, OwnerAppliedNumber = "TX DL 1234" }));
        Assert.Equal("property.identifiable", ex.Code);
    }

    [Fact]
    public void Create_Cash_CanBeNotIdentifiable()
    {
        var item = new PropertyItem(Jurisdiction, Agency, new PropertyItemDetails
        {
            PropertyDescriptionCode = "20",
            IsIdentifiable = false,
            SerialNumberState = PropertySerialStates.None
        });

        Assert.False(item.IsIdentifiable);
    }

    [Fact]
    public void UpdateDetails_NamesTheChangedFieldsAndNoValues()
    {
        var item = new PropertyItem(Jurisdiction, Agency, Laptop());
        item.ClearDomainEvents();

        var changed = item.UpdateDetails(Laptop("C02XK9999") with { Color = "Space Grey" }, Context());

        Assert.Equal([nameof(PropertyItem.SerialNumber), nameof(PropertyItem.Color)], changed);
        var updated = Assert.Single(item.DomainEvents.OfType<PropertyItemDetailsUpdatedDomainEvent>());
        Assert.Equal(changed, updated.ChangedFields);
        Assert.Equal("C02XK9999", item.SerialNumber);
    }

    [Fact]
    public void UpdateDetails_NothingChanged_RaisesNothing()
    {
        var item = new PropertyItem(Jurisdiction, Agency, Laptop());
        item.ClearDomainEvents();

        var changed = item.UpdateDetails(Laptop(), Context());

        Assert.Empty(changed);
        Assert.Empty(item.DomainEvents);
    }

    [Fact]
    public void UpdateDetails_LockedByAnotherUser_IsRefused()
    {
        var item = new PropertyItem(Jurisdiction, Agency, Laptop());
        item.AcquireLock(Context(Guid.NewGuid()), TimeSpan.FromMinutes(15), Agency);

        Assert.ThrowsAny<Exception>(() => item.UpdateDetails(Laptop() with { Color = "Gold" }, Context()));
    }

    [Fact]
    public void AcquireAndReleaseLock_TrackTheLockingAgency()
    {
        var item = new PropertyItem(Jurisdiction, Agency, Laptop());
        var user = Guid.NewGuid();

        item.AcquireLock(Context(user), TimeSpan.FromMinutes(15), Agency);
        Assert.Equal(Agency, item.LockedByAgencyId);

        item.ReleaseLock(Context(user));
        Assert.Null(item.LockedByAgencyId);
    }

    [Fact]
    public void SoftDeleteAndRestore_RaiseTheirEvents()
    {
        var item = new PropertyItem(Jurisdiction, Agency, Laptop());
        var user = Guid.NewGuid();

        item.SoftDelete(user);
        Assert.True(item.IsDeleted);
        Assert.Single(item.DomainEvents.OfType<PropertyItemSoftDeletedDomainEvent>());

        item.Restore(user);
        Assert.False(item.IsDeleted);
        Assert.Single(item.DomainEvents.OfType<PropertyItemRestoredDomainEvent>());
    }

    [Fact]
    public void Events_CarryNoSerialOrOwnerAppliedNumber()
    {
        var item = new PropertyItem(Jurisdiction, Agency, Laptop() with { OwnerAppliedNumber = "TXDL12345678" });
        item.UpdateDetails(Laptop("ZZZ999") with { OwnerAppliedNumber = "TXDL87654321" }, Context());

        var payloads = string.Join("|", item.DomainEvents.Select(e => System.Text.Json.JsonSerializer.Serialize(e, e.GetType())));
        Assert.DoesNotContain("C02XK1234", payloads, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ZZZ999", payloads, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("TXDL", payloads, StringComparison.OrdinalIgnoreCase);
    }

    // Roadmap 1.9 D24: a vehicle-coded item names its vehicle record, which holds the vehicle's identity.

    private static PropertyItemDetails Truck(Guid? vehicleId) => new()
    {
        PropertyDescriptionCode = "37",
        SerialNumberState = PropertySerialStates.Unknown,
        Description = "White pickup",
        VehicleId = vehicleId
    };

    /// <summary>An item entered before D24: a vehicle with its VIN in the serial (no constructor makes one now).</summary>
    private static PropertyItem PreD24Truck(string vin = "1FTEW1E56KFA12345")
    {
        var item = new PropertyItem(Jurisdiction, Agency, Laptop(vin));
        typeof(PropertyItem).GetProperty(nameof(PropertyItem.PropertyDescriptionCode))!.SetValue(item, "37");
        return item;
    }

    [Fact]
    public void AVehicleCodedItem_NamesItsVehicle()
    {
        var vehicleId = Guid.NewGuid();
        var item = new PropertyItem(Jurisdiction, Agency, Truck(vehicleId));

        Assert.Equal(vehicleId, item.VehicleId);
        Assert.Null(item.SerialNumber);
    }

    [Theory]
    [InlineData("07")]
    [InlineData("13")]
    [InlineData("38")]
    public void OnlyAVehicleCodedItem_MayNameAVehicle(string code)
    {
        var ex = Assert.Throws<DomainException>(() =>
            new PropertyItem(Jurisdiction, Agency, Truck(Guid.NewGuid()) with { PropertyDescriptionCode = code }));
        Assert.Equal("property.vehicle", ex.Code);
    }

    [Fact]
    public void AnItemNamingAVehicle_CarriesNoVinOwnerAppliedNumberMakeOrModelOfItsOwn()
    {
        var truck = Truck(Guid.NewGuid());
        Assert.Equal("property.serial", Assert.Throws<DomainException>(() => new PropertyItem(Jurisdiction, Agency,
            truck with { SerialNumberState = PropertySerialStates.Known, SerialNumber = "1FTEW1E56KFA12345" })).Code);
        Assert.Equal("property.owner-applied-number", Assert.Throws<DomainException>(() =>
            new PropertyItem(Jurisdiction, Agency, truck with { OwnerAppliedNumber = "TX123" })).Code);
        Assert.Equal("property.make", Assert.Throws<DomainException>(() =>
            new PropertyItem(Jurisdiction, Agency, truck with { Make = "Ford" })).Code);
        Assert.Equal("property.model", Assert.Throws<DomainException>(() =>
            new PropertyItem(Jurisdiction, Agency, truck with { Model = "F-150" })).Code);

        // None is as good as unknown: a serial state, not a serial.
        Assert.NotNull(new PropertyItem(Jurisdiction, Agency, truck with { SerialNumberState = PropertySerialStates.None }));
    }

    [Fact]
    public void WhileItNamesAVehicle_TheDescriptionStaysAVehicleCode_AndUnnamingFreesIt()
    {
        var item = new PropertyItem(Jurisdiction, Agency, Truck(Guid.NewGuid()));

        Assert.Equal("property.vehicle", Assert.Throws<DomainException>(() =>
            item.UpdateDetails(Truck(item.VehicleId) with { PropertyDescriptionCode = "38" }, Context())).Code);
        // Another vehicle code is fine (a pickup recorded as a bus, corrected).
        Assert.Contains(nameof(PropertyItem.PropertyDescriptionCode),
            item.UpdateDetails(Truck(item.VehicleId) with { PropertyDescriptionCode = "05" }, Context()));

        var changed = item.UpdateDetails(Truck(null) with { PropertyDescriptionCode = "38" }, Context());
        Assert.Contains(nameof(PropertyItem.VehicleId), changed);
        Assert.Null(item.VehicleId);
    }

    [Fact]
    public void NamingOrUnnamingAVehicle_IsAMatchField()
    {
        var item = new PropertyItem(Jurisdiction, Agency, Truck(null));
        var changed = item.UpdateDetails(Truck(Guid.NewGuid()), Context());

        Assert.Equal([nameof(PropertyItem.VehicleId)], changed);
        Assert.Contains(nameof(PropertyItem.VehicleId), PropertyItem.MatchFields);
    }

    [Theory]
    [InlineData("1FTEW1E56KFA12345")] // a conforming VIN
    [InlineData("HIN12345")]          // a hull number, which the vehicle index takes as a VIN
    [InlineData("A1")]
    public void ANewVehicleCodedItem_WithoutAVehicle_TakesNoSerial(string serial)
    {
        var ex = Assert.Throws<DomainException>(() => new PropertyItem(Jurisdiction, Agency,
            Truck(null) with { SerialNumberState = PropertySerialStates.Known, SerialNumber = serial }));
        Assert.Equal("property.serial", ex.Code);
    }

    [Fact]
    public void AnItemThatBecomesAVehicle_TakesNoSerialEither()
    {
        var item = new PropertyItem(Jurisdiction, Agency, Laptop());

        var ex = Assert.Throws<DomainException>(() => item.UpdateDetails(Laptop() with { PropertyDescriptionCode = "05" }, Context()));
        Assert.Equal("property.serial", ex.Code);
    }

    [Fact]
    public void AnItemEnteredBeforeD24_KeepsItsSerial_ButCannotTakeANewOne()
    {
        var item = PreD24Truck();

        // A save that leaves the serial as it was (even as marked differently) is not refused for it.
        var changed = item.UpdateDetails(Laptop("1FTEW-1E56K-FA12345") with { PropertyDescriptionCode = "37", Color = "White" }, Context());
        Assert.Contains(nameof(PropertyItem.Color), changed);
        Assert.Equal("1FTEW1E56KFA12345", item.SerialNumber);

        Assert.Equal("property.serial", Assert.Throws<DomainException>(() =>
            item.UpdateDetails(Laptop("1FTEW1E56KFA99999") with { PropertyDescriptionCode = "37" }, Context())).Code);

        // Moving the VIN to its vehicle record: name the vehicle and clear the serial, make and model.
        item.UpdateDetails(Truck(Guid.NewGuid()), Context());
        Assert.Null(item.SerialNumber);
        Assert.NotNull(item.VehicleId);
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
