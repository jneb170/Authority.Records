namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Which permissions a role holds in an agency (roadmap 1.3, migration step 4): the agency's own version of the
/// role where it changed one, otherwise the default in <see cref="RolePermissions"/>. Every check the server and
/// the screens make goes through this, so a change on the Roles page takes effect for the whole agency at once.
/// </summary>
/// <remarks>
/// Synchronous because the request guard, page policies and render-time button checks are; the agency's roles
/// are read once and cached, and <see cref="Invalidate"/> drops them when they change.
/// </remarks>
public interface IAgencyRolePermissions
{
    /// <summary>
    /// The permissions <paramref name="role"/> holds in <paramref name="agencyId"/>. <see cref="RoleNames.Super"/>,
    /// and any role when there is no agency (<see cref="Guid.Empty"/>), hold their defaults; an unknown role, a key the agency
    /// does not have and a retired role (roadmap 1.3R, R5) hold none.
    /// </summary>
    IReadOnlySet<string> For(Guid agencyId, string role);

    /// <summary>
    /// The agency's active roles (roadmap 1.3R, R12): its default roles that are not retired, in <see cref="RoleNames.Agency"/>
    /// order, then its custom roles that are not retired, as they were created. Every check that walks roles walks these, not the code's
    /// list. Every agency role when there is no agency (<see cref="Guid.Empty"/>). This default implementation answers every
    /// default role, which is what an agency without custom or retired roles has; <c>AgencyRolePermissions</c> reads the
    /// agency's.
    /// </summary>
    IReadOnlyList<string> ActiveRoles(Guid agencyId) => RoleNames.Agency;

    /// <summary>
    /// The agency's retired roles (roadmap 1.3R, R5), in no order: they grant nothing, and grant what they keep
    /// (<see cref="KeptGrantsFor"/>) again when reinstated. No check of what somebody may do walks these; what a change to the
    /// structure opens does (<c>StructureConfirmation</c>). This default implementation answers none;
    /// <c>AgencyRolePermissions</c> reads the agency's.
    /// </summary>
    IReadOnlyCollection<string> RetiredRoles(Guid agencyId) => [];

    /// <summary>
    /// Whether <paramref name="role"/> is one of the agency's roles, retired or not (roadmap 3.11, D21): a default role, or a
    /// custom one it made. It says nothing about what the role grants. This default implementation knows the default roles
    /// alone; <c>AgencyRolePermissions</c> reads the agency's.
    /// </summary>
    bool HasRole(Guid agencyId, string role) => RoleNames.Agency.Contains(role);

    /// <summary>
    /// What people read for <paramref name="role"/> in <paramref name="agencyId"/> (roadmap 1.3R, R4): the name the agency gave
    /// it, else the code's (the key itself for a key that is not a default role). This default implementation answers the
    /// code's; <c>AgencyRolePermissions</c> reads the agency's.
    /// </summary>
    string NameOf(Guid agencyId, string role) => RoleNames.DisplayName(role);

    /// <summary>
    /// True when a role the user is in (asked through <paramref name="isInRole"/>) holds <paramref name="permission"/> in
    /// the agency, and the permission's module is enabled there (<see cref="IAgencyModules"/>).
    /// </summary>
    bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole);

    /// <summary>
    /// As the overload without a user, and a permission of a module limited to units is granted only when
    /// <paramref name="userId"/> is assigned to one of those units today (roadmap 1.3). Every check made for a
    /// signed-in user uses this one; without a user, a module limited to units is refused. The default answers as the
    /// overload without a user, which refuses a module limited to units, so an implementation that does not place the
    /// user fails closed; <c>AgencyRolePermissions</c> places them.
    /// </summary>
    bool IsGranted(Guid agencyId, Guid userId, string permission, Func<string, bool> isInRole)
        => IsGranted(agencyId, permission, isInRole);

    /// <summary>
    /// Every permission the roles a user is in (asked through <paramref name="isInRole"/>) grant in
    /// <paramref name="agencyId"/>, as the roles are stored, before module switches and unit limits: what the user
    /// holds by their roles, which is what D37 ("nobody grants what they do not hold") compares a grant with, less a permission
    /// held without what it requires (D34), which they do not hold. Not an access check: ask
    /// <see cref="IsGranted(Guid, Guid, string, Func{string, bool})"/> for that.
    /// </summary>
    IReadOnlySet<string> GrantedBy(Guid agencyId, Func<string, bool> isInRole)
        => WithRequirements(RolesIn(agencyId).Where(isInRole).SelectMany(role => For(agencyId, role)).ToHashSet(StringComparer.Ordinal));

    /// <summary>
    /// The scope at which <paramref name="role"/> holds each of its permissions in <paramref name="agencyId"/> (roadmap 1.3,
    /// PR 5): what <see cref="For"/> answers, each with its scope. A permission stored without one is held agency-wide (D24);
    /// the default role set holds some narrower (PR 6, <see cref="RolePermissions.ScopeFor"/>). This default implementation
    /// answers agency scope for each, which is what every role stored before scopes holds; <c>AgencyRolePermissions</c>
    /// answers the stored and default scopes.
    /// </summary>
    IReadOnlyDictionary<string, PermissionScope> GrantsFor(Guid agencyId, string role)
        => For(agencyId, role).ToDictionary(p => p, _ => PermissionScope.Agency, StringComparer.Ordinal);

    /// <summary>
    /// What <paramref name="role"/> holds in <paramref name="agencyId"/>, each with its scope, whether or not it is retired
    /// (roadmap 1.3R, R5): <see cref="GrantsFor"/> for an active role, and for a retired one the grants it keeps, which it
    /// grants again when reinstated. Giving a user a role is checked against this (<c>UserRoleAssignmentRule</c>), so a role
    /// retired to grant nothing cannot be given past D37 and the restricted-access rule and handed over later by a
    /// reinstatement. This default implementation answers <see cref="GrantsFor"/>.
    /// </summary>
    IReadOnlyDictionary<string, PermissionScope> KeptGrantsFor(Guid agencyId, string role) => GrantsFor(agencyId, role);

    /// <summary>
    /// The widest scope at which a role the user is in holds <paramref name="permission"/> in the agency (D23); null when
    /// <see cref="IsGranted(Guid, Guid, string, Func{string, bool})"/> refuses it (no role holds it, its module is switched
    /// off, or limited to units the user is not in).
    /// </summary>
    PermissionScope? ScopeOf(Guid agencyId, Guid userId, string permission, Func<string, bool> isInRole)
    {
        if (!IsGranted(agencyId, userId, permission, isInRole))
            return null;
        PermissionScope? widest = null;
        foreach (var role in RolesIn(agencyId).Where(isInRole))
            if (GrantsFor(agencyId, role).TryGetValue(permission, out var scope) && (widest is null || scope > widest))
                widest = scope;
        return widest;
    }

    /// <summary>
    /// <see cref="GrantedBy"/> with the widest scope each permission is held at: what D37 compares a grant's scope with
    /// (nobody grants wider than they hold). As the roles are stored, before module switches and unit limits, less a
    /// permission held without what it requires (D34).
    /// </summary>
    IReadOnlyDictionary<string, PermissionScope> ScopesGrantedBy(Guid agencyId, Func<string, bool> isInRole)
    {
        var widest = new Dictionary<string, PermissionScope>(StringComparer.Ordinal);
        foreach (var role in RolesIn(agencyId).Where(isInRole))
            foreach (var (permission, scope) in GrantsFor(agencyId, role))
                if (!widest.TryGetValue(permission, out var held) || scope > held)
                    widest[permission] = scope;
        foreach (var permission in widest.Keys.Where(p => !PermissionCatalog.Requires(p).All(widest.ContainsKey)).ToList())
            widest.Remove(permission);
        return widest;
    }

    /// <summary>
    /// The roles a walk over the user's roles visits (roadmap 1.3R, R12): <see cref="RoleNames.Super"/>, which holds its
    /// defaults everywhere, and the agency's active roles.
    /// </summary>
    private IEnumerable<string> RolesIn(Guid agencyId) => ActiveRoles(agencyId).Prepend(RoleNames.Super);

    /// <summary>
    /// <paramref name="held"/> less each permission held without what it requires (roadmap 1.3, D34): what the user holds, as
    /// <see cref="IsGranted(Guid, string, Func{string, bool})"/> holds it, for D37's comparisons.
    /// </summary>
    private static IReadOnlySet<string> WithRequirements(HashSet<string> held)
    {
        held.RemoveWhere(p => !PermissionCatalog.Requires(p).All(held.Contains));
        return held;
    }

    /// <summary>Forgets the cached roles of <paramref name="agencyId"/>, after one of them changed.</summary>
    void Invalidate(Guid agencyId);
}

public static class AgencyRolePermissionsExtensions
{
    /// <summary>
    /// True when the signed-in user holds <paramref name="permission"/>: a jurisdiction-level one through their own roles
    /// and home agency (<see cref="RolePermissions.IsGrantedInJurisdiction"/>; <see cref="Guid.Empty"/> when they have
    /// none), never the agency they work in; any other in <paramref name="agencyId"/>, the agency they are working in, as
    /// <see cref="IAgencyRolePermissions.IsGranted(Guid, Guid, string, Func{string, bool})"/> answers it for
    /// <paramref name="userId"/>. Every check that has the user's principal goes through this.
    /// </summary>
    public static bool IsGrantedToUser(
        this IAgencyRolePermissions roles, Guid agencyId, Guid homeAgencyId, Guid userId, string permission, Func<string, bool> isInRole)
        => Permissions.IsJurisdictionLevel(permission)
            ? RolePermissions.IsGrantedInJurisdiction(permission, homeAgencyId, isInRole)
            : roles.IsGranted(agencyId, userId, permission, isInRole);

    /// <summary>
    /// The scope at which the signed-in user holds <paramref name="permission"/> (roadmap 1.3, PR 5), as
    /// <see cref="IsGrantedToUser"/> decides whether they hold it: a jurisdiction-level power is held agency-wide or not at
    /// all; any other at the widest scope among the user's roles in <paramref name="agencyId"/>. Null when not held.
    /// </summary>
    public static PermissionScope? ScopeOfForUser(
        this IAgencyRolePermissions roles, Guid agencyId, Guid homeAgencyId, Guid userId, string permission, Func<string, bool> isInRole)
        => Permissions.IsJurisdictionLevel(permission)
            ? RolePermissions.IsGrantedInJurisdiction(permission, homeAgencyId, isInRole) ? PermissionScope.Agency : null
            : roles.ScopeOf(agencyId, userId, permission, isInRole);
}
