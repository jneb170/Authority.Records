using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.Nibrs;

/// <summary>Builds the <see cref="NibrsCheckContext"/> the NIBRS check runs an incident against.</summary>
public static class IncidentNibrsContext
{
    public static async Task<NibrsCheckContext> BuildAsync(IApplicationDbContext db, Incident incident, CancellationToken cancellationToken)
    {
        var settings = await AgencyNibrsSettings.GetAsync(db, incident.AgencyId, cancellationToken);
        var incidentDate = await IncidentNibrsSupport.IncidentLocalDateAsync(db, incident, cancellationToken);

        return new NibrsCheckContext(
            settings.State,
            settings.Ori,
            settings.ReportsCargoTheft,
            incidentDate is { } date ? DateOnly.FromDateTime(date) : null,
            settings.Today(DateTime.UtcNow));
    }
}
