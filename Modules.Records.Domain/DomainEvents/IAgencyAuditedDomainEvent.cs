namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// A domain event about one agency's records raised by an aggregate that belongs to no one agency (a name merge, in
/// the jurisdiction's shared index): its audit row is written in <see cref="AgencyId"/>, so that agency's audit
/// readers see it and no other agency's do (roadmap 1.3, D35).
/// </summary>
public interface IAgencyAuditedDomainEvent : IDomainEvent
{
    /// <summary>The agency whose records the event is about, whose audit trail it joins.</summary>
    Guid AgencyId { get; }
}
