using Modules.Records.Application.Common.Actions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.VoidIncident;

public sealed class VoidIncidentHandler : IRequestHandler<VoidIncidentCommand>, ITransitionCheck<VoidIncidentCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;

    public VoidIncidentHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
    }

    public Task Handle(VoidIncidentCommand request, CancellationToken cancellationToken) => RunAsync(request, save: true, cancellationToken);

    /// <summary>Every check the command makes, and the transition on the loaded record, without saving (1.25 PR 10).</summary>
    Task ITransitionCheck<VoidIncidentCommand>.CheckAsync(VoidIncidentCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: false, cancellationToken);

    private async Task RunAsync(VoidIncidentCommand request, bool save, CancellationToken cancellationToken)
    {
        var incident = await _dbContext.Incidents
            .FirstOrDefaultAsync(i =>
                i.Id == request.IncidentId &&
                i.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Incident not found.");

        // Never while another user holds an active lock, as with delete.
        var lockTimeout = await LockTimeoutResolver.ResolveAsync(
            _dbContext, _tenantProvider.GetAgencyId(), cancellationToken);
        incident.Void(request.Reason, _modificationContext, lockTimeout);

        if (!save)
            return;

        // Pending supplements on a voided report can't be reviewed or withdrawn later, so withdraw them with the void (1.1 PR 6).
        var pendingSupplements = await _dbContext.NarrativeLinks
            .Where(l => l.OwnerType == Domain.Common.NarrativeOwnerTypes.Incident && l.OwnerId == incident.Id &&
                        l.IsSupplement && l.ReviewStatus == Domain.Common.ReviewStatuses.Pending)
            .ToListAsync(cancellationToken);
        foreach (var link in pendingSupplements)
            link.WithdrawPendingSupplementOnVoid(_modificationContext.UserId);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
