using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// One agency's hazard note on a place: a dog, a gate code, a history of weapons (roadmap 1.12, D17). Its own aggregate, owned by the agency
/// that wrote it and kept to it by the agency filter, pointing at the shared <see cref="Location"/>: writing one never waits on another
/// agency's lock on the location, and other agencies learn of it only where its own setting shares it.
/// </summary>
/// <remarks>
/// A note is about the premises and names no person (a person's caution belongs on their name record) and no report. It has to be looked at
/// again: <see cref="ReviewOn"/> is the day by which, and one that nobody reviewed goes out of view some days after it. It is never deleted: one that
/// no longer holds is removed with a reason and kept, since what officers were told of a place can matter when a use of force is reviewed.
/// Where it was learned is said once, when it is written: a report behind it has to stay known to the court order that reaches that report, also
/// when somebody who may not see the report changes the note.
/// </remarks>
public sealed class PremiseNote : AggregateRoot, IMultiTenant, IAgencyOwned, IContentVersioned
{
    public const int CategoryCodeMaxLength = 100;
    public const int RemarksMaxLength = 500;
    public const int RemovedReasonMaxLength = 500;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid LocationId { get; private set; }

    /// <summary>The value of an item of the writing agency's <c>PremiseHazard</c> picklist, so the note keeps its meaning when the agency words the item otherwise.</summary>
    public string CategoryCode { get; private set; } = string.Empty;

    /// <summary>Free text: never in an exception, a print, an export or a list of locations.</summary>
    public string? Remarks { get; private set; }

    /// <summary>One of <see cref="PremiseNoteSources"/>.</summary>
    public string SourceType { get; private set; } = string.Empty;
    public string? SourceOwnerType { get; private set; }
    public Guid? SourceOwnerId { get; private set; }

    /// <summary>The day by which somebody has to say that the note still holds, in the agency's calendar.</summary>
    public DateOnly ReviewOn { get; private set; }

    public DateTime WrittenAtUtc { get; private set; }
    public Guid WrittenByUserId { get; private set; }

    /// <summary>When it was last reviewed or changed since it was written.</summary>
    public DateTime? ReviewedAtUtc { get; private set; }
    public Guid? ReviewedByUserId { get; private set; }

    public DateTime? RemovedAtUtc { get; private set; }
    public Guid? RemovedByUserId { get; private set; }
    public string? RemovedReason { get; private set; }

    public Guid ContentVersion { get; private set; }

    public bool IsRemoved => RemovedAtUtc.HasValue;

    /// <summary>The report it was learned from. None where it was learned otherwise, and where a court order has taken the report.</summary>
    public SourceReport? Source =>
        SourceOwnerType is not null && SourceOwnerId is { } id ? new SourceReport(SourceOwnerType, id) : null;

    private PremiseNote() { } // EF Core materialization: must not raise events.

    /// <param name="reviewOn">The day by which it has to be reviewed.</param>
    public PremiseNote(
        Guid jurisdictionId,
        Guid agencyId,
        Guid locationId,
        string categoryCode,
        string? remarks,
        string sourceType,
        SourceReport? source,
        DateOnly reviewOn,
        Guid userId)
    {
        if (jurisdictionId == Guid.Empty)
            throw new ArgumentException("Jurisdiction is required.", nameof(jurisdictionId));
        if (agencyId == Guid.Empty)
            throw new ArgumentException("Agency is required.", nameof(agencyId));
        if (locationId == Guid.Empty)
            throw new ArgumentException("Location is required.", nameof(locationId));

        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        LocationId = locationId;
        CategoryCode = Category(categoryCode);
        Remarks = Text(remarks);
        SourceType = PremiseNoteSources.Find(sourceType)
            ?? throw new DomainException("premise-note.source", "Say where the note was learned.");
        if (source is not null && SourceType != PremiseNoteSources.Report)
            throw new DomainException("premise-note.source", "Only a note learned from a report names one.");
        if (source is null && SourceType == PremiseNoteSources.Report)
            throw new DomainException("premise-note.source", "Name the report the note was learned from.");
        SourceOwnerType = source?.OwnerType;
        SourceOwnerId = source?.OwnerId;
        ReviewOn = reviewOn;
        WrittenAtUtc = DateTime.UtcNow;
        WrittenByUserId = userId;
        MarkContentChanged();

        AddDomainEvent(new PremiseNoteWrittenDomainEvent(Id, LocationId, CategoryCode, SourceType, ReviewOn, userId, Remarks));
    }

    /// <summary>
    /// Refuses a change made from an older version of the note than <paramref name="expected"/>, so that nobody reviews what they have not read.
    /// </summary>
    /// <param name="given">The version the note was given to the caller by: its own, unless something in it is hidden from them.</param>
    public static void EnsureVersion(Guid given, Guid? expected)
    {
        if (expected != given)
            throw new RecordVersionConflictException("hazard note");
    }

    /// <summary>
    /// What the note says now, by somebody who has looked at it: whoever sends it back as it is has reviewed it, and so has whoever corrects it. The
    /// next review is due by <paramref name="reviewOn"/>, and one that had gone out of view is shown again.
    /// </summary>
    public void Review(string categoryCode, string? remarks, DateOnly reviewOn, Guid userId)
    {
        EnsureNotRemoved();
        var (category, text) = (Category(categoryCode), Text(remarks));
        var changed = !string.Equals(category, CategoryCode, StringComparison.Ordinal) || !string.Equals(text, Remarks, StringComparison.Ordinal);

        CategoryCode = category;
        Remarks = text;
        ReviewOn = reviewOn;
        ReviewedAtUtc = DateTime.UtcNow;
        ReviewedByUserId = userId;
        MarkContentChanged();
        AddDomainEvent(changed
            ? new PremiseNoteChangedDomainEvent(Id, LocationId, CategoryCode, ReviewOn, userId, Remarks)
            : new PremiseNoteReviewedDomainEvent(Id, LocationId, CategoryCode, ReviewOn, userId));
    }

    /// <summary>Takes a note that no longer holds out of view. It stays, shown as removed to whoever asks for the place's past notes.</summary>
    public void Remove(string reason, Guid userId)
    {
        EnsureNotRemoved();
        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("premise-note.reason", "Say why the note is being removed.");
        var text = reason.Trim();
        if (text.Length > RemovedReasonMaxLength)
            throw new DomainException("premise-note.reason", $"The reason cannot be longer than {RemovedReasonMaxLength} characters.");

        RemovedAtUtc = DateTime.UtcNow;
        RemovedByUserId = userId;
        RemovedReason = text;
        MarkContentChanged();
        AddDomainEvent(new PremiseNoteRemovedDomainEvent(Id, LocationId, CategoryCode, userId, text));
    }

    /// <summary>After its review day: still shown, and marked so.</summary>
    /// <param name="today">The writing agency's calendar date.</param>
    public static bool IsDueOn(DateOnly reviewOn, DateOnly today) => today > reviewOn;

    /// <summary>The first day on which a note that nobody reviewed is out of view.</summary>
    /// <param name="lapseDays">The writing agency's <see cref="ConfigurationKeys.PremiseNoteLapseDays"/>.</param>
    public static DateOnly LapsesOn(DateOnly reviewOn, int lapseDays) => reviewOn.AddDays(lapseDays);

    /// <summary>The last review day that is out of view <paramref name="today"/>: a note reviewed by a later one is shown (<see cref="LapsesOn"/>).</summary>
    public static DateOnly LastLapsedReviewDay(DateOnly today, int lapseDays) => today.AddDays(-lapseDays);

    /// <inheritdoc />
    public void MarkContentChanged() => ContentVersion = Guid.NewGuid();

    /// <inheritdoc />
    public bool IsSavedSeparately(string column) => false;

    /// <summary>A removal says why; a deletion would hide what officers were told. Notes are removed, never deleted.</summary>
    public override void SoftDelete(Guid userId) =>
        throw new DomainException("premise-note.delete", "A hazard note is removed with a reason, not deleted.");

    private void EnsureNotRemoved()
    {
        if (IsRemoved)
            throw new DomainException("premise-note.removed", "This hazard note has been removed. Write a new one.");
    }

    private static string Category(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            throw new DomainException("premise-note.category", "Choose the kind of hazard.");
        var value = code.Trim();
        return value.Length <= CategoryCodeMaxLength ? value
            : throw new DomainException("premise-note.category", $"The kind of hazard cannot be longer than {CategoryCodeMaxLength} characters.");
    }

    private static string? Text(string? remarks)
    {
        var text = string.IsNullOrWhiteSpace(remarks) ? null : remarks.Trim();
        return text is null || text.Length <= RemarksMaxLength ? text
            : throw new DomainException("premise-note.remarks", $"The remarks cannot be longer than {RemarksMaxLength} characters.");
    }
}
