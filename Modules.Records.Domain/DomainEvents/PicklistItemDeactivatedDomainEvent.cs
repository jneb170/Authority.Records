namespace Modules.Records.Domain.DomainEvents;

/// <summary>A picklist item was switched off (never deleted). The type, value and label are for the audit log (roadmap 1.26).</summary>
public sealed record PicklistItemDeactivatedDomainEvent(
    Guid PicklistItemId, string? PicklistType = null, string? Value = null, string? Label = null) : DomainEvent;
