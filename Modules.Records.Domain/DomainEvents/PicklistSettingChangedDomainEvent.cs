namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// Whether a value must be chosen from a picklist changed for an agency (roadmap 1.26: audited like any other
/// configuration change). <see cref="PreviousIsRequired"/> is null when the agency had no setting, which meant optional.
/// </summary>
public sealed record PicklistSettingChangedDomainEvent(
    Guid PicklistSettingId, Guid JurisdictionId, Guid AgencyId, string PicklistType, bool IsRequired, bool? PreviousIsRequired)
    : DomainEvent;
