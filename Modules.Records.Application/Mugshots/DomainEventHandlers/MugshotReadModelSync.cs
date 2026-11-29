using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Mugshots.DomainEventHandlers;

/// <summary>
/// Writes a photo's <see cref="MugshotReadModel"/> row from the photo as it stands now. Every projection of a photo
/// event calls this with the photo's id and nothing else from the event, so an event the outbox delivers late, twice
/// or out of order writes the photo's current state: a deleted photo has no row, whichever event arrives, and a
/// restored one has it back. The row is a copy made by <see cref="MugshotReadModel.From"/>, the mapping the
/// read-model rebuild uses too.
/// </summary>
internal static class MugshotReadModelSync
{
    public static Task SyncAsync(IApplicationDbContext db, Guid mugshotId, CancellationToken cancellationToken) =>
        RecordReadModelSync.RunAsync<long>(db, async ct =>
        {
            // Deleted ones included, so that their row is removed. The jurisdiction filter stays on.
            var mugshot = await db.Mugshots
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .AsNoTracking()
                .FirstOrDefaultAsync(m => m.Id == mugshotId, ct);

            // One this context cannot see is no evidence that it was deleted (photos are never removed): its row, if
            // any, is left as it is.
            if (mugshot is null)
                return (null, null);

            var readModel = await db.MugshotReadModels.FirstOrDefaultAsync(r => r.Id == mugshotId, ct);
            if (mugshot.IsDeleted)
            {
                if (readModel is not null)
                    db.MugshotReadModels.Remove(readModel);
            }
            else if (readModel is null)
            {
                readModel = MugshotReadModel.From(mugshot);
                db.MugshotReadModels.Add(readModel);
            }
            else
            {
                readModel.Refresh(mugshot);
            }
            return (mugshot.Version, readModel);
        },
        ct => db.Mugshots
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(m => m.Id == mugshotId)
            .Select(m => (long?)m.Version)
            .FirstOrDefaultAsync(ct),
        cancellationToken);
}
