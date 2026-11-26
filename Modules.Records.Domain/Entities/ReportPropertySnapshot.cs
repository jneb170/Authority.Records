namespace Modules.Records.Domain.Entities;

/// <summary>
/// The report's copy of a property item as it was described when it was put on the report
/// (roadmap 1.10, D12). A later correction to the shared item does not change what a closed report
/// says; while the report is open the copy can be refreshed from the item. Codes, not picklist ids,
/// as on the item.
/// </summary>
public sealed class ReportPropertySnapshot
{
    public string PropertyDescriptionCode { get; private set; } = string.Empty;
    public bool IsIdentifiable { get; private set; }
    public string? ArticleTypeCode { get; private set; }
    public string? Make { get; private set; }
    public string? Model { get; private set; }
    public string SerialNumberState { get; private set; } = string.Empty;
    public string? SerialNumber { get; private set; }
    public string? SerialNumberAsMarked { get; private set; }
    public string? OwnerAppliedNumber { get; private set; }
    public string? OwnerAppliedNumberAsMarked { get; private set; }
    public string? Color { get; private set; }
    public string? Size { get; private set; }

    /// <summary>The item's description, whole: a closed report keeps this copy for good.</summary>
    public string? Description { get; private set; }
    public string? GunTypeCode { get; private set; }
    public string? GunMakeCode { get; private set; }
    public string? Caliber { get; private set; }
    public decimal? BarrelLength { get; private set; }

    /// <summary>The item's record number when the copy was taken.</summary>
    public long SourceRecordNumber { get; private set; }
    public DateTime CopiedAtUtc { get; private set; }
    public Guid CopiedByUserId { get; private set; }

    private ReportPropertySnapshot() { } // EF Core

    public static ReportPropertySnapshot Of(PropertyItem item, Guid userId)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new ReportPropertySnapshot
        {
            PropertyDescriptionCode = item.PropertyDescriptionCode,
            IsIdentifiable = item.IsIdentifiable,
            ArticleTypeCode = item.ArticleTypeCode,
            Make = item.Make,
            Model = item.Model,
            SerialNumberState = item.SerialNumberState,
            SerialNumber = item.SerialNumber,
            SerialNumberAsMarked = item.SerialNumberAsMarked,
            OwnerAppliedNumber = item.OwnerAppliedNumber,
            OwnerAppliedNumberAsMarked = item.OwnerAppliedNumberAsMarked,
            Color = item.Color,
            Size = item.Size,
            Description = item.Description,
            GunTypeCode = item.GunTypeCode,
            GunMakeCode = item.GunMakeCode,
            Caliber = item.Caliber,
            BarrelLength = item.BarrelLength,
            SourceRecordNumber = item.RecordNumber,
            CopiedAtUtc = DateTime.UtcNow,
            CopiedByUserId = userId
        };
    }

    public ReportPropertySnapshot Copy() => (ReportPropertySnapshot)MemberwiseClone();
}
