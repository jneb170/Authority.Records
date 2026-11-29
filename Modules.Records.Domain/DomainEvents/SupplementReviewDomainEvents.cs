namespace Modules.Records.Domain.DomainEvents;

// Supplement review (roadmap 1.1 PR 6). Raised by the supplement's NarrativeLink. The audit log serializes each event
// whole, so they carry ids and flags only: no comments, notes or narrative text.

/// <summary>A supplement was submitted for review.</summary>
public sealed record SupplementReviewSubmittedDomainEvent(
    Guid IncidentId,
    Guid NarrativeLinkId,
    Guid NarrativeId,
    Guid ReviewId,
    Guid UserId)
    : DomainEvent;

/// <summary>A pending supplement submission was taken back by its creator or submitter.</summary>
public sealed record SupplementReviewWithdrawnDomainEvent(
    Guid IncidentId,
    Guid NarrativeLinkId,
    Guid NarrativeId,
    Guid ReviewId,
    Guid UserId,
    Guid SubmittedByUserId)
    : DomainEvent;

/// <summary>A pending supplement submission was approved. <see cref="IsSelfApproval"/>: the approver is one of its writers.</summary>
public sealed record SupplementReviewApprovedDomainEvent(
    Guid IncidentId,
    Guid NarrativeLinkId,
    Guid NarrativeId,
    Guid ReviewId,
    Guid UserId,
    Guid SubmittedByUserId,
    bool IsSelfApproval)
    : DomainEvent;

/// <summary>A pending supplement submission was returned to its authors with comments.</summary>
public sealed record SupplementReviewReturnedDomainEvent(
    Guid IncidentId,
    Guid NarrativeLinkId,
    Guid NarrativeId,
    Guid ReviewId,
    Guid UserId,
    Guid SubmittedByUserId)
    : DomainEvent;
