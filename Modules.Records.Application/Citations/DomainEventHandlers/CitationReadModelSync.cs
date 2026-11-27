using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;

namespace Modules.Records.Application.Citations.DomainEventHandlers;

/// <summary>
/// Writes a citation's <see cref="CitationReadModel"/> row from the citation as it stands now. Every projection of a
/// citation event calls this with the citation's id and nothing else from the event, so an event delivered late,
/// twice or out of order by the outbox writes the record's current state rather than putting older content back. A
/// deleted citation has no row; a restored one gets it back. The row is a copy made by
/// <see cref="CitationReadModel.From"/>, the mapping the read-model rebuild uses too.
/// </summary>
internal static class CitationReadModelSync
{
    public static async Task SyncAsync(IApplicationDbContext db, Guid citationId, CancellationToken cancellationToken)
    {
        // Deleted citations included, so that their row is removed, and whatever the reader's agency: the row follows
        // the citation. The jurisdiction filter stays on.
        var citation = await db.Citations
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == citationId, cancellationToken);

        // A citation this context cannot see is no evidence that it was deleted (citations are never removed): its
        // row, if any, is left as it is.
        if (citation is not null)
        {
            var readModel = await db.CitationReadModels.FirstOrDefaultAsync(r => r.Id == citationId, cancellationToken);
            if (citation.IsDeleted)
            {
                if (readModel is not null)
                    db.CitationReadModels.Remove(readModel);
            }
            else if (readModel is null)
            {
                db.CitationReadModels.Add(CitationReadModel.From(citation));
            }
            else
            {
                readModel.Refresh(citation);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
