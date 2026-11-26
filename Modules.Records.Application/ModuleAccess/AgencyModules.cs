using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.ModuleAccess;

/// <summary>
/// Reads an agency's module choices through a short-lived context and keeps them in <see cref="AgencyModuleCache"/>.
/// Only switchable modules in the catalogue can be off: a stored row for a core or unknown module is ignored, so a
/// hand-edited row cannot switch off administration and lock the agency out.
/// </summary>
internal sealed class AgencyModules(IApplicationDbContextFactory contexts, AgencyModuleCache cache) : IAgencyModules
{
    public bool IsSwitchedOn(Guid agencyId, string moduleKey)
        => agencyId == Guid.Empty || !cache.Get(agencyId, Load).Contains(moduleKey);

    public bool IsEnabled(Guid agencyId, string moduleKey)
    {
        if (agencyId == Guid.Empty)
            return true;

        var off = cache.Get(agencyId, Load);
        return !off.Contains(moduleKey) && ModuleCatalog.DependenciesOf(moduleKey).All(d => !off.Contains(d));
    }

    // With no agency (a user with no agency claim or no active agency), a switchable module's permissions are refused
    // rather than every module counting as on: there is no agency that chose to use it. Core modules stay as the
    // roles give them, so a new jurisdiction's first administrator can still create its first agency. The Super role's
    // powers are in no module.
    public bool Allows(Guid agencyId, string permission)
        => ModuleCatalog.ForPermission(permission) is not { } module
           || (agencyId == Guid.Empty ? !module.Switchable : IsEnabled(agencyId, module.Key));

    public void Invalidate(Guid agencyId) => cache.Invalidate(agencyId);

    private IReadOnlySet<string> Load(Guid agencyId)
    {
        using var lease = contexts.Create();

        // Filters off and the agency named explicitly: the result is cached for every user of the agency, so it
        // must not depend on the tenant of whoever happened to load it. Agency ids are unique across jurisdictions.
        var switchedOff = lease.Context.AgencyModules
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(m => m.AgencyId == agencyId && !m.IsDeleted && !m.IsEnabled)
            .Select(m => m.ModuleKey)
            .ToList();

        return new HashSet<string>(
            switchedOff.Where(k => ModuleCatalog.Find(k) is { Switchable: true }),
            StringComparer.Ordinal);
    }
}

/// <summary>
/// Each agency's switched-off modules, shared by every circuit and request. An entry is replaced when the agency's
/// modules change (<see cref="Invalidate"/>, called by the command that changes them) and expires after
/// <see cref="Lifetime"/> as a backstop for a change made by another process.
/// </summary>
internal sealed class AgencyModuleCache(TimeProvider time)
{
    public AgencyModuleCache() : this(TimeProvider.System) { }

    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();
    private readonly ConcurrentDictionary<Guid, long> _generations = new();

    private sealed record Entry(IReadOnlySet<string> SwitchedOff, long Generation, DateTimeOffset LoadedAt);

    public IReadOnlySet<string> Get(Guid agencyId, Func<Guid, IReadOnlySet<string>> load)
    {
        var generation = _generations.GetValueOrDefault(agencyId);
        if (_entries.TryGetValue(agencyId, out var entry)
            && entry.Generation == generation
            && time.GetUtcNow() - entry.LoadedAt < Lifetime)
            return entry.SwitchedOff;

        var switchedOff = load(agencyId);

        // Keep it only if no change was saved while it loaded; otherwise the next check loads again.
        if (_generations.GetValueOrDefault(agencyId) == generation)
            _entries[agencyId] = new Entry(switchedOff, generation, time.GetUtcNow());
        return switchedOff;
    }

    public void Invalidate(Guid agencyId)
    {
        _generations.AddOrUpdate(agencyId, 1, (_, g) => g + 1);
        _entries.TryRemove(agencyId, out _);
    }
}
