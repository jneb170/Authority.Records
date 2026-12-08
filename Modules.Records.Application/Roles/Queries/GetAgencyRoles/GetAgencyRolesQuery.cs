using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Roles.Queries.GetAgencyRoles;

/// <summary>
/// The active agency's roles, each with what it holds now and by default (roadmap 1.3), and from PR 5 the scope of each
/// grant: <c>GET /api/v1/roles</c> and the Roles page.
/// </summary>
[RequiresPermission(Permissions.AdminRoles)]
[Audited(AuditKind.Admin)]
public sealed record GetAgencyRolesQuery : IRequest<IReadOnlyList<AgencyRoleDto>>;

/// <summary>
/// One of the agency's roles. <see cref="Version"/> is what <c>SetAgencyRolePermissionsCommand</c>,
/// <c>SetAgencyRoleGrantsCommand</c> and <c>ResetAgencyRoleCommand</c> expect back, so a save does not overwrite a change
/// someone else made in the meantime; 0 for a role never changed. <see cref="Grants"/> is <see cref="Permissions"/> with the
/// scope each is held at (roadmap 1.3, PR 5); the default role set holds some narrower than agency (PR 6).
/// <see cref="DisplayName"/> is what people read for the role (PR 6). A role kept on its legacy basis (<see cref="Basis"/>
/// <c>Legacy</c>, D26) holds more than its default, so it shows as changed (<see cref="IsCustomized"/>), and a reset puts it
/// on the default.
/// </summary>
public sealed record AgencyRoleDto(
    string Name,
    string Description,
    IReadOnlyList<string> Permissions,
    IReadOnlyList<string> DefaultPermissions,
    IReadOnlyList<string> LockedPermissions,
    bool IsCustomized,
    long Version,
    IReadOnlyList<RoleGrantDto> Grants,
    string DisplayName,
    string? Basis);

/// <summary>A permission a role holds and the scope it holds it at: <c>own</c>, <c>assigned</c>, <c>unit</c>, <c>division</c> or <c>agency</c>.</summary>
public sealed record RoleGrantDto(string Permission, string Scope);
