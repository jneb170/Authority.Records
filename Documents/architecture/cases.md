# Cases

Detail moved from `ARCHITECTURE.md` on 12 December 2026, its text unchanged except that a "see … above/below" now names the file it points to: the `Case` aggregate, its activity log, tasks, screening and suspension and closure approval. `ARCHITECTURE.md` is the map; it keeps every heading below with a pointer to it here. A feature's own detail goes in its specification's "As built" section and the area map (`Documents/area-maps/`); this file records the parts below as they stand.

## `Case`

- The investigative file opened on one incident (unique `IncidentId`): primary investigator, unit, status, disposition, and append-only assignment and status history (owned tables `CaseAssignments`, `CaseStatusChanges`).
- Own lifecycle `CaseStatus` (`Unassigned → Active ⇄ Pending lab/warrant/prosecution → Suspended / Closed`, reopen back to Active or Unassigned), deliberately not the report's `RecordStatus`.
- Inherits `AggregateRoot` (not `LockableAggregateRoot`): assignment and status changes are single-step commands guarded by `RowVersion`, so a supervisor never waits on an edit lock.
- Agency-owned (`IAgencyOwned`), so the Agency query filter applies. Created by `CaseFactory.Open`; `OpenIncidentHandler` opens it in the same save as the incident, according to the agency's `CaseIntakeMode` setting (`Queue`, `ReportingOfficer`, `Manual`); `ReportingOfficer` assigns the incident's named reporting officer (post-MVP item 1, `Documents/specs/officers-of-record.md`; its creator on a report from before officers were named) when they can hold cases.
- Disposition is the agency's record, not a NIBRS clearance, except "Cleared by exceptional means": closing with it (directly or by approving the request, which carries the DE 4 reason and DE 5 date) clears the incident exceptionally in the same save, and needs `incident.clear`. See `.claude/skills/investigations-case-management`.

## `CaseActivity`

- One activity-log entry on a case (type from the `CaseActivityType` picklist, when it was done, who did it, a short summary, an optional link to a supplement narrative on the incident). Created by `Case.LogActivity`, which checks the case's state without changing the case.
- Its own table (`CaseActivities`) and `RowVersion`, not an owned collection: logging never touches the `Cases` row, so two people logging on one case, or a log entry racing a reassignment, never conflict.
- Append-only: a mistaken entry is struck (who, when, why) and stays visible. Events carry ids and the type code, never the summary text.
- "Last activity" on `CaseReadModel` is the latest non-struck entry or supplement written on the incident since the case opened (`CaseActivityClock`, shared by the projection and the rebuild). Cases with nothing logged, written or assigned for the agency's `CaseStalledAfterDays` (default 30) form the "No recent activity" queue.

## `CaseTask`

- Work still to be done on a case: type (the `CaseActivityType` picklist), short instructions, an assignee (anyone who can hold cases, not only the primary investigator) and a due date (`DateOnly`, the agency's calendar; overdue from the day after). Status Open, Done or Cancelled.
- Created by `Case.AssignTask` (not on a suspended or closed case) and stored like `CaseActivity`: its own table (`CaseTasks`) and `RowVersion`, so it never touches the `Cases` row. `Case.CompleteTask` logs the activity-log entry of the task's type and points the task at it; a task that is no longer needed is cancelled with a reason and stays visible.
- `Case.Suspend` and `Case.Close` take the count of open tasks and refuse while any remain. Reassigning a case moves the previous investigator's open tasks to the new one, keeping their due dates.
- `CaseReadModel` carries `OpenTaskCount`, `NextTaskDueOn` and `LastSupplementAtUtc`. The "Overdue" queue holds open cases with a task past due, or active cases whose progress supplement is past due under the agency's `CaseSupplementIntervalDays` (default 30, 0 for off; pending statuses stop the clock). Dates are compared in the agency's time zone (`CaseClock`).
- Events carry ids, the type code and due dates, never the instructions.

## `CaseSolvabilityAssessment` and screening

- Solvability factors are a fixed list of ten codes (`SolvabilityFactors`: witness, suspect named, located, described, identifiable, suspect vehicle, traceable property, method of operation, physical evidence, limited opportunity). An assessment records which are present; the rest are "no".
- Created by `Case.AssessSolvability` (not on a closed case) and stored like `CaseActivity`: its own append-only table (`CaseSolvabilityAssessments`), so the latest row is the current answer and earlier rows show who answered what. The reporting officer (the incident's `CreatedBy`), the primary investigator or a supervisor may record it. The event carries the factor codes only.
- Screening is on the `Case` row (`ScreeningDecision`, `ScreeningDeclineReason`, `ScreenedAtUtc`, `ScreenedByUserId`). `Case.AwaitingScreening` is unassigned, never assigned and not screened. `Case.ScreenIn` accepts the case (optionally routing it to a unit; the command can assign an investigator in the same save); `Case.ScreenOut` records a coded reason (`CaseScreening.DeclineReasons`) and closes the case with the disposition "Closed at intake", which `Case.Close` no longer accepts. A screened-out case that is reopened comes back to be screened. Assigning straight from intake skips screening, so small agencies never see the step.
- The "To screen" queue (`CaseQueue.Screening`) sorts felonies first (the incident's most serious linked charge), then the solvability score, then age. The score is a count of factors present, or a weighted sum from the agency's `CaseSolvabilityWeights`; `CaseSolvabilityThreshold` marks cases under it. The score never decides a case.

## Suspension and closure approval

- `CaseClosureRequest` rows are owned by `Case` (`CaseClosureRequests` table, like assignments and status changes): kind (`Suspend` or `Close`), the disposition and explanation asked for, who asked and when, and the outcome (`Pending`, `Approved`, `Returned`, `Withdrawn`) with who decided, when and their note. At most one is pending.
- The investigator asks (`Case.RequestSuspension`, `Case.RequestClosure`, which apply the same rules as suspending and closing); a supervisor approves (`Case.ApproveClosureRequest`, which re-checks the rules and suspends or closes as the approver) or returns it with a required note (`Case.ReturnClosureRequest`); the requester or investigator can withdraw. Reassigning, returning to the queue or reopening withdraws a pending request.
- `Case.Suspend` and `Case.Close` are the one-step form: whoever runs them is the approver, and the request is recorded already approved. They refuse the case's own primary investigator (`case.approve.own-case`), and an approval refuses whoever asked, unless the agency's `CaseClosureApproval` is `SelfApproval` (small agencies). A supervisor not working the case suspends or closes in one step.
- Events `CaseClosureRequested` and `CaseClosureRequestDecided` carry ids and codes; reasons and notes stay in the table. `CaseReadModel` carries the pending request (kind, disposition, who, when) and when the latest one was returned, for the "Awaiting approval" queue (`CaseQueue.Approvals`) and the "Returned" badge.
