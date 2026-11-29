using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Application.ReadModels;

/// <summary>
/// Runs a record's read-model sync until the row it wrote is the record's latest state. A sync reads the record, then
/// writes its row; another save of the record can commit in between, and its own sync can write first, so the slower
/// sync would leave the older state in the row until the outbox's later delivery. So after writing, the record's
/// revision is read again: if it has moved since the sync read the record, the sync runs again. The revision is
/// everything the row is made from: <see cref="RecordRevision"/> for a record, with its link counts for an incident
/// (<c>IncidentRowRevision</c>) and its photo for a name or an arrest (<see cref="PhotoOwnerRevision"/>), and for a
/// link or a photo what its own sync names. A row another sync added first (two first deliveries of one record at
/// once) is detached and the sync runs again, as a refresh of that row. So is a row another sync wrote after this one
/// read it: a save writes only the columns that differ from the row as read, which is right only on that row, so a
/// record row's content version is a concurrency token and the save matches no row.
/// </summary>
internal static class RecordReadModelSync
{
    /// <summary>How many times a sync runs before it fails, and leaves its event to the outbox's later delivery.</summary>
    public const int MaxAttempts = 3;

    /// <typeparam name="TRevision">What tells one state of the record from the next.</typeparam>
    /// <param name="db">The projection's context.</param>
    /// <param name="stage">
    /// Reads the record and stages its row (added, refreshed or removed), without saving. Returns the record's
    /// revision as it read it and the row it staged, if any. A null revision ends the sync after the save, with no
    /// second look: the record is not visible to this context and nothing was staged, or it is gone for good (a
    /// link that was removed) and its row's removal was staged.
    /// </param>
    /// <param name="currentRevision">The record's revision now (null when it is not visible, or gone).</param>
    /// <param name="cancellationToken">The projection's token.</param>
    public static async Task RunAsync<TRevision>(
        IApplicationDbContext db,
        Func<CancellationToken, Task<(TRevision? Revision, object? Row)>> stage,
        Func<CancellationToken, Task<TRevision?>> currentRevision,
        CancellationToken cancellationToken)
        where TRevision : struct, IEquatable<TRevision>
    {
        for (var attempt = 1; ; attempt++)
        {
            var (revision, row) = await stage(cancellationToken);
            try
            {
                // Also saves anything the caller staged before it.
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (row is not null && attempt < MaxAttempts)
            {
                // Only a failure of this row is retried: another sync added, wrote or removed it in between. A failure of a
                // row the caller staged (a link), or any other, is the caller's to handle, and is thrown at once.
                if (!await IsThisRowsOwnAsync(db, ex, row, cancellationToken))
                    throw;
                // Forget ours and read the row as it is now.
                db.Detach(row);
                continue;
            }

            if (revision is null)
                return;
            if (Nullable.Equals(await currentRevision(cancellationToken), revision))
                return;
            if (attempt >= MaxAttempts)
            {
                // Still moving after the last attempt: fail, so the event is left to the outbox, whose later delivery
                // writes the record as it stands then, rather than leave this row behind it.
                throw new InvalidOperationException(
                    $"The record changed during each of {MaxAttempts} read-model syncs; its event is left to the outbox.");
            }
            // The record moved on while this sync wrote it: read the row afresh and write the record's newer state.
            if (row is not null)
                db.Detach(row);
        }
    }

    /// <summary>
    /// Whether a failed save failed on the sync's own row, because another sync wrote it first.
    /// <list type="bullet">
    /// <item>An update or a delete that matched no row (the other sync removed it, or wrote it and so gave it another
    /// content version, the row's concurrency token) is reported by EF itself, for the
    /// one command whose count was off, so the entries it names are exact on every provider.</item>
    /// <item>A key conflict (the other sync added the row) is the database's error, and what it names is not: a
    /// provider that sends each command by itself (SQLite) names the failing row, and one that sends the save as a
    /// batch (PostgreSQL) names every row of a batch of more than one command. So the database is asked instead
    /// whether the row this sync was adding is there now.</item>
    /// </list>
    /// </summary>
    private static async Task<bool> IsThisRowsOwnAsync(
        IApplicationDbContext db, DbUpdateException failure, object row, CancellationToken cancellationToken)
    {
        if (failure is DbUpdateConcurrencyException)
            return failure.Entries.Any(entry => ReferenceEquals(entry.Entity, row));
        try
        {
            return await db.AddedRowIsInDatabaseAsync(row, cancellationToken);
        }
        catch (Exception)
        {
            // The question could not be asked (the connection is gone, or the token cancelled): the save's own
            // failure is the one the caller should see.
            return false;
        }
    }
}

/// <summary>
/// What a read-model sync compares to learn that its record moved while it wrote the row: the event counter
/// (<c>Version</c>, one more for every event the record raised) and the content version (a new value for every save
/// of the record's content). Both, because a save can move either without the other: a lock step raises an event and
/// leaves the content version, and a save that changes only what the record keeps in other tables (an incident's
/// charges) moves the content version and raises no event.
/// </summary>
internal readonly record struct RecordRevision(long Version, Guid ContentVersion);

/// <summary>
/// What the row of a record that shows a photo depends on (a name, an arrest): the record (as
/// <see cref="RecordRevision"/>) and the address of the photo its lists show, which comes from its photo links
/// (<c>MugshotPreviews</c>). The photo too, because a photo linked, unlinked or made primary moves neither of the
/// record's versions: of two such changes at once, the sync that read the older photo could otherwise write it over
/// the newer one, find the record unmoved and stop there. Null for a deleted record, which has no row.
/// </summary>
internal readonly record struct PhotoOwnerRevision(long Version, Guid ContentVersion, string? PrimaryMugshotUrl);

/// <summary>
/// Whether a link this context cannot see is gone. A link is removed from its table when it is unlinked, so a link
/// that is in no jurisdiction's rows any more is gone for good (its id is never used again) and its read-model row goes
/// with it. One that exists, but not for this context, is another jurisdiction's: no evidence of anything, and its row
/// is left as it is.
/// </summary>
internal static class LinkPresence
{
    public static async Task<bool> IsGoneAsync<TLink>(IQueryable<TLink> links, Guid linkId, CancellationToken cancellationToken)
        where TLink : AggregateRoot =>
        !await links.IgnoreQueryFilters().AnyAsync(l => l.Id == linkId && !l.IsDeleted, cancellationToken);
}
