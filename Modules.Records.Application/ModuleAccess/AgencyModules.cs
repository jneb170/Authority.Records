using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.ModuleAccess;

/// <summary>
/// Reads an agency's module choices through a short-lived context and keeps them in <see cref="AgencyModuleCache"/>.
/// Only switchable modules in the catalogue can be off: a stored row for a core or unknown module is ignored, so a
/// hand-edited row cannot switch off administration and lock the agency out.
/// </summary>
internal sealed class AgencyModules(
    IApplicationDbContextFactory contexts,
    AgencyModuleCache cache,
    IUserOrganization organization) : IAgencyModules
{
    public bool IsSwitchedOn(Guid agencyId, string moduleKey)
        => agencyId == Guid.Empty || !cache.Get(agencyId, Load).SwitchedOff.Contains(moduleKey);

    public bool IsEnabled(Guid agencyId, string moduleKey)
    {
        if (agencyId == Guid.Empty)
            return true;

        var off = cache.Get(agencyId, Load).SwitchedOff;
        return !off.Contains(moduleKey) && ModuleCatalog.DependenciesOf(moduleKey).All(d => !off.Contains(d));
    }

    // With no agency (a user with no agency claim or no active agency), a switchable module's permissions are refused
    // rather than every module counting as on: there is no agency that chose to use it. Core modules stay as the
    // roles give them, so a new jurisdiction's first administrator can still create its first agency. The Super role's
    // powers are in no module.
    public bool Allows(Guid agencyId, string permission)
        => ModuleCatalog.ForPermission(permission) is not { } module
           || (agencyId == Guid.Empty
               ? !module.Switchable
               : IsEnabled(agencyId, module.Key) && LimitsOf(agencyId, module.Key).Count == 0);

    public bool Allows(Guid agencyId, Guid userId, string permission)
    {
        if (ModuleCatalog.ForPermission(permission) is not { } module)
            return true;
        if (agencyId == Guid.Empty)
            return !module.Switchable;   // core modules cannot be limited to units
        if (!IsEnabled(agencyId, module.Key))
            return false;

        var limits = LimitsOf(agencyId, module.Key);
        if (limits.Count == 0)
            return true;

        // The module and every module it depends on that is limited: the user must be in a listed unit of each.
        var place = organization.For(agencyId, userId).UnitsAndAncestors;
        return limits.All(listed => listed.Overlaps(place));
    }

    public IReadOnlySet<Guid>? LimitedTo(Guid agencyId, string moduleKey)
        => agencyId == Guid.Empty ? null : cache.Get(agencyId, Load).Limits.GetValueOrDefault(moduleKey);

    public void Invalidate(Guid agencyId) => cache.Invalidate(agencyId);

    /// <summary>The unit limits that apply to <paramref name="moduleKey"/>: its own and those of the modules it depends on.</summary>
    private List<IReadOnlySet<Guid>> LimitsOf(Guid agencyId, string moduleKey)
    {
        if (agencyId == Guid.Empty)
            return [];

        var limits = cache.Get(agencyId, Load).Limits;
        return new[] { moduleKey }.Concat(ModuleCatalog.DependenciesOf(moduleKey))
            .Select(k => limits.GetValueOrDefault(k))
            .OfType<IReadOnlySet<Guid>>()
            .ToList();
    }

    private AgencyModuleState Load(Guid agencyId)
    {
        using var lease = contexts.Create();

        // Filters off and the agency named explicitly: the result is cached for every user of the agency, so it
        // must not depend on the tenant of whoever happened to load it. Agency ids are unique across jurisdictions.
        var rows = lease.Context.AgencyModules
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(m => m.AgencyId == agencyId && !m.IsDeleted)
            .ToList()
            .Where(m => ModuleCatalog.Find(m.ModuleKey) is { Switchable: true })
            .ToList();

        // Off: a module the agency switched off, and a module that is off until switched on (legacy import) which the
        // agency never switched on.
        var stored = rows.ToDictionary(m => m.ModuleKey, m => m.IsEnabled, StringComparer.Ordinal);
        var off = ModuleCatalog.All
            .Where(m => !m.IsSwitchedOn(stored.TryGetValue(m.Key, out var enabled) ? enabled : null))
            .Select(m => m.Key);

        return new AgencyModuleState(
            new HashSet<string>(off, StringComparer.Ordinal),
            rows.Where(m => m.LimitedToUnitIds is not null)
                .ToDictionary(m => m.ModuleKey, m => m.LimitedToUnitIds!, StringComparer.Ordinal));
    }
}

/// <summary>An agency's module choices: the modules that are off for it, and those it limited to units.</summary>
internal sealed record AgencyModuleState(IReadOnlySet<string> SwitchedOff, IReadOnlyDictionary<string, IReadOnlySet<Guid>> Limits);

/// <summary>
/// Each agency's module choices, shared by every circuit and request. An entry is replaced when the agency's
/// modules change (<see cref="Invalidate"/>, called by the command that changes them) and expires after
/// <see cref="Lifetime"/> as a backstop for a change made by another process.
/// </summary>
internal sealed class AgencyModuleCache(TimeProvider time)
{
    public AgencyModuleCache() : this(TimeProvider.System) { }

    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();
    private readonly ConcurrentDictionary<Guid, long> _generations = new();

    private sealed record Entry(AgencyModuleState State, long Generation, DateTimeOffset LoadedAt);

    public AgencyModuleState Get(Guid agencyId, Func<Guid, AgencyModuleState> load)
    {
        var generation = _generations.GetValueOrDefault(agencyId);
        if (_entries.TryGetValue(agencyId, out var entry)
            && entry.Generation == generation
            && time.GetUtcNow() - entry.LoadedAt < Lifetime)
            return entry.State;

        var state = load(agencyId);

        // Keep it only if no change was saved while it loaded; otherwise the next check loads again.
        if (_generations.GetValueOrDefault(agencyId) == generation)
            _entries[agencyId] = new Entry(state, generation, time.GetUtcNow());
        return state;
    }

    public void Invalidate(Guid agencyId)
    {
        _generations.AddOrUpdate(agencyId, 1, (_, g) => g + 1);
        _entries.TryRemove(agencyId, out _);
    }
}
