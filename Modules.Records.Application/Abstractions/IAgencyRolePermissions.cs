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

    /// <summary>Forgets the cached roles of <paramref name="agencyId"/>, after one of them changed.</summary>
    void Invalidate(Guid agencyId);
}

public static class AgencyRolePermissionsExtensions
{
    /// <summary>
    /// True when the user holds <paramref name="permission"/>: a jurisdiction-level one through their own roles and home
    /// agency (<see cref="RolePermissions.IsGrantedInJurisdiction"/>), any other in <paramref name="agencyId"/>, the agency
    /// they are working in. Every check that has the user's principal goes through this.
    /// </summary>
    public static bool IsGranted(
        this IAgencyRolePermissions roles, Guid agencyId, Guid homeAgencyId, string permission, Func<string, bool> isInRole)
        => Permissions.IsJurisdictionLevel(permission)
            ? RolePermissions.IsGrantedInJurisdiction(permission, homeAgencyId, isInRole)
            : roles.IsGranted(agencyId, permission, isInRole);
}
