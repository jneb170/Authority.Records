using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.ReadModels;

/// <summary>
/// The property index's list and search row (roadmap 1.10). Jurisdiction-scoped; the D6 agency rule
/// for items that cannot be told apart is a query filter on this table as on the aggregate. Copied
/// from <see cref="PropertyItem"/> whole on every event (<see cref="Refresh"/>), so a replayed event
/// cannot leave it behind the aggregate. Holds the normalised numbers and the look-alike key that
/// matching narrows on, and codes rather than picklist ids, because the index is shared by agencies
/// whose picklists are their own.
/// </summary>
public sealed class PropertyItemReadModel
{
    public Guid Id { get; private set; }
    public long RecordNumber { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public string PropertyDescriptionCode { get; private set; } = string.Empty;
    public bool IsIdentifiable { get; private set; }
    public string? ArticleTypeCode { get; private set; }
    public string? Make { get; private set; }

    /// <summary>The make normalised for comparing (letters and digits, upper case).</summary>
    public string? MakeKey { get; private set; }
    public string? Model { get; private set; }
    public string SerialNumberState { get; private set; } = PropertySerialStates.Unknown;
    public string? SerialNumber { get; private set; }
    public string? SerialNumberAsMarked { get; private set; }
    public string? SerialLookAlikeKey { get; private set; }
    public string? OwnerAppliedNumber { get; private set; }
    public string? GunTypeCode { get; private set; }
    public string? GunMakeCode { get; private set; }
    public string? Caliber { get; private set; }
    public string? Color { get; private set; }
    public string? Description { get; private set; }

    /// <summary>The vehicle index record the item is (roadmap 1.9 D24); such an item is never a match candidate.</summary>
    public Guid? VehicleId { get; private set; }
    public bool IsLocked { get; private set; }
    public Guid? LockedByUserId { get; private set; }
    public Guid CreatedBy { get; private set; }
    public Guid? ModifiedBy { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private PropertyItemReadModel() { } // EF Core materialization

    public static PropertyItemReadModel From(PropertyItem item)
    {
        var readModel = new PropertyItemReadModel { Id = item.Id };
        readModel.Refresh(item);
        return readModel;
    }

    /// <summary>Copies the aggregate as it is now. Idempotent.</summary>
    public void Refresh(PropertyItem item)
    {
        RecordNumber = item.RecordNumber;
        JurisdictionId = item.JurisdictionId;
        AgencyId = item.AgencyId;
        PropertyDescriptionCode = item.PropertyDescriptionCode;
        IsIdentifiable = item.IsIdentifiable;
        ArticleTypeCode = item.ArticleTypeCode;
        Make = item.Make;
        MakeKey = PropertyNumbers.NormalizeMake(item.Make);
        Model = item.Model;
        SerialNumberState = item.SerialNumberState;
        SerialNumber = item.SerialNumber;
        SerialNumberAsMarked = item.SerialNumberAsMarked;
        SerialLookAlikeKey = PropertyNumbers.LookAlikeKey(item.SerialNumber);
        OwnerAppliedNumber = item.OwnerAppliedNumber;
        GunTypeCode = item.GunTypeCode;
        GunMakeCode = item.GunMakeCode;
        Caliber = item.Caliber;
        Color = item.Color;
        Description = item.Description;
        VehicleId = item.VehicleId;
        IsLocked = item.LockedByUserId is not null;
        LockedByUserId = item.LockedByUserId;
        CreatedBy = item.CreatedBy;
        ModifiedBy = item.ModifiedBy;
        CreatedAtUtc = item.CreatedAt;
        UpdatedAtUtc = item.ModifiedAt ?? item.CreatedAt;
    }
}
