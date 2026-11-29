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
    /// newer one is refused. It is the version this answer's content was copied with: the read model's row carries it,
    /// so a row a projection left behind hands out the older version and a save made from it is refused.
    /// <c>RecordVersionBehavior</c> fills it from the record only for a row written before rows stored it.
    /// </summary>
    public Guid Version { get; init; }

    /// <summary>The incident, for the audit row of a search or list that returned it (roadmap 1.4).</summary>
    public AuditSubject GetAuditSubject() => new(AuditSubjects.Incident, Id, RecordNumber);

    /// <summary>True when the incident was voided (issue #122).</summary>
    public bool IsVoided => Status == nameof(Modules.Records.Domain.Common.RecordStatus.Voided);
}
