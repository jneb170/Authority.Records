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
[RequiresPermission(Permissions.CaseSupervise)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Case, SubjectKey = nameof(CaseId))]
public sealed record ReturnCaseClosureCommand(Guid CaseId, string Note) : IRequest;

public sealed class ReturnCaseClosureValidator : AbstractValidator<ReturnCaseClosureCommand>
{
    public ReturnCaseClosureValidator()
    {
        RuleFor(x => x.CaseId).NotEmpty();
        RuleFor(x => x.Note).NotEmpty().WithMessage("Say what still has to be done.")
            .MaximumLength(Case.MaxReasonLength);
    }
}

public sealed class ReturnCaseClosureHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    : IRequestHandler<ReturnCaseClosureCommand>
{
    public async Task Handle(ReturnCaseClosureCommand request, CancellationToken cancellationToken)
    {
        var caseRecord = await CaseCommandSupport.LoadAsync(db, request.CaseId, cancellationToken);
        caseRecord.ReturnClosureRequest(request.Note, tenantProvider.GetUserId(), DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
    }
}
