namespace Modules.Records.Domain.DomainEvents;

/// <summary>An agency added a pair of permissions it keeps apart (roadmap 1.3 PR 7c). The audit log names both and the mode.</summary>
public sealed record PermissionConflictAddedDomainEvent(
    Guid PermissionConflictId,
    Guid JurisdictionId,
    Guid AgencyId,
    string First,
    string Second,
    string Mode)
    : DomainEvent;

/// <summary>An agency changed what it does about one of its permission pairs (roadmap 1.3 PR 7c).</summary>
public sealed record PermissionConflictModeChangedDomainEvent(
    Guid PermissionConflictId,
    Guid JurisdictionId,
    Guid AgencyId,
    string First,
    string Second,
    string PreviousMode,
    string Mode)
    : DomainEvent;

/// <summary>An agency removed one of its permission pairs (roadmap 1.3 PR 7c).</summary>
public sealed record PermissionConflictRemovedDomainEvent(
    Guid PermissionConflictId,
    Guid JurisdictionId,
    Guid AgencyId,
    string First,
    string Second,
    string Mode)
    : DomainEvent;
