using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.AssignCaseTask;

/// <summary>
/// Gives someone a piece of work on a case with a due date. The primary investigator assigns on
/// their own case, to themselves or anyone who can work cases (a patrol officer for a canvass,
/// another investigator for an interview), without giving up the case; supervisors and admins on
/// any case. Needs no lock: the task is a new row of its own.
/// </summary>
/// <param name="TypeCode">Value of an active <c>CaseActivityType</c> picklist item; completing the task logs an entry of this type.</param>
/// <param name="DueOn">Last day to do it, in the agency's calendar. Today or later.</param>
[RequiresPermission(Permissions.CaseWork)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Case, SubjectKey = nameof(CaseId))]
public sealed record AssignCaseTaskCommand(
    Guid CaseId,
    string TypeCode,
    string Instructions,
    Guid AssigneeUserId,
    DateOnly DueOn) : IRequest<Guid>, IRateLimitedCommand, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Case(CaseId)];
}

public sealed class AssignCaseTaskValidator : AbstractValidator<AssignCaseTaskCommand>
{
    public AssignCaseTaskValidator()
    {
        RuleFor(x => x.CaseId).NotEmpty();
        RuleFor(x => x.TypeCode).NotEmpty().WithMessage("Choose the type of task.")
            .MaximumLength(CaseActivity.MaxTypeCodeLength);
        RuleFor(x => x.Instructions).NotEmpty().WithMessage("Say what is to be done.")
            .MaximumLength(CaseTask.MaxInstructionsLength)
            .WithMessage($"Keep the instructions under {CaseTask.MaxInstructionsLength} characters.");
        RuleFor(x => x.AssigneeUserId).NotEmpty().WithMessage("Choose who is to do the task.");
        RuleFor(x => x.DueOn).NotEqual(default(DateOnly)).WithMessage("Choose the due date.");
    }
}

public sealed class AssignCaseTaskHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser,
    ICaseAssigneeDirectory directory) : IRequestHandler<AssignCaseTaskCommand, Guid>
{
    public async Task<Guid> Handle(AssignCaseTaskCommand request, CancellationToken cancellationToken)
    {
        var caseRecord = await CaseCommandSupport.LoadAsync(db, request.CaseId, cancellationToken);
        var userId = tenantProvider.GetUserId();

        await CaseCommandSupport.EnsureCanWorkAsync(db, caseRecord, userId, currentUser, "assign tasks on", cancellationToken);
        await CaseVisibility.EnsureNotSelfGrantedAsync(
            db, caseRecord.IncidentId, request.AssigneeUserId, userId, "Assigning a task to yourself", cancellationToken);

        var typeCode = request.TypeCode.Trim();
        await CaseCommandSupport.EnsureActivityTypeAsync(db, caseRecord.AgencyId, typeCode, "Choose one of the agency's activity types.", cancellationToken);
        await EnsureTaskAssigneeAsync(directory, request.AssigneeUserId, caseRecord.AgencyId, cancellationToken);

        var now = DateTime.UtcNow;
        var clock = await CaseCommandSupport.GetClockAsync(db, caseRecord.AgencyId, now, cancellationToken);

        var task = caseRecord.AssignTask(typeCode, request.Instructions, request.AssigneeUserId, request.DueOn, userId, now, clock.Today);
        db.CaseTasks.Add(task);
        await db.SaveChangesAsync(cancellationToken);
        return task.Id;
    }

    internal static async Task EnsureTaskAssigneeAsync(
        ICaseAssigneeDirectory directory, Guid userId, Guid agencyId, CancellationToken cancellationToken)
    {
        if (!await directory.CanHoldCasesAsync(userId, agencyId, cancellationToken))
            throw new InvalidOperationException(
                "That user can't be given case tasks. Choose an active investigator, officer or supervisor in this agency.");
    }
}
