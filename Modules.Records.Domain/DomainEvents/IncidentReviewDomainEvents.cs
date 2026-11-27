namespace Modules.Records.Domain.DomainEvents;

// Supervisor report review (roadmap 1.1). The actor is UserId, which the audit factory reads first. The audit
// log serializes each event whole, so none carries free text: return comments and approval notes stay on the
// IncidentReview row, shown only to the report's authors and reviewers.

/// <summary>An incident report was submitted for review.</summary>
public sealed record IncidentReviewSubmittedDomainEvent(
    Guid IncidentId,
    Guid ReviewId,
    Guid UserId,
    int NibrsErrorCount,
    int NibrsWarningCount)
    : DomainEvent;

/// <summary>A pending submission was withdrawn by its author, or when the report was voided.</summary>
public sealed record IncidentReviewWithdrawnDomainEvent(
    Guid IncidentId,
    Guid ReviewId,
    Guid UserId,
    Guid SubmittedByUserId,
    bool OnVoid)
    : DomainEvent;

/// <summary>A pending submission was approved. <see cref="IsSelfApproval"/>: the approver is one of its authors.</summary>
public sealed record IncidentReviewApprovedDomainEvent(
    Guid IncidentId,
    Guid ReviewId,
    Guid UserId,
    Guid SubmittedByUserId,
    bool IsSelfApproval,
    bool OpenedReport,
    int NibrsErrorCount)
    : DomainEvent;

/// <summary>A pending submission was returned to its authors with comments.</summary>
public sealed record IncidentReviewReturnedDomainEvent(
    Guid IncidentId,
    Guid ReviewId,
    Guid UserId,
    Guid SubmittedByUserId)
    : DomainEvent;

/// <summary>
/// An approved report was taken for editing in an amendment (PR 3). The reason is the one free text an amendment
/// carries, and it is in the audit trail as the void and reopen reasons are.
/// </summary>
public sealed record IncidentAmendmentStartedDomainEvent(
    Guid IncidentId,
    Guid AmendmentId,
    Guid UserId,
    string Reason)
    : DomainEvent;

/// <summary>
/// The first change in an amendment sent the approved report back for approval, where the agency requires
/// re-approval after an amendment (<see cref="Common.ReviewStatuses.Amended"/>).
/// </summary>
public sealed record IncidentAmendedDomainEvent(
    Guid IncidentId,
    Guid AmendmentId,
    Guid UserId)
    : DomainEvent;
