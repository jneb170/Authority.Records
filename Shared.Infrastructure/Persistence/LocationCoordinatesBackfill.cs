using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Domain.Common;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Reads the coordinate text of locations recorded before the numbers (<see cref="Modules.Records.Domain.Entities.Location.LegacyCoordinatesText"/>;
/// roadmap 1.12, D4, D11) into their latitude and longitude, and flags the text that is not a point
/// (<see cref="Modules.Records.Domain.Entities.Location.CoordinatesUnreadable"/>) for a person to look at. Every save writes the numbers
/// itself, so this only finds what the migration <c>LocationLegacyCoordinatesText</c> copied from the old column: nothing, on a database
/// whose text an earlier version had read, and all of it on one that skipped those versions.
/// </summary>
/// <remarks>
/// <para>
/// Done in C#, not in the migration, so that text is read by the one reader (<see cref="GeoCoordinates.TryReadPoint"/>), on
/// PostgreSQL and on SQLite (the tests) alike. It covers every jurisdiction, and deleted locations too, so one that is restored later
/// has its point.
/// </para>
/// <para>
/// Text it reads as a point is cleared in the same update (Documents/rulings/1.12.md, question 2): left behind, it would be read again
/// after a person had cleared the point, and bring it back with no change row. Text that is not a point stays, and is not read again. It
/// never writes over a point nor takes one away (question 1).
/// </para>
/// <para>
/// Idempotent: each update re-checks that the text is the one it read and that there is still no number, so a second run finds
/// nothing, and what a user saves meanwhile stands. The record gets a new content version and row version: a form opened before is
/// refused as out of date rather than saved over the point, and a save already on its way meets the conflict. Its read-model row is
/// written in the same transaction. It runs in batches (one that fails is written again a location at a time, so a bad row is
/// logged and skipped) and never throws. It writes with <c>ExecuteUpdate</c>, so it raises no domain events, writes no change rows and
/// leaves <c>ModifiedAt</c> alone; a run that changed anything writes one <c>MaintenanceUpdate</c> Integrity row with its counts.
/// </para>
/// <para><see cref="LocationBackfillService"/> runs it in the background once the host has started.</para>
/// </remarks>
public static class LocationCoordinatesBackfill
{
    public const int DefaultBatchSize = 500;

    /// <summary>Runs the backfill in its own scope. Never throws, including when it is cancelled.</summary>
    public static async Task RunAsync(IServiceProvider services, ILogger logger, int batchSize = DefaultBatchSize, CancellationToken cancellationToken = default)
    {
        var result = new LocationCoordinatesBackfillResult();
        try
        {
            using var scope = services.CreateScope();
            await RunAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), result, logger, batchSize, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation(
                "Location coordinates backfill stopped at shutdown. Locations it has not reached keep their text, are on no map, and are read on the next start.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Location coordinates backfill failed. The app carries on; locations without numbers are on no map, and are retried on the next start.");
        }

        // Its batches are saved as it goes, so a run that was stopped or failed says what it changed too.
        if (result.Changed == 0)
            return;
        try
        {
            await Audit.Integrity.AuditIntegrityRows.WriteMaintenanceAsync(services, logger, nameof(LocationCoordinatesBackfill),
                    $"Maintenance: the latitude and longitude of {Locations(result.Filled)} were filled from their coordinate text (roadmap 1.12), " +
                    $"{Locations(result.Unreadable)} whose text is not a point were marked for a person to look at, and the mark or the old text of " +
                    $"{Locations(result.Unmarked)} with nothing left to read was taken off, with set-based updates that write no change rows.",
                    new
                    {
                        job = nameof(LocationCoordinatesBackfill),
                        filled = result.Filled,
                        unreadable = result.Unreadable,
                        unmarked = result.Unmarked,
                        readModelsCopied = result.ReadModelsCopied,
                        skipped = result.Failed,
                    },
                    CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Location coordinates backfill: its audit row, for {Changed} changes, could not be written.", result.Changed);
        }

        static string Locations(int count) => $"{count:N0} {(count == 1 ? "location" : "locations")}";
    }

    /// <summary>Runs the backfill on <paramref name="db"/> and says what it did. Throws only if the database cannot be read at all.</summary>
    public static async Task<LocationCoordinatesBackfillResult> RunAsync(AppDbContext db, ILogger logger, int batchSize, CancellationToken cancellationToken = default)
    {
        var result = new LocationCoordinatesBackfillResult();
        await RunAsync(db, result, logger, batchSize, cancellationToken);
        return result;
    }

    /// <summary>As the one above, counting into <paramref name="result"/> as each batch is saved.</summary>
    private static async Task RunAsync(AppDbContext db, LocationCoordinatesBackfillResult result, ILogger logger, int batchSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);

        result.Unmarked = await ClearSettledAsync(db, cancellationToken);
        await ReadTextAsync(db, result, logger, batchSize, cancellationToken);
        await CopyToReadModelsAsync(db, result, logger, batchSize, cancellationToken);

        if (result.Changed > 0 || result.Failed > 0)
            logger.LogInformation(
                "Location coordinates backfill: {Filled} locations given numbers, {Unreadable} marked unreadable, {Unmarked} with nothing left to read cleared, {ReadModels} read-model rows brought into step; {Failed} skipped.",
                result.Filled, result.Unreadable, result.Unmarked, result.ReadModelsCopied, result.Failed);
    }

    /// <summary>
    /// Takes the mark off the locations with no text left to look at, and the old text off those that have a point. A version of the program
    /// from before this column leaves both behind: it marks a location again for the old text that somebody took away here, and does not know
    /// this column when somebody gives the point there. (Text taken away there is still in this column, so it is read and marked again.) No
    /// new version: a save says nothing of the two, and does the same itself.
    /// </summary>
    private static async Task<int> ClearSettledAsync(AppDbContext db, CancellationToken ct)
    {
        var settled = await db.Locations.IgnoreQueryFilters()
            .Where(l => (l.Latitude != null && l.LegacyCoordinatesText != null)
                        || (l.CoordinatesUnreadable && (l.LegacyCoordinatesText == null || l.LegacyCoordinatesText.Trim() == "")))
            .ExecuteUpdateAsync(s => s
                .SetProperty(l => l.LegacyCoordinatesText, (string?)null)
                .SetProperty(l => l.CoordinatesUnreadable, false), ct);
        // Its row in the read model, only where the record has neither: a row that is merely behind its record is CopyToReadModelsAsync's.
        await db.LocationReadModels.IgnoreQueryFilters()
            .Where(r => (r.CoordinatesUnreadable || r.LegacyCoordinatesText != null)
                        && !db.Locations.IgnoreQueryFilters().Any(l => l.Id == r.Id && (l.CoordinatesUnreadable || l.LegacyCoordinatesText != null)))
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.LegacyCoordinatesText, (string?)null)
                .SetProperty(r => r.CoordinatesUnreadable, false), ct);
        return settled;
    }

    /// <summary>The locations with text and no numbers, until a pass misses none that somebody was saving meanwhile.</summary>
    private static async Task ReadTextAsync(AppDbContext db, LocationCoordinatesBackfillResult result, ILogger logger, int batchSize, CancellationToken ct)
    {
        const int passes = 3;
        for (var pass = 0; pass < passes && await ReadTextOnceAsync(db, result, logger, batchSize, ct); pass++)
        {
        }
    }

    /// <summary>True when a location changed between the read and the write, so that it is still to be read.</summary>
    private static async Task<bool> ReadTextOnceAsync(AppDbContext db, LocationCoordinatesBackfillResult result, ILogger logger, int batchSize, CancellationToken ct)
    {
        var missed = false;
        var after = long.MinValue;
        while (true)
        {
            var rows = await db.Locations.IgnoreQueryFilters().AsNoTracking()
                .Where(l => l.RecordNumber > after && l.Latitude == null && !l.CoordinatesUnreadable
                            && l.LegacyCoordinatesText != null && l.LegacyCoordinatesText.Trim() != "")
                .OrderBy(l => l.RecordNumber)
                .Take(batchSize)
                .Select(l => new Unread(l.Id, l.RecordNumber, l.LegacyCoordinatesText!, l.ContentVersion))
                .ToListAsync(ct);
            if (rows.Count == 0)
                return missed;
            after = rows[^1].RecordNumber;

            await WriteBatchAsync(db, rows, (r, token) => ReadOneAsync(db, r, token), (row, written) =>
            {
                if (!written)
                    missed = true;
                else if (GeoCoordinates.TryReadPoint(row.Text, out _, out _))
                    result.Filled++;
                else
                    result.Unreadable++;
            }, r => r.RecordNumber, result, logger, ct);
        }
    }

    private static async Task<bool> ReadOneAsync(AppDbContext db, Unread row, CancellationToken ct)
    {
        var isPoint = GeoCoordinates.TryReadPoint(row.Text, out var latitude, out var longitude);
        double? lat = isPoint ? latitude : null, lng = isPoint ? longitude : null;
        var source = isPoint ? CoordinateSources.Legacy : null;
        var text = isPoint ? null : row.Text;
        var version = Guid.NewGuid();
        var rowVersion = Guid.NewGuid().ToByteArray();

        var written = await db.Locations.IgnoreQueryFilters()
            .Where(l => l.Id == row.Id && l.ContentVersion == row.ContentVersion && l.LegacyCoordinatesText == row.Text && l.Latitude == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(l => l.Latitude, lat)
                .SetProperty(l => l.Longitude, lng)
                .SetProperty(l => l.CoordinateSource, source)
                .SetProperty(l => l.LegacyCoordinatesText, text)
                .SetProperty(l => l.CoordinatesUnreadable, !isPoint)
                .SetProperty(l => l.ContentVersion, version)
                .SetProperty(l => l.RowVersion, rowVersion), ct);
        if (written == 0)
            return false;

        // Its row, where that is the copy of what was just read. One left behind by a projection keeps its older version, which tells
        // readers so, and is written whole by the location's next event.
        await db.LocationReadModels.IgnoreQueryFilters()
            .Where(r => r.Id == row.Id && r.ContentVersion == row.ContentVersion && r.LegacyCoordinatesText == row.Text)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Latitude, lat)
                .SetProperty(r => r.Longitude, lng)
                .SetProperty(r => r.CoordinateSource, source)
                .SetProperty(r => r.LegacyCoordinatesText, text)
                .SetProperty(r => r.CoordinatesUnreadable, !isPoint)
                .SetProperty(r => r.ContentVersion, version), ct);
        return true;
    }

    /// <summary>
    /// The read-model rows without the point, the mark or the unread text their record has: a row from before row versions, or one that an
    /// older version of the program wrote when it restored a deleted location. The record gets a new version first, as when its text is
    /// read: a save already on its way meets the conflict, and none can take the point away between the check and the copy.
    /// </summary>
    private static async Task CopyToReadModelsAsync(AppDbContext db, LocationCoordinatesBackfillResult result, ILogger logger, int batchSize, CancellationToken ct)
    {
        var after = long.MinValue;
        while (true)
        {
            var rows = await (
                    from r in db.LocationReadModels.IgnoreQueryFilters()
                    join l in db.Locations.IgnoreQueryFilters() on r.Id equals l.Id
                    where l.RecordNumber > after
                          && ((l.Latitude != null && r.Latitude == null)
                              || (l.CoordinatesUnreadable && (!r.CoordinatesUnreadable || r.LegacyCoordinatesText == null)))
                    orderby l.RecordNumber
                    select new Behind(l.Id, l.RecordNumber, l.ContentVersion, l.Latitude, l.Longitude, l.CoordinateSource,
                        l.CoordinateAccuracyMeters, l.GeocodeQuality, l.LegacyCoordinatesText, l.CoordinatesUnreadable))
                .Take(batchSize)
                .ToListAsync(ct);
            if (rows.Count == 0)
                return;
            after = rows[^1].RecordNumber;

            await WriteBatchAsync(db, rows, (row, token) => CopyOneAsync(db, row, token), (_, written) => result.ReadModelsCopied += written ? 1 : 0,
                r => r.RecordNumber, result, logger, ct);
        }
    }

    private static async Task<bool> CopyOneAsync(AppDbContext db, Behind row, CancellationToken ct)
    {
        var version = Guid.NewGuid();
        var rowVersion = Guid.NewGuid().ToByteArray();
        if (await db.Locations.IgnoreQueryFilters()
                .Where(l => l.Id == row.Id && l.ContentVersion == row.ContentVersion)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.ContentVersion, version).SetProperty(l => l.RowVersion, rowVersion), ct) == 0)
            return false;

        await db.LocationReadModels.IgnoreQueryFilters()
            .Where(r => r.Id == row.Id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Latitude, row.Latitude)
                .SetProperty(r => r.Longitude, row.Longitude)
                .SetProperty(r => r.CoordinateSource, row.Source)
                .SetProperty(r => r.CoordinateAccuracyMeters, row.AccuracyMeters)
                .SetProperty(r => r.GeocodeQuality, row.Quality)
                .SetProperty(r => r.LegacyCoordinatesText, row.Text)
                .SetProperty(r => r.CoordinatesUnreadable, row.Unreadable)
                // One that is behind in more than the point keeps its older version, which tells readers so.
                .SetProperty(r => r.ContentVersion, r => r.ContentVersion == row.ContentVersion ? version : r.ContentVersion), ct);
        return true;
    }

    /// <summary>
    /// Writes one batch in a transaction. If it fails it is rolled back and written again a location at a time, each in a transaction of
    /// its own, so one bad row is logged and skipped. Says for each row whether it was written, as soon as that is committed: a run that is
    /// stopped between two has counted the first.
    /// </summary>
    private static async Task WriteBatchAsync<T>(
        AppDbContext db, IReadOnlyList<T> rows, Func<T, CancellationToken, Task<bool>> write, Action<T, bool> saved, Func<T, long> recordNumber,
        LocationCoordinatesBackfillResult result, ILogger logger, CancellationToken ct)
    {
        if (rows.Count == 0)
            return;
        try
        {
            await InTransactionAsync(rows);
            return;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Location coordinates backfill: a batch failed; writing its locations one at a time.");
        }

        foreach (var row in rows)
        {
            try
            {
                await InTransactionAsync([row]);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                result.Failed++;
                logger.LogWarning(ex, "Location coordinates backfill: skipped location {RecordNumber}, which could not be written.", recordNumber(row));
            }
        }

        async Task InTransactionAsync(IReadOnlyList<T> some)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var done = new List<(T, bool)>(some.Count);
            foreach (var row in some)
                done.Add((row, await write(row, ct)));
            await transaction.CommitAsync(ct);
            foreach (var (row, written) in done)
                saved(row, written);
        }
    }

    private sealed record Unread(Guid Id, long RecordNumber, string Text, Guid ContentVersion);

    private sealed record Behind(
        Guid Id, long RecordNumber, Guid ContentVersion, double? Latitude, double? Longitude, string? Source, int? AccuracyMeters, string? Quality, string? Text,
        bool Unreadable);
}

/// <summary>What one run of <see cref="LocationCoordinatesBackfill"/> did.</summary>
public sealed class LocationCoordinatesBackfillResult
{
    /// <summary>Locations whose text was read into numbers.</summary>
    public int Filled { get; set; }

    /// <summary>Locations whose text is not a point, marked this time.</summary>
    public int Unreadable { get; set; }

    /// <summary>Locations with nothing left to read (no text, or a point beside it), whose mark or old text was taken off.</summary>
    public int Unmarked { get; set; }

    /// <summary>Read-model rows brought into step with their record.</summary>
    public int ReadModelsCopied { get; set; }

    /// <summary>Rows that could not be written.</summary>
    public int Failed { get; set; }

    public int Changed => Filled + Unreadable + Unmarked + ReadModelsCopied;
}
