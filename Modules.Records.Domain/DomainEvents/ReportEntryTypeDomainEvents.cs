namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// One of an agency's "What happened?" types was added or changed (roadmap 4.13, entry by type, E6). The event holds the name
/// and the pattern, which an administrator chose, what of the type changed, and its charges before and after: a type that names
/// one charge puts it on reports by itself, so the trail keeps which it was.
/// </summary>
/// <param name="ChargeIds">The charges the agency chose for it, in order; null while it follows its state's usual ones.</param>
/// <param name="Changed">The parts of the type a change moved, each one of <see cref="ReportEntryTypeParts"/>; none for a new type.</param>
/// <param name="PreviousEntryTypeName">The name before a rename; null when the name is as it was.</param>
/// <param name="PreviousChargeIds">The charges before, where <see cref="ReportEntryTypeParts.Charges"/> changed: null there means the state's usual ones.</param>
public sealed record ReportEntryTypeSavedDomainEvent(
    Guid TypeId, Guid AgencyId, string EntryTypeName, string Pattern, bool Created, IReadOnlyList<Guid>? ChargeIds,
    IReadOnlyList<string> Changed, string? PreviousEntryTypeName = null, IReadOnlyList<Guid>? PreviousChargeIds = null) : DomainEvent;

/// <summary>What a change to a type can change, in the words the audit trail uses.</summary>
public static class ReportEntryTypeParts
{
    public const string Name = "name";
    public const string Hint = "hint";
    public const string Group = "group";
    public const string Kind = "kind chosen ahead";
    public const string OpenParts = "parts that start open";
    public const string Sentences = "sentences in the narrative";
    public const string Charges = "charges";
}

/// <summary>A type was switched off (no longer on the list a new report starts from) or on again.</summary>
public sealed record ReportEntryTypeActiveChangedDomainEvent(
    Guid TypeId, Guid AgencyId, string EntryTypeName, bool IsActive) : DomainEvent;

/// <summary>The order of an agency's types changed: raised once, on the first type that moved.</summary>
/// <param name="Moved">How many types changed place.</param>
public sealed record ReportEntryTypesReorderedDomainEvent(Guid TypeId, Guid AgencyId, int Moved) : DomainEvent;
