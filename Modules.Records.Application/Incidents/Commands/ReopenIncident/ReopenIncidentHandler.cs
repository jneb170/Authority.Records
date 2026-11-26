using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.ReopenIncident;

public sealed class ReopenIncidentHandler : IRequestHandler<ReopenIncidentCommand>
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

    public async Task Handle(ReopenIncidentCommand request, CancellationToken cancellationToken)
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

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
