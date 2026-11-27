namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// A picklist item's label or order changed. The type, value and previous label and order say what changed, for the
/// audit log (roadmap 1.26); events stored before they were added carry none.
/// </summary>
public sealed record PicklistItemUpdatedDomainEvent(
    Guid PicklistItemId,
    string Label,
    int SortOrder,
    string? PicklistType = null,
    string? Value = null,
    string? PreviousLabel = null,
    int? PreviousSortOrder = null)
    : DomainEvent;
