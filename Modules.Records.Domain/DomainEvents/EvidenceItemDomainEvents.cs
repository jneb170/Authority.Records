namespace Modules.Records.Domain.DomainEvents;

// Evidence item events carry ids, the tag (a code printed on the bag), kinds and sequence numbers only: never a person's name or
// number, a value someone typed, notes or reasons (roadmap 1.11, "Interaction with 1.4's audit", "What rows hold").

/// <summary>An item was taken into evidence (D1). Its first custody event's change row follows this one.</summary>
/// <param name="CustodyReason">Why it is held: a fixed code.</param>
/// <param name="RetentionClass">Its retention class at intake: a fixed code.</param>
public sealed record EvidenceItemTakenInDomainEvent(
    Guid EvidenceItemId,
    Guid JurisdictionId,
    Guid AgencyId,
    string TagNumber,
    string CustodyReason,
    string RetentionClass) : DomainEvent;

/// <summary>
/// One event was added to an item's chain of custody (D6). One change row per event, so the audit trail and the custody table
/// can be checked against each other both ways (D21; the keyed digest joins this row's payload with 1.11 PR 3a's second part).
/// </summary>
public sealed record EvidenceCustodyEventRecordedDomainEvent(
    Guid EvidenceItemId,
    Guid JurisdictionId,
    Guid AgencyId,
    string TagNumber,
    Guid CustodyEventId,
    int Sequence,
    string Kind,
    Guid? FromLocationId,
    Guid? ToLocationId,
    Guid? FromUserId,
    Guid? ToUserId,
    Guid? RefersToEventId,
    Guid? CorrectsEventId,
    bool IsLateEntry) : DomainEvent;

/// <summary>An item's notes changed. Never the notes themselves.</summary>
public sealed record EvidenceItemNotesUpdatedDomainEvent(
    Guid EvidenceItemId,
    Guid JurisdictionId,
    Guid AgencyId,
    string TagNumber) : DomainEvent;
