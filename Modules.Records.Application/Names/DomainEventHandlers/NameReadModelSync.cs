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
    public static async Task SyncAsync(IApplicationDbContext db, Guid nameId, CancellationToken cancellationToken)
    {
        // Deleted names included, so that their row is removed. The jurisdiction filter stays on.
        var name = await db.Names
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .AsNoTracking()
            .FirstOrDefaultAsync(n => n.Id == nameId, cancellationToken);

        // A name this context cannot see is no evidence that it was deleted (names are never removed): its row, if
        // any, is left as it is.
        if (name is not null)
        {
            var readModel = await db.NameReadModels.FirstOrDefaultAsync(r => r.Id == nameId, cancellationToken);
            if (name.IsDeleted)
            {
                if (readModel is not null)
                    db.NameReadModels.Remove(readModel);
            }
            else
            {
                var primaryMugshotUrl = await MugshotPreviews.PrimaryUrlAsync(db, MugshotOwnerTypes.Name, nameId, cancellationToken);
                if (readModel is null)
                    db.NameReadModels.Add(NameReadModel.From(name, primaryMugshotUrl));
                else
                    readModel.Refresh(name, primaryMugshotUrl);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
