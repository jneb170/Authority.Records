using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.DomainEvents;

/// <summary>A row of repeating detail on a name was corrected. Ids and the kind only.</summary>
public sealed record NameProfileItemChangedDomainEvent(
    Guid NameId,
    string Kind,
    Guid ItemId,
    Guid UserId) : DomainEvent;
