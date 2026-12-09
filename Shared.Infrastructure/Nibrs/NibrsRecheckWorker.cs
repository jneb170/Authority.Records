using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Domain.Abstractions;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Nibrs;

/// <summary>Settings for <see cref="NibrsRecheckWorker"/>, section <c>NibrsRecheck</c>.</summary>
public sealed class NibrsRecheckWorkerOptions
{
    public const string SectionName = "NibrsRecheck";

    public bool Enabled { get; init; } = true;

    /// <summary>How often the worker looks for agencies queued for a re-check.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>The wait before an agency whose re-check could not rebuild every report is tried again; doubled after each further failure.</summary>
    public TimeSpan RetryDelay { get; init; } = NibrsRecheckRetry.Default.First;

    /// <summary>The longest wait between two tries.</summary>
    public TimeSpan MaxRetryDelay { get; init; } = NibrsRecheckRetry.Default.Longest;
}

/// <summary>
/// Re-checks an agency's accepted NIBRS reports after a change of a setting the projection reads (roadmap 1.10N, D14;
/// 1.15 PR 5a, Risks 10): <see cref="NibrsReportTracker"/> queues the agency (<see cref="NibrsRecheckQueueEntry"/>) and the
/// save returns at once, and this worker runs <see cref="NibrsRecheckQueueWork"/> for each agency queued, in a scope of its
/// own, with no user, in system mode, every row and record read inside the agency. It writes report rows only. A pass that
/// stops with an error marks the agency's rows failed in a fresh scope, so they are tried again later. Register it in one
/// host only (the UI host), so two processes never re-check one agency at once.
/// </summary>
public sealed class NibrsRecheckWorker : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly NibrsRecheckWorkerOptions _options;
    private readonly NibrsRecheckRetry _retry;
    private readonly ILogger<NibrsRecheckWorker> _logger;

    public NibrsRecheckWorker(
        IServiceProvider services,
        IHostApplicationLifetime lifetime,
        IOptions<NibrsRecheckWorkerOptions> options,
        ILogger<NibrsRecheckWorker> logger)
    {
        _services = services;
        _lifetime = lifetime;
        _options = options.Value;
        _retry = new NibrsRecheckRetry(_options.RetryDelay, _options.MaxRetryDelay);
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
                await RunOnceAsync(stoppingToken);
                await Task.Delay(_options.PollInterval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down: the rows stay queued, and the agency is re-checked after the next start (pages saved meanwhile
            // are found already right).
        }
    }

    /// <summary>
    /// Re-checks every agency with a row due, the one queued longest first. Returns how many agencies it re-checked with
    /// every report rebuilt.
    /// </summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        List<Due> due;
        try
        {
            using var scope = _services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            due = await db.NibrsRecheckQueue.IgnoreQueryFilters().AsNoTracking()
                .Where(q => (q.RetryAtUtc ?? q.QueuedAtUtc) <= now)
                .GroupBy(q => new { q.JurisdictionId, q.AgencyId })
                .Select(g => new Due(g.Key.JurisdictionId, g.Key.AgencyId, g.Min(q => q.QueuedAtUtc)))
                .ToListAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "The NIBRS re-check worker could not list the agencies queued. It will try again at the next interval.");
            return 0;
        }

        var done = 0;
        foreach (var agency in due.OrderBy(d => d.QueuedAtUtc))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await RecheckAsync(agency, now, cancellationToken))
                done++;
        }
        return done;
    }

    private async Task<bool> RecheckAsync(Due agency, DateTime now, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _services.CreateScope();
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(agency.JurisdictionId);
            var db = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();

            var pass = await NibrsRecheckQueueWork.RunAsync(db, agency.JurisdictionId, agency.AgencyId, now, _retry, _logger, cancellationToken);
            if (pass.Rows == 0)
                return false;
            if (pass.Failed > 0)
            {
                // Each report is logged by id where it failed; this says what happens to the agency's queue row.
                _logger.LogWarning(
                    "NIBRS re-check of agency {AgencyId}: {Failed} report(s) could not be rebuilt and were left as they were; {Changed} changed. Tried again at {RetryAtUtc:O}.",
                    agency.AgencyId, pass.Failed, pass.Changed, pass.RetryAtUtc);
                return false;
            }
            _logger.LogInformation("NIBRS re-check of agency {AgencyId} done: {Changed} report(s) changed.", agency.AgencyId, pass.Changed);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The NIBRS re-check of agency {AgencyId} stopped with an error; it is tried again later.", agency.AgencyId);
        }

        await MarkFailedAsync(agency, now, cancellationToken);
        return false;
    }

    /// <summary>Counts the pass failed in a scope of its own, so nothing of the failed pass is saved with it.</summary>
    private async Task MarkFailedAsync(Due agency, DateTime passStartedAtUtc, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _services.CreateScope();
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(agency.JurisdictionId);
            var db = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
            await NibrsRecheckQueueWork.MarkFailedAsync(db, agency.JurisdictionId, agency.AgencyId, passStartedAtUtc, _retry, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Left as it was: due again at the next poll.
            _logger.LogError(ex, "The NIBRS re-check of agency {AgencyId} could not be marked failed; the next pass tries it again.", agency.AgencyId);
        }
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

    private sealed record Due(Guid JurisdictionId, Guid AgencyId, DateTime QueuedAtUtc);
}
