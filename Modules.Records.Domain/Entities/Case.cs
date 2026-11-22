using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// The investigative file opened on an incident: who is accountable for follow-up, where the
/// work stands, and how it ended. Separate from the incident report, which stays the approved
/// account of the event and is not changed by assigning or working the case.
/// <para>
/// One case per incident. It has its own lifecycle (<see cref="CaseStatus"/>) rather than the
/// report's <see cref="RecordStatus"/>, and it is not pessimistically locked: assignment and
/// status changes are small, single-step commands guarded by optimistic concurrency, so a
/// supervisor reassigning a case never has to wait for an investigator's edit lock.
/// </para>
/// <para>
/// Invariants enforced here, not in handlers: a working status (Active, Pending) always has a
/// primary investigator; Unassigned never does; suspension and closure record a coded reason and
/// a written explanation; every assignment and status change appends a history row that is never
/// changed or removed.
/// </para>
/// </summary>
public sealed class Case : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int MaxReasonLength = 1000;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The incident this case investigates. Unique: one case per incident.</summary>
    public Guid IncidentId { get; private set; }

    public CaseStatus Status { get; private set; }

    /// <summary>The one person accountable for the case now. Null only while <see cref="CaseStatus.Unassigned"/>.</summary>
    public Guid? PrimaryInvestigatorUserId { get; private set; }

    /// <summary>The investigative unit (picklist item) the case is routed to. Optional; kept when the case is unassigned.</summary>
    public Guid? AssignedUnitId { get; private set; }

    public DateTime OpenedAtUtc { get; private set; }
    public DateTime? AssignedAtUtc { get; private set; }
    public DateTime StatusChangedAtUtc { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }

    /// <summary>Suspension reason or closing disposition code (<see cref="CaseDispositions"/>). Null while open.</summary>
    public string? Disposition { get; private set; }

    /// <summary>The written explanation recorded with the suspension or closure.</summary>
    public string? DispositionReason { get; private set; }

    private readonly List<CaseAssignment> _assignments = [];
    public IReadOnlyList<CaseAssignment> Assignments => _assignments.AsReadOnly();

    private readonly List<CaseStatusChange> _statusChanges = [];
    public IReadOnlyList<CaseStatusChange> StatusChanges => _statusChanges.AsReadOnly();

    private Case() { } // EF Core materialization: must not raise events.

    internal Case(Guid jurisdictionId, Guid agencyId, Guid incidentId, Guid openedByUserId, DateTime nowUtc)
    {
        Id                 = Guid.NewGuid();
        JurisdictionId     = jurisdictionId;
        AgencyId           = agencyId;
        IncidentId         = incidentId;
        Status             = CaseStatus.Unassigned;
        OpenedAtUtc        = nowUtc;
        StatusChangedAtUtc = nowUtc;

        _statusChanges.Add(new CaseStatusChange(Id, null, CaseStatus.Unassigned, null, null, openedByUserId, nowUtc));
        AddDomainEvent(new CaseOpenedDomainEvent(Id, IncidentId, openedByUserId));
    }

    // -------------------------------------------------------
    // Assignment
    // -------------------------------------------------------

    /// <summary>
    /// Makes <paramref name="investigatorUserId"/> the primary investigator (assignment, or
    /// reassignment when someone already holds the case). An unassigned case becomes Active.
    /// Whether the user may hold cases is checked by the caller against the user directory.
    /// </summary>
    public void Assign(Guid investigatorUserId, Guid? unitId, string? reason, Guid byUserId, DateTime nowUtc)
    {
        if (investigatorUserId == Guid.Empty)
            throw new DomainException("case.assign.no-user", "Choose the investigator to assign.");

        if (!CaseStatuses.IsOpen(Status))
            throw new DomainException(
                "case.assign.not-open",
                "A suspended or closed case can't be assigned. Reopen it first.");

        if (PrimaryInvestigatorUserId == investigatorUserId && AssignedUnitId == unitId)
            throw new DomainException(
                "case.assign.unchanged",
                "The case is already assigned to this investigator and unit.");

        var previous = PrimaryInvestigatorUserId;
        _assignments.Add(new CaseAssignment(Id, previous, investigatorUserId, unitId, NormalizeOptional(reason), byUserId, nowUtc));

        PrimaryInvestigatorUserId = investigatorUserId;
        AssignedUnitId            = unitId;
        AssignedAtUtc             = nowUtc;

        AddDomainEvent(new CaseAssignedDomainEvent(Id, IncidentId, previous, investigatorUserId, unitId, byUserId));

        if (Status == CaseStatus.Unassigned)
            TransitionTo(CaseStatus.Active, disposition: null, reason: null, byUserId, nowUtc);
    }

    /// <summary>
    /// Removes the primary investigator and returns the case to the unassigned queue (and its
    /// unit, which is kept). For a transfer, leave or a mistaken assignment; a reason is required
    /// so the case is never silently dropped.
    /// </summary>
    public void Unassign(string reason, Guid byUserId, DateTime nowUtc)
    {
        if (!CaseStatuses.IsWorking(Status) || PrimaryInvestigatorUserId is null)
            throw new DomainException(
                "case.unassign.not-assigned",
                "Only an assigned, open case can be returned to the unassigned queue.");

        var text = RequireReason(reason, "Say why the case is being returned to the queue.");
        var previous = PrimaryInvestigatorUserId.Value;

        _assignments.Add(new CaseAssignment(Id, previous, null, AssignedUnitId, text, byUserId, nowUtc));
        PrimaryInvestigatorUserId = null;
        AssignedAtUtc             = null;

        AddDomainEvent(new CaseUnassignedDomainEvent(Id, IncidentId, previous, byUserId));
        TransitionTo(CaseStatus.Unassigned, disposition: null, reason: text, byUserId, nowUtc);
    }

    // -------------------------------------------------------
    // Status
    // -------------------------------------------------------

    /// <summary>
    /// Moves an assigned case between Active and the Pending statuses. Not for suspending,
    /// closing or reopening, which carry their own rules.
    /// </summary>
    public void ChangeStatus(CaseStatus newStatus, string? reason, Guid byUserId, DateTime nowUtc)
    {
        if (!CaseStatuses.IsWorking(newStatus))
            throw new DomainException(
                "case.status.invalid-target",
                $"Use the suspend, close or reopen actions to move a case to {CaseStatuses.Label(newStatus)}.");

        if (!CaseStatuses.IsWorking(Status))
            throw new DomainException(
                "case.status.not-working",
                Status == CaseStatus.Unassigned
                    ? "Assign an investigator before changing the case status."
                    : "Reopen the case before changing its status.");

        if (newStatus == Status)
            return;

        TransitionTo(newStatus, disposition: null, NormalizeOptional(reason), byUserId, nowUtc);
    }

    /// <summary>
    /// Stops work on a case with no workable leads. The investigator stays recorded, so a reopen
    /// returns the case to them.
    /// </summary>
    /// <param name="openTaskCount">Tasks on the case still open. A suspended case is not being worked, so it has none.</param>
    public void Suspend(string suspensionReason, string reason, Guid byUserId, DateTime nowUtc, int openTaskCount)
    {
        if (!CaseStatuses.IsWorking(Status))
            throw new DomainException(
                "case.suspend.not-working",
                "Only an assigned, open case can be suspended.");

        EnsureNoOpenTasks(openTaskCount, "suspending");

        if (!CaseDispositions.IsSuspensionReason(suspensionReason))
            throw new DomainException("case.suspend.reason-code", "Choose a suspension reason.");

        var text = RequireReason(reason, "Describe what was done before suspending the case.");

        Disposition       = suspensionReason;
        DispositionReason = text;
        TransitionTo(CaseStatus.Suspended, suspensionReason, text, byUserId, nowUtc);
    }

    /// <summary>
    /// Ends the case with a disposition. "Closed at intake" is only for a case that was never
    /// assigned; "Cleared by arrest" needs an arrest linked to the incident.
    /// </summary>
    /// <param name="openTaskCount">Tasks on the case still open. Each must be done or cancelled first.</param>
    public void Close(string disposition, string reason, bool incidentHasLinkedArrest, Guid byUserId, DateTime nowUtc, int openTaskCount)
    {
        if (Status == CaseStatus.Closed)
            throw new DomainException("case.close.already-closed", "The case is already closed.");

        EnsureNoOpenTasks(openTaskCount, "closing");

        if (!CaseDispositions.IsClosingDisposition(disposition))
            throw new DomainException("case.close.disposition", "Choose a closing disposition.");

        if (disposition == CaseDispositions.ClosedAtIntake && Status != CaseStatus.Unassigned)
            throw new DomainException(
                "case.close.intake-assigned",
                "\"Closed at intake\" is only for a case that was never assigned.");

        if (disposition == CaseDispositions.ClearedByArrest && !incidentHasLinkedArrest)
            throw new DomainException(
                "case.close.no-arrest",
                "\"Cleared by arrest\" needs an arrest linked to the incident.");

        var text = RequireReason(reason, "Describe the outcome before closing the case.");

        Disposition       = disposition;
        DispositionReason = text;
        ClosedAtUtc       = nowUtc;
        TransitionTo(CaseStatus.Closed, disposition, text, byUserId, nowUtc);
    }

    /// <summary>
    /// Reopens a suspended or closed case. It goes back to its last primary investigator when
    /// that person can still hold cases, otherwise to the unassigned queue.
    /// </summary>
    public void Reopen(string reason, bool previousInvestigatorCanHoldCases, Guid byUserId, DateTime nowUtc)
    {
        if (CaseStatuses.IsOpen(Status))
            throw new DomainException("case.reopen.open", "Only a suspended or closed case can be reopened.");

        var text = RequireReason(reason, "Say why the case is being reopened.");

        Disposition       = null;
        DispositionReason = null;
        ClosedAtUtc       = null;

        if (PrimaryInvestigatorUserId is not null && previousInvestigatorCanHoldCases)
        {
            TransitionTo(CaseStatus.Active, disposition: null, text, byUserId, nowUtc);
            return;
        }

        if (PrimaryInvestigatorUserId is { } departed)
        {
            _assignments.Add(new CaseAssignment(
                Id, departed, null, AssignedUnitId,
                "Previous investigator can no longer hold cases; returned to the queue on reopen.",
                byUserId, nowUtc));
            PrimaryInvestigatorUserId = null;
            AssignedAtUtc             = null;
            AddDomainEvent(new CaseUnassignedDomainEvent(Id, IncidentId, departed, byUserId));
        }

        TransitionTo(CaseStatus.Unassigned, disposition: null, text, byUserId, nowUtc);
    }

    // -------------------------------------------------------
    // Activity log
    // -------------------------------------------------------

    /// <summary>
    /// Creates an activity-log entry for this case. The case itself is not changed: the entry is
    /// its own row (see <see cref="CaseActivity"/>), which the caller adds to the context. A closed
    /// case takes no new entries; reopen it first. Whether the type code is one of the agency's
    /// activity types, and whether the narrative belongs to this case's incident, are checked by
    /// the caller.
    /// </summary>
    public CaseActivity LogActivity(
        string typeCode,
        DateTime performedOnUtc,
        string summary,
        Guid? narrativeId,
        Guid byUserId,
        DateTime nowUtc)
    {
        if (Status == CaseStatus.Closed)
            throw new DomainException(
                "case.activity.closed",
                "A closed case takes no new activity. Reopen it first.");

        if (string.IsNullOrWhiteSpace(typeCode))
            throw new DomainException("case.activity.type", "Choose the type of activity.");

        var code = typeCode.Trim();
        if (code.Length > CaseActivity.MaxTypeCodeLength)
            throw new DomainException("case.activity.type", "Choose the type of activity.");

        if (string.IsNullOrWhiteSpace(summary))
            throw new DomainException("case.activity.summary", "Describe what was done.");

        var text = summary.Trim();
        if (text.Length > CaseActivity.MaxSummaryLength)
            throw new DomainException(
                "case.activity.summary-length",
                $"Keep the summary under {CaseActivity.MaxSummaryLength} characters. Put a longer account in a supplement and link it.");

        if (performedOnUtc.Kind == DateTimeKind.Local)
            performedOnUtc = performedOnUtc.ToUniversalTime();
        if (performedOnUtc > nowUtc + CaseActivity.AllowedClockSkew)
            throw new DomainException("case.activity.future", "The activity can't be in the future.");

        if (narrativeId == Guid.Empty)
            narrativeId = null;

        return new CaseActivity(this, code, performedOnUtc, text, narrativeId, byUserId, nowUtc);
    }

    // -------------------------------------------------------
    // Tasks
    // -------------------------------------------------------

    /// <summary>
    /// Creates a task on this case for <paramref name="assigneeUserId"/>, due by the end of
    /// <paramref name="dueOn"/> in the agency's calendar. The case itself is not changed: the task
    /// is its own row (see <see cref="CaseTask"/>), which the caller adds to the context. A
    /// suspended or closed case is not being worked and takes no tasks. Whether the type code is
    /// one of the agency's activity types and whether the assignee can work cases are checked by
    /// the caller.
    /// </summary>
    public CaseTask AssignTask(
        string typeCode,
        string instructions,
        Guid assigneeUserId,
        DateOnly dueOn,
        Guid byUserId,
        DateTime nowUtc,
        DateOnly agencyToday)
    {
        if (!CaseStatuses.IsOpen(Status))
            throw new DomainException(
                "case.task.not-open",
                Status == CaseStatus.Closed
                    ? "A closed case takes no new tasks. Reopen it first."
                    : "A suspended case takes no new tasks. Reopen it first.");

        if (string.IsNullOrWhiteSpace(typeCode) || typeCode.Trim().Length > CaseActivity.MaxTypeCodeLength)
            throw new DomainException("case.task.type", "Choose the type of task.");

        if (string.IsNullOrWhiteSpace(instructions))
            throw new DomainException("case.task.instructions", "Say what is to be done.");

        var text = instructions.Trim();
        if (text.Length > CaseTask.MaxInstructionsLength)
            throw new DomainException(
                "case.task.instructions-length",
                $"Keep the instructions under {CaseTask.MaxInstructionsLength} characters.");

        if (assigneeUserId == Guid.Empty)
            throw new DomainException("case.task.assignee", "Choose who is to do the task.");

        CaseTask.EnsureDueOn(dueOn, agencyToday);

        return new CaseTask(this, typeCode.Trim(), text, assigneeUserId, dueOn, byUserId, nowUtc);
    }

    /// <summary>
    /// Completes an open task on this case by logging what was done. The entry takes the task's
    /// type and is recorded as performed by <paramref name="byUserId"/>; the task points to it.
    /// Returns the new entry, which the caller adds to the context.
    /// </summary>
    public CaseActivity CompleteTask(
        CaseTask task,
        DateTime performedOnUtc,
        string summary,
        Guid? narrativeId,
        Guid byUserId,
        DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (task.CaseId != Id)
            throw new DomainException("case.task.other-case", "That task belongs to another case.");
        if (!task.IsOpen)
            throw new DomainException(
                "case.task.not-open",
                task.Status == CaseTaskStatus.Done
                    ? "This task is already done and can't be completed."
                    : "This task was cancelled and can't be completed.");

        var entry = LogActivity(task.TypeCode, performedOnUtc, summary, narrativeId, byUserId, nowUtc);
        task.MarkDone(entry, byUserId, nowUtc);
        return entry;
    }

    // -------------------------------------------------------
    // Helpers
    // -------------------------------------------------------

    private static void EnsureNoOpenTasks(int openTaskCount, string action)
    {
        if (openTaskCount > 0)
            throw new DomainException(
                "case.open-tasks",
                openTaskCount == 1
                    ? $"Complete or cancel the open task before {action} the case."
                    : $"Complete or cancel the {openTaskCount} open tasks before {action} the case.");
    }

    private void TransitionTo(CaseStatus newStatus, string? disposition, string? reason, Guid byUserId, DateTime nowUtc)
    {
        var previous = Status;
        _statusChanges.Add(new CaseStatusChange(Id, previous, newStatus, disposition, reason, byUserId, nowUtc));
        Status             = newStatus;
        StatusChangedAtUtc = nowUtc;

        AddDomainEvent(new CaseStatusChangedDomainEvent(Id, IncidentId, previous, newStatus, disposition, byUserId));
    }

    private static string RequireReason(string? reason, string message)
    {
        var text = NormalizeOptional(reason);
        if (text is null)
            throw new DomainException("case.reason.required", message);
        return text;
    }

    private static string? NormalizeOptional(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return null;

        var text = reason.Trim();
        if (text.Length > MaxReasonLength)
            throw new DomainException(
                "case.reason.length",
                $"The reason must not exceed {MaxReasonLength} characters.");
        return text;
    }
}

/// <summary>One row of a case's assignment history: from whom, to whom, by whom, when and why. Never changed.</summary>
public sealed class CaseAssignment
{
    public Guid Id { get; private set; }
    public Guid CaseId { get; private set; }

    /// <summary>Previous primary investigator; null for a first assignment.</summary>
    public Guid? FromUserId { get; private set; }

    /// <summary>New primary investigator; null when the case was returned to the queue.</summary>
    public Guid? ToUserId { get; private set; }

    public Guid? UnitId { get; private set; }
    public string? Reason { get; private set; }
    public Guid ByUserId { get; private set; }
    public DateTime OnUtc { get; private set; }

    private CaseAssignment() { } // EF

    internal CaseAssignment(Guid caseId, Guid? fromUserId, Guid? toUserId, Guid? unitId, string? reason, Guid byUserId, DateTime onUtc)
    {
        Id         = Guid.NewGuid();
        CaseId     = caseId;
        FromUserId = fromUserId;
        ToUserId   = toUserId;
        UnitId     = unitId;
        Reason     = reason;
        ByUserId   = byUserId;
        OnUtc      = onUtc;
    }
}

/// <summary>One row of a case's status history. The first row (no <see cref="FromStatus"/>) records the opening. Never changed.</summary>
public sealed class CaseStatusChange
{
    public Guid Id { get; private set; }
    public Guid CaseId { get; private set; }
    public CaseStatus? FromStatus { get; private set; }
    public CaseStatus ToStatus { get; private set; }
    public string? Disposition { get; private set; }
    public string? Reason { get; private set; }
    public Guid ByUserId { get; private set; }
    public DateTime OnUtc { get; private set; }

    private CaseStatusChange() { } // EF

    internal CaseStatusChange(Guid caseId, CaseStatus? fromStatus, CaseStatus toStatus, string? disposition, string? reason, Guid byUserId, DateTime onUtc)
    {
        Id          = Guid.NewGuid();
        CaseId      = caseId;
        FromStatus  = fromStatus;
        ToStatus    = toStatus;
        Disposition = disposition;
        Reason      = reason;
        ByUserId    = byUserId;
        OnUtc       = onUtc;
    }
}
