using Modules.Records.Application.Common.Actions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.ReopenIncident;

public sealed class ReopenIncidentHandler : IRequestHandler<ReopenIncidentCommand>, ITransitionCheck<ReopenIncidentCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;

    public ReopenIncidentHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
    }

    public Task Handle(ReopenIncidentCommand request, CancellationToken cancellationToken) => RunAsync(request, save: true, cancellationToken);

    /// <summary>Every check the command makes, and the transition on the loaded record, without saving (1.25 PR 10).</summary>
    Task ITransitionCheck<ReopenIncidentCommand>.CheckAsync(ReopenIncidentCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: false, cancellationToken);

    private async Task RunAsync(ReopenIncidentCommand request, bool save, CancellationToken cancellationToken)
    {
        var incident = await _dbContext.Incidents
            .FirstOrDefaultAsync(i =>
                i.Id == request.IncidentId &&
                i.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Incident not found.");

        var lockTimeout = await LockTimeoutResolver.ResolveAsync(
            _dbContext, _tenantProvider.GetAgencyId(), cancellationToken);
        // Where incident reports need approval, the reopened report is approved again before it closes (1.1).
        var review = await Incidents.Review.IncidentReviewSupport.GetPolicyAsync(
            _dbContext, incident.AgencyId, Domain.Common.ReportApprovalTypes.Incident, cancellationToken);
        incident.Reopen(request.Reason, _modificationContext, lockTimeout, review.ApprovalRequired);

        if (!save)
            return;

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
