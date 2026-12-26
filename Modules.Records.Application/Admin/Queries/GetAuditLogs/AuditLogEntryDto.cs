namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

/// <param name="RecordNumber">The audited record's number, with its <paramref name="NavigationUrl"/>; null when the
/// record has none, it was deleted and the reader may not see deleted records of its type (roadmap 1.3, D30), or the row is of a
/// submission's file, answer or preparation, filed under one of its reports, and the reader does not hold <c>nibrs.report</c> (<see cref="AuditLogStateReports"/>).</param>
/// <param name="RecordDeleted">True when the audited record is deleted. The row itself stays (the audit trail is never
/// filtered by deletion); its number and link are withheld from a reader who may not see the deleted record, who is
/// shown "deleted record" instead.</param>
/// <param name="RecordRestricted">True when the row is about a restricted record the reader may not see (roadmap 1.3,
/// PR 4c): its time, user, record type, action and number are shown; its message, payload and link are withheld. True as well
/// when it is a search that found, beside the record it is filed under, one whose details the reader is not shown: its message
/// and payload are withheld, and the number and link of the record it is filed under stay; and, the same way, when it says who may open a
/// marked record that the reader opens only by what others gave them (a place on its access list, its case or a task on the case).</param>
/// <param name="VictimPseudonymWithheld">True when the row is tied to an incident with a victim pseudonym in force whose
/// victim's name the reader may not see (roadmap 1.27 PR 3): its message and payload are withheld; its number and link stay.</param>
/// <param name="NameDetailsWithheld">True when the row is about a name record, a file, photo, merge, possible duplicate or
/// proposed update of one, a search of the name or the location index, a list of another index asked for by a person's record, a party of a protection order or a
/// warrant's person moved to another name, why the lock of either was taken over, which incident or arrest either goes with, or a change to a location (a refused one too, when it is filed under one), and the reader may not see every
/// protected victim's true name (the owner's rulings of 22 and 24 December 2026): its message, payload and <paramref name="CorrelationId"/> are withheld; the number and
/// link of a row that has one stay, but on a search, which would show the first name it found. A merge's, a possible
/// duplicate's, a photo's or a file's has none: only its text said which name. The same for every name and every location, so it does not say that
/// this one is protected; a row that only a protected name gets is not listed to such a reader at all.</param>
/// <param name="AggregateVersion">The record's version after the change; 0 for an access row, and for a row that says how many reports the agency sent the state,
/// to a reader without <c>nibrs.report</c>: its message says which month's submission it is about and no more, its payload is withheld, and the version would
/// count the reports that were answered (<see cref="AuditLogStateReports"/>).</param>
/// <param name="Category">What kind of row it is: <c>Change</c> for a change to a record, an access kind (<c>View</c>,
/// <c>Search</c>, <c>Print</c>, ...), <c>Command</c> for a refused or failed change, or <c>Authentication</c>, <c>Account</c>,
/// <c>AuditRead</c> or <c>Integrity</c> (roadmap 1.4).</param>
/// <param name="Outcome">How the attempt ended (CJIS AU-3): <c>Succeeded</c>, <c>Denied</c>, <c>Rejected</c>, <c>NotFound</c>,
/// <c>Conflict</c>, <c>Cancelled</c> or <c>Failed</c>. A change row is always <c>Succeeded</c>: it records a change that was saved.</param>
/// <param name="Source"><c>Web</c>, <c>Api</c>, <c>System</c>, or <c>Interface</c> for an outside system's call.</param>
/// <param name="ClientAddress">The client's address (CJIS AU-3(1)); null for system work and rows written before 1.4.</param>
/// <param name="SessionId">The session's id (its sign-in's <c>sid</c>), so a reviewer can follow a session from its sign-in
/// row (roadmap 1.4 PR 6b, from PR 4a's review); an outside system's key identifier for its calls;
/// null for system work.</param>
/// <param name="CorrelationId">The request the row was written in: its access row and the change rows its save wrote share it.
/// Null when <paramref name="NameDetailsWithheld"/>: it would lead to the report the person was entered on.</param>
/// <param name="AccessOutcome">For a change row, the outcome of the access row its request wrote, when the reader may see one:
/// a print's or export's "prepared" row says through it whether the copy was handed over (<c>Succeeded</c>) or not (PR 4b
/// part 1's access review). Null for an access row, and for a change whose request wrote no access row (a change that
/// succeeded writes its change rows only).</param>
public sealed record AuditLogEntryDto(
    Guid Id,
    DateTime OccurredOnUtc,
    string Severity,
    string RecordType,
    long? RecordNumber,
    string? NavigationUrl,
    string ActionType,
    string EventType,
    Guid? JurisdictionId,
    Guid AggregateId,
    long AggregateVersion,
    Guid? UserId,
    string ActorDisplayName,
    string Message,
    string Payload,
    bool RecordDeleted = false,
    bool RecordRestricted = false,
    bool VictimPseudonymWithheld = false,
    string Category = "Change",
    string Outcome = "Succeeded",
    string Source = "System",
    string? ClientAddress = null,
    string? SessionId = null,
    Guid? CorrelationId = null,
    string? AccessOutcome = null,
    bool NameDetailsWithheld = false);
