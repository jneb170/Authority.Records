using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Interfaces;

/// <summary>Settings for <see cref="CallDraftWorker"/>, section <c>Interfaces:CallDraftWorker</c>.</summary>
public sealed class CallDraftWorkerOptions
{
    public const string SectionName = "Interfaces:CallDraftWorker";

    public bool Enabled { get; init; } = true;

    /// <summary>How often the worker looks for drafts to make.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How many drafts one pass makes, the one asked for first leading.</summary>
    public int BatchSize { get; init; } = 50;
}

/// <summary>
/// Starts the draft reports of calls dispatch marks "report needed" (roadmap 1G.0, D17), in the agencies that have chosen it: takes each
/// suggestion the inbound worker asked a draft of, oldest first, and has <see cref="CallDraftMaker"/> decide and make it, in system mode
/// pinned to the call's agency, one scope a draft. Apart from the inbound worker, so an error here never holds up a message. Register it
/// in one host only (the UI host).
/// </summary>
/// <remarks>
/// Only a live connection's drafts are made. A paused one's wait with its messages: pausing it stops both; and a retired one's stay in the
/// review queue for a person, so retiring a paused connection does not let them go. So do those of an agency that is inactive or has switched the
/// interfaces module off. An error on our side ends the try, which counts; it is made
/// again a minute later, and after three the suggestion waits for a person (<see cref="InterfaceSuggestion.MaxDraftTries"/>). It is an engine worker (D24): the
/// pass runs inside <see cref="InterfaceEngineWork"/>, where the context lets a save add the one draft and refuses any other change to a record.
/// </remarks>
public sealed class CallDraftWorker(
    IServiceProvider services,
    IHostApplicationLifetime lifetime,
    IOptions<CallDraftWorkerOptions> options,
    TimeProvider time,
    ILogger<CallDraftWorker> logger) : BackgroundService
{
    private readonly CallDraftWorkerOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled || !await WaitForStartAsync(stoppingToken))
            return;

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                // A full batch says more may be waiting (a day's file of calls): go on at once.
                if (await RunOnceAsync(stoppingToken) < _options.BatchSize)
                    await Task.Delay(_options.PollInterval, time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down: a try under way is made again once its wait is over.
        }
    }

    /// <summary>Works the drafts due now, at most a batch. Returns how many were made or left to a person.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        List<Due> due;
        try
        {
            var now = time.GetUtcNow().UtcDateTime;
            var claimedBefore = now - InterfaceSuggestion.AcceptTimeout;
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var connections = db.InterfaceConnections.IgnoreQueryFilters();
            var waiting = db.InterfaceSuggestions.IgnoreQueryFilters().AsNoTracking()
                .Where(s => s.DraftDueUtc != null && s.DraftDueUtc <= now
                            && (s.Status == InterfaceSuggestionStatus.Waiting
                                || (s.Status == InterfaceSuggestionStatus.BeingAccepted && s.ClaimedUtc <= claimedBefore))
                            && connections.Any(c => c.Id == s.ConnectionId && c.Status == InterfaceConnectionStatus.Live));
            var agencies = await ServedAsync(
                scope.ServiceProvider, await waiting.Select(s => s.AgencyId).Distinct().ToListAsync(cancellationToken), cancellationToken);
            due = await waiting.Where(s => agencies.Contains(s.AgencyId))
                .OrderBy(s => s.DraftDueUtc).ThenBy(s => s.Id)
                .Take(Math.Max(1, _options.BatchSize))
                .Select(s => new Due(s.Id, s.JurisdictionId, s.AgencyId))
                .ToListAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The call draft worker could not list the drafts to make. It will try again at the next interval.");
            return 0;
        }

        var done = 0;
        foreach (var suggestion in due)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await MakeAsync(suggestion, cancellationToken))
                done++;
        }
        return done;
    }

    /// <summary>
    /// Which of the agencies a draft is made for now: active, with the interfaces module on. What is due in another waits, as its messages out
    /// do (<see cref="OutboundDeliveryWorker"/>); by the time it is served again a call may be too old for a draft.
    /// </summary>
    private static async Task<List<Guid>> ServedAsync(IServiceProvider scope, List<Guid> agencies, CancellationToken cancellationToken)
    {
        var directory = scope.GetRequiredService<IAgencyDirectory>();
        var modules = scope.GetRequiredService<IAgencyModules>();
        var served = new List<Guid>();
        foreach (var agencyId in agencies)
        {
            if (modules.IsEnabled(agencyId, ModuleCatalog.Interfaces)
                && await directory.FindAsync(agencyId, cancellationToken) is { IsActive: true })
                served.Add(agencyId);
        }
        return served;
    }

    /// <summary>One draft, in a scope of its own. True when it was made or left to a person.</summary>
    private async Task<bool> MakeAsync(Due due, CancellationToken cancellationToken)
    {
        using var scope = services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(due.JurisdictionId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        using var system = SystemAccess.Begin();
        using var engine = InterfaceEngineWork.Begin();
        try
        {
            var result = await scope.ServiceProvider.GetRequiredService<CallDraftMaker>()
                .MakeAsync(db, due.SuggestionId, due.JurisdictionId, due.AgencyId, cancellationToken);
            if (result != CallDraftResult.NotDue)
                logger.LogInformation("Draft of suggestion {SuggestionId}: {Result}.", due.SuggestionId, result);
            return result != CallDraftResult.NotDue;
        }
        catch (DbUpdateConcurrencyException)
        {
            // A person answered it, dispatch sent the call again, or another worker has it: whichever it was decides.
            logger.LogInformation("Draft of suggestion {SuggestionId}: it changed while the draft was being made, and none was.", due.SuggestionId);
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The try is counted already, and made again after its wait. By its type only: a database's message can quote a call's number.
            logger.LogError("Draft of suggestion {SuggestionId} could not be made ({ErrorType}). It is tried again, then left to a person.",
                due.SuggestionId, ex.GetType().FullName);
            return false;
        }
    }

    /// <summary>True once the host has started (after migrations and the start-up steps); false if it is stopping first.</summary>
    private async Task<bool> WaitForStartAsync(CancellationToken stoppingToken)
    {
        if (lifetime.ApplicationStarted.IsCancellationRequested)
            return true;

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var onStarted = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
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

    private sealed record Due(Guid SuggestionId, Guid JurisdictionId, Guid AgencyId);
}
