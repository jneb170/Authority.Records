using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Roles.Queries.GetAgencyUsers;

/// <summary>
/// The users of the agency the caller works in (roadmap 1.3, PR 7a; <c>GET /api/v1/users/directory</c>), a page at a time,
/// each with their roles and the unit of their primary assignment today: the read for user pickers and the account review.
/// Unlike <c>GetManageableUsersQuery</c> (classic B1a's <c>GET /users</c>, the users one may change), it lists the active
/// agency's users only, and includes a jurisdiction admin who is a member of it (<c>HasHomeAgency</c> false), since they
/// hold access there; demo visitor accounts and the shared demo sign-in account are left out (<see cref="IUserDirectory"/>),
/// and so is a member of another jurisdiction, who cannot work in the agency (<c>AgencyUsers</c>).
/// Every user on the page is named in the audit row.
/// </summary>
[RequiresPermission(Permissions.AdminUsers)]
[Audited(AuditKind.Admin)]
public sealed record GetAgencyUsersQuery(int PageNumber = 1, int PageSize = ListPaging.DefaultPageSize)
    : IRequest<PagedResult<AgencyDirectoryUserDto>>;

/// <summary>
/// One user of the agency. <see cref="Roles"/> are the keys of the roles they hold in it today, in
/// <see cref="IAgencyRolePermissions.ActiveRoles"/> order; <see cref="HeldRoles"/> every way they hold one today or from a later day,
/// with its days (roadmap 1.3R PR 5b). <see cref="HasHomeAgency"/> is false for a member with no home agency of their own
/// (a jurisdiction admin), whom only Super users manage. <see cref="PrimaryUnitId"/> is the unit of their primary assignment
/// today in the agency's time zone, null when they have none.
/// </summary>
public sealed record AgencyDirectoryUserDto(
    Guid UserId,
    string DisplayName,
    string? Email,
    bool IsActive,
    bool HasHomeAgency,
    IReadOnlyList<string> Roles,
    IReadOnlyList<HeldRoleDto> HeldRoles,
    Guid? PrimaryUnitId,
    string? PrimaryUnitName) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.User, UserId);
}

public sealed class GetAgencyUsersQueryValidator : AbstractValidator<GetAgencyUsersQuery>
{
    public GetAgencyUsersQueryValidator() => this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
}

public sealed class GetAgencyUsersHandler(
    IApplicationDbContext db, ITenantProvider tenant, IUserDirectory users, IAgencyRolePermissions roles, IUserOrganization organization)
    : IRequestHandler<GetAgencyUsersQuery, PagedResult<AgencyDirectoryUserDto>>
{
    public async Task<PagedResult<AgencyDirectoryUserDto>> Handle(GetAgencyUsersQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        // The directory orders by name alone; the id ends the order, so a page never repeats or skips a user whose name is another's.
        var all = (await AgencyUsers.ListAsync(users, tenant, cancellationToken))
            .OrderBy(u => u.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(u => u.UserId)
            .ToList();

        var lastPage = Math.Max(1, (int)Math.Ceiling(all.Count / (double)request.PageSize));
        var page = Math.Clamp(request.PageNumber, 1, lastPage);
        var shown = all.Skip((page - 1) * request.PageSize).Take(request.PageSize).ToList();

        var unitNames = shown.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.OrgUnits.AsNoTracking().Where(u => u.AgencyId == agencyId).ToDictionaryAsync(u => u.Id, u => u.Name, cancellationToken);
        var items = shown.Select(u =>
        {
            var primary = organization.For(agencyId, u.UserId).PrimaryUnitId;
            // admin.users shows emails (the Users screen does), so a user without a name is listed by the directory's fallback.
            return new AgencyDirectoryUserDto(u.UserId, u.DisplayName, u.Email, u.IsActive, u.HasHomeAgency, u.Roles,
                UserAccessReading.RolesOf(roles, agencyId, u), primary, primary is { } id ? unitNames.GetValueOrDefault(id) : null);
        }).ToList();
        return new PagedResult<AgencyDirectoryUserDto>(items, all.Count, page, request.PageSize);
    }
}
