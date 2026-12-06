using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.ApproveCaseClosure;

/// <summary>
/// Approves the suspension or closure request waiting on a case, which then suspends or closes
/// with what the investigator asked for. A supervisor who is neither the case's investigator nor
/// whoever asked, unless the agency allows self-approval. A closure as cleared by exceptional means
/// also clears the incident with the reason and date asked for, which needs
/// <see cref="Permissions.IncidentClear"/> as well.
/// </summary>
/// <param name="Note">An optional comment for the investigator.</param>
/// <param name="RequestId">The request the supervisor read (<c>CaseApprovalDto.Pending.Id</c>): refused as a change made
/// since (409 <c>concurrency</c>) when another request is waiting now. The API requires it.</param>
[RequiresPermission(Permissions.CaseSupervise)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Case, SubjectKey = nameof(CaseId))]
public sealed record ApproveCaseClosureCommand(Guid CaseId, string? Note = null, Guid? RequestId = null) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Case(CaseId)];
}

public sealed class ApproveCaseClosureValidator : AbstractValidator<ApproveCaseClosureCommand>
{
    public ApproveCaseClosureValidator()
    {
        RuleFor(x => x.CaseId).NotEmpty();
        RuleFor(x => x.Note).MaximumLength(Case.MaxReasonLength);
        RuleFor(x => x.RequestId).NotEqual(Guid.Empty).WithMessage("Name the request you are approving.");
    }
}

public sealed class ApproveCaseClosureHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser,
    IModificationContext modificationContext)
    : IRequestHandler<ApproveCaseClosureCommand>
{
    public async Task Handle(ApproveCaseClosureCommand request, CancellationToken cancellationToken)
    {
        var caseRecord = await CaseCommandSupport.LoadAsync(db, request.CaseId, cancellationToken);
        // The request named is the one waiting, before anything else is asked of the approver.
        caseRecord.EnsurePendingRequestIs(request.RequestId);
        var pending = caseRecord.PendingClosureRequest;
        var clearance = pending?.Kind == Domain.Common.CaseClosureRequests.Close ? pending.ExceptionalClearance : null;
        if (clearance is not null)
            await CaseClearance.EnsureMayClearAsync(db, currentUser, caseRecord.IncidentId, cancellationToken);

        var selfApproval = await CaseCommandSupport.AllowsSelfApprovalAsync(db, caseRecord.AgencyId, cancellationToken);
        if (pending?.Kind == Domain.Common.CaseClosureRequests.Close)
            CaseCommandSupport.EnsureMayChooseClearedByArrest(db, pending.Disposition, approving: true);
        var hasArrest = await CaseCommandSupport.HasLinkedArrestAsync(db, caseRecord, cancellationToken);
        var openTasks = await CaseCommandSupport.CountOpenTasksAsync(db, caseRecord.Id, cancellationToken);
        var openFilings = await Filing.CaseFilingSupport.CountOpenFilingsAsync(db, caseRecord.Id, cancellationToken);

        caseRecord.ApproveClosureRequest(request.Note, tenantProvider.GetUserId(), selfApproval, hasArrest, openTasks, DateTime.UtcNow, openFilings, request.RequestId);
        if (clearance is not null)
            await CaseClearance.ApplyAsync(db, caseRecord, clearance, modificationContext, cancellationToken, pending!.RequestedByUserId);
        await db.SaveChangesAsync(cancellationToken);
    }
}
