namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// Raised once when codes from a published code table are loaded into an agency's picklist,
/// with the table's source and how many codes were added. It is raised on the first item the
/// load added, so its aggregate id (and the audit row's record id) is that item, not the load:
/// a load has no aggregate of its own. The event id identifies the load.
/// </summary>
public sealed record PicklistCodeTableImportedDomainEvent(
    Guid JurisdictionId,
    Guid AgencyId,
    string PicklistType,
    string Source,
    int Added)
    : DomainEvent;
