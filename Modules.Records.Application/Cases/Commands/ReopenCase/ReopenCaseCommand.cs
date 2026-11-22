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
[RequiresRole(RoleNames.Supervisor, RoleNames.Admin)]
public sealed record ReopenCaseCommand(Guid CaseId, string Reason) : IRequest;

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
