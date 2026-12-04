namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// An arrest was made final (roadmap 1.4 PR 4c): its incidents may now close, and it may be archived. Raised once, when
/// <see cref="Entities.Arrest.Finalize"/> first marks it final, so the change trail says when and by whom.
/// </summary>
public sealed record ArrestFinalizedDomainEvent(
    Guid ArrestId,
    Guid JurisdictionId,
    Guid AgencyId) : DomainEvent;
