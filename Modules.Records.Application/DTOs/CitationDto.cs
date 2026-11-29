using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.DTOs;

public sealed record CitationDto(
    Guid Id,
    long RecordNumber,
    Guid JurisdictionId,
    Guid AgencyId,
    Guid? DefendantNameId,
    string? DefendantName,
    long? DefendantNameRecordNumber,
    string Description,
    DateTime IssueDate,
    bool IsIssued,
    bool IsLocked,
    Guid? LockedByUserId,
    Guid CreatedBy,
    Guid? ModifiedBy,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    Guid? CourtId = null,
    string CitationNum = "",
    Guid? LocationId = null,
    NameSnapshotDto? AtTimeOfName = null,
    CitationOfficerProfileDto? OfficerProfile = null,
    CitationVehicleDto? Vehicle = null,
    CitationTexasDetailsDto? TexasDetails = null,
    CitationOffenseDetailsDto? OffenseDetails = null,
    IReadOnlyList<CitationViolationFlagDto>? ViolationFlags = null,
    // #134 step 4: the label of the zone IssueDate was entered in ("CDT"), from the stored instant and offset (null on a
    // row the startup backfill has not reached), whether only a date was entered, and the label of the court
    // appearance's zone at its wall-clock time.
    string? IssuedAtZone = null,
    bool IssuedAtTimeUnknown = false,
    string? CourtAppearanceZone = null) : IAuditSubject
{
    /// <summary>The citation, for the audit row of a search or list that returned it (roadmap 1.4).</summary>
    public AuditSubject GetAuditSubject() => new(AuditSubjects.Citation, Id, RecordNumber);

    /// <summary>
    /// The record's content version (1.25 PR 5), to send back as <c>expectedVersion</c> with a save; a save over a
    /// newer one is refused. It is the version this answer's content was copied with: the read model's row carries it,
    /// so a row a projection left behind hands out the older version and a save made from it is refused.
    /// <c>RecordVersionBehavior</c> fills it from the record only for a row written before rows stored it.
    /// </summary>
    public Guid Version { get; init; }

    /// <summary>
    /// True for an issued citation that fails the legal minimum, the citation elements the law requires
    /// (<c>CitationIssueRequirements.Legal</c>): it stays issued, prints "DRAFT - NOT VALID" and is in the list's
    /// "needs correction" queue (#196). Always false for a draft, whose issue check says what it lacks.
    /// </summary>
    public bool NeedsCorrection { get; init; }
}
