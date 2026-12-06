using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Roles;

/// <summary>
/// A role's grants as the application holds them (roadmap 1.3, PR 5): each permission with its scope. One reading of a
/// stored role for every path that reads one (the permission checks, the Roles page and API, the configuration file), and
/// one rule for what a change grants (D37).
/// </summary>
public static class RoleGrants
{
    private static readonly HashSet<string> AgencyPermissions = new(Permissions.Agency, StringComparer.Ordinal);

    /// <summary>The grants of <paramref name="role"/> by default: every default permission, at its default scope (agency, PR 5).</summary>
    public static IReadOnlyDictionary<string, PermissionScope> Defaults(string role)
        => RolePermissions.For(role).ToDictionary(p => p, p => RolePermissions.ScopeFor(role, p), StringComparer.Ordinal);

    /// <summary>The default grants of <paramref name="role"/> as stored, which a role that follows its default holds.</summary>
    public static IReadOnlySet<string> StoredDefaults(string role) => Stored(Defaults(role));

    /// <summary>
    /// What a stored role holds: its own grants, or its default where it follows the default. Only agency permissions, each
    /// at a scope it may be held at (a grant whose scope cannot be read, or that a release no longer allows on that
    /// permission, is not held: a hand-edited or out-of-date row fails closed rather than reaching further than it says),
    /// and always the role's locked permissions, agency-wide.
    /// </summary>
    public static IReadOnlyDictionary<string, PermissionScope> Held(AgencyRole row)
    {
        var grants = PermissionScopes.Read(row.EffectiveGrants(StoredDefaults(row.RoleName).ToArray()))
            .Where(g => AgencyPermissions.Contains(g.Key) && PermissionScopes.AllowedFor(g.Key).Contains(g.Value))
            .ToDictionary(g => g.Key, g => g.Value, StringComparer.Ordinal);
        foreach (var locked in RolePermissions.LockedFor(row.RoleName))
            grants[locked] = PermissionScope.Agency;
        return grants;
    }

    /// <summary>What <paramref name="role"/> holds: <paramref name="row"/>'s grants, or the default when the agency never changed it.</summary>
    public static IReadOnlyDictionary<string, PermissionScope> Held(string role, AgencyRole? row)
        => row is null ? Defaults(role) : Held(row);

    /// <summary>
    /// The grants a change from <paramref name="before"/> to <paramref name="after"/> gives: a permission the role did not
    /// hold, or one it now holds at a wider scope. Removing a permission or narrowing its scope gives nothing.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, PermissionScope>> Widened(
        IReadOnlyDictionary<string, PermissionScope> before, IReadOnlyDictionary<string, PermissionScope> after)
        => after.Where(g => !before.TryGetValue(g.Key, out var held) || g.Value > held)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Of <paramref name="widened"/>, what the editor may not grant (D37: nobody grants what they do not hold, nor wider than
    /// they hold it), each named for the refusal: <c>incident.read</c>, or <c>incident.read at agency scope (you hold it at
    /// unit)</c>. <paramref name="editorHolds"/> is what the editor's roles grant, with the widest scope of each.
    /// </summary>
    public static IReadOnlyList<string> NotHeldBy(
        IEnumerable<KeyValuePair<string, PermissionScope>> widened, IReadOnlyDictionary<string, PermissionScope> editorHolds)
    {
        var refused = new List<string>();
        foreach (var (permission, scope) in widened)
        {
            if (!editorHolds.TryGetValue(permission, out var held))
                refused.Add(permission);
            else if (scope > held)
                refused.Add($"{permission} at {PermissionScopes.NameOf(scope)} scope (you hold it at {PermissionScopes.NameOf(held)})");
        }
        return refused;
    }

    /// <summary>The grants as stored: the permission name at agency scope, <c>permission@scope</c> otherwise (D24).</summary>
    public static IReadOnlySet<string> Stored(IReadOnlyDictionary<string, PermissionScope> grants)
        => PermissionScopes.Write(grants).ToHashSet(StringComparer.Ordinal);
}
