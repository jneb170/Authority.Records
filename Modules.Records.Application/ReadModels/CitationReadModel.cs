using Modules.Records.Domain.Common;
using Modules.Records.Application.Common;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.ReadModels;

public sealed class CitationReadModel
{
    public Guid Id { get; private set; }
    public long RecordNumber { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    /// <summary>The unit the record belongs to (roadmap 1.3), copied from the record.</summary>
    public Guid? OwningUnitId { get; private set; }
    public Guid? DefendantNameId { get; private set; }
    public string Description { get; private set; } = string.Empty;
    public DateTime IssueDate { get; private set; }

    // #134, copied from the citation: IssueDate as UTC plus offset and zone, and the court appearance's zone. Readers
    // use these (RecordTimes) since step 4; IssueDate holds the same wall-clock time until step 5 drops it.
    public DateTime? IssuedAtUtc { get; private set; }
    public short? IssuedAtOffsetMinutes { get; private set; }
    public string? TimeZoneId { get; private set; }
    public string? CourtAppearanceTimeZoneId { get; private set; }
    public bool IssuedAtTimeUnknown { get; private set; }
    public bool IsIssued { get; private set; }
    public bool IsLocked { get; private set; }
    public Guid? LockedByUserId { get; private set; }
    public Guid   CreatedBy     { get; private set; }
    public Guid?  ModifiedBy    { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>
    /// The citation's content version when this row was copied from it (<c>CitationReadModelSync</c>, and the rebuild). An
    /// answer built from the row carries it, and <c>RecordVersionBehavior</c> checks it against the record's: a row
    /// left behind is told by its older version, and a save made from its content is refused rather than written
    /// over the newer save. Empty on a row written before the column
    /// existed, until the citation's next event or a rebuild.
    /// </summary>
    public Guid ContentVersion { get; private set; }
    public Guid? CourtId { get; private set; }
    public string CitationNum { get; private set; } = string.Empty;
    public Guid? LocationId { get; private set; }

    private CitationReadModel() { } // EF

    public static CitationReadModel Create(
        Guid id,
        long recordNumber,
        Guid jurisdictionId,
        Guid agencyId,
        string description,
        DateTime issueDate,
        DateTime createdAtUtc,
        Guid createdBy,
        string citationNum = "")
    {
        return new CitationReadModel
        {
            Id = id,
            RecordNumber = recordNumber,
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            Description = description,
            IssueDate = issueDate,
            IsIssued = false,
            IsLocked = false,
            LockedByUserId = null,
            CreatedBy = createdBy,
            ModifiedBy = null,
            CreatedAtUtc = createdAtUtc,
            UpdatedAtUtc = createdAtUtc,
            CitationNum = citationNum
        };
    }

    /// <summary>
    /// The row for <paramref name="citation"/> as it stands now. This and <see cref="Refresh"/> are the one mapping
    /// from a citation to its row: the projection (<c>CitationReadModelSync</c>) and the read-model rebuild both use
    /// it, so the two cannot drift.
    /// </summary>
    public static CitationReadModel From(Citation citation)
    {
        var readModel = new CitationReadModel { Id = citation.Id };
        readModel.Refresh(citation);
        return readModel;
    }

    /// <summary>
    /// Copies every column from <paramref name="citation"/> as it stands, so a late or repeated event cannot put older
    /// content back. A deleted citation has no row; the caller removes it.
    /// </summary>
    public void Refresh(Citation citation)
    {
        RecordNumber              = citation.RecordNumber;
        JurisdictionId            = citation.JurisdictionId;
        AgencyId                  = citation.AgencyId;
        OwningUnitId              = citation.OwningUnitId;
        DefendantNameId           = citation.DefendantNameId;
        Description               = citation.Description;
        IssueDate                 = citation.IssueDate;
        IssuedAtUtc               = citation.IssuedAtUtc;
        IssuedAtOffsetMinutes     = citation.IssuedAtOffsetMinutes;
        TimeZoneId                = citation.TimeZoneId;
        CourtAppearanceTimeZoneId = citation.CourtAppearanceTimeZoneId;
        IssuedAtTimeUnknown       = citation.IssuedAtTimeUnknown;
        IsIssued                  = citation.IsIssued;
        IsLocked                  = citation.IsLocked;
        LockedByUserId            = citation.IsLocked ? citation.LockedByUserId : null;
        CreatedBy                 = citation.CreatedBy;
        ModifiedBy                = RecordEdits.LastEditedBy(citation);
        CreatedAtUtc              = citation.CreatedAt;
        UpdatedAtUtc              = citation.ModifiedAt ?? citation.CreatedAt;
        ContentVersion = citation.ContentVersion;
        CourtId                   = citation.CourtId;
        CitationNum               = citation.CitationNum;
        LocationId                = citation.LocationId;
    }

    public void ApplyModifiedAudit(Guid? modifiedBy, DateTime? modifiedAt, DateTime? createdAtFallback = null)
    {
        ModifiedBy   = modifiedBy;
        UpdatedAtUtc = modifiedAt ?? createdAtFallback ?? UpdatedAtUtc;
    }
    public void ApplyLocationChanged(Guid? locationId) { LocationId = locationId; UpdatedAtUtc = DateTime.UtcNow; }

    /// <summary>The #134 columns, copied from the citation. Not a user edit, so <see cref="UpdatedAtUtc"/> stays.</summary>
    public void ApplyRecordedTime(DateTime? issuedAtUtc, short? issuedAtOffsetMinutes, string? timeZoneId, string? courtAppearanceTimeZoneId, bool issuedAtTimeUnknown)
    {
        IssuedAtUtc = issuedAtUtc;
        IssuedAtOffsetMinutes = issuedAtOffsetMinutes;
        TimeZoneId = timeZoneId;
        CourtAppearanceTimeZoneId = courtAppearanceTimeZoneId;
        IssuedAtTimeUnknown = issuedAtTimeUnknown;
    }

    public CitationDto ToDto(
        string? defendantName = null,
        long? defendantNameRecordNumber = null,
        NameSnapshotDto? atTimeOfName = null,
        CitationOfficerProfileDto? officerProfile = null,
        CitationVehicleDto? vehicle = null,
        CitationTexasDetailsDto? texasDetails = null,
        CitationOffenseDetailsDto? offenseDetails = null,
        IReadOnlyList<CitationViolationFlagDto>? violationFlags = null) => new(
        Id, RecordNumber, JurisdictionId, AgencyId,
        DefendantNameId, defendantName, defendantNameRecordNumber,
        // #134: the wall-clock time the stored instant names (the old column differs only for a legacy gap time).
        Description, RecordTimeZone.StoredWallClock(IssueDate, IssuedAtUtc, IssuedAtOffsetMinutes), IsIssued, IsLocked, LockedByUserId,
        CreatedBy, ModifiedBy, CreatedAtUtc, UpdatedAtUtc, CourtId, CitationNum, LocationId, atTimeOfName, officerProfile, vehicle, texasDetails, offenseDetails, violationFlags,
        RecordTimes.ZoneLabel(IssuedAtUtc, IssuedAtOffsetMinutes, TimeZoneId), IssuedAtTimeUnknown,
        CourtAppearanceZoneLabel(offenseDetails?.CourtAppearanceDateTime)) { Version = ContentVersion };

    /// <summary>
    /// The court appearance is a future appointment kept as wall-clock time plus its zone (#134), so its label is the
    /// zone's abbreviation at that wall-clock time. Null when there is no court time or no known zone.
    /// </summary>
    private string? CourtAppearanceZoneLabel(DateTime? courtAppearance)
        => courtAppearance is { } wallClock && AgencyTimeZone.TryFind(CourtAppearanceTimeZoneId, out var zone)
            ? AgencyLocalTime.FromLocal(wallClock, zone).ZoneLabel
            : null;

    public void ApplyDetailsChanged(string description, DateTime issueDate, Guid? courtId, string citationNum, Guid? defendantNameId)
    {
        Description  = description;
        IssueDate    = issueDate;
        CourtId      = courtId;
        CitationNum  = citationNum;
        DefendantNameId = defendantNameId;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public void ApplyIssued() { IsIssued = true; UpdatedAtUtc = DateTime.UtcNow; }
    // Taking or releasing the lock is not an edit: UpdatedAtUtc and ModifiedBy keep describing the last change.
    public void ApplyLockAcquired(Guid userId) { IsLocked = true; LockedByUserId = userId; }
}
