namespace Modules.Records.Domain.DomainEvents;

/// <summary>An involvement's role or date changed. Carries the full new state, so a replay is harmless.</summary>
public sealed record InvolvementUpdatedDomainEvent(
    Guid InvolvementId,
    string IndexType,
    Guid RoleId,
    DateTime? InvolvedOn,
    int SequenceNumber,
    Guid UserId) : DomainEvent;
