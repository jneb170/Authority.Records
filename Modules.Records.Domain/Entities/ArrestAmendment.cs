namespace Modules.Records.Domain.Entities;

/// <summary>
/// An approved arrest report taken for editing (roadmap 1.1, the owner's ruling on #501): who, when and why, as
/// <see cref="IncidentAmendment"/> records it for an incident report. It is open while its user holds the arrest's lock,
/// and ends when the lock is released, taken over or taken by someone else after it lapsed. Owned by <see cref="Arrest"/>;
/// part of the report's history and never removed, except by sealing and expunction (1.20), which must reach
/// <see cref="Reason"/>.
/// </summary>
public sealed class ArrestAmendment
{
    public Guid Id { get; private set; }
    public Guid ArrestId { get; private set; }
    public Guid UserId { get; private set; }
    public DateTime StartedAtUtc { get; private set; }

    /// <summary>When the amendment ended; null while it is open, or when its lock lapsed and nobody took the arrest since.</summary>
    public DateTime? EndedAtUtc { get; private set; }

    /// <summary>When the first change was saved in it; null if nothing was changed.</summary>
    public DateTime? FirstChangedAtUtc { get; private set; }

    /// <summary>Why the approved arrest report is being changed. Shown on the report and in the audit trail.</summary>
    public string Reason { get; private set; } = string.Empty;

    public bool IsEnded => EndedAtUtc is not null;

    private ArrestAmendment() { } // EF

    internal ArrestAmendment(Guid arrestId, Guid userId, DateTime nowUtc, string reason)
    {
        Id           = Guid.NewGuid();
        ArrestId     = arrestId;
        UserId       = userId;
        StartedAtUtc = nowUtc;
        Reason       = reason;
    }

    internal void End(DateTime nowUtc) => EndedAtUtc ??= nowUtc;

    /// <summary>Records the first change saved in the amendment; true when this is it.</summary>
    internal bool NoteChange(DateTime nowUtc)
    {
        if (FirstChangedAtUtc is not null)
            return false;
        FirstChangedAtUtc = nowUtc;
        return true;
    }
}
