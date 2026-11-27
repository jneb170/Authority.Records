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
        // Deleted narratives included, so that their row is removed. The jurisdiction filter stays on.
        var narrative = await db.Narratives
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .AsNoTracking()
            .FirstOrDefaultAsync(n => n.Id == narrativeId, cancellationToken);

        // A narrative this context cannot see is no evidence that it was deleted (narratives are never removed): its
        // row, if any, is left as it is.
        if (narrative is not null)
        {
            var readModel = await db.NarrativeReadModels.FirstOrDefaultAsync(r => r.Id == narrativeId, cancellationToken);
            if (narrative.IsDeleted)
            {
                if (readModel is not null)
                    db.NarrativeReadModels.Remove(readModel);
            }
            else if (readModel is null)
            {
                db.NarrativeReadModels.Add(NarrativeReadModel.From(narrative));
            }
            else
            {
                readModel.Refresh(narrative);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        return narrative;
    }
}
