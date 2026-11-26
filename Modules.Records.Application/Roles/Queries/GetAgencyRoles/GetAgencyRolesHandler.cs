using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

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
            // As the resolver does: a stored role always holds its locked permissions, and only agency permissions
            // (InCatalogueOrder drops any other name, such as one a later release removed).
            var held = row is null
                ? defaults
                : InCatalogueOrder(new HashSet<string>(row.EffectivePermissions(defaults).Concat(RolePermissions.LockedFor(role))));
            return new AgencyRoleDto(
                role,
                PermissionCatalog.DescribeRole(role),
                held,
                defaults,
                InCatalogueOrder(RolePermissions.LockedFor(role)),
                row?.IsCustomized == true,
                row?.Version ?? 0);
        }).ToList();
    }

    private static IReadOnlyList<string> InCatalogueOrder(IReadOnlySet<string> permissions)
        => Permissions.Agency.Where(permissions.Contains).ToArray();
}
