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
    public static async Task SyncAsync(IApplicationDbContext db, Guid arrestId, CancellationToken cancellationToken)
    {
        // Deleted arrests included, so that their row is removed, and whatever the reader's agency: the row follows
        // the arrest. The jurisdiction filter stays on.
        var arrest = await db.Arrests
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == arrestId, cancellationToken);

        // An arrest this context cannot see is no evidence that it was deleted (arrests are never removed): its row,
        // if any, is left as it is.
        if (arrest is not null)
        {
            var readModel = await db.ArrestReadModels.FirstOrDefaultAsync(r => r.Id == arrestId, cancellationToken);
            if (arrest.IsDeleted)
            {
                if (readModel is not null)
                    db.ArrestReadModels.Remove(readModel);
            }
            else
            {
                var primaryMugshotUrl = await MugshotPreviews.PrimaryUrlAsync(db, MugshotOwnerTypes.Arrest, arrestId, cancellationToken);
                if (readModel is null)
                    db.ArrestReadModels.Add(ArrestReadModel.From(arrest, primaryMugshotUrl));
                else
                    readModel.Refresh(arrest, primaryMugshotUrl);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
