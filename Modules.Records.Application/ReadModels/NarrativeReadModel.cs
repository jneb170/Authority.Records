using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.ReadModels;

public sealed class NarrativeReadModel
{
    public Guid Id { get; private set; }
    public long RecordNumber { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public string Content { get; private set; } = string.Empty;
    public bool IsLocked { get; private set; }
    public Guid? LockedByUserId { get; private set; }
    public Guid CreatedBy { get; private set; }
    public Guid? ModifiedBy { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>
    /// The narrative's content version when this row was copied from it (<c>NarrativeReadModelSync</c>). An
    /// answer built from the row carries it, and <c>RecordVersionBehavior</c> checks it against the record's: a row
    /// left behind is told by its older version, and a save made from its content is refused rather than written
    /// over the newer save. Empty on a row written before the column
    /// existed, until the narrative's next event (the read-model rebuild does not write narratives).
    /// </summary>
    public Guid ContentVersion { get; private set; }

    private NarrativeReadModel() { } // EF Core materialization

    public static NarrativeReadModel Create(
        Guid id,
        long recordNumber,
        Guid jurisdictionId,
        string title,
        string content,
        DateTime createdAtUtc,
        Guid createdBy)
    {
        return new NarrativeReadModel
        {
            Id             = id,
            RecordNumber   = recordNumber,
            JurisdictionId = jurisdictionId,
            Title          = title,
            Content        = content,
            IsLocked       = false,
            CreatedBy      = createdBy,
            CreatedAtUtc   = createdAtUtc,
            UpdatedAtUtc   = createdAtUtc,
        };
    }

    /// <summary>
    /// The row for <paramref name="narrative"/> as it stands now. This and <see cref="Refresh"/> are the one mapping
    /// from a narrative to its row, which the projection (<c>NarrativeReadModelSync</c>) uses for every event.
    /// </summary>
    public static NarrativeReadModel From(Narrative narrative)
    {
        var readModel = new NarrativeReadModel { Id = narrative.Id };
        readModel.Refresh(narrative);
        return readModel;
    }

    /// <summary>
    /// Copies every column from <paramref name="narrative"/> as it stands, so a late or repeated event cannot put older
    /// content back. A deleted narrative has no row; the caller removes it.
    /// </summary>
    public void Refresh(Narrative narrative)
    {
        RecordNumber   = narrative.RecordNumber;
        JurisdictionId = narrative.JurisdictionId;
        Title          = narrative.Title;
        Content        = narrative.Content;
        IsLocked       = narrative.IsLocked;
        LockedByUserId = narrative.IsLocked ? narrative.LockedByUserId : null;
        CreatedBy      = narrative.CreatedBy;
        ModifiedBy     = RecordEdits.LastEditedBy(narrative);
        CreatedAtUtc   = narrative.CreatedAt;
        UpdatedAtUtc   = narrative.ModifiedAt ?? narrative.CreatedAt;
        ContentVersion = narrative.ContentVersion;
    }

    public void ApplyLockAcquired(Guid userId)
    {
        IsLocked       = true;
        LockedByUserId = userId;
    }

    public void ApplyModifiedAudit(Guid? modifiedBy, DateTime? modifiedAt)
    {
        ModifiedBy   = modifiedBy;
        UpdatedAtUtc = modifiedAt ?? UpdatedAtUtc;
    }

    public NarrativeDto ToDto() => new(
        Id, RecordNumber, JurisdictionId, Title, Content,
        IsLocked, LockedByUserId, CreatedBy, ModifiedBy, CreatedAtUtc, UpdatedAtUtc) { Version = ContentVersion };
}
