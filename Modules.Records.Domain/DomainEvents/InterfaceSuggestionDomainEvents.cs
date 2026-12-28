namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// A report was started or changed by a suggestion a person accepted (roadmap 1G.0, D15), or the engine did (D17): ids and the names of the
/// fields, never what they hold. <paramref name="IncidentId"/> is the report.
/// </summary>
/// <param name="AcceptedByUserId">Who accepted it; <see cref="Guid.Empty"/> when nobody did, and the engine made the draft or the change (D17).</param>
/// <param name="DraftedForUserId">The officer the engine made the draft for; null for what a person accepted, and for a change.</param>
public sealed record InterfaceSuggestionAppliedDomainEvent(
    Guid SourceId,
    Guid IncidentId,
    Guid SuggestionId,
    Guid ConnectionId,
    Guid MessageId,
    Guid JurisdictionId,
    Guid AgencyId,
    Guid AcceptedByUserId,
    bool MadeReport,
    IReadOnlyList<string> Fields,
    Guid? DraftedForUserId = null)
    : DomainEvent;

/// <summary>What a suggestion did to a report was undone (roadmap 1G.0, D16): ids and the names of the fields put back.</summary>
public sealed record InterfaceSuggestionUndoneDomainEvent(
    Guid SourceId,
    Guid IncidentId,
    Guid SuggestionId,
    Guid ConnectionId,
    Guid JurisdictionId,
    Guid AgencyId,
    Guid UndoneByUserId,
    bool MadeReport,
    IReadOnlyList<string> Fields)
    : DomainEvent;
