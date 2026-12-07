using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Cases.Commands.DiscardCaseFiling;

/// <summary>Discards a draft filing that will not be sent. It stays on the case, marked discarded.</summary>
[RequiresPermission(Permissions.CaseWork)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CaseFiling, SubjectKey = nameof(FilingId))]
public sealed record DiscardCaseFilingCommand(Guid FilingId) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.CaseFiling(FilingId)];
}

public sealed class DiscardCaseFilingValidator : AbstractValidator<DiscardCaseFilingCommand>
{
    public DiscardCaseFilingValidator() => RuleFor(x => x.FilingId).NotEmpty();
}

public sealed class DiscardCaseFilingHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser) : IRequestHandler<DiscardCaseFilingCommand>
{
    public async Task Handle(DiscardCaseFilingCommand request, CancellationToken cancellationToken)
    {
        var (caseRecord, filing) = await CaseFilingSupport.LoadAsync(db, request.FilingId, cancellationToken);
        var userId = tenantProvider.GetUserId();
        await CaseFilingSupport.EnsureCanFileAsync(db, caseRecord, userId, currentUser, "discard a filing on", cancellationToken);
        await CaseFilingSupport.EnsureArrestReadableAsync(db, filing, cancellationToken);

        filing.Discard(userId, DateTime.UtcNow);
        await CaseFilingSupport.SaveAsync(db, cancellationToken);
    }
}
