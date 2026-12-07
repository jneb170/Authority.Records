using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin;
using Modules.Records.Application.Configurations.Settings;

namespace Modules.Records.Application.Common.Audit;

/// <summary>
/// Whether an agency records its successful reference reads as well (<c>AuditRecordReferenceReads</c>, roadmap 1.4 PR 5d,
/// CJIS AU-12 b): read by <see cref="Behaviors.AuditBehavior{TRequest,TResponse}"/> for every successful
/// <see cref="Abstractions.Audit.AuditKind.Reference"/> read, so it is kept per agency in <see cref="AuditReferenceReadCache"/>.
/// </summary>
public interface IAuditReferenceReads
{
    /// <summary>True when the agency turned the setting on. An empty agency (no agency, Super, background work) has none.</summary>
    ValueTask<bool> RecordedForAsync(Guid agencyId, CancellationToken cancellationToken);
}

/// <summary>
/// Reads the setting through a short-lived context, past the tenant filters with the agency named (the answer is shared by
/// every user of the agency, so it must not depend on whose request loaded it), and keeps it in the cache.
/// </summary>
internal sealed class AuditReferenceReads(IApplicationDbContextFactory contexts, AuditReferenceReadCache cache) : IAuditReferenceReads
{
    public async ValueTask<bool> RecordedForAsync(Guid agencyId, CancellationToken cancellationToken)
    {
        if (agencyId == Guid.Empty)
            return false;
        if (cache.TryGet(agencyId, out var recorded, out var generation))
            return recorded;

        string[] keys = [.. AuditSettings.Keys];
        bool value;
        await using (var lease = contexts.Create())
        {
            // Past the tenant and deleted-row filters only, with the agency named and deleted rows left out by hand.
            var rows = await lease.Context.AgencyConfigurations
                .IgnoreQueryFilters([QueryFilterNames.Jurisdiction, QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
                .AsNoTracking()
                .Where(c => c.AgencyId == agencyId && !c.IsDeleted && keys.Contains(c.Key))
                .Select(c => new StoredSetting(c.Key, c.Value, c.ModifiedAt ?? c.CreatedAt))
                .ToListAsync(cancellationToken);
            value = AuditSettings.From(AgencySettings.From(rows)).RecordReferenceReads;
        }
        cache.Set(agencyId, value, generation);
        return value;
    }
}

/// <summary>
/// Each agency's <c>AuditRecordReferenceReads</c>, shared by every circuit and request. An entry is dropped when the audit
/// settings change (<see cref="Invalidate"/>, called by <c>SetAuditSettingsCommand</c>) and expires after
/// <see cref="Lifetime"/> as a backstop for a change another process saved.
/// </summary>
public sealed class AuditReferenceReadCache(TimeProvider time)
{
    public AuditReferenceReadCache() : this(TimeProvider.System) { }

    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();
    private readonly ConcurrentDictionary<Guid, long> _generations = new();

    private sealed record Entry(bool Recorded, long Generation, DateTimeOffset LoadedAt);

    internal bool TryGet(Guid agencyId, out bool recorded, out long generation)
    {
        generation = _generations.GetValueOrDefault(agencyId);
        if (_entries.TryGetValue(agencyId, out var entry) && entry.Generation == generation && time.GetUtcNow() - entry.LoadedAt < Lifetime)
        {
            recorded = entry.Recorded;
            return true;
        }
        recorded = false;
        return false;
    }

    /// <summary>Keeps a value loaded under <paramref name="generation"/>, unless the settings changed while it loaded.</summary>
    internal void Set(Guid agencyId, bool recorded, long generation)
    {
        if (_generations.GetValueOrDefault(agencyId) == generation)
            _entries[agencyId] = new Entry(recorded, generation, time.GetUtcNow());
    }

    public void Invalidate(Guid agencyId)
    {
        _generations.AddOrUpdate(agencyId, 1, (_, g) => g + 1);
        _entries.TryRemove(agencyId, out _);
    }
}
