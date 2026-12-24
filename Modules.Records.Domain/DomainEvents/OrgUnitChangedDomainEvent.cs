namespace Modules.Records.Domain.DomainEvents;

/// <summary>What happened to a unit of the agency's structure (roadmap 1.3).</summary>
public static class OrgUnitChanges
{
    public const string Created = "Created";
    public const string Updated = "Updated";
    public const string Moved = "Moved";
    public const string Deactivated = "Deactivated";
    public const string Reactivated = "Reactivated";

    /// <summary>The restriction its records carry from their creation was set, changed or cleared (PR 4c).</summary>
    public const string DefaultRestriction = "DefaultRestriction";
}

/// <summary>A unit of the agency's structure was created or changed (roadmap 1.3). The audit log names the change.</summary>
/// <param name="Reason">The reason given for a default restriction (<see cref="OrgUnitChanges.DefaultRestriction"/>), typed text.</param>
/// <param name="Confirmed">The permissions of modules limited to units whose opening a move confirmed (roadmap 1.3R, R10); null when none needed it.</param>
public sealed record OrgUnitChangedDomainEvent(
    Guid OrgUnitId,
    Guid JurisdictionId,
    Guid AgencyId,
    string Change,
    string Description,
    string? Reason = null,
    string[]? Confirmed = null)
    : DomainEvent;
