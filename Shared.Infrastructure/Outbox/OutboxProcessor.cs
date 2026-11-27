using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.DomainEvents;
using Shared.Infrastructure.Maintenance;
using Shared.Infrastructure.Persistence;
using System.Text.Json;

namespace Shared.Infrastructure.Outbox;

public sealed class OutboxProcessor : BackgroundService
{
    private readonly int _maxRetries = 5;

    private readonly IServiceProvider _serviceProvider;
    private readonly DomainEventTypeRegistry _typeRegistry;
    private readonly IApplicationActivityTracker _activityTracker;
    private readonly ApplicationMaintenanceOptions _options;
    private readonly ILogger<OutboxProcessor> _logger;
    private readonly OutboxProcessorStatus? _status;

    public OutboxProcessor(
        IServiceProvider serviceProvider,
        DomainEventTypeRegistry typeRegistry,
        IApplicationActivityTracker activityTracker,
        IOptions<ApplicationMaintenanceOptions> options,
        ILogger<OutboxProcessor> logger,
        int maxRetries = 5,
        OutboxProcessorStatus? status = null)
    {
        _serviceProvider = serviceProvider;
        _typeRegistry = typeRegistry;
        _activityTracker = activityTracker;
        _options = options.Value;
        _logger = logger;
        _maxRetries = maxRetries;
        _status = status;
    }

    private void RecordProgress() => _status?.RecordProgress(DateTime.UtcNow);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        RecordProgress(); // started
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var observedActivityUtc = _activityTracker.LastActivityUtc;
                if (!_activityTracker.HasRecentActivity(_options.InactivityThreshold, DateTime.UtcNow))
                {
                    _logger.LogDebug(
                        "Outbox processor is idle. Waiting for authenticated activity before polling SQL again. LastActivityUtc: {LastActivityUtc}",
                        observedActivityUtc);

                    await _activityTracker.WaitForActivityAsync(observedActivityUtc, stoppingToken);
                    RecordProgress(); // woke: the backlog written while idle is new work, not lag
                    continue;
                }

                await ProcessOutboxMessages(stoppingToken);
                await Task.Delay(_options.OutboxPollingInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Graceful shutdown — leave the loop without logging an error.
                break;
            }
            catch (Exception ex)
            {
                // An unhandled exception here (e.g. the database being unreachable, as
                // happened during the SQLite cutover) must NOT propagate out of
                // ExecuteAsync: with the default BackgroundServiceExceptionBehavior.StopHost
                // that would crash the entire web host into a cold-start loop. Log, back
                // off, and let the loop retry on the next iteration.
                _logger.LogError(ex, "Outbox processor loop iteration failed. Backing off before retrying.");

                try
                {
                    await Task.Delay(_options.OutboxPollingInterval, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    public async Task ProcessOutboxMessages(CancellationToken cancellationToken)
    {
        using var scope = _serviceProvider.CreateScope();

        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IDomainEventDispatcher>();
        var tenantProvider = scope.ServiceProvider.GetRequiredService<ITenantProvider>();
        var deadLetterWriter = scope.ServiceProvider.GetRequiredService<DeadLetterQueueWriter>();

        while (true)
        {
            // One context serves the whole drain, so forget the messages already handled.
            // Left tracked, every save would scan all of them: after a fresh demo seed
            // (about 6,000 events) the drain slowed from ~40 to under 10 messages a second
            // and took longer than /health/ready's allowed outbox lag.
            dbContext.ChangeTracker.Clear();

            var nowUtc = DateTime.UtcNow;
            var claimExpiredBeforeUtc = nowUtc - _options.OutboxClaimTimeout;

            //NOTE: Same rule as OutboxMessage.CanBeProcessed, spelled out because EF Core
            //      cannot translate arbitrary C# methods into SQL. A claim older than
            //      OutboxClaimTimeout was abandoned (its processor stopped or crashed before
            //      recording the outcome) and may be taken again; the RowVersion check on the
            //      claim still lets only one processor win it.
            var message = await dbContext.OutboxMessages
                .Where(m =>
                    m.ProcessedOnUtc == null &&
                    !m.IsFailedPermanently &&
                    (m.ProcessingStartedOnUtc == null || m.ProcessingStartedOnUtc < claimExpiredBeforeUtc) &&
                    (m.NextRetryOnUtc == null || m.NextRetryOnUtc <= nowUtc))
                .OrderBy(m => m.OccurredOnUtc)
                .FirstOrDefaultAsync(cancellationToken);

            if (message is null)
            {
                RecordProgress(); // nothing left to deliver
                break;
            }

            var abandonedClaim = message.ProcessingStartedOnUtc is not null;
            if (abandonedClaim)
            {
                _logger.LogWarning(
                    "Reclaiming outbox message {MessageId} ({Type}): its claim from {ProcessingStartedOnUtc} expired without the outcome being recorded. Counting it as failed attempt {Attempt}.",
                    message.Id,
                    message.Type,
                    message.ProcessingStartedOnUtc,
                    message.RetryCount + 1);
            }

            tenantProvider.SetJurisdictionId(message.JurisdictionId);

            //Distributed Idempotency via Optimistic Concurrency
            try
            {
                // Attempt atomic claim. An abandoned claim counts as a failed attempt, since the process
                // that held it may have died delivering it; on the last attempt it is failed instead.
                if (abandonedClaim)
                {
                    message.ReclaimAbandoned(_maxRetries);
                    if (message.IsFailedPermanently)
                    {
                        _logger.LogError(
                            "Outbox message {MessageId} ({Type}) permanently failed after {RetryCount} attempts, the last abandoned mid-delivery, for jurisdiction {JurisdictionId}. Moving it to the dead letter queue without delivering it again.",
                            message.Id,
                            message.Type,
                            message.RetryCount,
                            message.JurisdictionId);

                        // Not saved as failed first: the dead letter row and the removal from the outbox are one
                        // save, so a shutdown or a locked database in between cannot leave a failed message in the
                        // outbox that nothing picks up. The removal carries the RowVersion check, so only one
                        // processor can do it.
                        await deadLetterWriter.DeadLetterAsync(message, dbContext, cancellationToken);
                        RecordProgress();
                        continue;
                    }
                }
                else
                {
                    message.MarkProcessing();
                }

                await dbContext.SaveChangesAsync(cancellationToken);

                _logger.LogInformation(
                    "Started processing outbox message {MessageId} ({Type}) for jurisdiction {JurisdictionId}. RetryCount: {RetryCount}, OccurredOnUtc: {OccurredOnUtc}",
                    message.Id,
                    message.Type,
                    message.JurisdictionId,
                    message.RetryCount,
                    message.OccurredOnUtc);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Another processor claimed it
                dbContext.Entry(message).State = EntityState.Detached;
                continue;
            }

            try
            {
                //tenantProvider.SetJurisdictionId(message.JurisdictionId);

                if (!_typeRegistry.TryGet(message.Type, out var type) || type is null)
                    throw new InvalidOperationException($"Unknown type {message.Type}");

                var domainEvent = JsonSerializer.Deserialize(message.Content, type!)
                    as IDomainEvent
                    ?? throw new InvalidOperationException($"Invalid domain event payload: {message.Type}");

                // Projections keep every record's read model, restricted ones included (roadmap 1.3, D19).
                using (SystemAccess.Begin())
                    await dispatcher.DispatchAsync(new[] { domainEvent }, cancellationToken);

                message.MarkProcessed();

                _logger.LogInformation(
                    "Processed outbox message {MessageId} ({Type}) for jurisdiction {JurisdictionId} successfully.",
                    message.Id,
                    message.Type,
                    message.JurisdictionId);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Shutting down mid-message: hand the claim back, without counting an attempt,
                // so the next start delivers it at once instead of after the claim expires.
                message.ReleaseClaim();
                try
                {
                    await dbContext.SaveChangesAsync(CancellationToken.None);
                }
                catch (Exception releaseEx)
                {
                    _logger.LogWarning(
                        releaseEx,
                        "Could not release the claim on outbox message {MessageId} at shutdown; it will be retried once the claim expires.",
                        message.Id);
                }

                throw;
            }
            catch (Exception ex)
            {
                message.MarkFailed(ex.ToString(), _maxRetries);

                if (message.IsFailedPermanently)
                {
                    _logger.LogError(
                        ex,
                        "Outbox message {MessageId} ({Type}) permanently failed after {RetryCount} retries for jurisdiction {JurisdictionId}.",
                        message.Id,
                        message.Type,
                        message.RetryCount,
                        message.JurisdictionId);
                }
                else
                {
                    _logger.LogWarning(
                        ex,
                        "Outbox message {MessageId} ({Type}) failed attempt {RetryCount} for jurisdiction {JurisdictionId}. Next retry at {NextRetryOnUtc}.",
                        message.Id,
                        message.Type,
                        message.RetryCount,
                        message.JurisdictionId,
                        message.NextRetryOnUtc);
                }
            }

            if (message.IsFailedPermanently)
            {
                _logger.LogError(
                    "Outbox message {MessageId} ({Type}) is moving to the dead letter queue for jurisdiction {JurisdictionId}.",
                    message.Id,
                    message.Type,
                    message.JurisdictionId);

                await deadLetterWriter.DeadLetterAsync(message, dbContext, cancellationToken);
                RecordProgress();
                continue;
            }

            // The event has been delivered, so record that even if shutdown has begun:
            // abandoning the save here would leave the message claimed until the claim expires.
            try
            {
                await dbContext.SaveChangesAsync(CancellationToken.None);
                RecordProgress();
            }
            catch (DbUpdateConcurrencyException)
            {
                // Our claim expired and another processor took the message over. It will
                // record the outcome; the handlers are idempotent, so delivering twice is safe.
                _logger.LogWarning(
                    "Outbox message {MessageId} ({Type}) was reclaimed by another processor after this one's claim expired.",
                    message.Id,
                    message.Type);
            }
        }
    }
}
