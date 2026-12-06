namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Application-layer view of the currently authenticated user.
/// Lets handlers and pipeline behaviors check role membership without
/// taking a direct dependency on AspNetCore's HttpContext.
/// </summary>
public interface ICurrentUserContext
{
    bool IsInRole(string roleName);

    /// <summary>
    /// True when one of the user's roles holds <paramref name="permission"/> (one of <see cref="Permissions"/>).
    /// Check permissions, not role names: roles are bundles each agency edits (roadmap 1.3). This default asks the
    /// default role set only; the hosts' implementations ask <see cref="IAgencyRolePermissions"/> for the user's
    /// active agency, so an agency's changes to its roles apply.
    /// </summary>
    bool HasPermission(string permission) => RolePermissions.IsGranted(permission, IsInRole);

    /// <summary>
    /// The widest scope at which one of the user's roles holds <paramref name="permission"/> (roadmap 1.3, PR 5, D23); null
    /// when <see cref="HasPermission"/> says they do not hold it. <see cref="HasPermission"/> stays "held at any scope"; what
    /// a scope narrower than agency covers is decided record by record (<see cref="RecordAccess"/>). This default answers
    /// agency scope for a held permission, as every default role holds it; the hosts' implementations ask
    /// <see cref="IAgencyRolePermissions"/>, so an agency's narrower grants apply.
    /// </summary>
    PermissionScope? ScopeOf(string permission) => HasPermission(permission) ? PermissionScope.Agency : null;

    /// <summary>
    /// True when the current user is the shared public "Try the demo" account.
    /// The demo identity is matched by email (the legacy <c>Demo</c> role was
    /// removed), so this is the only runtime marker that distinguishes demo
    /// traffic. Used to apply abuse limits that don't affect real users.
    /// </summary>
    bool IsDemoUser { get; }
}
