using Modules.Records.Domain.Common.History;

namespace Modules.Records.Application.History;

/// <summary>
/// One value of a field of an index record, as one reader may see it (roadmap 1.29, D15). Worked out from the facts that reader may see and from the value
/// the record holds, as if nothing else had ever been recorded: so it has no id, and nothing in it comes from a fact that was left out.
/// </summary>
/// <param name="RecordId">The record it was recorded on, which may have been merged into the one that was asked for (D13); always one the reader may open.</param>
/// <param name="Kind">One of <see cref="IndexFactKinds"/>.</param>
/// <param name="KindSaidBy">One of <see cref="IndexFactSaidBy"/>.</param>
/// <param name="Value">As the catalog writes it, a masked field masked. Null here and in <paramref name="Text"/>: it was taken off.</param>
/// <param name="Label">How its codes and its address read then, as the reader may see the place.</param>
/// <param name="RecordedAtUtc">When it was recorded here; null for a value the record shows that no fact explains (one the previous version saved while it was back).</param>
/// <param name="RecordedByUserId">Who recorded it. As on today's detail rows, only for their own agency to be told.</param>
/// <param name="Source">The report it came from. As on today's detail rows, whoever shows this asks first whether that report may be named (D18).</param>
/// <param name="ShownFromUtc">When the record itself began to show it; null if it never did (D11).</param>
public sealed record IndexHistoryEntry(
    Guid RecordId, string Kind, string KindSaidBy, string? Value, string? Text, string? Label,
    IndexFactDate Date, DateOnly? EndEarliestOn, DateOnly? EndLatestOn,
    DateTime? RecordedAtUtc, Guid? RecordedByUserId, Guid? RecordedByAgencyId,
    SourceReport? Source, SourceReport? AlsoSource, DateTime? ShownFromUtc)
{
    /// <summary>Somebody has said that it was wrong (D8). Only for who may read that (D18); nobody else is given the entry.</summary>
    public bool InError { get; init; }

    /// <summary>The merge that gave it was undone: the record did show it, and it was never true of it. Only in what the record showed on a day.</summary>
    public bool Undone { get; init; }

    /// <summary>Its report has been sealed since, or a custodian closed it with a sealed record. Only a custodian of records is given it.</summary>
    public bool SealedSince { get; init; }

    /// <summary>When the value was taken off its record again, where nothing else took its place (D10, rule 6).</summary>
    public IndexFactDate? TakenOff { get; init; }

    public bool IsBlank => Value is null && Text is null;

    /// <summary>Known to have ended before <paramref name="day"/>.</summary>
    public bool HadEndedBefore(DateOnly day) => EndLatestOn < day;

    internal bool SaysTheSameAs(IndexHistoryEntry other) => Value == other.Value && Text == other.Text;
}

/// <summary>What was true of a field on a day, as best anybody here knew (roadmap 1.29, D10). Never "probably", and never a value from between two.</summary>
/// <param name="LastKnown">The newest value that was there by that day (rule 1). Null: nothing was recorded before it, and <paramref name="Next"/> is the first (rule 4).</param>
/// <param name="TakenOffOn">The day it was taken off the record again, or its detail row removed, where that was by then (rule 6).</param>
/// <param name="MayHave">Values that began some time in a stretch that holds the day: "2019", for June 2019 (rule 2).</param>
/// <param name="Next">The one after the day (rule 3), which can be that it was taken off.</param>
/// <param name="Undated">Those nothing is known of the date of (rule 5).</param>
/// <param name="Always">Of a field that is true all along, every value, with when it was first recorded (rule 7); the others are empty then.</param>
public sealed record IndexAnswer(
    DateOnly Day, IndexHistoryEntry? LastKnown, DateOnly? TakenOffOn, IReadOnlyList<IndexHistoryEntry> MayHave, IndexHistoryEntry? Next,
    IReadOnlyList<IndexHistoryEntry> Undated, IReadOnlyList<IndexHistoryEntry> Always);

/// <summary>The history of one field of a record, or of one of its detail rows.</summary>
/// <param name="ItemId">The detail row; null for a field of the record itself.</param>
/// <param name="Entries">
/// The oldest first (D6), those of every record merged into this one among them, and those whose date is not known at the end. Not what an undone merge gave.
/// </param>
/// <param name="HasHistory">There is more to say than what the record shows (D15): the clock beside the field.</param>
/// <param name="RemovedOn">The day the detail row was removed from the record.</param>
public sealed record IndexFieldHistory(
    IndexFactField Field, Guid? ItemId, IReadOnlyList<IndexHistoryEntry> Entries, bool HasHistory, DateOnly? RemovedOn = null)
{
    /// <summary>Of every record's entries of a field: in the order they are told, and whether they say more than the record does. Null where there are none.</summary>
    /// <param name="held">What the record that was asked for holds now.</param>
    /// <param name="shown">An entry as the reader is shown it.</param>
    internal static IndexFieldHistory? Of(
        IndexHeld held, IReadOnlyList<IndexHistoryEntry> entries, Func<IndexHistoryEntry, IndexHistoryEntry>? shown = null, bool isRemoved = false, DateOnly? removedOn = null)
    {
        if (entries.Count == 0)
            return null;
        // By the day they count from (D6), then by when they were recorded.
        var ordered = entries.OrderBy(e => e.Date.CountsFrom is null).ThenBy(e => e.Date.CountsFrom).ThenBy(e => e.RecordedAtUtc ?? DateTime.MaxValue).ToList();
        var hasHistory = isRemoved || ordered.Exists(e => e.Value != held.Value.Value || e.Text != held.Value.Text)
            || ordered.Select(e => (e.Date.EarliestOn, e.Date.LatestOn)).Distinct().Count() > 1;
        return new IndexFieldHistory(held.Field, held.ItemId, shown is null ? ordered : [.. ordered.Select(shown)], hasHistory, removedOn);
    }

    /// <inheritdoc cref="IndexAnswer" />
    public IndexAnswer AsOf(DateOnly day)
    {
        var right = Entries.Where(e => !e.InError).ToList();
        if (Field.Timeless)
            // True all along, but a row that somebody removed says it no longer.
            return new IndexAnswer(day, null, null, [], null, [], RemovedOn < day ? [] :
                [.. right.Where(e => !e.IsBlank).GroupBy(e => (e.Value, e.Text)).Select(g => g.MinBy(e => e.RecordedAtUtc ?? DateTime.MaxValue)!)
                    .OrderBy(e => e.RecordedAtUtc ?? DateTime.MaxValue)]);

        var dated = right.Where(e => e.Date.CountsFrom is not null).ToList();
        var known = dated.LastOrDefault(e => !e.IsBlank && e.Date.LatestOn <= day);
        var takenOff = known?.TakenOff?.LatestOn is { } off && off <= day ? off : RemovedOn <= day ? RemovedOn : null;
        return new IndexAnswer(
            day, known, known is null ? null : takenOff,
            [.. dated.Where(e => !e.IsBlank && !(e.Date.LatestOn <= day) && !(e.Date.EarliestOn > day))],
            dated.Find(e => e.Date.EarliestOn > day),
            [.. right.Where(e => e.Date.CountsFrom is null)], []);
    }
}

/// <summary>What one record showed on a day.</summary>
public enum IndexRecordShowed
{
    /// <summary>These values.</summary>
    Values,

    /// <summary>There was no such record yet.</summary>
    NotMade,

    /// <summary>It was there, and nobody kept what it said before <see cref="IndexRecordOnDay.BeganOn"/>.</summary>
    NotKept,

    /// <summary>It had been merged into another record, which answers for it from then on.</summary>
    Merged,
}

/// <param name="ItemId">The detail row it is of; null for a field of the record itself.</param>
public sealed record IndexShownValue(IndexFactField Field, Guid? ItemId, IndexHistoryEntry Entry);

/// <summary>What one record showed on a day, under its own number (roadmap 1.29, D11): what was wrong, or came with a merge that was undone, included and marked.</summary>
/// <param name="BeganOn">The day the store began, where the record is older.</param>
/// <param name="Values">Its fields that were not blank and the detail rows that were on it.</param>
public sealed record IndexRecordOnDay(Guid RecordId, IndexRecordShowed Showed, DateOnly? BeganOn, IReadOnlyList<IndexShownValue> Values);

/// <summary>
/// The history of one index record as one reader may see it (roadmap 1.29, D10, D11, D13, D15). For whoever builds the page, the print and the route on it
/// (PRs 5 and 6): it is made by a reader of one kind of record, <see cref="NameHistoryReader"/>.
/// </summary>
public sealed class IndexHistory
{
    private readonly IReadOnlyList<IndexRecordTrail>? _trails;
    private readonly Func<DateOnly, DateTime> _endOf;

    /// <param name="trails">What each record showed; null for a reader who may not be told that a value was wrong.</param>
    /// <param name="endOf">When a day is over, where the reader is.</param>
    internal IndexHistory(Guid recordId, IReadOnlyList<IndexFieldHistory> fields, IReadOnlyList<IndexRecordTrail>? trails, Func<DateOnly, DateTime> endOf) =>
        (RecordId, Fields, _trails, _endOf) = (recordId, fields, trails, endOf);

    public Guid RecordId { get; }

    /// <summary>Every field and every detail row that says or said something, removed rows too.</summary>
    public IReadOnlyList<IndexFieldHistory> Fields { get; }

    /// <summary>
    /// What the record showed at the end of <paramref name="day"/>, and each record merged into it by itself (D11). Null for a reader who may not be told that a value
    /// was wrong (D18): this answer would tell them, so nobody tells them that there is one.
    /// </summary>
    public IReadOnlyList<IndexRecordOnDay>? ShownOn(DateOnly day) => _trails?.Select(t => t.At(_endOf(day))).ToList();
}
