using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// A row of repeating detail was removed from a name. The row is kept with who removed it and
/// when. Ids and the kind only.
/// </summary>
public sealed record NameProfileItemRemovedDomainEvent(
    Guid NameId,
    string Kind,
    Guid ItemId,
    Guid UserId) : DomainEvent;
