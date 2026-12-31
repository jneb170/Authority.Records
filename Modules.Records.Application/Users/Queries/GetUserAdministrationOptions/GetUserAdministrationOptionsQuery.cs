using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Users.Queries.GetUserAdministrationOptions;

/// <summary>
/// What the user form offers (classic B1a, <c>GET /api/v1/users/options</c>), as the Users page loads it: every role but
/// Super, the jurisdiction's agencies with those the administrator may grant marked, what stops while the agency has no custodian
/// of records, and the agency's own active roles, which the person screen gives for dates (roadmap 1.3R PR 7). A <see cref="AuditKind.Reference"/>
/// read, as the page's two lookups of the same are (<c>AdminServiceAuditProxy.ReferenceLookups</c>, roadmap 1.4 PR 4c): it
/// names no one's account and holds no criminal justice information.
/// </summary>
[RequiresPermission(Permissions.AdminUsers)]
[Audited(AuditKind.Reference)]
public sealed record GetUserAdministrationOptionsQuery : IRequest<UserAdministrationOptionsDto>;

public sealed class GetUserAdministrationOptionsHandler(
    IUserAccountAdministration users, ITenantProvider tenantProvider, IApplicationDbContext db, IRecordsCustodians custodians,
    IAgencyRolePermissions agencyRoles)
    : IRequestHandler<GetUserAdministrationOptionsQuery, UserAdministrationOptionsDto>
{
    public async Task<UserAdministrationOptionsDto> Handle(GetUserAdministrationOptionsQuery request, CancellationToken cancellationToken)
    {
        var roles = (await users.GetAssignableRolesAsync())
            .Select(role => new UserRoleOptionDto(role, RoleNames.DisplayName(role)))
            .ToList();
        var agencies = await users.GetAgencyOptionsAsync(tenantProvider.GetJurisdictionId());
        var custody = await CourtOrderCustody.ReadAsync(db, custodians, tenantProvider, cancellationToken);
        var agencyId = tenantProvider.GetAgencyId();
        return new UserAdministrationOptionsDto(roles, agencies, custody.UsersNotice,
            [.. agencyRoles.ActiveRoles(agencyId).Select(role => new UserRoleOptionDto(role, agencyRoles.NameOf(agencyId, role)))]);
    }
}
