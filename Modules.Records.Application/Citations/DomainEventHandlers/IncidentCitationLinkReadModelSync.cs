using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Citations.DomainEventHandlers;

/// <summary>
/// Writes an incident–citation link's <see cref="IncidentCitationLinkReadModel"/> row from the link as it stands now: there
/// while the link is, gone once the link is removed. Every projection of a link event calls this with the link's id
/// and nothing else from the event, so the outbox delivering a link's event after its unlink does not bring the row
/// back. The row is a copy made by <see cref="IncidentCitationLinkReadModel.From"/>, the mapping the read-model rebuild uses too.
/// </summary>
internal static class IncidentCitationLinkReadModelSync
{
    public static Task SyncAsync(IApplicationDbContext db, Guid linkId, CancellationToken cancellationToken) =>
        RecordReadModelSync.RunAsync<long>(db, async ct =>
        {
            var link = await db.IncidentCitationLinks.AsNoTracking().FirstOrDefaultAsync(l => l.Id == linkId, ct);
            var readModel = await db.IncidentCitationLinkReadModels.FirstOrDefaultAsync(r => r.Id == linkId, ct);
            if (link is null)
            {
                // Unlinked, so its row goes; unless the link is another jurisdiction's, whose row is left as it is.
                if (readModel is null || !await LinkPresence.IsGoneAsync(db.IncidentCitationLinks, linkId, ct))
                    return (null, null);
                db.IncidentCitationLinkReadModels.Remove(readModel);
                return (null, readModel);
            }

            // The incident's numbers as the incident stands, deleted or another agency's included.
            var incident = await db.Incidents
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
                .Where(i => i.Id == link.IncidentId)
                .Select(i => new { i.RecordNumber, i.IncidentNum })
                .FirstOrDefaultAsync(ct);
            if (readModel is null)
            {
                readModel = IncidentCitationLinkReadModel.From(link, incident?.RecordNumber ?? 0, incident?.IncidentNum ?? string.Empty);
                db.IncidentCitationLinkReadModels.Add(readModel);
            }
            else
            {
                readModel.Refresh(link, incident?.RecordNumber ?? 0, incident?.IncidentNum ?? string.Empty);
            }
            return (link.Version, readModel);
        },
        // Null once the link is removed: a sync that read it before the unlink then runs again and removes the row.
        ct => db.IncidentCitationLinks.Where(l => l.Id == linkId).Select(l => (long?)l.Version).FirstOrDefaultAsync(ct),
        cancellationToken);
}
