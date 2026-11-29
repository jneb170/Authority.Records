using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;

namespace Modules.Records.Application.Locations.DomainEventHandlers;

/// <summary>
/// Writes a location's <see cref="LocationReadModel"/> row from the location as it stands now. Every projection of a
/// location event calls this with the location's id and nothing else from the event, so an event delivered late,
/// twice or out of order by the outbox writes the record's current state rather than putting older content back. A
/// deleted location has no row; a restored one gets it back. The row is a copy made by
/// <see cref="LocationReadModel.From"/>.
/// </summary>
internal static class LocationReadModelSync
{
    public static Task SyncAsync(IApplicationDbContext db, Guid locationId, CancellationToken cancellationToken) =>
        RecordReadModelSync.RunAsync<RecordRevision>(db, async ct =>
        {
            // Deleted ones included, so that their row is removed. The jurisdiction filter stays on.
            var location = await db.Locations
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == locationId, ct);

            // One this context cannot see is no evidence that it was deleted (records are never removed): its row, if
            // any, is left as it is.
            if (location is null)
                return (null, null);

            var readModel = await db.LocationReadModels.FirstOrDefaultAsync(r => r.Id == locationId, ct);
            if (location.IsDeleted)
            {
                if (readModel is not null)
                    db.LocationReadModels.Remove(readModel);
                return (new RecordRevision(location.Version, location.ContentVersion), readModel);
            }

            if (readModel is null)
            {
                readModel = LocationReadModel.From(location);
                db.LocationReadModels.Add(readModel);
            }
            else
            {
                readModel.Refresh(location);
            }
            return (new RecordRevision(location.Version, location.ContentVersion), readModel);
        },
        ct => db.Locations
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(x => x.Id == locationId)
            .Select(x => (RecordRevision?)new RecordRevision(x.Version, x.ContentVersion))
            .FirstOrDefaultAsync(ct),
        cancellationToken);
}
