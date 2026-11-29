using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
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

    /// <summary>
    /// The incident's content version when this row was copied from it (<c>IncidentReadModelSync</c>, and the rebuild). An
    /// answer built from the row carries it, and <c>RecordVersionBehavior</c> checks it against the record's: a row
    /// left behind is told by its older version, and a save made from its content is refused rather than written
    /// over the newer save. Empty on a row written before the column
    /// existed, until the incident's next event or a rebuild.
    /// </summary>
    public Guid ContentVersion { get; private set; }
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
    /// The row for <paramref name="incident"/> as it stands now. This and <see cref="Refresh"/> are the one mapping
    /// from the incident to its row: the projection (<c>IncidentReadModelSync</c>) and the read-model rebuild both use
    /// it, so the two cannot drift. The counts are the incident's links (<c>IncidentArrestLinks</c>,
    /// <c>IncidentCitationLinks</c>) as they stand.
    /// </summary>
    public static IncidentReadModel From(Incident incident, int arrestCount, int citationCount)
    {
        var readModel = new IncidentReadModel { Id = incident.Id };
        readModel.Refresh(incident, arrestCount, citationCount);
        return readModel;
    }

    /// <summary>
    /// Copies every column from <paramref name="incident"/> as it stands, so a late or repeated event cannot put older
    /// content back. A deleted incident keeps its row, flagged <see cref="IsDeleted"/>.
    /// </summary>
    public void Refresh(Incident incident, int arrestCount, int citationCount)
    {
        RecordNumber   = incident.RecordNumber;
        JurisdictionId = incident.JurisdictionId;
        AgencyId       = incident.AgencyId;
        OwningUnitId   = incident.OwningUnitId;
        IncidentNum    = incident.IncidentNum;
        LocalNum       = incident.LocalNum;
        Description    = incident.Description;
        CFSNum         = incident.CFSNum;
        Status         = incident.Status.ToString();
        IsDeleted      = incident.IsDeleted;
        IsLocked       = incident.IsLocked;
        LockedByUserId = incident.IsLocked ? incident.LockedByUserId : null;
        ArrestCount    = arrestCount;
        CitationCount  = citationCount;
        CreatedBy      = incident.CreatedBy;
        ModifiedBy     = RecordEdits.LastEditedBy(incident);
        CreatedAtUtc   = incident.CreatedAt;
        UpdatedAtUtc   = incident.ModifiedAt ?? incident.CreatedAt;
        ContentVersion = incident.ContentVersion;
        LocationId     = incident.LocationId;
        OccurredOn     = incident.OccurredOn;
        OccurredOnOffsetMinutes = incident.OccurredOnOffsetMinutes;
        TimeZoneId     = incident.TimeZoneId;
        ReviewStatus   = incident.ReviewStatus;

        // A voided incident from before the void columns were all written still reads as voided (#122).
        var voided = incident.Status == RecordStatus.Voided;
        VoidReason     = voided ? incident.VoidReason ?? string.Empty : incident.VoidReason;
        VoidedAtUtc    = voided ? incident.VoidedAtUtc ?? incident.ModifiedAt ?? incident.CreatedAt : incident.VoidedAtUtc;
        VoidedByUserId = voided ? incident.VoidedByUserId ?? Guid.Empty : incident.VoidedByUserId;

        var reopened = incident.ReopenedAtUtc.HasValue;
        ReopenReason     = reopened ? incident.ReopenReason ?? string.Empty : incident.ReopenReason;
        ReopenedAtUtc    = incident.ReopenedAtUtc;
        ReopenedByUserId = reopened ? incident.ReopenedByUserId ?? Guid.Empty : incident.ReopenedByUserId;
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
        OccurredOnOffsetMinutes, TimeZoneId, ReviewStatus) { Version = ContentVersion };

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

    public void IncrementArrestCount()                     { ArrestCount++; UpdatedAtUtc = DateTime.UtcNow; }
    // Taking or releasing the lock is not an edit: UpdatedAtUtc and ModifiedBy keep describing the last change.
    public void ApplyLockAcquired(Guid userId)             { IsLocked = true;  LockedByUserId = userId; }
}
