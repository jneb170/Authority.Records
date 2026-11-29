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
    /// newer one is refused. Read from the record itself by <c>RecordVersionBehavior</c>, so every answer that carries
    /// the record has it.
    /// </summary>
    public Guid Version { get; init; }

    /// <summary>
    /// A supplement's review state (1.1 PR 6), one of <c>ReviewStatuses</c>: NotRequired, NotSubmitted, Pending, Returned
    /// or Approved. Null for a report narrative, which is reviewed with its report.
    /// </summary>
    public string? SupplementReviewStatus { get; init; }
}
