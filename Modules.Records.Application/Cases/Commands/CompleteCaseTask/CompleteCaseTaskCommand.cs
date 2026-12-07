using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.CompleteCaseTask;

/// <summary>
/// Marks a task done by logging what was done: an activity-log entry of the task's type,
/// performed by the signed-in user, which the task then points to. For the task's assignee, the
/// case's primary investigator, or a supervisor or admin. Returns the new entry's id.
/// </summary>
[RequiresPermission(Permissions.CaseWork)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CaseTask, SubjectKey = nameof(TaskId))]
public sealed record CompleteCaseTaskCommand(
    Guid TaskId,
    DateTime PerformedOnUtc,
    string Summary,
    Guid? NarrativeId = null) : IRequest<Guid>, IRateLimitedCommand, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.CaseTask(TaskId)];
}

public sealed class CompleteCaseTaskValidator : AbstractValidator<CompleteCaseTaskCommand>
{
    public CompleteCaseTaskValidator()
    {
        RuleFor(x => x.TaskId).NotEmpty();
        RuleFor(x => x.PerformedOnUtc).NotEqual(default(DateTime)).WithMessage("Enter when it was done.");
        RuleFor(x => x.Summary).NotEmpty().WithMessage("Describe what was done.")
            .MaximumLength(CaseActivity.MaxSummaryLength)
            .WithMessage($"Keep the summary under {CaseActivity.MaxSummaryLength} characters. Put a longer account in a supplement and link it.");
    }
}

public sealed class CompleteCaseTaskHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser) : IRequestHandler<CompleteCaseTaskCommand, Guid>
{
    public async Task<Guid> Handle(CompleteCaseTaskCommand request, CancellationToken cancellationToken)
    {
        var task = await db.CaseTasks.FirstOrDefaultAsync(t => t.Id == request.TaskId, cancellationToken)
                   ?? throw new InvalidOperationException("Task not found.");
        var caseRecord = await CaseCommandSupport.LoadAsync(db, task.CaseId, cancellationToken, "Task not found.");
        var userId = tenantProvider.GetUserId();

        await CaseCommandSupport.EnsureCanDoTaskAsync(db, caseRecord, task, userId, currentUser, cancellationToken);
        await CaseCommandSupport.EnsureNarrativeOnIncidentAsync(db, currentUser, caseRecord, request.NarrativeId, cancellationToken);

        var entry = caseRecord.CompleteTask(
            task, CaseCommandSupport.AsUtc(request.PerformedOnUtc), request.Summary, request.NarrativeId, userId, DateTime.UtcNow);
        db.CaseActivities.Add(entry);

        await CaseTaskSave.SaveAsync(db, cancellationToken);
        return entry.Id;
    }
}
