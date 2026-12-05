namespace Modules.Records.Domain.DomainEvents;

// Supervisor review of arrest reports (roadmap 1.1 PR 7). The actor is UserId, which the audit factory reads first.
// The audit log serializes each event whole, so none carries free text: return comments and approval notes stay on the
// ArrestReview row, shown only to the report's authors and reviewers.

/// <summary>An arrest report was submitted for review.</summary>
public sealed record ArrestReviewSubmittedDomainEvent(
    Guid ArrestId,
    Guid ReviewId,
    Guid UserId)
    : DomainEvent;

/// <summary>A pending submission of an arrest report was withdrawn by its author or submitter.</summary>
public sealed record ArrestReviewWithdrawnDomainEvent(
    Guid ArrestId,
    Guid ReviewId,
    Guid UserId,
    Guid SubmittedByUserId)
    : DomainEvent;

/// <summary>A pending submission was approved. <see cref="IsSelfApproval"/>: the approver is one of its writers.</summary>
public sealed record ArrestReviewApprovedDomainEvent(
    Guid ArrestId,
    Guid ReviewId,
    Guid UserId,
    Guid SubmittedByUserId,
    bool IsSelfApproval,
    bool OpenedReport)
    : DomainEvent;

/// <summary>A pending submission was returned to its authors with comments.</summary>
public sealed record ArrestReviewReturnedDomainEvent(
    Guid ArrestId,
    Guid ReviewId,
    Guid UserId,
    Guid SubmittedByUserId)
    : DomainEvent;

/// <summary>
/// A change to the approved arrest sent it back for approval, where the agency requires re-approval after a change
/// (<see cref="Common.ReviewStatuses.Amended"/>).
/// </summary>
public sealed record ArrestAmendedDomainEvent(
    Guid ArrestId,
    Guid UserId)
    : DomainEvent;
