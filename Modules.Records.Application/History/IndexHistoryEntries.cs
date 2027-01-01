using Modules.Records.Domain.Common.History;

namespace Modules.Records.Application.History;

/// <summary>What one record, or one detail row, holds in a field now.</summary>
/// <param name="Value">With the words its codes and its address have today.</param>
/// <param name="Source">The report the detail row says it came from.</param>
/// <param name="IsRemoved">The detail row was removed: what it said last is on no page.</param>
internal sealed record IndexHeld(
    Guid RecordId, Guid? ItemId, IndexFactField Field, IndexFactValue Value, IndexFactMaking Made, SourceReport? Source, bool IsRemoved = false);

/// <summary>
/// Turns the facts of one field into what a reader is told of it (roadmap 1.29, D15): what is hidden from them is dropped first, and the first entry, the kinds, the
/// dates and what is left to say are worked out again from the rest. So the answer is the one they would get if the hidden fact had never been recorded, and
/// nothing in it tells that there is one.
/// <para>
/// One case can't be made so: a report closed to them by a mark that is no seal can have given the value that the record still shows everybody. That value is
/// told as an edit with no report, on the day it was recorded.
/// </para>
/// </summary>
/// <param name="sealedReports">See <see cref="IndexFactOrder.SealedReportsAsync"/>.</param>
/// <param name="mergesTold">The merges of records that the reader may open, both of them: an entry of any other does not say that it came with one.</param>
/// <param name="namesNow">The record each other name was merged into, where it was: an employer or a contact is the same one still (D13).</param>
/// <param name="tellsErrors">The reader may be told that a value was wrong (D18).</param>
/// <param name="namesMeant">By the fact, the employer or the contact that one means which names another record: the two were merged when it was recorded, and are not any more.</param>
internal sealed class IndexHistoryEntries(
    IndexFactDays days, IReadOnlySet<Guid> sealedReports, IReadOnlySet<Guid> mergesTold, IReadOnlyDictionary<Guid, Guid> namesNow, bool tellsErrors,
    IReadOnlyDictionary<Guid, Guid>? namesMeant = null)
{
    /// <param name="seen">The facts of it that the reader may see, those of an undone merge and those in error too.</param>
    /// <param name="hidden">The others. Only what the record still shows everybody, and a day that one of them moved, are taken from these.</param>
    /// <param name="asShown">For what the record showed on a day: with what an undone merge gave.</param>
    public IReadOnlyList<IndexHistoryEntry> Of(IndexHeld held, IReadOnlyList<IndexFact> seen, IReadOnlyList<IndexFact> hidden, bool asShown)
    {
        ArgumentNullException.ThrowIfNull(held);
        ArgumentNullException.ThrowIfNull(seen);
        ArgumentNullException.ThrowIfNull(hidden);

        // D8: black is wrong only while the correction that says so is there and may be read.
        var corrected = seen.Select(f => f.CorrectsFactId).OfType<Guid>().ToHashSet();
        bool InError(IndexFact fact) => fact.InErrorAtUtc is not null && corrected.Contains(fact.Id);
        bool IsHeld(IndexFact fact) => ValueOf(held.Field, fact) == held.Value.Value && fact.Text == held.Value.Text;

        var told = seen.Where(f => (asShown || f.UndoneAtUtc is null) && (tellsErrors || !InError(f))).ToList();
        var isExplained = held.Value.IsBlank
            || IndexFactOrder.ByWhatTheRecordShows(seen.Where(f => !InError(f) && IndexFactOrder.IsOpenIfRight(f, sealedReports)), days).LastOrDefault() is { } shows && IsHeld(shows);
        var gaveIt = isExplained ? null : IndexFactOrder.ByWhatTheRecordShows(hidden.Where(f => f.UndoneAtUtc is null && IsHeld(f)), days).LastOrDefault();
        // What a removed row said last is on no page: it stays as hidden as the fact that gave it.
        var isHiddenToo = held.IsRemoved && gaveIt is not null;
        var standIn = isHiddenToo ? null : gaveIt;

        if (told.Count == 0 && standIn is null)
            return held.Value.IsBlank || isHiddenToo ? [] : [First(held)];

        // What is not told of the seen ones moved no day either: a merge that was undone, where only what the record showed has it.
        var dates = DatesOf(held, told, [.. hidden, .. seen.Except(told)], standIn);
        var entries = new List<IndexHistoryEntry>();
        // Where the record itself said last what it says: a report older than that, or an import beside it, never changed it.
        var said = -1;
        var onlyFirst = false;
        // Last what the record shows, which is not where that fact's own date, one of the hidden report's, would put it.
        foreach (var fact in IndexFactOrder.ByWhatTheRecordShows(told, days).Concat(standIn is null ? [] : [standIn]))
        {
            var isShown = fact.ShownFromUtc is not null;
            var before = !isShown ? entries.LastOrDefault() : said < 0 ? null : entries[said];
            // An undoing with nothing before it put back what the record had said all along: the merge was older than the store, or it is not told.
            var isBack = fact is { Kind: IndexFactKinds.Unmerged, UndoneAtUtc: null } && before is null;
            var entry = isBack ? First(held) with { Value = ValueOf(held.Field, fact), Text = fact.Text, Label = fact.Label, Date = dates[fact.Id] }
                : Entry(held, fact, before, dates[fact.Id], asShown, isStandIn: ReferenceEquals(fact, standIn)) with { InError = InError(fact) };
            // Nothing was there to take off, or the record said the same already: what stood between is hidden, or was undone.
            if (entry.IsBlank && before?.IsBlank != false || isShown && fact.Kind != IndexFactKinds.First && before is not null && Repeats(entry, before))
                continue;
            if (isShown && entry.IsBlank)
                entries[said] = before! with { TakenOff = entry.Date };
            onlyFirst = entries.Count == 0 && (fact.Kind == IndexFactKinds.First || isBack) && IsHeld(fact);
            entries.Add(entry);
            if (isShown)
                said = entries.Count - 1;
        }
        // The record has said the same since it was made, which takes no fact: the one there is was written beside another that is not told.
        if (onlyFirst && standIn is null)
            return [First(held)];
        // The previous version of the software saved it, while it was back, and kept no fact of it.
        if (!isExplained && !isHiddenToo && standIn is null)
            entries.Add(First(held) with
            {
                Kind = said < 0 || entries[said].IsBlank ? IndexFactKinds.Filled : IndexFactKinds.Changed, KindSaidBy = IndexFactSaidBy.Nobody, Date = IndexFactDate.NotKnown,
                RecordedAtUtc = null, RecordedByUserId = null, RecordedByAgencyId = null, ShownFromUtc = null,
            });
        return entries;
    }

    /// <summary>The value stands as its first (D5, D10): since the record was made, by whoever made it.</summary>
    private IndexHistoryEntry First(IndexHeld held) => new(
        held.RecordId, IndexFactKinds.First, IndexFactSaidBy.Default, held.Value.Value, held.Value.Text, held.Value.Label, held.Made.DateIn(days), null, null,
        held.Made.AtUtc, held.Made.ByUserId, held.Made.ByAgencyId, held.Source, null, held.Made.AtUtc)
    {
        SealedSince = IsSealed(held.Source),
    };

    private IndexHistoryEntry Entry(IndexHeld held, IndexFact fact, IndexHistoryEntry? before, IndexFactDate date, bool asShown, bool isStandIn)
    {
        var value = ValueOf(held.Field, fact);
        var kind = KindOf(held, fact, value, before, asShown, isStandIn);
        return new IndexHistoryEntry(
            fact.SubjectId, kind,
            kind == fact.Kind ? fact.KindSaidBy : kind == IndexFactKinds.Changed && held.Field.Identity ? IndexFactSaidBy.Nobody : IndexFactSaidBy.Default,
            value, fact.Text, fact.Label, date, isStandIn ? null : fact.EndEarliestOn, isStandIn ? null : fact.EndLatestOn,
            fact.RecordedAtUtc, fact.RecordedByUserId, fact.RecordedByAgencyId, isStandIn ? null : fact.Source, isStandIn ? null : fact.AlsoSource, fact.ShownFromUtc)
        {
            Undone = fact.UndoneAtUtc is not null,
            SealedSince = !isStandIn && (fact.ClosedByOrderLineId is not null || IsSealed(fact.Source) || IsSealed(fact.AlsoSource)),
        };
    }

    private bool IsSealed(SourceReport? report) => report is not null && sealedReports.Contains(report.OwnerId);

    /// <summary>What sort of entry it is among those the reader is told of, as the save works it out among all (D7).</summary>
    private string KindOf(IndexHeld held, IndexFact fact, string? value, IndexHistoryEntry? before, bool asShown, bool isStandIn)
    {
        if (value is null && fact.Text is null)
            return IndexFactKinds.Emptied;
        var isTold = !isStandIn && fact.Kind switch
        {
            IndexFactKinds.Merged => IsTold(fact),
            // Without what the merge gave, which only what the record showed on a day tells, nothing was undone.
            IndexFactKinds.Unmerged => asShown && IsTold(fact),
            // To who may not know that something was wrong, a correction is an entry like any other, with the date it took over (D18).
            IndexFactKinds.Corrected => tellsErrors,
            IndexFactKinds.First or IndexFactKinds.Imported => true,
            _ => false,
        };
        if (isTold || fact.Kind == IndexFactKinds.First)
            return fact.Kind;
        if (before is null)
            // A detail row begins with what it said first. A field of the record was blank until then.
            return held.ItemId is null || fact.Kind == IndexFactKinds.Filled ? IndexFactKinds.Filled : IndexFactKinds.First;
        return before.IsBlank ? IndexFactKinds.Filled
            : before.Value == value && before.Text == fact.Text ? IndexFactKinds.SeenAgain
            : IndexFactKinds.Changed;
    }

    private bool IsTold(IndexFact fact) => fact.MergeId is { } merge && mergesTold.Contains(merge);

    /// <summary>The value with the name an employer or a contact goes by now: moving that link with a merge was no change of it, and wrote no fact.</summary>
    private string? ValueOf(IndexFactField field, IndexFact fact)
    {
        if (fact is not { Value: { } value, RefersToNameId: { } name } || !field.IsOfItem)
            return fact.Value;
        var meant = namesMeant?.GetValueOrDefault(fact.Id, name) ?? name;
        return value.Replace(name.ToString("D"), namesNow.GetValueOrDefault(meant, meant).ToString("D"), StringComparison.Ordinal);
    }

    /// <summary>
    /// The date of each fact that is told. The save dates an edit no earlier than the newest day its field has already, as two agencies' days can differ: where that day is that of
    /// a fact that is not told, the edit goes back to its own, and so does the next one that it had moved in turn. What is told as an edit, because the report or the other
    /// record that gave it is closed to the reader, is of the day it was recorded: its date is from there. So is what an undoing that is not told of left beside what it took off:
    /// a day before the one it was recorded on would say that something stood between.
    /// </summary>
    private Dictionary<Guid, IndexFactDate> DatesOf(IndexHeld held, IReadOnlyList<IndexFact> told, IReadOnlyList<IndexFact> notTold, IndexFact? standIn)
    {
        var dates = new Dictionary<Guid, IndexFactDate>();
        DateOnly? newest = null;
        IndexFact? before = null;
        foreach (var fact in told.Concat(standIn is null ? [] : [standIn]).OrderBy(f => f.RecordedAtUtc).ThenByDescending(f => f.Kind == IndexFactKinds.First))
        {
            var date = IndexFactDate.Of(fact);
            var isOfTheDay = fact.Kind is IndexFactKinds.Changed or IndexFactKinds.Filled or IndexFactKinds.Emptied or IndexFactKinds.SeenAgain
                && fact.ShownFromUtc is not null && date is { Basis: IndexFactDateBases.Recorded, EarliestOn: not null };
            var isToldAsAnEdit = ReferenceEquals(fact, standIn) || !IsTold(fact)
                && (fact.Kind == IndexFactKinds.Merged || fact.Kind == IndexFactKinds.Unmerged && before is not null && (fact.Value, fact.Text) != (before.Value, before.Text));
            if (isToldAsAnEdit || isOfTheDay && notTold.Any(h => h.RecordedAtUtc <= fact.RecordedAtUtc && h.LatestOn == date.LatestOn))
            {
                var day = days.Of(fact.JurisdictionId, fact.RecordedByAgencyId ?? held.Made.AgencyId, fact.RecordedAtUtc);
                date = IndexFactDate.RecordedOn(newest > day ? newest.Value : day);
            }
            dates[fact.Id] = date;
            if (fact.ShownFromUtc is not null)
                before = fact;
            if (!(newest >= date.LatestOn))
                newest = date.LatestOn ?? newest;
        }
        return dates;
    }

    /// <summary>The same value from no other report: the record said so already.</summary>
    private static bool Repeats(IndexHistoryEntry entry, IndexHistoryEntry before) =>
        entry.SaysTheSameAs(before) && (entry.InError, entry.Undone) == (before.InError, before.Undone)
        && new[] { entry.Source, entry.AlsoSource }.All(report => report is null || report == before.Source || report == before.AlsoSource);
}
