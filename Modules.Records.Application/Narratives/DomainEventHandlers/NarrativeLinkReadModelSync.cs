using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Narratives.DomainEventHandlers;

/// <summary>
/// Writes a narrative link's <see cref="NarrativeLinkReadModel"/> row from the link and its narrative as they stand
/// now. The row is what puts the narrative in its owner's list, so it is there while the link is there and the
/// narrative is not deleted, and gone otherwise. Every projection calls this with ids and nothing else from the
/// event, so an event the outbox delivers late, twice or out of order writes the current state: a link's event
/// delivered while its narrative is deleted does not list it again, and a delete delivered after the restore does
/// not take it off the list. The row is a copy made by <see cref="NarrativeLinkReadModel.From"/>.
/// </summary>
internal static class NarrativeLinkReadModelSync
{
    public static Task SyncAsync(IApplicationDbContext db, Guid linkId, CancellationToken cancellationToken) =>
        RecordReadModelSync.RunAsync<NarrativeLinkRevision>(db, async ct =>
        {
            var link = await db.NarrativeLinks.AsNoTracking().FirstOrDefaultAsync(l => l.Id == linkId, ct);
            var readModel = await db.NarrativeLinkReadModels.FirstOrDefaultAsync(r => r.Id == linkId, ct);
            if (link is null)
            {
                // Removed, so its row goes; unless the link is another jurisdiction's, whose row is left as it is.
                if (readModel is null || !await LinkPresence.IsGoneAsync(db.NarrativeLinks, linkId, ct))
                    return (null, null);
                db.NarrativeLinkReadModels.Remove(readModel);
                return (null, readModel);
            }

            var narrativeDeleted = await NarrativeDeletedAsync(db, link.NarrativeId, ct);
            if (narrativeDeleted)
            {
                if (readModel is not null)
                    db.NarrativeLinkReadModels.Remove(readModel);
            }
            else if (readModel is null)
            {
                readModel = NarrativeLinkReadModel.From(link);
                db.NarrativeLinkReadModels.Add(readModel);
            }
            else
            {
                readModel.Refresh(link);
            }
            return (new NarrativeLinkRevision(link.Version, narrativeDeleted), readModel);
        },
        async ct =>
        {
            var link = await db.NarrativeLinks
                .Where(l => l.Id == linkId)
                .Select(l => new { l.Version, l.NarrativeId })
                .FirstOrDefaultAsync(ct);
            return link is null
                ? null
                : new NarrativeLinkRevision(link.Version, await NarrativeDeletedAsync(db, link.NarrativeId, ct));
        },
        cancellationToken);

    /// <summary>
    /// The rows of every link of <paramref name="narrativeId"/>, for a narrative that was deleted or restored: its
    /// links leave their owners' lists, or come back to them.
    /// </summary>
    public static async Task SyncForNarrativeAsync(IApplicationDbContext db, Guid narrativeId, CancellationToken cancellationToken)
    {
        // The links as they stand, and any row left for a link that is gone.
        var linkIds = await db.NarrativeLinks
            .Where(l => l.NarrativeId == narrativeId)
            .Select(l => l.Id)
            .ToListAsync(cancellationToken);
        var rowIds = await db.NarrativeLinkReadModels
            .Where(r => r.NarrativeId == narrativeId)
            .Select(r => r.Id)
            .ToListAsync(cancellationToken);
        foreach (var linkId in linkIds.Union(rowIds))
            await SyncAsync(db, linkId, cancellationToken);
    }

    /// <summary>
    /// Whether the narrative is deleted now. One this context cannot see (narratives are never removed) is taken as
    /// not deleted, as its link would not be visible either.
    /// </summary>
    private static async Task<bool> NarrativeDeletedAsync(IApplicationDbContext db, Guid narrativeId, CancellationToken cancellationToken) =>
        await db.Narratives
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(n => n.Id == narrativeId)
            .Select(n => (bool?)n.IsDeleted)
            .FirstOrDefaultAsync(cancellationToken) ?? false;
}

/// <summary>
/// What a narrative link's row depends on: the link (its event counter) and whether its narrative is deleted. Not
/// the narrative's own event counter: a lock or an edit of the narrative does not move the link's row.
/// </summary>
internal readonly record struct NarrativeLinkRevision(long LinkVersion, bool NarrativeDeleted);
