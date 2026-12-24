using Modules.Records.Application.Common.Actions;
using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases;
using Modules.Records.Application.Common;
using Modules.Records.Application.Incidents.Commands.OpenIncident;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Application.Common.Scopes;

namespace Modules.Records.Application.Incidents.Review.Commands;

/// <summary>
/// Submits an incident report for supervisor review (roadmap 1.1). The agency's required fields and "no report
/// narrative is being edited" are checked first, as for opening; NIBRS findings are recorded but never stop it.
/// <paramref name="ApproveNow"/> approves in the same action, for an author who holds <c>incident.approve</c>
/// where the agency allows self-approval; it is recorded as a self-approval.
/// </summary>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record SubmitIncidentForReviewCommand(Guid IncidentId, bool ApproveNow = false) : IRequest<Guid>, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

public sealed class SubmitIncidentForReviewValidator : AbstractValidator<SubmitIncidentForReviewCommand>
{
    public SubmitIncidentForReviewValidator() => RuleFor(x => x.IncidentId).NotEmpty();
}

public sealed class SubmitIncidentForReviewHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext,
    ICurrentUserContext currentUser,
    ILifecyclePolicy<Incident> lifecyclePolicy,
    ICaseAssigneeDirectory caseAssignees,
    IReportReviewerScope reviewerScope)
    : IRequestHandler<SubmitIncidentForReviewCommand, Guid>, ITransitionCheck<SubmitIncidentForReviewCommand>
{
    public Task<Guid> Handle(SubmitIncidentForReviewCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: true, cancellationToken);

    /// <summary>Every check the command makes, and the submit on the loaded report, without saving (1.25 PR 10).</summary>
    Task ITransitionCheck<SubmitIncidentForReviewCommand>.CheckAsync(SubmitIncidentForReviewCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: false, cancellationToken);

    private async Task<Guid> RunAsync(SubmitIncidentForReviewCommand request, bool save, CancellationToken cancellationToken)
    {
        var incident = await IncidentReviewSupport.LoadAsync(db, tenantProvider, request.IncidentId, cancellationToken);
        var policy = await IncidentReviewSupport.GetPolicyAsync(db, incident.AgencyId, ReportApprovalTypes.Incident, cancellationToken);

        if (request.ApproveNow && !(policy.AllowsSelfApproval && currentUser.HasPermission(Permissions.IncidentApprove)))
        {
            throw new DomainException(
                "incident.review.self-approval",
                "This agency doesn't let authors approve their own reports. Submit it for someone else to review.");
        }
        // Approving is incident.approve's, at a scope that covers the report (roadmap 1.3, PR 5); the pipeline checked incident.write's.
        if (request.ApproveNow)
            await RecordScopeCheck.EnsureCoversAsync(db, Permissions.IncidentApprove, [RecordTarget.Incident(incident.Id)], cancellationToken);

        // A draft that needs no review is opened instead; a report already in the flow can always finish it.
        if (incident.ReviewStatus == ReviewStatuses.NotSubmitted && !policy.ApprovalRequired)
        {
            throw new DomainException(
                "incident.review.not-required",
                "This agency doesn't review incident reports. Open the report instead.");
        }

        await IncidentReportReadiness.EnsureCompleteAsync(db, incident, "submit", cancellationToken);
        await Narratives.IncidentNarrativeGuard.EnsureNoReportNarrativeBeingEditedAsync(db, currentUser, incident.Id, cancellationToken);

        var lockTimeout = await LockTimeoutResolver.ResolveAsync(db, tenantProvider.GetAgencyId(), cancellationToken);
        var (errors, warnings) = await IncidentReviewSupport.CountNibrsFindingsAsync(db, incident, cancellationToken);
        var review = incident.SubmitForReview(modificationContext, errors, warnings, lockTimeout);

        if (request.ApproveNow)
        {
            var contributors = await IncidentReviewSupport.GetContributorsAsync(db, incident, cancellationToken);
            if (!await reviewerScope.MayReviewAsync(modificationContext.UserId, incident.AgencyId, incident.AuthorsOf(contributors), incident.CreatedAt, cancellationToken))
                throw new DomainException("incident.review.out-of-scope", "You can't approve reports for this author.");

            // Only someone who wrote the report approves it in one action; the aggregate refuses a submitter who didn't.
            var wasDraft = incident.Status == RecordStatus.Draft;
            incident.ApproveReport(review.Id, modificationContext, policy, lifecyclePolicy, contributors, errors, note: null);
            if (!save)
                return review.Id;
            if (wasDraft)
                await IncidentOpening.StartCaseIntakeAsync(db, caseAssignees, incident, modificationContext.UserId, cancellationToken);
        }

        if (!save)
            return review.Id;

        await db.SaveChangesAsync(cancellationToken);
        return review.Id;
    }
}
