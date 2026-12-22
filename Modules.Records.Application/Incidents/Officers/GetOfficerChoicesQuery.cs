using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Incidents.Officers;

/// <summary>
/// One of the agency's users who may be named an officer of record on a report (post-MVP item 1), with their badge or ID
/// number in the agency. <see cref="CanReport"/> is true when they may be the officer who answers for it (they hold the
/// record's write permission: <c>incident.write</c> for an incident's reporting officer, <c>arrest.write</c> for an arrest's
/// arresting officer, <c>fieldcontact.write</c> for a field contact's reporting officer); any of them may be an assisting officer, or an arrest's transporting officer.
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

/// <summary>
/// The agency's active users an arrest's writer can name as its officers (post-MVP item 1, PR 2): the arresting officer from
/// those who hold <c>arrest.write</c>, the transporting and assisting officers from any of them. As <see cref="GetOfficerChoicesQuery"/>.
/// </summary>
[ScopeCheckedInHandler("Names no record: it lists the agency's users an arrest can name as its officers.")]
[RequiresPermission(Permissions.ArrestWrite)]
[Audited(AuditKind.Reference)]
public sealed record GetArrestOfficerChoicesQuery : IRequest<IReadOnlyList<OfficerChoiceDto>>;

/// <summary>
/// The agency's active users a field contact can name as its officers (roadmap 1.17, A6): the reporting officer, whom a
/// reviewer may replace, from those who hold <c>fieldcontact.write</c>, and the others present from any of them. As
/// <see cref="GetOfficerChoicesQuery"/>.
/// </summary>
[ScopeCheckedInHandler("Names no record: it lists the agency's users a field contact can name as its officers.")]
[RequiresPermission(Permissions.FieldContactWrite)]
[Audited(AuditKind.Reference)]
public sealed record GetFieldContactOfficerChoicesQuery : IRequest<IReadOnlyList<OfficerChoiceDto>>;

public sealed class GetOfficerChoicesHandler(
    IApplicationDbContext db, ITenantProvider tenant, IUserDirectory directory, IAgencyRolePermissions roles)
    : IRequestHandler<GetOfficerChoicesQuery, IReadOnlyList<OfficerChoiceDto>>,
      IRequestHandler<GetArrestOfficerChoicesQuery, IReadOnlyList<OfficerChoiceDto>>,
      IRequestHandler<GetFieldContactOfficerChoicesQuery, IReadOnlyList<OfficerChoiceDto>>
{
    public Task<IReadOnlyList<OfficerChoiceDto>> Handle(GetOfficerChoicesQuery request, CancellationToken cancellationToken) =>
        ChoicesAsync(Permissions.IncidentWrite, cancellationToken);

    public Task<IReadOnlyList<OfficerChoiceDto>> Handle(GetArrestOfficerChoicesQuery request, CancellationToken cancellationToken) =>
        ChoicesAsync(Permissions.ArrestWrite, cancellationToken);

    public Task<IReadOnlyList<OfficerChoiceDto>> Handle(GetFieldContactOfficerChoicesQuery request, CancellationToken cancellationToken) =>
        ChoicesAsync(Permissions.FieldContactWrite, cancellationToken);

    /// <param name="answers">The permission the officer who answers for the record holds.</param>
    private async Task<IReadOnlyList<OfficerChoiceDto>> ChoicesAsync(string answers, CancellationToken cancellationToken)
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
                roles.IsGranted(agencyId, u.UserId, answers, role => u.Roles.Contains(role, StringComparer.Ordinal))))
            .OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(u => u.UserId)
            .ToList();
    }
}
