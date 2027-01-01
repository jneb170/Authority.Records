using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.Common.History;

/// <summary>
/// One dated value of something that changes over time: a person's address, a vehicle's
/// plate, a description. Concrete entries add typed value columns and say when two values are
/// the same. Entries are append-only: a correction is a new entry, never an edit, so the
/// history shows what was believed and when.
/// <para>
/// The previous value is not stored on the entry. <see cref="DatedHistory{TEntry}"/> works it
/// out from the ordered list, so it stays right when a backdated entry arrives later.
/// </para>
/// </summary>
public abstract class DatedHistoryEntry : Entity, IMultiTenant
{
    public Guid JurisdictionId { get; private set; }

    /// <summary>The record the value belongs to (a NameId, VehicleId, ...).</summary>
    public Guid SubjectId { get; private set; }

    /// <summary>The date the value took effect. Stored as a date; any time part is dropped.</summary>
    public DateTime EffectiveDate { get; private set; }

    public DateTime RecordedAtUtc { get; private set; }
    public Guid RecordedByUserId { get; private set; }

    public string? SourceOwnerType { get; private set; }
    public Guid? SourceOwnerId { get; private set; }

    public SourceReport? Source =>
        SourceOwnerType is not null && SourceOwnerId is { } id ? new SourceReport(SourceOwnerType, id) : null;

    protected DatedHistoryEntry()
    {
    }

    protected DatedHistoryEntry(
        Guid jurisdictionId,
        Guid subjectId,
        DateTime effectiveDate,
        Guid recordedByUserId,
        SourceReport? source,
        DateTime? recordedAtUtc = null)
    {
        if (jurisdictionId == Guid.Empty)
            throw new ArgumentException("Jurisdiction is required.", nameof(jurisdictionId));
        if (subjectId == Guid.Empty)
            throw new ArgumentException("Subject is required.", nameof(subjectId));

        var recordedAt = recordedAtUtc ?? DateTime.UtcNow;
        // The furthest ahead any place's calendar runs (UTC+14): an agency's own day is checked where the entry is made.
        if (effectiveDate.Date > recordedAt.AddHours(14).Date)
            throw new ArgumentOutOfRangeException(nameof(effectiveDate), effectiveDate, "A value cannot take effect in the future.");

        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        SubjectId = subjectId;
        EffectiveDate = effectiveDate.Date;
        RecordedAtUtc = recordedAt;
        RecordedByUserId = recordedByUserId;
        SourceOwnerType = source?.OwnerType;
        SourceOwnerId = source?.OwnerId;
    }

    /// <summary>True when this entry holds the same value as <paramref name="other"/> (dates and sources aside).</summary>
    public abstract bool HasSameValueAs(DatedHistoryEntry other);
}
