namespace Modules.Records.Domain.Common.History;

/// <summary>
/// The history of one subject's value, ordered by effective date and, for the same date, by
/// when it was recorded (a same-day correction wins). Answers "what is it now", "what was it
/// on this date" and "what did it change from", and appends new entries.
/// </summary>
public sealed class DatedHistory<TEntry> where TEntry : DatedHistoryEntry
{
    private readonly List<TEntry> _entries;

    public DatedHistory(IEnumerable<TEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        _entries = entries.ToList();

        if (_entries.Select(e => (e.JurisdictionId, e.SubjectId)).Distinct().Count() > 1)
            throw new ArgumentException("A history holds the entries of one subject.", nameof(entries));

        Sort();
    }

    /// <summary>Oldest first.</summary>
    public IReadOnlyList<TEntry> Entries => _entries;

    public TEntry? Current => _entries.Count == 0 ? null : _entries[^1];

    /// <summary>The value in effect on <paramref name="date"/>, or null if none had taken effect yet.</summary>
    public TEntry? AsOf(DateTime date)
    {
        var day = date.Date;
        return _entries.LastOrDefault(e => e.EffectiveDate <= day);
    }

    /// <summary>The value <paramref name="entry"/> replaced, or null for the first value.</summary>
    public TEntry? PreviousOf(TEntry entry)
    {
        var index = _entries.IndexOf(entry);
        if (index < 0)
            throw new ArgumentException("The entry is not part of this history.", nameof(entry));

        return index == 0 ? null : _entries[index - 1];
    }

    /// <summary>
    /// Appends <paramref name="entry"/>. When the value in effect on its date is already the
    /// same, nothing is recorded. A backdated entry takes its place in the order; it becomes
    /// current only if nothing later has taken effect.
    /// </summary>
    public DatedHistoryChange<TEntry> Record(TEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (_entries.Contains(entry))
            throw new InvalidOperationException("The entry is already recorded.");

        if (_entries.Count > 0
            && (_entries[0].JurisdictionId != entry.JurisdictionId || _entries[0].SubjectId != entry.SubjectId))
            throw new ArgumentException("The entry belongs to a different subject.", nameof(entry));

        var inEffect = _entries.LastOrDefault(e => Precedes(e, entry));
        if (inEffect is not null && inEffect.HasSameValueAs(entry))
            return new DatedHistoryChange<TEntry>(null, inEffect, BecameCurrent: false);

        _entries.Add(entry);
        Sort();

        return new DatedHistoryChange<TEntry>(entry, inEffect, BecameCurrent: ReferenceEquals(Current, entry));
    }

    private static bool Precedes(TEntry existing, TEntry entry) =>
        existing.EffectiveDate < entry.EffectiveDate
        || (existing.EffectiveDate == entry.EffectiveDate && existing.RecordedAtUtc <= entry.RecordedAtUtc);

    // Stable, so two entries with the same date and recording time keep the order they were added in.
    private void Sort()
    {
        var sorted = _entries
            .OrderBy(e => e.EffectiveDate)
            .ThenBy(e => e.RecordedAtUtc)
            .ToList();
        _entries.Clear();
        _entries.AddRange(sorted);
    }
}

/// <summary>
/// What <see cref="DatedHistory{TEntry}.Record"/> did. <see cref="Recorded"/> is null when the
/// value was unchanged. <see cref="Previous"/> is the value in effect on the entry's date
/// before it was recorded.
/// </summary>
public sealed record DatedHistoryChange<TEntry>(TEntry? Recorded, TEntry? Previous, bool BecameCurrent)
    where TEntry : DatedHistoryEntry
{
    public bool WasRecorded => Recorded is not null;
}
