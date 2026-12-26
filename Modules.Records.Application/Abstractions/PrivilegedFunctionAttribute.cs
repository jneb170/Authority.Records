namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Marks a MediatR request as a privileged function (roadmap 1.5 PR 7b, D19; CJIS IA-11, AC-6(1)): a change of who may sign in,
/// of what anyone may do, or of the audit trail's own rules. A signed-in person must have given their password within
/// <c>PrivilegedReauthenticationMinutes</c>, or <c>ReauthenticationBehavior</c> refuses it and the screen asks for it.
/// </summary>
/// <remarks>
/// Every change that needs one of <see cref="PrivilegedPermissions.All"/> must carry it, beside
/// <see cref="RequiresPermissionAttribute"/>, and no read may; <c>PrivilegedFunctionCoverageTests</c> fails otherwise. A request
/// that is privileged for some of the things it may name carries <see cref="ISometimesPrivileged"/> instead.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class PrivilegedFunctionAttribute : Attribute;

/// <summary>
/// A request that is a privileged function (<see cref="PrivilegedFunctionAttribute"/>) only for some of what it may name: setting
/// one of the agency's settings is one for the session limits and not for a print heading. Implement it explicitly, so that the
/// audit row of the request, which holds its public properties, does not show it.
/// </summary>
public interface ISometimesPrivileged
{
    /// <summary>Whether this request, by what it names, is a privileged function.</summary>
    bool IsPrivileged { get; }

    /// <summary>
    /// The permission its handler asks for besides the request's own, or null. Somebody without it is refused by the handler and
    /// never asked for their password first: a confirmation would only be followed by the refusal (D19).
    /// </summary>
    string? HandlerAlsoRequires { get; }
}

/// <summary>The permissions whose changes are privileged functions (roadmap 1.5 PR 7b, D19).</summary>
public static class PrivilegedPermissions
{
    /// <summary>
    /// The seven D19 names (users, roles, agencies, the agency's structure, jurisdictions, and the audit trail's rules), and two
    /// that do the same work elsewhere: setting an agency up, which writes its settings and units, and the keys of outside
    /// systems, which sign in as a person's password does.
    /// </summary>
    public static readonly IReadOnlyList<string> All =
    [
        Permissions.AdminUsers, Permissions.AdminRoles, Permissions.AdminAgencies, Permissions.AdminOrg,
        Permissions.SuperJurisdictions, Permissions.AuditManage, Permissions.SuperAuditManage,
        Permissions.AgencySetUp, Permissions.InterfaceKeys,
    ];
}
