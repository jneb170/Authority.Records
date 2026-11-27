namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// An arrest's NIBRS arrestee fields (DE 43, DE 45 to DE 52) changed. Carries which data elements
/// changed, not their values, so the outbox and the audit trail hold no descriptors of the person
/// (age, sex, race, juvenile disposition), as the incident's NIBRS segment events do.
/// </summary>
public sealed record ArrestNibrsArresteeUpdatedDomainEvent(Guid ArrestId, IReadOnlyList<string> ChangedElements, Guid UserId) : DomainEvent;

/// <summary>A citation's NIBRS arrestee fields (DE 45 to DE 52) changed; as <see cref="ArrestNibrsArresteeUpdatedDomainEvent"/>.</summary>
public sealed record CitationNibrsArresteeUpdatedDomainEvent(Guid CitationId, IReadOnlyList<string> ChangedElements, Guid UserId) : DomainEvent;

/// <summary>
/// Whether a linked arrest is reported as the incident's arrestee (NIBRS Arrestee Segment) changed:
/// an arrest linked only for context, such as a third party arrested at the scene for another
/// offense, does not clear the incident.
/// </summary>
public sealed record IncidentArrestLinkReportingChangedDomainEvent(
    Guid LinkId, Guid ArrestId, Guid IncidentId, Guid JurisdictionId, bool ReportAsArrestee, Guid UserId) : DomainEvent;

/// <summary>As <see cref="IncidentArrestLinkReportingChangedDomainEvent"/>, for a citation linked to an incident.</summary>
public sealed record IncidentCitationLinkReportingChangedDomainEvent(
    Guid LinkId, Guid CitationId, Guid IncidentId, Guid JurisdictionId, bool ReportAsArrestee, Guid UserId) : DomainEvent;
