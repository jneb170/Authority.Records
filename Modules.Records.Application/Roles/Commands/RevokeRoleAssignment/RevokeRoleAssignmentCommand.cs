using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Roles.Commands.RevokeRoleAssignment;

/// <summary>
/// Stops a role assigned to somebody in the agency at once, today its last day (roadmap 1.3R PR 5b, R11): at the next check of an
/// open session they no longer hold it. One that has not started is cancelled instead (<c>CancelRoleAssignmentCommand</c>). Nobody
/// revokes a role of their own, nor of somebody whose roles there grant more than they hold (<see cref="RoleAssignmentRequests"/>).
/// Returns the assignment's new version.
/// </summary>
/// <param name="ExpectedVersion">The version the change is based on; another is refused, since somebody changed it meanwhile.</param>
[RequiresPermission(Permissions.AdminUsers)]
[PrivilegedFunction]
[Audited(AuditKind.Admin, Subject = AuditSubjects.RoleAssignment, SubjectKey = nameof(AssignmentId))]
public sealed record RevokeRoleAssignmentCommand(Guid AssignmentId, long ExpectedVersion) : IRequest<long>;

public sealed class RevokeRoleAssignmentCommandValidator : AbstractValidator<RevokeRoleAssignmentCommand>
{
    public RevokeRoleAssignmentCommandValidator() => RuleFor(c => c.AssignmentId).NotEqual(Guid.Empty);
}

public sealed class RevokeRoleAssignmentHandler(RoleAssignmentRequests requests) : IRequestHandler<RevokeRoleAssignmentCommand, long>
{
    public async Task<long> Handle(RevokeRoleAssignmentCommand request, CancellationToken cancellationToken)
        => (await requests.RevokeAsync(request.AssignmentId, request.ExpectedVersion, cancellationToken)).Version;
}
