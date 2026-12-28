using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// A notice that a person marked an arrest Sensitive or Internal, or lifted such a mark (roadmap 1G.0 PR 12b, D21, D23): what was sent of it
/// may now have to be held back, or what was held back may go. The mark is a row beside the record and moves no version of it.
/// </summary>
/// <remarks>
/// As <see cref="RecordContentChangedDomainEvent{TAggregate}"/>, the persistence layer writes it with the save and no aggregate raises it: the
/// request that marked the record has its own audit row. It says which record and nothing about the mark, since the outbox keeps it. A
/// court's seal or hold is no such notice: work done to carry out an order makes nothing due (D22).
/// </remarks>
public sealed record RecordRestrictionChangedDomainEvent : DomainEvent
{
    /// <param name="aggregateId">The record that was marked.</param>
    /// <param name="recordType">See <see cref="Common.RestrictableRecordTypes"/>.</param>
    public RecordRestrictionChangedDomainEvent(Guid aggregateId, string recordType)
    {
        AggregateId = aggregateId;
        RecordType = recordType;
    }

    public string RecordType { get; }
}
