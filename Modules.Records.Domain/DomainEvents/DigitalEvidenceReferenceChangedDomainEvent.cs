namespace Modules.Records.Domain.DomainEvents;

/// <summary>What happened to a digital evidence reference (roadmap 1.11, D22).</summary>
public static class DigitalEvidenceReferenceChanges
{
    public const string Added = "Added";
    public const string Withdrawn = "Withdrawn";
}

/// <summary>
/// A reference to a recording another system holds was added to an incident, or withdrawn (roadmap 1.11, D22). Ids and picklist
/// codes only: never the system's id for the file or its SHA-256, which say which recording it is, nor why it was withdrawn (the
/// spec's "What rows hold").
/// </summary>
/// <param name="SystemCode">The system that holds it, a value of the agency's <c>DigitalEvidenceSystem</c> picklist.</param>
/// <param name="CategoryCode">What it shows, a value of the agency's <c>DigitalEvidenceCategory</c> picklist.</param>
public sealed record DigitalEvidenceReferenceChangedDomainEvent(
    Guid ReferenceId,
    Guid JurisdictionId,
    Guid AgencyId,
    Guid IncidentId,
    string Change,
    string SystemCode,
    string CategoryCode)
    : DomainEvent;
