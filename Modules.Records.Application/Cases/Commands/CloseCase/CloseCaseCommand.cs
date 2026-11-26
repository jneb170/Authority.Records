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
/// Otherwise the investigator uses <c>RequestCaseClosureCommand</c>. Records the disposition only:
/// it does not set a NIBRS clearance.
/// </summary>
[RequiresPermission(Permissions.CaseWork)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Case, SubjectKey = nameof(CaseId))]
public sealed record CloseCaseCommand(Guid CaseId, string Disposition, string Reason) : IRequest;

public sealed class CloseCaseValidator : AbstractValidator<CloseCaseCommand>
{
    public CloseCaseValidator()
    {
        RuleFor(x => x.CaseId).NotEmpty();
        RuleFor(x => x.Disposition).Must(CaseDispositions.IsClosingDisposition)
            .WithMessage("Choose a closing disposition.");
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Describe the outcome before closing the case.")
            .MaximumLength(Case.MaxReasonLength);
    }
}

public sealed class CloseCaseHandler(IApplicationDbContext db, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    : IRequestHandler<CloseCaseCommand>
{
    public async Task Handle(CloseCaseCommand request, CancellationToken cancellationToken)
    {
        var caseRecord = await CaseCommandSupport.LoadAsync(db, request.CaseId, cancellationToken);
        var userId = tenantProvider.GetUserId();
        var selfApproval = await CaseCommandSupport.AllowsSelfApprovalAsync(db, caseRecord.AgencyId, cancellationToken);
        CaseCommandSupport.EnsureCanEndInOneStep(caseRecord, userId, currentUser, selfApproval, "close");

        var hasArrest = await CaseCommandSupport.HasLinkedArrestAsync(db, caseRecord, cancellationToken);
        var openTasks = await CaseCommandSupport.CountOpenTasksAsync(db, caseRecord.Id, cancellationToken);
        var openFilings = await Filing.CaseFilingSupport.CountOpenFilingsAsync(db, caseRecord.Id, cancellationToken);

        caseRecord.Close(request.Disposition, request.Reason, hasArrest, userId, DateTime.UtcNow, openTasks, selfApproval, openFilings);
        await db.SaveChangesAsync(cancellationToken);
    }
}
