using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Runs <see cref="OrganizationMatchKeyBackfill"/> once (roadmap 1.13, D10, A6): every jurisdiction's organizations get the
/// match keys PR 3b writes, in batches, each batch in its own scope and context, in system mode under the jurisdiction's
/// tenant. When every jurisdiction is done with no name left unsettled, each jurisdiction holding organizations asks its next
/// duplicate scan to look at every name, and only then is the step marked done (<see cref="CompletedDataStep"/>), never to run
/// again; otherwise the next start runs it again, which rewrites only the keys that still differ. The scan is asked for at
/// the end, whatever this run wrote, so a run stopped after writing keys cannot leave a later run with nothing to write and
/// no scan asked for: two existing records of one store reach the duplicates queue either way.
/// <para>
/// Until it has run, the finder looks a name up by both its organization form and the form names had before, so nothing is
/// missed meanwhile; only the identifier and premises evidence waits for it. Best effort: a failure is logged and the next
/// start tries again. It writes no domain event and no audit row (keys are a read model, rebuilt by the read-model rebuild).
/// </para>
/// </summary>
public static class OrganizationMatchKeyBackfillRunner
{
    /// <summary>The key of the step in <see cref="CompletedDataStep"/>.</summary>
    public const string StepKey = "1.13/organization-match-keys";

    /// <summary>Runs the step unless it is done. Never throws, including when it is cancelled.</summary>
    public static async Task RunAsync(
        IServiceProvider services, ILogger logger, CancellationToken cancellationToken = default,
        int batchSize = OrganizationMatchKeyBackfill.DefaultBatchSize)
    {
        try
        {
            List<Guid> jurisdictions;
            await using (var scope = services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                if (await db.Set<CompletedDataStep>().AnyAsync(s => s.Key == StepKey, cancellationToken))
                    return;
                jurisdictions = await db.Names.IgnoreQueryFilters().AsNoTracking()
                    .Where(n => n.NameType == NameTypes.Business)
                    .Select(n => n.JurisdictionId)
                    .Distinct()
                    .ToListAsync(cancellationToken);
            }

            int written = 0, failed = 0;
            foreach (var jurisdictionId in jurisdictions.Order())
            {
                var (inJurisdiction, unsettled) = await RunJurisdictionAsync(services, jurisdictionId, batchSize, cancellationToken);
                written += inJurisdiction;
                failed += unsettled;
            }

            if (written > 0 || failed > 0)
                logger.LogInformation(
                    "Organization match keys (roadmap 1.13): rewrote the keys of {Written} organizations; {Failed} were saved meanwhile and keep the keys their save wrote.",
                    written, failed);
            if (failed > 0)
                return; // the next start looks again; a name already rewritten is not written again

            // A6: the scan otherwise reads only names changed since its last run, and rewriting keys changes no name.
            foreach (var jurisdictionId in jurisdictions)
                await RequestFullScanAsync(services, jurisdictionId, cancellationToken);

            await using (var scope = services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                if (!await db.Set<CompletedDataStep>().AnyAsync(s => s.Key == StepKey, cancellationToken))
                {
                    db.Set<CompletedDataStep>().Add(new CompletedDataStep(StepKey, DateTime.UtcNow));
                    await db.SaveChangesAsync(cancellationToken);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation(
                "Organization match keys (roadmap 1.13) stopped at shutdown. Organizations not reached are still found by both name forms, and are rewritten on the next start.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Organization match keys (roadmap 1.13) failed. The app carries on; organizations not reached are still found by both name forms, and the next start tries again.");
        }
    }

    /// <summary>One jurisdiction, batch by batch.</summary>
    private static async Task<(int Written, int Failed)> RunJurisdictionAsync(
        IServiceProvider services, Guid jurisdictionId, int batchSize, CancellationToken cancellationToken)
    {
        int written = 0, failed = 0;
        var after = long.MinValue;
        while (true)
        {
            OrganizationMatchKeyBatch batch;
            await using (var scope = services.CreateAsyncScope())
            {
                using var system = SystemAccess.Begin();
                scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(jurisdictionId);
                var db = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
                batch = await OrganizationMatchKeyBackfill.RunBatchAsync(db, jurisdictionId, after, batchSize, cancellationToken);
            }

            written += batch.Written;
            failed += batch.Failed;
            after = batch.LastRecordNumber;
            if (batch.Finished)
                break;
        }

        return (written, failed);
    }

    /// <summary>Asks the jurisdiction's next duplicate scan to look at every name (A6).</summary>
    private static async Task RequestFullScanAsync(IServiceProvider services, Guid jurisdictionId, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        using var system = SystemAccess.Begin();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(jurisdictionId);
        await OrganizationMatchKeyBackfill.RequestFullScanAsync(
            scope.ServiceProvider.GetRequiredService<IApplicationDbContext>(), jurisdictionId, cancellationToken);
    }
}

/// <summary>
/// Runs <see cref="OrganizationMatchKeyBackfillRunner"/> in the background once the host has started, so a large index never
/// holds up startup or the deploy's health check (roadmap 1.13, D10), as <see cref="RecordTimeBackfillService"/> does.
/// </summary>
public sealed class OrganizationMatchKeyBackfillService : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<OrganizationMatchKeyBackfillService> _logger;

    public OrganizationMatchKeyBackfillService(
        IServiceProvider services, IHostApplicationLifetime lifetime, ILogger<OrganizationMatchKeyBackfillService> logger)
    {
        _services = services;
        _lifetime = lifetime;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!await WaitForStartAsync(stoppingToken))
            return;

        await OrganizationMatchKeyBackfillRunner.RunAsync(_services, _logger, stoppingToken);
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
