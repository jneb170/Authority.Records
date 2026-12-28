namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// Raised when a narrative is given another kind, its first one, or none (post-MVP item 12). It carries both kinds by id and by
/// what the agency's list called them when the change was made, so the trail reads "Report to Statement" whatever the list says
/// later. A kind is an item of an agency's own list, never text somebody typed on the record.
/// </summary>
public sealed record NarrativeKindChangedDomainEvent(
    Guid NarrativeId,
    Guid? PreviousKindId,
    Guid? KindId,
    string? PreviousKind,
    string? Kind) : DomainEvent;
