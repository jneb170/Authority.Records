namespace Modules.Records.Domain.DomainEvents;

/// <summary>A picklist item was switched back on. The type, value and label are for the audit log (roadmap 1.26).</summary>
public sealed record PicklistItemActivatedDomainEvent(
    Guid PicklistItemId, string? PicklistType = null, string? Value = null, string? Label = null) : DomainEvent;
