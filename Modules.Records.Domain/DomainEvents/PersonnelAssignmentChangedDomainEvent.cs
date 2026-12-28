namespace Modules.Records.Domain.DomainEvents;

/// <summary>What happened to a dated assignment (roadmap 1.3).</summary>
public static class PersonnelAssignmentChanges
{
    public const string Assigned = "Assigned";
    public const string Ended = "Ended";
    public const string Cancelled = "Cancelled";
}

/// <summary>
/// A user was assigned to a unit, or an assignment was ended or cancelled (roadmap 1.3). <see cref="AssignedUserId"/>
/// is the person assigned, not the one who changed it (the audit row names the acting user). <see cref="Confirmed"/> are the
/// permissions of modules limited to units whose opening the request confirmed (roadmap 1.3R, R10); null when none needed it.
/// </summary>
public sealed record PersonnelAssignmentChangedDomainEvent(
    Guid PersonnelId,
    Guid JurisdictionId,
    Guid AgencyId,
    Guid AssignedUserId,
    Guid AssignmentId,
    Guid UnitId,
    string Change,
    string Description,
    string[]? Confirmed = null)
    : DomainEvent;

/// <summary>
/// A person's badge or ID number in the agency was set, changed or cleared (officers of record, post-MVP item 1).
/// <see cref="PersonUserId"/> is the person, not the one who changed it (the audit row names the acting user).
/// </summary>
public sealed record PersonnelBadgeChangedDomainEvent(
    Guid PersonnelId,
    Guid JurisdictionId,
    Guid AgencyId,
    Guid PersonUserId,
    string? PreviousBadgeNumber,
    string? BadgeNumber,
    string Description)
    : DomainEvent;
