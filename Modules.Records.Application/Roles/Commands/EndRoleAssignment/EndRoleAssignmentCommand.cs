using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Roles.Commands.EndRoleAssignment;

/// <summary>
/// Makes <paramref name="EndsOn"/> the last day of a role assigned to somebody in the agency (roadmap 1.3R PR 5b, R11): today or
/// later, and only nearer than its last day now. A longer period is a new assignment, given and checked again
/// (<c>AssignRoleCommand</c>). Nobody ends a role of their own, nor of somebody whose roles there grant more than they hold
/// (<see cref="RoleAssignmentRequests"/>). Returns the assignment's new version.
/// </summary>
/// <param name="ExpectedVersion">The version the change is based on; another is refused, since somebody changed it meanwhile.</param>
[RequiresPermission(Permissions.AdminUsers)]
[PrivilegedFunction]
[Audited(AuditKind.Admin, Subject = AuditSubjects.RoleAssignment, SubjectKey = nameof(AssignmentId))]
public sealed record EndRoleAssignmentCommand(Guid AssignmentId, DateOnly EndsOn, long ExpectedVersion) : IRequest<long>;

public sealed class EndRoleAssignmentCommandValidator : AbstractValidator<EndRoleAssignmentCommand>
{
    public EndRoleAssignmentCommandValidator()
    {
        RuleFor(c => c.AssignmentId).NotEqual(Guid.Empty);
        RuleFor(c => c.EndsOn).NotEqual(default(DateOnly)).WithMessage("Give the last day.");
    }
}

public sealed class EndRoleAssignmentHandler(RoleAssignmentRequests requests) : IRequestHandler<EndRoleAssignmentCommand, long>
{
    public async Task<long> Handle(EndRoleAssignmentCommand request, CancellationToken cancellationToken)
        => (await requests.EndAsync(request.AssignmentId, request.EndsOn, request.ExpectedVersion, cancellationToken)).Version;
}
