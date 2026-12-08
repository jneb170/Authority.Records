using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Roles.Queries.GetAgencyRoles;

public sealed class GetAgencyRolesHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetAgencyRolesQuery, IReadOnlyList<AgencyRoleDto>>
{
    public async Task<IReadOnlyList<AgencyRoleDto>> Handle(GetAgencyRolesQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var stored = await db.AgencyRoles
            .AsNoTracking()
            .Where(r => r.AgencyId == agencyId)
            .ToDictionaryAsync(r => r.RoleName, StringComparer.Ordinal, cancellationToken);

        return RoleNames.Agency.Select(role =>
        {
            var defaults = InCatalogueOrder(RolePermissions.For(role));
            stored.TryGetValue(role, out var row);
            // As the resolver does (RoleGrants.Held): a stored role always holds its locked permissions, and only agency
            // permissions at a scope they may be held at (InCatalogueOrder keeps the catalogue's order).
            var grants = RoleGrants.Held(role, row);
            var held = InCatalogueOrder(grants.Keys.ToHashSet(StringComparer.Ordinal));
            return new AgencyRoleDto(
                role,
                PermissionCatalog.DescribeRole(role),
                held,
                defaults,
                InCatalogueOrder(RolePermissions.LockedFor(role)),
                row is not null && (row.IsCustomized || row.IsLegacy),
                row?.Version ?? 0,
                held.Select(p => new RoleGrantDto(p, PermissionScopes.NameOf(grants[p]))).ToList(),
                RoleNames.DisplayName(role),
                row?.IsLegacy == true ? AgencyRole.LegacyBasis : null);
        }).ToList();
    }

    private static IReadOnlyList<string> InCatalogueOrder(IReadOnlySet<string> permissions)
        => Permissions.Agency.Where(permissions.Contains).ToArray();
}
