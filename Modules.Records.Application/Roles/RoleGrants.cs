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

    /// <summary>
    /// The scope a permission added to <paramref name="role"/> without one takes (the Roles page chooses no scopes): the
    /// scope the role's default holds it at (roadmap 1.3 PR 6 narrows some), or agency where the default does not hold it.
    /// </summary>
    public static PermissionScope DefaultScopeOf(string role, string permission)
        => RolePermissions.For(role).Contains(permission) ? RolePermissions.ScopeFor(role, permission) : PermissionScope.Agency;

    /// <summary>The default grants of <paramref name="role"/> as stored, which a role that follows its default holds.</summary>
    public static IReadOnlySet<string> StoredDefaults(string role) => Stored(Defaults(role));

    /// <summary>
    /// What <paramref name="role"/> holds on its legacy basis (roadmap 1.3 PR 6, D26): its default together with what it held
    /// by default before the default role set (<see cref="RolePermissions.Legacy"/>, every grant agency-wide), each permission
    /// at the wider of the two scopes.
    /// </summary>
    public static IReadOnlyDictionary<string, PermissionScope> LegacyDefaults(string role)
    {
        var grants = new Dictionary<string, PermissionScope>(Defaults(role), StringComparer.Ordinal);
        foreach (var permission in RolePermissions.Legacy(role))
            grants[permission] = PermissionScope.Agency;
        return grants;
    }

    /// <summary>
    /// What a stored role falls back to while it follows its default, as stored: its default, or on the legacy basis its
    /// default together with its legacy set (D26).
    /// </summary>
    public static IReadOnlySet<string> StoredFallback(AgencyRole row)
        => row.IsLegacy ? Stored(LegacyDefaults(row.RoleName)) : StoredDefaults(row.RoleName);

    /// <summary>What keeping <paramref name="role"/> on its legacy basis gives beyond its default now, as stored grants.</summary>
    public static IReadOnlyList<string> KeptByLegacyBasis(string role)
        => PermissionScopes.Write(Widened(Defaults(role), LegacyDefaults(role)).ToDictionary(g => g.Key, g => g.Value, StringComparer.Ordinal));

    /// <summary>
    /// What a stored role holds: its own grants, or its default where it follows the default (with its legacy set on the
    /// legacy basis, D26). Only agency permissions, each
    /// at a scope it may be held at (a grant whose scope cannot be read, or that a release no longer allows on that
    /// permission, is not held: a hand-edited or out-of-date row fails closed rather than reaching further than it says; nor
    /// is one that another role alone can hold, <see cref="RolePermissions.HeldOnlyBy"/>), and always the role's locked permissions, agency-wide.
    /// </summary>
    public static IReadOnlyDictionary<string, PermissionScope> Held(AgencyRole row)
    {
        var grants = PermissionScopes.Read(row.EffectiveGrants(StoredFallback(row).ToArray()))
            .Where(g => AgencyPermissions.Contains(g.Key) && PermissionScopes.AllowedFor(g.Key).Contains(g.Value)
                        && RolePermissions.CanHold(row.RoleName, g.Key))
            .ToDictionary(g => g.Key, g => g.Value, StringComparer.Ordinal);
        foreach (var locked in RolePermissions.LockedFor(row.RoleName))
            grants[locked] = PermissionScope.Agency;
        return grants;
    }

    /// <summary>
    /// What <paramref name="role"/> holds as stored: <paramref name="row"/>'s grants, or the default when the agency never changed
    /// it (none for a key that is not a default role's). A retired role keeps these, and grants none of them
    /// (<c>AgencyRolePermissions</c>).
    /// </summary>
    public static IReadOnlyDictionary<string, PermissionScope> Held(string role, AgencyRole? row)
        => row is null ? Defaults(role) : Held(row);

    /// <summary>
    /// The default a role is compared with and reset to (roadmap 1.3R, R8): a default role's own; a custom role's
    /// <see cref="AgencyRole.BasedOn"/> default, which it never follows (R2), without what that default role alone can hold
    /// (<see cref="RolePermissions.HeldOnlyBy"/>); none for a custom role made empty.
    /// </summary>
    public static IReadOnlyDictionary<string, PermissionScope> DefaultsOf(string role, AgencyRole? row)
        => row is { IsCustom: true } && !AgencyRoleNames.IsDefaultKey(role)
            ? row.BasedOn is { } basedOn && AgencyRoleNames.IsDefaultKey(basedOn) ? CopyOf(basedOn, role) : NoGrants
            : Defaults(role);

    private static IReadOnlyDictionary<string, PermissionScope> CopyOf(string basedOn, string role)
        => Defaults(basedOn).Where(g => RolePermissions.CanHold(role, g.Key)).ToDictionary(g => g.Key, g => g.Value, StringComparer.Ordinal);

    /// <summary>
    /// The default grants <paramref name="row"/> was last saved against, as stored (roadmap 1.3R, R9): what its
    /// <c>DefaultsSeen</c> records, or for a row saved before roles were data, the defaults frozen then
    /// (<see cref="RolePermissions.AsOfRoleEditor"/>). What a default holds now beyond this is what the role has not seen.
    /// </summary>
    public static IReadOnlySet<string> DefaultsSeen(AgencyRole row)
        => row.DefaultsSeenGrants
           ?? (row.IsCustom && !AgencyRoleNames.IsDefaultKey(row.RoleName)
               ? row.BasedOn is { } basedOn ? RolePermissions.AsOfRoleEditor(basedOn) : new HashSet<string>(StringComparer.Ordinal)
               : RolePermissions.AsOfRoleEditor(row.RoleName));

    private static readonly IReadOnlyDictionary<string, PermissionScope> NoGrants = new Dictionary<string, PermissionScope>(StringComparer.Ordinal);

    /// <summary>
    /// The grants a change from <paramref name="before"/> to <paramref name="after"/> gives: a permission the role did not
    /// hold, one it now holds at a wider scope, or one it kept without what it needs, which granted nothing (D34) until the
    /// change adds the need. Removing a permission or narrowing its scope gives nothing.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, PermissionScope>> Widened(
        IReadOnlyDictionary<string, PermissionScope> before, IReadOnlyDictionary<string, PermissionScope> after)
    {
        return after.Where(g => !before.TryGetValue(g.Key, out var held) || g.Value > held || SwitchedOn(g.Key))
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .ToList();

        bool SwitchedOn(string permission)
        {
            var needs = PermissionCatalog.Requires(permission);
            return !needs.All(before.ContainsKey) && needs.All(after.ContainsKey);
        }
    }

    /// <summary>
    /// Of <paramref name="widened"/>, what the editor may not grant (D37: nobody grants what they do not hold, nor wider than
    /// they hold it), each named for the refusal: <c>incident.read</c>, or <c>incident.read at agency scope (you hold it at
    /// unit)</c>. <paramref name="editorHolds"/> is what the editor's roles grant, with the widest scope of each.
    /// </summary>
    public static IReadOnlyList<string> NotHeldBy(
        IEnumerable<KeyValuePair<string, PermissionScope>> widened, IReadOnlyDictionary<string, PermissionScope> editorHolds)
        => BeyondEditor(widened, editorHolds)
            .Select(g => g.Held is { } held
                ? $"{g.Permission} at {PermissionScopes.NameOf(g.Scope)} scope (you hold it at {PermissionScopes.NameOf(held)})"
                : g.Permission)
            .ToList();

    /// <summary>
    /// Of <paramref name="widened"/>, each grant the editor may not give (D37), with the narrower scope they hold it at; null when
    /// they don't hold it: <see cref="NotHeldBy"/> before it is worded, for the preview of a role (1.3R, R7).
    /// </summary>
    public static IEnumerable<(string Permission, PermissionScope Scope, PermissionScope? Held)> BeyondEditor(
        IEnumerable<KeyValuePair<string, PermissionScope>> widened, IReadOnlyDictionary<string, PermissionScope> editorHolds)
        => widened
            .Select(g => (Permission: g.Key, Scope: g.Value, Held: editorHolds.TryGetValue(g.Key, out var held) ? held : (PermissionScope?)null))
            .Where(g => g.Held is null || g.Scope > g.Held);

    /// <summary>The grants as stored: the permission name at agency scope, <c>permission@scope</c> otherwise (D24).</summary>
    public static IReadOnlySet<string> Stored(IReadOnlyDictionary<string, PermissionScope> grants)
        => PermissionScopes.Write(grants).ToHashSet(StringComparer.Ordinal);
}
