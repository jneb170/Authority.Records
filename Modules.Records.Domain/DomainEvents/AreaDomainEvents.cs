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

/// <summary>
/// Every report of an agency was given its area of a layer for the first time (roadmap 1.12, D21), by the background job: the layer and how
/// many reports, never one of them.
/// </summary>
public sealed record ReportsFirstStampedDomainEvent(Guid AreaStampRunId, Guid AreaLayerId, Guid AgencyId, string LayerName, int Reports)
    : DomainEvent;

/// <summary>An administrator asked for the areas of the reports of some days to be worked out again (roadmap 1.12, D22).</summary>
/// <param name="Reports">How many of those reports they can see, as they were told; the others are worked out again too.</param>
public sealed record ReportAreasRederiveRequestedDomainEvent(
    Guid AreaStampRunId, Guid AreaLayerId, Guid AgencyId, string LayerName, DateOnly FromDate, DateOnly ToDate, string RederiveReason, int Reports)
    : DomainEvent;
