using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Roles.Commands.AssignRole;

/// <summary>
/// Gives one of the agency's people one of its roles, its own included, from <paramref name="StartsOn"/> to
/// <paramref name="EndsOn"/>, the last day, for good when null (roadmap 1.3R PR 5b, R11 and R13): the agency's own days, from today
/// or later, in this agency alone, beside whatever roles they hold already. Nobody gives themselves a role, nor one that grants what
/// they do not hold themselves on every one of those days (<see cref="RoleAssignmentRequests"/>).
/// </summary>
/// <param name="Role">The role's key.</param>
/// <param name="ConfirmRestrictedAccess">Confirms the restricted access, or the permissions of a module limited to units, that the
/// role holds (R10); without it such a role is refused (<see cref="ConfirmationRequiredException"/>).</param>
[RequiresPermission(Permissions.AdminUsers)]
[PrivilegedFunction]
[Audited(AuditKind.Admin, Subject = AuditSubjects.User, SubjectKey = nameof(UserId))]
public sealed record AssignRoleCommand(
    Guid UserId,
    [property: AuditKeep] string Role,
    DateOnly StartsOn,
    DateOnly? EndsOn = null,
    bool ConfirmRestrictedAccess = false) : IRequest<RoleAssignmentVersion>;

/// <summary>An assignment and its version, which the next change of it names.</summary>
public sealed record RoleAssignmentVersion(Guid Id, long Version);

public sealed class AssignRoleCommandValidator : AbstractValidator<AssignRoleCommand>
{
    public AssignRoleCommandValidator()
    {
        RuleFor(c => c.UserId).NotEqual(Guid.Empty);
        RuleFor(c => c.Role).NotEmpty().WithMessage("Name the role to give.").MaximumLength(Domain.Entities.AgencyRole.KeyMaxLength);
        RuleFor(c => c.StartsOn).NotEqual(default(DateOnly)).WithMessage("Give the first day.");
        RuleFor(c => c.EndsOn)
            .GreaterThanOrEqualTo(c => c.StartsOn)
            .When(c => c.EndsOn is not null)
            .WithMessage("The last day is the first one or a later one.");
    }
}

public sealed class AssignRoleHandler(RoleAssignmentRequests requests) : IRequestHandler<AssignRoleCommand, RoleAssignmentVersion>
{
    public async Task<RoleAssignmentVersion> Handle(AssignRoleCommand request, CancellationToken cancellationToken)
    {
        var given = await requests.GiveAsync(
            request.UserId, request.Role, request.StartsOn, request.EndsOn, request.ConfirmRestrictedAccess, cancellationToken);
        return new RoleAssignmentVersion(given.Id, given.Version);
    }
}
