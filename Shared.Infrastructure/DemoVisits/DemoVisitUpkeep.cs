using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.DemoVisits;

/// <summary>
/// Keeps the visits to the public demo (<see cref="RecordedDemoVisit"/>) every minute: how long each has lasted, copied from its session; where
/// each new address roughly is (<see cref="IIpPlaces"/>); and the end of the ones past <see cref="RecordedDemoVisit.KeptFor"/>. On a server that
/// offers no demo only that end, once a day, for the visits it may have had before.
/// </summary>
public sealed class DemoVisitUpkeep(
    IServiceScopeFactory scopes, IIpPlaces places, IOptions<DemoModeOptions> demo, TimeProvider time, ILogger<DemoVisitUpkeep> logger)
    : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    /// <summary>No session of the demo lasts longer, so no visit begun before this is still going on.</summary>
    private static readonly TimeSpan LongestVisit = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Before the first pass too: startup (migrations, seeding) finishes first.
        using var timer = new PeriodicTimer(Interval, time);
        var lastRemoval = DateTime.MinValue;
        while (await NextAsync(timer, stoppingToken))
        {
            try
            {
                var now = time.GetUtcNow().UtcDateTime;
                if (now - lastRemoval >= TimeSpan.FromDays(1))
                {
                    await RemoveOldAsync(stoppingToken);
                    lastRemoval = now;
                }
                if (!demo.Value.Enabled)
                    continue;
                await CopyActivityAsync(stoppingToken);
                await FindPlacesAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                // The kind alone, as DemoVisitLog.
                logger.LogWarning("The demo's visits could not be kept up ({Error}); tried again in a minute.", exception.GetType().Name);
            }
        }
    }

    private static async Task<bool> NextAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    internal async Task CopyActivityAsync(CancellationToken cancellationToken)
    {
        await using var lease = AccountsContextLease.Create(scopes);
        var db = lease.Context;
        var since = time.GetUtcNow().UtcDateTime - LongestVisit;
        var moved = await db.DemoVisits.Where(v => v.StartedUtc > since)
            .Join(db.UserSessions, v => v.SessionId, s => s.Id, (v, s) => new { v.Id, v.LastActiveUtc, s.LastActivityUtc })
            .Where(x => x.LastActivityUtc > x.LastActiveUtc)
            .ToListAsync(cancellationToken);
        foreach (var visit in moved)
        {
            await db.DemoVisits.Where(v => v.Id == visit.Id && v.LastActiveUtc < visit.LastActivityUtc)
                .ExecuteUpdateAsync(set => set.SetProperty(v => v.LastActiveUtc, visit.LastActivityUtc), cancellationToken);
        }
    }

    internal async Task FindPlacesAsync(CancellationToken cancellationToken)
    {
        await using var lease = AccountsContextLease.Create(scopes);
        var db = lease.Context;
        // The newest first: while there is no database of places to ask, what waits only grows.
        var waiting = await db.DemoVisits.AsNoTracking().Where(v => v.PlaceCheckedUtc == null)
            .OrderByDescending(v => v.StartedUtc).ThenBy(v => v.Id)
            .Select(v => new { v.Id, v.Address })
            .Take(200)
            .ToListAsync(cancellationToken);
        foreach (var visit in waiting)
        {
            // An address of a private network or this machine is nowhere, and is never a reason to fetch the database.
            var place = IPAddress.TryParse(visit.Address, out var address) && PublicAddresses.Contains(address)
                ? await places.FindAsync(address, cancellationToken)
                : IpPlace.Unknown;
            if (place is null)
                return;
            var (city, region, country) = (Kept(place.City), Kept(place.Region), Kept(place.Country));
            var now = time.GetUtcNow().UtcDateTime;
            await db.DemoVisits.Where(v => v.Id == visit.Id).ExecuteUpdateAsync(
                set => set.SetProperty(v => v.City, city).SetProperty(v => v.Region, region).SetProperty(v => v.Country, country)
                    .SetProperty(v => v.PlaceCheckedUtc, now),
                cancellationToken);
        }

        // As text the database takes, whatever the file holds: no control character, and no half of a character.
        static string? Kept(string? name)
        {
            var text = string.Concat((name ?? string.Empty).EnumerateRunes().Where(r => !Rune.IsControl(r))).Trim();
            return text.Length == 0 ? null : DemoVisitLog.Shortened(text, RecordedDemoVisit.PlaceMaxLength);
        }
    }

    internal async Task RemoveOldAsync(CancellationToken cancellationToken)
    {
        await using var lease = AccountsContextLease.Create(scopes);
        var before = time.GetUtcNow().UtcDateTime - RecordedDemoVisit.KeptFor;
        var removed = await lease.Context.DemoVisits.Where(v => v.StartedUtc < before).ExecuteDeleteAsync(cancellationToken);
        if (removed > 0)
            logger.LogInformation("Removed {Count} visit(s) to the demo from more than a year ago.", removed);
    }
}
