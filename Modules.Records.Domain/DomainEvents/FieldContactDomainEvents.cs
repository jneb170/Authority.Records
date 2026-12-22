using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Domain.DomainEvents;

// Field contact events (roadmap 1.17) carry the contact's own ids, its kind and its reason's id, and a typed reason only
// where a rule asks for one. The people, vehicles and place on the contact are not on them, by name or by id, and neither is
// the narrative or a legal basis: what a disposal removes from the contact (D20) must not live on in the outbox and the audit
// trail, which are not rewritten (D20a).

/// <summary>A field contact was recorded, as a draft.</summary>
public sealed record FieldContactCreatedDomainEvent(
    Guid FieldContactId, Guid AgencyId, FieldContactKind Kind, Guid? ReasonId, Guid ChangedByUserId) : DomainEvent;

/// <summary>A field contact entered in error was deleted. <see cref="DeleteReason"/> is typed text, scrubbed in the audit row.</summary>
public sealed record FieldContactSoftDeletedDomainEvent(Guid FieldContactId, string DeleteReason, Guid DeletedByUserId) : DomainEvent;

public sealed record FieldContactRestoredDomainEvent(Guid FieldContactId, Guid RestoredByUserId) : DomainEvent;
