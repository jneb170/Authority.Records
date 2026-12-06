using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.UnassignCase;

/// <summary>Returns a case to the unassigned queue. Supervisors and admins only.</summary>
[RequiresPermission(Permissions.CaseSupervise)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Case, SubjectKey = nameof(CaseId))]
public sealed record UnassignCaseCommand(Guid CaseId, string Reason) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Case(CaseId)];
}

public sealed class UnassignCaseValidator : AbstractValidator<UnassignCaseCommand>
{
    public UnassignCaseValidator()
    {
        RuleFor(x => x.CaseId).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Say why the case is being returned to the queue.")
            .MaximumLength(Case.MaxReasonLength);
    }
}

public sealed class UnassignCaseHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    : IRequestHandler<UnassignCaseCommand>
{
    public async Task Handle(UnassignCaseCommand request, CancellationToken cancellationToken)
    {
        var caseRecord = await CaseCommandSupport.LoadAsync(db, request.CaseId, cancellationToken);
        caseRecord.Unassign(request.Reason, tenantProvider.GetUserId(), DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
    }
}
