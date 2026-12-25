using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Areas;

namespace Modules.Records.Application.Geofile;

/// <summary>What one pass of the worker did, for its log: counts and ids only.</summary>
/// <param name="LayersPlaced">Layers for which every location of the jurisdiction was placed.</param>
/// <param name="Queued">Queue rows worked off.</param>
/// <param name="Written">Assignments that were new or had changed.</param>
/// <param name="LayersStamped">Layers for which every report of the agency was gone over.</param>
/// <param name="Stamped">Areas of reports that were missing or no longer stood, and those a re-derive changed.</param>
/// <param name="Failures">Layers that could not be placed or stamped by; each is tried whole again later.</param>
public sealed record AreaWorkPass(
    int LayersPlaced, int Queued, int Written, int LayersStamped, int Stamped, IReadOnlyList<AreaWorkFailure> Failures);

/// <summary>A layer whose locations could not all be placed in a pass, or the agency's reports stamped.</summary>
public sealed record AreaWorkFailure(Guid LayerId, bool OfReports, Exception Error);

/// <summary>
/// By which version the worker last placed every location in each layer, and by which layers it has gone over every report. Kept in the process
/// and not in the database, so each start goes over them all once more, which finds what was changed while this program was not the one running
/// (an older one, after a rollback).
/// </summary>
public sealed class AreaWorkMemory
{
    /// <summary>How long a layer that failed is left before it is tried again.</summary>
    public static readonly TimeSpan Retry = TimeSpan.FromMinutes(5);

    private readonly Dictionary<Guid, Guid> _placedBy = [];
    private readonly Dictionary<Guid, DateTime> _retryAt = [];
    private readonly HashSet<Guid> _stamped = [];
    private readonly Dictionary<Guid, DateTime> _stampAgainAt = [];

    internal bool HasPlaced(AreaLayerVersion version) => _placedBy.GetValueOrDefault(version.LayerId) == version.Id;

    internal bool IsDue(AreaLayerVersion version, DateTime nowUtc) =>
        !HasPlaced(version) && _retryAt.GetValueOrDefault(version.LayerId) <= nowUtc;

    internal void Placed(AreaLayerVersion version) => _placedBy[version.LayerId] = version.Id;

    internal void Failed(AreaLayerVersion version, DateTime failedAtUtc)
    {
        _placedBy.Remove(version.LayerId);
        _retryAt[version.LayerId] = failedAtUtc + Retry;
    }

    internal bool HasStamped(Guid layerId) => _stamped.Contains(layerId);

    internal bool IsStampingDue(Guid layerId, DateTime nowUtc) => !HasStamped(layerId) && _stampAgainAt.GetValueOrDefault(layerId) <= nowUtc;

    internal void Stamped(Guid layerId) => _stamped.Add(layerId);

    /// <summary>A report of the layer's agency was left out, so the next pass goes over them all again.</summary>
    internal void LeftOut(Guid layerId) => _stamped.Remove(layerId);

    internal void StampingFailed(Guid layerId, DateTime failedAtUtc)
    {
        _stamped.Remove(layerId);
        _stampAgainAt[layerId] = failedAtUtc + Retry;
    }
}

/// <summary>
/// One pass of <c>AreaWorker</c> over one jurisdiction (roadmap 1.12), in system mode: which area of each agency's layers each of the shared
/// locations is in today (D18), and each of the agency's reports was in on its day (D19 to D22). It is the only writer of
/// <see cref="LocationAreaAssignment"/>, and never writes a location or a report.
/// <list type="number">
/// <item>The locations saved since are placed in every layer, and the reports at one that moved are stamped again.</item>
/// <item>A layer whose version in force on its agency's today is not the one its locations were last placed by has them all placed: after an
/// activation, on the day another version comes into force, and once after each start.</item>
/// <item>A layer's reports are all gone over once it is first in force and once after each start (<see cref="ReportStampWork"/>).</item>
/// <item>The re-derives asked for are carried out.</item>
/// </list>
/// The first is done again after each layer of the others, so that a save never waits for more than one. Only what differs is written, so a pass
/// can be run again at any time.
/// </summary>
/// <remarks>
/// A queue row is written after its location, and the locations are read after the rows, so what a row stands for is always seen. One saved
/// while a pass runs has a row of its own, which is found next. A row stays while a layer's reports are still to be gone over, as they are after a
/// start or when one of them was left out: until then a report at its location may have the area before, and the row is what says so to an output
/// for the public (<c>PublicAreas.AreSettledAsync</c>).
/// </remarks>
public static class AreaWork
{
    public const int BatchSize = 500;

    public static async Task<AreaWorkPass> RunAsync(
        IApplicationDbContext db, Guid jurisdictionId, DateTime nowUtc, AreaWorkMemory memory, CancellationToken cancellationToken)
    {
        using var system = SystemAccess.Begin();
        var started = Stopwatch.GetTimestamp();
        var (layersPlaced, queued, written, layersStamped, stamped) = (0, 0, 0, 0, 0);
        var failures = new List<AreaWorkFailure>();
        var agencies = await AgenciesAsync(db, jurisdictionId, nowUtc, cancellationToken);
        var inForce = agencies.SelectMany(a => a.Layers.Select(layer => AreaLayerVersion.InForceOn(layer, a.Today)!)).ToList();
        var placers = inForce.ToDictionary(v => v.Id, v => new AreaPlacer(db, v));

        await WorkOffQueueAsync();

        // Each with a placer of its own, let go after it: a placer keeps the shapes it has read, and a layer's may be megabytes.
        foreach (var version in inForce.Where(v => memory.IsDue(v, nowUtc)))
        {
            await TryPlaceAsync(version, async () =>
            {
                await PlaceAllAsync(version, new AreaPlacer(db, version));
                memory.Placed(version);
                layersPlaced++;
            });
            await WorkOffQueueAsync();
        }

        foreach (var (agency, layer) in agencies.SelectMany(a => a.Layers.Select(layer => (a, layer))))
        {
            var layerId = layer[0].LayerId;
            var work = new ReportStampWork(db, agency, layerId, Now());
            if (memory.IsStampingDue(layerId, nowUtc))
            {
                await TryStampAsync(layerId, async () =>
                {
                    stamped += await work.StampAllAsync(cancellationToken);
                    if (work.LeftOut > 0)
                        return;
                    memory.Stamped(layerId);
                    layersStamped++;
                });
                await WorkOffQueueAsync();
            }
            // One asked for since the pass began waits for the next, which reads the agency's layers and time zone again.
            if (memory.HasStamped(layerId))
            {
                var waited = false;
                await TryStampAsync(layerId, async () =>
                {
                    if (await work.RederiveAsync(nowUtc, cancellationToken) is { } changed)
                        (waited, stamped) = (true, stamped + changed);
                });
                if (waited)
                    await WorkOffQueueAsync();
            }
        }
        await WorkOffQueueAsync();
        return new(layersPlaced, queued, written, layersStamped, stamped, failures);

        DateTime Now() => nowUtc + Stopwatch.GetElapsedTime(started);

        async Task WorkOffQueueAsync()
        {
            var (until, kept) = (Now(), 0);
            while (true)
            {
                var rows = await db.AreaWorkQueue.AsNoTracking()
                    .Where(q => q.JurisdictionId == jurisdictionId && q.QueuedAtUtc <= until)
                    .OrderBy(q => q.QueuedAtUtc).ThenBy(q => q.Id)
                    .Skip(kept).Take(BatchSize)
                    .ToListAsync(cancellationToken);
                if (rows.Count == 0)
                    return;

                var ids = rows.Select(r => r.LocationId).Distinct().ToList();
                var places = await Locations(db, jurisdictionId).Where(l => ids.Contains(l.Id)).Select(AreaPlace.OfLocation).ToListAsync(cancellationToken);
                // A layer not placed or stamped yet, or that fails here, is gone over whole when it is tried again, so its rows need not wait for it.
                foreach (var version in inForce.Where(memory.HasPlaced))
                    await TryPlaceAsync(version, () => PlaceAsync(version, placers[version.Id], places));
                foreach (var (agency, layer) in agencies.SelectMany(a => a.Layers.Select(layer => (a, layer))).Where(l => memory.HasStamped(l.layer[0].LayerId)))
                {
                    var (layerId, work) = (layer[0].LayerId, new ReportStampWork(db, agency, layer[0].LayerId, until));
                    await TryStampAsync(layerId, async () =>
                    {
                        stamped += await work.StampMovedAsync(ids, cancellationToken);
                        if (work.LeftOut > 0)
                            memory.LeftOut(layerId);
                    });
                }

                // Kept until every layer's reports are gone over: see the remarks.
                if (inForce.Any(v => memory.IsStampingDue(v.LayerId, nowUtc)))
                {
                    kept += rows.Count;
                    continue;
                }
                var done = rows.Select(r => r.Id).ToList();
                queued += await db.AreaWorkQueue.Where(q => done.Contains(q.Id)).ExecuteDeleteAsync(cancellationToken);
            }
        }

        // When it failed is told from then: a pass over a large jurisdiction can itself take longer than the wait.
        Task TryPlaceAsync(AreaLayerVersion version, Func<Task> act) => TryAsync(act, ex =>
        {
            memory.Failed(version, Now());
            failures.Add(new(version.LayerId, OfReports: false, ex));
        });

        Task TryStampAsync(Guid layerId, Func<Task> act) => TryAsync(act, ex =>
        {
            memory.StampingFailed(layerId, Now());
            failures.Add(new(layerId, OfReports: true, ex));
        });

        async Task TryAsync(Func<Task> act, Action<Exception> failed)
        {
            try
            {
                await act();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                db.DetachAllTracked();
                failed(ex);
            }
        }

        async Task PlaceAllAsync(AreaLayerVersion version, AreaPlacer placer)
        {
            var after = long.MinValue;
            while (true)
            {
                var places = await Locations(db, jurisdictionId)
                    .Where(l => l.RecordNumber > after)
                    .OrderBy(l => l.RecordNumber)
                    .Take(BatchSize)
                    .Select(AreaPlace.OfLocation)
                    .ToListAsync(cancellationToken);
                if (places.Count == 0)
                    return;
                await PlaceAsync(version, placer, places);
                var last = places[^1].LocationId;
                after = await Locations(db, jurisdictionId).Where(l => l.Id == last).Select(l => l.RecordNumber).FirstAsync(cancellationToken);
            }
        }

        async Task PlaceAsync(AreaLayerVersion version, AreaPlacer placer, IReadOnlyList<AreaPlace> places)
        {
            var ids = places.Select(p => p.LocationId).ToList();
            var stored = await db.LocationAreaAssignments.IgnoreQueryFilters([QueryFilterNames.Agency])
                .Where(a => a.LayerId == version.LayerId && ids.Contains(a.LocationId))
                .ToDictionaryAsync(a => a.LocationId, cancellationToken);
            foreach (var (place, placement) in places.Zip(await placer.PlaceAsync(places, cancellationToken)))
            {
                if (stored.TryGetValue(place.LocationId, out var assignment))
                    assignment.Place(version, placement);
                else
                    db.LocationAreaAssignments.Add(new(version, place.LocationId, placement));
            }
            written += await db.SaveChangesAsync(cancellationToken);
            db.DetachAllTracked();
        }
    }

    /// <summary>The jurisdiction's agencies that have a layer in force on their today.</summary>
    private static async Task<IReadOnlyList<AgencyAreaLayers>> AgenciesAsync(
        IApplicationDbContext db, Guid jurisdictionId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var versions = await db.AreaLayerVersions.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(v => v.JurisdictionId == jurisdictionId && v.Status != AreaVersionStatuses.Draft)
            .ToListAsync(cancellationToken);
        var agencies = new List<AgencyAreaLayers>();
        foreach (var agency in versions.GroupBy(v => v.AgencyId))
            agencies.Add(await AgencyAreaLayers.OfAsync(db, agency.Key, agency, nowUtc, cancellationToken));
        return agencies;
    }

    /// <summary>The jurisdiction's locations, the deleted ones too, so that one restored has its areas.</summary>
    private static IQueryable<Location> Locations(IApplicationDbContext db, Guid jurisdictionId) =>
        db.Locations.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking().Where(l => l.JurisdictionId == jurisdictionId);
}
