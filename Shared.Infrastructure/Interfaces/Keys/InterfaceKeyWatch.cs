using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Interfaces.Keys;

/// <summary>Settings for <see cref="InterfaceKeyWatch"/>, section <c>Interfaces:KeyWatch</c>.</summary>
public sealed class InterfaceKeyWatchOptions
{
    public const string SectionName = "Interfaces:KeyWatch";

    public bool Enabled { get; init; } = true;

    /// <summary>How often the counts of refused calls whose minute is over are written to the audit trail.</summary>
    public TimeSpan CountsEvery { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How often unused keys are looked for.</summary>
    public TimeSpan UnusedEvery { get; init; } = TimeSpan.FromHours(1);
}

/// <summary>
/// Two things about outside systems' keys that no request does (roadmap 1G.0 PR 3, D29): it writes the counts of refused calls
/// to the audit trail once their minute is over, and as the host stops; and it marks a key not used for
/// <see cref="InterfaceKey.UnusedDays"/> days as disabled, with its audit row and history (CJIS AC-2(3), AC-2(4)). Such a key
/// has stopped working on its day whether or not a pass has run. Register it in one host only (the UI host).
/// </summary>
public sealed class InterfaceKeyWatch(
    IServiceProvider services,
    InterfaceKeyCallLog calls,
    IHostApplicationLifetime lifetime,
    IOptions<InterfaceKeyWatchOptions> options,
    TimeProvider time,
    ILogger<InterfaceKeyWatch> logger) : BackgroundService
{
    private readonly InterfaceKeyWatchOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled || !await WaitForStartAsync(stoppingToken))
            return;

        try
        {
            var nextSweep = time.GetUtcNow();
            while (!stoppingToken.IsCancellationRequested)
            {
                await calls.WriteCountsAsync();
                if (time.GetUtcNow() >= nextSweep)
                {
                    await DisableUnusedAsync(stoppingToken);
                    nextSweep = time.GetUtcNow() + _options.UnusedEvery;
                }
                await Task.Delay(_options.CountsEvery, time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>What is still counted goes in the trail before the host is gone.</summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await calls.WriteCountsAsync(all: true);
    }

    /// <summary>One pass over every agency's keys. Returns how many were disabled; one that fails is logged and tried at the next pass.</summary>
    public async Task<int> DisableUnusedAsync(CancellationToken cancellationToken)
    {
        List<(Guid JurisdictionId, Guid KeyId)> unused;
        try
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = time.GetUtcNow().UtcDateTime;
            var before = now.AddDays(-InterfaceKey.UnusedDays);
            unused = (await db.InterfaceKeys.IgnoreQueryFilters().AsNoTracking()
                    .Where(k => k.StopReason == InterfaceKeyStop.None && k.ExpiresUtc > now && (k.LastUsedUtc ?? k.MadeUtc) <= before)
                    .Join(db.InterfaceConnections.IgnoreQueryFilters().Where(c => c.Status != InterfaceConnectionStatus.Retired),
                        k => k.ConnectionId, c => c.Id, (k, c) => new { k.JurisdictionId, k.Id, k.Mode, c.Status })
                    // A test key is done for good once its connection is live: nothing to disable.
                    .Where(k => k.Mode == InterfaceKeyMode.Live || k.Status == InterfaceConnectionStatus.Setup || k.Status == InterfaceConnectionStatus.Test)
                    .ToListAsync(cancellationToken))
                .Select(k => (k.JurisdictionId, k.Id)).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Unused interface keys could not be looked for. They do not work; the next pass marks them.");
            return 0;
        }

        var disabled = 0;
        foreach (var (jurisdictionId, keyId) in unused)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (await DisableAsync(jurisdictionId, keyId, cancellationToken))
                    disabled++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A change to its connection at the same moment, most often.
                logger.LogWarning(ex, "Interface key {KeyId} was not used for {Days} days and could not be marked as disabled. It does not work; the next pass marks it.",
                    keyId, InterfaceKey.UnusedDays);
            }
        }
        if (disabled > 0)
            logger.LogInformation("{Keys} interface key(s) disabled after {Days} days without use.", disabled, InterfaceKey.UnusedDays);
        return disabled;
    }

    private async Task<bool> DisableAsync(Guid jurisdictionId, Guid keyId, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(jurisdictionId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        using var system = SystemAccess.Begin();
        using var engine = InterfaceEngineWork.Begin();

        var key = await db.InterfaceKeys.IgnoreQueryFilters().FirstOrDefaultAsync(k => k.Id == keyId, cancellationToken);
        if (key is null)
            return false;
        var connection = await db.InterfaceConnections.IgnoreQueryFilters().FirstAsync(c => c.Id == key.ConnectionId, cancellationToken);
        if (!connection.DisableUnusedKey(key, time.GetUtcNow().UtcDateTime))
            return false;
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async Task<bool> WaitForStartAsync(CancellationToken stoppingToken)
    {
        if (lifetime.ApplicationStarted.IsCancellationRequested)
            return true;

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var onStarted = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        await using var onStopping = stoppingToken.Register(() => started.TrySetCanceled(stoppingToken));
        try
        {
            await started.Task;
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
