using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Organization.Queries;
using Modules.Records.Application.Roles.Queries.GetSeparationRules;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Roles.Queries.GetSeparationRuleUsers;

/// <summary>
/// The agency's active users in conflict under one rule that keeps permissions apart (roadmap 1.3 PR 7c;
/// <c>GET /api/v1/separation-rules/{id}/users</c>): <see cref="SeparationRules.UserAdminRestricted"/>, or one of the agency's
/// pairs by its id, a page at a time, by name then id, each with their roles and what they hold of each side; those who will be by a
/// role assigned from a later day too, with that day (roadmap 1.3R PR 5b). Empty while the
/// rule is off. Users are those of <see cref="IUserDirectory"/>: the demo visitor accounts and the shared demo sign-in account
/// are left out. Every user on the page is named in the audit row.
/// </summary>
[RequiresPermission(Permissions.AdminRoles)]
[Audited(AuditKind.Admin)]
public sealed record GetSeparationRuleUsersQuery(
    [property: AuditKeep] string Id,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize) : IRequest<PagedResult<SeparationUserConflictDto>>;

/// <summary>
/// A user in conflict. <see cref="DisplayName"/> is "User without a name" for a user with no name set when the caller does
/// not hold <c>admin.users</c>, which alone shows emails. <see cref="From"/> is the day the conflict begins, a later one than today;
/// null when they are in it now. <see cref="Roles"/> are the keys of the roles they hold that day, in
/// <see cref="IAgencyRolePermissions.ActiveRoles"/> order; <see cref="SideA"/> and <see cref="SideB"/> what those hold of each side.
/// </summary>
public sealed record SeparationUserConflictDto(
    Guid UserId,
    string DisplayName,
    bool HasHomeAgency,
    DateOnly? From,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> SideA,
    IReadOnlyList<string> SideB) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.User, UserId);
}

public sealed class GetSeparationRuleUsersQueryValidator : AbstractValidator<GetSeparationRuleUsersQuery>
{
    public GetSeparationRuleUsersQueryValidator()
    {
        RuleFor(q => q.Id)
            .Must(id => id == SeparationRules.UserAdminRestricted || Guid.TryParse(id, out _))
            .WithMessage(q => $"\"{q.Id}\" is not a rule that keeps permissions apart: use {SeparationRules.UserAdminRestricted} or the id of one of the agency's pairs.");
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
    }
}

public sealed class GetSeparationRuleUsersHandler(
    ITenantProvider tenant,
    ISeparationOfDuties separation,
    IAgencyRolePermissions roles,
    IUserDirectory users,
    IUserOrganization organization,
    ICurrentUserContext currentUser) : IRequestHandler<GetSeparationRuleUsersQuery, PagedResult<SeparationUserConflictDto>>
{
    /// <summary>The answer for a pair the agency does not have (404).</summary>
    public const string NotFound = "Separation rule not found.";

    public async Task<PagedResult<SeparationUserConflictDto>> Handle(GetSeparationRuleUsersQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var rule = (await separation.ReadAsync(agencyId, cancellationToken)).Rules
            .FirstOrDefault(r => string.Equals(r.Id, request.Id.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException(NotFound);

        var managesUsers = currentUser.HasPermission(Permissions.AdminUsers);
        var today = organization.TodayIn(agencyId);
        var inConflict = rule.Mode == SeparationModes.Off
            ? []
            : SeparationConflictReading.Users(rule, agencyId, roles, await SeparationConflictReading.UsersAsync(users, tenant, cancellationToken), today)
                .Select(x => new SeparationUserConflictDto(
                    x.User.UserId, OrganizationDtos.ShownName(x.User, managesUsers), x.User.HasHomeAgency, x.From > today ? x.From : null, x.Roles, x.A, x.B))
                .OrderBy(u => u.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(u => u.UserId)
                .ToList();

        var lastPage = Math.Max(1, (int)Math.Ceiling(inConflict.Count / (double)request.PageSize));
        var page = Math.Clamp(request.PageNumber, 1, lastPage);
        return new PagedResult<SeparationUserConflictDto>(
            inConflict.Skip((page - 1) * request.PageSize).Take(request.PageSize).ToList(), inConflict.Count, page, request.PageSize);
    }
}
