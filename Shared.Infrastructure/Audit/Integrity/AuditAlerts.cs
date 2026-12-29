using System.Collections.Concurrent;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Audit.Integrity;

/// <summary>
/// Opens and refreshes the audit alerts (roadmap 1.4 PR 5e; spec, "Alerting"; CJIS AU-5) in the accounts database. An
/// alert opens, or is refreshed when one of the same kind is open for the same log (and break, or thing told: <see cref="AuditAlert.KeyFor"/>), as a critical log line, an
/// <see cref="IntegrityActions.AlertOpened"/> row (a break's own <see cref="IntegrityActions.BreakDetected"/> row stands for
/// its alert), and a post to the webhook within a minute (<see cref="AuditAlertWebhook"/>).
/// </summary>
/// <remarks>
/// A failed audit write is <see cref="Raise">raised</see> without waiting: the request that failed has already waited for its
/// row, and the accounts database is written by <see cref="AuditAlertService"/> within seconds. What is raised and not yet
/// written is kept (a bounded set of alerts, each counted) until a write succeeds, so an accounts database that is down for
/// a while loses no kind of alert, only the count of a flood beyond the bound.
/// </remarks>
public sealed class AuditAlertBook(
    IServiceScopeFactory scopes, AuditKeyRing keys, TimeProvider time, ILogger<AuditAlertBook> logger)
{
    public const string Writer = "AuditAlerts";

    /// <summary>Distinct alerts kept while they cannot be written.</summary>
    internal const int MaxPending = 1000;

    private sealed record Pending(string Kind, string? ChainId, string? Detail, DateTime FirstUtc, int Count);

    private readonly ConcurrentDictionary<string, Pending> _pending = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// Raises an alert that is written in the background (<see cref="FlushAsync"/>): never throws, never waits. Used on a
    /// request's path, where the accounts database must not hold the answer up.
    /// </summary>
    public void Raise(string kind, string? chainId, string? detail)
    {
        try
        {
            var key = AuditAlert.KeyFor(kind, chainId, null, detail);
            var now = time.GetUtcNow().UtcDateTime;
            if (_pending.Count >= MaxPending && !_pending.ContainsKey(key))
            {
                logger.LogCritical("Audit alert {Kind} on {Log} could not be kept: {Max} alerts are waiting to be recorded.",
                    kind, AuditChainNames.Describe(chainId), MaxPending);
                return;
            }
            _pending.AddOrUpdate(key, _ => new Pending(kind, chainId, detail, now, 1), (_, p) => p with { Count = p.Count + 1 });
        }
        catch (Exception exception)
        {
            logger.LogCritical(exception, "Audit alert {Kind} could not be raised.", kind);
        }
    }

    /// <summary>
    /// Opens or refreshes the alert now (<see cref="OpenOrRefreshAsync"/>); when the accounts database cannot take it, raises
    /// it to be written later. Never throws, but for the caller's own cancellation.
    /// </summary>
    public async Task OpenOrRaiseAsync(string kind, string? chainId, string? detail, CancellationToken cancellationToken)
    {
        try
        {
            await OpenOrRefreshAsync(kind, chainId, null, detail, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(exception, "Audit alert {Kind} could not be recorded now; it is tried again shortly.", kind);
            Raise(kind, chainId, detail);
        }
    }

    /// <summary>
    /// Whether an alert of this kind that says one of these things was opened on the log since then, acknowledged or not: for whoever finds the same
    /// thing again and would tell of it a second time. Where that cannot be read the answer is no, so that a thing is told twice sooner than never.
    /// </summary>
    public async Task<bool> WasOpenedSinceAsync(
        string kind, string? chainId, IReadOnlyCollection<string> details, DateTime sinceUtc, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<AuthDbContext>().AuditAlerts.AsNoTracking()
                .AnyAsync(a => a.Kind == kind && a.ChainId == chainId && a.OpenedUtc >= sinceUtc && details.Contains(a.Detail), cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(exception, "Whether audit alert {Kind} was opened before could not be read; it is opened again.", kind);
            return false;
        }
    }

    /// <summary>The raised alerts not yet written.</summary>
    internal int PendingCount => _pending.Count;

    /// <summary>
    /// Writes the alerts raised since the last flush, and those raised while it writes them (an alert's own
    /// <see cref="IntegrityActions.AlertOpened"/> row that cannot be written raises one on its change log), a few passes at
    /// most. One that cannot be written is kept for the next flush.
    /// </summary>
    public async Task FlushAsync(CancellationToken cancellationToken)
    {
        for (var pass = 0; pass < 3 && !_pending.IsEmpty; pass++)
        {
            foreach (var key in _pending.Keys.ToList())
            {
                if (!_pending.TryRemove(key, out var pending))
                    continue;
                try
                {
                    await OpenOrRefreshAsync(pending.Kind, pending.ChainId, null, pending.Detail, cancellationToken, pending.Count, pending.FirstUtc);
                }
                catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    logger.LogError(exception, "Audit alert {Kind} on {Log} could not be recorded yet; it is tried again shortly.",
                        pending.Kind, AuditChainNames.Describe(pending.ChainId));
                    _pending.AddOrUpdate(key, pending, (_, newer) => newer with { FirstUtc = pending.FirstUtc, Count = newer.Count + pending.Count });
                    return;
                }
            }
        }
    }

    /// <summary>
    /// Opens the alert, or refreshes the one that is open under the same key (<see cref="AuditAlert.KeyFor"/>; <paramref name="seen"/> more times).
    /// Returns the alert and whether it was opened now. Throws when the accounts database cannot be written. One raised
    /// earlier and written only now opens at <paramref name="firstSeenUtc"/>, when it was first seen.
    /// </summary>
    public async Task<(AuditAlert Alert, bool Opened)> OpenOrRefreshAsync(
        string kind, string? chainId, Guid? breakId, string? detail, CancellationToken cancellationToken, int seen = 1,
        DateTime? firstSeenUtc = null)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                var now = time.GetUtcNow().UtcDateTime;
                await using var scope = scopes.CreateAsyncScope();
                var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
                var openKey = AuditAlert.KeyFor(kind, chainId, breakId, detail);
                var open = await auth.AuditAlerts.FirstOrDefaultAsync(a => a.OpenKey == openKey, cancellationToken);
                if (open is { AcknowledgedUtc: not null })
                {
                    // The open key is not part of the MAC: one put back on an acknowledged alert by hand would take in every
                    // later alert of its kind unseen (review round 2). It is taken off, and a new alert opens.
                    logger.LogCritical(
                        "The acknowledged audit alert {AlertId} held the open key of {Kind} on {Log}: it was altered in the accounts database. A new alert opens.",
                        open.Id, kind, AuditChainNames.Describe(chainId));
                    open.ReleaseOpenKey();
                    await auth.SaveChangesAsync(cancellationToken);
                    open = null;
                }
                if (open is not null)
                {
                    for (var i = 0; i < seen; i++)
                        open.Refresh(now);
                    try
                    {
                        await auth.SaveChangesAsync(cancellationToken);
                    }
                    catch (DbUpdateConcurrencyException) when (attempt == 1)
                    {
                        // Acknowledged at this moment: open a new one.
                        continue;
                    }
                    return (open, false);
                }

                // An alert must open even when no integrity key can be read (that may be what is wrong): it is then unsigned,
                // and reads as open until it is acknowledged under a key.
                AuditIntegrityKey? key = null;
                try
                {
                    key = await keys.CurrentAsync(cancellationToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogError(exception, "No audit integrity key could be read to sign the alert {Kind}; it is recorded unsigned.", kind);
                }
                var alert = AuditAlert.Open(kind, chainId, breakId, detail, firstSeenUtc is { } first && first < now ? first : now, key);
                for (var i = 1; i < seen; i++)
                    alert.Refresh(now);
                auth.AuditAlerts.Add(alert);
                try
                {
                    await auth.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateException exception) when (attempt == 1 && AuditIntegrityReads.IsUniqueViolation(exception))
                {
                    // Another process opened it at the same moment: refresh that one.
                    continue;
                }

                logger.LogCritical(
                    "Audit alert opened: {Kind} on {Log} ({ChainId}). {Detail} It stays open until an audit manager acknowledges it.",
                    kind, AuditChainNames.Describe(chainId), chainId, AuditAlertKinds.IsToldToTheAgencyAlone(kind) ? "What it says is on the agency's audit page." : detail);
                if (kind != AuditAlertKinds.Break)
                {
                    var (jurisdictionId, agencyId) = AuditChainNames.Owner(chainId);
                    await AuditIntegrityRows.WriteAsync(scopes, logger, IntegrityActions.AlertOpened, Writer, "Critical",
                        jurisdictionId, agencyId,
                        $"Audit alert opened: {AuditAlertKinds.Describe(kind).ToLowerInvariant()} ({AuditChainNames.Describe(chainId)}).",
                        new { alertId = alert.Id, kind, chainId, detail = alert.Detail },
                        CancellationToken.None);
                }
                return (alert, true);
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>
/// The host's audit writer, opening a <see cref="AuditAlertKinds.WriteFailed"/> alert on the failed row's log whenever a
/// row cannot be written (D9, D10; CJIS AU-5), then reporting the failure to its caller as before. Not when the row is
/// there already (a second process's drain wrote it with the same id) or the host is stopping.
/// </summary>
internal sealed class AlertingAuditWriter(
    AppDbContextAuditWriter inner, AuditAlertBook alerts, IHostApplicationLifetime? lifetime = null) : IAuditWriter
{
    public async Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken)
    {
        try
        {
            await inner.WriteAsync(entry, cancellationToken);
        }
        catch (Exception exception) when (!AuditIntegrityReads.IsUniqueViolation(exception)
                                          && lifetime?.ApplicationStopping.IsCancellationRequested != true)
        {
            // The request's name and the failure's type only: an exception's message can hold a value or a host's name.
            alerts.Raise(AuditAlertKinds.WriteFailed, AuditChains.For(entry.Category, entry.JurisdictionId, entry.AgencyId),
                $"A {entry.Category} entry ({entry.RequestName ?? entry.EventType}) could not be written: {exception.GetType().Name}.");
            throw;
        }
    }
}

/// <summary>
/// Looks for what no single write sees (roadmap 1.4 PR 5e): the sealer more than 15 minutes behind, the verifier not
/// completing a run in 48 hours, and a break recorded with no alert (one found before alerts existed, or whose alert could
/// not be written), then writes the alerts raised meanwhile and posts what is due to the webhook.
/// </summary>
public sealed class AuditAlertMonitor(
    IServiceScopeFactory scopes,
    AuditAlertBook alerts,
    AuditChainSealer sealer,
    AuditEpochService epochs,
    AuditKeyRing keys,
    AuditAlertWebhook webhook,
    TimeProvider time,
    ILogger<AuditAlertMonitor> logger)
{
    /// <summary>When this process began watching: the scheduled verifier's first run comes minutes after it.</summary>
    private readonly DateTime _startedUtc = time.GetUtcNow().UtcDateTime;

    /// <summary>
    /// Writes the alerts raised meanwhile, looks for the sealer behind, the verifier overdue and breaks with no alert, and,
    /// with <paramref name="notify"/>, posts what is due to the webhook. The host's service posts in a loop of its own, so a
    /// webhook that does not answer never holds the alerts up.
    /// </summary>
    public async Task CheckAsync(CancellationToken cancellationToken, bool notify = true)
    {
        await alerts.FlushAsync(cancellationToken);
        await Step("the sealer", () => CheckSealerAsync(cancellationToken));
        await Step("the verifier", () => CheckVerifierAsync(cancellationToken));
        await Step("the breaks", () => CheckBreaksAsync(cancellationToken));
        if (notify)
            await Step("the webhook", () => webhook.NotifyDueAsync(cancellationToken));

        async Task Step(string what, Func<Task> step)
        {
            try
            {
                await step();
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                logger.LogError(exception, "Checking {What} for audit alerts failed; it is checked again shortly.", what);
            }
        }
    }

    /// <summary>
    /// Behind when the sealer has not caught up for 15 minutes and a row has waited that long: a row the sealer passes over
    /// (one that cannot be read, reported as a break) does not keep it behind.
    /// </summary>
    private async Task CheckSealerAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        if (now - sealer.CaughtUpUtc < AuditAlertThresholds.SealerBehind)
            return;
        var waitedSince = now - AuditAlertThresholds.SealerBehind;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (!await db.Set<AuditLogReadModel>().IgnoreQueryFilters().AnyAsync(r => r.ChainSequence == null && r.OccurredOnUtc <= waitedSince, cancellationToken))
            return;
        await alerts.OpenOrRefreshAsync(AuditAlertKinds.SealerBehind, null, null,
            $"Audit entries have waited more than {AuditAlertThresholds.SealerBehind.TotalMinutes:N0} minutes to be sealed; the sealer last caught up at {sealer.CaughtUpUtc:u}.",
            cancellationToken);
    }

    /// <summary>
    /// Overdue when the verifier's last completed run over every chain (its MAC checking out) is more than 48 hours old, or,
    /// with none, the current epoch began more than 48 hours ago. With no record of a run at all (an installation upgraded to
    /// PR 5e, whose epoch began long before), from this process's start too, so the upgrade does not open an alert minutes
    /// before the scheduled run's first; a record that does not check out still counts from the epoch's start.
    /// </summary>
    private async Task CheckVerifierAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var epoch = await epochs.CurrentAsync(cancellationToken);
        if (epoch.Number == 0)
            return;
        var last = await AuditVerifierRuns.LastCompletedAsync(scopes, keys, cancellationToken);
        DateTime since;
        if (last is { } completed)
            since = completed;
        else
        {
            await using var scope = scopes.CreateAsyncScope();
            var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            since = await auth.AuditEpochs.AsNoTracking().Where(e => e.Number == epoch.Number).Select(e => e.StartedUtc).FirstOrDefaultAsync(cancellationToken);
            if (since < _startedUtc && !await auth.AuditVerifierRuns.AsNoTracking().AnyAsync(r => r.Name == AuditVerifierRun.Scheduled, cancellationToken))
                since = _startedUtc;
        }
        if (now - since < AuditAlertThresholds.VerifierOverdue)
            return;
        await alerts.OpenOrRefreshAsync(AuditAlertKinds.VerifierOverdue, null, null,
            last is null
                ? $"The audit verification has not completed a run in epoch {epoch.Number} since {since:u}."
                : $"The audit verification last completed a run at {since:u}.",
            cancellationToken);
    }

    /// <summary>
    /// Every break the application recorded (its record's MAC checks out) that is not acknowledged has an open alert: one
    /// recorded before alerts existed, or whose alert could not be written then, is given one. A record that does not check
    /// out was not written by the application, or was altered: the verifier replaces it when it finds the break again.
    /// </summary>
    private async Task CheckBreaksAsync(CancellationToken cancellationToken)
    {
        // Page by when each was found (then its id), so records that do not check out, which never get an alert, cannot keep
        // the ones that do from being reached. A bounded number of pages each check: the rest are reached on the next. A break
        // given its alert meanwhile leaves the set, so the next page may pass over one; the next check reaches it.
        for (var page = 0; page < BreakPages; page++)
        {
            List<AuditChainBreak> unalerted;
            await using (var scope = scopes.CreateAsyncScope())
            {
                var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
                unalerted = await auth.AuditChainBreaks.AsNoTracking()
                    .Where(b => b.AcknowledgedUtc == null && !auth.AuditAlerts.Any(a => a.BreakId == b.Id && a.AcknowledgedUtc == null))
                    .OrderBy(b => b.DetectedUtc).ThenBy(b => b.Id)
                    .Skip(page * BreakPageSize)
                    .Take(BreakPageSize)
                    .ToListAsync(cancellationToken);
            }
            var opened = 0;
            foreach (var found in unalerted)
            {
                if (!await AuditBreakReporter.ChecksOutAsync(keys, found, cancellationToken))
                    continue;
                await alerts.OpenOrRefreshAsync(AuditAlertKinds.Break, found.ChainId, found.Id, AuditBreakReporter.AlertDetail(found), cancellationToken);
                opened++;
            }
            // Those given an alert left the set: the next page starts that much earlier.
            if (unalerted.Count < BreakPageSize || opened > 0)
                return;
        }
    }

    private const int BreakPageSize = 500;
    private const int BreakPages = 20;
}

/// <summary>Reads and records the verifier's last completed run (<see cref="AuditVerifierRun"/>).</summary>
internal static class AuditVerifierRuns
{
    /// <summary>When the scheduled run last completed, when its record's MAC checks out; null otherwise.</summary>
    public static async Task<DateTime?> LastCompletedAsync(IServiceScopeFactory scopes, AuditKeyRing keys, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var run = await auth.AuditVerifierRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Name == AuditVerifierRun.Scheduled, cancellationToken);
        if (run is null)
            return null;
        var (state, key) = await keys.FindAsync(run.KeyId, cancellationToken);
        return state == AuditKeyState.Available && key!.Verifies(run.Canonical(run.KeyId), run.Mac) ? run.CompletedUtc : null;
    }

    public static async Task RecordAsync(
        IServiceScopeFactory scopes, AuditKeyRing keys, int epoch, AuditVerificationResult result, DateTime nowUtc, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var run = await auth.AuditVerifierRuns.FirstOrDefaultAsync(r => r.Name == AuditVerifierRun.Scheduled, cancellationToken);
        if (run is null)
        {
            run = AuditVerifierRun.Create(AuditVerifierRun.Scheduled);
            auth.AuditVerifierRuns.Add(run);
        }
        run.Record(epoch, result.Chains, result.Entries, result.Breaks, nowUtc, await keys.CurrentAsync(cancellationToken));
        await auth.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>
/// Posts each open alert to <c>Audit:AlertWebhookUrl</c>, when the host sets one, within a minute of its opening (spec,
/// "Notification"): a JSON body with only the alert's kind, when it opened and the host's name (<c>Audit:AlertHostName</c>,
/// or the machine's), so the receiver learns that something needs looking at and nothing of what. A post that fails is tried
/// again with a growing delay, up to an hour between tries, while the alert stays open.
/// </summary>
public sealed class AuditAlertWebhook(
    IServiceScopeFactory scopes, IConfiguration configuration, TimeProvider time, ILogger<AuditAlertWebhook> logger,
    IHttpClientFactory? clients = null)
{
    public const string ClientName = "AuditAlertWebhook";
    public const string UrlSetting = "Audit:AlertWebhookUrl";
    public const string HostNameSetting = "Audit:AlertHostName";

    private static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LongestRetry = TimeSpan.FromHours(1);

    private bool _warnedInvalid;

    /// <summary>Posts the alerts due; returns how many the webhook took.</summary>
    public async Task<int> NotifyDueAsync(CancellationToken cancellationToken)
    {
        var url = configuration[UrlSetting];
        if (string.IsNullOrWhiteSpace(url) || clients is null)
            return 0;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var target) || target.Scheme is not ("https" or "http"))
        {
            if (!_warnedInvalid)
                logger.LogError("{Setting} is not an absolute http or https address; audit alerts are not posted.", UrlSetting);
            _warnedInvalid = true;
            return 0;
        }

        var host = configuration[HostNameSetting] is { Length: > 0 } named ? named : Environment.MachineName;
        var now = time.GetUtcNow().UtcDateTime;
        await using var scope = scopes.CreateAsyncScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var due = await auth.AuditAlerts
            .Where(a => a.AcknowledgedUtc == null && a.NotifiedUtc == null && (a.NextNotifyUtc == null || a.NextNotifyUtc <= now))
            .OrderBy(a => a.OpenedUtc)
            .Take(20)
            .ToListAsync(cancellationToken);
        var client = clients.CreateClient(ClientName);
        var taken = 0;
        foreach (var alert in due)
        {
            bool ok;
            try
            {
                using var response = await client.PostAsJsonAsync(target,
                    new AuditAlertNotice(alert.Kind, alert.OpenedUtc, host), cancellationToken);
                ok = response.IsSuccessStatusCode;
                if (!ok)
                    logger.LogWarning("The audit alert webhook answered {Status}; alert {AlertId} is posted again later.", (int)response.StatusCode, alert.Id);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                ok = false;
                logger.LogWarning("The audit alert webhook could not be reached ({Error}); alert {AlertId} is posted again later.", exception.GetType().Name, alert.Id);
            }

            if (ok)
            {
                alert.Notified(time.GetUtcNow().UtcDateTime);
                taken++;
            }
            else
            {
                var delay = TimeSpan.FromTicks(Math.Min(LongestRetry.Ticks, FirstRetry.Ticks << Math.Min(alert.NotifyAttempts, 16)));
                alert.NotifyFailed(time.GetUtcNow().UtcDateTime + delay);
            }
            try
            {
                await auth.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Acknowledged meanwhile: nothing more to post for it. Only it is let go: the alerts still to post stay
                // tracked, so their own posts are saved and not posted again.
                auth.Entry(alert).State = EntityState.Detached;
            }
        }
        return taken;
    }
}

/// <summary>The webhook's body: the alert's kind, when it opened and the host's name, and nothing else.</summary>
public sealed record AuditAlertNotice(string Kind, DateTime OpenedUtc, string Host);

/// <summary>
/// Runs the alert monitor every few seconds, so alerts raised on a request's path are recorded within seconds, and, in a
/// loop of its own, the webhook, so they are posted within a minute and a webhook that does not answer holds nothing up.
/// </summary>
internal sealed class AuditAlertService(AuditAlertMonitor monitor, AuditAlertWebhook webhook, ILogger<AuditAlertService> logger)
    : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(15);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(
        LoopAsync("Checking for audit alerts", () => monitor.CheckAsync(stoppingToken, notify: false), stoppingToken),
        LoopAsync("Posting audit alerts to the webhook", () => webhook.NotifyDueAsync(stoppingToken), stoppingToken));

    private async Task LoopAsync(string what, Func<Task> step, CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await step();
                }
                catch (Exception exception) when (exception is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(exception, "{What} failed; it runs again shortly.", what);
                }
                await Task.Delay(Every, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }
}
