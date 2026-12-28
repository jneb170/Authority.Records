using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.DomainEvents;

// Case events carry ids and codes only. Reasons are free text that can hold victim or suspect
// detail, so they stay in the case's history tables and out of the outbox and audit payloads.

/// <summary>A case was opened on an incident. Always Unassigned at this point.</summary>
public sealed record CaseOpenedDomainEvent(
    Guid CaseId,
    Guid IncidentId,
    Guid ChangedByUserId)
    : DomainEvent;

/// <summary>A primary investigator was assigned, or the case was reassigned to someone else or another unit.</summary>
public sealed record CaseAssignedDomainEvent(
    Guid CaseId,
    Guid IncidentId,
    Guid? PreviousInvestigatorUserId,
    Guid InvestigatorUserId,
    Guid? UnitId,
    Guid ChangedByUserId)
    : DomainEvent;

/// <summary>The primary investigator was removed and the case returned to the unassigned queue.</summary>
public sealed record CaseUnassignedDomainEvent(
    Guid CaseId,
    Guid IncidentId,
    Guid PreviousInvestigatorUserId,
    Guid ChangedByUserId)
    : DomainEvent;

/// <summary>The case moved between statuses, including suspension, closure and reopening.</summary>
public sealed record CaseStatusChangedDomainEvent(
    Guid CaseId,
    Guid IncidentId,
    CaseStatus PreviousStatus,
    CaseStatus NewStatus,
    string? Disposition,
    Guid ChangedByUserId)
    : DomainEvent;

/// <summary>
/// An entry was added to a case's activity log. The summary is free text and stays in the
/// activity table; the event carries the entry's id and type code only.
/// </summary>
public sealed record CaseActivityLoggedDomainEvent(
    Guid CaseId,
    Guid IncidentId,
    Guid ActivityId,
    string TypeCode,
    DateTime PerformedOnUtc,
    Guid ChangedByUserId)
    : DomainEvent;

/// <summary>An activity-log entry was struck. The reason stays in the activity table.</summary>
public sealed record CaseActivityStruckDomainEvent(
    Guid CaseId,
    Guid IncidentId,
    Guid ActivityId,
    Guid ChangedByUserId)
    : DomainEvent;

/// <summary>
/// A task was assigned on a case. The instructions are free text and stay in the task table; the
/// event carries ids, the type code and the due date.
/// </summary>
public sealed record CaseTaskAssignedDomainEvent(
    Guid CaseId,
    Guid IncidentId,
    Guid TaskId,
    string TypeCode,
    Guid AssigneeUserId,
    DateOnly DueOn,
    Guid ChangedByUserId)
    : DomainEvent;

/// <summary>An open task was handed to someone else or its due date moved.</summary>
public sealed record CaseTaskChangedDomainEvent(
    Guid CaseId,
    Guid IncidentId,
    Guid TaskId,
    Guid PreviousAssigneeUserId,
    Guid AssigneeUserId,
    DateOnly PreviousDueOn,
    DateOnly DueOn,
    Guid ChangedByUserId)
    : DomainEvent;

/// <summary>A task was done. Completing it logged the activity <paramref name="ActivityId"/>.</summary>
public sealed record CaseTaskCompletedDomainEvent(
    Guid CaseId,
    Guid IncidentId,
    Guid TaskId,
    Guid ActivityId,
    Guid ChangedByUserId)
    : DomainEvent;

/// <summary>A task was cancelled. The reason stays in the task table.</summary>
public sealed record CaseTaskCancelledDomainEvent(
    Guid CaseId,
    Guid IncidentId,
    Guid TaskId,
    Guid ChangedByUserId)
    : DomainEvent;

/// <summary>
/// The solvability factors on a case were recorded or changed. <paramref name="Factors"/> holds
/// the codes of the factors present, comma-separated (empty for none): codes, not report text.
/// </summary>
public sealed record CaseSolvabilityAssessedDomainEvent(
    Guid CaseId,
    Guid IncidentId,
    Guid AssessmentId,
    string Factors,
    int FactorCount,
    Guid ChangedByUserId)
    : DomainEvent;

/// <summary>
/// A case was screened: <paramref name="Decision"/> is <c>Accepted</c> (assigned for follow-up)
/// or <c>Declined</c> (not assigned, closed at intake with <paramref name="DeclineReason"/>). The
/// written explanation stays in the case's status history.
/// </summary>
public sealed record CaseScreenedDomainEvent(
    Guid CaseId,
    Guid IncidentId,
    string Decision,
    string? DeclineReason,
    Guid? UnitId,
    Guid ChangedByUserId)
    : DomainEvent;

/// <summary>
/// The investigator asked for the case to be suspended or closed (<paramref name="Kind"/> is
/// <c>Suspend</c> or <c>Close</c>) with <paramref name="Disposition"/>; it waits for a supervisor.
/// The written reason stays in the case's request history.
/// </summary>
public sealed record CaseClosureRequestedDomainEvent(
    Guid CaseId,
    Guid IncidentId,
    Guid RequestId,
    string Kind,
    string Disposition,
    Guid ChangedByUserId)
    : DomainEvent;

/// <summary>
/// A waiting suspension or closure request was decided: <paramref name="Outcome"/> is
/// <c>Approved</c> (the status change follows in its own event), <c>Returned</c> or
/// <c>Withdrawn</c>. The note stays in the request history.
/// </summary>
public sealed record CaseClosureRequestDecidedDomainEvent(
    Guid CaseId,
    Guid IncidentId,
    Guid RequestId,
    string Kind,
    string Outcome,
    string Disposition,
    Guid ChangedByUserId)
    : DomainEvent;

// Filing events carry ids and codes. Charges, the defendant's details, the prosecutor's notes and
// the packet itself stay in the filing tables.

/// <summary>A filing was started on a case (a draft), possibly refiling one the prosecutor returned.</summary>
public sealed record CaseFilingDraftedDomainEvent(
    Guid CaseId,
    Guid IncidentId,
    Guid FilingId,
    int Number,
    Guid ProsecutorOfficeId,
    Guid? RefilesFilingId,
    Guid ChangedByUserId)
    : DomainEvent;

/// <summary>A draft filing's details or checklist changed, or a filed one's prosecutor case number.</summary>
public sealed record CaseFilingChangedDomainEvent(
    Guid CaseId,
    Guid IncidentId,
    Guid FilingId,
    Guid ChangedByUserId)
    : DomainEvent;

/// <summary>A draft filing was discarded. It stays on the case.</summary>
public sealed record CaseFilingDiscardedDomainEvent(
    Guid CaseId,
    Guid IncidentId,
    Guid FilingId,
    Guid ChangedByUserId)
    : DomainEvent;

/// <summary>The case was sent to the prosecutor, with the first disclosure and its certification.</summary>
public sealed record CaseFiledDomainEvent(
    Guid CaseId,
    Guid IncidentId,
    Guid FilingId,
    int Number,
    Guid ProsecutorOfficeId,
    string CustodyStatus,
    string Method,
    int ChargeCount,
    int ItemCount,
    Guid ChangedByUserId)
    : DomainEvent;

/// <summary>Material found after filing was sent to the prosecutor in a supplemental disclosure.</summary>
public sealed record CaseFilingDisclosedDomainEvent(
    Guid CaseId,
    Guid IncidentId,
    Guid FilingId,
    int DisclosureNumber,
    int ItemCount,
    Guid ChangedByUserId)
    : DomainEvent;

/// <summary>The prosecutor's answer was recorded: accepted, returned for more work, or declined with a reason code.</summary>
public sealed record CaseFilingDecidedDomainEvent(
    Guid CaseId,
    Guid IncidentId,
    Guid FilingId,
    string Decision,
    string? DeclineReason,
    Guid ChangedByUserId)
    : DomainEvent;

/// <summary>A filing packet was generated and handed out: an audited dissemination of criminal justice information.</summary>
/// <param name="FileCount">How many of the case's files went along with it (roadmap 1.8, D26); null for the packet alone.</param>
public sealed record CaseFilingPacketExportedDomainEvent(
    Guid CaseId,
    Guid IncidentId,
    Guid FilingId,
    int FilingNumber,
    int? DisclosureNumber,
    Guid ChangedByUserId,
    int? FileCount = null)
    : DomainEvent;
