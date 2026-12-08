using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Domain.DomainEvents;

// A NIBRS submission (roadmap 1.15, D1). The audit log keeps each event whole, so none carries a value from a report:
// the submission is named by its month and sequence, a record by its kind, id and record number, and the rest by counts.

/// <summary>A clerk asked for a month's submission (or for a failed one again); the worker builds it.</summary>
public sealed record NibrsSubmissionRequestedDomainEvent(
    Guid SubmissionId, int ReportingYear, int ReportingMonth, int Sequence, bool ZeroReportRequested, Guid UserId) : DomainEvent;

/// <summary>The worker built the submission: what it writes and what it holds.</summary>
public sealed record NibrsSubmissionPreparedDomainEvent(
    Guid SubmissionId, int ReportingYear, int ReportingMonth, int Sequence,
    int NewReports, int Replacements, int Deletes, int Held, int LineCount) : DomainEvent;

/// <summary>The build failed; the reason names no record.</summary>
public sealed record NibrsSubmissionFailedDomainEvent(
    Guid SubmissionId, int ReportingYear, int ReportingMonth, int Sequence, string Reason) : DomainEvent;

/// <summary>An unsent submission was discarded (D17), noting whether its file had been downloaded.</summary>
public sealed record NibrsSubmissionDiscardedDomainEvent(
    Guid SubmissionId, int ReportingYear, int ReportingMonth, int Sequence, bool FileWasDownloaded, Guid UserId) : DomainEvent;

/// <summary>The clerk recorded that the file was sent to the state program.</summary>
public sealed record NibrsSubmissionSentDomainEvent(
    Guid SubmissionId, int ReportingYear, int ReportingMonth, int Sequence, DateOnly SentOn, string? StateReference, int Items,
    Guid UserId) : DomainEvent;

/// <summary>A sent submission the state never received or processed was withdrawn (D16); its reports are due again.</summary>
public sealed record NibrsSubmissionWithdrawnDomainEvent(
    Guid SubmissionId, int ReportingYear, int ReportingMonth, int Sequence, int Items, Guid UserId) : DomainEvent;

/// <summary>A response file was loaded against the submission.</summary>
public sealed record NibrsSubmissionResponseLoadedDomainEvent(
    Guid SubmissionId, int ReportingYear, int ReportingMonth, int Sequence, Guid ResponseId, NibrsSubmissionResponseKind Kind,
    bool HasEndingRecord, int Matched, int Unmatched, Guid UserId) : DomainEvent;

/// <summary>
/// A response loaded against the wrong expectation was removed, with the outcomes it had set: those back to pending, and the
/// acceptances its rejections after acceptance had replaced given back (D15).
/// </summary>
public sealed record NibrsSubmissionResponseRemovedDomainEvent(
    Guid SubmissionId, int ReportingYear, int ReportingMonth, int Sequence, Guid ResponseId, int OutcomesReset, int AcceptancesRestored,
    Guid UserId) : DomainEvent;

/// <summary>Every item the submission sent has an outcome.</summary>
public sealed record NibrsSubmissionClosedDomainEvent(
    Guid SubmissionId, int ReportingYear, int ReportingMonth, int Sequence, int Accepted, int AcceptedWithWarnings, int Rejected) : DomainEvent;

/// <summary>One item's outcome was recorded, from a response or by the clerk.</summary>
public sealed record NibrsSubmissionItemOutcomeDomainEvent(
    Guid SubmissionId, int ReportingYear, int ReportingMonth, int Sequence, Guid ItemId, NibrsReportSourceKind? SourceKind,
    Guid? SourceId, long? SourceRecordNumber, NibrsSubmissionAction Action, NibrsSubmissionOutcome PreviousOutcome,
    NibrsSubmissionOutcome Outcome, NibrsOutcomeSource Source) : DomainEvent;
