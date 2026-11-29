using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Application.ReadModels;

public sealed class IncidentReadModel
{
    public Guid    Id             { get; private set; }
    public long    RecordNumber   { get; private set; }
    public Guid    JurisdictionId { get; private set; }
    public Guid    AgencyId       { get; private set; }
    /// <summary>The unit the record belongs to (roadmap 1.3), copied from the record.</summary>
    public Guid? OwningUnitId { get; private set; }

    // Flat EF columns — kept for SQL filtering/sorting. Update these when adding a new field.
    public string IncidentNum { get; private set; } = string.Empty;
    public string LocalNum    { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;
    public string CFSNum      { get; private set; } = string.Empty;

    public string Status          { get; private set; } = string.Empty;
    public bool   IsDeleted       { get; private set; }
    public bool   IsLocked        { get; private set; }
    public Guid?  LockedByUserId  { get; private set; }
    public int    ArrestCount     { get; private set; }
    public int    CitationCount   { get; private set; }
    public Guid   CreatedBy       { get; private set; }
    public Guid?  ModifiedBy      { get; private set; }
    public DateTime CreatedAtUtc  { get; private set; }
    public DateTime UpdatedAtUtc  { get; private set; }
    public Guid?  LocationId      { get; private set; }
    public DateTime? OccurredOn   { get; private set; }

    // #134 step 2, copied from the incident: OccurredOn's offset and the zone the incident was entered in.
    public short?  OccurredOnOffsetMinutes { get; private set; }
    public string? TimeZoneId              { get; private set; }

    // Set when the incident is voided (issue #122); the status column then reads "Voided".
    public string?   VoidReason     { get; private set; }
    public DateTime? VoidedAtUtc    { get; private set; }
    public Guid?     VoidedByUserId { get; private set; }

    // The latest reopen of a closed incident (issue #123).
    public string?   ReopenReason     { get; private set; }
    public DateTime? ReopenedAtUtc    { get; private set; }
    public Guid?     ReopenedByUserId { get; private set; }

    /// <summary>Where the report stands in supervisor review (roadmap 1.1), one of <c>ReviewStatuses</c>.</summary>
    public string ReviewStatus { get; private set; } = Modules.Records.Domain.Common.ReviewStatuses.NotRequired;

    private IncidentReadModel() { } // EF

    public static IncidentReadModel Create(
        Guid id, long recordNumber, Guid jurisdictionId, Guid agencyId,
        IncidentDetails details,
        RecordStatus status, DateTime createdAtUtc, Guid createdBy)
    {
        return new IncidentReadModel
        {
            Id             = id,
            RecordNumber   = recordNumber,
            JurisdictionId = jurisdictionId,
            AgencyId       = agencyId,
            IncidentNum    = details.IncidentNum,
            LocalNum       = details.LocalNum,
            Description    = details.Description,
            CFSNum         = details.CFSNum,
            Status         = status.ToString(),
            IsDeleted      = false,
            IsLocked       = false,
            ArrestCount    = 0,
            CitationCount  = 0,
            CreatedBy      = createdBy,
            ModifiedBy     = null,
            CreatedAtUtc   = createdAtUtc,
            UpdatedAtUtc   = createdAtUtc
        };
    }

    /// <summary>
    /// The incident as the reader may see it: the counts of linked arrests and citations are withheld (null) from a
    /// reader who cannot read that record type (roadmap 1.3), so the list neither tells them what they cannot open
    /// nor says "none" when there are some.
    /// </summary>
    public IncidentDto ToDto(Abstractions.RecordAccess access) => ToDto() with
    {
        ArrestCount = access.CanReadArrests ? ArrestCount : null,
        CitationCount = access.CanReadCitations ? CitationCount : null,
    };

    /// <summary>
    /// Maps this read model to a DTO. Only update here when adding/removing fields.
    /// Both query handlers call this — they never need changing for new fields.
    /// </summary>
    public IncidentDto ToDto() => new(
        Id, RecordNumber, JurisdictionId, AgencyId,
        new IncidentDetails { 
            IncidentNum = IncidentNum, 
            LocalNum    = LocalNum,
            Description = Description, 
            CFSNum = CFSNum },
        Status, IsDeleted, IsLocked, LockedByUserId, ArrestCount, CitationCount,
        CreatedBy, ModifiedBy, CreatedAtUtc, UpdatedAtUtc, LocationId, OccurredOn,
        VoidReason, VoidedAtUtc, VoidedByUserId,
        ReopenReason, ReopenedAtUtc, ReopenedByUserId,
        OccurredOnOffsetMinutes, TimeZoneId, ReviewStatus);

    public void ApplyDetailsChanged(IncidentDetails d) { 
        IncidentNum = d.IncidentNum; 
        LocalNum = d.LocalNum; 
        Description = d.Description; 
        CFSNum = d.CFSNum; 
        UpdatedAtUtc = DateTime.UtcNow; }

    public void ApplyLocationChanged(Guid? locationId) { LocationId = locationId; UpdatedAtUtc = DateTime.UtcNow; }
    public void ApplyOccurredOnChanged(DateTime? occurredOn) { OccurredOn = occurredOn; UpdatedAtUtc = DateTime.UtcNow; }

    /// <summary>The #134 columns, copied from the incident. Not a user edit, so <see cref="UpdatedAtUtc"/> stays.</summary>
    public void ApplyRecordedTime(short? occurredOnOffsetMinutes, string? timeZoneId)
    {
        OccurredOnOffsetMinutes = occurredOnOffsetMinutes;
        TimeZoneId = timeZoneId;
    }

    public void ApplyModifiedAudit(Guid? modifiedBy, DateTime? modifiedAt, DateTime? createdAtFallback = null)
    {
        ModifiedBy   = modifiedBy;
        UpdatedAtUtc = modifiedAt ?? createdAtFallback ?? UpdatedAtUtc;
    }

    public void ApplyStatusChange(string status)           { Status = status; UpdatedAtUtc = DateTime.UtcNow; }

    /// <summary>Copies the incident's review state (roadmap 1.1). Idempotent; not an edit, so <see cref="UpdatedAtUtc"/> stays.</summary>
    public void ApplyReviewStatus(string reviewStatus) => ReviewStatus = reviewStatus;
    public void ApplyVoided(string reason, DateTime voidedAtUtc, Guid voidedByUserId)
    {
        Status         = nameof(RecordStatus.Voided);
        VoidReason     = reason;
        VoidedAtUtc    = voidedAtUtc;
        VoidedByUserId = voidedByUserId;
        UpdatedAtUtc   = DateTime.UtcNow;
    }

    public void ApplyReopened(string reason, DateTime reopenedAtUtc, Guid reopenedByUserId)
    {
        ReopenReason     = reason;
        ReopenedAtUtc    = reopenedAtUtc;
        ReopenedByUserId = reopenedByUserId;
        UpdatedAtUtc     = DateTime.UtcNow;
    }

    public void ApplyDeleted()                             { IsDeleted = true;  UpdatedAtUtc = DateTime.UtcNow; }
    public void ApplyRestored()                            { IsDeleted = false; UpdatedAtUtc = DateTime.UtcNow; }

    /// <summary>
    /// The counts of live arrests and citations linked to the incident (roadmap 1.3, D30: a deleted one is not counted),
    /// as <c>LiveIncidentLinks</c> counts them. Set, never stepped, so a replayed event changes nothing; an unchanged
    /// count leaves <see cref="UpdatedAtUtc"/> as it was.
    /// </summary>
    public void ApplyLinkCounts(int arrestCount, int citationCount)
    {
        if (ArrestCount == arrestCount && CitationCount == citationCount)
            return;
        ArrestCount = arrestCount;
        CitationCount = citationCount;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    // Taking or releasing the lock is not an edit: UpdatedAtUtc and ModifiedBy keep describing the last change.
    public void ApplyLockAcquired(Guid userId)             { IsLocked = true;  LockedByUserId = userId; }
    public void ApplyLockReleased()                        { IsLocked = false; LockedByUserId = null; }

    /// <summary>Copies the record's owning unit (roadmap 1.3).</summary>
    public void ApplyOwningUnit(Guid? unitId) => OwningUnitId = unitId;
}
