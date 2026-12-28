namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// A draft's type was changed (roadmap 4.13, entry by type, E10). The offenses and charges the change put on and took off raise
/// their own events; this one says the type did it, so the trail never shows them as the officer's own additions. It holds ids,
/// the product's pattern names and offense codes, and no word anyone typed: not the type's name, which an administrator chose.
/// </summary>
/// <param name="PreviousEntryTypeId">The type the draft had; null for one started blank.</param>
/// <param name="OffensesPutOn">The codes of the offenses the new type put on.</param>
/// <param name="OffensesTakenOff">The codes of the old type's offenses that went, each untouched.</param>
public sealed record IncidentEntryTypeChangedDomainEvent(
    Guid IncidentId,
    Guid EntryTypeId,
    string Pattern,
    Guid? PreviousEntryTypeId,
    string? PreviousPattern,
    IReadOnlyList<string> OffensesPutOn,
    IReadOnlyList<string> OffensesTakenOff,
    Guid UserId) : DomainEvent;
