using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

/// <param name="RecordNumber">A record's number: the rows about it, whether they name it as their subject or list it among
/// the records a search returned, an export contained or a request named (roadmap 1.4 PR 6b, the <c>AuditEntrySubjects</c>
/// rows), so "who viewed, searched for, printed or exported this record" is one filter. A listed record is matched only when
/// the reader may see it in full.</param>
/// <param name="Outcome">How the attempt ended (<see cref="AuditOutcomes"/>).</param>
/// <param name="Source">Where it came from (<see cref="AuditSources"/>).</param>
/// <param name="SubjectRecordType">Narrows <paramref name="RecordNumber"/> to a record of this type (an incident's number
/// from an arrest's of the same number); given only with it.</param>
/// <param name="SessionId">A session's id (the <c>sid</c> of the sign-in), to follow a session from its sign-in.</param>
/// <param name="CorrelationId">One request: its access row and the change rows its save wrote.</param>
/// <param name="ClientAddress">The client's address, as the rows hold it.</param>
public sealed record AuditLogSearchRequest(
    string? Severity = null,
    string? RecordType = null,
    long? RecordNumber = null,
    string? ActionType = null,
    Guid? UserId = null,
    DateTime? FromUtc = null,
    DateTime? ToUtc = null,
    // Free text an investigator types may be an identifier ("who searched 123-45-6789?"): never kept (roadmap 1.4).
    [property: AuditRedact(AuditMask.Omit)] string? SearchText = null,
    string SortField = AuditLogSortFields.OccurredOnUtc,
    bool SortDescending = true,
    int PageNumber = 1,
    int PageSize = 50,
    string Scope = AuditLogScopes.All,
    Guid? JurisdictionId = null,
    string? Category = null,
    [property: AuditKeep] string? Outcome = null,
    [property: AuditKeep] string? Source = null,
    [property: AuditKeep] string? SubjectRecordType = null,
    [property: AuditKeep] string? SessionId = null,
    Guid? CorrelationId = null,
    [property: AuditKeep] string? ClientAddress = null);
