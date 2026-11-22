using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.SuspendCase;

/// <summary>
/// Suspends a case with no workable leads. A supervisor action: until the request-and-approve
/// workflow exists, the supervisor taking the action is the approval.
/// </summary>
[RequiresRole(RoleNames.Supervisor, RoleNames.Admin)]
public sealed record SuspendCaseCommand(Guid CaseId, string SuspensionReason, string Reason) : IRequest;

public sealed class SuspendCaseValidator : AbstractValidator<SuspendCaseCommand>
{
    public SuspendCaseValidator()
    {
        RuleFor(x => x.CaseId).NotEmpty();
        RuleFor(x => x.SuspensionReason).Must(CaseDispositions.IsSuspensionReason)
            .WithMessage("Choose a suspension reason.");
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Describe what was done before suspending the case.")
            .MaximumLength(Case.MaxReasonLength);
    }
}

public sealed class SuspendCaseHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    : IRequestHandler<SuspendCaseCommand>
{
    public async Task Handle(SuspendCaseCommand request, CancellationToken cancellationToken)
    {
        var caseRecord = await CaseCommandSupport.LoadAsync(db, request.CaseId, cancellationToken);
        var openTasks = await CaseCommandSupport.CountOpenTasksAsync(db, caseRecord.Id, cancellationToken);
        caseRecord.Suspend(request.SuspensionReason, request.Reason, tenantProvider.GetUserId(), DateTime.UtcNow, openTasks);
        await db.SaveChangesAsync(cancellationToken);
    }
}
