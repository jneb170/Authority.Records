namespace Modules.Records.Domain.DomainEvents;

/// <summary>An index entry was unlinked from a report. The involvement row is kept as history.</summary>
public sealed record InvolvementUnlinkedDomainEvent(
    Guid InvolvementId,
    string IndexType,
    Guid IndexEntryId,
    string OwnerType,
    Guid OwnerId,
    Guid UserId) : DomainEvent;
