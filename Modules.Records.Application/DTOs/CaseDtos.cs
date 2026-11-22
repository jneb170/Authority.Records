namespace Modules.Records.Application.DTOs;

/// <summary>A row in a case queue.</summary>
/// <param name="NextTaskDueOn">Earliest due date among the open tasks (agency date).</param>
/// <param name="HasOverdueTask">An open task is past its due date.</param>
/// <param name="SupplementDueOn">When the next progress supplement is due; null unless the case is active and the agency requires them.</param>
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
    bool IsStalled,
    DateTime? LastSupplementAtUtc,
    int OpenTaskCount,
    DateOnly? NextTaskDueOn,
    bool HasOverdueTask,
    DateOnly? SupplementDueOn,
    bool IsSupplementOverdue)
{
    /// <summary>An overdue task or an overdue progress supplement: the case is in the "Overdue" queue.</summary>
    public bool IsOverdue => HasOverdueTask || IsSupplementOverdue;
}

/// <summary>The case page: current state, its activity log, and its full assignment and status history.</summary>
public sealed record CaseDetailDto(
    CaseListItemDto Summary,
    string? DispositionReason,
    bool IncidentHasLinkedArrest,
    IReadOnlyList<CaseHistoryEntryDto> History,
    IReadOnlyList<CaseActivityDto> Activities,
    int StalledAfterDays,
    IReadOnlyList<CaseTaskDto> Tasks,
    int SupplementIntervalDays,
    DateOnly Today);

/// <summary>A task on a case. Open tasks first by due date, then done and cancelled ones, latest first.</summary>
public sealed record CaseTaskDto(
    Guid Id,
    Guid CaseId,
    string TypeCode,
    string TypeLabel,
    string Instructions,
    Guid AssigneeUserId,
    string? AssigneeName,
    DateOnly DueOn,
    string Status,
    bool IsOverdue,
    int DaysOverdue,
    DateTime AssignedOnUtc,
    Guid AssignedByUserId,
    string? AssignedByName,
    DateTime? CompletedOnUtc,
    string? CompletedByName,
    Guid? CompletedActivityId,
    DateTime? CancelledOnUtc,
    string? CancelledByName,
    string? CancelReason)
{
    public bool IsOpen => Status == "Open";
}

/// <summary>A task in someone's task list, with the case it belongs to.</summary>
public sealed record CaseTaskListItemDto(
    CaseTaskDto Task,
    long IncidentRecordNumber,
    string IncidentNum,
    string IncidentSummary,
    string CaseStatus,
    string? PrimaryInvestigatorName);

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
    int Stalled,
    int Overdue);

/// <summary>Case counts for queue tabs and the dashboard.</summary>
/// <param name="Stalled">Assigned, open cases with no activity or supplement in <paramref name="StalledAfterDays"/> days.</param>
/// <param name="Overdue">Open cases with an overdue task or an overdue progress supplement.</param>
/// <param name="MyTasks">Open tasks assigned to the signed-in user, on any case.</param>
/// <param name="MyOverdueTasks">Of those, the ones past their due date.</param>
/// <param name="SupplementIntervalDays">The agency's progress-supplement interval; 0 when not required.</param>
public sealed record CaseQueueCountsDto(
    int Mine,
    int Unassigned,
    int Open,
    int Suspended,
    int Closed,
    int Stalled,
    int StalledAfterDays,
    int Overdue = 0,
    int MyTasks = 0,
    int MyOverdueTasks = 0,
    int SupplementIntervalDays = 0);
