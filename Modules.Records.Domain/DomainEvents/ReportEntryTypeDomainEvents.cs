namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// One of an agency's "What happened?" types was added or changed (roadmap 4.13, entry by type, E6). The event holds the name
/// and the pattern, which an administrator chose, and how many charges the type names; the audit row says what kind of change it was.
/// </summary>
/// <param name="ChargeCount">How many charges the agency chose for it; null while it follows its state's usual ones.</param>
public sealed record ReportEntryTypeSavedDomainEvent(
    Guid TypeId, Guid AgencyId, string TypeName, string Pattern, bool Created, int? ChargeCount) : DomainEvent;

/// <summary>A type was switched off (no longer on the list a new report starts from) or on again.</summary>
public sealed record ReportEntryTypeActiveChangedDomainEvent(
    Guid TypeId, Guid AgencyId, string TypeName, bool IsActive) : DomainEvent;

/// <summary>The order of an agency's types changed: raised once, on the first type that moved.</summary>
/// <param name="Moved">How many types changed place.</param>
public sealed record ReportEntryTypesReorderedDomainEvent(Guid TypeId, Guid AgencyId, int Moved) : DomainEvent;
