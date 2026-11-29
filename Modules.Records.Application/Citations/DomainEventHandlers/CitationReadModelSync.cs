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
    public static Task SyncAsync(IApplicationDbContext db, Guid citationId, CancellationToken cancellationToken) =>
        RecordReadModelSync.RunAsync<RecordRevision>(db, async ct =>
        {
            // Deleted ones included, so that their row is removed. The jurisdiction filter stays on.
            var citation = await db.Citations
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == citationId, ct);

            // One this context cannot see is no evidence that it was deleted (records are never removed): its row, if
            // any, is left as it is.
            if (citation is null)
                return (null, null);

            var readModel = await db.CitationReadModels.FirstOrDefaultAsync(r => r.Id == citationId, ct);
            if (citation.IsDeleted)
            {
                if (readModel is not null)
                    db.CitationReadModels.Remove(readModel);
                return (new RecordRevision(citation.Version, citation.ContentVersion), readModel);
            }

            if (readModel is null)
            {
                readModel = CitationReadModel.From(citation);
                db.CitationReadModels.Add(readModel);
            }
            else
            {
                readModel.Refresh(citation);
            }
            return (new RecordRevision(citation.Version, citation.ContentVersion), readModel);
        },
        ct => db.Citations
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
            .Where(x => x.Id == citationId)
            .Select(x => (RecordRevision?)new RecordRevision(x.Version, x.ContentVersion))
            .FirstOrDefaultAsync(ct),
        cancellationToken);
}
