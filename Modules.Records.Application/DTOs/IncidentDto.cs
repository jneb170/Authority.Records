using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Application.DTOs;

/// <summary>
/// Read-side projection of an Incident.
/// Editable fields live in <see cref="IncidentDetails"/> — this record never changes for new fields.
/// </summary>
public sealed record IncidentDto(
    Guid            Id,
    long            RecordNumber,
    Guid            JurisdictionId,
    Guid            AgencyId,
    IncidentDetails Details,
    string          Status,
    bool            IsDeleted,
    bool            IsLocked,
    Guid?           LockedByUserId,
    // How many arrests and citations are linked: null for a reader who cannot read that record type (its module
    // switched off, or its read permission missing), never 0, so a withheld count is not taken for none (roadmap 1.3).
    int?            ArrestCount,
    int?            CitationCount,
    Guid            CreatedBy,
    Guid?           ModifiedBy,
    DateTime        CreatedAtUtc,
    DateTime        UpdatedAtUtc,
    Guid?           LocationId = null,
    DateTime?       OccurredOn = null,
    string?         VoidReason = null,
    DateTime?       VoidedAtUtc = null,
    Guid?           VoidedByUserId = null,
    string?         ReopenReason = null,
    DateTime?       ReopenedAtUtc = null,
    Guid?           ReopenedByUserId = null,
    // #134 step 4: OccurredOn's offset when it was entered and the zone the incident keeps. Null on an incident the
    // startup backfill has not reached; the screen then shows it in the agency's zone.
    short?          OccurredOnOffsetMinutes = null,
    string?         OccurredOnTimeZoneId = null,
    // Roadmap 1.1: where the report stands in supervisor review (ReviewStatuses).
    string          ReviewStatus = Modules.Records.Domain.Common.ReviewStatuses.NotRequired) : IAuditSubject
{
    /// <summary>
    /// The record's content version (1.25 PR 5), to send back as <c>expectedVersion</c> with a save; a save over a
    /// newer one is refused. It is a version at which the record and this answer's content agreed: the read model's
    /// row carries the version it was copied with, and <c>RecordVersionBehavior</c> keeps it where it is still the
    /// record's, and gives one that matches nothing where a projection has left the row behind (so a save made from
    /// the older content is refused).
    /// </summary>
    public Guid Version { get; init; }

    /// <summary>
    /// The end of the time the incident occurred over (post-MVP item 2), a UTC instant; null when it happened at one time
    /// (<see cref="OccurredOn"/>) or the end is not known. Shown in the zone <see cref="OccurredOnTimeZoneId"/> names.
    /// </summary>
    public DateTime? OccurredTo { get; init; }

    /// <summary><see cref="OccurredTo"/>'s offset when it was entered (#134); null when it is.</summary>
    public short? OccurredToOffsetMinutes { get; init; }

    /// <summary>
    /// When the incident was reported to the agency (post-MVP item 2), a UTC instant: by default the minute the report was
    /// started. Null on a report from before the field existed.
    /// </summary>
    public DateTime? ReportedOn { get; init; }

    /// <summary><see cref="ReportedOn"/>'s offset when it was entered (#134); null when it is.</summary>
    public short? ReportedOnOffsetMinutes { get; init; }

    /// <summary>
    /// The incident number before its latest correction (the owner's ruling of 14 December 2026, "Correct incident
    /// number"); null if it was never corrected. The reason, when and who are the three properties after it.
    /// </summary>
    public string? PreviousIncidentNum { get; init; }

    /// <summary>
    /// The report's officers of record (post-MVP item 1): its reporting officer first, then its assisting officers in order.
    /// Read by the single-report reads (by id, by record number) and the incident list page; empty for a report from before
    /// officers were named, and in the other lists and searches, which do not read them.
    /// </summary>
    public IReadOnlyList<OfficerOfRecordDto> Officers { get; init; } = [];

    /// <summary>Why the number was last corrected, as typed (screened as the void and reopen reasons are).</summary>
    public string? NumberCorrectionReason { get; init; }

    /// <summary>When the number was last corrected (UTC).</summary>
    public DateTime? NumberCorrectedAtUtc { get; init; }

    /// <summary>Who last corrected the number.</summary>
    public Guid? NumberCorrectedByUserId { get; init; }

    /// <summary>
    /// The description names a victim who has a pseudonym and was shown with their name, phone, address or date of birth
    /// replaced, since the caller may not see them (roadmap 1.27). Only a user who may can change it; a save that sends it
    /// back as shown keeps the description as recorded.
    /// </summary>
    public bool DescriptionWithheld { get; init; }

    /// <summary>
    /// For a caller who sees a victim's true name: the description with the details of each victim with a pseudonym on the
    /// incident replaced by the pseudonym, as others are shown it, to save in its place (roadmap 1.27, the correction of
    /// free text that names a victim). Null when the description holds none, or for anyone else.
    /// </summary>
    public string? DescriptionWithPseudonym { get; init; }

    /// <summary>The incident as a screen shows it under <paramref name="screen"/> (roadmap 1.27).</summary>
    internal IncidentDto Screened(Release.Pseudonyms.ScreenSubstitution screen, bool withCorrection)
    {
        if (screen.IsNothing)
            return this;
        var description = screen.Text(Details.Description) ?? Details.Description;
        return this with
        {
            Details = Details with { Description = description },
            VoidReason = screen.Text(VoidReason),
            ReopenReason = screen.Text(ReopenReason),
            NumberCorrectionReason = screen.Text(NumberCorrectionReason),
            DescriptionWithheld = !string.Equals(description, Details.Description, StringComparison.Ordinal),
            DescriptionWithPseudonym = withCorrection ? screen.Corrected(Details.Description) : null,
        };
    }

    /// <summary>The incident, for the audit row of a search or list that returned it (roadmap 1.4).</summary>
    public AuditSubject GetAuditSubject() => new(AuditSubjects.Incident, Id, RecordNumber);

    /// <summary>True when the incident was voided (issue #122).</summary>
    public bool IsVoided => Status == nameof(Modules.Records.Domain.Common.RecordStatus.Voided);

    /// <summary>
    /// The areas the incident is in, a row for each of the agency's layers in use, by the boundaries of the day it happened (roadmap 1.12, D19).
    /// Read for the incident's own view, and not for a print or a release copy; empty in a list, for whoever may
    /// not read locations, and where the agency has no layer in use.
    /// </summary>
    public IReadOnlyList<Geofile.ReportAreaDto> Areas { get; init; } = [];

    /// <summary>
    /// The type the report began from, or was last changed to (roadmap 4.13, entry by type, E5): an aid to entry, given on a
    /// draft's own screen and nowhere else. Null once the report is past Draft, for one started blank, and in every answer read
    /// as recorded (a print, a release copy, an export).
    /// </summary>
    public Incidents.EntryTypes.IncidentEntryTypeDto? EntryType { get; init; }
}
