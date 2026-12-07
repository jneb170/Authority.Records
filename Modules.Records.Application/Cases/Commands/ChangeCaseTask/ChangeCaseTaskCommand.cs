using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Commands.AssignCaseTask;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Cases.Commands.ChangeCaseTask;

/// <summary>
/// Hands an open task to someone else or moves its due date. For whoever assigned it, the case's
/// primary investigator, or a supervisor or admin.
/// </summary>
[RequiresPermission(Permissions.CaseWork)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CaseTask, SubjectKey = nameof(TaskId))]
public sealed record ChangeCaseTaskCommand(Guid TaskId, Guid AssigneeUserId, DateOnly DueOn) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.CaseTask(TaskId)];
}

public sealed class ChangeCaseTaskValidator : AbstractValidator<ChangeCaseTaskCommand>
{
    public ChangeCaseTaskValidator()
    {
        RuleFor(x => x.TaskId).NotEmpty();
        RuleFor(x => x.AssigneeUserId).NotEmpty().WithMessage("Choose who is to do the task.");
        RuleFor(x => x.DueOn).NotEqual(default(DateOnly)).WithMessage("Choose the due date.");
    }
}

public sealed class ChangeCaseTaskHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser,
    ICaseAssigneeDirectory directory) : IRequestHandler<ChangeCaseTaskCommand>
{
    public async Task Handle(ChangeCaseTaskCommand request, CancellationToken cancellationToken)
    {
        // The agency filter hides another agency's tasks, so "not found" also covers "not yours".
        var task = await db.CaseTasks.FirstOrDefaultAsync(t => t.Id == request.TaskId, cancellationToken)
                   ?? throw new InvalidOperationException("Task not found.");
        var caseRecord = await CaseCommandSupport.LoadAsync(db, task.CaseId, cancellationToken, "Task not found.");
        var userId = tenantProvider.GetUserId();

        await CaseCommandSupport.EnsureCanManageTaskAsync(db, caseRecord, task, userId, currentUser, "change", cancellationToken);
        if (request.AssigneeUserId != task.AssigneeUserId)
        {
            await CaseVisibility.EnsureNotSelfGrantedAsync(
                db, caseRecord.IncidentId, request.AssigneeUserId, userId, "Giving this task to yourself", cancellationToken);
            await AssignCaseTaskHandler.EnsureTaskAssigneeAsync(directory, request.AssigneeUserId, caseRecord.AgencyId, cancellationToken);
        }

        var now = DateTime.UtcNow;
        var clock = await CaseCommandSupport.GetClockAsync(db, caseRecord.AgencyId, now, cancellationToken);
        task.Change(request.AssigneeUserId, request.DueOn, userId, now, clock.Today);

        await CaseTaskSave.SaveAsync(db, cancellationToken);
    }
}
