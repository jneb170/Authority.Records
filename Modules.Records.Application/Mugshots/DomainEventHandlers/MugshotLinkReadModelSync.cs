using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;

namespace Modules.Records.Application.Mugshots.DomainEventHandlers;

/// <summary>
/// Writes a photo link's <see cref="MugshotLinkReadModel"/> row from the link as it stands now: its owner, whether it
/// is the owner's primary photo and its place in the order while the link is there, and no row once the link is
/// removed. Every projection of a link event calls this with the link's id and nothing else from the event, so an
/// event the outbox delivers late, twice or out of order writes the link's current state: an old link event does not
/// bring back an unlinked photo, an old change of primary does not undo a newer one, and the unlink that a merge
/// raises for the old owner does not remove the row the photo now has under the new one. The row is a copy made by
/// <see cref="MugshotLinkReadModel.From"/>, the mapping the read-model rebuild uses too.
/// </summary>
internal static class MugshotLinkReadModelSync
{
    public static Task SyncAsync(IApplicationDbContext db, Guid linkId, CancellationToken cancellationToken) =>
        RecordReadModelSync.RunAsync<long>(db, async ct =>
        {
            var link = await db.MugshotLinks.AsNoTracking().FirstOrDefaultAsync(l => l.Id == linkId, ct);
            var readModel = await db.MugshotLinkReadModels.FirstOrDefaultAsync(r => r.Id == linkId, ct);
            if (link is null)
            {
                // Unlinked, so its row goes; unless the link is another jurisdiction's, whose row is left as it is.
                if (readModel is null || !await LinkPresence.IsGoneAsync(db.MugshotLinks, linkId, ct))
                    return (null, null);
                db.MugshotLinkReadModels.Remove(readModel);
                return (null, readModel);
            }

            if (readModel is null)
            {
                readModel = MugshotLinkReadModel.From(link);
                db.MugshotLinkReadModels.Add(readModel);
            }
            else
            {
                readModel.Refresh(link);
            }
            return (link.Version, readModel);
        },
        // Null once the link is removed: a sync that read it before the unlink then runs again and removes the row.
        ct => db.MugshotLinks.Where(l => l.Id == linkId).Select(l => (long?)l.Version).FirstOrDefaultAsync(ct),
        cancellationToken);
}
