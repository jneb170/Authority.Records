using System.Collections.Concurrent;

namespace Modules.Records.Application.Common.Audit;

/// <summary>
/// Drops a successful read identical to one the same session wrote moments ago (roadmap 1.4, D18). A Blazor page load
/// runs its queries twice, once while prerendering and once when the circuit starts; the prerendered HTML discloses the
/// record, so that pass is recorded, and the second adds nothing. Identical means the same session (or user), request,
/// subjects and criteria within <see cref="Window"/>.
/// </summary>
public sealed class AuditReadCoalescer(TimeProvider? clock = null)
{
    /// <summary>How long an identical read is coalesced for.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    private const int PruneAbove = 10_000;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _recent = new(StringComparer.Ordinal);

    /// <summary>True when an identical read's row was written within the window, so this one need not be.</summary>
    public bool IsRecent(string key) =>
        _recent.TryGetValue(key, out var at) && _clock.GetUtcNow() - at < Window;

    /// <summary>
    /// True when an identical row was written within the window, and takes it: the row then covers this one repeat only.
    /// For a refusal recorded over HTTP whose circuit routes the page again (roadmap 1.4 PR 4c): the circuit's first
    /// render is that refusal, and any later navigation is an attempt of its own.
    /// </summary>
    public bool TryConsume(string key)
    {
        if (!_recent.TryGetValue(key, out var at))
            return false;
        var removed = _recent.TryRemove(new KeyValuePair<string, DateTimeOffset>(key, at));
        return removed && _clock.GetUtcNow() - at < Window;
    }

    /// <summary>Records that a read's row was written. Called only after the write succeeded.</summary>
    public void Remember(string key)
    {
        var now = _clock.GetUtcNow();
        _recent[key] = now;
        if (_recent.Count > PruneAbove)
            Prune(now);
    }

    private void Prune(DateTimeOffset now)
    {
        foreach (var entry in _recent)
        {
            if (now - entry.Value >= Window)
                _recent.TryRemove(entry.Key, out _);
        }
    }
}
