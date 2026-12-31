namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// An incident's family violence section changed (post-MVP item 7). Carries which parts changed and never what they say: neither whether
/// the incident is family violence nor anything about a victim is kept in the outbox. The audit entry has
/// both among its old and new values, for who may open the incident (roadmap 1.4)
/// (<see cref="Common.FamilyViolenceFields.ChangeLabels"/>). The answer is what the state's family violence indicator is derived from, so the
/// crime report and the figures follow this event.
/// </summary>
public sealed record IncidentFamilyViolenceUpdatedDomainEvent(Guid IncidentId, IReadOnlyList<string> ChangedParts, Guid UserId) : DomainEvent;
