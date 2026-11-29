using Modules.Records.Application.Common.Actions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.Commands.ArchiveIncident;

public sealed class ArchiveIncidentHandler : IRequestHandler<ArchiveIncidentCommand>, ITransitionCheck<ArchiveIncidentCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly ILifecyclePolicy<Incident> _lifecyclePolicy;

    public ArchiveIncidentHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext,
        ILifecyclePolicy<Incident> lifecyclePolicy)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        _lifecyclePolicy = lifecyclePolicy;
    }

    public Task Handle(ArchiveIncidentCommand request, CancellationToken cancellationToken) => RunAsync(request, save: true, cancellationToken);

    /// <summary>Every check the command makes, and the transition on the loaded record, without saving (1.25 PR 10).</summary>
    Task ITransitionCheck<ArchiveIncidentCommand>.CheckAsync(ArchiveIncidentCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: false, cancellationToken);

    private async Task RunAsync(ArchiveIncidentCommand request, bool save, CancellationToken cancellationToken)
    {
        var incident = await _dbContext.Incidents
            .FirstOrDefaultAsync(i =>
                i.Id == request.IncidentId &&
                i.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Incident not found.");

        // A supplement waiting for review is decided or withdrawn first: an archived report's supplements can't be (1.1 PR 6).
        if (incident.Status == Domain.Common.RecordStatus.Closed)
            await Review.Supplements.SupplementReviewSupport.EnsureNonePendingAsync(_dbContext, incident.Id, "archived", cancellationToken);
        incident.Archive(_modificationContext, _lifecyclePolicy);

        if (!save)
            return;

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
