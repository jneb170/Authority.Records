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

    private static IModificationContext Context(Guid? userId = null) => new TestModificationContext(userId ?? Guid.NewGuid());

    private sealed class TestModificationContext(Guid userId) : IModificationContext
    {
        public Guid UserId { get; } = userId;
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
