using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.ReadModels;

/// <summary>
/// Runs a record's read-model sync until the row it wrote is the record's latest state. A sync reads the record, then
/// writes its row; another save of the record can commit in between, and its own sync can write first, so the slower
/// sync would leave the older state in the row until the outbox's later delivery. So after writing, the record's
/// <c>Version</c> (persisted, one more for every event) is read again: if it has moved since the sync read the record,
/// the sync runs again. A row another sync added first (two first deliveries of one record at once) is detached and the
/// sync runs again, as a refresh of that row.
/// </summary>
internal static class RecordReadModelSync
{
    /// <summary>How many times a sync runs before it fails, and leaves its event to the outbox's later delivery.</summary>
    public const int MaxAttempts = 3;

    /// <param name="db">The projection's context.</param>
    /// <param name="stage">
    /// Reads the record and stages its row (added, refreshed or removed), without saving. Returns the record's
    /// <c>Version</c> it read (null when the record is not visible, and nothing was staged) and the row it staged, if any.
    /// </param>
    /// <param name="currentVersion">The record's <c>Version</c> now (null when it is not visible).</param>
    /// <param name="cancellationToken">The projection's token.</param>
    public static async Task RunAsync(
        IApplicationDbContext db,
        Func<CancellationToken, Task<(long? Version, object? Row)>> stage,
        Func<CancellationToken, Task<long?>> currentVersion,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var (version, row) = await stage(cancellationToken);
            try
            {
                // Also saves what the caller staged before it (a link handler's link row).
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (row is not null && attempt < MaxAttempts
                                                && ex.Entries.Any(entry => ReferenceEquals(entry.Entity, row)))
            {
                // Another sync added or removed the row in between: forget ours and read the row as it is now. Only a
                // failure of this row is retried; one of a row the caller staged (a link) is the caller's to handle.
                // That holds where each command is its own batch (SQLite; SQL Server for a save this small). A
                // provider that batches the save (PostgreSQL) may name every entry of the failed batch, this row
                // included, so a staged row's failure is retried too, at most MaxAttempts times, and then thrown.
                db.Detach(row);
                continue;
            }

            if (version is null)
                return;
            if (await currentVersion(cancellationToken) == version)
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
}
