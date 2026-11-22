namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// Raised once when codes from a published code table are loaded into an agency's picklist,
/// with the table's source and how many codes were added.
/// </summary>
public sealed record PicklistCodeTableImportedDomainEvent(
    Guid JurisdictionId,
    Guid AgencyId,
    string PicklistType,
    string Source,
    int Added)
    : DomainEvent;
