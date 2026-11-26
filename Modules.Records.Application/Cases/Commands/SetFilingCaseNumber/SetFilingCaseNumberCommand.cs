using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.SetFilingCaseNumber;

/// <summary>Records or corrects the prosecutor's case or cause number on a filing that has gone to them.</summary>
[RequiresPermission(Permissions.CaseWork)]
[Audited(AuditKind.Change)]
public sealed record SetFilingCaseNumberCommand(Guid FilingId, string? ProsecutorCaseNumber) : IRequest;

public sealed class SetFilingCaseNumberValidator : AbstractValidator<SetFilingCaseNumberCommand>
{
    public SetFilingCaseNumberValidator()
    {
        RuleFor(x => x.FilingId).NotEmpty();
        RuleFor(x => x.ProsecutorCaseNumber).MaximumLength(CaseFiling.MaxCaseNumberLength)
            .WithMessage($"The prosecutor's case number must not exceed {CaseFiling.MaxCaseNumberLength} characters.");
    }
}

public sealed class SetFilingCaseNumberHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser) : IRequestHandler<SetFilingCaseNumberCommand>
{
    public async Task Handle(SetFilingCaseNumberCommand request, CancellationToken cancellationToken)
    {
        var (caseRecord, filing) = await CaseFilingSupport.LoadAsync(db, request.FilingId, cancellationToken);
        var userId = tenantProvider.GetUserId();
        CaseFilingSupport.EnsureCanFile(caseRecord, userId, currentUser, "change a filing on");

        filing.SetProsecutorCaseNumber(request.ProsecutorCaseNumber, userId, DateTime.UtcNow);
        await CaseFilingSupport.SaveAsync(db, cancellationToken);
    }
}
