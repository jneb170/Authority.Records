namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// An agency narrative template was created, or its name, offense codes, text or kind changed (roadmap 2.4). The event holds
/// the name and the codes only, never the text: the audit row names the template and says what kind of change it was.
/// </summary>
public sealed record NarrativeTemplateSavedDomainEvent(
    Guid TemplateId, Guid AgencyId, string TemplateName, int CodeCount, bool Created, bool TextChanged,
    bool KindChanged = false) : DomainEvent;

/// <summary>A narrative template was switched off (no longer offered to writers) or on again.</summary>
public sealed record NarrativeTemplateActiveChangedDomainEvent(
    Guid TemplateId, Guid AgencyId, string TemplateName, bool IsActive) : DomainEvent;
