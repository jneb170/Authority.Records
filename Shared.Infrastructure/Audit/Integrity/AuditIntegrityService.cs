using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Audit.Integrity;

/// <summary>
/// The audit trail's integrity for the application (roadmap 1.4 PR 5e, <see cref="IAuditIntegrity"/>): what the chain
/// heads, the verifier's progress, the retention checkpoints, the breaks and the alerts in the accounts database say, for
/// one scope; an on-demand verification; and the acknowledgement of an alert. What a reader is shown of it is the
/// application's decision (<c>GetAuditStatusQuery</c>).
/// </summary>
internal sealed class AuditIntegrityService(
    IServiceScopeFactory scopes,
    AuditKeyRing keys,
    AuditEpochService epochs,
    AuditChainVerifier verifier,
    IAuditWriter writer,
    TimeProvider time,
    ILogger<AuditIntegrityService> logger) : IAuditIntegrity
{
    public const string Writer = "AuditAlerts";

    /// <summary>Breaks shown for one chain, newest first: enough to say what is wrong, without reading a flood of them.</summary>
    internal const int BreaksPerChain = 200;

    /// <summary>Breaks read for a status, of those not acknowledged and of those acknowledged each, newest first.</summary>
    internal const int BreaksRead = 2000;

    /// <summary>Alerts read for a status, of those open and of those acknowledged lately each, newest first.</summary>
    internal const int AlertsRead = 1000;

    /// <summary>The alerts a scope reads, narrowed in the query as <see cref="Readable"/> narrows the breaks.</summary>
    private static IQueryable<AuditAlert> ReadableAlerts(IQueryable<AuditAlert> alerts, AuditIntegrityScope scope)
    {
        if (scope.IsEverything)
            return alerts;
        var own = AuditChains.For(AuditCategories.AuditRead, scope.JurisdictionId, scope.AgencyId);
        var records = AuditChains.For(AuditCategories.Change, scope.JurisdictionId, null);
        return alerts.Where(a => a.ChainId == null || a.ChainId == own || a.ChainId == records
            || !(a.ChainId.StartsWith("records:") || a.ChainId.StartsWith("access:"))
            || a.ChainId == AuditChainNames.RecordsSystem || a.ChainId == AuditChainNames.AccessSystem);
    }

    /// <summary>
    /// The breaks a scope reads, narrowed in the query: an agency's own access log and the logs it shares (its jurisdiction's
    /// change log, the system's logs, the integrity records); <see cref="AuditIntegrityScope.Reads"/> is applied again after.
    /// </summary>
    private static IQueryable<AuditChainBreak> Readable(IQueryable<AuditChainBreak> breaks, AuditIntegrityScope scope)
    {
        if (scope.IsEverything)
            return breaks;
        var own = AuditChains.For(AuditCategories.AuditRead, scope.JurisdictionId, scope.AgencyId);
        var records = AuditChains.For(AuditCategories.Change, scope.JurisdictionId, null);
        return breaks.Where(b => b.ChainId == own || b.ChainId == records
            || !(b.ChainId.StartsWith("records:") || b.ChainId.StartsWith("access:"))
            || b.ChainId == AuditChainNames.RecordsSystem || b.ChainId == AuditChainNames.AccessSystem);
    }

    /// <summary>How far back an acknowledged alert is read again to check its MAC: one acknowledged by hand stays open.</summary>
    private static readonly TimeSpan AcknowledgedReadBack = TimeSpan.FromDays(30);

    public async Task<AuditIntegritySnapshot> ReadAsync(AuditIntegrityScope scope, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var epoch = await epochs.CurrentAsync(cancellationToken);
        await using var services = scopes.CreateAsyncScope();
        var auth = services.ServiceProvider.GetRequiredService<AuthDbContext>();

        var heads = (await auth.AuditChainHeads.AsNoTracking().Where(h => h.Epoch == epoch.Number).ToListAsync(cancellationToken))
            .Where(h => scope.Reads(h.ChainId)).ToDictionary(h => h.ChainId, StringComparer.Ordinal);
        var progress = (await auth.AuditChainVerifications.AsNoTracking().Where(v => v.Epoch == epoch.Number).ToListAsync(cancellationToken))
            .Where(v => scope.Reads(v.ChainId)).ToDictionary(v => v.ChainId, StringComparer.Ordinal);
        var lineageStart = await AuditChainSealer.LineageStartAsync(auth, epoch.Number, cancellationToken);
        var purged = (await auth.AuditChainCheckpoints.AsNoTracking()
                .Where(c => c.Epoch >= lineageStart && c.Epoch <= epoch.Number)
                .GroupBy(c => c.ChainId)
                .Select(g => new { ChainId = g.Key, Through = g.Max(c => c.PurgedThroughSequence) })
                .ToListAsync(cancellationToken))
            .Where(c => scope.Reads(c.ChainId)).ToDictionary(c => c.ChainId, c => c.Through, StringComparer.Ordinal);
        // The breaks: how many are not acknowledged in each chain, counted in full (a log's health rests on it), and the newest
        // of them, and of the acknowledged ones, read to be shown (bounded, so a flood of breaks is not read on every load).
        var epochBreaks = Readable(auth.AuditChainBreaks.AsNoTracking().Where(b => b.Epoch == epoch.Number), scope);
        var unacknowledged = (await epochBreaks.Where(b => b.AcknowledgedUtc == null)
                .GroupBy(b => b.ChainId).Select(g => new { ChainId = g.Key, Count = g.Count() })
                .ToListAsync(cancellationToken))
            .Where(c => scope.Reads(c.ChainId)).ToDictionary(c => c.ChainId, c => c.Count, StringComparer.Ordinal);
        var breakRecords = (await epochBreaks.Where(b => b.AcknowledgedUtc == null)
                    .OrderByDescending(b => b.DetectedUtc).Take(BreaksRead).ToListAsync(cancellationToken))
            .Concat(await epochBreaks.Where(b => b.AcknowledgedUtc != null)
                    .OrderByDescending(b => b.DetectedUtc).Take(BreaksRead).ToListAsync(cancellationToken))
            .Where(b => scope.Reads(b.ChainId)).ToList();

        var breaksByChain = new Dictionary<string, List<AuditBreakState>>(StringComparer.Ordinal);
        foreach (var group in breakRecords.GroupBy(b => b.ChainId, StringComparer.Ordinal))
        {
            var states = new List<AuditBreakState>();
            // As the application wrote it: its MAC, and its scope (or none set, a record from before PR 5e).
            foreach (var found in group.Take(BreaksPerChain))
                states.Add(StateOf(found, await AuditBreakReporter.ChecksOutAsync(keys, found, cancellationToken)
                    && (await AuditBreakReporter.ScopeChecksOutAsync(keys, found, cancellationToken)
                        || found is { ScopeMac: null, ThroughSequence: null, EntryFingerprint: null })));
            breaksByChain[group.Key] = states;
        }

        var chainIds = heads.Keys.Union(progress.Keys, StringComparer.Ordinal).Union(breaksByChain.Keys, StringComparer.Ordinal)
            .Union(unacknowledged.Keys, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
        var chains = chainIds.Select(id =>
        {
            heads.TryGetValue(id, out var head);
            progress.TryGetValue(id, out var verified);
            return new AuditChainState(
                id, head?.Sequence, head?.UpdatedUtc, verified?.VerifiedSequence, verified?.VerifiedUtc, verified?.FullVerifiedUtc,
                purged.TryGetValue(id, out var through) ? through : null,
                unacknowledged.GetValueOrDefault(id),
                breaksByChain.TryGetValue(id, out var list) ? list : []);
        }).ToList();

        var readBack = now - AcknowledgedReadBack;
        // Open alerts, and those acknowledged lately (to check their MAC), newest first and bounded (review round 3): a break's
        // alert stands beside its break, whose count keeps the log's health whatever is read here.
        var scopedAlerts = ReadableAlerts(auth.AuditAlerts.AsNoTracking(), scope);
        var alertRecords = (await scopedAlerts.Where(a => a.AcknowledgedUtc == null)
                    .OrderByDescending(a => a.OpenedUtc).Take(AlertsRead).ToListAsync(cancellationToken))
            .Concat(await scopedAlerts.Where(a => a.AcknowledgedUtc != null && a.AcknowledgedUtc >= readBack)
                    .OrderByDescending(a => a.AcknowledgedUtc).Take(AlertsRead).ToListAsync(cancellationToken))
            .Where(a => scope.Reads(a.ChainId)).ToList();
        var alerts = new List<AuditAlertState>();
        foreach (var alert in alertRecords)
        {
            var state = StateOf(alert, await ChecksOutAsync(alert, cancellationToken));
            if (state.Open)
                alerts.Add(state);
        }

        var lastRun = await AuditVerifierRuns.LastCompletedAsync(scopes, keys, cancellationToken);
        return new AuditIntegritySnapshot(now, epoch.Number, chains, alerts, lastRun);
    }

    public async Task<bool> VerifyAsync(AuditIntegrityScope scope, CancellationToken cancellationToken)
    {
        // An agency verifies its own access log and its jurisdiction's change log; Super, every chain.
        IReadOnlyCollection<string>? chains = scope.IsEverything
            ? null
            : [AuditChains.For(AuditCategories.AuditRead, scope.JurisdictionId, scope.AgencyId), AuditChains.For(AuditCategories.Change, scope.JurisdictionId, null)];
        var result = await verifier.TryVerifyAsync(chains, cancellationToken);
        if (result is not null)
        {
            logger.LogInformation(
                "On-demand audit verification: {Entries} entries in {Chains} chains, {Breaks} breaks ({NewBreaks} new, {Acknowledged} acknowledged).",
                result.Entries, result.Chains, result.Breaks, result.NewBreaks, result.Acknowledged);
        }
        return result is not null;
    }

    public async Task<AuditAcknowledgement> AcknowledgeAsync(
        AuditIntegrityScope scope, Guid alertId, string reason, Guid? userId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        await using var services = scopes.CreateAsyncScope();
        var auth = services.ServiceProvider.GetRequiredService<AuthDbContext>();
        var alert = await auth.AuditAlerts.FirstOrDefaultAsync(a => a.Id == alertId, cancellationToken);
        var alertChecksOut = alert is not null && await ChecksOutAsync(alert, cancellationToken);
        // Whose it is, as it was opened: an alert that does not check out (altered, or opened unsigned when no key could be
        // read) may have had its log changed to bring it into an agency's reach, so only Super may close it, whatever log it
        // names now (Super would otherwise never acknowledge one naming an agency's access log, and it would stay open).
        if (alert is null || (alertChecksOut ? !scope.Acknowledges(alert.ChainId) : !scope.IsEverything))
            return new AuditAcknowledgement(AuditAcknowledgementOutcome.NotFound, null);
        if (alert.AcknowledgedUtc is not null && alertChecksOut)
            return new AuditAcknowledgement(AuditAcknowledgementOutcome.AlreadyAcknowledged, StateOf(alert, alertChecksOut));

        // A break's alert acknowledges the break as a known exception, on the break's own MAC'd record. One whose record does
        // not check out was altered by hand: signing it now would make the altered place, kind or detail genuine, so it is
        // refused, and the verifier records the break again when it finds it. One whose record is gone (replaced, as a planted
        // record is) leaves only the alert to close. An alert that does not check out closes only itself: what it names cannot
        // be trusted, and Super, who may close it, never acknowledges an agency's break (the monitor gives the break, still
        // open, an alert of its own).
        AuditChainBreak? found = null;
        if (alert.BreakId is { } breakId && alertChecksOut)
        {
            found = await auth.AuditChainBreaks.FirstOrDefaultAsync(b => b.Id == breakId, cancellationToken);
            // Its scope (how far a gap reaches, the state of the rows it was found in) must check out too, or have never been
            // set (a record from before PR 5e): signing a scope altered by hand would let the acknowledgement cover more.
            if (found is not null && (!string.Equals(found.ChainId, alert.ChainId, StringComparison.Ordinal)
                                      || !await AuditBreakReporter.ChecksOutAsync(keys, found, cancellationToken)
                                      || !(await AuditBreakReporter.ScopeChecksOutAsync(keys, found, cancellationToken)
                                           || found is { ScopeMac: null, ThroughSequence: null, EntryFingerprint: null })))
                return new AuditAcknowledgement(AuditAcknowledgementOutcome.BreakRecordAltered, StateOf(alert, alertChecksOut));
        }

        // Recorded before anything changes, in the never-purged change log of the alert's jurisdiction (or the system's), so
        // nothing is acknowledged unrecorded (CJIS AU-2 c (5)).
        var (jurisdictionId, agencyId) = AuditChainNames.Owner(alert.ChainId);
        var request = AuditScope.Current;
        // A gap names how far it is acknowledged: the trail, not only the accounts database, says what was covered (review
        // round 2).
        var what = found is null
            ? $"{AuditAlertKinds.Describe(alert.Kind).ToLowerInvariant()} ({AuditChainNames.Describe(alert.ChainId)})"
            : $"{AuditBreakReporter.Describe(found.Kind)} at entry {found.Sequence}" +
              (found.ThroughSequence is { } reach && reach > found.Sequence ? $" to {reach}" : "") +
              $" of {AuditChainNames.Describe(found.ChainId)}";
        var entry = new AuditAccessEntry
        {
            Category = AuditCategories.Integrity,
            ActionType = IntegrityActions.AlertAcknowledged,
            EventType = Writer,
            Outcome = AuditOutcomes.Succeeded,
            Severity = "Warning",
            OccurredOnUtc = now,
            JurisdictionId = jurisdictionId,
            AgencyId = jurisdictionId is null ? null : agencyId,
            UserId = userId,
            Source = request?.Source ?? AuditSources.System,
            ClientAddress = request?.ClientAddress,
            SessionId = request?.SessionId,
            CorrelationId = request?.CorrelationId,
            RequestName = "AcknowledgeAuditAlert",
            Message = found is null
                ? $"Acknowledged the audit alert: {what}. Reason: {reason}"
                : $"Acknowledged the audit break ({what}) as a known exception. Reason: {reason}",
            Payload = JsonSerializer.Serialize(new
            {
                alertId = alert.Id,
                kind = alert.Kind,
                chainId = alert.ChainId,
                breakId = found?.Id,
                breakKind = found?.Kind,
                epoch = found?.Epoch,
                sequence = found?.Sequence,
                through = found?.ThroughSequence,
                entryFingerprint = found?.EntryFingerprint,
                reason,
            }),
        };
        try
        {
            // Under its own time limit, not the caller's: a reader navigating away is not a failed audit write.
            using var timeout = new CancellationTokenSource(AuditWriteLimits.WriteTimeout);
            await writer.WriteAsync(entry, timeout.Token);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogCritical(exception, "The acknowledgement of audit alert {AlertId} could not be recorded, so it was not made.", alert.Id);
            throw new AuditUnavailableException(exception);
        }

        // Recorded: it is made whatever the caller does now, so the trail never says an acknowledgement that was not saved
        // because the reader left.
        var key = await keys.CurrentAsync(CancellationToken.None);
        if (alertChecksOut)
            alert.Acknowledge(userId, reason, now, key);
        else
            alert.AcknowledgeAltered(userId, reason, now, key);
        found?.Acknowledge(userId, reason, now, key);
        try
        {
            await auth.SaveChangesAsync(CancellationToken.None);
        }
        catch (DbUpdateConcurrencyException conflict) when (conflict.Entries.All(e => e.Entity is AuditAlert))
        {
            // Another audit manager acknowledged it between the read and this save (its MAC changed): theirs stands.
            logger.LogWarning("Audit alert {AlertId} was acknowledged by someone else at the same moment.", alert.Id);
            return new AuditAcknowledgement(AuditAcknowledgementOutcome.AlreadyAcknowledged, null);
        }
        // A conflict on the break (a verification recorded it further at the same moment) is the request's Conflict: nothing
        // was saved, and the reader tries again on the break as it now stands.
        logger.LogWarning("Audit alert {AlertId} ({Kind} on {ChainId}) acknowledged by {UserId}.", alert.Id, alert.Kind, alert.ChainId, userId);
        return new AuditAcknowledgement(AuditAcknowledgementOutcome.Acknowledged, StateOf(alert, checksOut: true));
    }

    private async Task<bool> ChecksOutAsync(AuditAlert alert, CancellationToken cancellationToken)
    {
        if (alert.KeyId == Guid.Empty || alert.Mac.Length == 0)
            return false;
        var (state, key) = await keys.FindAsync(alert.KeyId, cancellationToken);
        return state == AuditKeyState.Available && key!.Verifies(alert.Canonical(alert.KeyId), alert.Mac);
    }

    private static AuditBreakState StateOf(AuditChainBreak found, bool checksOut) => new(
        found.Id, found.ChainId, found.Epoch, found.Sequence, found.Kind, found.DetectedUtc, found.Detail, found.AcknowledgedUtc,
        found.AcknowledgedByUserId, found.AcknowledgedReason, checksOut, found.ThroughSequence);

    private static AuditAlertState StateOf(AuditAlert alert, bool checksOut) => new(
        alert.Id, alert.Kind, alert.ChainId, alert.BreakId, alert.Detail, alert.OpenedUtc, alert.LastSeenUtc, alert.Count,
        alert.AcknowledgedUtc, alert.AcknowledgedByUserId, alert.AcknowledgedReason, checksOut);
}
