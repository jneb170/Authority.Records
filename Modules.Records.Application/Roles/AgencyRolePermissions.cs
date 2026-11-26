using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Roles;

/// <summary>
/// Reads an agency's stored roles through a short-lived context and keeps them in <see cref="AgencyRoleCache"/>.
/// What a stored role holds is always limited to the agency permissions and always includes the role's locked
/// permissions, whatever the row says, so a hand-edited or out-of-date row cannot grant a Super power or lock the
/// agency out of its own administration. <see cref="IsGranted"/> also asks <see cref="IAgencyModules"/>: a permission
/// of a module the agency switched off is held by nobody.
/// </summary>
internal sealed class AgencyRolePermissions(
    IApplicationDbContextFactory contexts,
    AgencyRoleCache cache,
    IAgencyModules modules) : IAgencyRolePermissions
{
    private static readonly HashSet<string> AgencyRoles = new(RoleNames.Agency, StringComparer.Ordinal);
    private static readonly HashSet<string> AgencyPermissions = new(Permissions.Agency, StringComparer.Ordinal);

    public IReadOnlySet<string> For(Guid agencyId, string role)
    {
        if (agencyId == Guid.Empty || !AgencyRoles.Contains(role))
            return RolePermissions.For(role);

        return cache.Get(agencyId, Load).TryGetValue(role, out var stored) ? stored : RolePermissions.For(role);
    }

    public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole)
        => modules.Allows(agencyId, permission) && RolesGrant(agencyId, permission, isInRole);

    public bool IsGranted(Guid agencyId, Guid userId, string permission, Func<string, bool> isInRole)
        => RolesGrant(agencyId, permission, isInRole) && modules.Allows(agencyId, userId, permission);

    private bool RolesGrant(Guid agencyId, string permission, Func<string, bool> isInRole)
        => RoleNames.All.Any(role => isInRole(role) && For(agencyId, role).Contains(permission));

    public void Invalidate(Guid agencyId) => cache.Invalidate(agencyId);

    private IReadOnlyDictionary<string, IReadOnlySet<string>> Load(Guid agencyId)
    {
        using var lease = contexts.Create();

        // Filters off and the agency named explicitly: the result is cached for every user of the agency, so it
        // must not depend on the tenant of whoever happened to load it. Agency ids are unique across jurisdictions.
        var rows = lease.Context.AgencyRoles
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(r => r.AgencyId == agencyId && !r.IsDeleted && r.Permissions != null)
            .ToList();

        var roles = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        foreach (var row in rows.Where(r => AgencyRoles.Contains(r.RoleName)))
        {
            var held = row.EffectivePermissions(RolePermissions.For(row.RoleName).ToArray())
                .Where(AgencyPermissions.Contains)
                .Concat(RolePermissions.LockedFor(row.RoleName));
            roles[row.RoleName] = new HashSet<string>(held, StringComparer.Ordinal);
        }
        return roles;
    }
}

/// <summary>
/// Each agency's stored roles, shared by every circuit and request. An entry is replaced when the agency's roles
/// change (<see cref="Invalidate"/>, called by the command that changes them) and expires after
/// <see cref="Lifetime"/> as a backstop for a change made by another process.
/// </summary>
internal sealed class AgencyRoleCache(TimeProvider time)
{
    public AgencyRoleCache() : this(TimeProvider.System) { }

    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();
    private readonly ConcurrentDictionary<Guid, long> _generations = new();

    private sealed record Entry(IReadOnlyDictionary<string, IReadOnlySet<string>> Roles, long Generation, DateTimeOffset LoadedAt);

    public IReadOnlyDictionary<string, IReadOnlySet<string>> Get(
        Guid agencyId, Func<Guid, IReadOnlyDictionary<string, IReadOnlySet<string>>> load)
    {
        var generation = _generations.GetValueOrDefault(agencyId);
        if (_entries.TryGetValue(agencyId, out var entry)
            && entry.Generation == generation
            && time.GetUtcNow() - entry.LoadedAt < Lifetime)
            return entry.Roles;

        var roles = load(agencyId);

        // Keep it only if no change was saved while it loaded; otherwise the next check loads again.
        if (_generations.GetValueOrDefault(agencyId) == generation)
            _entries[agencyId] = new Entry(roles, generation, time.GetUtcNow());
        return roles;
    }

    public void Invalidate(Guid agencyId)
    {
        _generations.AddOrUpdate(agencyId, 1, (_, g) => g + 1);
        _entries.TryRemove(agencyId, out _);
    }
}
