using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.DTOs;

public sealed record ArrestDto(
    Guid Id,
    long RecordNumber,
    Guid JurisdictionId,
    Guid AgencyId,
    Guid? NameId,
    string? SuspectName,
    long? NameRecordNumber,
    DateTime ArrestedAt,
    string Status,
    bool IsLocked,
    Guid? LockedByUserId,
    Guid CreatedBy,
    Guid? ModifiedBy,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    Guid? ArrestTypeId = null,
    string ArrestNum = "",
    Guid? LocationId = null,
    Guid? PrimaryIncidentId = null,
    long? PrimaryIncidentRecordNumber = null,
    string? PrimaryIncidentNum = null,
    string? PrimaryMugshotUrl = null,
    NameSnapshotDto? AtTimeOfName = null,
    // #134 step 4: the label of the zone ArrestedAt was entered in ("CDT"), from the stored instant and offset; null
    // on a row the startup backfill has not reached. And whether only a date was entered.
    string? ArrestedAtZone = null,
    bool ArrestedAtTimeUnknown = false,
    // Whether the arrest is marked final, which closing its incidents requires. Read from the arrest (the read model
    // has no column for it: Finalize raises no event).
    bool IsFinalized = false,
    // 1.25 PR 8: the instant ArrestedAt names, and the IANA zone it was entered in (the label alone is ArrestedAtZone);
    // null on a row the startup backfill has not reached.
    DateTime? ArrestedAtUtc = null,
    string? ArrestedAtTimeZoneId = null) : IAuditSubject
{
    /// <summary>The arrest, for the audit row of a search or list that returned it (roadmap 1.4).</summary>
    public AuditSubject GetAuditSubject() => new(AuditSubjects.Arrest, Id, RecordNumber);

    /// <summary>
    /// On an incident's list of its arrests (roadmap 1.27): the arrested person is a victim with a pseudonym in force on
    /// the incident, shown beside the name or, for a caller who may not see it, in its place (<see cref="NameWithheld"/>).
    /// </summary>
    public string? Pseudonym { get; init; }

    /// <summary>
    /// The caller may not see the arrested victim's name (roadmap 1.27): <see cref="SuspectName"/> is the pseudonym, and
    /// the name id, record number, the arrest's copy of the person and the photo are left out.
    /// </summary>
    public bool NameWithheld { get; init; }

    /// <summary>
    /// The record's content version (1.25 PR 5), to send back as <c>expectedVersion</c> with a save; a save over a
    /// newer one is refused. It is a version at which the record and this answer's content agreed: the read model's
    /// row carries the version it was copied with, and <c>RecordVersionBehavior</c> keeps it where it is still the
    /// record's, and gives one that matches nothing where a projection has left the row behind (so a save made from
    /// the older content is refused).
    /// </summary>
    public Guid Version { get; init; }

    /// <summary>
    /// When the live lock lapses unless its holder renews it (1.25 PR 8), by the reader's agency timeout, the one a
    /// Modify of theirs would use; null when no live lock is held. Worked out at read time with the holder.
    /// </summary>
    public DateTime? LockExpiresAtUtc { get; init; }
}
