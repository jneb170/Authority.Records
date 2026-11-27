using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Domain.DomainEvents;

// A NIBRS report's state at the state program (roadmap 1.2, specification section 5). The audit log keeps each event
// whole, so none carries the projection, a person's descriptors or free text beyond the state's own confirmation
// number: the record is named by its kind, id and record number, and the change by its segment names.

/// <summary>A records clerk (or, from 1.15, a response file) recorded that the state accepted the report as shown.</summary>
/// <param name="Reference">The state's confirmation number, when the clerk entered one.</param>
/// <param name="PreviousStatus">The report's status before, or null when it was never accepted.</param>
public sealed record NibrsReportAcceptedDomainEvent(
    Guid ReportId,
    NibrsReportSourceKind SourceKind,
    Guid SourceId,
    long SourceRecordNumber,
    NibrsReportType ReportType,
    string Fingerprint,
    DateOnly AcceptedOn,
    string? Reference,
    NibrsReportStatus? PreviousStatus,
    Guid UserId) : DomainEvent;

/// <summary>The state deleted the report (action D), as recorded by a records clerk.</summary>
public sealed record NibrsReportDeletedDomainEvent(
    Guid ReportId,
    NibrsReportSourceKind SourceKind,
    Guid SourceId,
    long SourceRecordNumber,
    NibrsReportType ReportType,
    DateOnly DeletedOn,
    NibrsReportStatus PreviousStatus,
    Guid UserId) : DomainEvent;

/// <summary>
/// The tracker found the record no longer matches what the state accepted (or matches it again, or is no longer that
/// kind of report). Raised by the tracker on behalf of whoever changed the record; carries no actor of its own.
/// </summary>
/// <param name="ChangeSummary">Which segments differ, or why the report needs deleting; no values.</param>
public sealed record NibrsReportStatusChangedDomainEvent(
    Guid ReportId,
    NibrsReportSourceKind SourceKind,
    Guid SourceId,
    long SourceRecordNumber,
    NibrsReportType ReportType,
    NibrsReportStatus PreviousStatus,
    NibrsReportStatus Status,
    string? ChangeSummary) : DomainEvent;
