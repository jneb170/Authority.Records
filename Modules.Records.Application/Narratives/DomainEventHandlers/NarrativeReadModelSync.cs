using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Narratives.DomainEventHandlers;

/// <summary>
/// Writes a narrative's <see cref="NarrativeReadModel"/> row from the narrative as it stands now. Every projection of
/// a narrative event calls this with the narrative's id and nothing else from the event, so an event delivered late,
/// twice or out of order by the outbox writes the record's current state rather than putting older content back. A
/// deleted narrative has no row; a restored one gets it back. The row is a copy made by
/// <see cref="NarrativeReadModel.From"/>.
/// </summary>
internal static class NarrativeReadModelSync
{
    /// <returns>The narrative as it stands, or null when this context cannot see it.</returns>
    public static async Task<Narrative?> SyncAsync(IApplicationDbContext db, Guid narrativeId, CancellationToken cancellationToken)
    {
        Narrative? narrative = null;
        await RecordReadModelSync.RunAsync(db, async ct =>
        {
            // Deleted narratives included, so that their row is removed. The jurisdiction filter stays on.
            narrative = await db.Narratives
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .AsNoTracking()
                .FirstOrDefaultAsync(n => n.Id == narrativeId, ct);

            // A narrative this context cannot see is no evidence that it was deleted (narratives are never removed):
            // its row, if any, is left as it is.
            if (narrative is null)
                return (null, null);

            var readModel = await db.NarrativeReadModels.FirstOrDefaultAsync(r => r.Id == narrativeId, ct);
            if (narrative.IsDeleted)
            {
                if (readModel is not null)
                    db.NarrativeReadModels.Remove(readModel);
            }
            else if (readModel is null)
            {
                readModel = NarrativeReadModel.From(narrative);
                db.NarrativeReadModels.Add(readModel);
            }
            else
            {
                readModel.Refresh(narrative);
            }
            return (new RecordRevision(narrative.Version, narrative.ContentVersion), readModel);
        },
        ct => db.Narratives
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(n => n.Id == narrativeId)
            .Select(n => (RecordRevision?)new RecordRevision(n.Version, n.ContentVersion))
            .FirstOrDefaultAsync(ct),
        cancellationToken);
        return narrative;
    }
}

