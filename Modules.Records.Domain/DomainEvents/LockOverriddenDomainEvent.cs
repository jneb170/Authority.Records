using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// Raised when a permitted user takes over a live lock that another user holds (issue #127): for
/// example a supervisor freeing a record left in modify mode by an officer who has gone off shift.
/// <see cref="UserId"/> is the new holder, who did it; <see cref="PreviousHolderUserId"/> is the
/// user who lost the lock.
/// </summary>
/// <remarks>
/// The constructor assigns the inherited <see cref="DomainEvent.AggregateId"/> so the value survives the
/// outbox's JSON round-trip (System.Text.Json binds it through this constructor; the base setter is internal).
/// </remarks>
public sealed record LockOverriddenDomainEvent<TAggregate> : DomainEvent
    where TAggregate : AggregateRoot
{
    public LockOverriddenDomainEvent(
        Guid aggregateId,
        Guid userId,
        Guid previousHolderUserId,
        DateTime? previousLockedAtUtc,
        string reason,
        DateTime overriddenAtUtc)
    {
        AggregateId = aggregateId;
        UserId = userId;
        PreviousHolderUserId = previousHolderUserId;
        PreviousLockedAtUtc = previousLockedAtUtc;
        Reason = reason;
        OverriddenAtUtc = overriddenAtUtc;
    }

    /// <summary>The user who took the lock over and now holds it.</summary>
    public Guid UserId { get; init; }

    /// <summary>The user whose live lock was taken over.</summary>
    public Guid PreviousHolderUserId { get; init; }

    /// <summary>When the previous holder's lock was acquired or last renewed.</summary>
    public DateTime? PreviousLockedAtUtc { get; init; }

    /// <summary>Why the lock was taken over, as typed by the new holder.</summary>
    public string Reason { get; init; }

    /// <summary>When the lock moved to the new holder.</summary>
    public DateTime OverriddenAtUtc { get; init; }
}
