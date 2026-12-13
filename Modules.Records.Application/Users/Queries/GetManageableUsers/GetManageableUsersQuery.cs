using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Users.Queries.GetManageableUsers;

/// <summary>
/// The users the administrator manages (classic B1a, <c>GET /api/v1/users</c>): those who share one of the administrator's
/// agencies, in the administrator's jurisdiction (#118), a page at a time, by last name, first name, then id. Unlike the
/// Users page, it leaves out a jurisdiction administrator (no home agency) for anyone but a Super user: only Super users
/// manage them (D37), and every route on one answers "not found". Every user it shows is named in its audit row.
/// </summary>
[RequiresPermission(Permissions.AdminUsers)]
[Audited(AuditKind.Admin)]
public sealed record GetManageableUsersQuery(int PageNumber = 1, int PageSize = ListPaging.DefaultPageSize)
    : IRequest<PagedResult<ManagedUserDto>>;

public sealed class GetManageableUsersQueryValidator : AbstractValidator<GetManageableUsersQuery>
{
    public GetManageableUsersQueryValidator() => this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
}

public sealed class GetManageableUsersHandler(IUserAccountAdministration users, ITenantProvider tenantProvider)
    : IRequestHandler<GetManageableUsersQuery, PagedResult<ManagedUserDto>>
{
    public async Task<PagedResult<ManagedUserDto>> Handle(GetManageableUsersQuery request, CancellationToken cancellationToken)
    {
        // The user service reads every user the caller manages; the order is fixed here, ending with the id, so a page never
        // repeats or skips a user whose names are another's.
        var all = (await users.ListManageableAsync(tenantProvider.GetJurisdictionId()))
            .OrderBy(u => u.LastName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(u => u.FirstName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(u => u.Id)
            .ToList();

        var lastPage = Math.Max(1, (int)Math.Ceiling(all.Count / (double)request.PageSize));
        var page = Math.Clamp(request.PageNumber, 1, lastPage);
        var items = all.Skip((page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return new PagedResult<ManagedUserDto>(items, all.Count, page, request.PageSize);
    }
}
