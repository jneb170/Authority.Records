using Modules.Records.Domain.Common.History;

namespace Modules.Records.Application.History;

/// <summary>A merge as it touched one detail row, or one record.</summary>
/// <param name="From">The record that was retired.</param>
/// <param name="To">The one that survived.</param>
internal sealed record IndexMergeSpan(DateTime MergedAtUtc, DateTime? UndoneAtUtc, Guid From, Guid To)
{
    /// <summary>It stood at that moment.</summary>
    public bool Holds(DateTime beforeUtc) => MergedAtUtc < beforeUtc && !(UndoneAtUtc < beforeUtc);
}

/// <summary>A detail row through time: whose it was, what it said, and when it was not shown.</summary>
/// <param name="NameId">The record it is on now.</param>
/// <param name="Moves">The merges that moved it, the oldest first.</param>
/// <param name="Gaps">The merges that took it off and, undone, put it back.</param>
/// <param name="Said">What each field of it said, the oldest first.</param>
internal sealed record IndexRowTrail(
    Guid ItemId, Guid NameId, DateTime? RemovedAtUtc, IReadOnlyList<IndexMergeSpan> Moves, IReadOnlyList<IndexMergeSpan> Gaps,
    IReadOnlyList<(IndexFactField Field, IReadOnlyList<IndexHistoryEntry> Entries)> Said)
{
    /// <summary>The record it was on: the one that the last merge standing then had moved it to, else the one that the next merge took it from.</summary>
    public Guid HolderAt(DateTime beforeUtc) =>
        Moves.LastOrDefault(m => m.Holds(beforeUtc))?.To ?? Moves.FirstOrDefault(m => m.MergedAtUtc >= beforeUtc)?.From ?? NameId;

    public bool IsShownAt(DateTime beforeUtc) => !(RemovedAtUtc < beforeUtc) && !Gaps.Any(g => g.Holds(beforeUtc));
}

/// <summary>What one record showed through time (roadmap 1.29, D11), from the facts and the detail rows one reader may see.</summary>
/// <param name="BeganOn">The day the store began, where the record is older than that, and <paramref name="BeganAtUtc"/> the moment.</param>
/// <param name="Retired">The merges into another record.</param>
/// <param name="Said">What each field of the record itself said, the oldest first.</param>
/// <param name="Rows">Every detail row that is or was on it.</param>
internal sealed record IndexRecordTrail(
    Guid RecordId, DateTime MadeAtUtc, DateTime BeganAtUtc, DateOnly? BeganOn, IReadOnlyList<IndexMergeSpan> Retired,
    IReadOnlyList<(IndexFactField Field, IReadOnlyList<IndexHistoryEntry> Entries)> Said, IReadOnlyList<IndexRowTrail> Rows)
{
    /// <param name="beforeUtc">The end of the day.</param>
    public IndexRecordOnDay At(DateTime beforeUtc)
    {
        if (MadeAtUtc >= beforeUtc)
            return Nothing(IndexRecordShowed.NotMade);
        if (Retired.Any(m => m.Holds(beforeUtc)))
            return Nothing(IndexRecordShowed.Merged);
        if (BeganOn is not null && BeganAtUtc >= beforeUtc)
            return Nothing(IndexRecordShowed.NotKept) with { BeganOn = BeganOn };

        var own = Said.Select(s => (s.Field, ItemId: (Guid?)null, Entry: LastOf(s.Entries)));
        var rows = Rows.Where(r => r.HolderAt(beforeUtc) == RecordId && r.IsShownAt(beforeUtc))
            .SelectMany(r => r.Said.Select(s => (s.Field, ItemId: (Guid?)r.ItemId, Entry: LastOf(s.Entries))));
        return new IndexRecordOnDay(RecordId, IndexRecordShowed.Values, BeganOn: null,
            [.. own.Concat(rows).Where(x => x.Entry is { IsBlank: false }).Select(x => new IndexShownValue(x.Field, x.ItemId, x.Entry!))]);

        // By when the record began to show it, whatever day the value is of.
        IndexHistoryEntry? LastOf(IReadOnlyList<IndexHistoryEntry> entries) =>
            entries.Where(e => e.ShownFromUtc < beforeUtc).OrderBy(e => e.ShownFromUtc).LastOrDefault();
        IndexRecordOnDay Nothing(IndexRecordShowed showed) => new(RecordId, showed, BeganOn: null, []);
    }
}
