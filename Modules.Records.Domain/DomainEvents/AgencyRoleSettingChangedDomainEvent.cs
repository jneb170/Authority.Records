namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// An agency gave one of its roles a value of an experience setting, changed it or took it away (roadmap 3.11, D22 and D28):
/// a change in the agency's trail. Names the role as its other changes do, by key and by the name the agency gave it (null on
/// a default role keeping the code's name). <see cref="Value"/> is null when the value was taken away, and
/// <see cref="PreviousValue"/> when the role had none.
/// </summary>
public sealed record AgencyRoleSettingChangedDomainEvent(
    Guid AgencyRoleSettingId,
    Guid JurisdictionId,
    Guid AgencyId,
    string RoleName,
    string? RoleDisplayName,
    string Key,
    string? Value,
    string? PreviousValue,
    bool Locked,
    bool WasLocked)
    : DomainEvent;
