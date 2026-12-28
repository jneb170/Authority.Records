using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Calls;

/// <summary>
/// One call in the calls list (roadmap 1G.0, D10): dispatch's values as it sent them. Whether it sent a caller and remarks is
/// said (<see cref="HasCaller"/>, <see cref="HasRemarks"/>), never what they are: those are read one call at a time (D11).
/// </summary>
/// <param name="Reports">How many reports were started from it (a deleted one is not counted).</param>
public sealed record CallListItemDto(
    Guid Id,
    string CallNumber,
    string? DispatchReportNumber,
    DateTime CallReceivedUtc,
    DateTime? ClearedUtc,
    string TypeReceived,
    string? TypeClosed,
    string? Priority,
    string? Address,
    string? PlaceName,
    string? City,
    string? Units,
    string? Officers,
    string? Disposition,
    CallReportNeed ReportNeed,
    bool HasCaller,
    bool HasRemarks,
    int Reports) : IAuditSubject
{
    /// <summary>The call, for the audit row of the list that returned it (roadmap 1.4).</summary>
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.CallForService, Id);
}

/// <summary>A report started from a call (D12).</summary>
/// <param name="LinkedBy">Who linked it; null when nobody did: the draft was started by itself (D17).</param>
public sealed record CallReportDto(Guid IncidentId, long RecordNumber, string IncidentNum, string Status, DateTime LinkedUtc, string? LinkedBy);

/// <summary>
/// One call as dispatch keeps it, read-only here (D10). <paramref name="OfficerName"/> and <paramref name="UnitName"/> are who and
/// what of ours the connection's crosswalks say the call's officer and unit are. <paramref name="Reports"/> are the reports
/// started from it, a deleted one left out; another may still be started.
/// </summary>
public sealed record CallDto(
    Guid Id,
    Guid ConnectionId,
    string ConnectionName,
    string CallNumber,
    string? SourceCallId,
    string? DispatchReportNumber,
    DateTime CallReceivedUtc,
    DateTime? DispatchedUtc,
    DateTime? EnrouteUtc,
    DateTime? ArrivedUtc,
    DateTime? ClearedUtc,
    string TypeReceived,
    string? TypeClosed,
    string? Priority,
    string? Address,
    string? PlaceName,
    string? City,
    string? Units,
    Guid? UnitId,
    string? UnitName,
    string? Officers,
    Guid? OfficerUserId,
    string? OfficerName,
    string? Disposition,
    CallReportNeed ReportNeed,
    bool HasCaller,
    bool HasRemarks,
    DateTime FirstHeldUtc,
    DateTime LastChangedUtc,
    IReadOnlyList<CallReportDto> Reports);

/// <summary>
/// A call's caller and remarks (D11): shown on the call's own page to a holder of <c>call.remarks</c>, one call at a time, each
/// reading audited. All null when dispatch sent none.
/// </summary>
public sealed record CallRemarksDto(Guid CallId, string? CallerName, string? CallerPhone, string? CallerAddress, string? Remarks)
{
    /// <summary>The call only: never what it holds.</summary>
    public override string ToString() => $"Caller and remarks of call {CallId}";
}
