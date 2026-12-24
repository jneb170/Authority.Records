using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Entities;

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
/// <remarks>
/// Roles are data (roadmap 1.3R PR 3a, R12's first step): the checks walk the agency's active roles, default and custom
/// (<see cref="ActiveRoles"/>), not the code's list. A retired role grants nothing, and a key the agency does not have holds
/// nothing. Who holds a role is <see cref="IUserAgencyRoles"/>' to say: a custom one by an assignment only, since no custom key is an
/// Identity role.
/// </remarks>
internal sealed class AgencyRolePermissions(
    IApplicationDbContextFactory contexts,
    AgencyRoleCache cache,
    IAgencyModules modules) : IAgencyRolePermissions
{
    private static readonly IReadOnlySet<string> Nothing = new HashSet<string>(StringComparer.Ordinal);

    public IReadOnlySet<string> For(Guid agencyId, string role)
    {
        // Super holds its defaults everywhere, and with no agency every role holds its default (none for an unknown key).
        if (agencyId == Guid.Empty || role == RoleNames.Super)
            return RolePermissions.For(role);

        var stored = cache.Get(agencyId, Load);
        if (stored.Retired.Contains(role))
            return Nothing;
        if (stored.Permissions.TryGetValue(role, out var held))
            return held;
        return AgencyRoleNames.IsDefaultKey(role) ? RolePermissions.For(role) : Nothing;
    }

    // A role the agency never changed holds its default grants; a stored one holds every permission agency-wide unless the
    // row gives it a narrower scope.
    public IReadOnlyDictionary<string, PermissionScope> GrantsFor(Guid agencyId, string role) => Grants(agencyId, role, keptIfRetired: false);

    // A retired role's grants as it keeps them (1.3R, R5), for the checks on giving it: it grants them again when reinstated.
    public IReadOnlyDictionary<string, PermissionScope> KeptGrantsFor(Guid agencyId, string role) => Grants(agencyId, role, keptIfRetired: true);

    private IReadOnlyDictionary<string, PermissionScope> Grants(Guid agencyId, string role, bool keptIfRetired)
    {
        if (agencyId == Guid.Empty || role == RoleNames.Super)
            return RoleGrants.Defaults(role);
        // One read of the cache, so a change saved meanwhile cannot mix two versions of the role.
        var stored = cache.Get(agencyId, Load);
        if (!keptIfRetired && stored.Retired.Contains(role))
            return NoScopes;
        if (!stored.Permissions.TryGetValue(role, out var permissions))
            return AgencyRoleNames.IsDefaultKey(role) ? RoleGrants.Defaults(role) : NoScopes;
        var narrower = stored.Scopes.TryGetValue(role, out var scopes) ? scopes : NoScopes;
        return permissions.ToDictionary(
            p => p, p => narrower.TryGetValue(p, out var scope) ? scope : PermissionScope.Agency, StringComparer.Ordinal);
    }

    private static readonly IReadOnlyDictionary<string, PermissionScope> NoScopes = new Dictionary<string, PermissionScope>();

    public IReadOnlyList<string> ActiveRoles(Guid agencyId)
        => agencyId == Guid.Empty ? RoleNames.Agency : cache.Get(agencyId, Load).Active;

    public IReadOnlyCollection<string> RetiredRoles(Guid agencyId)
        => agencyId == Guid.Empty ? [] : cache.Get(agencyId, Load).Retired;

    public bool HasRole(Guid agencyId, string role)
        => AgencyRoleNames.IsDefaultKey(role)
           || (agencyId != Guid.Empty && cache.Get(agencyId, Load) is var stored && (stored.Retired.Contains(role) || stored.Active.Contains(role)));

    public string NameOf(Guid agencyId, string role)
        => RoleNames.DisplayName(role, agencyId == Guid.Empty ? null : cache.Get(agencyId, Load).Names.GetValueOrDefault(role));

    // Asked on every query the Visibility filter runs, so it looks the permission up role by role rather than building
    // each role's grants.
    public PermissionScope? ScopeOf(Guid agencyId, Guid userId, string permission, Func<string, bool> isInRole)
    {
        if (!IsGranted(agencyId, userId, permission, isInRole))
            return null;
        PermissionScope? widest = null;
        foreach (var role in RolesIn(agencyId))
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
        if (agencyId == Guid.Empty || role == RoleNames.Super)
            return RolePermissions.For(role).Contains(permission) ? RolePermissions.ScopeFor(role, permission) : null;
        var stored = cache.Get(agencyId, Load);
        if (stored.Retired.Contains(role))
            return null;
        if (!stored.Permissions.TryGetValue(role, out var held))
            return AgencyRoleNames.IsDefaultKey(role) && RolePermissions.For(role).Contains(permission)
                ? RolePermissions.ScopeFor(role, permission)
                : null;
        if (!held.Contains(permission))
            return null;
        return stored.Scopes.TryGetValue(role, out var scopes) && scopes.TryGetValue(permission, out var scope) ? scope : PermissionScope.Agency;
    }

    public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole)
        => modules.Allows(agencyId, permission) && RolesGrant(agencyId, permission, isInRole);

    public bool IsGranted(Guid agencyId, Guid userId, string permission, Func<string, bool> isInRole)
        => RolesGrant(agencyId, permission, isInRole) && modules.Allows(agencyId, userId, permission);

    // Held through the user's roles, with what it requires (D34): requirements are in the same area, so in the same module, and
    // the module check above answers for them too; config.read, which admin.org and admin.roles require, is of a core module,
    // which is never off or limited.
    private bool RolesGrant(Guid agencyId, string permission, Func<string, bool> isInRole)
        => HeldByRoles(agencyId, permission, isInRole)
           && PermissionCatalog.Requires(permission).All(required => HeldByRoles(agencyId, required, isInRole));

    private bool HeldByRoles(Guid agencyId, string permission, Func<string, bool> isInRole)
        => RolesIn(agencyId).Any(role => isInRole(role) && For(agencyId, role).Contains(permission));

    // The roles a check walks: Super, which holds its defaults everywhere, and the agency's active roles (every agency role
    // when there is no agency).
    private IEnumerable<string> RolesIn(Guid agencyId) => ActiveRoles(agencyId).Prepend(RoleNames.Super);

    public void Invalidate(Guid agencyId) => cache.Invalidate(agencyId);

    private StoredRoles Load(Guid agencyId)
    {
        using var lease = contexts.Create();

        // Filters off and the agency named explicitly: the result is cached for every user of the agency, so it
        // must not depend on the tenant of whoever happened to load it. Agency ids are unique across jurisdictions.
        // Every row, those that follow their default included: a retired one grants nothing (1.3R, R5).
        var rows = lease.Context.AgencyRoles
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(r => r.AgencyId == agencyId && !r.IsDeleted)
            .ToList();

        var roles = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        var scopes = new Dictionary<string, IReadOnlyDictionary<string, PermissionScope>>(StringComparer.Ordinal);
        var retired = new HashSet<string>(StringComparer.Ordinal);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var custom = new List<AgencyRole>();
        // A row the code does not know (a key no longer a default role's, or a custom row whose key no custom role can have)
        // holds nothing.
        foreach (var row in rows.Where(AgencyRoleNames.Counts))
        {
            if (row.DisplayName is { } name)
                names[row.RoleName] = name;
            // A retired role grants nothing (every reader asks Retired first), but keeps its grants, which giving it is
            // checked against (KeptGrantsFor).
            if (row.IsRetired)
                retired.Add(row.RoleName);
            else if (!AgencyRoleNames.IsDefaultKey(row.RoleName))
                custom.Add(row);
            // A role with a list of its own (every custom role), or kept on its legacy basis (1.3 PR 6, D26); any other
            // follows its default.
            if (!row.IsCustomized && !row.IsLegacy)
                continue;
            var grants = RoleGrants.Held(row);
            roles[row.RoleName] = new HashSet<string>(grants.Keys, StringComparer.Ordinal);
            scopes[row.RoleName] = grants.Where(g => g.Value != PermissionScope.Agency)
                .ToDictionary(g => g.Key, g => g.Value, StringComparer.Ordinal);
        }
        var active = RoleNames.Agency.Where(r => !retired.Contains(r))
            .Concat(custom.OrderBy(r => r.CreatedAt).ThenBy(r => r.RoleName, StringComparer.Ordinal).Select(r => r.RoleName))
            .ToArray();
        return new StoredRoles(roles, scopes, retired, active, names);
    }
}

/// <summary>
/// One agency's stored roles: the permissions each holds, and those it holds at a scope narrower than agency (roadmap 1.3,
/// PR 5). A default role with no row, or one that follows its default, is absent from both and holds its default, at its
/// default scopes (PR 6). <see cref="Retired"/> are the roles that grant nothing (1.3R, R5), <see cref="Active"/> every
/// other role of the agency (the default roles in <see cref="RoleNames.Agency"/> order, then the custom roles as they were created), and
/// <see cref="Names"/> the names the agency gave its roles (R4).
/// </summary>
internal sealed record StoredRoles(
    IReadOnlyDictionary<string, IReadOnlySet<string>> Permissions,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, PermissionScope>> Scopes,
    IReadOnlySet<string> Retired,
    IReadOnlyList<string> Active,
    IReadOnlyDictionary<string, string> Names);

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
