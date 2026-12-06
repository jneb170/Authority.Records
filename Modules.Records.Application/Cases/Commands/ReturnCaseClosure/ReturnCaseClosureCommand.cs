using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.ReturnCaseClosure;

/// <summary>
/// Sends the waiting suspension or closure request back to the investigator with what still has to
/// be done. The case stays open and in their list. Supervisors and admins only.
/// </summary>
/// <param name="RequestId">The request the supervisor read (<c>CaseApprovalDto.Pending.Id</c>): refused as a change made
/// since (409 <c>concurrency</c>) when another request is waiting now. The API requires it.</param>
[RequiresPermission(Permissions.CaseSupervise)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Case, SubjectKey = nameof(CaseId))]
public sealed record ReturnCaseClosureCommand(Guid CaseId, string Note, Guid? RequestId = null) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Case(CaseId)];
}

public sealed class ReturnCaseClosureValidator : AbstractValidator<ReturnCaseClosureCommand>
{
    public ReturnCaseClosureValidator()
    {
        RuleFor(x => x.CaseId).NotEmpty();
        RuleFor(x => x.Note).NotEmpty().WithMessage("Say what still has to be done.")
            .MaximumLength(Case.MaxReasonLength);
        RuleFor(x => x.RequestId).NotEqual(Guid.Empty).WithMessage("Name the request you are returning.");
    }
}

public sealed class ReturnCaseClosureHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    : IRequestHandler<ReturnCaseClosureCommand>
{
    public async Task Handle(ReturnCaseClosureCommand request, CancellationToken cancellationToken)
    {
        var caseRecord = await CaseCommandSupport.LoadAsync(db, request.CaseId, cancellationToken);
        caseRecord.ReturnClosureRequest(request.Note, tenantProvider.GetUserId(), DateTime.UtcNow, request.RequestId);
        await db.SaveChangesAsync(cancellationToken);
    }
}
