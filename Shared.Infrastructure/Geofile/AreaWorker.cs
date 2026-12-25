using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Geofile;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Geofile;

/// <summary>Settings for <see cref="AreaWorker"/>, section <c>Areas</c>.</summary>
public sealed class AreaWorkerOptions
{
    public const string SectionName = "Areas";

    public bool Enabled { get; init; } = true;

    /// <summary>How often the worker looks for saved locations and for a version that has come into force.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(10);
}

/// <summary>
/// Keeps which area each location is in (roadmap 1.12, D18), and each report was in on its day (D19), in step with them and the agencies' layers: each pass runs
/// <see cref="AreaWork"/> for every jurisdiction that has a layer in use, in a scope of its own. Register it in one host only (the UI
/// host), so that two processes never write one row at once.
/// </summary>
public sealed class AreaWorker(
    IServiceProvider services, IHostApplicationLifetime lifetime, IOptions<AreaWorkerOptions> options, ILogger<AreaWorker> logger) : BackgroundService
{
    private readonly AreaWorkMemory _memory = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled || !await WaitForStartAsync(stoppingToken))
            return;

        try
        {
            // The first pass goes over every location by the points and match keys these fills write without an event, and over the reports at each
            // that was given a point. They never throw.
            foreach (var fills in services.GetServices<IHostedService>().OfType<LocationBackfillService>())
                await (fills.ExecuteTask ?? Task.CompletedTask).WaitAsync(stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                await RunOnceAsync(stoppingToken);
                await Task.Delay(options.Value.PollInterval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down; what is queued is worked off after the next start.
        }
    }

    /// <summary>One pass over every jurisdiction. A failure in one is logged and the others still run.</summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        List<Guid> jurisdictionIds;
        try
        {
            using var scope = services.CreateScope();
            jurisdictionIds = await scope.ServiceProvider.GetRequiredService<AppDbContext>().AreaLayerVersions.IgnoreQueryFilters()
                .Where(v => v.Status != AreaVersionStatuses.Draft)
                .Select(v => v.JurisdictionId).Distinct()
                .ToListAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The area worker could not list jurisdictions. It will try again at the next interval.");
            return;
        }

        foreach (var jurisdictionId in jurisdictionIds)
        {
            try
            {
                using var scope = services.CreateScope();
                scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(jurisdictionId);
                var pass = await AreaWork.RunAsync(
                    scope.ServiceProvider.GetRequiredService<IApplicationDbContext>(), jurisdictionId, DateTime.UtcNow, _memory, cancellationToken);
                foreach (var failure in pass.Failures)
                    logger.LogError(failure.Error, "{What} could not be placed by area layer {LayerId}; it is tried again in {Minutes} minutes.",
                        failure.OfReports ? "Reports" : "Locations", failure.LayerId, AreaWorkMemory.Retry.TotalMinutes);
                if (pass.LayersPlaced > 0 || pass.Written > 0)
                    logger.LogInformation(
                        "Areas of locations for jurisdiction {JurisdictionId}: every location placed in {Layers} layer(s), {Queued} saved location(s) placed again, {Written} area(s) written.",
                        jurisdictionId, pass.LayersPlaced, pass.Queued, pass.Written);
                if (pass.LayersStamped > 0 || pass.Stamped > 0)
                    logger.LogInformation(
                        "Areas of reports for jurisdiction {JurisdictionId}: every report gone over in {Layers} layer(s), {Stamped} area(s) written.",
                        jurisdictionId, pass.LayersStamped, pass.Stamped);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "The area pass failed for jurisdiction {JurisdictionId}.", jurisdictionId);
            }
        }
    }

    /// <summary>True once the host has started (after migrations and the demo seeder); false if it is stopping first.</summary>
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
