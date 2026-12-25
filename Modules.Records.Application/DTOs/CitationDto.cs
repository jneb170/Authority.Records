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
    /// <summary>
    /// On an incident's list of its citations (roadmap 1.27): the cited person is a victim with a pseudonym in force on the
    /// incident, shown beside the name or, for a caller who may not see it, in its place (<see cref="NameWithheld"/>).
    /// </summary>
    public string? Pseudonym { get; init; }

    /// <summary>
    /// The caller may not see the cited victim's name (roadmap 1.27): <see cref="DefendantName"/> is the pseudonym, and
    /// the name id, record number and the citation's copy of the person are left out.
    /// </summary>
    public bool NameWithheld { get; init; }

    /// <summary>The citation, for the audit row of a search or list that returned it (roadmap 1.4).</summary>
    public AuditSubject GetAuditSubject() => new(AuditSubjects.Citation, Id, RecordNumber);

    /// <summary>
    /// The record's content version (1.25 PR 5), to send back as <c>expectedVersion</c> with a save; a save over a
    /// newer one is refused. It is a version at which the record and this answer's content agreed: the read model's
    /// row carries the version it was copied with, and <c>RecordVersionBehavior</c> keeps it where it is still the
    /// record's, and gives one that matches nothing where a projection has left the row behind (so a save made from
    /// the older content is refused).
    /// </summary>
    public Guid Version { get; init; }

    /// <summary>
    /// The addresses on the citation's copy of the person as they were shown, where a name of the place that names a protected person was left out of one
    /// (roadmap 1.12, 1.27), so <see cref="Version"/> is <c>PlaceWords.VersionShown</c>'s; null where nothing was. Never part of an answer.
    /// </summary>
    internal string? AddressesShown { get; init; }

    /// <summary>
    /// True for an issued citation that fails the legal minimum, the citation elements the law requires
    /// (<c>CitationIssueRequirements.Legal</c>): it stays issued, prints "DRAFT - NOT VALID" and is in the list's
    /// "needs correction" queue (#196). Always false for a draft, whose issue check says what it lacks.
    /// </summary>
    public bool NeedsCorrection { get; init; }

    /// <summary>
    /// The officer's answer whether it came from a motor vehicle stop (roadmap 1.17, A4); null while there is none. Read by every
    /// answer that has this record.
    /// </summary>
    public bool? FromMotorVehicleStop { get; init; }

    /// <summary>"Stop data not recorded": it came from a motor vehicle stop, the agency records stop data, and no submitted stop holds any for it.</summary>
    public bool StopDataMissing { get; init; }

    /// <summary>
    /// The areas the citation is in, a row for each of the agency's layers in use, by the boundaries of the day it happened (roadmap 1.12, D19).
    /// Read for the citation's own view, and not for a print or a release copy; empty in a list, for whoever may
    /// not read locations, and where the agency has no layer in use.
    /// </summary>
    public IReadOnlyList<Geofile.ReportAreaDto> Areas { get; init; } = [];
}
