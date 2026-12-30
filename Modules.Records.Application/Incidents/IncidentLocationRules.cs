using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents;

/// <summary>What a save of an existing incident may name as its location.</summary>
internal static class IncidentLocationRules
{
    /// <summary>
    /// Refuses a location this save chooses that is not in the location index of the incident's jurisdiction, was deleted, or that
    /// the user may not read: all "Linked location not found.", the answer for an unknown id, as on an arrest and a citation. The
    /// one the incident had (<paramref name="storedLocationId"/>) is kept without asking, even if it was deleted since.
    /// </summary>
    /// <param name="chosenByUser">False when the save puts back a location the incident had before, which is no choice of the user's from the index.</param>
    public static async Task EnsureChoosableAsync(
        IApplicationDbContext db, Incident incident, Guid? storedLocationId, CancellationToken cancellationToken, bool chosenByUser = true)
    {
        if (incident.LocationId is not { } locationId || locationId == storedLocationId)
            return;

        if ((chosenByUser && !db.Access.CanReadLocations)
            || !await db.Locations.AsNoTracking().AnyAsync(l => l.Id == locationId && l.JurisdictionId == incident.JurisdictionId, cancellationToken))
            throw new InvalidOperationException(CreateIncidentHandler.LocationNotFound);
    }
}
