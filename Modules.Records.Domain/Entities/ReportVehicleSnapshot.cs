using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// The report's copy of a vehicle as it was described when it was put on the report, with the plate seen (roadmap 1.9,
/// D12). A later correction to the shared vehicle, or a new plate on it, does not change what a closed report says; while
/// the report is open the copy can be refreshed from the vehicle. Codes, not picklist ids, as on the vehicle.
/// </summary>
public sealed class ReportVehicleSnapshot
{
    public string VinState { get; private set; } = VehicleVinStates.Unknown;
    public string? Vin { get; private set; }

    /// <summary>The VIN warnings the vehicle carried, accepted by override (<see cref="VinWarningCodes"/>), comma separated.</summary>
    public string? VinWarnings { get; private set; }

    public int? ModelYear { get; private set; }
    public string? MakeCode { get; private set; }
    public string? ModelCode { get; private set; }
    public string? Model { get; private set; }
    public string? StyleCode { get; private set; }
    public string? PrimaryColorCode { get; private set; }
    public string? SecondaryColorCode { get; private set; }
    public string? VehicleTypeCode { get; private set; }
    public string? OwnerAppliedNumber { get; private set; }
    public string? OwnerAppliedNumberAsMarked { get; private set; }

    /// <summary>The vehicle's features, whole: a closed report keeps this copy for good.</summary>
    public string? Features { get; private set; }

    /// <summary>The plate row seen on this report, when one was; the plate's fields below are its copy.</summary>
    public Guid? PlateId { get; private set; }
    public string? PlateNumber { get; private set; }

    /// <summary>The plate's state (postal code); null with a plate means the state was unknown.</summary>
    public string? PlateStateCode { get; private set; }
    public int? PlateExpiryYear { get; private set; }
    public bool PlateIsNonExpiring { get; private set; }
    public string? PlateTypeCode { get; private set; }

    /// <summary>The vehicle's record number when the copy was taken.</summary>
    public long SourceRecordNumber { get; private set; }
    public DateTime CopiedAtUtc { get; private set; }
    public Guid CopiedByUserId { get; private set; }

    private ReportVehicleSnapshot() { } // EF Core

    /// <summary>
    /// The copy of <paramref name="vehicle"/> as it is now, with <paramref name="plate"/> as the plate seen (null when no
    /// plate was seen). The plate must be one of the vehicle's.
    /// </summary>
    public static ReportVehicleSnapshot Of(Vehicle vehicle, VehiclePlate? plate, Guid userId)
    {
        ArgumentNullException.ThrowIfNull(vehicle);
        if (plate is not null && plate.VehicleId != vehicle.Id)
            throw new ArgumentException("The plate seen must be one of the vehicle's plates.", nameof(plate));

        var snapshot = new ReportVehicleSnapshot
        {
            VinState = vehicle.VinState,
            Vin = vehicle.Vin,
            VinWarnings = vehicle.VinWarnings,
            ModelYear = vehicle.ModelYear,
            MakeCode = vehicle.MakeCode,
            ModelCode = vehicle.ModelCode,
            Model = vehicle.Model,
            StyleCode = vehicle.StyleCode,
            PrimaryColorCode = vehicle.PrimaryColorCode,
            SecondaryColorCode = vehicle.SecondaryColorCode,
            VehicleTypeCode = vehicle.VehicleTypeCode,
            OwnerAppliedNumber = vehicle.OwnerAppliedNumber,
            OwnerAppliedNumberAsMarked = vehicle.OwnerAppliedNumberAsMarked,
            Features = vehicle.Features,
            SourceRecordNumber = vehicle.RecordNumber,
            CopiedAtUtc = DateTime.UtcNow,
            CopiedByUserId = userId
        };
        snapshot.TakePlate(plate);
        return snapshot;
    }

    /// <summary>A copy with another plate seen, the rest as it was.</summary>
    public ReportVehicleSnapshot WithPlate(VehiclePlate? plate)
    {
        var copy = Copy();
        copy.TakePlate(plate);
        return copy;
    }

    private void TakePlate(VehiclePlate? plate)
    {
        PlateId = plate?.Id;
        PlateNumber = plate?.Number;
        PlateStateCode = plate?.StateCode;
        PlateExpiryYear = plate?.ExpiryYear;
        PlateIsNonExpiring = plate?.IsNonExpiring ?? false;
        PlateTypeCode = plate?.PlateTypeCode;
    }

    public ReportVehicleSnapshot Copy() => (ReportVehicleSnapshot)MemberwiseClone();
}
