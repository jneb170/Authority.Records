using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Roles.Commands.SetAgencyRolePermissions;

/// <summary>
/// Gives one of the active agency's roles exactly <paramref name="Permissions"/> (roadmap 1.3, migration step 4).
/// Sending the role's default set resets it, so it follows the default from then on.
/// <paramref name="ExpectedVersion"/> is the <c>Version</c> the editor loaded; returns the new one. The editor may add only
/// permissions they hold themselves (D37); removing is always allowed.
/// </summary>
[RequiresPermission(Abstractions.Permissions.AdminRoles)]
[Audited(AuditKind.Admin)]
public sealed record SetAgencyRolePermissionsCommand(
    string RoleName,
    IReadOnlyList<string> Permissions,
    long ExpectedVersion) : IRequest<long>;
