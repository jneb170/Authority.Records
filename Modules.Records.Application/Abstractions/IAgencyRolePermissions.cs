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
    /// and any role when there is no agency (<see cref="Guid.Empty"/>), hold their defaults; an unknown role holds none.
    /// </summary>
    IReadOnlySet<string> For(Guid agencyId, string role);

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
    /// holds by their roles, which is what D37 ("nobody grants what they do not hold") compares a grant with. Not an
    /// access check: ask <see cref="IsGranted(Guid, Guid, string, Func{string, bool})"/> for that.
    /// </summary>
    IReadOnlySet<string> GrantedBy(Guid agencyId, Func<string, bool> isInRole)
        => RoleNames.All.Where(isInRole).SelectMany(role => For(agencyId, role)).ToHashSet(StringComparer.Ordinal);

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
}
