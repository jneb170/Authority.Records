namespace Modules.Records.Application.DTOs;

/// <summary>A row in a case queue.</summary>
public sealed record CaseListItemDto(
    Guid Id,
    Guid IncidentId,
    long IncidentRecordNumber,
    string IncidentNum,
    string IncidentSummary,
    DateTime? IncidentOccurredOn,
    string Status,
    Guid? PrimaryInvestigatorUserId,
    string? PrimaryInvestigatorName,
    Guid? AssignedUnitId,
    string? AssignedUnitName,
    string? Disposition,
    DateTime OpenedAtUtc,
    DateTime? AssignedAtUtc,
    DateTime StatusChangedAtUtc,
    DateTime? ClosedAtUtc,
    int AgeDays,
    int DaysInStatus);

/// <summary>The case page: current state plus its full assignment and status history.</summary>
public sealed record CaseDetailDto(
    CaseListItemDto Summary,
    string? DispositionReason,
    bool IncidentHasLinkedArrest,
    IReadOnlyList<CaseHistoryEntryDto> History);

/// <summary>One entry in the case timeline, newest first. Kind is "Status" or "Assignment".</summary>
public sealed record CaseHistoryEntryDto(
    DateTime OnUtc,
    string Kind,
    string Title,
    string? Detail,
    string? Reason,
    Guid ByUserId,
    string? ByName);

/// <summary>Open caseload for one investigator, by status.</summary>
public sealed record CaseloadRowDto(
    Guid InvestigatorUserId,
    string InvestigatorName,
    int Active,
    int Pending,
    int Total,
    int OldestDays);

/// <summary>Case counts for queue tabs and the dashboard.</summary>
public sealed record CaseQueueCountsDto(int Mine, int Unassigned, int Open, int Suspended, int Closed);
