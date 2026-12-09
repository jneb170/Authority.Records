using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Nibrs.Submissions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Nibrs;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Nibrs;

/// <summary>Settings for <see cref="NibrsSubmissionWorker"/>, section <c>NibrsSubmissions</c>.</summary>
public sealed class NibrsSubmissionWorkerOptions
{
    public const string SectionName = "NibrsSubmissions";

    public bool Enabled { get; init; } = true;

    /// <summary>How often the worker looks for submissions asked for and not yet built.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(5);
}

/// <summary>
/// Builds the NIBRS submissions agencies ask for (roadmap 1.15, D18): <c>PrepareNibrsSubmissionCommand</c> (PR 4b) creates
/// a submission <see cref="NibrsSubmissionStatus.Preparing"/> and returns at once, and this worker finds it and runs
/// <see cref="NibrsSubmissionPreparation"/>, which reads every record of the agency in system mode, with no user, pinned to
/// the submission's agency. One scope per submission. An exception marks the submission
/// <see cref="NibrsSubmissionStatus.Failed"/> with a reason that names no record (the error itself goes to the log, by
/// ids). A submission found preparing, after a crash or a restart, is built again from nothing: nothing of a run is saved
/// until it ends. Register it in one host only (the UI host), so two processes never build one submission at once.
/// </summary>
public sealed class NibrsSubmissionWorker : BackgroundService
{
    /// <summary>What a failed submission says when the error was not one the preparation names: the details are in the log.</summary>
    public const string FailedReason =
        "The preparation stopped with an error; the details are in the application log. Discard it and prepare the month again.";

    private readonly IServiceProvider _services;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly NibrsSubmissionWorkerOptions _options;
    private readonly ILogger<NibrsSubmissionWorker> _logger;

    public NibrsSubmissionWorker(
        IServiceProvider services,
        IHostApplicationLifetime lifetime,
        IOptions<NibrsSubmissionWorkerOptions> options,
        ILogger<NibrsSubmissionWorker> logger)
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
                await RunOnceAsync(stoppingToken);
                await Task.Delay(_options.PollInterval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down: a submission part built stays preparing and is built again from nothing after the next start.
        }
    }

    /// <summary>
    /// Builds every submission found preparing, each agency's in the order it asked for them (<c>Sequence</c> is a running
    /// number per agency, so it orders nothing between agencies). Returns how many it prepared or failed.
    /// </summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        List<Waiting> waiting;
        try
        {
            using var scope = _services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            waiting = await db.NibrsSubmissions.IgnoreQueryFilters().AsNoTracking()
                .Where(s => s.Status == NibrsSubmissionStatus.Preparing)
                .OrderBy(s => s.Sequence)
                .Select(s => new Waiting(s.Id, s.JurisdictionId, s.AgencyId))
                .ToListAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "The NIBRS submission worker could not list the submissions waiting. It will try again at the next interval.");
            return 0;
        }

        var done = 0;
        foreach (var submission in waiting)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await BuildAsync(submission, cancellationToken))
                done++;
        }
        return done;
    }

    private async Task<bool> BuildAsync(Waiting submission, CancellationToken cancellationToken)
    {
        string reason;
        try
        {
            using var scope = _services.CreateScope();
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(submission.JurisdictionId);
            var db = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();

            // The clerk's additions (D3 (f)) are stored with the request by PR 4b's command; until then, none.
            var result = await NibrsSubmissionPreparation.RunAsync(
                db, submission.JurisdictionId, submission.Id, NibrsPreparationInputs.None, _logger, cancellationToken);
            foreach (var failure in result.Failures)
            {
                _logger.LogError(failure.Error,
                    "NIBRS submission {SubmissionId}: the report of {SourceKind} {SourceId} could not be built; it is held and stays due.",
                    submission.Id, failure.Kind, failure.Id);
            }
            if (result.Outcome == NibrsPreparationOutcome.Prepared)
            {
                _logger.LogInformation(
                    "NIBRS submission {SubmissionId} of agency {AgencyId} prepared: {Items} items, {Held} held, {Lines} lines.",
                    submission.Id, submission.AgencyId, result.Items, result.Held, result.FileLines);
            }
            return result.Outcome == NibrsPreparationOutcome.Prepared;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (NibrsPreparationRefusedException refused)
        {
            _logger.LogWarning("NIBRS submission {SubmissionId} of agency {AgencyId} can't be prepared: {Reason}",
                submission.Id, submission.AgencyId, refused.Message);
            reason = refused.Message;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "NIBRS submission {SubmissionId} of agency {AgencyId} failed while it was prepared.", submission.Id, submission.AgencyId);
            reason = FailedReason;
        }

        return await MarkFailedAsync(submission, reason, cancellationToken);
    }

    /// <summary>Marks the submission failed in a scope of its own, so nothing of the failed run is saved with it.</summary>
    private async Task<bool> MarkFailedAsync(Waiting submission, string reason, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _services.CreateScope();
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(submission.JurisdictionId);
            var db = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
            using var system = SystemAccess.Begin();
            var row = await db.NibrsSubmissions.SingleOrDefaultAsync(
                s => s.Id == submission.Id && s.JurisdictionId == submission.JurisdictionId && s.AgencyId == submission.AgencyId, cancellationToken);
            if (row is null || row.Status != NibrsSubmissionStatus.Preparing)
                return false;
            row.MarkFailed(reason, DateTime.UtcNow);
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Left preparing: the next pass builds it again.
            _logger.LogError(ex, "NIBRS submission {SubmissionId} could not be marked failed; the next pass tries it again.", submission.Id);
            return false;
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

    private sealed record Waiting(Guid Id, Guid JurisdictionId, Guid AgencyId);
}
