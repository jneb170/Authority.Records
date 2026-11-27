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
    public static async Task SyncAsync(IApplicationDbContext db, Guid locationId, CancellationToken cancellationToken)
    {
        // Deleted locations included, so that their row is removed. The jurisdiction filter stays on.
        var location = await db.Locations
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .AsNoTracking()
            .FirstOrDefaultAsync(l => l.Id == locationId, cancellationToken);

        // A location this context cannot see is no evidence that it was deleted (locations are never removed): its
        // row, if any, is left as it is.
        if (location is not null)
        {
            var readModel = await db.LocationReadModels.FirstOrDefaultAsync(r => r.Id == locationId, cancellationToken);
            if (location.IsDeleted)
            {
                if (readModel is not null)
                    db.LocationReadModels.Remove(readModel);
            }
            else if (readModel is null)
            {
                db.LocationReadModels.Add(LocationReadModel.From(location));
            }
            else
            {
                readModel.Refresh(location);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
