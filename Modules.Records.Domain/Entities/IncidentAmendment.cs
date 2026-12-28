namespace Modules.Records.Domain.Entities;

/// <summary>
/// An approved incident report taken for editing (roadmap 1.1 PR 3): who, when and why. It is open while its user
/// holds the report's lock, and ends when the lock is released, taken over or taken by someone else after it lapsed.
/// Owned by <see cref="Incident"/>; part of the report's history and never removed, except by sealing and expunction
/// (1.20), which must reach <see cref="Reason"/>.
/// </summary>
public sealed class IncidentAmendment
{
    public Guid Id { get; private set; }
    public Guid IncidentId { get; private set; }
    public Guid UserId { get; private set; }
    public DateTime StartedAtUtc { get; private set; }

    /// <summary>When the amendment ended; null while it is open, or when its lock lapsed and nobody took the report since.</summary>
    public DateTime? EndedAtUtc { get; private set; }

    /// <summary>When the first change was saved in it; null if nothing was changed.</summary>
    public DateTime? FirstChangedAtUtc { get; private set; }

    /// <summary>
    /// When the latest change was saved in it (post-MVP item 14): what brings the report back to Records' check. Null if
    /// nothing was changed, and on an amendment from before this was kept, which is read by <see cref="LatestChangeUtc"/>.
    /// </summary>
    public DateTime? LastChangedAtUtc { get; private set; }

    /// <summary>
    /// The time of its latest change, or null if nothing was changed in it. An amendment from before
    /// <see cref="LastChangedAtUtc"/> was kept gives its end, or its first change while its end is not recorded
    /// (<see cref="EndedAtUtc"/> stays null when a lock lapses and nobody takes the report again).
    /// </summary>
    public DateTime? LatestChangeUtc => LastChangedAtUtc ?? (FirstChangedAtUtc is null ? null : EndedAtUtc ?? FirstChangedAtUtc);

    /// <summary>Why the approved report is being changed. Shown on the report and in the audit trail.</summary>
    public string Reason { get; private set; } = string.Empty;

    public bool IsEnded => EndedAtUtc is not null;

    private IncidentAmendment() { } // EF

    internal IncidentAmendment(Guid incidentId, Guid userId, DateTime nowUtc, string reason)
    {
        Id           = Guid.NewGuid();
        IncidentId   = incidentId;
        UserId       = userId;
        StartedAtUtc = nowUtc;
        Reason       = reason;
    }

    internal void End(DateTime nowUtc) => EndedAtUtc ??= nowUtc;

    /// <summary>Records a change saved in the amendment, its first and its latest; true when it is the first.</summary>
    internal bool NoteChange(DateTime nowUtc)
    {
        LastChangedAtUtc = nowUtc;
        if (FirstChangedAtUtc is not null)
            return false;
        FirstChangedAtUtc = nowUtc;
        return true;
    }
}
