using Modules.Records.Application.Common.Actions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.RestoreIncident;

public sealed class RestoreIncidentHandler : IRequestHandler<RestoreIncidentCommand>, ITransitionCheck<RestoreIncidentCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public RestoreIncidentHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public Task Handle(RestoreIncidentCommand request, CancellationToken cancellationToken) => RunAsync(request, save: true, cancellationToken);

    /// <summary>Every check the command makes, and the transition on the loaded record, without saving (1.25 PR 10).</summary>
    Task ITransitionCheck<RestoreIncidentCommand>.CheckAsync(RestoreIncidentCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: false, cancellationToken);

    private async Task RunAsync(RestoreIncidentCommand request, bool save, CancellationToken cancellationToken)
    {
        var incident = await _dbContext.Incidents
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .FirstOrDefaultAsync(i =>
                i.Id == request.IncidentId &&
                i.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Incident not found.");

        incident.Restore(_tenantProvider.GetUserId());

        if (!save)
            return;

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
