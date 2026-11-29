using Modules.Records.Application.Common;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.ReadModels;

public sealed class ArrestReadModel
{
    public Guid Id { get; private set; }
    public long RecordNumber { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    /// <summary>The unit the record belongs to (roadmap 1.3), copied from the record.</summary>
    public Guid? OwningUnitId { get; private set; }
    public Guid? NameId { get; private set; }
    public DateTime ArrestedAt { get; private set; }

    // #134, copied from the arrest: ArrestedAt as UTC plus offset and zone. Readers use these (RecordTimes) since step 4;
    // ArrestedAt holds the same wall-clock time until step 5 drops it.
    public DateTime? ArrestedAtUtc { get; private set; }
    public short? ArrestedAtOffsetMinutes { get; private set; }
    public string? TimeZoneId { get; private set; }
    public bool ArrestedAtTimeUnknown { get; private set; }
    public string Status { get; private set; } = string.Empty;
    public bool IsLocked { get; private set; }
    public Guid? LockedByUserId { get; private set; }
    public Guid   CreatedBy     { get; private set; }
    public Guid?  ModifiedBy    { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>
    /// The arrest's content version when this row was copied from it (<c>ArrestReadModelSync</c>, and the rebuild). An
    /// answer built from the row carries it, and <c>RecordVersionBehavior</c> checks it against the record's: a row
    /// left behind is told by its older version, and a save made from its content is refused rather than written
    /// over the newer save. Empty on a row written before the column
    /// existed, until the arrest's next event or a rebuild.
    /// </summary>
    public Guid ContentVersion { get; private set; }
    public Guid? ArrestTypeId { get; private set; }
    public string ArrestNum { get; private set; } = string.Empty;
    public Guid? LocationId { get; private set; }
    public Guid? PrimaryIncidentId { get; private set; }
    public string? PrimaryMugshotUrl { get; private set; }

    private ArrestReadModel() { } // EF

    public static ArrestReadModel Create(
        Guid id,
        long recordNumber,
        Guid jurisdictionId,
        Guid agencyId,
        Guid? nameId,
        DateTime arrestedAt,
        DateTime createdAtUtc,
        Guid createdBy,
        string arrestNum = "",
        Guid? primaryIncidentId = null)
    {
        return new ArrestReadModel
        {
            Id = id,
            RecordNumber = recordNumber,
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            NameId = nameId,
            ArrestedAt = arrestedAt,
            Status = RecordStatus.Draft.ToString(),
            IsLocked = false,
            LockedByUserId = null,
            CreatedBy = createdBy,
            ModifiedBy = null,
            CreatedAtUtc = createdAtUtc,
            UpdatedAtUtc = createdAtUtc,
            ArrestNum = arrestNum,
            PrimaryIncidentId = primaryIncidentId
        };
    }

    /// <summary>
    /// The row for <paramref name="arrest"/> as it stands now. This and <see cref="Refresh"/> are the one mapping from
    /// an arrest to its row: the projection (<c>ArrestReadModelSync</c>) and the read-model rebuild both use it, so the
    /// two cannot drift. <paramref name="primaryMugshotUrl"/> is the photo the arrest's lists show
    /// (<c>MugshotPreviews</c>).
    /// </summary>
    public static ArrestReadModel From(Arrest arrest, string? primaryMugshotUrl)
    {
        var readModel = new ArrestReadModel { Id = arrest.Id };
        readModel.Refresh(arrest, primaryMugshotUrl);
        return readModel;
    }

    /// <summary>
    /// Copies every column from <paramref name="arrest"/> as it stands, so a late or repeated event cannot put older
    /// content back. A deleted arrest has no row; the caller removes it.
    /// </summary>
    public void Refresh(Arrest arrest, string? primaryMugshotUrl)
    {
        RecordNumber            = arrest.RecordNumber;
        JurisdictionId          = arrest.JurisdictionId;
        AgencyId                = arrest.AgencyId;
        OwningUnitId            = arrest.OwningUnitId;
        NameId                  = arrest.NameId;
        ArrestedAt              = arrest.ArrestedAt;
        ArrestedAtUtc           = arrest.ArrestedAtUtc;
        ArrestedAtOffsetMinutes = arrest.ArrestedAtOffsetMinutes;
        TimeZoneId              = arrest.TimeZoneId;
        ArrestedAtTimeUnknown   = arrest.ArrestedAtTimeUnknown;
        Status                  = arrest.Status.ToString();
        IsLocked                = arrest.IsLocked;
        LockedByUserId          = arrest.IsLocked ? arrest.LockedByUserId : null;
        CreatedBy               = arrest.CreatedBy;
        ModifiedBy              = RecordEdits.LastEditedBy(arrest);
        CreatedAtUtc            = arrest.CreatedAt;
        UpdatedAtUtc            = arrest.ModifiedAt ?? arrest.CreatedAt;
        ContentVersion = arrest.ContentVersion;
        ArrestTypeId            = arrest.ArrestTypeId;
        ArrestNum               = arrest.ArrestNum;
        LocationId              = arrest.LocationId;
        PrimaryIncidentId       = arrest.PrimaryIncidentId;
        PrimaryMugshotUrl       = primaryMugshotUrl;
    }

    public void ApplyModifiedAudit(Guid? modifiedBy, DateTime? modifiedAt, DateTime? createdAtFallback = null)
    {
        ModifiedBy   = modifiedBy;
        UpdatedAtUtc = modifiedAt ?? createdAtFallback ?? UpdatedAtUtc;
    }

    public ArrestDto ToDto(
        string? suspectName,
        long? nameRecordNumber,
        long? primaryIncidentRecordNumber,
        string? primaryIncidentNum,
        NameSnapshotDto? atTimeOfName = null) => new(
        Id, RecordNumber, JurisdictionId, AgencyId,
        // #134: the wall-clock time the stored instant names (the old column differs only for a legacy gap time).
        NameId, suspectName, nameRecordNumber, RecordTimeZone.StoredWallClock(ArrestedAt, ArrestedAtUtc, ArrestedAtOffsetMinutes), Status, IsLocked, LockedByUserId,
        CreatedBy, ModifiedBy, CreatedAtUtc, UpdatedAtUtc, ArrestTypeId, ArrestNum, LocationId,
        PrimaryIncidentId, primaryIncidentRecordNumber, primaryIncidentNum, PrimaryMugshotUrl, atTimeOfName,
        RecordTimes.ZoneLabel(ArrestedAtUtc, ArrestedAtOffsetMinutes, TimeZoneId), ArrestedAtTimeUnknown,
        ArrestedAtUtc: ArrestedAtUtc, ArrestedAtTimeZoneId: TimeZoneId) { Version = ContentVersion };

    public void ApplyDetailsChanged(Guid? nameId, DateTime arrestedAt, Guid? arrestTypeId, string arrestNum, Guid? primaryIncidentId)
    {
        NameId       = nameId;
        ArrestedAt   = arrestedAt;
        ArrestTypeId = arrestTypeId;
        ArrestNum    = arrestNum;
        PrimaryIncidentId = primaryIncidentId;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public void ApplyLocationChanged(Guid? locationId) { LocationId = locationId; UpdatedAtUtc = DateTime.UtcNow; }

    /// <summary>The #134 columns, copied from the arrest. Not a user edit, so <see cref="UpdatedAtUtc"/> stays.</summary>
    public void ApplyRecordedTime(DateTime? arrestedAtUtc, short? arrestedAtOffsetMinutes, string? timeZoneId, bool arrestedAtTimeUnknown)
    {
        ArrestedAtUtc = arrestedAtUtc;
        ArrestedAtOffsetMinutes = arrestedAtOffsetMinutes;
        TimeZoneId = timeZoneId;
        ArrestedAtTimeUnknown = arrestedAtTimeUnknown;
    }
    public void ApplyPrimaryMugshot(string? primaryMugshotUrl) { PrimaryMugshotUrl = primaryMugshotUrl; UpdatedAtUtc = DateTime.UtcNow; }

    public void ApplyStatusChange(string status) { Status = status; UpdatedAtUtc = DateTime.UtcNow; }
    // Taking or releasing the lock is not an edit: UpdatedAtUtc and ModifiedBy keep describing the last change.
    public void ApplyLockAcquired(Guid userId) { IsLocked = true; LockedByUserId = userId; }
}
