using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Interfaces;

/// <summary>Settings for <see cref="InterfaceContentCleaner"/>, section <c>Interfaces:ContentCleaner</c>.</summary>
public sealed class InterfaceContentCleanerOptions
{
    public const string SectionName = "Interfaces:ContentCleaner";

    public bool Enabled { get; init; } = true;

    /// <summary>How often content past its period is looked for.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromHours(1);
}

/// <summary>
/// Keeps message content short and the record of it long (roadmap 1G.0, D32, D4). Each pass, per agency: the content of every
/// message received more than the agency's content period ago (<see cref="InterfaceSettings.ContentDays"/>) is deleted, and the
/// message keeps its summary, digest, outcome and tries, with the time its content was cleared; a message received in test
/// mode more than 7 days ago is deleted whole, content and tries with it, since it was a test result and moved no record; and a
/// crosswalk value no one has answered, last met before the period, is deleted (a message brought it: it is content too). A
/// call for service is deleted after the agency's own period for calls, when it has set one (PR 5a, D34). What a message to another system said is
/// deleted as long after it was handed over (PR 12b); the ledger's line that says it left stays.
/// </summary>
/// <remarks>
/// A hold on a record a message names (1.20R) will keep that message's content, and a hold on a call the call: no hold exists
/// yet, so nothing is skipped today. Register it in one host only (the UI host).
/// </remarks>
public sealed class InterfaceContentCleaner(
    IServiceProvider services,
    IHostApplicationLifetime lifetime,
    IOptions<InterfaceContentCleanerOptions> options,
    TimeProvider time,
    ILogger<InterfaceContentCleaner> logger) : BackgroundService
{
    private readonly InterfaceContentCleanerOptions _options = options.Value;

    /// <summary>The time between passes: the setting's, or the default for one out of its range (<see cref="HostedJobTime"/>).</summary>
    internal TimeSpan Interval { get; } = HostedJobTime.Interval(
        options.Value.Interval, new InterfaceContentCleanerOptions().Interval, $"{InterfaceContentCleanerOptions.SectionName}:Interval", logger);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled || !await WaitForStartAsync(stoppingToken))
            return;

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await RunOnceAsync(stoppingToken);
                await Task.Delay(Interval, time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>
    /// One pass over every agency with messages, received or sent, or unanswered crosswalk values. Returns what it cleared: contents, sent ones with them, and
    /// test-mode messages deleted (the unanswered values deleted are logged).
    /// </summary>
    public async Task<(int Contents, int TestMessages)> RunOnceAsync(CancellationToken cancellationToken)
    {
        List<(Guid JurisdictionId, Guid AgencyId)> agencies;
        try
        {
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            // Every agency with messages, and every one with values no one has answered (its messages can all be gone).
            agencies = (await db.InterfaceMessages.IgnoreQueryFilters().AsNoTracking()
                    .Select(m => new { m.JurisdictionId, m.AgencyId })
                    .Distinct()
                    .ToListAsync(cancellationToken))
                .Concat(await db.InterfaceCrosswalkEntries.IgnoreQueryFilters().AsNoTracking()
                    .Where(e => e.Disposition == InterfaceCrosswalkDisposition.NoneYet)
                    .Select(e => new { e.JurisdictionId, e.AgencyId })
                    .Distinct()
                    .ToListAsync(cancellationToken))
                .Concat(await db.InterfaceSentContents.IgnoreQueryFilters().AsNoTracking()
                    .Select(c => new { c.JurisdictionId, c.AgencyId })
                    .Distinct()
                    .ToListAsync(cancellationToken))
                .Select(a => (a.JurisdictionId, a.AgencyId))
                .Distinct()
                .ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The interface content cleaner could not list the agencies with messages. It will try again at the next pass.");
            return (0, 0);
        }

        await ClearExpiredSamplesAsync(cancellationToken);

        var (contents, tests) = (0, 0);
        foreach (var (jurisdictionId, agencyId) in agencies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var (cleared, deleted) = await CleanAgencyAsync(jurisdictionId, agencyId, cancellationToken);
                contents += cleared;
                tests += deleted;
                await DeleteOldCallsAsync(jurisdictionId, agencyId, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "The interface content cleaner could not clear agency {AgencyId}'s messages. It will try again at the next pass.", agencyId);
            }
        }
        return (contents, tests);
    }

    /// <summary>
    /// Deletes every mapping sample past its 30 days (D32; a sample is also deleted when a mapping of its type goes live).
    /// Returns how many; a failure is logged and tried at the next pass.
    /// </summary>
    public async Task<int> ClearExpiredSamplesAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            using var system = SystemAccess.Begin();
            using var engine = InterfaceEngineWork.Begin();
            var now = time.GetUtcNow().UtcDateTime;
            var cleared = await db.InterfaceMappingSamples.IgnoreQueryFilters().Where(s => s.ExpiresUtc <= now).ExecuteDeleteAsync(cancellationToken);
            if (cleared > 0)
                logger.LogInformation("Interface mapping samples: {Samples} deleted after {Days} days.", cleared, InterfaceMappingSample.KeptDays);
            return cleared;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The interface content cleaner could not clear expired mapping samples. It will try again at the next pass.");
            return 0;
        }
    }

    private async Task<(int Contents, int TestMessages)> CleanAgencyAsync(Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken)
    {
        using var scope = services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(jurisdictionId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        using var system = SystemAccess.Begin();
        using var engine = InterfaceEngineWork.Begin();

        var now = time.GetUtcNow().UtcDateTime;
        var contentBefore = now.AddDays(-(await InterfaceSettings.ReadAsync(db, agencyId, cancellationToken)).ContentDays);
        var testBefore = now - InterfaceMessage.TestMessagesKept;

        var messages = db.InterfaceMessages.IgnoreQueryFilters().Where(m => m.JurisdictionId == jurisdictionId && m.AgencyId == agencyId);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // A test-mode message is a test result (D4): gone whole after 7 days, its content and tries with it.
        var tests = messages.Where(m => m.TestMode && m.ReceivedUtc < testBefore).Select(m => m.Id);
        await db.InterfaceMessageContents.Where(c => c.AgencyId == agencyId && tests.Contains(c.MessageId)).ExecuteDeleteAsync(cancellationToken);
        await db.Set<InterfaceMessageAttempt>().Where(a => a.AgencyId == agencyId && tests.Contains(a.MessageId)).ExecuteDeleteAsync(cancellationToken);
        var testMessages = await messages.Where(m => m.TestMode && m.ReceivedUtc < testBefore).ExecuteDeleteAsync(cancellationToken);

        // Every other message's content after the agency's period (D32): the message keeps what it was and what became of it.
        var expired = messages.Where(m => m.ReceivedUtc < contentBefore).Select(m => m.Id);
        var contents = await db.InterfaceMessageContents
            .Where(c => c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId && expired.Contains(c.MessageId))
            .ExecuteDeleteAsync(cancellationToken);
        await messages.Where(m => m.ReceivedUtc < contentBefore && m.ContentClearedUtc == null && m.ContentDigest != null)
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.ContentClearedUtc, now), cancellationToken);

        var sent = await db.InterfaceSentContents.IgnoreQueryFilters()
            .Where(c => c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId && c.HandedOverUtc < contentBefore)
            .ExecuteDeleteAsync(cancellationToken);

        // A value of theirs no one has answered came from a message (D9) and goes with that message's content (D32), unless
        // a later message carries it again or someone answers it. An answered value is the agency's configuration and stays.
        var unanswered = await db.InterfaceCrosswalkEntries.IgnoreQueryFilters()
            .Where(e => e.JurisdictionId == jurisdictionId && e.AgencyId == agencyId && e.Disposition == InterfaceCrosswalkDisposition.NoneYet
                        && (e.LastHeldUtc == null || e.LastHeldUtc < contentBefore) && (e.AnsweredUtc == null || e.AnsweredUtc < contentBefore))
            .ExecuteDeleteAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        if (contents > 0 || sent > 0 || testMessages > 0 || unanswered > 0)
            logger.LogInformation(
                "Interface content of agency {AgencyId}: {Contents} received and {Sent} sent messages' content cleared after {Days} days, {TestMessages} test messages deleted after 7 days, {Unanswered} unanswered crosswalk values deleted.",
                agencyId, contents, sent, (now - contentBefore).Days, testMessages, unanswered);
        return (contents + sent, testMessages);
    }

    /// <summary>
    /// Deletes the agency's calls held here for more than its own period (<see cref="InterfaceSettings.CallDays"/>), each with its
    /// caller and remarks; none while the agency has set no period. Never one a report was started from, a deleted report
    /// included: it is kept as long as the report. Their messages stay, as every message does, and one audit row says how many
    /// went. A hold (1.20R's) will keep a call too: none exists yet, and the setting says so.
    /// </summary>
    private async Task<int> DeleteOldCallsAsync(Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken)
    {
        using var scope = services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(jurisdictionId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        using var system = SystemAccess.Begin();
        using var engine = InterfaceEngineWork.Begin();

        if ((await InterfaceSettings.ReadAsync(db, agencyId, cancellationToken)).CallDays is not { } days)
            return 0;

        var now = time.GetUtcNow().UtcDateTime;
        var heldBefore = now.AddDays(-days);
        // From when it came, and never less than the period from the call itself, whichever is later.
        var old = db.CallsForService.IgnoreQueryFilters().Where(c =>
            c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId && c.FirstHeldUtc < heldBefore && c.CallReceivedUtc < heldBefore
            && !db.CallIncidentLinks.IgnoreQueryFilters().Any(l => l.CallId == c.Id));
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // The caller and remarks go with their call, by the database's own cascade: deleted first, they would be lost to a call
        // a report is started from at that moment, which this leaves (or fails on, and the next pass leaves).
        var deleted = await old.ExecuteDeleteAsync(cancellationToken);
        if (deleted > 0)
        {
            db.AuditLogReadModels.Add(AuditLogEntryFactory.CreateSystemCallsDeleted(jurisdictionId, agencyId, deleted, days, heldBefore, now));
            await db.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        if (deleted > 0)
            logger.LogInformation("Calls for service of agency {AgencyId}: {Calls} deleted after {Days} days.", agencyId, deleted, days);
        return deleted;
    }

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
}
