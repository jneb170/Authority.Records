using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Locations;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Brings the match keys of every location (roadmap 1.12, D31; <see cref="LocationMatchKeyBuilder"/>) into step with what the
/// location holds: the ones recorded before the keys, the ones a version of the program from before them has saved since, and the
/// ones whose direction or street type an administrator has given another value. Every save writes its own keys.
/// </summary>
/// <remarks>
/// <para>
/// It works the keys out again for all locations at every start and writes only the ones that differ, because nothing on a row says
/// that an older version changed it. It covers every jurisdiction, and deleted locations too, so one that is restored has its keys.
/// </para>
/// <para>
/// A place name is found by its row, and a location not saved since the rows came has its first name in
/// <see cref="Location.CommonPlaceName"/> alone. So this writes that row, and puts one right whose column an older version changed.
/// Every reader takes the first name from the column (<see cref="LocationPlaceName.List"/>), so no answer changes.
/// </para>
/// <para>
/// Each write re-checks that the location is at the version it was read at, so what a user saves meanwhile stands. The location gets
/// a new row version, which makes a save already on its way meet the conflict, and keeps its content version, because nothing a form
/// shows has changed. Its row in the read model is written in the same transaction, with the keys of what that row says: one from
/// before row versions, or left behind the record, is found by what it shows. As the other fills, it runs in batches, never
/// throws, raises no domain events, writes no change rows and leaves <c>ModifiedAt</c> alone; a run that changed anything writes one
/// <c>MaintenanceUpdate</c> Integrity row with its counts. Until it has run, a location without keys is found by its text.
/// </para>
/// <para><see cref="LocationBackfillService"/> runs it in the background once the host has started.</para>
/// </remarks>
public static class LocationMatchKeysBackfill
{
    public const int DefaultBatchSize = 500;

    /// <summary>Runs the fill in its own scope. Never throws, including when it is cancelled.</summary>
    public static async Task RunAsync(IServiceProvider services, ILogger logger, int batchSize = DefaultBatchSize, CancellationToken cancellationToken = default)
    {
        var result = new LocationMatchKeysBackfillResult();
        try
        {
            using var scope = services.CreateScope();
            await RunAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), result, logger, batchSize, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation(
                "Location match keys backfill stopped at shutdown. Locations it has not reached are found by their text, and get their keys on the next start.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Location match keys backfill failed. The app carries on; locations without keys are found by their text, and are retried on the next start.");
        }

        // Its batches are saved as it goes, so a run that was stopped or failed says what it changed too.
        if (result.Written == 0)
            return;
        try
        {
            await Audit.Integrity.AuditIntegrityRows.WriteMaintenanceAsync(services, logger, nameof(LocationMatchKeysBackfill),
                $"Maintenance: the search keys of {result.Written:N0} {(result.Written == 1 ? "location" : "locations")} were worked out again from " +
                "the address and place names recorded (roadmap 1.12), with updates that write no change rows.",
                new
                {
                    job = nameof(LocationMatchKeysBackfill),
                    written = result.Written,
                    placeNames = result.PlaceNames,
                    skipped = result.Failed,
                },
                CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Location match keys backfill: its audit row, for {Written} locations, could not be written.", result.Written);
        }
    }

    /// <summary>Runs the fill on <paramref name="db"/> and says what it did. Throws only if the database cannot be read at all.</summary>
    public static async Task<LocationMatchKeysBackfillResult> RunAsync(AppDbContext db, ILogger logger, int batchSize, CancellationToken cancellationToken = default)
    {
        var result = new LocationMatchKeysBackfillResult();
        await RunAsync(db, result, logger, batchSize, cancellationToken);
        return result;
    }

    private static async Task RunAsync(AppDbContext db, LocationMatchKeysBackfillResult result, ILogger logger, int batchSize, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);

        // Every agency's items, in use or not: a location keeps the one it was given.
        var values = await db.PicklistItems.IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.PicklistType == PicklistTypes.Direction || p.PicklistType == PicklistTypes.StreetType)
            .ToDictionaryAsync(p => p.Id, p => p.Value, ct);

        var after = long.MinValue;
        while (true)
        {
            var rows = await ReadAsync(db, after, batchSize, ct);
            if (rows.Count == 0)
                break;
            after = rows[^1].RecordNumber;
            await WriteBatchAsync(db, rows.Select(r => Work.Of(r, values)).Where(w => w.IsNeeded).ToList(), result, logger, ct);
        }

        if (result.Written > 0 || result.Failed > 0)
            logger.LogInformation(
                "Location match keys backfill: {Written} locations given their keys, {PlaceNames} first place names written as rows; {Failed} skipped.",
                result.Written, result.PlaceNames, result.Failed);
    }

    /// <summary>The next locations in record number order, each with its names' rows and the keys its read-model row has.</summary>
    private static async Task<List<Row>> ReadAsync(AppDbContext db, long after, int batchSize, CancellationToken ct)
    {
        var locations = await db.Locations.IgnoreQueryFilters().AsNoTracking()
            .Where(l => l.RecordNumber > after)
            .OrderBy(l => l.RecordNumber)
            .Take(batchSize)
            .Select(l => new Row(
                l.Id, l.RecordNumber, l.JurisdictionId, l.ContentVersion, l.CommonPlaceName,
                new LocationKeyParts(l.StreetNumber, l.PreDirectionId, l.StreetAddress, l.StreetTypeId, l.PostDirectionId,
                    l.CrossPreDirectionId, l.CrossStreetName, l.CrossStreetTypeId, l.CrossPostDirectionId, l.City, l.AptSuite, Array.Empty<string>()),
                l.StreetNumberValue, l.StreetKey, l.CrossStreetKey, l.CityKey, l.UnitKey))
            .ToListAsync(ct);
        if (locations.Count == 0)
            return locations;

        var ids = locations.Select(l => l.Id).ToList();
        var names = (await db.LocationPlaceNames.IgnoreQueryFilters().AsNoTracking()
                .Where(n => ids.Contains(n.LocationId))
                .OrderBy(n => n.SortOrder)
                .Select(n => new { n.LocationId, Name = new NameRow(n.Id, n.SortOrder, n.Name, n.NameKey) })
                .ToListAsync(ct))
            .ToLookup(n => n.LocationId, n => n.Name);
        var copies = await db.LocationReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(r => ids.Contains(r.Id))
            .Select(r => new
            {
                r.Id,
                Copy = new CopyRow(
                    r.ContentVersion,
                    new LocationKeyParts(r.StreetNumber, r.PreDirectionId, r.StreetAddress, r.StreetTypeId, r.PostDirectionId,
                        r.CrossPreDirectionId, r.CrossStreetName, r.CrossStreetTypeId, r.CrossPostDirectionId, null, null, Array.Empty<string>()),
                    r.StreetNumberValue, r.StreetKey, r.CrossStreetKey),
            })
            .ToDictionaryAsync(r => r.Id, r => r.Copy, ct);
        foreach (var location in locations)
        {
            location.Names = [.. names[location.Id]];
            location.Copy = copies.GetValueOrDefault(location.Id);
        }
        return locations;
    }

    /// <summary>Writes one location's keys; false when it was saved since it was read, which wrote its own.</summary>
    private static async Task<bool> WriteAsync(AppDbContext db, Work work, CancellationToken ct)
    {
        var (row, keys) = (work.Row, work.Keys);
        var rowVersion = Guid.NewGuid().ToByteArray();
        if (await db.Locations.IgnoreQueryFilters()
                .Where(l => l.Id == row.Id && l.ContentVersion == row.ContentVersion)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(l => l.StreetNumberValue, keys.StreetNumberValue)
                    .SetProperty(l => l.StreetKey, keys.StreetKey)
                    .SetProperty(l => l.CrossStreetKey, keys.CrossStreetKey)
                    .SetProperty(l => l.CityKey, keys.CityKey)
                    .SetProperty(l => l.UnitKey, keys.UnitKey)
                    .SetProperty(l => l.RowVersion, rowVersion), ct) == 0)
            return false;

        // The names, behind the location's row that this transaction now holds.
        if (work.RemovesFirst)
            await db.LocationPlaceNames.IgnoreQueryFilters().Where(n => n.LocationId == row.Id && n.SortOrder == 0).ExecuteDeleteAsync(ct);
        foreach (var name in work.Names)
        {
            var written = await db.LocationPlaceNames.IgnoreQueryFilters()
                .Where(n => n.LocationId == row.Id && n.SortOrder == name.SortOrder)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.Name, name.Name).SetProperty(n => n.NameKey, name.Key), ct);
            if (written > 0)
                continue;
            var first = new LocationPlaceName(row.Id, row.JurisdictionId, name.Name, name.SortOrder);
            first.SetKey(name.Key);
            db.LocationPlaceNames.Add(first);
            await db.SaveChangesAsync(ct);
        }

        // Its row, unless an event has written it since. It keeps its version, which says whether it is behind the record.
        if (row.Copy is { } copy && work.CopyKeys is { } shown)
            await db.LocationReadModels.IgnoreQueryFilters()
                .Where(r => r.Id == row.Id && r.ContentVersion == copy.ContentVersion)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.StreetNumberValue, shown.StreetNumberValue)
                    .SetProperty(r => r.StreetKey, shown.StreetKey)
                    .SetProperty(r => r.CrossStreetKey, shown.CrossStreetKey), ct);
        return true;
    }

    /// <summary>
    /// Writes one batch in a transaction. If it fails it is rolled back and written again a location at a time, so one bad row is
    /// logged and skipped.
    /// </summary>
    private static async Task WriteBatchAsync(
        AppDbContext db, IReadOnlyList<Work> batch, LocationMatchKeysBackfillResult result, ILogger logger, CancellationToken ct)
    {
        if (batch.Count == 0)
            return;
        try
        {
            await InTransactionAsync(batch);
            return;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Location match keys backfill: a batch failed; writing its locations one at a time.");
        }

        foreach (var work in batch)
        {
            try
            {
                await InTransactionAsync([work]);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                result.Failed++;
                logger.LogWarning(ex, "Location match keys backfill: skipped location {RecordNumber}, which could not be written.", work.Row.RecordNumber);
            }
        }

        async Task InTransactionAsync(IReadOnlyList<Work> some)
        {
            try
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                var done = new List<Work>(some.Count);
                foreach (var work in some)
                    if (await WriteAsync(db, work, ct))
                        done.Add(work);
                await transaction.CommitAsync(ct);
                result.Written += done.Count;
                result.PlaceNames += done.Count(w => w.WritesFirst);
            }
            finally
            {
                // A name that was added is no longer of interest, and one that failed must not be tried again with the next.
                db.ChangeTracker.Clear();
            }
        }
    }

    /// <summary>A location as it was read.</summary>
    private sealed record Row(
        Guid Id, long RecordNumber, Guid JurisdictionId, Guid ContentVersion, string? CommonPlaceName, LocationKeyParts Parts,
        int? StreetNumberValue, string? StreetKey, string? CrossStreetKey, string? CityKey, string? UnitKey)
    {
        public IReadOnlyList<NameRow> Names { get; set; } = [];

        /// <summary>Null for a deleted location, which has no read-model row.</summary>
        public CopyRow? Copy { get; set; }
    }

    private sealed record NameRow(Guid Id, int SortOrder, string Name, string? Key);

    private sealed record CopyRow(Guid ContentVersion, LocationKeyParts Parts, int? StreetNumberValue, string? StreetKey, string? CrossStreetKey);

    /// <summary>What a location's keys are to be, and which of its rows are not so yet.</summary>
    /// <param name="CopyKeys">Those of what its read-model row says; null without one.</param>
    /// <param name="Names">The names whose row is missing or differs.</param>
    /// <param name="RemovesFirst">Its first name was cleared by a version that knows only the column.</param>
    private sealed record Work(Row Row, LocationMatchKeys Keys, LocationMatchKeys? CopyKeys, IReadOnlyList<NameRow> Names, bool RemovesFirst, bool IsNeeded)
    {
        /// <summary>Whether the first name's row is made or put right, beyond its key.</summary>
        public bool WritesFirst => Names.Any(n => n.SortOrder == 0 && Row.Names.FirstOrDefault(r => r.SortOrder == 0)?.Name != n.Name);

        public static Work Of(Row row, IReadOnlyDictionary<Guid, string> values)
        {
            var first = string.IsNullOrWhiteSpace(row.CommonPlaceName) ? null : row.CommonPlaceName;
            var names = row.Names.Where(n => n.SortOrder > 0).Select(n => n with { Key = LocationMatchKeyBuilder.Text(n.Name) }).ToList();
            if (first is not null)
                names.Insert(0, new NameRow(Guid.Empty, 0, first, LocationMatchKeyBuilder.Text(first)));
            var stored = row.Names.ToDictionary(n => n.SortOrder);
            var differing = names.Where(n => !(stored.TryGetValue(n.SortOrder, out var was) && was.Name == n.Name && was.Key == n.Key)).ToList();
            var removesFirst = first is null && stored.ContainsKey(0);

            var keys = LocationMatchKeyBuilder.Of(row.Parts, values);
            var copyKeys = row.Copy is { } shown ? LocationMatchKeyBuilder.Of(shown.Parts, values) : null;
            var needed = differing.Count > 0 || removesFirst
                || (row.StreetNumberValue, row.StreetKey, row.CrossStreetKey, row.CityKey, row.UnitKey)
                    != (keys.StreetNumberValue, keys.StreetKey, keys.CrossStreetKey, keys.CityKey, keys.UnitKey)
                || (row.Copy is { } copy && copyKeys is not null
                    && (copy.StreetNumberValue, copy.StreetKey, copy.CrossStreetKey) != (copyKeys.StreetNumberValue, copyKeys.StreetKey, copyKeys.CrossStreetKey));
            return new Work(row, keys, copyKeys, differing, removesFirst, needed);
        }
    }
}

/// <summary>What one run of <see cref="LocationMatchKeysBackfill"/> did.</summary>
public sealed class LocationMatchKeysBackfillResult
{
    /// <summary>Locations whose keys, or whose names' keys, were not what they hold, on the record or its read-model row.</summary>
    public int Written { get; set; }

    /// <summary>Of those, locations whose first place name was missing among the names, or was another.</summary>
    public int PlaceNames { get; set; }

    /// <summary>Locations that could not be written.</summary>
    public int Failed { get; set; }
}
