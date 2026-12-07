using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Common.Audit;

/// <summary>
/// Decides and writes the restricted-record rows of refused attempts after their answer (roadmap 1.3, D22; owner decision
/// 7 on #505). Each <see cref="RestrictedRefusalCheck"/> the audit writer saved with an attempt's "not found" row is
/// decided with the permissions it holds (<see cref="IRestrictedRecordAccessLog.DecideRefusalAsync"/>), its
/// <c>RestrictedRecordRefused</c> row written if one is due, and then deleted. The host runs it at start, so a check a
/// stopped process left is decided then, and every few seconds after, on a timer: never woken by the attempt itself, so the
/// work a restricted record's row takes is not done while that attempt is answered, nor just after it.
/// </summary>
/// <remarks>
/// <para>
/// A check is deleted only once its row is written, coalesced, or known not to be due, so the attempt is never left
/// unrecorded (CJIS AU-2, AU-12). One that fails stays, is retried later with a growing pause, and is logged as critical
/// each time for audit staff (AU-5). The row takes the check's id, so a drain stopped between the write and the delete
/// never writes it twice: the next drain finds it and only deletes the check.
/// </para>
/// <para>
/// One look is one row (D28): a page that asks twice (prerender, then the circuit) queues two checks, or one when its 1.4
/// row is coalesced, and the second view of the same records by the same session within
/// <see cref="AuditReadCoalescer.Window"/> of a written row, by the attempts' own times, writes none. What was written is
/// remembered in this process only, so a look whose two checks a restart falls between is recorded twice: more, never
/// less. A print or an export is an act of its own, each recorded. One drain runs at a time in a process; two processes
/// on one database may take the same check, and the row's id still lets only one row be written.
/// </para>
/// </remarks>
public sealed class RestrictedRefusalProcessor(IServiceScopeFactory scopes, ILogger<RestrictedRefusalProcessor>? logger = null)
{
    /// <summary>Checks read at once.</summary>
    public const int BatchSize = 50;

    /// <summary>How long deciding and writing one check may take before it is retried later.</summary>
    public static readonly TimeSpan SettleTimeout = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LongestRetry = TimeSpan.FromMinutes(5);
    private const int PruneAbove = 10_000;

    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;
    private readonly SemaphoreSlim _gate = new(1, 1);

    // The attempt time of the latest view row written for each look, by RestrictedRecordAccessLog.CoalesceKey. Read and
    // written only inside the gate.
    private readonly Dictionary<string, DateTime> _written = new(StringComparer.Ordinal);

    /// <summary>
    /// Settles every check that is due, oldest first, and returns how many were settled (written, coalesced or not due). A
    /// check that fails is put off and left for a later drain; the drain then stops, so a database that is down is not
    /// asked again at once.
    /// </summary>
    public async Task<int> DrainAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var settled = 0;
            while (true)
            {
                var now = DateTime.UtcNow;
                List<RestrictedRefusalCheck> due;
                await using (var scope = scopes.CreateAsyncScope())
                {
                    await using var lease = scope.ServiceProvider.GetRequiredService<IApplicationDbContextFactory>().Create();
                    due = await lease.Context.RestrictedRefusalChecks.AsNoTracking()
                        .Where(c => c.NextAttemptUtc <= now)
                        .OrderBy(c => c.OccurredOnUtc).ThenBy(c => c.Id)
                        .Take(BatchSize)
                        .ToListAsync(cancellationToken);
                }

                foreach (var check in due)
                {
                    if (!await SettleAsync(check, cancellationToken))
                        return settled;
                    settled++;
                }

                if (due.Count < BatchSize)
                    return settled;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Decides one check, writes its row if one is due, and deletes it; false when it failed and was put off.</summary>
    private async Task<bool> SettleAsync(RestrictedRefusalCheck check, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(SettleTimeout);

            // A scope of its own with no signed-in user: the context reads the attempt's jurisdiction, and the decision
            // names the attempt's agency and user itself.
            await using var scope = scopes.CreateAsyncScope();
            var services = scope.ServiceProvider;
            services.GetRequiredService<ITenantProvider>().SetJurisdictionId(check.JurisdictionId);

            var entry = await services.GetRequiredService<IRestrictedRecordAccessLog>().DecideRefusalAsync(check, timeout.Token);
            if (entry is not null)
            {
                var key = check.ReadKind() == AuditKind.View ? RestrictedRecordAccessLog.CoalesceKey(entry) : null;
                if (key is null || !Coalesced(key, check.OccurredOnUtc))
                {
                    if (!await WrittenAsync(services, entry.Id, timeout.Token))
                        await WriteAsync(services, entry, timeout.Token);
                    if (key is not null)
                        Remember(key, check.OccurredOnUtc);
                }
            }

            await using var lease = services.GetRequiredService<IApplicationDbContextFactory>().Create();
            await lease.Context.RestrictedRefusalChecks.Where(c => c.Id == check.Id).ExecuteDeleteAsync(timeout.Token);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The host is stopping: the check stays for the next start.
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogCritical(exception,
                "The refused attempt at a restricted record by {RequestName} could not be recorded yet; correlation {CorrelationId}, attempt {Attempt}. It is kept and tried again; CJIS AU-5 requires audit staff to be alerted.",
                check.RequestName, check.CorrelationId, check.Attempts + 1);
            await PutOffAsync(check);
            return false;
        }
    }

    /// <summary>
    /// Writes the row. A write refused because the row is there already (another process's drain, on the same database,
    /// wrote it with the same id a moment before) is the row written, not a failure to alert on.
    /// </summary>
    private static async Task WriteAsync(IServiceProvider services, AuditAccessEntry entry, CancellationToken cancellationToken)
    {
        try
        {
            await services.GetRequiredService<IAuditWriter>().WriteAsync(entry, cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            if (!await WrittenAsync(services, entry.Id, cancellationToken))
                throw;
        }
    }

    private static async Task<bool> WrittenAsync(IServiceProvider services, Guid rowId, CancellationToken cancellationToken)
    {
        await using var lease = services.GetRequiredService<IApplicationDbContextFactory>().Create();
        // The audit trail carries no query filter: the row is found by its id whatever the context's tenant.
        return await lease.Context.AuditLogReadModels.AnyAsync(a => a.Id == rowId, cancellationToken);
    }

    /// <summary>True when a row for the same look was written within the window of this attempt's time.</summary>
    private bool Coalesced(string key, DateTime occurredOnUtc) =>
        _written.TryGetValue(key, out var at) && (occurredOnUtc - at).Duration() < AuditReadCoalescer.Window;

    private void Remember(string key, DateTime occurredOnUtc)
    {
        if (!_written.TryGetValue(key, out var at) || occurredOnUtc > at)
            _written[key] = occurredOnUtc;
        if (_written.Count <= PruneAbove)
            return;
        var before = occurredOnUtc - AuditReadCoalescer.Window;
        foreach (var stale in _written.Where(w => w.Value < before).Select(w => w.Key).ToList())
            _written.Remove(stale);
    }

    /// <summary>Counts the failure and sets when the check is next due: 5 seconds, doubling, at most 5 minutes.</summary>
    private async Task PutOffAsync(RestrictedRefusalCheck check)
    {
        try
        {
            var attempts = check.Attempts + 1;
            var pause = TimeSpan.FromTicks(Math.Min(LongestRetry.Ticks, FirstRetry.Ticks << Math.Min(attempts - 1, 16)));
            var next = DateTime.UtcNow + pause;
            using var timeout = new CancellationTokenSource(AuditWriteLimits.WriteTimeout);
            await using var scope = scopes.CreateAsyncScope();
            await using var lease = scope.ServiceProvider.GetRequiredService<IApplicationDbContextFactory>().Create();
            await lease.Context.RestrictedRefusalChecks.Where(c => c.Id == check.Id)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(c => c.Attempts, attempts)
                    .SetProperty(c => c.NextAttemptUtc, next), timeout.Token);
        }
        catch (Exception exception)
        {
            // The check stays due; the next drain, a few seconds on, takes it again.
            _logger.LogError(exception, "The refusal check for correlation {CorrelationId} could not be put off.", check.CorrelationId);
        }
    }
}
