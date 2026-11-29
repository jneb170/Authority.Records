namespace Modules.Records.Application.DTOs;

public sealed record NarrativeDto(
    Guid Id,
    long RecordNumber,
    Guid JurisdictionId,
    string Title,
    string Content,
    bool IsLocked,
    Guid? LockedByUserId,
    Guid CreatedBy,
    Guid? ModifiedBy,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    bool IsSupplement = false)
{
    /// <summary>
    /// The record's content version (1.25 PR 5), to send back as <c>expectedVersion</c> with a save; a save over a
    /// newer one is refused. It is the version this answer's content was copied with: the read model's row carries it,
    /// so a row a projection left behind hands out the older version and a save made from it is refused.
    /// <c>RecordVersionBehavior</c> fills it from the record only for a row written before rows stored it.
    /// </summary>
    public Guid Version { get; init; }

    /// <summary>
    /// A supplement's review state (1.1 PR 6), one of <c>ReviewStatuses</c>: NotRequired, NotSubmitted, Pending, Returned
    /// or Approved. Null for a report narrative, which is reviewed with its report.
    /// </summary>
    public string? SupplementReviewStatus { get; init; }
}
