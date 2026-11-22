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
    int DaysInStatus,
    DateTime? LastActivityAtUtc,
    int? DaysSinceActivity,
    bool IsStalled);

/// <summary>The case page: current state, its activity log, and its full assignment and status history.</summary>
public sealed record CaseDetailDto(
    CaseListItemDto Summary,
    string? DispositionReason,
    bool IncidentHasLinkedArrest,
    IReadOnlyList<CaseHistoryEntryDto> History,
    IReadOnlyList<CaseActivityDto> Activities,
    int StalledAfterDays);

/// <summary>One activity-log entry, newest performed first. Struck entries are included and flagged.</summary>
public sealed record CaseActivityDto(
    Guid Id,
    string TypeCode,
    string TypeLabel,
    DateTime PerformedOnUtc,
    Guid PerformedByUserId,
    string? PerformedByName,
    DateTime LoggedOnUtc,
    string Summary,
    Guid? NarrativeId,
    long? NarrativeRecordNumber,
    string? NarrativeTitle,
    bool IsStruck,
    DateTime? StruckOnUtc,
    string? StruckByName,
    string? StrikeReason);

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
    int OldestDays,
    int Stalled);

/// <summary>Case counts for queue tabs and the dashboard.</summary>
/// <param name="Stalled">Assigned, open cases with no activity or supplement in <paramref name="StalledAfterDays"/> days.</param>
public sealed record CaseQueueCountsDto(int Mine, int Unassigned, int Open, int Suspended, int Closed, int Stalled, int StalledAfterDays);
