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
[Audited(AuditKind.Change, Subject = AuditSubjects.CaseFiling, SubjectKey = nameof(FilingId))]
public sealed record SetFilingCaseNumberCommand(Guid FilingId, string? ProsecutorCaseNumber) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.CaseFiling(FilingId)];
}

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
        await CaseFilingSupport.EnsureCanFileAsync(db, caseRecord, userId, currentUser, "change a filing on", cancellationToken);

        var number = await CaseFilingSupport.CaseNumberToSaveAsync(
            db, currentUser, caseRecord, filing, request.ProsecutorCaseNumber, nameof(request.ProsecutorCaseNumber), cancellationToken);
        filing.SetProsecutorCaseNumber(number, userId, DateTime.UtcNow);
        await CaseFilingSupport.SaveAsync(db, cancellationToken);
    }
}
