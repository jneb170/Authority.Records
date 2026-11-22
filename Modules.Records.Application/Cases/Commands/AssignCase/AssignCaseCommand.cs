using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.AssignCase;

/// <summary>Assigns or reassigns the primary investigator (and optionally the unit). Supervisors and admins only.</summary>
[RequiresRole(RoleNames.Supervisor, RoleNames.Admin)]
public sealed record AssignCaseCommand(Guid CaseId, Guid InvestigatorUserId, Guid? UnitId, string? Reason) : IRequest;

public sealed class AssignCaseValidator : AbstractValidator<AssignCaseCommand>
{
    public AssignCaseValidator()
    {
        RuleFor(x => x.CaseId).NotEmpty();
        RuleFor(x => x.InvestigatorUserId).NotEmpty().WithMessage("Choose the investigator to assign.");
        RuleFor(x => x.Reason).MaximumLength(Case.MaxReasonLength);
    }
}

public sealed class AssignCaseHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICaseAssigneeDirectory directory) : IRequestHandler<AssignCaseCommand>
{
    public async Task Handle(AssignCaseCommand request, CancellationToken cancellationToken)
    {
        var caseRecord = await CaseCommandSupport.LoadAsync(db, request.CaseId, cancellationToken);

        await CaseCommandSupport.EnsureAssigneeAsync(directory, request.InvestigatorUserId, caseRecord.AgencyId, cancellationToken);
        await CaseCommandSupport.EnsureUnitAsync(db, request.UnitId, caseRecord.AgencyId, cancellationToken);

        caseRecord.Assign(request.InvestigatorUserId, request.UnitId, request.Reason, tenantProvider.GetUserId(), DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
    }
}
