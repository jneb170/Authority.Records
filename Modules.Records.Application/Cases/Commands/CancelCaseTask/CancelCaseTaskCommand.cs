using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.CancelCaseTask;

/// <summary>
/// Withdraws a task that is no longer needed, with a reason. The task stays on the case. For
/// whoever assigned it, the case's primary investigator, or a supervisor or admin.
/// </summary>
[RequiresPermission(Permissions.CaseWork)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CaseTask, SubjectKey = nameof(TaskId))]
public sealed record CancelCaseTaskCommand(Guid TaskId, string Reason) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.CaseTask(TaskId)];
}

public sealed class CancelCaseTaskValidator : AbstractValidator<CancelCaseTaskCommand>
{
    public CancelCaseTaskValidator()
    {
        RuleFor(x => x.TaskId).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Say why the task is no longer needed.")
            .MaximumLength(CaseTask.MaxCancelReasonLength);
    }
}

public sealed class CancelCaseTaskHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser) : IRequestHandler<CancelCaseTaskCommand>
{
    public async Task Handle(CancelCaseTaskCommand request, CancellationToken cancellationToken)
    {
        var task = await db.CaseTasks.FirstOrDefaultAsync(t => t.Id == request.TaskId, cancellationToken)
                   ?? throw new InvalidOperationException("Task not found.");
        var caseRecord = await CaseCommandSupport.LoadAsync(db, task.CaseId, cancellationToken, "Task not found.");
        var userId = tenantProvider.GetUserId();

        await CaseCommandSupport.EnsureCanManageTaskAsync(db, caseRecord, task, userId, currentUser, "cancel", cancellationToken);
        task.Cancel(request.Reason, userId, DateTime.UtcNow);

        await CaseTaskSave.SaveAsync(db, cancellationToken);
    }
}
