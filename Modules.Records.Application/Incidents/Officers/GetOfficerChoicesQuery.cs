using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Incidents.Officers;

/// <summary>
/// One of the agency's users who may be named an officer of record on a report (post-MVP item 1), with their badge or ID
/// number in the agency. <see cref="CanReport"/> is true when they may be its reporting officer (they hold
/// <c>incident.write</c>); any of them may be an assisting officer.
/// </summary>
public sealed record OfficerChoiceDto(Guid UserId, string Name, string? BadgeNumber, bool CanReport);

/// <summary>
/// The agency's active users a report writer can name as its officers (post-MVP item 1), by name. Demo visitor accounts are
/// left out, as in every list of the agency's users; the user asking may always name themselves, and a screen shows the
/// officers a report already names from the report itself.
/// </summary>
[ScopeCheckedInHandler("Names no record: it lists the agency's users a report can name as its officers.")]
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Reference)]
public sealed record GetOfficerChoicesQuery : IRequest<IReadOnlyList<OfficerChoiceDto>>;

public sealed class GetOfficerChoicesHandler(
    IApplicationDbContext db, ITenantProvider tenant, IUserDirectory directory, IAgencyRolePermissions roles)
    : IRequestHandler<GetOfficerChoicesQuery, IReadOnlyList<OfficerChoiceDto>>
{
    public async Task<IReadOnlyList<OfficerChoiceDto>> Handle(GetOfficerChoicesQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        if (agencyId == Guid.Empty)
            return [];
        // The agency's users of its jurisdiction (AgencyUsers, as the access reads list them), active and named.
        var users = (await Modules.Records.Application.Roles.Queries.AgencyUsers.ListAsync(directory, tenant, cancellationToken)).Where(u => u.IsActive && u.HasName).ToList();
        var badges = await db.Personnel.AsNoTracking().Where(p => p.AgencyId == agencyId && p.BadgeNumber != null)
            .ToDictionaryAsync(p => p.UserId, p => p.BadgeNumber, cancellationToken);
        return users
            .Select(u => new OfficerChoiceDto(u.UserId, u.DisplayName, badges.GetValueOrDefault(u.UserId),
                roles.IsGranted(agencyId, u.UserId, Permissions.IncidentWrite, role => u.Roles.Contains(role, StringComparer.Ordinal))))
            .OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(u => u.UserId)
            .ToList();
    }
}
