using System.Security.Claims;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Application-layer view of the currently authenticated user.
/// Lets handlers and pipeline behaviors check role membership without
/// taking a direct dependency on AspNetCore's HttpContext.
/// </summary>
public interface ICurrentUserContext
{
    /// <summary>
    /// The keys of the roles the user holds in the agency they work in, as <see cref="IUserAgencyRoles"/> answers it (roadmap
    /// 1.3R, R12); none when nobody is signed in. This default, for hosts and tests that answer <see cref="IsInRole"/> alone,
    /// lists none.
    /// </summary>
    IReadOnlyList<string> Roles => [];

    /// <summary>
    /// Whether <paramref name="roleName"/> is one of <see cref="Roles"/>, spelled exactly. A retired role is not, whoever still
    /// holds it. Ask <see cref="HasPermission"/> for what the user may do; this is for a rule about the role itself.
    /// </summary>
    bool IsInRole(string roleName);

    /// <summary>
    /// Whether the user holds <paramref name="roleName"/> today and on every later day (<see cref="IUserAgencyRoles.RolesForGood"/>):
    /// not one assigned to them until a date. Ask it, not <see cref="IsInRole"/>, of whoever puts a permission into a role: the role
    /// keeps it for good, so nobody passes on for good what they hold for a while (D37 over time, roadmap 1.3R, R13). This default
    /// is for hosts and tests whose roles have no dates.
    /// </summary>
    bool HoldsRoleForGood(string roleName) => IsInRole(roleName);

    /// <summary>
    /// Whether the user holds <paramref name="roleName"/> today or on any later day (<see cref="IUserAgencyRoles.RolesNowOrLater"/>):
    /// whether a change of the role is a change of their own access (roadmap 1.3R, R9 and R24). This default is for hosts and tests
    /// whose roles have no dates.
    /// </summary>
    bool HoldsRoleNowOrLater(string roleName) => IsInRole(roleName);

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
    /// As <see cref="ScopeOf"/>, by the roles the user holds for good (<see cref="HoldsRoleForGood"/>): what they may put into a
    /// role through a configuration file. This default is for hosts and tests whose roles have no dates.
    /// </summary>
    PermissionScope? ScopeForGood(string permission) => ScopeOf(permission);

    /// <summary>
    /// True when the current user is on the public demo: the shared "Try the demo" account or a visitor's own.
    /// The shared account is matched by email (the legacy <c>Demo</c> role was
    /// removed), so this is the only runtime marker that distinguishes demo
    /// traffic. Used to apply abuse limits that don't affect real users.
    /// </summary>
    bool IsDemoUser { get; }

    /// <summary>
    /// True when the current user is the one demo account that several visitors may be using at once, not a visitor's own
    /// (roadmap 3.11, D27). This default, for a host that cannot tell the two apart, takes every demo user as sharing it.
    /// </summary>
    bool IsSharedDemoAccount => IsDemoUser;

    /// <summary>
    /// The signed-in user of the browser session this work comes from (roadmap 1.5 PR 3a, D1): the user of an HTTP request,
    /// or of a Blazor circuit a browser opened. Null for work with no user, and for work the host runs as a user outside any
    /// request or circuit (the demo seeder sets a user on a scope of its own), which has no session to check. The session
    /// gate (<see cref="ISessionGate"/>) reads it; this default, for hosts and tests without browsers, has none.
    /// </summary>
    ClaimsPrincipal? BrowserUser => null;

    /// <summary>
    /// The <c>sid</c> of <see cref="BrowserUser"/>'s session (roadmap 1.4, D16; 1.5, D1); null when there is none. The gate
    /// checks the whole principal (its user as well as its <c>sid</c>); this is for code that names the session, such as PR
    /// 7b's re-authentication check.
    /// </summary>
    string? SessionId => BrowserUser?.FindFirst(AuditClaims.SessionId)?.Value;
}
