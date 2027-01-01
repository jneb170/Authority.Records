using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// One row of repeating detail on a master name record: an alias, an extra date of birth, an
/// identifier and so on. Rows belong to their <see cref="Name"/> and change only through it,
/// under its lock rules.
/// <para>
/// Rows record who entered them, when, and optionally the report the detail came from, so an
/// investigator can later ask "where did we get this". Removing a row keeps it with who removed
/// it and when; it no longer counts as current detail, but the record of it stays, which a
/// later merge and unmerge rely on.
/// </para>
/// </summary>
public abstract class NameProfileItem : Entity
{
    public Guid NameId { get; private set; }
    public Guid JurisdictionId { get; private set; }

    public DateTime RecordedAtUtc { get; private set; }
    public Guid RecordedByUserId { get; private set; }

    public string? SourceOwnerType { get; private set; }
    public Guid? SourceOwnerId { get; private set; }

    public DateTime? RemovedAtUtc { get; private set; }
    public Guid? RemovedByUserId { get; private set; }

    public bool IsRemoved => RemovedAtUtc.HasValue;

    public SourceReport? Source =>
        SourceOwnerType is not null && SourceOwnerId is { } id ? new SourceReport(SourceOwnerType, id) : null;

    /// <summary>The <see cref="Common.NameProfileItemKinds"/> value for this row.</summary>
    public abstract string Kind { get; }

    protected NameProfileItem()
    {
    }

    protected NameProfileItem(Guid nameId, Guid jurisdictionId, Guid recordedByUserId, SourceReport? source)
    {
        Id = Guid.NewGuid();
        NameId = nameId;
        JurisdictionId = jurisdictionId;
        RecordedAtUtc = DateTime.UtcNow;
        RecordedByUserId = recordedByUserId;
        SourceOwnerType = source?.OwnerType;
        SourceOwnerId = source?.OwnerId;
    }

    internal void MarkRemoved(Guid userId)
    {
        if (IsRemoved)
            return;

        RemovedAtUtc = DateTime.UtcNow;
        RemovedByUserId = userId;
    }

    /// <summary>The row moves to another name, by a merge or an unmerge. Who recorded it and from where stay.</summary>
    internal void MoveTo(Guid nameId) => NameId = nameId;

    /// <summary>An unmerge puts back a row the merge had removed.</summary>
    internal void Unremove()
    {
        RemovedAtUtc = null;
        RemovedByUserId = null;
    }

    /// <summary>
    /// Takes a newer source when one is given; an edit without a report keeps the original one.
    /// </summary>
    protected void TakeSource(SourceReport? source)
    {
        if (source is null)
            return;

        SourceOwnerType = source.OwnerType;
        SourceOwnerId = source.OwnerId;
    }

    protected static string Required(string? value, string field)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            throw new DomainException("name.profile.required", $"{field} is required.");
        return trimmed;
    }

    protected static string? Optional(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    /// <summary>
    /// Neither date is after the acting agency's today. A date the row already holds is left alone: names are shared between
    /// agencies in different time zones, and what one of them saved as its today can be tomorrow in another's.
    /// </summary>
    internal static void EnsureNotFuture(
        AgencyCalendar calendar, DateTime? fromDate, DateTime? toDate, DateTime? storedFromDate = null, DateTime? storedToDate = null)
    {
        var today = calendar.Today;
        if (fromDate?.Date > today && fromDate?.Date != storedFromDate?.Date)
            throw new DomainException("name.profile.date.future", "A start date cannot be in the future.");
        if (toDate?.Date > today && toDate?.Date != storedToDate?.Date)
            throw new DomainException("name.profile.date.future", "An end date cannot be in the future.");
    }

    internal static void EnsureDateRange(DateTime? fromDate, DateTime? toDate)
    {
        if (fromDate.HasValue && toDate.HasValue && toDate.Value.Date < fromDate.Value.Date)
            throw new DomainException("name.profile.date.range", "The end date cannot be before the start date.");
    }
}
