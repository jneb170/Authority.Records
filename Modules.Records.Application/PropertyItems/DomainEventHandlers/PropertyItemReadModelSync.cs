using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;

namespace Modules.Records.Application.PropertyItems.DomainEventHandlers;

/// <summary>
/// Writes a property item's <see cref="PropertyItemReadModel"/> row from the property item as it stands now. Every projection of
/// a property item event calls this with the property item's id and nothing else from the event, so an event the outbox delivers
/// late, twice or out of order writes the current state: it cannot bring back a deleted property item or roll a correction
/// back. A deleted property item has no row; restoring it writes the row again. It runs in the loop the record rows use
/// (<see cref="RecordReadModelSync.RunAsync"/>): after the save the property item is read again, and if another save of it
/// committed meanwhile the sync runs again, so the slower of two syncs cannot leave the older state in the row.
/// </summary>
internal static class PropertyItemReadModelSync
{
    public static Task SyncAsync(IApplicationDbContext db, Guid itemId, CancellationToken cancellationToken) =>
        RecordReadModelSync.RunAsync<RecordRevision>(db, async ct =>
        {
            // Filters off: the row follows the property item whatever the reader's agency, and a deleted property item must be
            // seen to remove its row.
            var item = await db.PropertyItems
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == itemId, ct);
            var readModel = await db.PropertyItemReadModels
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(r => r.Id == itemId, ct);

            if (item is null || item.IsDeleted)
            {
                if (readModel is not null)
                    db.PropertyItemReadModels.Remove(readModel);
            }
            else if (readModel is null)
            {
                readModel = PropertyItemReadModel.From(item);
                db.PropertyItemReadModels.Add(readModel);
            }
            else
            {
                readModel.Refresh(item);
            }
            // With the filters off, one that is not there is in no jurisdiction: nothing to look at again.
            return (item is null ? null : new RecordRevision(item.Version, item.ContentVersion), readModel);
        },
        ct => db.PropertyItems
            .IgnoreQueryFilters()
            .Where(x => x.Id == itemId)
            .Select(x => (RecordRevision?)new RecordRevision(x.Version, x.ContentVersion))
            .FirstOrDefaultAsync(ct),
        cancellationToken);
}
