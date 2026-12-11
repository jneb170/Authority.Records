using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.DTOs;

/// <summary>A row in a case queue.</summary>
/// <param name="NextTaskDueOn">Earliest due date among the open tasks (agency date).</param>
/// <param name="HasOverdueTask">An open task is past its due date.</param>
/// <param name="SupplementDueOn">When the next progress supplement is due; null unless the case is active and the agency requires them.</param>
/// <param name="AwaitingScreening">New and not yet screened: in the "To screen" queue.</param>
/// <param name="SolvabilityFactors">Codes of the factors present in the latest assessment; null when never recorded.</param>
/// <param name="SolvabilityScore">The factors' score under the agency's weights (a count when unweighted); null when never recorded.</param>
/// <param name="BelowScreeningThreshold">Recorded, and under the agency's threshold. Advice only.</param>
/// <param name="TopOffense">The most serious charge on the incident, when it has any.</param>
/// <param name="TopOffenseLevel">Its level label, e.g. "Felony, 2nd degree".</param>
/// <param name="IsFelony">Any charge on the incident is a felony.</param>
/// <param name="PendingRequestKind">"Suspend" or "Close" while a request waits for a supervisor.</param>
/// <param name="PendingRequestDisposition">The suspension reason or disposition asked for.</param>
/// <param name="RequestReturnedAtUtc">The latest request was returned to the investigator (and the case is still open).</param>
/// <param name="UnfiledArrestAtUtc">The earliest arrest on the incident that no filing covers.</param>
/// <param name="FilingInCustodySinceUtc">The arrest of a draft filing whose defendant is in custody.</param>
/// <param name="DaysInCustodyUnfiled">Whole days since that arrest.</param>
/// <param name="IsInCustodyFilingOverdue">Past the agency's in-custody filing deadline; null for a reader who cannot read arrests.</param>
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
    bool IsSupplementOverdue,
    bool AwaitingScreening = false,
    string? ScreeningDecision = null,
    IReadOnlyList<string>? SolvabilityFactors = null,
    int? SolvabilityScore = null,
    bool BelowScreeningThreshold = false,
    string? TopOffense = null,
    string? TopOffenseLevel = null,
    bool IsFelony = false,
    string? PendingRequestKind = null,
    string? PendingRequestDisposition = null,
    DateTime? PendingRequestedAtUtc = null,
    Guid? PendingRequestedByUserId = null,
    string? PendingRequestedByName = null,
    DateTime? RequestReturnedAtUtc = null,
    int FilingDraftCount = 0,
    int FilingsAwaitingDecision = 0,
    bool FilingNeedsRefiling = false,
    DateTime? UnfiledArrestAtUtc = null,
    DateTime? FilingInCustodySinceUtc = null,
    int? DaysInCustodyUnfiled = null,
    bool? IsInCustodyFilingOverdue = false,
    string? LatestFilingStatus = null) : IAuditSubject
{
    /// <summary>A queue names the cases it returned (roadmap 1.4). A case has no record number of its own.</summary>
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.Case, Id);

    /// <summary>A draft to send, a returned filing to refile or an arrest with no filing: the case is in the "To file" queue.</summary>
    public bool ToFile => FilingDraftCount > 0 || FilingNeedsRefiling || UnfiledArrestAtUtc is not null;

    /// <summary>A suspension or closure request is waiting: the case is in the "Awaiting approval" queue.</summary>
    public bool AwaitingApproval => PendingRequestKind is not null;

    /// <summary>An overdue task or an overdue progress supplement: the case is in the "Overdue" queue.</summary>
    public bool IsOverdue => HasOverdueTask || IsSupplementOverdue;
}

/// <summary>The case page: current state, its activity log, and its full assignment and status history.</summary>
/// <param name="IncidentHasLinkedArrest">An arrest is linked to the case's incident; null for a reader who cannot read arrests.</param>
/// <param name="IncidentHidden">
/// The reader sees the case only through the unit it is assigned to and may not open its incident (roadmap 1.3, the owner's
/// ruling of 6 December 2026): the page leaves out what needs the incident (its link and report, the supplements an entry
/// links, filing packets, an exceptional clearance) rather than ask for it, since asking would be recorded as a refused
/// attempt at a restricted record.
/// </param>
public sealed record CaseDetailDto(
    CaseListItemDto Summary,
    string? DispositionReason,
    bool? IncidentHasLinkedArrest,
    IReadOnlyList<CaseHistoryEntryDto> History,
    IReadOnlyList<CaseActivityDto> Activities,
    int StalledAfterDays,
    IReadOnlyList<CaseTaskDto> Tasks,
    int SupplementIntervalDays,
    DateOnly Today,
    CaseScreeningDto? Screening = null,
    CaseSolvabilityDto? Solvability = null,
    CaseApprovalDto? Approval = null,
    CaseIncidentClearanceDto? IncidentClearance = null,
    bool IncidentHidden = false);

/// <summary>
/// The incident's exceptional clearance (NIBRS DE 4 and DE 5, roadmap 1.2), which reopening the case leaves in place:
/// the case page says so and links to the incident to remove it. Null when the incident is not cleared exceptionally,
/// or for a reader who cannot read incidents.
/// </summary>
public sealed record CaseIncidentClearanceDto(string Code, DateOnly? Date)
{
    /// <summary>"B = Prosecution Declined ...".</summary>
    public string Label => Modules.Records.Domain.Common.Nibrs.NibrsCodes.ClearedExceptionally.Describe(Code);
}

/// <summary>
/// The suspension and closure approval state of a case: the request waiting, if any, the latest
/// one returned, and what the signed-in user may do.
/// </summary>
/// <param name="Pending">The request waiting for a supervisor.</param>
/// <param name="Returned">The latest request, when it was returned and nothing newer has been asked.</param>
/// <param name="SelfApprovalAllowed">The agency lets the investigator suspend or close their own case in one step.</param>
public sealed record CaseApprovalDto(
    CaseClosureRequestDto? Pending,
    CaseClosureRequestDto? Returned,
    bool SelfApprovalAllowed);

/// <summary>One suspension or closure request.</summary>
/// <param name="Kind">"Suspend" or "Close".</param>
/// <param name="Outcome">Pending, Approved, Returned or Withdrawn.</param>
public sealed record CaseClosureRequestDto(
    Guid Id,
    string Kind,
    string Disposition,
    string DispositionLabel,
    string Reason,
    Guid RequestedByUserId,
    string? RequestedByName,
    DateTime RequestedAtUtc,
    string Outcome,
    Guid? DecidedByUserId,
    string? DecidedByName,
    DateTime? DecidedAtUtc,
    string? DecisionNote,
    string? ExceptionalClearanceCode = null,
    DateOnly? ExceptionalClearanceDate = null)
{
    /// <summary>The NIBRS DE 4 reason asked for with "Cleared by exceptional means", as "B = Prosecution Declined ...".</summary>
    public string? ExceptionalClearanceLabel => ExceptionalClearanceCode is null
        ? null
        : Modules.Records.Domain.Common.Nibrs.NibrsCodes.ClearedExceptionally.Describe(ExceptionalClearanceCode);
}

/// <summary>The screening decision recorded on a case.</summary>
/// <param name="Decision">Accepted or Declined.</param>
public sealed record CaseScreeningDto(
    string Decision,
    string? DeclineReason,
    string? DeclineReasonLabel,
    DateTime ScreenedAtUtc,
    string? ScreenedByName);

/// <summary>
/// The solvability checklist on a case: the current answer, the earlier ones, what the report
/// suggests, and how the agency scores it.
/// </summary>
/// <param name="Current">Latest assessment; null when the factors were never recorded.</param>
/// <param name="Suggested">Factors the report itself shows (a linked arrest or citation names the suspect), to pre-fill the checklist; null when the reader cannot read arrests or citations and nothing else suggests one, rather than "the report shows none".</param>
/// <param name="SuggestionReasons">Why each suggested factor was suggested, for the form; null with <paramref name="Suggested"/>.</param>
/// <param name="Weights">Weight of each factor, by code; every factor 1 when the agency sets none.</param>
/// <param name="Threshold">The agency's threshold; 0 when not used.</param>
/// <param name="ReportedByUserId">The officer who wrote the report, who may record the factors.</param>
public sealed record CaseSolvabilityDto(
    CaseSolvabilityAssessmentDto? Current,
    IReadOnlyList<CaseSolvabilityAssessmentDto> Earlier,
    IReadOnlyList<string>? Suggested,
    IReadOnlyList<string>? SuggestionReasons,
    IReadOnlyDictionary<string, int> Weights,
    bool IsWeighted,
    int MaxScore,
    int Threshold,
    Guid? ReportedByUserId);

/// <summary>One answer to the solvability checklist.</summary>
public sealed record CaseSolvabilityAssessmentDto(
    Guid Id,
    IReadOnlyList<string> Factors,
    int Score,
    DateTime AssessedOnUtc,
    Guid AssessedByUserId,
    string? AssessedByName);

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
    string? PrimaryInvestigatorName) : IAuditSubject
{
    /// <summary>A task list names the cases its tasks are on (roadmap 1.4).</summary>
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.Case, Task.CaseId);
}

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

/// <summary>One entry in the case timeline, newest first. Kind is "Status", "Assignment", "Screening", "Solvability" or "Approval".</summary>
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
    int Overdue) : IAuditSubject
{
    /// <summary>A caseload row is about the investigator whose cases it counts.</summary>
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.User, InvestigatorUserId);
}

/// <summary>Case counts for queue tabs and the home page's work waiting.</summary>
/// <param name="Stalled">Assigned, open cases with no activity or supplement in <paramref name="StalledAfterDays"/> days.</param>
/// <param name="Overdue">Open cases with an overdue task or an overdue progress supplement.</param>
/// <param name="MyTasks">Open tasks assigned to the signed-in user, on any case.</param>
/// <param name="MyOverdueTasks">Of those, the ones past their due date.</param>
/// <param name="SupplementIntervalDays">The agency's progress-supplement interval; 0 when not required.</param>
/// <param name="ToScreen">New cases waiting for the screening decision.</param>
/// <param name="SolvabilityWeighted">The agency weights solvability factors, so scores are points rather than a count.</param>
/// <param name="AwaitingApproval">Suspension and closure requests waiting for a supervisor.</param>
/// <param name="MyReturnedRequests">The signed-in user's open cases whose latest request was returned.</param>
/// <param name="ToFileInCustodyOverdue">Cases to file whose defendant has been in custody past the agency's deadline; null for a reader who cannot read arrests.</param>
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
    int SupplementIntervalDays = 0,
    int ToScreen = 0,
    bool SolvabilityWeighted = false,
    int AwaitingApproval = 0,
    int MyReturnedRequests = 0,
    int ToFile = 0,
    int? ToFileInCustodyOverdue = 0,
    int InCustodyFilingDays = 0);
