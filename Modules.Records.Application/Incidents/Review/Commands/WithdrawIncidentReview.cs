using Modules.Records.Application.Common.Actions;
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
public sealed record WithdrawIncidentReviewCommand(Guid IncidentId, Guid ReviewId) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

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
    : IRequestHandler<WithdrawIncidentReviewCommand>, ITransitionCheck<WithdrawIncidentReviewCommand>
{
    public Task Handle(WithdrawIncidentReviewCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: true, cancellationToken);

    /// <summary>Every check the command makes, and the withdrawal on the loaded report, without saving (1.25 PR 10).</summary>
    Task ITransitionCheck<WithdrawIncidentReviewCommand>.CheckAsync(WithdrawIncidentReviewCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: false, cancellationToken);

    private async Task RunAsync(WithdrawIncidentReviewCommand request, bool save, CancellationToken cancellationToken)
    {
        var incident = await IncidentReviewSupport.LoadAsync(db, tenantProvider, request.IncidentId, cancellationToken);
        incident.WithdrawReview(request.ReviewId, modificationContext);
        if (!save)
            return;

        await db.SaveChangesAsync(cancellationToken);
    }
}
