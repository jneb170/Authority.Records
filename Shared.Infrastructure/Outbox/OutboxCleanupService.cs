using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Shared.Infrastructure.Outbox;

/// <summary>
/// Runs <see cref="OutboxCleanupProcessor"/> when the host starts and then every
/// <see cref="OutboxCleanupOptions.ExecutionInterval"/>. A pass that fails is logged and tried again at the next one. Two
/// processes may run it at once: a row one of them has deleted is no longer there for the other.
/// </summary>
public sealed class OutboxCleanupService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<OutboxCleanupService> _logger;
    private readonly OutboxCleanupOptions _options;

    public OutboxCleanupService(
        IServiceScopeFactory scopeFactory,
        IOptions<OutboxCleanupOptions> options,
        ILogger<OutboxCleanupService> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();

                    var processor = scope.ServiceProvider
                        .GetRequiredService<OutboxCleanupProcessor>();

                    await processor.CleanupAsync(
                        _options.RetentionPeriod,
                        stoppingToken);
                }
                // Only the host stopping ends the loop: any other cancellation is a failed pass.
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    _logger.LogError(ex, "Outbox cleanup failed. It runs again in {Interval}.", _options.ExecutionInterval);
                }

                await Task.Delay(_options.ExecutionInterval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping. The batches already deleted are committed; the next start takes up the rest.
        }
    }
}
