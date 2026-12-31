using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Domain.DomainEvents;

// Field contact events (roadmap 1.17) carry the contact's own ids, its kind and its reason's id, and a typed reason only
// where a rule asks for one. The people, vehicles and place on the contact are not on them, by name or by id, and neither is
// the narrative or a legal basis: what a disposal removes from the contact (D20) must not live on in the outbox. The audit entry of
// a change has the old and new values beside the event (roadmap 1.4), and a disposal empties each entry that names the contact (D20a).

/// <summary>A field contact was recorded, as a draft.</summary>
public sealed record FieldContactCreatedDomainEvent(
    Guid FieldContactId, Guid AgencyId, FieldContactKind Kind, Guid? ReasonId, Guid ChangedByUserId) : DomainEvent;

/// <summary>A field contact entered in error was deleted. <see cref="DeleteReason"/> is typed text, scrubbed in the audit row.</summary>
public sealed record FieldContactSoftDeletedDomainEvent(Guid FieldContactId, string DeleteReason, Guid DeletedByUserId) : DomainEvent;

public sealed record FieldContactRestoredDomainEvent(Guid FieldContactId, Guid RestoredByUserId) : DomainEvent;

/// <summary>
/// What the contact says was changed (D10). <paramref name="Changed"/> names the parts that did (the people, the place, the
/// narrative), never what they say. <paramref name="ChangeReason"/> is typed text, scrubbed in the audit row, and is given
/// for a change after the review.
/// </summary>
public sealed record FieldContactChangedDomainEvent(
    Guid FieldContactId, IReadOnlyList<string> Changed, string? ChangeReason, Guid ChangedByUserId) : DomainEvent;

/// <summary>
/// The contact's officers were changed (A6): the reporting officer by their account, before and after, and nobody by name.
/// The two are the same when only the officers present changed. <paramref name="ChangeReason"/> as
/// <see cref="FieldContactChangedDomainEvent"/>'s.
/// </summary>
public sealed record FieldContactOfficersChangedDomainEvent(
    Guid FieldContactId, Guid? ReportingOfficerUserId, Guid? PreviousReportingOfficerUserId, string? ChangeReason, Guid ChangedByUserId)
    : DomainEvent;

/// <summary>A draft was submitted (D10).</summary>
public sealed record FieldContactSubmittedDomainEvent(Guid FieldContactId, FieldContactKind Kind, Guid SubmittedByUserId) : DomainEvent;

/// <summary>A submitted contact was marked reviewed (D11).</summary>
public sealed record FieldContactReviewedDomainEvent(Guid FieldContactId, Guid ReviewedByUserId) : DomainEvent;

/// <summary>A submitted contact was returned to its author as a draft (D11). <paramref name="ReturnReason"/> is typed text, scrubbed in the audit row.</summary>
/// <param name="SubmittedByUserId">Who had submitted it, which the draft no longer says; null in an event from before roadmap 4.4.</param>
public sealed record FieldContactReturnedDomainEvent(
    Guid FieldContactId, string ReturnReason, Guid ReturnedByUserId, Guid? SubmittedByUserId = null) : DomainEvent;

/// <summary>
/// The contact was tied to an incident, arrest or citation (D8), named by type and id. The row is about the contact, so the
/// other record is not named as an <c>IncidentId</c>, an <c>ArrestId</c> or a <c>CitationId</c>, which an audit row is filed
/// under first. <paramref name="LinkReason"/> is typed text, scrubbed in the audit row.
/// </summary>
public sealed record FieldContactLinkedDomainEvent(
    Guid FieldContactId, string LinkedRecordType, Guid LinkedRecordId, string? LinkReason, Guid LinkedByUserId) : DomainEvent;

/// <summary>A tie to an incident, arrest or citation was taken away (D8), as <see cref="FieldContactLinkedDomainEvent"/>.</summary>
public sealed record FieldContactUnlinkedDomainEvent(
    Guid FieldContactId, string LinkedRecordType, Guid LinkedRecordId, string? UnlinkReason, Guid UnlinkedByUserId) : DomainEvent;

/// <summary>
/// A person on the contact was pointed at another name record (D23) by a merge or its undoing (<paramref name="MergeId"/>), or
/// by a reviewer's correction, whose <paramref name="MoveReason"/> is typed text, scrubbed in the audit row. Neither name is on
/// it, by id either (D20a): the merge's own row and the correction's access row name them.
/// </summary>
public sealed record FieldContactPersonMovedDomainEvent(
    Guid FieldContactId, Guid? MergeId, string? MoveReason, Guid MovedByUserId) : DomainEvent;

/// <summary>
/// The contact was put on hold past its retention period (D19) until <paramref name="ReviewOn"/>, a day on the agency's calendar.
/// <paramref name="HoldReason"/> is typed text, scrubbed in the audit row.
/// </summary>
public sealed record FieldContactHoldPlacedDomainEvent(
    Guid FieldContactId, Guid HoldId, DateOnly ReviewOn, string HoldReason, Guid PlacedByUserId) : DomainEvent;

/// <summary>A hold on the contact was released (D19). <paramref name="ReleaseReason"/> is typed text, scrubbed in the audit row.</summary>
public sealed record FieldContactHoldReleasedDomainEvent(
    Guid FieldContactId, Guid HoldId, string ReleaseReason, Guid ReleasedByUserId) : DomainEvent;

/// <summary>
/// The disposal of expired contacts was proposed (D20). It names none of them, and none of what was typed: a proposal may be withdrawn, and
/// these entries are read by whoever reads the audit log.
/// </summary>
public sealed record FieldContactDisposalProposedDomainEvent(
    Guid DisposalId, int ContactCount, bool RequiresAnotherUser, Guid ProposedByUserId) : DomainEvent;

/// <summary>
/// Contacts were disposed of (D20): what they said of anybody is gone, for good. They are named by number alone, not by id: this entry is the
/// record of what became of them, and is not one of theirs.
/// </summary>
public sealed record FieldContactDisposalConfirmedDomainEvent(
    Guid DisposalId, IReadOnlyList<long> RecordNumbers, Guid ProposedByUserId, Guid ConfirmedByUserId) : DomainEvent;

/// <summary>A proposal was taken back, and nothing was removed (D20).</summary>
public sealed record FieldContactDisposalWithdrawnDomainEvent(Guid DisposalId, int ContactCount, Guid WithdrawnByUserId) : DomainEvent;
