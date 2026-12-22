namespace Modules.Records.Domain.DomainEvents;

/// <summary>A report was started from a call for service (roadmap 1G.0, D12): ids only, never the call's number or type.</summary>
public sealed record CallLinkedToIncidentDomainEvent(
    Guid LinkId,
    Guid CallId,
    Guid IncidentId,
    Guid JurisdictionId,
    Guid AgencyId,
    Guid LinkedByUserId)
    : DomainEvent;
