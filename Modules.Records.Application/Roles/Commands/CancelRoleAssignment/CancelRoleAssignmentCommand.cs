using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Roles.Commands.CancelRoleAssignment;

/// <summary>
/// Calls off a role assigned to somebody in the agency, before it starts or on the day it does (roadmap 1.3R PR 5b, R11): it grants
/// nothing from then on and stays in the history as cancelled. One that started before today is revoked or ended instead. Nobody
/// cancels a role of their own, nor of somebody whose roles there grant more than they hold (<see cref="RoleAssignmentRequests"/>).
/// </summary>
/// <param name="ExpectedVersion">The version the change is based on; another is refused, since somebody changed it meanwhile.</param>
[RequiresPermission(Permissions.AdminUsers)]
[PrivilegedFunction]
[Audited(AuditKind.Admin, Subject = AuditSubjects.RoleAssignment, SubjectKey = nameof(AssignmentId))]
public sealed record CancelRoleAssignmentCommand(Guid AssignmentId, long ExpectedVersion) : IRequest;

public sealed class CancelRoleAssignmentCommandValidator : AbstractValidator<CancelRoleAssignmentCommand>
{
    public CancelRoleAssignmentCommandValidator() => RuleFor(c => c.AssignmentId).NotEqual(Guid.Empty);
}

public sealed class CancelRoleAssignmentHandler(RoleAssignmentRequests requests) : IRequestHandler<CancelRoleAssignmentCommand>
{
    public Task Handle(CancelRoleAssignmentCommand request, CancellationToken cancellationToken)
        => requests.CancelAsync(request.AssignmentId, request.ExpectedVersion, cancellationToken);
}
