using System.Text.Json.Serialization;

namespace Modules.Records.Domain.DomainEvents;

public abstract record DomainEvent : IDomainEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredOnUtc { get; init; } = DateTime.UtcNow;

    // Set by the aggregate that raises the event (internal setters). [JsonInclude] has the outbox's JSON set them again
    // when the processor reads an event back: without it every redelivered event came back with an empty AggregateId
    // and AggregateVersion, unless its constructor happened to take them (DomainEventRoundTripTests).
    [JsonInclude]
    public Guid AggregateId { get; internal set; }

    [JsonInclude]
    public long AggregateVersion { get; internal set; }
}
