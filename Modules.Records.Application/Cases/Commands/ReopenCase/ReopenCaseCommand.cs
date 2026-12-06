using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.ReopenCase;

/// <summary>
/// Reopens a suspended or closed case: back to its last investigator when they can still hold
/// cases, otherwise to the unassigned queue. Supervisors and admins only.
/// </summary>
[RequiresPermission(Permissions.CaseSupervise)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Case, SubjectKey = nameof(CaseId))]
public sealed record ReopenCaseCommand(Guid CaseId, string Reason) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Case(CaseId)];
}

public sealed class ReopenCaseValidator : AbstractValidator<ReopenCaseCommand>
{
    public ReopenCaseValidator()
    {
        RuleFor(x => x.CaseId).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Say why the case is being reopened.")
            .MaximumLength(Case.MaxReasonLength);
    }
}

public sealed class ReopenCaseHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICaseAssigneeDirectory directory) : IRequestHandler<ReopenCaseCommand>
{
    public async Task Handle(ReopenCaseCommand request, CancellationToken cancellationToken)
    {
        var caseRecord = await CaseCommandSupport.LoadAsync(db, request.CaseId, cancellationToken);

        var canHold = caseRecord.PrimaryInvestigatorUserId is { } previous &&
                      await directory.CanHoldCasesAsync(previous, caseRecord.AgencyId, cancellationToken);

        caseRecord.Reopen(request.Reason, canHold, tenantProvider.GetUserId(), DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
    }
}
