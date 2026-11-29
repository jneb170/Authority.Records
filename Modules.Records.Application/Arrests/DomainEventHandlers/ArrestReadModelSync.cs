using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Mugshots;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Arrests.DomainEventHandlers;

/// <summary>
/// Writes an arrest's <see cref="ArrestReadModel"/> row from the arrest as it stands now. Every projection of an
/// arrest event calls this with the arrest's id and nothing else from the event, so an event delivered late, twice or
/// out of order by the outbox writes the record's current state rather than putting older content back. A deleted
/// arrest has no row; a restored one gets it back. The row is a copy made by <see cref="ArrestReadModel.From"/>, the
/// mapping the read-model rebuild uses too.
/// </summary>
internal static class ArrestReadModelSync
{
    public static Task SyncAsync(IApplicationDbContext db, Guid arrestId, CancellationToken cancellationToken) =>
        RecordReadModelSync.RunAsync<RecordRevision>(db, async ct =>
        {
            // Deleted ones included, so that their row is removed. The jurisdiction filter stays on.
            var arrest = await db.Arrests
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == arrestId, ct);

            // One this context cannot see is no evidence that it was deleted (records are never removed): its row, if
            // any, is left as it is.
            if (arrest is null)
                return (null, null);

            var readModel = await db.ArrestReadModels.FirstOrDefaultAsync(r => r.Id == arrestId, ct);
            if (arrest.IsDeleted)
            {
                if (readModel is not null)
                    db.ArrestReadModels.Remove(readModel);
                return (new RecordRevision(arrest.Version, arrest.ContentVersion), readModel);
            }
            var primaryMugshotUrl = await MugshotPreviews.PrimaryUrlAsync(db, MugshotOwnerTypes.Arrest, arrestId, ct);
            if (readModel is null)
            {
                readModel = ArrestReadModel.From(arrest, primaryMugshotUrl);
                db.ArrestReadModels.Add(readModel);
            }
            else
            {
                readModel.Refresh(arrest, primaryMugshotUrl);
            }
            return (new RecordRevision(arrest.Version, arrest.ContentVersion), readModel);
        },
        ct => db.Arrests
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
            .Where(x => x.Id == arrestId)
            .Select(x => (RecordRevision?)new RecordRevision(x.Version, x.ContentVersion))
            .FirstOrDefaultAsync(ct),
        cancellationToken);
}
