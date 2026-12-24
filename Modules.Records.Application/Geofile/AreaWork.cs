using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Areas;

namespace Modules.Records.Application.Geofile;

/// <summary>What one pass of the worker did, for its log: counts and ids only.</summary>
/// <param name="LayersPlaced">Layers for which every location of the jurisdiction was placed.</param>
/// <param name="Queued">Queue rows worked off.</param>
/// <param name="Written">Assignments that were new or had changed.</param>
/// <param name="Failures">Layers that could not be placed by; each is tried whole again later.</param>
public sealed record AreaWorkPass(int LayersPlaced, int Queued, int Written, IReadOnlyList<AreaWorkFailure> Failures);

/// <summary>A layer whose locations could not all be placed in a pass.</summary>
public sealed record AreaWorkFailure(Guid LayerId, Exception Error);

/// <summary>
/// By which version the worker last placed every location in each layer. Kept in the process and not in the database, so each start places
/// them all once more, which finds what was changed while this program was not the one running (an older one, after a rollback).
/// </summary>
public sealed class AreaWorkMemory
{
    /// <summary>How long a layer that failed is left before it is tried again.</summary>
    public static readonly TimeSpan Retry = TimeSpan.FromMinutes(5);

    private readonly Dictionary<Guid, Guid> _placedBy = [];
    private readonly Dictionary<Guid, DateTime> _retryAt = [];

    internal bool HasPlaced(AreaLayerVersion version) => _placedBy.GetValueOrDefault(version.LayerId) == version.Id;

    internal bool IsDue(AreaLayerVersion version, DateTime nowUtc) =>
        !HasPlaced(version) && _retryAt.GetValueOrDefault(version.LayerId) <= nowUtc;

    internal void Placed(AreaLayerVersion version) => _placedBy[version.LayerId] = version.Id;

    internal void Failed(AreaLayerVersion version, DateTime failedAtUtc)
    {
        _placedBy.Remove(version.LayerId);
        _retryAt[version.LayerId] = failedAtUtc + Retry;
    }
}

/// <summary>
/// One pass of <c>AreaWorker</c> over one jurisdiction (roadmap 1.12, D18), in system mode: which area of each agency's layers each of the
/// shared locations is in today. It is the only writer of <see cref="LocationAreaAssignment"/>, and never writes a location.
/// <list type="number">
/// <item>A layer whose version in force on its agency's today is not the one its locations were last placed by has them all placed: after an
/// activation, on the day another version comes into force, and once after each start.</item>
/// <item>The locations saved since are placed in every layer.</item>
/// </list>
/// An assignment is written only where it differs, so a pass can be run again at any time.
/// </summary>
/// <remarks>
/// A queue row is written after its location, and the locations are read after the rows, so what a row stands for is always seen. One saved
/// while a pass runs has a row of its own, which the next pass finds.
/// </remarks>
public static class AreaWork
{
    public const int BatchSize = 500;

    public static async Task<AreaWorkPass> RunAsync(
        IApplicationDbContext db, Guid jurisdictionId, DateTime nowUtc, AreaWorkMemory memory, CancellationToken cancellationToken)
    {
        using var system = SystemAccess.Begin();
        var started = Stopwatch.GetTimestamp();
        var (layersPlaced, queued, written) = (0, 0, 0);
        var failures = new List<AreaWorkFailure>();
        var inForce = await InForceAsync(db, jurisdictionId, nowUtc, cancellationToken);

        // Each with a placer of its own, let go after it: a placer keeps the shapes it has read, and a layer's may be megabytes.
        foreach (var version in inForce.Where(v => memory.IsDue(v, nowUtc)))
            await TryAsync(version, async () =>
            {
                await PlaceAllAsync(version, new AreaPlacer(db, version));
                memory.Placed(version);
                layersPlaced++;
            });

        var placers = inForce.ToDictionary(v => v.Id, v => new AreaPlacer(db, v));

        while (true)
        {
            var rows = await db.AreaWorkQueue.AsNoTracking()
                .Where(q => q.JurisdictionId == jurisdictionId && q.QueuedAtUtc <= nowUtc)
                .OrderBy(q => q.QueuedAtUtc).ThenBy(q => q.Id)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);
            if (rows.Count == 0)
                break;

            var ids = rows.Select(r => r.LocationId).Distinct().ToList();
            var places = await Locations(db, jurisdictionId).Where(l => ids.Contains(l.Id)).Select(AreaPlace.OfLocation).ToListAsync(cancellationToken);
            // A layer not placed yet, or that fails here, is placed whole when it is tried again, so its rows need not wait for it.
            foreach (var version in inForce.Where(memory.HasPlaced))
                await TryAsync(version, () => PlaceAsync(version, placers[version.Id], places));

            var done = rows.Select(r => r.Id).ToList();
            queued += await db.AreaWorkQueue.Where(q => done.Contains(q.Id)).ExecuteDeleteAsync(cancellationToken);
        }
        return new(layersPlaced, queued, written, failures);

        async Task TryAsync(AreaLayerVersion version, Func<Task> act)
        {
            try
            {
                await act();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                db.DetachAllTracked();
                // From when it failed: a pass over a large jurisdiction can itself take longer than the wait.
                memory.Failed(version, nowUtc + Stopwatch.GetElapsedTime(started));
                failures.Add(new(version.LayerId, ex));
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

    /// <summary>Of each layer of the jurisdiction's agencies, the version in force on its agency's today, where it has one.</summary>
    private static async Task<IReadOnlyList<AreaLayerVersion>> InForceAsync(
        IApplicationDbContext db, Guid jurisdictionId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var versions = await db.AreaLayerVersions.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(v => v.JurisdictionId == jurisdictionId && v.Status != AreaVersionStatuses.Draft)
            .ToListAsync(cancellationToken);
        var inForce = new List<AreaLayerVersion>();
        foreach (var agency in versions.GroupBy(v => v.AgencyId))
        {
            var settings = await AgencySettings.ReadAsync(db, agency.Key, cancellationToken);
            var zone = AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId));
            var today = DateOnly.FromDateTime(AgencyTimeZone.ToAgencyTime(nowUtc, zone));
            inForce.AddRange(agency.GroupBy(v => v.LayerId).Select(layer => AreaLayerVersion.InForceOn(layer, today)).OfType<AreaLayerVersion>());
        }
        return inForce;
    }

    /// <summary>The jurisdiction's locations, the deleted ones too, so that one restored has its areas.</summary>
    private static IQueryable<Location> Locations(IApplicationDbContext db, Guid jurisdictionId) =>
        db.Locations.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking().Where(l => l.JurisdictionId == jurisdictionId);
}
