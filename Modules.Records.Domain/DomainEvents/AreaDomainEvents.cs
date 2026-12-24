namespace Modules.Records.Domain.DomainEvents;

/// <summary>An agency's area layer was added or changed (roadmap 1.12, D14): what it says of itself, never a boundary.</summary>
/// <param name="PreviousLayerName">The name it had, where that changed.</param>
/// <param name="ParentLayerName">The layer it is within now, or null.</param>
/// <param name="ChangedFields">What changed, comma-separated; null for a new one.</param>
public sealed record AreaLayerSavedDomainEvent(
    Guid AreaLayerId, Guid AgencyId, string LayerName, string? PreviousLayerName, string LayerKind, string? ParentLayerName, bool UsableInPublicOutputs,
    string? ChangedFields, bool Created) : DomainEvent;

/// <summary>What happened to a boundary version.</summary>
public static class AreaVersionChanges
{
    public const string Loaded = "Loaded";
    public const string Activated = "Activated";
    public const string Deleted = "Deleted";
}

/// <summary>
/// A boundary version was loaded as a draft, put in force from its date, or deleted while it was a draft (roadmap 1.12, D14, D16). The file by
/// its name, size, digest and counts, never what it holds.
/// </summary>
/// <param name="Change">One of <see cref="AreaVersionChanges"/>.</param>
/// <param name="ReplacedVersionId">The version of the same date whose place an activated one took.</param>
public sealed record AreaVersionChangedDomainEvent(
    Guid AreaVersionId, Guid AreaLayerId, Guid AgencyId, string Change, string LayerName, DateOnly EffectiveOn, string Format,
    string FileName, long FileBytes, string FileSha256, int AreaCount, int RefusedCount, Guid? ReplacedVersionId) : DomainEvent;
