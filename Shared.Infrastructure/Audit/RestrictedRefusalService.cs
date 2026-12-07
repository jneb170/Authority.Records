using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Common.Audit;

namespace Shared.Infrastructure.Audit;

/// <summary>
/// Runs the refusal drain (roadmap 1.3, D22; #505): at start, so the checks a stopped process left are decided first, then
/// whenever the audit writer saves a check, and every few seconds for the checks put off after a failure.
/// </summary>
internal sealed class RestrictedRefusalService(
    RestrictedRefusalProcessor processor, RestrictedRefusalSignal signal, ILogger<RestrictedRefusalService> logger) : BackgroundService
{
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan AfterFailure = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await processor.DrainAsync(stoppingToken);
                await signal.WaitAsync(Idle, stoppingToken);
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
}
