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

/// <summary>Settings for <see cref="AcceptanceWorker"/>, section <c>Interfaces:AcceptanceWorker</c>.</summary>
public sealed class AcceptanceWorkerOptions
{
    public const string SectionName = "Interfaces:AcceptanceWorker";

    public bool Enabled { get; init; } = true;

    /// <summary>How often the worker looks for suggestions to answer.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How many one pass answers, the one asked for first leading.</summary>
    public int BatchSize { get; init; } = 50;
}

/// <summary>
/// Answers the suggestions the engine is to answer itself (roadmap 1G.0, D17; PR 22, automatic acceptance): starts the draft reports of
/// calls dispatch marks "report needed", and writes dispatch's corrections on reports, each on the connections whose rule for that kind
/// of data is on. It takes each suggestion the inbound worker asked it for, live traffic before what came in a batch and then the oldest first, and has <see cref="CallDraftMaker"/> or
/// <see cref="CallChangeApplier"/> decide and make it, in system mode pinned to the call's agency, one scope a suggestion. Apart from the inbound worker, so an error here never holds up a message. Register it
/// in one host only (the UI host).
/// </summary>
/// <remarks>
/// Only a live connection's are answered. A paused one's wait with its messages: pausing it stops both; and a retired one's stay in the
/// review queue for a person, so retiring a paused connection does not let them go. So do those of an agency that is inactive or has switched the
/// interfaces module off. An error on our side ends the try, which counts; it is made
/// again a minute later, and after three the suggestion waits for a person (<see cref="InterfaceSuggestion.MaxDraftTries"/>). It is an engine worker (D24): the
/// pass runs inside <see cref="InterfaceEngineWork"/>, where the context lets a save add the one draft, or make the one correction, and refuses
/// any other change to a record.
/// </remarks>
public sealed class AcceptanceWorker(
    IServiceProvider services,
    IHostApplicationLifetime lifetime,
    IOptions<AcceptanceWorkerOptions> options,
    TimeProvider time,
    ILogger<AcceptanceWorker> logger) : BackgroundService
{
    private readonly AcceptanceWorkerOptions _options = options.Value;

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

    /// <summary>Works the suggestions due now, at most a batch. Returns how many were answered or left to a person.</summary>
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
            // Every filter is off here (the pass works for all agencies), so the one on known names is asked for in words: a suggestion of
            // a kind or status a later release stored is not this release's to answer (A26).
            var waiting = db.InterfaceSuggestions.IgnoreQueryFilters().AsNoTracking()
                .Where(SuggestionNames.Known)
                .Where(s => s.DraftDueUtc != null && s.DraftDueUtc <= now
                            && (s.Status == InterfaceSuggestionStatus.Waiting
                                || (s.Status == InterfaceSuggestionStatus.BeingAccepted && s.ClaimedUtc <= claimedBefore))
                            && connections.Any(c => c.Id == s.ConnectionId && c.Status == InterfaceConnectionStatus.Live));
            var agencies = await ServedAsync(
                scope.ServiceProvider, await waiting.Select(s => s.AgencyId).Distinct().ToListAsync(cancellationToken), cancellationToken);
            due = await waiting.Where(s => agencies.Contains(s.AgencyId))
                // What a system sends now goes before a batch: a file of thousands does not hold up tonight's calls (PR 23, A28). A confirmed batch is
                // due at one moment: its reports are started, and so numbered, in the order its records were processed.
                .OrderBy(s => s.AcceptanceBatchId != null).ThenBy(s => s.DraftDueUtc).ThenBy(s => s.MadeUtc).ThenBy(s => s.Id)
                .Take(Math.Max(1, _options.BatchSize))
                .Select(s => new Due(s.Id, s.Kind, s.JurisdictionId, s.AgencyId))
                .ToListAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The acceptance worker could not list the suggestions to answer. It will try again at the next interval.");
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
    /// Which of the agencies it works for now: active, with the interfaces module on. What is due in another waits, as its messages out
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

    /// <summary>One suggestion, in a scope of its own. True when it was answered or left to a person.</summary>
    private async Task<bool> MakeAsync(Due due, CancellationToken cancellationToken)
    {
        using var scope = services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(due.JurisdictionId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        using var system = SystemAccess.Begin();
        using var engine = InterfaceEngineWork.Begin();
        try
        {
            var result = due.Kind == InterfaceSuggestionKind.ReportChange
                ? await scope.ServiceProvider.GetRequiredService<CallChangeApplier>()
                    .ApplyAsync(db, due.SuggestionId, due.JurisdictionId, due.AgencyId, cancellationToken)
                : await scope.ServiceProvider.GetRequiredService<CallDraftMaker>()
                    .MakeAsync(db, due.SuggestionId, due.JurisdictionId, due.AgencyId, cancellationToken);
            if (result != EngineAnswerResult.NotDue)
                logger.LogInformation("Suggestion {SuggestionId} ({Kind}), answered automatically: {Result}.", due.SuggestionId, due.Kind, result);
            return result != EngineAnswerResult.NotDue;
        }
        catch (DbUpdateConcurrencyException)
        {
            // A person answered it or changed the report, dispatch sent the call again, or another worker has it: whichever it was decides. A
            // try is made again after its wait, and finds what they left.
            logger.LogInformation("Suggestion {SuggestionId} ({Kind}) changed, or its report did, while it was being answered automatically.", due.SuggestionId, due.Kind);
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The try is counted already, and made again after its wait. By its type only: a database's message can quote a call's number.
            logger.LogError("Suggestion {SuggestionId} could not be answered automatically ({ErrorType}). It is tried again, then left to a person.",
                due.SuggestionId, ex.GetType().FullName);
            await NoteTryFailedAsync(due, cancellationToken);
            return false;
        }
    }

    /// <summary>
    /// Says on the suggestion that its try failed, in a scope and a save of its own: the one that failed holds what could not be saved. So the connection's next
    /// acceptance counts it at once, and the fifth in a row stops a large file there (<see cref="InterfaceSuggestion.NoteTryFailed"/>). Where even this
    /// cannot be saved, the try is counted once its wait is over, as it was before.
    /// </summary>
    private async Task NoteTryFailedAsync(Due due, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = services.CreateScope();
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(due.JurisdictionId);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (await db.InterfaceSuggestions.IgnoreQueryFilters([QueryFilterNames.Agency])
                    .FirstOrDefaultAsync(s => s.Id == due.SuggestionId && s.AgencyId == due.AgencyId, cancellationToken) is not { } suggestion)
                return;
            suggestion.NoteTryFailed(time.GetUtcNow().UtcDateTime);
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("That the try at suggestion {SuggestionId} failed could not be noted ({ErrorType}).", due.SuggestionId, ex.GetType().FullName);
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

    private sealed record Due(Guid SuggestionId, InterfaceSuggestionKind Kind, Guid JurisdictionId, Guid AgencyId);
}
