using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.UpdateIncidentDetails;

public sealed class UpdateIncidentDetailsHandler : IRequestHandler<UpdateIncidentDetailsCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly IAgencyTimeZoneProvider? _agencyTimeZones;

    public UpdateIncidentDetailsHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext,
        IAgencyTimeZoneProvider? agencyTimeZones = null)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        // #134: the agency zone, read on every save (no cache), for the UTC and zone columns.
        _agencyTimeZones = agencyTimeZones;
    }

    public async Task Handle(UpdateIncidentDetailsCommand request, CancellationToken cancellationToken)
    {
        var incident = await _dbContext.Incidents
            .FirstOrDefaultAsync(i =>
                i.Id == request.IncidentId &&
                i.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Incident not found.");

        incident.SetLocation(request.LocationId, _modificationContext);
        incident.UpdateDetails(
            request.Details,
            request.OccurredOn,
            _modificationContext,
            EntryTimeZone.Resolve(request.OccurredOnTimeZoneId, () => _agencyTimeZones?.GetTimeZone(incident.AgencyId)));

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
