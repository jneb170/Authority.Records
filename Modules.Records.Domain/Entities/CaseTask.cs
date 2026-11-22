using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

public enum CaseTaskStatus
{
    Open = 0,
    Done = 1,
    Cancelled = 2,
}

/// <summary>
/// A piece of work on a case that has not been done yet: what to do, who is to do it and by
/// when. Completing it records the activity-log entry (<see cref="Case.CompleteTask"/>), so the
/// log stays the single record of what was done.
/// <para>
/// Created through <see cref="Case.AssignTask"/>, which checks the case's state, and stored as
/// its own row with its own concurrency token, like <see cref="CaseActivity"/>: assigning or
/// completing a task never touches the case row. Tasks are never removed; one that is no longer
/// needed is cancelled with a reason. The primary investigator can hand a task to someone else
/// (a patrol officer, another investigator) without giving up the case.
/// </para>
/// </summary>
public sealed class CaseTask : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int MaxInstructionsLength = 500;
    public const int MaxCancelReasonLength = Case.MaxReasonLength;

    /// <summary>How far ahead a due date may be set. A task due in two years is a reminder, not a task.</summary>
    public const int MaxDaysAhead = 366;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid CaseId { get; private set; }
    public Guid IncidentId { get; private set; }

    /// <summary>Value of a <c>CaseActivityType</c> picklist item; the type of the entry completion logs.</summary>
    public string TypeCode { get; private set; } = string.Empty;

    /// <summary>What to do, e.g. "Call the lab for the DNA result". Short; not case notes.</summary>
    public string Instructions { get; private set; } = string.Empty;

    public Guid AssigneeUserId { get; private set; }

    /// <summary>The last day to do it, in the agency's calendar. Overdue from the day after.</summary>
    public DateOnly DueOn { get; private set; }

    public CaseTaskStatus Status { get; private set; }

    public DateTime AssignedOnUtc { get; private set; }
    public Guid AssignedByUserId { get; private set; }

    public DateTime? CompletedOnUtc { get; private set; }
    public Guid? CompletedByUserId { get; private set; }

    /// <summary>The activity-log entry that completing the task recorded.</summary>
    public Guid? CompletedActivityId { get; private set; }

    public DateTime? CancelledOnUtc { get; private set; }
    public Guid? CancelledByUserId { get; private set; }
    public string? CancelReason { get; private set; }

    public bool IsOpen => Status == CaseTaskStatus.Open;

    /// <summary>Open and past its due date on <paramref name="agencyToday"/>.</summary>
    public bool IsOverdueOn(DateOnly agencyToday) => IsOpen && DueOn < agencyToday;

    private CaseTask() { } // EF Core materialization: must not raise events.

    internal CaseTask(
        Case caseRecord,
        string typeCode,
        string instructions,
        Guid assigneeUserId,
        DateOnly dueOn,
        Guid byUserId,
        DateTime nowUtc)
    {
        Id               = Guid.NewGuid();
        JurisdictionId   = caseRecord.JurisdictionId;
        AgencyId         = caseRecord.AgencyId;
        CaseId           = caseRecord.Id;
        IncidentId       = caseRecord.IncidentId;
        TypeCode         = typeCode;
        Instructions     = instructions;
        AssigneeUserId   = assigneeUserId;
        DueOn            = dueOn;
        Status           = CaseTaskStatus.Open;
        AssignedOnUtc    = nowUtc;
        AssignedByUserId = byUserId;

        AddDomainEvent(new CaseTaskAssignedDomainEvent(CaseId, IncidentId, Id, TypeCode, AssigneeUserId, DueOn, byUserId));
    }

    /// <summary>
    /// Hands the task to someone else, moves its due date, or both. A new due date can't be in the
    /// past; an unchanged one can (moving an overdue task to another person keeps it overdue).
    /// Nothing happens when neither changes.
    /// </summary>
    public void Change(Guid assigneeUserId, DateOnly dueOn, Guid byUserId, DateTime nowUtc, DateOnly agencyToday)
    {
        EnsureOpen("changed");

        if (assigneeUserId == Guid.Empty)
            throw new DomainException("case.task.assignee", "Choose who is to do the task.");

        if (dueOn != DueOn)
            EnsureDueOn(dueOn, agencyToday);

        if (assigneeUserId == AssigneeUserId && dueOn == DueOn)
            return;

        var previousAssignee = AssigneeUserId;
        var previousDueOn    = DueOn;
        AssigneeUserId = assigneeUserId;
        DueOn          = dueOn;

        AddDomainEvent(new CaseTaskChangedDomainEvent(
            CaseId, IncidentId, Id, previousAssignee, AssigneeUserId, previousDueOn, DueOn, byUserId));
    }

    /// <summary>Withdraws a task that is no longer needed. It stays on the case, shown with who cancelled it and why.</summary>
    public void Cancel(string reason, Guid byUserId, DateTime nowUtc)
    {
        EnsureOpen("cancelled");

        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("case.task.cancel-reason", "Say why the task is no longer needed.");

        var text = reason.Trim();
        if (text.Length > MaxCancelReasonLength)
            throw new DomainException(
                "case.task.cancel-reason-length",
                $"The reason must not exceed {MaxCancelReasonLength} characters.");

        Status            = CaseTaskStatus.Cancelled;
        CancelledOnUtc    = nowUtc;
        CancelledByUserId = byUserId;
        CancelReason      = text;

        AddDomainEvent(new CaseTaskCancelledDomainEvent(CaseId, IncidentId, Id, byUserId));
    }

    internal void MarkDone(CaseActivity activity, Guid byUserId, DateTime nowUtc)
    {
        EnsureOpen("completed");

        Status              = CaseTaskStatus.Done;
        CompletedOnUtc      = nowUtc;
        CompletedByUserId   = byUserId;
        CompletedActivityId = activity.Id;

        AddDomainEvent(new CaseTaskCompletedDomainEvent(CaseId, IncidentId, Id, activity.Id, byUserId));
    }

    internal static void EnsureDueOn(DateOnly dueOn, DateOnly agencyToday)
    {
        if (dueOn < agencyToday)
            throw new DomainException("case.task.due-past", "The due date can't be in the past.");
        if (dueOn > agencyToday.AddDays(MaxDaysAhead))
            throw new DomainException("case.task.due-far", "Set a due date within the next year.");
    }

    private void EnsureOpen(string action)
    {
        if (!IsOpen)
            throw new DomainException(
                "case.task.not-open",
                Status == CaseTaskStatus.Done
                    ? $"This task is already done and can't be {action}."
                    : $"This task was cancelled and can't be {action}.");
    }
}
