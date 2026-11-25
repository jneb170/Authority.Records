using Modules.Records.Domain.DomainEvents;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Shared.Infrastructure.Outbox;

public sealed class OutboxMessage
{
    [Key]
    public Guid Id { get; private set; }

    public Guid JurisdictionId { get; private set; }

    public Guid AggregateId { get; private set; }

    public long AggregateVersion { get; private set; }
    [Required]
    public DateTime OccurredOnUtc { get; private set; }

    [Required]
    public string Type { get; private set; } = default!;

    [Required]
    public string Content { get; private set; } = default!;

    public DateTime? ProcessedOnUtc { get; private set; }

    public DateTime? ProcessingStartedOnUtc { get; private set; }

    public int RetryCount { get; private set; }

    public string? Error { get; private set; }

    public bool IsFailedPermanently { get; private set; }

    // Concurrency token for optimistic locking
    //  Requires a default value or will generate exception
    //  Microsoft.Data.Sqlite.SqliteException : SQLite Error 19: 'NOT NULL constraint failed: OutboxMessages.RowVersion'
    //  when testing.
    public byte[] RowVersion { get; private set; } = Array.Empty<byte>();

    public DateTime? NextRetryOnUtc { get; private set; }


    private OutboxMessage() { }

    public OutboxMessage(IDomainEvent domainEvent, Guid jurisdictionId)
    {
        if (domainEvent is null)
            throw new ArgumentNullException(nameof(domainEvent));

        if (!domainEvent.GetType().IsPublic)
            throw new InvalidOperationException(
                $"Domain event type {domainEvent.GetType().Name} must be public.");

        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AggregateId = domainEvent.AggregateId;
        AggregateVersion = domainEvent.AggregateVersion;
        OccurredOnUtc = DateTime.UtcNow;
        Type = domainEvent.GetType().AssemblyQualifiedName!;
        Content = JsonSerializer.Serialize(domainEvent,domainEvent.GetType());
    }

    public void MarkProcessing()
    {
        ProcessingStartedOnUtc = DateTime.UtcNow;
    }

    /// <summary>
    /// Gives up the claim without counting an attempt, so the message can be picked up again
    /// straight away (used when the processor is shutting down mid-message).
    /// </summary>
    public void ReleaseClaim()
    {
        ProcessingStartedOnUtc = null;
    }

    public void MarkProcessed()
    {
        ProcessedOnUtc = DateTime.UtcNow;
        ProcessingStartedOnUtc = null;
        Error = null;
    }

    //visible to Infrastructure.Integration for testing abandoned claims
    internal void MarkProcessing(DateTime startedOnUtc)
    {
        ProcessingStartedOnUtc = startedOnUtc;
    }

    //visible to Infrastructure.Integration for testing expired messages
    internal void MarkAsProcessed(DateTime processedOnUtc)
    {
        ProcessedOnUtc = processedOnUtc;
    }

    public void MarkFailed(string error, int maxRetries)
    {
        RetryCount++;
        Error = error;
        ProcessingStartedOnUtc = null;

        if (RetryCount >= maxRetries)
        {
            IsFailedPermanently = true;
            NextRetryOnUtc = null;
            return;
        }

        // Exponential backoff (2^retryCount seconds)
        var delaySeconds = Math.Pow(2, RetryCount);

        NextRetryOnUtc = DateTime.UtcNow.AddSeconds(delaySeconds);
    }

    /// <summary>
    /// Takes over a claim that expired without its outcome being recorded, counting it as a failed attempt.
    /// The processor that held it stopped or crashed mid-delivery, and nothing else counts that attempt: a
    /// message whose handler kills the process would otherwise be redelivered after every restart, forever.
    /// Unless that was the last attempt the message is claimed again at once (the claim timeout has already
    /// delayed it); on the last attempt it is failed permanently instead, for the dead letter queue.
    /// </summary>
    public void ReclaimAbandoned(int maxRetries)
    {
        MarkFailed(
            $"Claim abandoned: processing started at {ProcessingStartedOnUtc:O} UTC but no outcome was recorded (the processor stopped or crashed).",
            maxRetries);

        if (IsFailedPermanently)
            return;

        NextRetryOnUtc = null;
        MarkProcessing();
    }

    public static OutboxMessage FromDeadLetter(DeadLetterMessage deadLetterMessage)
    {
        ArgumentNullException.ThrowIfNull(deadLetterMessage);

        return new OutboxMessage
        {
            Id = Guid.NewGuid(),
            JurisdictionId = deadLetterMessage.JurisdictionId,
            OccurredOnUtc = deadLetterMessage.OccurredOnUtc,
            Type = deadLetterMessage.Type,
            Content = deadLetterMessage.Content
        };
    }

    /// <summary>
    /// Whether the outbox processor may claim this message at <paramref name="nowUtc"/>: not yet
    /// processed or dead, not waiting out a retry delay, and either unclaimed or claimed longer
    /// ago than <paramref name="claimTimeout"/> (an abandoned claim).
    /// </summary>
    public bool CanBeProcessed(DateTime nowUtc, TimeSpan claimTimeout) =>
        ProcessedOnUtc == null
        && !IsFailedPermanently
        && (ProcessingStartedOnUtc == null || ProcessingStartedOnUtc < nowUtc - claimTimeout)
        && (NextRetryOnUtc == null || NextRetryOnUtc <= nowUtc);
}
