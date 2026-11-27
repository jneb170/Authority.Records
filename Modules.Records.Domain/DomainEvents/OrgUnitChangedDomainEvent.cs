namespace Modules.Records.Domain.DomainEvents;

/// <summary>What happened to a unit of the agency's structure (roadmap 1.3).</summary>
public static class OrgUnitChanges
{
    public const string Created = "Created";
    public const string Updated = "Updated";
    public const string Moved = "Moved";
    public const string Deactivated = "Deactivated";
    public const string Reactivated = "Reactivated";
}

/// <summary>A unit of the agency's structure was created or changed (roadmap 1.3). The audit log names the change.</summary>
public sealed record OrgUnitChangedDomainEvent(
    Guid OrgUnitId,
    Guid JurisdictionId,
    Guid AgencyId,
    string Change,
    string Description)
    : DomainEvent;
