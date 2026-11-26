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

        // DE 3: when the occurrence date is unknown, the date the report was taken is reported with
        // Report Date Indicator R. The incident has no separate "reported on" date, so the date the
        // record was created stands for it (specification, section 1).
        var occurred = await IncidentNibrsSupport.IncidentLocalDateAsync(db, incident, cancellationToken)
                       ?? IncidentNibrsSupport.ToAgencyDate(incident.CreatedAt, settings.TimeZone);

        return new NibrsCheckContext(
            settings.State,
            settings.Ori,
            settings.ReportsCargoTheft,
            DateOnly.FromDateTime(occurred),
            settings.Today(DateTime.UtcNow));
    }
}
