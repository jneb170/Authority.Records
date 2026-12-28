namespace Modules.Records.Application.Abstractions.Audit;

/// <summary>
/// What kind of access a MediatR request is, for the audit trail (roadmap 1.4,
/// <c>Documents/specs/1.4-complete-audit.md</c>). Every request declares one with <see cref="AuditedAttribute"/>, and
/// <c>AuditBehavior</c> decides from it what to record. Which kinds are recorded is fixed by the CJIS Security Policy
/// (AU-2), not an agency setting.
/// </summary>
public enum AuditKind
{
    /// <summary>Shows one record, or part of one (its charges, narratives, people, mugshots, relationships). Needs a subject.</summary>
    View,

    /// <summary>Finds records from criteria the user typed. The criteria and the records returned are recorded.</summary>
    Search,

    /// <summary>Lists records without typed criteria: paged lists, map markers, recent activity. Filters and count are recorded.</summary>
    List,

    /// <summary>Produces a printable document of a record. Needs a subject; always writes its access row.</summary>
    Print,

    /// <summary>Sends records out of the system as a file. The response lists the records; always writes its access row.</summary>
    Export,

    /// <summary>Changes records. A success is recorded by its domain-event rows; an access row only when it wrote none.</summary>
    Change,

    /// <summary>Agency administration: users, roles, settings, picklists, charges, code tables, maintenance. Always recorded.</summary>
    Admin,

    /// <summary>
    /// Reads, verifies or acknowledges the audit log, or changes an audit setting (CJIS AU-2 c (5)). Always recorded, and
    /// shown only to those who manage the log (roadmap 1.4, D20).
    /// </summary>
    AuditRead,

    /// <summary>
    /// Picklists, the charge catalog, settings reads, lock state and renewals, counts. No criminal justice information or
    /// person data, so only refused and failed attempts are recorded, and a read about one record that was not found.
    /// </summary>
    Reference,

    /// <summary>
    /// Tabulates records without showing them: a standard report, a custom report's run, the analytics summary (roadmap
    /// 1.21, D30). One row per run, success or failure, coalesced like a <see cref="List"/>. It keeps the request's
    /// parameters and what the response says about the run (<see cref="IAuditReportSummary"/>: the definition and its
    /// version, the audience, the as-of time, the records counted and the cells shown and suppressed), and names no
    /// record: a drill-down, which shows records, is a <see cref="List"/>.
    /// </summary>
    Report,
}
