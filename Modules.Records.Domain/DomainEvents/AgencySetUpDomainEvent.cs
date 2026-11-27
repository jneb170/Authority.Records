namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// A new agency was set up from the defaults (roadmap 1.26), or an agency's missing defaults were applied. Raised on the
/// agency's first stored setting (its state), so the agency's own audit trail starts with what setup applied.
/// </summary>
/// <param name="SettingsWritten">The keys setup stored; every other setting follows its default.</param>
/// <param name="PicklistsSeeded">The picklists given their default items.</param>
/// <param name="NewAgency">True for a new agency; false when the defaults were applied to an existing one.</param>
/// <param name="AgencyName">The agency's name and code, as the identity store holds them.</param>
public sealed record AgencySetUpDomainEvent(
    Guid AgencyConfigurationId,
    Guid JurisdictionId,
    Guid AgencyId,
    string State,
    string TimeZoneId,
    IReadOnlyList<string> SettingsWritten,
    IReadOnlyList<string> PicklistsSeeded,
    bool NewAgency,
    string? AgencyName = null,
    string? AgencyCode = null)
    : DomainEvent;
