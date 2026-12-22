namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// A report was started from a call for service, or, <paramref name="ToExistingReport"/>, one written already was linked to it
/// (roadmap 1G.0, D12): ids only, never the call's number or type.
/// </summary>
public sealed record CallLinkedToIncidentDomainEvent(
    Guid LinkId,
    Guid CallId,
    Guid IncidentId,
    Guid JurisdictionId,
    Guid AgencyId,
    Guid LinkedByUserId,
    bool ToExistingReport = false)
    : DomainEvent;
