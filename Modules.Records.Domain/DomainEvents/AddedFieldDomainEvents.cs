using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// A field was added to an agency's reports, or its name, help or rules changed (roadmap 4.11, D12). The definition alone: no answer
/// is ever in an event.
/// </summary>
/// <param name="PreviousFieldName">The name it had, where that changed.</param>
/// <param name="PreviousRules">The rules it had, where they changed; null for a new field too.</param>
public sealed record AddedFieldSavedDomainEvent(
    Guid AddedFieldId, Guid AgencyId, string FieldName, string? PreviousFieldName, bool HelpChanged,
    AddedFieldRules Rules, AddedFieldRules? PreviousRules, bool Created) : DomainEvent;

/// <summary>A field was switched on, or off, which is how one is retired.</summary>
public sealed record AddedFieldActiveChangedDomainEvent(Guid AddedFieldId, Guid AgencyId, string FieldName, bool IsActive) : DomainEvent;

/// <summary>A field was given another place among the agency's, counted from 1.</summary>
public sealed record AddedFieldMovedDomainEvent(Guid AddedFieldId, Guid AgencyId, string FieldName, int From, int To) : DomainEvent;

/// <summary>A field and its wordings were deleted for good.</summary>
public sealed record AddedFieldDeletedDomainEvent(Guid AddedFieldId, Guid AgencyId, string FieldName) : DomainEvent;
