using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.RequestCaseSuspension;

/// <summary>
/// The case's investigator asks for it to be suspended. It waits in the supervisors' "Awaiting
/// approval" queue; nothing changes on the case until a supervisor approves. Returns the request id.
/// </summary>
[RequiresPermission(Permissions.CaseWork)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Case, SubjectKey = nameof(CaseId))]
public sealed record RequestCaseSuspensionCommand(Guid CaseId, string SuspensionReason, string Reason) : IRequest<Guid>, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Case(CaseId)];
}

public sealed class RequestCaseSuspensionValidator : AbstractValidator<RequestCaseSuspensionCommand>
{
    public RequestCaseSuspensionValidator()
    {
        RuleFor(x => x.CaseId).NotEmpty();
        RuleFor(x => x.SuspensionReason).Must(CaseDispositions.IsSuspensionReason)
            .WithMessage("Choose a suspension reason.");
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Describe what was done before suspending the case.")
            .MaximumLength(Case.MaxReasonLength);
    }
}

public sealed class RequestCaseSuspensionHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    : IRequestHandler<RequestCaseSuspensionCommand, Guid>
{
    public async Task<Guid> Handle(RequestCaseSuspensionCommand request, CancellationToken cancellationToken)
    {
        var caseRecord = await CaseCommandSupport.LoadAsync(db, request.CaseId, cancellationToken);
        var userId = tenantProvider.GetUserId();
        CaseCommandSupport.EnsureIsInvestigator(caseRecord, userId, "suspend");

        var openTasks = await CaseCommandSupport.CountOpenTasksAsync(db, caseRecord.Id, cancellationToken);
        var openFilings = await Filing.CaseFilingSupport.CountOpenFilingsAsync(db, caseRecord.Id, cancellationToken);
        var created = caseRecord.RequestSuspension(request.SuspensionReason, request.Reason, userId, DateTime.UtcNow, openTasks, openFilings);
        await db.SaveChangesAsync(cancellationToken);
        return created.Id;
    }
}
