using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.SuspendCase;

/// <summary>
/// Suspends a case with no workable leads in one step. A supervisor who is not working the case
/// does this as the approver; the case's own investigator only where the agency allows
/// self-approval (<see cref="ConfigurationKeys.CaseClosureApproval"/>). Otherwise the investigator
/// uses <c>RequestCaseSuspensionCommand</c>.
/// </summary>
[RequiresPermission(Permissions.CaseWork)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Case, SubjectKey = nameof(CaseId))]
public sealed record SuspendCaseCommand(Guid CaseId, string SuspensionReason, string Reason) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Case(CaseId)];
}

public sealed class SuspendCaseValidator : AbstractValidator<SuspendCaseCommand>
{
    public SuspendCaseValidator()
    {
        RuleFor(x => x.CaseId).NotEmpty();
        RuleFor(x => x.SuspensionReason).Must(CaseDispositions.IsSuspensionReason)
            .WithMessage("Choose a suspension reason.");
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Describe what was done before suspending the case.")
            .MaximumLength(Case.MaxReasonLength);
    }
}

public sealed class SuspendCaseHandler(IApplicationDbContext db, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    : IRequestHandler<SuspendCaseCommand>
{
    public async Task Handle(SuspendCaseCommand request, CancellationToken cancellationToken)
    {
        var caseRecord = await CaseCommandSupport.LoadAsync(db, request.CaseId, cancellationToken);
        var userId = tenantProvider.GetUserId();
        var selfApproval = await CaseCommandSupport.AllowsSelfApprovalAsync(db, caseRecord.AgencyId, cancellationToken);
        await CaseCommandSupport.EnsureCanEndInOneStepAsync(db, caseRecord, userId, currentUser, selfApproval, "suspend", cancellationToken);

        var openTasks = await CaseCommandSupport.CountOpenTasksAsync(db, caseRecord.Id, cancellationToken);
        var openFilings = await Filing.CaseFilingSupport.CountOpenFilingsAsync(db, caseRecord.Id, cancellationToken);
        caseRecord.Suspend(request.SuspensionReason, request.Reason, userId, DateTime.UtcNow, openTasks, selfApproval, openFilings);
        await db.SaveChangesAsync(cancellationToken);
    }
}
