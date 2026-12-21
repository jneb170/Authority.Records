using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Names.Organizations.GetOrganizationContactRoles;

/// <summary>
/// The roles an organization's contact may hold, with their fixed labels and the organization types that may hold each
/// (roadmap 1.13, D11 and D12), in order, so a screen offers the server's labels and the server's rule and keeps no list
/// of its own. The same in every agency: no agency can relabel a role or add one.
/// </summary>
[RequiresPermission(Permissions.NameRead)]
[Audited(AuditKind.Reference)]
public sealed record GetOrganizationContactRolesQuery : IRequest<IReadOnlyList<OrganizationContactRoleDto>>;

/// <summary>
/// A contact role: its code (what a save sends and a row carries), its fixed label, and the organization types that may
/// hold it (codes of <c>GET /names/organization-types</c>), or null when any organization may, its type recorded or not.
/// </summary>
public sealed record OrganizationContactRoleDto(string Code, string Label, IReadOnlyList<string>? OrganizationTypes);

public sealed class GetOrganizationContactRolesHandler
    : IRequestHandler<GetOrganizationContactRolesQuery, IReadOnlyList<OrganizationContactRoleDto>>
{
    private static readonly IReadOnlyList<OrganizationContactRoleDto> Roles = OrganizationContactRoles.All
        .Select(role => new OrganizationContactRoleDto(
            role,
            OrganizationContactRoles.Label(role),
            OrganizationContactRoles.Allows(null, role)
                ? null
                : Domain.Common.OrganizationTypes.All.Where(t => OrganizationContactRoles.Allows(t, role)).ToList()))
        .ToList();

    public Task<IReadOnlyList<OrganizationContactRoleDto>> Handle(
        GetOrganizationContactRolesQuery request, CancellationToken cancellationToken) => Task.FromResult(Roles);
}
