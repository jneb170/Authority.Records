using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.RequestCaseClosure;

/// <summary>
/// The case's investigator asks for it to be closed with a disposition. The closing rules apply
/// now and again on approval. With <see cref="CaseDispositions.ClearedExceptionally"/> the request
/// carries the exceptional clearance, which the approver applies to the incident. Returns the
/// request id.
/// </summary>
[RequiresPermission(Permissions.CaseWork)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Case, SubjectKey = nameof(CaseId))]
public sealed record RequestCaseClosureCommand(Guid CaseId, string Disposition, string Reason, CaseClearanceInput? ExceptionalClearance = null) : IRequest<Guid>, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Case(CaseId)];
}

public sealed class RequestCaseClosureValidator : AbstractValidator<RequestCaseClosureCommand>
{
    public RequestCaseClosureValidator()
    {
        RuleFor(x => x.CaseId).NotEmpty();
        RuleFor(x => x.Disposition).Must(CaseDispositions.IsClosingDisposition)
            .WithMessage("Choose a closing disposition.");
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Describe the outcome before closing the case.")
            .MaximumLength(Case.MaxReasonLength);
        CaseClearanceValidation.Add(this, x => x.Disposition, x => x.ExceptionalClearance);
    }
}

public sealed class RequestCaseClosureHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    : IRequestHandler<RequestCaseClosureCommand, Guid>
{
    public async Task<Guid> Handle(RequestCaseClosureCommand request, CancellationToken cancellationToken)
    {
        var caseRecord = await CaseCommandSupport.LoadAsync(db, request.CaseId, cancellationToken);
        var userId = tenantProvider.GetUserId();
        CaseCommandSupport.EnsureIsInvestigator(caseRecord, userId, "close");

        CaseCommandSupport.EnsureMayChooseClearedByArrest(db, request.Disposition);
        var hasArrest = await CaseCommandSupport.HasLinkedArrestAsync(db, caseRecord, cancellationToken);
        var openTasks = await CaseCommandSupport.CountOpenTasksAsync(db, caseRecord.Id, cancellationToken);
        var openFilings = await Filing.CaseFilingSupport.CountOpenFilingsAsync(db, caseRecord.Id, cancellationToken);
        var clearance = CaseClearance.From(request.ExceptionalClearance);
        if (clearance is not null)
            await CaseClearance.EnsureRequestMayBeApprovedAsync(db, caseRecord, clearance, cancellationToken);

        var created = caseRecord.RequestClosure(request.Disposition, request.Reason, hasArrest, userId, DateTime.UtcNow, openTasks, openFilings,
            clearance);
        await db.SaveChangesAsync(cancellationToken);
        return created.Id;
    }
}
