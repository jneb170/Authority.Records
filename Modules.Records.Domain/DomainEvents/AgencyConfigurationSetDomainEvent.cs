namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// A configuration value was created or changed. <see cref="PreviousValue"/> is null on create;
/// it is recorded so the audit log shows what a setting such as TimeZoneId was changed from (#125).
/// <see cref="Restored"/> marks a setting set again after it was reset to its default (roadmap 1.26):
/// the agency was on the default, so there is no previous value to show.
/// </summary>
public sealed record AgencyConfigurationSetDomainEvent(
    Guid AgencyConfigurationId,
    Guid JurisdictionId,
    Guid AgencyId,
    string Key,
    string Value,
    string? PreviousValue = null,
    bool Restored = false)
    : DomainEvent;

/// <summary>A configuration value was deleted; the agency falls back to the built-in default (#125).</summary>
public sealed record AgencyConfigurationDeletedDomainEvent(
    Guid AgencyConfigurationId,
    Guid JurisdictionId,
    Guid AgencyId,
    string Key,
    string PreviousValue,
    Guid UserId)
    : DomainEvent;
