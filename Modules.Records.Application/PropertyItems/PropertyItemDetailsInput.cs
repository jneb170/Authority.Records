using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.PropertyItems;

/// <summary>
/// What a property item is, as a create or a save sends it: the fields of <see cref="PropertyItemDetails"/>, with the
/// serial and owner-applied numbers marked for the audit trail, which keeps a token for them and never the number
/// (CJIS AU-3(3)). The Domain record cannot carry the Application's audit attributes, so the requests take this and
/// the handlers turn it into the Domain record with <see cref="ToDetails"/>.
/// </summary>
public sealed record PropertyItemDetailsInput
{
    /// <summary>NIBRS DE 15 code. Required.</summary>
    public string PropertyDescriptionCode { get; init; } = string.Empty;
    /// <summary>
    /// Whether the item can be told apart from others like it. Required: left out, an item only its agency should
    /// see (cash, loose drugs) would be shared with every agency in the jurisdiction.
    /// </summary>
    public bool? IsIdentifiable { get; init; }

    /// <summary>NCIC article type (TYP), as loaded into the agency's picklist.</summary>
    public string? ArticleTypeCode { get; init; }
    public string? Make { get; init; }
    public string? Model { get; init; }

    /// <summary>See <see cref="PropertySerialStates"/>.</summary>
    public string SerialNumberState { get; init; } = PropertySerialStates.Unknown;

    /// <summary>The serial as marked on the item. Kept only when the state is Known.</summary>
    [AuditRedact(AuditMask.Token, AuditIdentifier.SerialNumber)]
    public string? SerialNumber { get; init; }

    [AuditRedact(AuditMask.Token, AuditIdentifier.SerialNumber)]
    public string? OwnerAppliedNumber { get; init; }
    public string? Color { get; init; }
    public string? Size { get; init; }
    public string? Description { get; init; }

    // Firearm fields (description code 13 only).
    public string? GunTypeCode { get; init; }
    public string? GunMakeCode { get; init; }
    public string? Caliber { get; init; }
    public decimal? BarrelLength { get; init; }
    public string? Finish { get; init; }
    public string? Importer { get; init; }

    /// <summary>
    /// The vehicle index record this item is (roadmap 1.9 D24): only on an item described as a vehicle (03, 05, 24, 28,
    /// 37), which then carries no VIN, owner-applied number, make or model of its own. The vehicle must be one the
    /// caller can read; one out of reach is "Vehicle record not found.".
    /// </summary>
    public Guid? VehicleId { get; init; }

    public PropertyItemDetails ToDetails() => new()
    {
        PropertyDescriptionCode = PropertyDescriptionCode,
        IsIdentifiable = IsIdentifiable ?? true, // the validator requires it
        ArticleTypeCode = ArticleTypeCode,
        Make = Make,
        Model = Model,
        SerialNumberState = SerialNumberState,
        SerialNumber = SerialNumber,
        OwnerAppliedNumber = OwnerAppliedNumber,
        Color = Color,
        Size = Size,
        Description = Description,
        GunTypeCode = GunTypeCode,
        GunMakeCode = GunMakeCode,
        Caliber = Caliber,
        BarrelLength = BarrelLength,
        Finish = Finish,
        Importer = Importer,
        VehicleId = VehicleId,
    };

    // The serial and owner-applied numbers stay out of logs.
    public override string ToString() => $"{nameof(PropertyItemDetailsInput)} {{ PropertyDescriptionCode = {PropertyDescriptionCode} }}";
}
