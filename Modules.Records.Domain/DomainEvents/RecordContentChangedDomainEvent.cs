using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// A notice that a save gave a record a new content version (<c>ContentVersion</c>), whatever changed: a column of its
/// own, or something it keeps in other tables (charges, segments, links, snapshots). The record's read model follows
/// it, so the version a list or a detail read hands out is always the one its content was copied with.
/// </summary>
/// <remarks>
/// <para>The persistence layer writes it, with the save that moves the version, for the record types whose read model
/// carries the version. It is not raised by the aggregate and is not in its <c>DomainEvents</c>: nobody did anything
/// the record's own events do not already say, so it has no audit row and no rule looks at it. It travels through
/// the outbox like an event, so the read model also follows a save whose immediate dispatch failed.</para>
/// <para>The constructor assigns the inherited <see cref="DomainEvent.AggregateId"/>, as the lock and lifecycle
/// events do.</para>
/// </remarks>
public sealed record RecordContentChangedDomainEvent<TAggregate> : DomainEvent
    where TAggregate : AggregateRoot
{
    public RecordContentChangedDomainEvent(Guid aggregateId)
    {
        AggregateId = aggregateId;
    }
}
