using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.ReadModels;

/// <summary>
/// The vehicle index's list and search row (roadmap 1.9). Jurisdiction-scoped; the D1 agency rule for
/// unidentified vehicles is a query filter on this table as on the aggregate. Copied from
/// <see cref="Vehicle"/> whole on every event (<see cref="Refresh"/>), so a replayed event cannot
/// leave it behind the aggregate. Holds the normalised VIN and its look-alike key that matching
/// narrows on, the newest current plate for lists, and codes rather than picklist ids, because the
/// index is shared by agencies whose picklists are their own. Plate searches read
/// <see cref="VehiclePlate"/> rows, which hold every plate a vehicle has had.
/// </summary>
public sealed class VehicleReadModel
{
    public Guid Id { get; private set; }
    public long RecordNumber { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public string VinState { get; private set; } = VehicleVinStates.Unknown;
    public string? Vin { get; private set; }
    public string? VinLookAlikeKey { get; private set; }
    public string? VinWarnings { get; private set; }
    public bool IsIdentified { get; private set; }
    public int? ModelYear { get; private set; }
    public string? MakeCode { get; private set; }
    public string? ModelCode { get; private set; }
    public string? Model { get; private set; }
    public string? StyleCode { get; private set; }
    public string? PrimaryColorCode { get; private set; }
    public string? SecondaryColorCode { get; private set; }
    public string? VehicleTypeCode { get; private set; }
    public string? OwnerAppliedNumber { get; private set; }
    public string? CurrentPlateNumber { get; private set; }
    public string? CurrentPlateStateCode { get; private set; }
    public bool IsLocked { get; private set; }
    public Guid? LockedByUserId { get; private set; }
    public Guid CreatedBy { get; private set; }
    public Guid? ModifiedBy { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private VehicleReadModel() { } // EF Core materialization

    public static VehicleReadModel From(Vehicle vehicle, Func<Guid, TimeZoneInfo> zoneOf)
    {
        var readModel = new VehicleReadModel { Id = vehicle.Id };
        readModel.Refresh(vehicle, zoneOf);
        return readModel;
    }

    /// <summary>Copies the aggregate as it is now. Idempotent. The vehicle's plates must be loaded.</summary>
    public void Refresh(Vehicle vehicle, Func<Guid, TimeZoneInfo> zoneOf)
    {
        RecordNumber = vehicle.RecordNumber;
        JurisdictionId = vehicle.JurisdictionId;
        AgencyId = vehicle.AgencyId;
        VinState = vehicle.VinState;
        Vin = vehicle.Vin;
        VinLookAlikeKey = VehicleNumbers.LookAlikeKey(vehicle.Vin);
        VinWarnings = vehicle.VinWarnings;
        IsIdentified = vehicle.IsIdentified;
        ModelYear = vehicle.ModelYear;
        MakeCode = vehicle.MakeCode;
        ModelCode = vehicle.ModelCode;
        Model = vehicle.Model;
        StyleCode = vehicle.StyleCode;
        PrimaryColorCode = vehicle.PrimaryColorCode;
        SecondaryColorCode = vehicle.SecondaryColorCode;
        VehicleTypeCode = vehicle.VehicleTypeCode;
        OwnerAppliedNumber = vehicle.OwnerAppliedNumber;
        var plate = vehicle.GetCurrentPlates(zoneOf).FirstOrDefault();
        CurrentPlateNumber = plate?.Number;
        CurrentPlateStateCode = plate?.StateCode;
        IsLocked = vehicle.LockedByUserId is not null;
        LockedByUserId = vehicle.LockedByUserId;
        CreatedBy = vehicle.CreatedBy;
        ModifiedBy = vehicle.ModifiedBy;
        CreatedAtUtc = vehicle.CreatedAt;
        UpdatedAtUtc = vehicle.ModifiedAt ?? vehicle.CreatedAt;
    }
}
