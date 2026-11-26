using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Incidents.Review.Commands;

/// <summary>
/// Takes back a pending submission so the report can be changed (roadmap 1.1). Only the report's creator or
/// the person who submitted it; the aggregate enforces that.
/// </summary>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record WithdrawIncidentReviewCommand(Guid IncidentId, Guid ReviewId) : IRequest;

public sealed class WithdrawIncidentReviewValidator : AbstractValidator<WithdrawIncidentReviewCommand>
{
    public WithdrawIncidentReviewValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.ReviewId).NotEmpty();
    }
}

public sealed class WithdrawIncidentReviewHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext)
    : IRequestHandler<WithdrawIncidentReviewCommand>
{
    public async Task Handle(WithdrawIncidentReviewCommand request, CancellationToken cancellationToken)
    {
        var incident = await IncidentReviewSupport.LoadAsync(db, tenantProvider, request.IncidentId, cancellationToken);
        incident.WithdrawReview(request.ReviewId, modificationContext);
        await db.SaveChangesAsync(cancellationToken);
    }
}
