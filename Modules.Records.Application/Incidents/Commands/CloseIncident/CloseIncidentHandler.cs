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
    private readonly ICurrentUserContext _currentUser;
    private readonly ILifecyclePolicy<Incident> _lifecyclePolicy;
    private readonly IncidentCloseDomainService _closeDomainService;

    public CloseIncidentHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext,
        ICurrentUserContext currentUser,
        ILifecyclePolicy<Incident> lifecyclePolicy,
        IncidentCloseDomainService closeDomainService)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        _currentUser = currentUser;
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

        // Every linked arrest and citation but a sealed one still blocks the close; one of a type the closer cannot read (roadmap 1.3),
        // or hidden from them by a restriction, is reported without its type or a count, so the refusal does not say
        // such records exist. A sealed one is told of to nobody (3.3 D25): it neither blocks nor changes how a refusal is worded.
        var access = _dbContext.Access;
        var reader = new IncidentCloseReader(
            access.CanReadArrests && !await HidesALinkedArrestAsync(incident.Id, cancellationToken),
            access.CanReadCitations && !await HidesALinkedCitationAsync(incident.Id, cancellationToken));
        await _closeDomainService.ValidateCanCloseAsync(incident, request.Force, reader, cancellationToken);

        // Closing finalises the report, so it must still meet the agency's required fields
        // (issue #123). Force only overrides the arrest and citation checks above, not this.
        if (incident.Status == Domain.Common.RecordStatus.Open)
        {
            await IncidentReportReadiness.EnsureCompleteAsync(_dbContext, incident, "close", cancellationToken);
            await Narratives.IncidentNarrativeGuard.EnsureNoReportNarrativeBeingEditedAsync(
                _dbContext, _currentUser, incident.Id, cancellationToken);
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

    /// <summary>
    /// Whether a live arrest linked to the incident is hidden from the closer by a restriction (roadmap 1.3). Counted to
    /// decide how the refusal is worded, never to show: with the Visibility filter and without it, by the links, sealed ones in neither.
    /// </summary>
    private async Task<bool> HidesALinkedArrestAsync(Guid incidentId, CancellationToken cancellationToken)
    {
        var sealedRecords = SealedRecords.Ids(_dbContext);
        var linked = _dbContext.IncidentArrestLinks.Where(l => l.IncidentId == incidentId && !sealedRecords.Contains(l.ArrestId)).Select(l => l.ArrestId);
        var all = await _dbContext.Arrests.IgnoreQueryFilters([QueryFilterNames.Visibility]).CountAsync(a => linked.Contains(a.Id), cancellationToken);
        return all > 0 && all != await _dbContext.Arrests.CountAsync(a => linked.Contains(a.Id), cancellationToken);
    }

    /// <summary>As <see cref="HidesALinkedArrestAsync"/>, for citations.</summary>
    private async Task<bool> HidesALinkedCitationAsync(Guid incidentId, CancellationToken cancellationToken)
    {
        var sealedRecords = SealedRecords.Ids(_dbContext);
        var linked = _dbContext.IncidentCitationLinks.Where(l => l.IncidentId == incidentId && !sealedRecords.Contains(l.CitationId)).Select(l => l.CitationId);
        var all = await _dbContext.Citations.IgnoreQueryFilters([QueryFilterNames.Visibility]).CountAsync(c => linked.Contains(c.Id), cancellationToken);
        return all > 0 && all != await _dbContext.Citations.CountAsync(c => linked.Contains(c.Id), cancellationToken);
    }
}
