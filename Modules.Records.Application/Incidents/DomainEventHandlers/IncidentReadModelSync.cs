using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;

namespace Modules.Records.Application.Incidents.DomainEventHandlers;

/// <summary>
/// Writes an incident's <see cref="IncidentReadModel"/> row from the incident as it stands now. Every projection of an
/// incident event, and of a link that changes its arrest or citation count, calls this with the incident's id and
/// nothing else from the event, so an event delivered late, twice or out of order by the outbox writes the record's
/// current state rather than putting older content back. The row is a copy made by
/// <see cref="IncidentReadModel.From"/>, the mapping the read-model rebuild uses too.
/// </summary>
internal static class IncidentReadModelSync
{
    public static async Task SyncAsync(IApplicationDbContext db, Guid incidentId, CancellationToken cancellationToken)
    {
        // Deleted incidents included (their row stays, flagged), and whatever the reader's agency: the row follows
        // the incident. The jurisdiction filter stays on.
        var incident = await db.Incidents
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == incidentId, cancellationToken);

        // An incident this context cannot see is no evidence of anything (incidents are never removed): its row, if
        // any, is left as it is.
        if (incident is not null)
        {
            // The counts are the links as they stand, as the rebuild counts them, never a running increment.
            var arrestCount = await db.IncidentArrestLinks.CountAsync(l => l.IncidentId == incidentId, cancellationToken);
            var citationCount = await db.IncidentCitationLinks.CountAsync(l => l.IncidentId == incidentId, cancellationToken);

            var readModel = await db.IncidentReadModels.FirstOrDefaultAsync(r => r.Id == incidentId, cancellationToken);
            if (readModel is null)
                db.IncidentReadModels.Add(IncidentReadModel.From(incident, arrestCount, citationCount));
            else
                readModel.Refresh(incident, arrestCount, citationCount);
        }

        // Also saves what the caller staged before it (a link handler's link row).
        await db.SaveChangesAsync(cancellationToken);
    }
}
