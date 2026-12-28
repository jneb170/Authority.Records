using Modules.Records.Application.Common.Actions;
using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases;
using Modules.Records.Application.Incidents.Commands.OpenIncident;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.Review.Commands;

/// <summary>
/// Approves the pending submission <paramref name="ReviewId"/> of an incident report (roadmap 1.1). A draft is
/// opened by it, with its case, in the same save. Refused for the report's authors unless the agency allows
/// self-approval, for a submission other than the pending one, and (where the agency says so) with NIBRS errors.
/// </summary>
[RequiresPermission(Permissions.IncidentApprove)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record ApproveIncidentReportCommand(Guid IncidentId, Guid ReviewId, string? Note = null) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

public sealed class ApproveIncidentReportValidator : AbstractValidator<ApproveIncidentReportCommand>
{
    public ApproveIncidentReportValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.ReviewId).NotEmpty();
        RuleFor(x => x.Note)
            .Must(n => n is null || n.Trim().Length <= ReportReviewRules.MaxCommentsLength)
            .WithMessage($"A note can't be longer than {ReportReviewRules.MaxCommentsLength} characters.");
    }
}

public sealed class ApproveIncidentReportHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext,
    ICurrentUserContext currentUser,
    ILifecyclePolicy<Incident> lifecyclePolicy,
    ICaseAssigneeDirectory caseAssignees,
    IReportReviewerScope reviewerScope)
    : IRequestHandler<ApproveIncidentReportCommand>, ITransitionCheck<ApproveIncidentReportCommand>
{
    public Task Handle(ApproveIncidentReportCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: true, cancellationToken);

    /// <summary>Every check the command makes, and the approval on the loaded report, without saving (1.25 PR 10).</summary>
    Task ITransitionCheck<ApproveIncidentReportCommand>.CheckAsync(ApproveIncidentReportCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: false, cancellationToken);

    private async Task RunAsync(ApproveIncidentReportCommand request, bool save, CancellationToken cancellationToken)
    {
        var incident = await IncidentReviewSupport.LoadAsync(db, tenantProvider, request.IncidentId, cancellationToken);
        var policy = await IncidentReviewSupport.GetPolicyAsync(db, incident.AgencyId, ReportApprovalTypes.Incident, cancellationToken);
        var contributors = await IncidentReviewSupport.GetContributorsAsync(db, incident, cancellationToken);

        if (!await reviewerScope.MayReviewAsync(modificationContext.UserId, incident.AgencyId, incident.AuthorsOf(contributors), incident.CreatedAt, cancellationToken))
            throw new DomainException("incident.review.out-of-scope", "You can't review reports for this author.");

        // What the reviewer approves must still be complete: the required fields, and no report narrative open
        // for editing (none can be while the report waits, but a stale lock from before the submit could remain).
        var wasDraft = incident.Status == RecordStatus.Draft;
        if (wasDraft)
            await IncidentReportReadiness.EnsureCompleteAsync(db, incident, "approve", cancellationToken);
        await Narratives.IncidentNarrativeGuard.EnsureNoReportNarrativeBeingEditedAsync(db, currentUser, incident.Id, cancellationToken);

        var (errors, _) = await IncidentReviewSupport.CountNibrsFindingsAsync(db, incident, cancellationToken);
        incident.ApproveReport(request.ReviewId, modificationContext, policy, lifecyclePolicy, contributors, errors, request.Note);
        if (!save)
            return;

        if (wasDraft)
            await IncidentOpening.StartCaseIntakeAsync(db, caseAssignees, incident, modificationContext.UserId, cancellationToken);

        await db.SaveChangesAsync(cancellationToken);
    }
}
