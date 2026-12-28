using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// What plays the other side of the connections to one invented system (roadmap 1G.0 PRs 10 and 15): once the host runs, it looks at
/// each of them every <see cref="Interval"/> and says what a real system would have to say by then. One connection's trouble holds up
/// no other, and nothing ends it but the host. Registered only where the demo is on.
/// </summary>
public abstract class SimulatedSystem(IServiceScopeFactory scopes, IHostApplicationLifetime lifetime, TimeProvider time, ILogger logger) : BackgroundService
{
    /// <summary>How often it looks at its connections.</summary>
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    protected IServiceScopeFactory Scopes => scopes;

    protected TimeProvider Time => time;

    protected ILogger Logger => logger;

    protected abstract string ConnectorKey { get; }

    /// <summary>What it is, for the log: "dispatch system".</summary>
    protected abstract string What { get; }

    /// <summary>The statuses of the connections it calls in on.</summary>
    protected abstract InterfaceConnectionStatus[] Served { get; }

    /// <summary>Says what there is to say on one connection. Returns how many messages it sent.</summary>
    protected abstract Task<int> SendAsync(InterfaceConnection connection, CancellationToken cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await StartedAsync(stoppingToken); // after the migrations and the seeder
            while (!stoppingToken.IsCancellationRequested)
            {
                await RunOnceAsync(stoppingToken);
                await Task.Delay(Interval, time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down: what was sent is stored, and the next start goes on from it.
        }
    }

    /// <summary>One look at every connection to it in the installation. Returns how many messages it sent.</summary>
    internal async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        // What to send is decided by looking at what the agency has, as nobody of the agency; every message goes in by the
        // front door, with a key.
        using var system = SystemAccess.Begin();
        List<InterfaceConnection> connections;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var (connector, statuses) = (ConnectorKey, Served);
            connections = await scope.ServiceProvider.GetRequiredService<AppDbContext>().InterfaceConnections.IgnoreQueryFilters().AsNoTracking()
                .Where(c => c.ConnectorKey == connector && statuses.Contains(c.Status))
                .OrderBy(c => c.Id)
                .ToListAsync(cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "The simulated {System} could not list its connections. It looks again in {Interval}.", What, Interval);
            return 0;
        }

        // By the token and not by the kind of exception, here and above: an answer that takes too long ends as a cancelled call too, and
        // must not end the simulator for good.
        var sent = 0;
        foreach (var connection in connections)
        {
            try
            {
                sent += await SendAsync(connection, cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "The simulated {System} could not send to connection {ConnectionId}. It looks again in {Interval}.",
                    What, connection.Id, Interval);
            }
        }
        return sent;
    }

    private async Task StartedAsync(CancellationToken stoppingToken)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var onStarted = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        await using var onStopping = stoppingToken.Register(() => started.TrySetCanceled(stoppingToken));
        await started.Task;
    }
}
