using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.ReadModels;

public sealed class MugshotReadModel
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public string FileName { get; private set; } = string.Empty;
    public string ContentType { get; private set; } = string.Empty;
    public long FileSizeBytes { get; private set; }
    public string StoragePath { get; private set; } = string.Empty;
    public string PublicUrl { get; private set; } = string.Empty;
    public DateTime CapturedAtUtc { get; private set; }
    public Guid CreatedBy { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private MugshotReadModel()
    {
    }

    public static MugshotReadModel Create(
        Guid id,
        Guid jurisdictionId,
        Guid agencyId,
        string fileName,
        string contentType,
        long fileSizeBytes,
        string storagePath,
        string publicUrl,
        DateTime capturedAtUtc,
        Guid createdBy,
        DateTime createdAtUtc)
    {
        return new MugshotReadModel
        {
            Id = id,
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            FileName = fileName,
            ContentType = contentType,
            FileSizeBytes = fileSizeBytes,
            StoragePath = storagePath,
            PublicUrl = publicUrl,
            CapturedAtUtc = capturedAtUtc,
            CreatedBy = createdBy,
            CreatedAtUtc = createdAtUtc,
            UpdatedAtUtc = createdAtUtc
        };
    }

    /// <summary>
    /// The row for <paramref name="mugshot"/> as it stands now. This and <see cref="Refresh"/> are the one mapping
    /// from a photo to its row: the projection (<c>MugshotReadModelSync</c>) and the read-model rebuild both use it,
    /// so the two cannot drift.
    /// </summary>
    public static MugshotReadModel From(Mugshot mugshot)
    {
        var readModel = new MugshotReadModel { Id = mugshot.Id };
        readModel.Refresh(mugshot);
        return readModel;
    }

    /// <summary>
    /// Copies every column from <paramref name="mugshot"/> as it stands. A deleted photo has no row; the caller
    /// removes it.
    /// </summary>
    public void Refresh(Mugshot mugshot)
    {
        JurisdictionId = mugshot.JurisdictionId;
        AgencyId = mugshot.AgencyId;
        FileName = mugshot.FileName;
        ContentType = mugshot.ContentType;
        FileSizeBytes = mugshot.FileSizeBytes;
        StoragePath = mugshot.StoragePath;
        PublicUrl = mugshot.PublicUrl;
        CapturedAtUtc = mugshot.CapturedAtUtc;
        CreatedBy = mugshot.CreatedBy;
        CreatedAtUtc = mugshot.CreatedAt;
        UpdatedAtUtc = mugshot.CreatedAt;
    }

    public MugshotDto ToDto(MugshotLinkReadModel link) => new(
        Id,
        link.OwnerType,
        link.OwnerId,
        FileName,
        ContentType,
        FileSizeBytes,
        PublicUrl,
        CapturedAtUtc,
        link.LinkedAtUtc,
        link.IsPrimary,
        link.DisplayOrder);
}
