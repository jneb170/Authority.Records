using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Runs <see cref="LocationCoordinatesBackfill"/> (roadmap 1.12, D11) and then <see cref="LocationMatchKeysBackfill"/> (D31) in the
/// background once the host has started, as <see cref="RecordTimeBackfillService"/> does and for its reasons: a large database never holds up startup or the deploy's health
/// check, the migrations and the demo seeder have finished, and what a shutdown leaves is read on the next start.
/// </summary>
public sealed class LocationBackfillService : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<LocationBackfillService> _logger;

    public LocationBackfillService(IServiceProvider services, IHostApplicationLifetime lifetime, ILogger<LocationBackfillService> logger)
    {
        _services = services;
        _lifetime = lifetime;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!await WaitForStartAsync(stoppingToken))
            return;

        await LocationCoordinatesBackfill.RunAsync(_services, _logger, cancellationToken: stoppingToken);
        await LocationMatchKeysBackfill.RunAsync(_services, _logger, cancellationToken: stoppingToken);
    }

    /// <summary>True once the host has started; false if it is stopping first.</summary>
    private async Task<bool> WaitForStartAsync(CancellationToken stoppingToken)
    {
        if (_lifetime.ApplicationStarted.IsCancellationRequested)
            return true;

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var onStarted = _lifetime.ApplicationStarted.Register(() => started.TrySetResult());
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
