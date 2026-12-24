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
    public static Task SyncAsync(IApplicationDbContext db, Guid incidentId, CancellationToken cancellationToken) =>
        RecordReadModelSync.RunAsync<IncidentRowRevision>(db, async ct =>
        {
            // Deleted incidents included (their row stays, flagged), and whatever the reader's agency: the row follows
            // the incident. The jurisdiction filter stays on.
            var incident = await db.Incidents
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
                .AsNoTracking()
                .FirstOrDefaultAsync(i => i.Id == incidentId, ct);

            // An incident this context cannot see is no evidence of anything (incidents are never removed): its row, if
            // any, is left as it is.
            if (incident is null)
                return (null, null);

            // The counts are the links as they stand, as the rebuild counts them, never a running increment; a deleted
            // arrest or citation keeps its link and is not counted (roadmap 1.3, D30), nor is a sealed one (3.3 D25).
            var arrestCount = await LiveIncidentLinks.CountedArrests(db).CountAsync(l => l.IncidentId == incidentId, ct);
            var citationCount = await LiveIncidentLinks.CountedCitations(db).CountAsync(l => l.IncidentId == incidentId, ct);

            var readModel = await db.IncidentReadModels.FirstOrDefaultAsync(r => r.Id == incidentId, ct);
            if (readModel is null)
            {
                readModel = IncidentReadModel.From(incident, arrestCount, citationCount);
                db.IncidentReadModels.Add(readModel);
            }
            else
            {
                readModel.Refresh(incident, arrestCount, citationCount);
            }
            return (new IncidentRowRevision(incident.Version, incident.ContentVersion, arrestCount, citationCount), readModel);
        },
        async ct =>
        {
            var incident = await db.Incidents
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
                .Where(i => i.Id == incidentId)
                .Select(i => new { i.Version, i.ContentVersion })
                .FirstOrDefaultAsync(ct);
            if (incident is null)
                return null;
            return new IncidentRowRevision(
                incident.Version,
                incident.ContentVersion,
                // Counted as the row was written: live arrests and citations (D30). Counting every link here would never
                // match the row of an incident with a deleted arrest, and the sync would run until it gave up.
                await LiveIncidentLinks.CountedArrests(db).CountAsync(l => l.IncidentId == incidentId, ct),
                await LiveIncidentLinks.CountedCitations(db).CountAsync(l => l.IncidentId == incidentId, ct));
        },
        cancellationToken);
}

/// <summary>
/// What an incident's row depends on: the incident (as <see cref="RecordRevision"/>) and how many arrests and
/// citations are linked to it. The counts too, because a link added or removed moves neither of the incident's
/// versions: of two links committed at once, the sync that counted one could otherwise write its count over the
/// other's two, find the incident unmoved and stop there.
/// </summary>
internal readonly record struct IncidentRowRevision(long Version, Guid ContentVersion, int ArrestCount, int CitationCount);
