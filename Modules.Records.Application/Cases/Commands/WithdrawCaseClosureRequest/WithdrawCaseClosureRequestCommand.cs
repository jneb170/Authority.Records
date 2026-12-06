using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Cases.Commands.WithdrawCaseClosureRequest;

/// <summary>
/// Takes back a waiting suspension or closure request: for whoever asked, or the case's
/// investigator. A supervisor who disagrees returns it instead.
/// </summary>
[RequiresPermission(Permissions.CaseWork)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Case, SubjectKey = nameof(CaseId))]
public sealed record WithdrawCaseClosureRequestCommand(Guid CaseId) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Case(CaseId)];
}

public sealed class WithdrawCaseClosureRequestValidator : AbstractValidator<WithdrawCaseClosureRequestCommand>
{
    public WithdrawCaseClosureRequestValidator() => RuleFor(x => x.CaseId).NotEmpty();
}

public sealed class WithdrawCaseClosureRequestHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    : IRequestHandler<WithdrawCaseClosureRequestCommand>
{
    public async Task Handle(WithdrawCaseClosureRequestCommand request, CancellationToken cancellationToken)
    {
        var caseRecord = await CaseCommandSupport.LoadAsync(db, request.CaseId, cancellationToken);
        var userId = tenantProvider.GetUserId();
        if (caseRecord.PendingClosureRequest is { } pending &&
            pending.RequestedByUserId != userId && caseRecord.PrimaryInvestigatorUserId != userId)
            throw new UnauthorizedAccessException("Only whoever asked, or the case's investigator, can withdraw the request.");

        caseRecord.WithdrawClosureRequest(userId, DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
    }
}
