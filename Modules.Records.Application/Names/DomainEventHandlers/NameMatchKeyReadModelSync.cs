using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Names.DomainEventHandlers;

/// <summary>
/// Writes a name's match keys (<see cref="NameMatchKeyReadModel"/>: primary, aliases, additional dates of birth and
/// identifiers) from the name as it stands now. Every projection calls this with the name's id and nothing else from
/// the event, and nothing is written when the keys already match, so an event the outbox delivers late, twice or out
/// of order is harmless. A deleted name, and one merged into another, has no keys.
/// <para>
/// A name's keys are one set, replaced whole. The loop is the one the record rows run
/// (<see cref="RecordReadModelSync"/>), for a set: a save that fails because another sync of the same name replaced
/// the set first is run again on the set as it is now, and after a save the name is read again, so that a sync which
/// read the name before a newer save, and wrote its older keys after that save's sync, writes the newer ones in the
/// end.
/// </para>
/// </summary>
internal static class NameMatchKeyReadModelSync
{
    public static async Task SyncAsync(IApplicationDbContext db, Guid nameId, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            // Deleted ones included, so that their keys are removed. The jurisdiction filter stays on.
            var name = await db.Names
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .AsNoTracking()
                .Where(n => n.Id == nameId)
                .WithMatchDetail()
                .FirstOrDefaultAsync(cancellationToken);

            // A name this context cannot see is no evidence that it was deleted (names are never removed): its keys,
            // if any, are left as they are.
            if (name is null)
                return;

            IReadOnlyList<NameMatchKeyReadModel> desired = [];
            if (!name.IsDeleted && !name.IsRetired)
            {
                var stateIdTypeIds = await NameMatchKeyLoader.StateIdTypeIdsAsync(db, name.JurisdictionId, cancellationToken);
                desired = NameMatchKeyReadModel.KeysFor(name, stateIdTypeIds);
            }

            var existing = await db.NameMatchKeyReadModels
                .Where(k => k.NameId == nameId)
                .ToListAsync(cancellationToken);

            if (!SameKeys(existing, desired))
            {
                db.NameMatchKeyReadModels.RemoveRange(existing);
                db.NameMatchKeyReadModels.AddRange(desired);
                try
                {
                    // The projection stages nothing else, so a failure here is of this set: another sync of the name
                    // removed the keys this one read, or added the ones it was adding.
                    await db.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateException)
                {
                    // Nothing of this save was written. Forget it, whether to run again or, after the last attempt,
                    // to fail and leave the event to the outbox: the caller's context is left with nothing staged.
                    Forget(db, existing, desired);
                    if (attempt >= RecordReadModelSync.MaxAttempts)
                        throw;
                    continue;
                }
            }

            // The second look: the keys come from the name, its aliases, its other dates of birth and its
            // identifiers, and a change to any of them is an event of the name or a new content version.
            var current = await db.Names
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(n => n.Id == nameId)
                .Select(n => (RecordRevision?)new RecordRevision(n.Version, n.ContentVersion))
                .FirstOrDefaultAsync(cancellationToken);
            if (current == new RecordRevision(name.Version, name.ContentVersion))
                return;
            if (attempt >= RecordReadModelSync.MaxAttempts)
            {
                // Still moving after the last attempt: fail, so the event is left to the outbox, whose later
                // delivery writes the keys of the name as it stands then.
                throw new InvalidOperationException(
                    $"The name changed during each of {RecordReadModelSync.MaxAttempts} syncs of its match keys; its event is left to the outbox.");
            }
            Forget(db, existing, desired);
        }
    }

    private static void Forget(IApplicationDbContext db, IEnumerable<NameMatchKeyReadModel> existing, IEnumerable<NameMatchKeyReadModel> desired)
    {
        foreach (var key in existing.Concat(desired))
            db.Detach(key);
    }

    private static bool SameKeys(IReadOnlyCollection<NameMatchKeyReadModel> a, IReadOnlyCollection<NameMatchKeyReadModel> b) =>
        a.Count == b.Count && a.Select(k => k.Signature()).ToHashSet().SetEquals(b.Select(k => k.Signature()));
}
