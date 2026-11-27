using Modules.Records.Application.Common;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;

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
    public DateTime UpdatedAtUtc { get; internal set; }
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

    public void ApplyModifiedAudit(Guid? modifiedBy, DateTime? modifiedAt, DateTime? createdAtFallback = null)
    {
        ModifiedBy   = modifiedBy;
        UpdatedAtUtc = modifiedAt ?? createdAtFallback ?? UpdatedAtUtc;
    }

    /// <summary>The arrest's name link moved (a merge, an unmerge or a relink).</summary>
    public void ApplyNameLink(Guid? nameId) => NameId = nameId;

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
        ArrestedAtUtc: ArrestedAtUtc, ArrestedAtTimeZoneId: TimeZoneId);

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

    /// <summary>The type a new arrest was created with (1.25 PR 8); later changes come with the details.</summary>
    public void ApplyArrestType(Guid? arrestTypeId) => ArrestTypeId = arrestTypeId;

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
    public void ApplyLockReleased() { IsLocked = false; LockedByUserId = null; }

    /// <summary>Copies the record's owning unit (roadmap 1.3).</summary>
    public void ApplyOwningUnit(Guid? unitId) => OwningUnitId = unitId;
}
