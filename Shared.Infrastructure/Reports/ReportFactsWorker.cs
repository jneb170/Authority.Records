using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Domain.Abstractions;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Reports;

/// <summary>Settings for <see cref="ReportFactsWorker"/>, section <c>ReportFacts</c>.</summary>
public sealed class ReportFactsWorkerOptions
{
    public const string SectionName = "ReportFacts";

    public bool Enabled { get; init; } = true;

    /// <summary>How often the worker looks for queued records and agencies with no facts yet.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How often it compares the facts with the records and queues what differs (the maintenance window's refresh, D34).
    /// The first pass after a start refreshes too.
    /// </summary>
    public TimeSpan RefreshInterval { get; init; } = TimeSpan.FromHours(1);

    /// <summary>How soon a refresh that failed for a jurisdiction is tried again.</summary>
    public TimeSpan RefreshRetry { get; init; } = TimeSpan.FromMinutes(5);
}

/// <summary>
/// Builds the report facts in the background (roadmap 1.21, D34): the first fill of every agency, the maintenance refresh,
/// and the records a save queued instead of building them (a name merge, a charge, a location, a setting every row
/// follows). Each pass runs <see cref="ReportFactsWork"/> for every jurisdiction in a scope of its own, in system mode. It
/// is not part of the read-model rebuild, which runs inside a user's request and empties the read models first.
/// Register it in one host only (the UI host), so two processes never work one queue at once.
/// </summary>
public sealed class ReportFactsWorker : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ReportFactsWorkerOptions _options;
    private readonly ILogger<ReportFactsWorker> _logger;
    private DateTime _lastRefreshUtc = DateTime.MinValue;

    public ReportFactsWorker(
        IServiceProvider services,
        IHostApplicationLifetime lifetime,
        IOptions<ReportFactsWorkerOptions> options,
        ILogger<ReportFactsWorker> logger)
    {
        _services = services;
        _lifetime = lifetime;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled || !await WaitForStartAsync(stoppingToken))
            return;

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var now = DateTime.UtcNow;
                var refresh = now - _lastRefreshUtc >= _options.RefreshInterval;
                var ran = await RunOnceAsync(refresh, stoppingToken);
                // A refresh that failed for a jurisdiction is tried again after RefreshRetry, not an hour later, nor at
                // every poll while the failure lasts.
                if (refresh)
                    _lastRefreshUtc = ran ? now : now - _options.RefreshInterval + _options.RefreshRetry;
                await Task.Delay(_options.PollInterval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down; what is queued is worked off after the next start.
        }
    }

    /// <summary>
    /// One pass over every jurisdiction. A failure in one is logged and the others still run.
    /// </summary>
    /// <param name="refresh">Also compare the facts with the records, and find jurisdictions and agencies by their records.</param>
    /// <returns>Whether every jurisdiction's pass ran.</returns>
    public async Task<bool> RunOnceAsync(bool refresh, CancellationToken cancellationToken)
    {
        List<Guid> jurisdictionIds;
        try
        {
            // The settings and the queue are small; the records are read for jurisdictions only by a refresh.
            using var scope = _services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            jurisdictionIds = (await db.AgencyConfigurations.IgnoreQueryFilters().Select(c => c.JurisdictionId).Distinct().ToListAsync(cancellationToken))
                .Concat(await db.Set<ReportFactsQueueEntry>().IgnoreQueryFilters().Select(q => q.JurisdictionId).Distinct().ToListAsync(cancellationToken))
                .ToList();
            if (refresh)
                jurisdictionIds.AddRange(await db.Incidents.IgnoreQueryFilters().Select(i => i.JurisdictionId).Distinct().ToListAsync(cancellationToken));
            jurisdictionIds = jurisdictionIds.Distinct().ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "The report facts worker could not list jurisdictions. It will try again at the next interval.");
            return false;
        }

        var allRan = true;

        foreach (var jurisdictionId in jurisdictionIds)
        {
            try
            {
                using var scope = _services.CreateScope();
                scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(jurisdictionId);
                var db = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();

                var pass = await ReportFactsWork.RunAsync(db, jurisdictionId, DateTime.UtcNow, refresh, cancellationToken);
                foreach (var failure in pass.Failures)
                {
                    _logger.LogError(failure.Error,
                        "Report facts of {RecordType} {RecordId} could not be built; the next refresh queues it again.",
                        failure.RecordType, failure.RecordId);
                }
                if (pass.FirstFillsStarted > 0 || pass.RecordsBuilt > 0 || pass.FirstFillsCompleted > 0 || pass.RecordsQueuedByRefresh > 0)
                {
                    _logger.LogInformation(
                        "Report facts for jurisdiction {JurisdictionId}: {Started} first fills started, {Queued} records queued by the refresh, {Built} records built, {Completed} first fills completed.",
                        jurisdictionId, pass.FirstFillsStarted, pass.RecordsQueuedByRefresh, pass.RecordsBuilt, pass.FirstFillsCompleted);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "The report facts pass failed for jurisdiction {JurisdictionId}.", jurisdictionId);
                allRan = false;
            }
        }
        return allRan;
    }

    /// <summary>
    /// True once the host has started (after migrations, the startup maintenance and the demo seeder); false if it is
    /// stopping first.
    /// </summary>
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
