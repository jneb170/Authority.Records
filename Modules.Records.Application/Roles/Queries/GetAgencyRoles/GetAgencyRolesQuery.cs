using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Roles.Queries.GetAgencyRoles;

/// <summary>The active agency's roles, each with what it holds now and by default (roadmap 1.3).</summary>
[RequiresPermission(Permissions.AdminRoles)]
[Audited(AuditKind.Admin)]
public sealed record GetAgencyRolesQuery : IRequest<IReadOnlyList<AgencyRoleDto>>;

/// <summary>
/// One of the agency's roles. <see cref="Version"/> is what <c>SetAgencyRolePermissionsCommand</c> expects back,
/// so a save does not overwrite a change someone else made in the meantime; 0 for a role never changed.
/// </summary>
public sealed record AgencyRoleDto(
    string Name,
    string Description,
    IReadOnlyList<string> Permissions,
    IReadOnlyList<string> DefaultPermissions,
    IReadOnlyList<string> LockedPermissions,
    bool IsCustomized,
    long Version);
