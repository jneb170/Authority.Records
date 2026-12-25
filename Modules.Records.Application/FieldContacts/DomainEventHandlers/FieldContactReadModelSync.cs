using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;

namespace Modules.Records.Application.FieldContacts.DomainEventHandlers;

/// <summary>
/// Writes a field contact's <see cref="FieldContactReadModel"/> row from the contact as it stands now. Every projection of
/// a contact event calls this with the contact's id and nothing else from the event, so an event delivered late, twice or
/// out of order by the outbox writes the contact's current state rather than putting older content back. A deleted contact
/// keeps its row, flagged; one that was disposed of has none (D20), and an event delivered after that takes back a row written meanwhile.
/// </summary>
internal static class FieldContactReadModelSync
{
    public static Task SyncAsync(IApplicationDbContext db, Guid fieldContactId, CancellationToken cancellationToken) =>
        RecordReadModelSync.RunAsync<RecordRevision>(db, async ct =>
        {
            // Deleted ones included (their row stays, flagged), and whatever the reader's agency: the row follows the
            // contact. The jurisdiction filter stays on.
            var contact = await db.FieldContacts
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency, QueryFilterNames.Disposed])
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == fieldContactId, ct);

            // One this context cannot see is no evidence of anything (contacts are never removed): its row, if any, is
            // left as it is.
            if (contact is null)
                return (null, null);

            var readModel = await db.FieldContactReadModels.FirstOrDefaultAsync(r => r.Id == fieldContactId, ct);
            if (contact.DisposedAtUtc is not null)
            {
                if (readModel is not null)
                    db.FieldContactReadModels.Remove(readModel);
                return (null, readModel);
            }
            if (readModel is null)
            {
                readModel = FieldContactReadModel.From(contact);
                db.FieldContactReadModels.Add(readModel);
            }
            else
            {
                readModel.Refresh(contact);
            }
            return (new RecordRevision(contact.Version, contact.ContentVersion), readModel);
        },
        ct => db.FieldContacts
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency, QueryFilterNames.Disposed])
            .Where(x => x.Id == fieldContactId)
            .Select(x => (RecordRevision?)new RecordRevision(x.Version, x.ContentVersion))
            .FirstOrDefaultAsync(ct),
        cancellationToken);
}
