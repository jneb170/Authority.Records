using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// A row of repeating detail (an alias, identifier, address, ...) was added to a name. Carries
/// ids and the kind only: the values stay on the row, so identifier numbers and other personal
/// data never reach the outbox or the audit payload.
/// </summary>
public sealed record NameProfileItemAddedDomainEvent(
    Guid NameId,
    string Kind,
    Guid ItemId,
    string? SourceOwnerType,
    Guid? SourceOwnerId,
    Guid UserId) : DomainEvent;
