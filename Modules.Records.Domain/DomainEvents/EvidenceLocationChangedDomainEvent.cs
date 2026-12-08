namespace Modules.Records.Domain.DomainEvents;

/// <summary>What happened to one of the agency's evidence storage locations (roadmap 1.11, D10).</summary>
public static class EvidenceLocationChanges
{
    public const string Created = "Created";
    public const string Updated = "Updated";
    public const string Moved = "Moved";
    public const string Deactivated = "Deactivated";
    public const string Reactivated = "Reactivated";
}

/// <summary>
/// An evidence storage location was created or changed (roadmap 1.11, D10). The audit row names the location by its code and
/// kind and, for an update, the fields that changed; never a name or an address someone typed (the spec's "What rows hold").
/// </summary>
/// <param name="Code">The location's code after the change: a code, like a tag, printed on its label.</param>
/// <param name="Kind">The location's kind after the change.</param>
/// <param name="ChangedFields">For <see cref="EvidenceLocationChanges.Updated"/>, the fields that changed, comma-separated.</param>
/// <param name="ParentId">For <see cref="EvidenceLocationChanges.Created"/> and <see cref="EvidenceLocationChanges.Moved"/>, the location it is now under (null: the top).</param>
/// <param name="PreviousCode">For an update that changed the code, the code it had: a label printed with it may still be on the shelf.</param>
public sealed record EvidenceLocationChangedDomainEvent(
    Guid LocationId,
    Guid JurisdictionId,
    Guid AgencyId,
    string Change,
    string Code,
    string Kind,
    string? ChangedFields = null,
    Guid? ParentId = null,
    string? PreviousCode = null)
    : DomainEvent;
