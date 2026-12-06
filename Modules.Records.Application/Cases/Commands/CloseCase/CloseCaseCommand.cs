using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.CloseCase;

/// <summary>
/// Closes a case with a disposition in one step. A supervisor who is not working the case does
/// this as the approver; the case's own investigator only where the agency allows self-approval.
/// Otherwise the investigator uses <c>RequestCaseClosureCommand</c>. With the disposition
/// <see cref="CaseDispositions.ClearedExceptionally"/> it also clears the incident exceptionally
/// (NIBRS DE 4 and DE 5), which needs <see cref="Permissions.IncidentClear"/> as well; every other
/// disposition records the agency's outcome only.
/// </summary>
[RequiresPermission(Permissions.CaseWork)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Case, SubjectKey = nameof(CaseId))]
public sealed record CloseCaseCommand(Guid CaseId, string Disposition, string Reason, CaseClearanceInput? ExceptionalClearance = null) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Case(CaseId)];
}

public sealed class CloseCaseValidator : AbstractValidator<CloseCaseCommand>
{
    public CloseCaseValidator()
    {
        RuleFor(x => x.CaseId).NotEmpty();
        RuleFor(x => x.Disposition).Must(CaseDispositions.IsClosingDisposition)
            .WithMessage("Choose a closing disposition.");
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Describe the outcome before closing the case.")
            .MaximumLength(Case.MaxReasonLength);
        CaseClearanceValidation.Add(this, x => x.Disposition, x => x.ExceptionalClearance);
    }
}

public sealed class CloseCaseHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser,
    IModificationContext modificationContext)
    : IRequestHandler<CloseCaseCommand>
{
    public async Task Handle(CloseCaseCommand request, CancellationToken cancellationToken)
    {
        var caseRecord = await CaseCommandSupport.LoadAsync(db, request.CaseId, cancellationToken);
        var userId = tenantProvider.GetUserId();
        var selfApproval = await CaseCommandSupport.AllowsSelfApprovalAsync(db, caseRecord.AgencyId, cancellationToken);
        await CaseCommandSupport.EnsureCanEndInOneStepAsync(db, caseRecord, userId, currentUser, selfApproval, "close", cancellationToken);
        var clearance = CaseClearance.From(request.ExceptionalClearance);
        if (clearance is not null)
            await CaseClearance.EnsureMayClearAsync(db, currentUser, caseRecord.IncidentId, cancellationToken);

        CaseCommandSupport.EnsureMayChooseClearedByArrest(db, request.Disposition);
        var hasArrest = await CaseCommandSupport.HasLinkedArrestAsync(db, caseRecord, cancellationToken);
        var openTasks = await CaseCommandSupport.CountOpenTasksAsync(db, caseRecord.Id, cancellationToken);
        var openFilings = await Filing.CaseFilingSupport.CountOpenFilingsAsync(db, caseRecord.Id, cancellationToken);

        caseRecord.Close(request.Disposition, request.Reason, hasArrest, userId, DateTime.UtcNow, openTasks, selfApproval, openFilings, clearance);
        if (clearance is not null)
            await CaseClearance.ApplyAsync(db, caseRecord, clearance, modificationContext, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }
}
