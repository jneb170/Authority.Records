using Modules.Records.Application.Common.Actions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Cases;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.Commands.OpenIncident;

public sealed class OpenIncidentHandler : IRequestHandler<OpenIncidentCommand>, ITransitionCheck<OpenIncidentCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly ILifecyclePolicy<Incident> _lifecyclePolicy;
    private readonly ICaseAssigneeDirectory _caseAssignees;

    public OpenIncidentHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext,
        ILifecyclePolicy<Incident> lifecyclePolicy,
        ICaseAssigneeDirectory caseAssignees)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        _lifecyclePolicy = lifecyclePolicy;
        _caseAssignees = caseAssignees;
    }

    public Task Handle(OpenIncidentCommand request, CancellationToken cancellationToken) => RunAsync(request, save: true, cancellationToken);

    /// <summary>Every check the command makes, and the transition on the loaded record, without saving (1.25 PR 10).</summary>
    Task ITransitionCheck<OpenIncidentCommand>.CheckAsync(OpenIncidentCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: false, cancellationToken);

    private async Task RunAsync(OpenIncidentCommand request, bool save, CancellationToken cancellationToken)
    {
        var incident = await _dbContext.Incidents
            .FirstOrDefaultAsync(i =>
                i.Id == request.IncidentId &&
                i.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Incident not found.");

        var wasDraft = incident.Status == RecordStatus.Draft;

        // Where the agency routes incident reports for approval, a draft leaves Draft only when a reviewer
        // approves it (roadmap 1.1). The rule is here, in the handler every caller goes through.
        if (wasDraft)
        {
            var review = await Review.IncidentReviewSupport.GetPolicyAsync(
                _dbContext, incident.AgencyId, ReportApprovalTypes.Incident, cancellationToken);
            if (incident.OpenNeedsApproval(review.ApprovalRequired))
            {
                throw new Domain.Common.Exceptions.DomainException(
                    "incident.review.required",
                    "This agency reviews incident reports before they are opened. Submit the report for review.");
            }
        }

        // The agency's required fields (issue #123). Checked here rather than in the lifecycle
        // policy because it reads the agency's setting and the incident's narratives and charges.
        if (wasDraft)
            await IncidentReportReadiness.EnsureCompleteAsync(_dbContext, incident, "open", cancellationToken);

        var lockTimeout = await LockTimeoutResolver.ResolveAsync(_dbContext, incident.AgencyId, cancellationToken);
        incident.Open(_modificationContext, _lifecyclePolicy, lockTimeout);
        if (!save)
            return;

        // Case intake: opening the report starts the follow-up record in the same save, so an
        // opened incident is never left without its case because a later step failed.
        if (wasDraft)
            await IncidentOpening.StartCaseIntakeAsync(_dbContext, _caseAssignees, incident, _modificationContext.UserId, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
