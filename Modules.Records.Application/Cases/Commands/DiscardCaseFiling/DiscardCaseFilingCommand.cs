using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Cases.Commands.DiscardCaseFiling;

/// <summary>Discards a draft filing that will not be sent. It stays on the case, marked discarded.</summary>
[RequiresPermission(Permissions.CaseWork)]
[Audited(AuditKind.Change)]
public sealed record DiscardCaseFilingCommand(Guid FilingId) : IRequest;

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
        CaseFilingSupport.EnsureCanFile(caseRecord, userId, currentUser, "discard a filing on");
        await CaseFilingSupport.EnsureArrestReadableAsync(db, filing, cancellationToken);

        filing.Discard(userId, DateTime.UtcNow);
        await CaseFilingSupport.SaveAsync(db, cancellationToken);
    }
}
