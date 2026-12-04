using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Application.Involvements.DomainEventHandlers;

/// <summary>
/// Writes an involvement's <see cref="InvolvementReadModel"/> row from the involvement as it stands now, whichever
/// index it is of. Every projection calls this with the involvement's index and id and nothing else from the event,
/// so an event the outbox delivers late, twice or out of order writes the current state: it cannot bring back an
/// unlinked involvement, undo a later change or point the row at a name the involvement has since moved from. An
/// unlinked involvement has no row. The row is a copy made by <see cref="InvolvementReadModel.From"/>, the mapping
/// the read-model rebuild uses too. It runs in the loop the record rows use
/// (<see cref="RecordReadModelSync.RunAsync"/>): after the save the involvement is read again, and if another save of
/// it committed meanwhile the sync runs again.
/// </summary>
internal static class InvolvementReadModelSync
{
    public static Task SyncAsync(IApplicationDbContext db, string indexType, Guid involvementId, CancellationToken cancellationToken) =>
        indexType switch
        {
            MasterIndexTypes.Name => SyncAsync(db, db.NameInvolvements, involvementId, cancellationToken),
            MasterIndexTypes.Location => SyncAsync(db, db.LocationInvolvements, involvementId, cancellationToken),
            MasterIndexTypes.Property => SyncAsync(db, db.PropertyInvolvements, involvementId, cancellationToken),
            MasterIndexTypes.Vehicle => SyncAsync(db, db.VehicleInvolvements, involvementId, cancellationToken),
            // No such index: nothing to read, so nothing is written.
            _ => Task.CompletedTask,
        };

    private static Task SyncAsync<TInvolvement>(
        IApplicationDbContext db, IQueryable<TInvolvement> involvements, Guid involvementId, CancellationToken cancellationToken)
        where TInvolvement : InvolvementLink
    {
        // Unlinked ones included, so that their row is removed, and every agency's: a merge in one agency moves the
        // involvements of another's reports. The jurisdiction filter stays on.
        var one = involvements
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
            .Where(x => x.Id == involvementId);

        return RecordReadModelSync.RunAsync<long>(db, async ct =>
        {
            var involvement = await one.AsNoTracking().FirstOrDefaultAsync(ct);

            // One this context cannot see is no evidence that it was unlinked (involvements are never removed): its
            // row, if any, is left as it is.
            if (involvement is null)
                return (null, null);

            var readModel = await db.InvolvementReadModels.FirstOrDefaultAsync(x => x.Id == involvementId, ct);
            if (involvement.IsDeleted)
            {
                if (readModel is not null)
                    db.InvolvementReadModels.Remove(readModel);
            }
            else if (readModel is null)
            {
                readModel = InvolvementReadModel.From(involvement);
                db.InvolvementReadModels.Add(readModel);
            }
            else
            {
                readModel.Refresh(involvement);
            }
            return (involvement.Version, readModel);
        },
        ct => one.Select(x => (long?)x.Version).FirstOrDefaultAsync(ct),
        cancellationToken);
    }
}
