using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Common.Audit;

namespace Shared.Infrastructure.Audit;

/// <summary>
/// Runs the refusal drain (roadmap 1.3, D22; #505): at start, so the checks a stopped process left are decided first, then
/// every few seconds. It is not woken by a saved check: the work a hidden restricted record's row takes (reading its
/// restrictions, writing the row) must not start while that attempt is answered or right after it, where it could slow the
/// next answer and tell the record apart from one that does not exist. The pause is drawn afresh each time, so the drain's
/// passes keep no fixed rhythm either.
/// </summary>
internal sealed class RestrictedRefusalService(RestrictedRefusalProcessor processor, ILogger<RestrictedRefusalService> logger)
    : BackgroundService
{
    /// <summary>The shortest and longest pause between passes; a refused row is written within about this long.</summary>
    internal static readonly TimeSpan ShortestPause = TimeSpan.FromSeconds(2);
    internal static readonly TimeSpan LongestPause = TimeSpan.FromSeconds(8);

    private static readonly TimeSpan AfterFailure = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Off the host's start: on SQLite an async query completes synchronously, so the first pass would otherwise run
        // inside StartAsync and hold up the host's start behind it.
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await processor.DrainAsync(stoppingToken);
                await Task.Delay(Pause(), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                // Never out of ExecuteAsync, which would stop the host: the checks stay, and the next pass takes them.
                logger.LogError(exception, "The refusal drain failed; trying again shortly.");
                try
                {
                    await Task.Delay(AfterFailure, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    private static TimeSpan Pause() =>
        ShortestPause + TimeSpan.FromMilliseconds(Random.Shared.NextDouble() * (LongestPause - ShortestPause).TotalMilliseconds);
}
