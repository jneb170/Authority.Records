using Modules.Records.Application.Common;
using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Organization.Queries;
using Modules.Records.Application.Roles.Commands;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Roles.Queries.GetRoleHolders;

/// <summary>
/// Who holds one of the agency's roles there on <paramref name="On"/>, today when null (roadmap 1.3R PR 5b): each by a standing role,
/// by an assignment that covers the day, or both. Today or a later day only: a standing role keeps no history, so an answer about an
/// earlier day would be a guess (the audit log says who was given what). A demo visitor's account is left out, as from every list of
/// people. A retired role answers who would hold it again if it were reinstated.
/// </summary>
/// <param name="Role">The role's key; one the agency does not have is "Role not found.".</param>
[RequiresPermission(Permissions.AdminRoles)]
[Audited(AuditKind.Admin)]
public sealed record GetRoleHoldersQuery([property: AuditKeep] string Role, DateOnly? On = null) : IRequest<RoleHoldersDto>;

/// <summary>Who holds the role on the day, by name, then id.</summary>
public sealed record RoleHoldersDto(string Role, string DisplayName, bool IsRetired, DateOnly On, IReadOnlyList<RoleHolderDto> Holders)
    : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => Holders.Select(h => h.UserId).Distinct().Select(id => AuditSubject.ById(AuditSubjects.User, id));
}

/// <summary>
/// One way somebody holds the role: a standing role when <paramref name="AssignmentId"/> is null, held for good in every agency of
/// theirs, otherwise an assignment with its days. Somebody with both is listed twice.
/// </summary>
/// <param name="DisplayName">"User without a name" for somebody with none set, never their email, which <c>admin.users</c> alone shows.</param>
/// <param name="IsActive">False for a deactivated account, which signs in to nothing.</param>
public sealed record RoleHolderDto(Guid UserId, string DisplayName, bool IsActive, Guid? AssignmentId, DateOnly? StartsOn, DateOnly? EndsOn);

public sealed class GetRoleHoldersQueryValidator : AbstractValidator<GetRoleHoldersQuery>
{
    public GetRoleHoldersQueryValidator() => RuleFor(q => q.Role).NotEmpty();
}

public sealed class GetRoleHoldersHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IRoleAssignments assignments,
    IUserOrganization organization)
    : IRequestHandler<GetRoleHoldersQuery, RoleHoldersDto>
{
    public async Task<RoleHoldersDto> Handle(GetRoleHoldersQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var today = organization.TodayIn(agencyId);
        var on = request.On ?? today;
        if (on < today)
            throw new ValidationException([new ValidationFailure(nameof(request.On), $"Give today ({today:yyyy-MM-dd} in the agency's time) or a later day.")]);

        var row = await db.AgencyRoles.AsNoTracking()
            .FirstOrDefaultAsync(r => r.AgencyId == agencyId && r.RoleName == request.Role, cancellationToken);
        if (!AgencyRoleNames.IsDefaultKey(request.Role) && (row is null || !AgencyRoleNames.Counts(row)))
            throw new InvalidOperationException(AgencyRoleWriter.RoleNotFound);

        var holders = await assignments.HoldersAsync(agencyId, request.Role, on, cancellationToken);
        return new RoleHoldersDto(
            request.Role,
            AgencyRoleNames.NameShown(request.Role, row),
            row?.IsRetired == true,
            on,
            holders
                .Select(h => new RoleHolderDto(h.UserId, AccountNames.NameButNoEmail(h.Name) ?? OrganizationDtos.UserWithoutName, h.IsActive, h.AssignmentId, h.StartsOn, h.EndsOn))
                .OrderBy(h => h.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(h => h.UserId).ThenBy(h => h.StartsOn)
                .ToList());
    }
}
