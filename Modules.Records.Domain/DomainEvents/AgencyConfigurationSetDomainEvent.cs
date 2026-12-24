namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// A configuration value was created or changed. <see cref="PreviousValue"/> is null on create;
/// it is recorded so the audit log shows what a setting such as TimeZoneId was changed from (#125).
/// <see cref="Restored"/> marks a setting set again after it was reset to its default (roadmap 1.26):
/// the agency was on the default, so there is no previous value to show. <see cref="Imported"/> marks a change made by
/// importing a configuration file, so the audit log tells it apart from one made by hand. <see cref="LockChangedTo"/> says
/// what the change did to the agency's lock over its roles and people (roadmap 3.11, D20): locked, unlocked, or null where it
/// left it alone. <see cref="Confirmed"/> are the restricted permissions the change made reach the whole agency, as the request
/// confirmed (roadmap 1.3R, R10); null when none needed it.
/// </summary>
public sealed record AgencyConfigurationSetDomainEvent(
    Guid AgencyConfigurationId,
    Guid JurisdictionId,
    Guid AgencyId,
    string Key,
    string Value,
    string? PreviousValue = null,
    bool Restored = false,
    bool Imported = false,
    bool? LockChangedTo = null,
    string[]? Confirmed = null)
    : DomainEvent;

/// <summary>
/// A configuration value was deleted; the agency falls back to the built-in default (#125). <see cref="Imported"/>: by an
/// import whose file left the setting out (roadmap 1.26). <see cref="WasLocked"/>: the agency's lock over its roles and people
/// went with it (roadmap 3.11, D20). <see cref="Confirmed"/>: as on <see cref="AgencyConfigurationSetDomainEvent"/>.
/// </summary>
public sealed record AgencyConfigurationDeletedDomainEvent(
    Guid AgencyConfigurationId,
    Guid JurisdictionId,
    Guid AgencyId,
    string Key,
    string PreviousValue,
    Guid UserId,
    bool Imported = false,
    bool WasLocked = false,
    string[]? Confirmed = null)
    : DomainEvent;
