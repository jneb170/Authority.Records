using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Mugshots;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Names.DomainEventHandlers;

/// <summary>
/// Writes a name's <see cref="NameReadModel"/> row from the name as it stands now. Every projection of a name event
/// calls this with the name's id and nothing else from the event, so an event delivered late, twice or out of order by
/// the outbox writes the record's current state rather than putting older content back. A deleted name has no row; a
/// restored one gets it back. The row is a copy made by <see cref="NameReadModel.From"/>, the mapping the read-model
/// rebuild uses too.
/// </summary>
internal static class NameReadModelSync
{
    public static Task SyncAsync(IApplicationDbContext db, Guid nameId, CancellationToken cancellationToken) =>
        RecordReadModelSync.RunAsync<PhotoOwnerRevision>(db, async ct =>
        {
            // Deleted ones included, so that their row is removed. The jurisdiction filter stays on.
            var name = await db.Names
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == nameId, ct);

            // One this context cannot see is no evidence that it was deleted (records are never removed): its row, if
            // any, is left as it is.
            if (name is null)
                return (null, null);

            var readModel = await db.NameReadModels.FirstOrDefaultAsync(r => r.Id == nameId, ct);
            if (name.IsDeleted)
            {
                if (readModel is not null)
                    db.NameReadModels.Remove(readModel);
                return (new PhotoOwnerRevision(name.Version, name.ContentVersion, null), readModel);
            }
            var primaryMugshotUrl = await MugshotPreviews.PrimaryUrlAsync(db, MugshotOwnerTypes.Name, nameId, ct);
            if (readModel is null)
            {
                readModel = NameReadModel.From(name, primaryMugshotUrl);
                db.NameReadModels.Add(readModel);
            }
            else
            {
                readModel.Refresh(name, primaryMugshotUrl);
            }
            return (new PhotoOwnerRevision(name.Version, name.ContentVersion, primaryMugshotUrl), readModel);
        },
        async ct =>
        {
            var name = await db.Names
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(x => x.Id == nameId)
                .Select(x => new { x.Version, x.ContentVersion, x.IsDeleted })
                .FirstOrDefaultAsync(ct);
            if (name is null)
                return null;
            // A deleted name has no row, so no photo to compare.
            return new PhotoOwnerRevision(name.Version, name.ContentVersion, name.IsDeleted
                ? null
                : await MugshotPreviews.PrimaryUrlAsync(db, MugshotOwnerTypes.Name, nameId, ct));
        },
        cancellationToken);
}
