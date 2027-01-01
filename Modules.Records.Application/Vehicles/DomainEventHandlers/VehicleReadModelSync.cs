using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;

namespace Modules.Records.Application.Vehicles.DomainEventHandlers;

/// <summary>
/// Writes a vehicle's <see cref="VehicleReadModel"/> row from the vehicle as it stands now. Every projection of
/// a vehicle event calls this with the vehicle's id and nothing else from the event, so an event the outbox delivers
/// late, twice or out of order writes the current state: it cannot bring back a deleted vehicle or roll a correction
/// back. A deleted vehicle has no row; restoring it writes the row again. It runs in the loop the record rows use
/// (<see cref="RecordReadModelSync.RunAsync"/>): after the save the vehicle is read again, and if another save of it
/// committed meanwhile the sync runs again, so the slower of two syncs cannot leave the older state in the row.
/// </summary>
internal static class VehicleReadModelSync
{
    public static Task SyncAsync(IApplicationDbContext db, Guid vehicleId, CancellationToken cancellationToken) =>
        RecordReadModelSync.RunAsync<RecordRevision>(db, async ct =>
        {
            // Filters off: the row follows the vehicle whatever the reader's agency, and a deleted vehicle must be
            // seen to remove its row.
            var vehicle = await db.Vehicles
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Include(x => x.Plates)
                .FirstOrDefaultAsync(x => x.Id == vehicleId, ct);
            var readModel = await db.VehicleReadModels
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(r => r.Id == vehicleId, ct);

            if (vehicle is null || vehicle.IsDeleted)
            {
                if (readModel is not null)
                    db.VehicleReadModels.Remove(readModel);
            }
            else
            {
                var zoneOf = await VehicleRules.RecordingZonesAsync(db, [vehicle], ct);
                if (readModel is null)
                {
                    readModel = VehicleReadModel.From(vehicle, zoneOf);
                    db.VehicleReadModels.Add(readModel);
                }
                else
                {
                    readModel.Refresh(vehicle, zoneOf);
                }
            }
            // With the filters off, one that is not there is in no jurisdiction: nothing to look at again.
            return (vehicle is null ? null : new RecordRevision(vehicle.Version, vehicle.ContentVersion), readModel);
        },
        ct => db.Vehicles
            .IgnoreQueryFilters()
            .Where(x => x.Id == vehicleId)
            .Select(x => (RecordRevision?)new RecordRevision(x.Version, x.ContentVersion))
            .FirstOrDefaultAsync(ct),
        cancellationToken);
}
