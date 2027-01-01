using System.Text.Json;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

public sealed class VehicleTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly DateTime Today = new(2026, 11, 26);
    private const string ValidVin = "1HGCM82633A004352";

    private static VehicleDetails Accord(string? vin = ValidVin) => new()
    {
        VinState = vin is null ? VehicleVinStates.Unknown : VehicleVinStates.Known,
        Vin = vin,
        ModelYear = 2003,
        MakeCode = "hond",
        Model = "Accord",
        StyleCode = "4d",
        PrimaryColorCode = "sil",
        VehicleTypeCode = "Automobile"
    };

    private static VehiclePlateDetails Plate(string number = "abc-1234", string? state = "TX", DateTime? from = null) => new()
    {
        Number = number,
        StateCode = state,
        StateUnknown = state is null,
        ExpiryYear = 2027,
        PlateTypeCode = "pc",
        FromDate = from
    };

    [Fact]
    public void Create_NormalisesCodesAndVin_AndIsIdentifiedByTheVin()
    {
        var vehicle = new Vehicle(Jurisdiction, Agency, Accord(" 1hgcm8-2633a004352 "), Today);

        Assert.Equal(ValidVin, vehicle.Vin);
        Assert.Equal("HOND", vehicle.MakeCode);
        Assert.Equal("4D", vehicle.StyleCode);
        Assert.Equal("SIL", vehicle.PrimaryColorCode);
        Assert.Equal("Automobile", vehicle.VehicleTypeCode);
        Assert.Null(vehicle.VinWarnings);
        Assert.True(vehicle.IsIdentified);
        Assert.IsType<VehicleCreatedDomainEvent>(Assert.Single(vehicle.DomainEvents));
    }

    [Fact]
    public void VinWithWrongCheckDigit_IsRefusedWithoutAReason_AndKeptWithOne()
    {
        var details = Accord("1HGCM82643A004352");

        var refused = Assert.Throws<VinWarningsException>(() => new Vehicle(Jurisdiction, Agency, details, Today));
        Assert.Equal([VinWarningCodes.CheckDigit], refused.Warnings);
        Assert.DoesNotContain("1HGCM82643A004352", refused.Message, StringComparison.Ordinal);

        var vehicle = new Vehicle(Jurisdiction, Agency, details, Today, vinOverrideReason: "Read from the title");
        Assert.Equal([VinWarningCodes.CheckDigit], vehicle.GetVinWarnings());
    }

    [Fact]
    public void Update_KeepingAnOverriddenVin_NeedsNoNewReason()
    {
        var vehicle = new Vehicle(Jurisdiction, Agency, Accord("F10GCN12345"), Today, "Pre-1981 truck");

        var changed = vehicle.UpdateDetails(Accord("F10GCN12345") with { Model = "F-100" }, Context(), Today);

        Assert.Equal(["Model"], changed);
        Assert.Equal([VinWarningCodes.Length], vehicle.GetVinWarnings());
    }

    [Fact]
    public void Update_ToAnotherUnusualVin_NeedsAReason()
    {
        var vehicle = new Vehicle(Jurisdiction, Agency, Accord(), Today);

        Assert.Throws<VinWarningsException>(() => vehicle.UpdateDetails(Accord("F10GCN12345"), Context(), Today));
    }

    [Fact]
    public void VinOnlyWhenKnown_AndNotTooLong()
    {
        Assert.Throws<DomainException>(() => new Vehicle(Jurisdiction, Agency, Accord() with { VinState = VehicleVinStates.Unknown }, Today));
        Assert.Throws<DomainException>(() => new Vehicle(Jurisdiction, Agency, Accord(new string('A', 21)), Today, "reason"));
        Assert.Throws<DomainException>(() => new Vehicle(Jurisdiction, Agency, Accord("A123"), Today, "reason"));
    }

    [Fact]
    public void VehicleType_IsOneOfTheFixedTypes()
    {
        Assert.Equal(VehicleTypes.Truck, new Vehicle(Jurisdiction, Agency, Accord() with { VehicleTypeCode = " truck " }, Today).VehicleTypeCode);
        Assert.Throws<DomainException>(() => new Vehicle(Jurisdiction, Agency, Accord() with { VehicleTypeCode = "Hovercraft" }, Today));
    }

    [Fact]
    public void CreatedFrom_IsKept()
    {
        var citationId = Guid.NewGuid();

        var vehicle = new Vehicle(Jurisdiction, Agency, Accord(), Today, createdFrom: new SourceReport("Citation", citationId));

        Assert.Equal("Citation", vehicle.CreatedFromOwnerType);
        Assert.Equal(citationId, vehicle.CreatedFromOwnerId);
    }

    [Fact]
    public void SecondColourNeedsAFirst_AndModelYearIsInRange()
    {
        Assert.Throws<DomainException>(() => new Vehicle(Jurisdiction, Agency,
            Accord() with { PrimaryColorCode = null, SecondaryColorCode = "BLK" }, Today));
        Assert.Throws<DomainException>(() => new Vehicle(Jurisdiction, Agency, Accord() with { ModelYear = 1899 }, Today));
        Assert.Throws<DomainException>(() => new Vehicle(Jurisdiction, Agency,
            Accord() with { ModelYear = DateTime.UtcNow.Year + 2 }, Today));
    }

    [Fact]
    public void WithoutVinOrPlate_IsNotIdentified_UntilAPlateIsRecorded_AndAgainWhenItIsRemoved()
    {
        var vehicle = new Vehicle(Jurisdiction, Agency, Accord(vin: null), Today);
        Assert.False(vehicle.IsIdentified);

        var plate = vehicle.RecordPlate(Plate(), Context(), Agency, Today);
        Assert.True(vehicle.IsIdentified);
        Assert.Equal("ABC1234", plate.Number);
        Assert.Equal("PC", plate.PlateTypeCode);

        vehicle.RemovePlate(plate.Id, Context());
        Assert.False(vehicle.IsIdentified);
        Assert.True(plate.IsRemoved);
        Assert.Empty(vehicle.GetCurrentPlates(_ => TimeZoneInfo.Utc));
    }

    [Fact]
    public void ARemovedPlate_IsVisibleToItsRecordingAgencyOnly()
    {
        var vehicle = new Vehicle(Jurisdiction, Agency, Accord(), Today);
        var other = Guid.NewGuid();
        var plate = vehicle.RecordPlate(Plate(), Context(), Agency, Today);
        Assert.True(plate.IsVisibleTo(Agency));
        Assert.True(plate.IsVisibleTo(other));

        vehicle.RemovePlate(plate.Id, Context());
        Assert.True(plate.IsVisibleTo(Agency));
        Assert.False(plate.IsVisibleTo(other));
    }

    [Fact]
    public void Plate_NeedsAStateOrUnknown()
    {
        var vehicle = new Vehicle(Jurisdiction, Agency, Accord(), Today);

        Assert.Throws<DomainException>(() => vehicle.RecordPlate(Plate() with { StateCode = null, StateUnknown = false }, Context(), Agency, Today));
        Assert.Throws<DomainException>(() => vehicle.RecordPlate(Plate() with { StateUnknown = true }, Context(), Agency, Today));

        var unknown = vehicle.RecordPlate(Plate(state: null), Context(), Agency, Today);
        Assert.Null(unknown.StateCode);
    }

    [Fact]
    public void Plate_RefusesTooLong_FutureDates_AndTheSameCurrentPlateTwice()
    {
        var vehicle = new Vehicle(Jurisdiction, Agency, Accord(), Today);

        Assert.Throws<DomainException>(() => vehicle.RecordPlate(Plate("ABCDEFGHIJK"), Context(), Agency, Today));
        Assert.Throws<DomainException>(() => vehicle.RecordPlate(Plate(from: Today.AddDays(1)), Context(), Agency, Today));

        vehicle.RecordPlate(Plate(), Context(), Agency, Today);
        Assert.Throws<DomainException>(() => vehicle.RecordPlate(Plate("ABC 1234"), Context(), Agency, Today));
    }

    [Fact]
    public void EndedPlate_IsNoLongerCurrent_AndCannotEndBeforeItStarted()
    {
        var vehicle = new Vehicle(Jurisdiction, Agency, Accord(), Today);
        var plate = vehicle.RecordPlate(Plate(from: new DateTime(2025, 1, 1)), Context(), Agency, Today);

        Assert.Throws<DomainException>(() => vehicle.EndPlate(plate.Id, new DateTime(2024, 12, 31), Context(), Today));

        vehicle.EndPlate(plate.Id, new DateTime(2026, 6, 1), Context(), Today);
        Assert.False(plate.IsCurrent);
        Assert.Empty(vehicle.GetCurrentPlates(_ => TimeZoneInfo.Utc));
        Assert.True(vehicle.IsIdentified); // an ended plate still identifies the vehicle

        // Its end date is history: a second end is refused, not written over the first.
        var again = Assert.Throws<DomainException>(() => vehicle.EndPlate(plate.Id, new DateTime(2026, 6, 15), Context(), Today));
        Assert.Equal("vehicle.plate.ended", again.Code);
        Assert.Equal(new DateTime(2026, 6, 1), plate.ToDate);
    }

    [Fact]
    public void APlateWithNoFromDate_CountsFromTheDayItWasRecorded()
    {
        var vehicle = new Vehicle(Jurisdiction, Agency, Accord(), Today);
        vehicle.RecordPlate(Plate("OLD123", from: new DateTime(2020, 1, 1)), Context(), Agency, Today);
        var recent = vehicle.RecordPlate(Plate("NEW456"), Context(), Agency, Today);

        Assert.Equal(recent.Id, vehicle.GetCurrentPlates(_ => TimeZoneInfo.Utc)[0].Id);
    }

    [Fact]
    public void PlateKeepsItsSource()
    {
        var vehicle = new Vehicle(Jurisdiction, Agency, Accord(), Today);
        var citationId = Guid.NewGuid();

        var plate = vehicle.RecordPlate(Plate() with { Source = new SourceReport("Citation", citationId) }, Context(), Agency, Today);

        Assert.Equal(new SourceReport("Citation", citationId), plate.Source);
    }

    [Fact]
    public void UpdateWithNoChange_RaisesNothing()
    {
        var vehicle = new Vehicle(Jurisdiction, Agency, Accord(), Today);
        vehicle.ClearDomainEvents();

        Assert.Empty(vehicle.UpdateDetails(Accord(), Context(), Today));
        Assert.Empty(vehicle.DomainEvents);
    }

    [Fact]
    public void Events_HoldNoVinPlateOrNumber()
    {
        var vehicle = new Vehicle(Jurisdiction, Agency, Accord() with { OwnerAppliedNumber = "TXDL12345678" }, Today);
        var plate = vehicle.RecordPlate(Plate("ZZZ999"), Context(), Agency, Today);
        vehicle.UpdateDetails(Accord("1M8GDM9AXKP042788"), Context(), Today);
        vehicle.EndPlate(plate.Id, Today, Context(), Today);
        vehicle.RemovePlate(plate.Id, Context());

        var payloads = string.Join("\n", vehicle.DomainEvents.Select(e => JsonSerializer.Serialize(e, e.GetType())));
        Assert.DoesNotContain(ValidVin, payloads, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("1M8GDM9AXKP042788", payloads, StringComparison.OrdinalIgnoreCase);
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
