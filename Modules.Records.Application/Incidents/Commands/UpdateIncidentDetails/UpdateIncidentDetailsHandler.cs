using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.ValueObjects;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.UpdateIncidentDetails;

public sealed class UpdateIncidentDetailsHandler : IRequestHandler<UpdateIncidentDetailsCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly IAgencyTimeZoneProvider? _agencyTimeZones;
    private readonly ICurrentUserContext _currentUser;

    public UpdateIncidentDetailsHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext,
        ICurrentUserContext currentUser,
        IAgencyTimeZoneProvider? agencyTimeZones = null)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        _currentUser = currentUser;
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

        // Victim pseudonyms (roadmap 1.27): a description shown with a victim's details replaced is kept as recorded when it
        // comes back as shown, and refused if changed; only a user who may see the victim's name changes it.
        var details = request.Details with
        {
            Description = await ScreenPseudonyms.TextToSaveAsync(
                _dbContext, _currentUser, [incident.Id], incident.Description, request.Details.Description,
                $"{nameof(request.Details)}.{nameof(IncidentDetails.Description)}", cancellationToken) ?? string.Empty,
        };

        var storedLocationId = incident.LocationId;
        incident.SetLocation(request.LocationId, _modificationContext);
        incident.UpdateDetails(
            details,
            request.OccurredOn,
            _modificationContext,
            EntryTimeZone.Resolve(request.OccurredOnTimeZoneId, () => _agencyTimeZones?.GetTimeZone(incident.AgencyId)));
        await IncidentLocationRules.EnsureChoosableAsync(_dbContext, incident, storedLocationId, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
