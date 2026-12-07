using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Roles;

/// <summary>
/// Reads an agency's stored roles through a short-lived context and keeps them in <see cref="AgencyRoleCache"/>.
/// What a stored role holds is always limited to the agency permissions and always includes the role's locked
/// permissions, whatever the row says, so a hand-edited or out-of-date row cannot grant a Super power or lock the
/// agency out of its own administration. <see cref="IsGranted"/> also asks <see cref="IAgencyModules"/>: a permission
/// of a module the agency switched off is held by nobody. And a permission is held only together with what it requires
/// (roadmap 1.3, D34, <see cref="PermissionCatalog.Requires"/>): a stored role that breaks the rule loses only the dependent
/// permission until it is fixed.
/// </summary>
internal sealed class AgencyRolePermissions(
    IApplicationDbContextFactory contexts,
    AgencyRoleCache cache,
    IAgencyModules modules) : IAgencyRolePermissions
{
    private static readonly HashSet<string> AgencyRoles = new(RoleNames.Agency, StringComparer.Ordinal);

    public IReadOnlySet<string> For(Guid agencyId, string role)
    {
        if (agencyId == Guid.Empty || !AgencyRoles.Contains(role))
            return RolePermissions.For(role);

        return cache.Get(agencyId, Load).Permissions.TryGetValue(role, out var stored) ? stored : RolePermissions.For(role);
    }

    // A role the agency never changed holds its default grants; a stored one holds every permission agency-wide unless the
    // row gives it a narrower scope.
    public IReadOnlyDictionary<string, PermissionScope> GrantsFor(Guid agencyId, string role)
    {
        if (agencyId == Guid.Empty || !AgencyRoles.Contains(role))
            return RoleGrants.Defaults(role);
        // One read of the cache, so a change saved meanwhile cannot mix two versions of the role.
        var stored = cache.Get(agencyId, Load);
        if (!stored.Permissions.TryGetValue(role, out var permissions))
            return RoleGrants.Defaults(role);
        var narrower = stored.Scopes.TryGetValue(role, out var scopes) ? scopes : NoScopes;
        return permissions.ToDictionary(
            p => p, p => narrower.TryGetValue(p, out var scope) ? scope : PermissionScope.Agency, StringComparer.Ordinal);
    }

    private static readonly IReadOnlyDictionary<string, PermissionScope> NoScopes = new Dictionary<string, PermissionScope>();

    // Asked on every query the Visibility filter runs, so it looks the permission up role by role rather than building
    // each role's grants.
    public PermissionScope? ScopeOf(Guid agencyId, Guid userId, string permission, Func<string, bool> isInRole)
    {
        if (!IsGranted(agencyId, userId, permission, isInRole))
            return null;
        PermissionScope? widest = null;
        foreach (var role in RoleNames.All)
        {
            if (!isInRole(role) || ScopeIn(agencyId, role, permission) is not { } scope)
                continue;
            if (widest is null || scope > widest)
                widest = scope;
            if (widest == PermissionScope.Agency)
                break;
        }
        return widest;
    }

    // The scope at which a role holds a permission (its row's, else its default's), from one read of the cache; null when it
    // does not hold it.
    private PermissionScope? ScopeIn(Guid agencyId, string role, string permission)
    {
        if (agencyId == Guid.Empty || !AgencyRoles.Contains(role))
            return RolePermissions.For(role).Contains(permission) ? RolePermissions.ScopeFor(role, permission) : null;
        var stored = cache.Get(agencyId, Load);
        if (!stored.Permissions.TryGetValue(role, out var held))
            return RolePermissions.For(role).Contains(permission) ? RolePermissions.ScopeFor(role, permission) : null;
        if (!held.Contains(permission))
            return null;
        return stored.Scopes.TryGetValue(role, out var scopes) && scopes.TryGetValue(permission, out var scope) ? scope : PermissionScope.Agency;
    }

    public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole)
        => modules.Allows(agencyId, permission) && RolesGrant(agencyId, permission, isInRole);

    public bool IsGranted(Guid agencyId, Guid userId, string permission, Func<string, bool> isInRole)
        => RolesGrant(agencyId, permission, isInRole) && modules.Allows(agencyId, userId, permission);

    // Held through the user's roles, with what it requires (D34): requirements are in the same area, so in the same module,
    // and the module check above answers for them too.
    private bool RolesGrant(Guid agencyId, string permission, Func<string, bool> isInRole)
        => HeldByRoles(agencyId, permission, isInRole)
           && PermissionCatalog.Requires(permission).All(required => HeldByRoles(agencyId, required, isInRole));

    private bool HeldByRoles(Guid agencyId, string permission, Func<string, bool> isInRole)
        => RoleNames.All.Any(role => isInRole(role) && For(agencyId, role).Contains(permission));

    public void Invalidate(Guid agencyId) => cache.Invalidate(agencyId);

    private StoredRoles Load(Guid agencyId)
    {
        using var lease = contexts.Create();

        // Filters off and the agency named explicitly: the result is cached for every user of the agency, so it
        // must not depend on the tenant of whoever happened to load it. Agency ids are unique across jurisdictions.
        var rows = lease.Context.AgencyRoles
            .IgnoreQueryFilters()
            .AsNoTracking()
            // A role with a list of its own, or kept on its legacy basis (1.3 PR 6, D26); any other follows its default.
            .Where(r => r.AgencyId == agencyId && !r.IsDeleted && (r.Permissions != null || r.Basis != null))
            .ToList();

        var roles = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        var scopes = new Dictionary<string, IReadOnlyDictionary<string, PermissionScope>>(StringComparer.Ordinal);
        foreach (var row in rows.Where(r => AgencyRoles.Contains(r.RoleName)))
        {
            var grants = RoleGrants.Held(row);
            roles[row.RoleName] = new HashSet<string>(grants.Keys, StringComparer.Ordinal);
            scopes[row.RoleName] = grants.Where(g => g.Value != PermissionScope.Agency)
                .ToDictionary(g => g.Key, g => g.Value, StringComparer.Ordinal);
        }
        return new StoredRoles(roles, scopes);
    }
}

/// <summary>
/// One agency's stored roles: the permissions each holds, and those it holds at a scope narrower than agency (roadmap 1.3,
/// PR 5). A role with no row, or one that follows its default, is absent from both and holds its default, at its default
/// scopes (PR 6).
/// </summary>
internal sealed record StoredRoles(
    IReadOnlyDictionary<string, IReadOnlySet<string>> Permissions,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, PermissionScope>> Scopes);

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

    private sealed record Entry(StoredRoles Roles, long Generation, DateTimeOffset LoadedAt);

    public StoredRoles Get(Guid agencyId, Func<Guid, StoredRoles> load)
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
