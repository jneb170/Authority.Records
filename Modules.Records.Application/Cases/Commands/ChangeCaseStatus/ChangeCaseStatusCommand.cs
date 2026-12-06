using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.ChangeCaseStatus;

/// <summary>
/// Moves an assigned case between Active and the Pending statuses. The primary investigator can
/// do this on their own case; supervisors and admins on any case.
/// </summary>
[RequiresPermission(Permissions.CaseWork)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Case, SubjectKey = nameof(CaseId))]
public sealed record ChangeCaseStatusCommand(Guid CaseId, CaseStatus Status, string? Reason) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Case(CaseId)];
}

public sealed class ChangeCaseStatusValidator : AbstractValidator<ChangeCaseStatusCommand>
{
    public ChangeCaseStatusValidator()
    {
        RuleFor(x => x.CaseId).NotEmpty();
        RuleFor(x => x.Status).Must(CaseStatuses.IsWorking)
            .WithMessage("Choose Active or one of the Pending statuses.");
        RuleFor(x => x.Reason).MaximumLength(Case.MaxReasonLength);
    }
}

public sealed class ChangeCaseStatusHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser) : IRequestHandler<ChangeCaseStatusCommand>
{
    public async Task Handle(ChangeCaseStatusCommand request, CancellationToken cancellationToken)
    {
        var caseRecord = await CaseCommandSupport.LoadAsync(db, request.CaseId, cancellationToken);
        var userId = tenantProvider.GetUserId();

        // A supervisor's override reaches only as far as their case.supervise does (roadmap 1.3, PR 5).
        var isManager = await CaseCommandSupport.SupervisesAsync(db, currentUser, caseRecord, cancellationToken);
        if (!isManager && caseRecord.PrimaryInvestigatorUserId != userId)
            throw new UnauthorizedAccessException("Only the case's investigator or a supervisor can change its status.");

        caseRecord.ChangeStatus(request.Status, request.Reason, userId, DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
    }
}
