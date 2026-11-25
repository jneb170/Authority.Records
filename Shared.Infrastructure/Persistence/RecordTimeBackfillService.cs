using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Runs <see cref="RecordTimeBackfill"/> (#134 step 3) in the background once the host has started, so a large
/// database never holds up startup: the app listens and answers <c>/health</c> straight away, and
/// <c>deploy/aws/deploy.sh</c> does not time out and roll back while old rows are filled. Until a row is filled,
/// readers use its old time column, as they do now.
/// </summary>
/// <remarks>
/// It waits for <see cref="IHostApplicationLifetime.ApplicationStarted"/>, which comes after migrations, the
/// startup maintenance and the demo seeder (the seeder writes through the handlers, which fill the columns
/// themselves). It runs once per start in its own scope, logs instead of throwing, and stops at the next batch
/// when the host shuts down; what is left is filled on the next start. The backfill only fills empty columns and
/// re-checks that they are empty in each update, so it is safe to run while users save records and if two
/// instances run it at once.
/// </remarks>
public sealed class RecordTimeBackfillService : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<RecordTimeBackfillService> _logger;

    public RecordTimeBackfillService(IServiceProvider services, IHostApplicationLifetime lifetime, ILogger<RecordTimeBackfillService> logger)
    {
        _services = services;
        _lifetime = lifetime;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!await WaitForStartAsync(stoppingToken))
            return;

        await RecordTimeBackfill.RunAsync(_services, _logger, stoppingToken);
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
