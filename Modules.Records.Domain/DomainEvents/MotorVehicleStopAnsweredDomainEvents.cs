namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// An officer answered whether a citation came from a motor vehicle stop, or changed the answer (roadmap 1.17, amendment A4).
/// </summary>
/// <param name="Previous">The answer before; null when there was none.</param>
public sealed record CitationMotorVehicleStopAnsweredDomainEvent(Guid CitationId, bool FromMotorVehicleStop, bool? Previous, Guid ChangedByUserId) : DomainEvent;

/// <summary>As <see cref="CitationMotorVehicleStopAnsweredDomainEvent"/>, for an arrest.</summary>
public sealed record ArrestMotorVehicleStopAnsweredDomainEvent(Guid ArrestId, bool FromMotorVehicleStop, bool? Previous, Guid ChangedByUserId) : DomainEvent;
