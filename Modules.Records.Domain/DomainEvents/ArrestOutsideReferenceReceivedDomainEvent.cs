namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// The jail's system said something of an arrest (roadmap 1G.0 PR 13b, D24): which kind of thing, through which connection and in which message. Never what
/// it said: a booking number leads to the person in the jail's system, so neither the outbox nor the audit trail holds it.
/// </summary>
public sealed record ArrestOutsideReferenceReceivedDomainEvent(
    Guid ReferenceId, Guid ArrestId, string Kind, Guid ConnectionId, Guid MessageId, Guid JurisdictionId, Guid AgencyId) : DomainEvent;
