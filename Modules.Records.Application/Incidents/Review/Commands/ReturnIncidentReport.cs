using Modules.Records.Application.Common.Actions;
using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.Incidents.Review.Commands;

/// <summary>
/// Returns the pending submission <paramref name="ReviewId"/> to the report's authors with comments they must
/// address (roadmap 1.1). The comments stay on the report's review history.
/// </summary>
[RequiresPermission(Permissions.IncidentApprove)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record ReturnIncidentReportCommand(Guid IncidentId, Guid ReviewId, string Comments) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

public sealed class ReturnIncidentReportValidator : AbstractValidator<ReturnIncidentReportCommand>
{
    public ReturnIncidentReportValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.ReviewId).NotEmpty();
        RuleFor(x => x.Comments)
            .Must(c => !string.IsNullOrWhiteSpace(c)).WithMessage("Say what the author must fix before the report can be approved.")
            .Must(c => c is null || c.Trim().Length <= ReportReviewRules.MaxCommentsLength)
                .WithMessage($"Comments can't be longer than {ReportReviewRules.MaxCommentsLength} characters.");
    }
}

public sealed class ReturnIncidentReportHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext,
    IReportReviewerScope reviewerScope)
    : IRequestHandler<ReturnIncidentReportCommand>, ITransitionCheck<ReturnIncidentReportCommand>
{
    public Task Handle(ReturnIncidentReportCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: true, cancellationToken);

    /// <summary>Every check the command makes, and the return on the loaded report, without saving (1.25 PR 10).</summary>
    Task ITransitionCheck<ReturnIncidentReportCommand>.CheckAsync(ReturnIncidentReportCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: false, cancellationToken);

    private async Task RunAsync(ReturnIncidentReportCommand request, bool save, CancellationToken cancellationToken)
    {
        var incident = await IncidentReviewSupport.LoadAsync(db, tenantProvider, request.IncidentId, cancellationToken);
        var contributors = await IncidentReviewSupport.GetContributorsAsync(db, incident, cancellationToken);

        if (!await reviewerScope.MayReviewAsync(modificationContext.UserId, incident.AgencyId, incident.AuthorsOf(contributors), incident.CreatedAt, cancellationToken))
            throw new DomainException("incident.review.out-of-scope", "You can't review reports for this author.");

        incident.ReturnReport(request.ReviewId, modificationContext, contributors, request.Comments);
        if (!save)
            return;

        await db.SaveChangesAsync(cancellationToken);
    }
}
