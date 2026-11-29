using Modules.Records.Application.Common.Actions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.DomainInvariants.IncidentClose;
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

        // Every linked arrest and citation still blocks the close; one of a type the closer cannot read (roadmap 1.3)
        // is reported without its type or a count, so the refusal does not say such records exist.
        var access = _dbContext.Access;
        await _closeDomainService.ValidateCanCloseAsync(
            incident, request.Force, new IncidentCloseReader(access.CanReadArrests, access.CanReadCitations), cancellationToken);

        // Closing finalises the report, so it must still meet the agency's required fields
        // (issue #123). Force only overrides the arrest and citation checks above, not this.
        if (incident.Status == Domain.Common.RecordStatus.Open)
        {
            await IncidentReportReadiness.EnsureCompleteAsync(_dbContext, incident, "close", cancellationToken);
            await Narratives.IncidentNarrativeGuard.EnsureNoReportNarrativeBeingEditedAsync(
                _dbContext, incident.Id, cancellationToken);
            // A supplement waiting for review holds the close until it is decided or withdrawn (1.1 PR 6); force never skips it.
            await Review.Supplements.SupplementReviewSupport.EnsureNonePendingAsync(_dbContext, incident.Id, "closed", cancellationToken);
        }

        // A report that still awaits approval doesn't close while the agency requires it (roadmap 1.1). Read now,
        // so turning approval off lets a reopened report close; force never skips it.
        var review = await Review.IncidentReviewSupport.GetPolicyAsync(
            _dbContext, incident.AgencyId, Domain.Common.ReportApprovalTypes.Incident, cancellationToken);

        var lockTimeout = await LockTimeoutResolver.ResolveAsync(_dbContext, incident.AgencyId, cancellationToken);
        incident.Close(_modificationContext, _lifecyclePolicy, request.Force, lockTimeout, approvalRequiredNow: review.ApprovalRequired);

        if (!save)
            return;

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
