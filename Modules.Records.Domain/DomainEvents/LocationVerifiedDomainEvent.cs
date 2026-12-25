using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.DomainEvents;

/// <summary>A person confirmed that a location is right as it is recorded (roadmap 1.12, D8). Nothing else about it changed.</summary>
public sealed record LocationVerifiedDomainEvent(Guid LocationId, Guid VerifiedByUserId) : DomainEvent;
