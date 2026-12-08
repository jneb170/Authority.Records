using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Domain.Common;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Step 3 of the time-handling plan (#134, <c>Documents/time-handling-decision.md</c>): fills the UTC, offset and
/// zone columns that step 2 added, on incidents, arrests and citations saved before they existed, then copies them
/// onto the read models. Writers fill the columns themselves from then on, so this only finds old rows.
/// </summary>
/// <remarks>
/// <para>
/// Done in C#, not SQL, so it runs the same on PostgreSQL and on SQLite (the tests), which has no time-zone functions.
/// Each row is read in its agency's <b>current</b> <see cref="ConfigurationKeys.TimeZoneId"/> (the only
/// zone known for it), which the record then keeps as its own. An arrest or citation time in the hour repeated when
/// daylight saving ends takes the standard offset, as the existing readers assume, and is logged; one in the
/// spring-forward gap is moved forward, as they do, and is logged. A midnight arrest or citation time is flagged
/// "time unknown" (<see cref="RecordTimeZone.IsTimeNotEntered"/>); its value is kept.
/// </para>
/// <para>
/// Idempotent: it only touches rows whose new columns are empty, and each update re-checks that they still are and
/// that the time it read is unchanged, so a second run finds nothing, a record a user saves meanwhile keeps what its
/// writer wrote, and two instances can run it at once. A row whose own zone this host does not know is skipped and
/// logged, not read in another zone. It runs in batches, one transaction each (if a batch fails it is written again row by row, so one bad
/// row is logged and skipped), and never throws. It writes with <c>ExecuteUpdate</c>, so it raises no domain events,
/// writes no change rows and leaves <c>ModifiedAt</c> alone: filling a derived column is not an edit. A run that changed
/// anything writes one <c>MaintenanceUpdate</c> Integrity row naming the job and its counts (roadmap 1.4 PR 5d).
/// </para>
/// <para>
/// <see cref="RecordTimeBackfillService"/> runs it in the background once the host has started, so a large database
/// does not hold up startup or the deploy's health check.
/// </para>
/// </remarks>
public static class RecordTimeBackfill
{
    public const int DefaultBatchSize = 500;

    /// <summary>Runs the backfill in its own scope. Never throws, including when it is cancelled.</summary>
    public static async Task RunAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken = default)
    {
        try
        {
            RecordTimeBackfillResult result;
            using (var scope = services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                result = await RunAsync(db, logger, DefaultBatchSize, cancellationToken);
            }

            // ExecuteUpdate writes no change rows: one Integrity row names the job and the count (roadmap 1.4 PR 5d).
            if (result.Changed > 0)
            {
                // The records themselves, not their read-model copies, which the payload counts apart.
                var records = result.Incidents.Filled + result.Arrests.Filled + result.Citations.Filled;
                var readModels = result.IncidentReadModels.Filled + result.ArrestReadModels.Filled + result.CitationReadModels.Filled;
                await Audit.Integrity.AuditIntegrityRows.WriteMaintenanceAsync(services, logger, nameof(RecordTimeBackfill),
                    $"Maintenance: the UTC, offset and zone of {records:N0} record time{(records == 1 ? " was" : "s were")} filled from the old local-time columns (#134), and of {readModels:N0} read-model {(readModels == 1 ? "row" : "rows")}, with set-based updates that write no change rows.",
                    new
                    {
                        job = nameof(RecordTimeBackfill),
                        incidents = result.Incidents.Filled,
                        arrests = result.Arrests.Filled,
                        citations = result.Citations.Filled,
                        readModels,
                        skipped = result.Failed,
                    },
                    cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation(
                "Record time backfill (#134) stopped at shutdown. Rows it has not reached are read from the old columns " +
                "in the agency's zone, and are filled on the next start.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Record time backfill (#134) failed. The app carries on; records without UTC, offset or zone " +
                "columns are read from the old columns in the agency's zone, and are retried on the next start.");
        }
    }

    /// <summary>Runs the backfill on <paramref name="db"/> and says what it did. Throws only if the database cannot be read at all.</summary>
    public static async Task<RecordTimeBackfillResult> RunAsync(AppDbContext db, ILogger logger, int batchSize, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);

        var zones = await LoadAgencyZonesAsync(db, cancellationToken);
        var result = new RecordTimeBackfillResult
        {
            Incidents = await BackfillIncidentsAsync(db, zones, logger, batchSize, cancellationToken),
            Arrests = await BackfillArrestsAsync(db, zones, logger, batchSize, cancellationToken),
            Citations = await BackfillCitationsAsync(db, zones, logger, batchSize, cancellationToken),
            IncidentReadModels = await CopyIncidentReadModelsAsync(db, logger, batchSize, cancellationToken),
            ArrestReadModels = await CopyArrestReadModelsAsync(db, logger, batchSize, cancellationToken),
            CitationReadModels = await CopyCitationReadModelsAsync(db, logger, batchSize, cancellationToken),
        };

        if (result.Changed > 0 || result.Failed > 0)
        {
            logger.LogInformation(
                "Record time backfill (#134): filled {Incidents} incidents, {Arrests} arrests, {Citations} citations " +
                "({Ambiguous} ambiguous and {Nonexistent} nonexistent local times read as the old code read them), and " +
                "{ReadModels} read-model rows; {Failed} rows skipped.",
                result.Incidents.Filled, result.Arrests.Filled, result.Citations.Filled,
                result.Arrests.Ambiguous + result.Citations.Ambiguous,
                result.Arrests.Nonexistent + result.Citations.Nonexistent,
                result.IncidentReadModels.Filled + result.ArrestReadModels.Filled + result.CitationReadModels.Filled,
                result.Failed);
        }

        return result;
    }

    // ------------------------------------------------------------------
    // Aggregates
    // ------------------------------------------------------------------

    private static async Task<RecordTimeBackfillCount> BackfillIncidentsAsync(
        AppDbContext db, AgencyZones zones, ILogger logger, int batchSize, CancellationToken ct)
    {
        var count = new RecordTimeBackfillCount();
        var after = long.MinValue;

        while (true)
        {
            var rows = await db.Incidents.IgnoreQueryFilters().AsNoTracking()
                .Where(i => i.RecordNumber > after
                            && (i.TimeZoneId == null || (i.OccurredOn != null && i.OccurredOnOffsetMinutes == null)))
                .OrderBy(i => i.RecordNumber)
                .Take(batchSize)
                .Select(i => new { i.Id, i.RecordNumber, i.AgencyId, i.OccurredOn, i.TimeZoneId })
                .ToListAsync(ct);
            if (rows.Count == 0)
                return count;
            after = rows[^1].RecordNumber;

            var updates = new List<Func<Task<int>>>();
            foreach (var row in rows)
            {
                try
                {
                    if (!TryRecordZone(row.TimeZoneId, zones, row.AgencyId, out var zone))
                    {
                        SkipUnknownZone("incident", row.RecordNumber, row.Id, row.TimeZoneId, logger, count);
                        continue;
                    }

                    var zoneId = row.TimeZoneId ?? AgencyTimeZone.IanaId(zone);
                    short? offset = row.OccurredOn is { } occurred ? AgencyLocalTime.FromUtc(occurred, zone).OffsetMinutes : null;

                    var id = row.Id;
                    var occurredOn = row.OccurredOn;
                    updates.Add(() => db.Incidents.IgnoreQueryFilters()
                        .Where(i => i.Id == id && i.OccurredOn == occurredOn
                                    && (i.TimeZoneId == null || (i.OccurredOn != null && i.OccurredOnOffsetMinutes == null)))
                        .ExecuteUpdateAsync(s => s
                            .SetProperty(i => i.TimeZoneId, zoneId)
                            .SetProperty(i => i.OccurredOnOffsetMinutes, offset), ct));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    count.Failed++;
                    logger.LogWarning(ex, "Record time backfill: skipped incident {RecordNumber} ({IncidentId}).", row.RecordNumber, row.Id);
                }
            }

            count.Filled += await WriteBatchAsync(db, updates, "incident", logger, count, ct);
        }
    }

    private static async Task<RecordTimeBackfillCount> BackfillArrestsAsync(
        AppDbContext db, AgencyZones zones, ILogger logger, int batchSize, CancellationToken ct)
    {
        var count = new RecordTimeBackfillCount();
        var after = long.MinValue;

        while (true)
        {
            var rows = await db.Arrests.IgnoreQueryFilters().AsNoTracking()
                .Where(a => a.RecordNumber > after && (a.ArrestedAtUtc == null || a.TimeZoneId == null))
                .OrderBy(a => a.RecordNumber)
                .Take(batchSize)
                .Select(a => new { a.Id, a.RecordNumber, a.AgencyId, a.ArrestedAt, a.TimeZoneId })
                .ToListAsync(ct);
            if (rows.Count == 0)
                return count;
            after = rows[^1].RecordNumber;

            var updates = new List<Func<Task<int>>>();
            foreach (var row in rows)
            {
                try
                {
                    if (!TryRecordZone(row.TimeZoneId, zones, row.AgencyId, out var zone))
                    {
                        SkipUnknownZone("arrest", row.RecordNumber, row.Id, row.TimeZoneId, logger, count);
                        continue;
                    }

                    var time = AgencyLocalTime.FromLocal(row.ArrestedAt, zone);
                    NoteReading(time, "arrest", row.RecordNumber, row.Id, row.ArrestedAt, logger, count);

                    var zoneId = row.TimeZoneId ?? time.TimeZoneId;
                    var unknown = RecordTimeZone.IsTimeNotEntered(row.ArrestedAt);
                    var id = row.Id;
                    var arrestedAt = row.ArrestedAt;
                    updates.Add(() => db.Arrests.IgnoreQueryFilters()
                        .Where(a => a.Id == id && a.ArrestedAt == arrestedAt && (a.ArrestedAtUtc == null || a.TimeZoneId == null))
                        .ExecuteUpdateAsync(s => s
                            .SetProperty(a => a.ArrestedAtUtc, time.Utc)
                            .SetProperty(a => a.ArrestedAtOffsetMinutes, time.OffsetMinutes)
                            .SetProperty(a => a.TimeZoneId, zoneId)
                            .SetProperty(a => a.ArrestedAtTimeUnknown, unknown), ct));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    count.Failed++;
                    logger.LogWarning(ex, "Record time backfill: skipped arrest {RecordNumber} ({ArrestId}).", row.RecordNumber, row.Id);
                }
            }

            count.Filled += await WriteBatchAsync(db, updates, "arrest", logger, count, ct);
        }
    }

    private static async Task<RecordTimeBackfillCount> BackfillCitationsAsync(
        AppDbContext db, AgencyZones zones, ILogger logger, int batchSize, CancellationToken ct)
    {
        var count = new RecordTimeBackfillCount();
        var after = long.MinValue;

        while (true)
        {
            var rows = await db.Citations.IgnoreQueryFilters().AsNoTracking()
                .Where(c => c.RecordNumber > after
                            && (c.IssuedAtUtc == null || c.TimeZoneId == null || c.CourtAppearanceTimeZoneId == null))
                .OrderBy(c => c.RecordNumber)
                .Take(batchSize)
                .Select(c => new { c.Id, c.RecordNumber, c.AgencyId, c.IssueDate, c.TimeZoneId, c.CourtAppearanceTimeZoneId })
                .ToListAsync(ct);
            if (rows.Count == 0)
                return count;
            after = rows[^1].RecordNumber;

            var updates = new List<Func<Task<int>>>();
            foreach (var row in rows)
            {
                try
                {
                    if (!TryRecordZone(row.TimeZoneId, zones, row.AgencyId, out var zone))
                    {
                        SkipUnknownZone("citation", row.RecordNumber, row.Id, row.TimeZoneId, logger, count);
                        continue;
                    }

                    var time = AgencyLocalTime.FromLocal(row.IssueDate, zone);
                    NoteReading(time, "citation", row.RecordNumber, row.Id, row.IssueDate, logger, count);

                    var zoneId = row.TimeZoneId ?? time.TimeZoneId;
                    var courtZoneId = row.CourtAppearanceTimeZoneId ?? zoneId;
                    var unknown = RecordTimeZone.IsTimeNotEntered(row.IssueDate);
                    var id = row.Id;
                    var issueDate = row.IssueDate;
                    updates.Add(() => db.Citations.IgnoreQueryFilters()
                        .Where(c => c.Id == id && c.IssueDate == issueDate
                                    && (c.IssuedAtUtc == null || c.TimeZoneId == null || c.CourtAppearanceTimeZoneId == null))
                        .ExecuteUpdateAsync(s => s
                            .SetProperty(c => c.IssuedAtUtc, time.Utc)
                            .SetProperty(c => c.IssuedAtOffsetMinutes, time.OffsetMinutes)
                            .SetProperty(c => c.TimeZoneId, zoneId)
                            .SetProperty(c => c.CourtAppearanceTimeZoneId, courtZoneId)
                            .SetProperty(c => c.IssuedAtTimeUnknown, unknown), ct));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    count.Failed++;
                    logger.LogWarning(ex, "Record time backfill: skipped citation {RecordNumber} ({CitationId}).", row.RecordNumber, row.Id);
                }
            }

            count.Filled += await WriteBatchAsync(db, updates, "citation", logger, count, ct);
        }
    }

    /// <summary>
    /// The zone to read a row in: its own, or its agency's when it has none. False when its own is a zone this host
    /// does not know: reading it in another zone would pair the instant with a zone it was not computed in.
    /// </summary>
    private static bool TryRecordZone(string? recordTimeZoneId, AgencyZones zones, Guid agencyId, out TimeZoneInfo zone)
    {
        if (string.IsNullOrWhiteSpace(recordTimeZoneId))
        {
            zone = zones.For(agencyId);
            return true;
        }

        return AgencyTimeZone.TryFind(recordTimeZoneId, out zone);
    }

    private static void SkipUnknownZone(string kind, long recordNumber, Guid id, string? zoneId, ILogger logger, RecordTimeBackfillCount count)
    {
        count.Failed++;
        logger.LogWarning(
            "Record time backfill: skipped {Kind} {RecordNumber} ({Id}): its zone {Zone} is not known on this host, so its " +
            "time columns are left empty rather than computed in another zone.",
            kind, recordNumber, id, zoneId);
    }

    private static void NoteReading(
        AgencyLocalTime time, string kind, long recordNumber, Guid id, DateTime local, ILogger logger, RecordTimeBackfillCount count)
    {
        switch (time.Reading)
        {
            case LocalTimeReading.Ambiguous:
                count.Ambiguous++;
                logger.LogWarning(
                    "Record time backfill: {Kind} {RecordNumber} ({Id}) at {Local:yyyy-MM-dd HH:mm} happens twice in {Zone}; " +
                    "stored the standard offset ({OffsetMinutes} minutes), as the old code read it.",
                    kind, recordNumber, id, local, time.TimeZoneId, time.OffsetMinutes);
                break;
            case LocalTimeReading.Nonexistent:
                count.Nonexistent++;
                logger.LogWarning(
                    "Record time backfill: {Kind} {RecordNumber} ({Id}) at {Local:yyyy-MM-dd HH:mm} does not exist in {Zone}; " +
                    "stored {Stored:yyyy-MM-dd HH:mm}, after the daylight-saving gap, as the old code read it.",
                    kind, recordNumber, id, local, time.TimeZoneId, time.Local);
                break;
        }
    }

    // ------------------------------------------------------------------
    // Read models: copy the aggregate's columns
    // ------------------------------------------------------------------

    private static async Task<RecordTimeBackfillCount> CopyIncidentReadModelsAsync(AppDbContext db, ILogger logger, int batchSize, CancellationToken ct)
    {
        var count = new RecordTimeBackfillCount();
        var after = long.MinValue;
        while (true)
        {
            var rows = await (
                    from rm in db.IncidentReadModels.IgnoreQueryFilters()
                    join i in db.Incidents.IgnoreQueryFilters() on rm.Id equals i.Id
                    where i.RecordNumber > after && rm.TimeZoneId == null && i.TimeZoneId != null
                    orderby i.RecordNumber
                    select new { rm.Id, i.RecordNumber, i.OccurredOnOffsetMinutes, i.TimeZoneId })
                .Take(batchSize)
                .ToListAsync(ct);
            if (rows.Count == 0)
                return count;
            after = rows[^1].RecordNumber;

            var updates = rows.Select(row => (Func<Task<int>>)(() => db.IncidentReadModels.IgnoreQueryFilters()
                .Where(rm => rm.Id == row.Id && rm.TimeZoneId == null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(rm => rm.OccurredOnOffsetMinutes, row.OccurredOnOffsetMinutes)
                    .SetProperty(rm => rm.TimeZoneId, row.TimeZoneId), ct))).ToList();

            count.Filled += await WriteBatchAsync(db, updates, "incident read model", logger, count, ct);
        }
    }

    private static async Task<RecordTimeBackfillCount> CopyArrestReadModelsAsync(AppDbContext db, ILogger logger, int batchSize, CancellationToken ct)
    {
        var count = new RecordTimeBackfillCount();
        var after = long.MinValue;
        while (true)
        {
            var rows = await (
                    from rm in db.ArrestReadModels.IgnoreQueryFilters()
                    join a in db.Arrests.IgnoreQueryFilters() on rm.Id equals a.Id
                    where a.RecordNumber > after
                          && (rm.TimeZoneId == null || rm.ArrestedAtUtc == null) && a.TimeZoneId != null && a.ArrestedAtUtc != null
                    orderby a.RecordNumber
                    select new { rm.Id, a.RecordNumber, a.ArrestedAtUtc, a.ArrestedAtOffsetMinutes, a.TimeZoneId, a.ArrestedAtTimeUnknown })
                .Take(batchSize)
                .ToListAsync(ct);
            if (rows.Count == 0)
                return count;
            after = rows[^1].RecordNumber;

            var updates = rows.Select(row => (Func<Task<int>>)(() => db.ArrestReadModels.IgnoreQueryFilters()
                .Where(rm => rm.Id == row.Id && (rm.TimeZoneId == null || rm.ArrestedAtUtc == null))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(rm => rm.ArrestedAtUtc, row.ArrestedAtUtc)
                    .SetProperty(rm => rm.ArrestedAtOffsetMinutes, row.ArrestedAtOffsetMinutes)
                    .SetProperty(rm => rm.TimeZoneId, row.TimeZoneId)
                    .SetProperty(rm => rm.ArrestedAtTimeUnknown, row.ArrestedAtTimeUnknown), ct))).ToList();

            count.Filled += await WriteBatchAsync(db, updates, "arrest read model", logger, count, ct);
        }
    }

    private static async Task<RecordTimeBackfillCount> CopyCitationReadModelsAsync(AppDbContext db, ILogger logger, int batchSize, CancellationToken ct)
    {
        var count = new RecordTimeBackfillCount();
        var after = long.MinValue;
        while (true)
        {
            var rows = await (
                    from rm in db.CitationReadModels.IgnoreQueryFilters()
                    join c in db.Citations.IgnoreQueryFilters() on rm.Id equals c.Id
                    where c.RecordNumber > after
                          && (rm.TimeZoneId == null || rm.IssuedAtUtc == null || rm.CourtAppearanceTimeZoneId == null)
                          && c.TimeZoneId != null && c.IssuedAtUtc != null && c.CourtAppearanceTimeZoneId != null
                    orderby c.RecordNumber
                    select new { rm.Id, c.RecordNumber, c.IssuedAtUtc, c.IssuedAtOffsetMinutes, c.TimeZoneId, c.CourtAppearanceTimeZoneId, c.IssuedAtTimeUnknown })
                .Take(batchSize)
                .ToListAsync(ct);
            if (rows.Count == 0)
                return count;
            after = rows[^1].RecordNumber;

            var updates = rows.Select(row => (Func<Task<int>>)(() => db.CitationReadModels.IgnoreQueryFilters()
                .Where(rm => rm.Id == row.Id && (rm.TimeZoneId == null || rm.IssuedAtUtc == null || rm.CourtAppearanceTimeZoneId == null))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(rm => rm.IssuedAtUtc, row.IssuedAtUtc)
                    .SetProperty(rm => rm.IssuedAtOffsetMinutes, row.IssuedAtOffsetMinutes)
                    .SetProperty(rm => rm.TimeZoneId, row.TimeZoneId)
                    .SetProperty(rm => rm.CourtAppearanceTimeZoneId, row.CourtAppearanceTimeZoneId)
                    .SetProperty(rm => rm.IssuedAtTimeUnknown, row.IssuedAtTimeUnknown), ct))).ToList();

            count.Filled += await WriteBatchAsync(db, updates, "citation read model", logger, count, ct);
        }
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    /// <summary>
    /// Writes one batch in a transaction, so SQLite commits once per batch rather than once per row. If the batch
    /// fails it is rolled back and written again row by row, so one bad row is logged and skipped and the rest are
    /// written. Returns the number of rows written.
    /// </summary>
    private static async Task<int> WriteBatchAsync(
        AppDbContext db, IReadOnlyList<Func<Task<int>>> updates, string kind, ILogger logger, RecordTimeBackfillCount count, CancellationToken ct)
    {
        if (updates.Count == 0)
            return 0;

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var written = 0;
            foreach (var update in updates)
                written += await update();
            await transaction.CommitAsync(ct);
            return written;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Record time backfill: a batch of {Kind} rows failed; writing them one at a time.", kind);
        }

        var one = 0;
        foreach (var update in updates)
        {
            try
            {
                one += await update();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                count.Failed++;
                logger.LogWarning(ex, "Record time backfill: skipped a {Kind} row that could not be written.", kind);
            }
        }

        return one;
    }

    private static async Task<AgencyZones> LoadAgencyZonesAsync(AppDbContext db, CancellationToken ct)
    {
        var settings = await db.AgencyConfigurations.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.Key == ConfigurationKeys.TimeZoneId && !c.IsDeleted)
            .Select(c => new { c.AgencyId, c.Value })
            .ToListAsync(ct);

        return new AgencyZones(settings
            .GroupBy(s => s.AgencyId)
            .ToDictionary(g => g.Key, g => AgencyTimeZone.FromConfigValue(g.First().Value)));
    }

    /// <summary>Each agency's current zone, with the default for an agency that has none set.</summary>
    private sealed class AgencyZones(Dictionary<Guid, TimeZoneInfo> byAgency)
    {
        private readonly TimeZoneInfo _default = AgencyTimeZone.FromConfigValue(null);

        public TimeZoneInfo For(Guid agencyId) => byAgency.GetValueOrDefault(agencyId, _default);
    }
}

/// <summary>What one run of <see cref="RecordTimeBackfill"/> did, per table.</summary>
public sealed class RecordTimeBackfillResult
{
    public RecordTimeBackfillCount Incidents { get; init; } = new();
    public RecordTimeBackfillCount Arrests { get; init; } = new();
    public RecordTimeBackfillCount Citations { get; init; } = new();
    public RecordTimeBackfillCount IncidentReadModels { get; init; } = new();
    public RecordTimeBackfillCount ArrestReadModels { get; init; } = new();
    public RecordTimeBackfillCount CitationReadModels { get; init; } = new();

    private IEnumerable<RecordTimeBackfillCount> All => [Incidents, Arrests, Citations, IncidentReadModels, ArrestReadModels, CitationReadModels];

    /// <summary>Rows written across every table.</summary>
    public int Changed => All.Sum(c => c.Filled);

    /// <summary>Rows skipped across every table.</summary>
    public int Failed => All.Sum(c => c.Failed);
}

public sealed class RecordTimeBackfillCount
{
    public int Filled { get; set; }
    public int Failed { get; set; }
    public int Ambiguous { get; set; }
    public int Nonexistent { get; set; }
}
