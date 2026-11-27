using Modules.Records.Application.Common.Actions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Services;

namespace Modules.Records.Application.Incidents.Commands.CloseIncident;

public sealed class CloseIncidentHandler : IRequestHandler<CloseIncidentCommand>, ITransitionCheck<CloseIncidentCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly ILifecyclePolicy<Incident> _lifecyclePolicy;
    private readonly IncidentCloseDomainService _closeDomainService;

    public CloseIncidentHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext,
        ILifecyclePolicy<Incident> lifecyclePolicy,
        IncidentCloseDomainService closeDomainService)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        _lifecyclePolicy = lifecyclePolicy;
        _closeDomainService = closeDomainService;
    }

    public Task Handle(CloseIncidentCommand request, CancellationToken cancellationToken) => RunAsync(request, save: true, cancellationToken);

    /// <summary>Every check the command makes, and the transition on the loaded record, without saving (1.25 PR 10).</summary>
    Task ITransitionCheck<CloseIncidentCommand>.CheckAsync(CloseIncidentCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: false, cancellationToken);

    private async Task RunAsync(CloseIncidentCommand request, bool save, CancellationToken cancellationToken)
    {
        var incident = await _dbContext.Incidents
            .FirstOrDefaultAsync(i =>
                i.Id == request.IncidentId &&
                i.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Incident not found.");

        await _closeDomainService.ValidateCanCloseAsync(incident, request.Force, cancellationToken);

        // Closing finalises the report, so it must still meet the agency's required fields
        // (issue #123). Force only overrides the arrest and citation checks above, not this.
        if (incident.Status == Domain.Common.RecordStatus.Open)
        {
            await IncidentReportReadiness.EnsureCompleteAsync(_dbContext, incident, "close", cancellationToken);
            await Narratives.IncidentNarrativeGuard.EnsureNoReportNarrativeBeingEditedAsync(
                _dbContext, incident.Id, cancellationToken);
        }

        // A report that still awaits approval doesn't close while the agency requires it (roadmap 1.1). Read now,
        // so turning approval off lets a reopened report close; force never skips it.
        var review = await Review.IncidentReviewSupport.GetPolicyAsync(
            _dbContext, incident.AgencyId, Domain.Common.ReportApprovalTypes.Incident, cancellationToken);
        // A supplement waiting for review holds the close until it is decided or withdrawn (1.1 PR 6); force never skips it.
        if (await _dbContext.NarrativeLinks.AsNoTracking().AnyAsync(l =>
                l.OwnerType == Domain.Common.NarrativeOwnerTypes.Incident && l.OwnerId == incident.Id &&
                l.IsSupplement && l.ReviewStatus == Domain.Common.ReviewStatuses.Pending, cancellationToken))
        {
            throw new Domain.Common.Exceptions.DomainException("incident.supplement.pending",
                "A supplement on this report is waiting for review, so it can't be closed until the supplement is approved, returned or withdrawn.");
        }

        var lockTimeout = await LockTimeoutResolver.ResolveAsync(_dbContext, incident.AgencyId, cancellationToken);
        incident.Close(_modificationContext, _lifecyclePolicy, request.Force, lockTimeout, approvalRequiredNow: review.ApprovalRequired);

        if (!save)
            return;

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
