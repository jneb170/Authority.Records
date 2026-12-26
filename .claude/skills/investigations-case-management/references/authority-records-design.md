# Case management in Authority.Records: proposed design

This started as a proposal. **Steps 1 to 6 of the build order are now built** (see "What is
built" below), and so are the NIBRS offense, victim and offender segments that clearance (7)
waited for. Exceptional clearance (7) is built through roadmap 1.2 (`Documents/specs/1.2-nibrs-completion.md`); so is clearance by arrest, derived from the arrestee segments of linked arrests and citations. Check the repository before relying on any name in this file, and
follow `Documents/records-module-blueprint.md` and `Documents/feature-template.md` when
turning a slice of it into a feature.

## What is built

- `Case` aggregate (`Modules.Records.Domain/Entities/Case.cs`) with `CaseStatus`,
  `CaseDispositions` (fixed codes, not yet a picklist), owned `CaseAssignments` and
  `CaseStatusChanges`, events `CaseOpened`, `CaseAssigned`, `CaseUnassigned`,
  `CaseStatusChanged`. It inherits `AggregateRoot`, not `LockableAggregateRoot`.
- Intake: `OpenIncidentHandler` opens the case in the same save, per the agency setting
  `CaseIntakeMode` (`Queue` default, `ReportingOfficer` for small agencies, `Manual`).
  `OpenCaseCommand` opens one by hand (incidents opened before this existed).
- Commands in `Modules.Records.Application/Cases`: assign/reassign, return to queue,
  change status (primary investigator or supervisor), suspend, close, reopen.
  Suspend and close go through the approval workflow below; reopen is a supervisor action.
- `CaseReadModel`, projection, read-model rebuild, queues (`GetCasesQuery` with
  `CaseQueue`), counts, caseload, assignees (`ICaseAssigneeDirectory`).
- `Investigator` role; `InvestigativeUnit` picklist; the React case list (`/app/cases`, the classic `/cases`
  redirects there since classic retirement A2), the React case page (`/app/cases/by-incident/{n}`, to which the classic
  `/incidents/{n}/case` redirects since B17, the exceptional clearance on its Close step), and the React incident's case
  card (`IncidentCaseCard`; the classic incident page's case panel went in classic retirement B4).
- Activity log (step 2): `CaseActivity` (`Modules.Records.Domain/Entities/CaseActivity.cs`),
  created by `Case.LogActivity` but stored in its own `CaseActivities` table with its own
  `RowVersion` rather than as an owned collection, so logging never modifies the case row
  and never conflicts with another entry or a reassignment. Type from the
  `CaseActivityType` picklist; performed time separate from logged time; optional link to a
  narrative on the incident. Strike keeps the entry with who, when and why. Events
  `CaseActivityLogged`, `CaseActivityStruck` carry ids and the type code only.
  `LogCaseActivityCommand` (primary investigator or supervisor; not on a closed case) and
  `StrikeCaseActivityCommand` (author or supervisor).
- Supplements are the existing `Narrative` on the incident: the case page lists the report
  and supplements and lets the investigator write one without taking the incident lock
  (they may edit only their own there; deleting stays a supervisor action on the incident).
  Narratives written there are flagged as supplements (`NarrativeLink.IsSupplement`, issue #123)
  and are the only narratives a closed report still accepts; an archived or void report takes
  none. There is no review state yet. Since post-MVP item 3 the incident screen writes them too,
  and the agency's `SupplementWriting` setting says who may (`Case`: the case only, as before;
  `Involved`, the default: also those who may edit the report and the officers named on it;
  `ReportWriters`: anyone who writes reports and can see it).
- `CaseReadModel.LastActivityAtUtc`: latest non-struck entry or narrative written on the
  incident since the case opened (`CaseActivityClock`, used by the projection and the
  rebuild). The "No recent activity" queue (`CaseQueue.Stalled`) holds assigned, open cases
  with nothing logged, written or assigned in the agency's `CaseStalledAfterDays` (default
  30); a reassignment restarts the clock. Counts and the caseload carry the number too.
- Activity is always recorded as performed by the signed-in user; logging on someone
  else's behalf, persons involved and time spent are not built.
- Tasks and due dates (step 5): `CaseTask` (`Modules.Records.Domain/Entities/CaseTask.cs`),
  created by `Case.AssignTask` and stored in its own `CaseTasks` table like activities. Type
  from `CaseActivityType`, short instructions, an assignee who can hold cases (the primary
  investigator hands work to a patrol officer or colleague without giving up the case) and a
  `DateOnly` due date in the agency's calendar, overdue from the day after. `Case.CompleteTask`
  logs the activity of the task's type and links it; cancel needs a reason and keeps the task.
  Assign: primary investigator or supervisor; complete: assignee, primary investigator or
  supervisor; change (assignee, due date) and cancel: whoever assigned it, the primary
  investigator or a supervisor. Suspend and close refuse while tasks are open (`case.open-tasks`;
  the design only required it for closing, but a suspended case is not being worked either).
  Reassigning a case moves the previous investigator's open tasks to the new one.
  Events `CaseTaskAssigned`, `CaseTaskChanged`, `CaseTaskCompleted`, `CaseTaskCancelled` carry
  ids, the type code and dates, never the instructions.
- `CaseReadModel` gains `OpenTaskCount`, `NextTaskDueOn`, `LastSupplementAtUtc`. Queues:
  "Overdue" (`CaseQueue.Overdue`: an open task past due, or an active case whose progress
  supplement is past due) and "My tasks" (`GetMyCaseTasksQuery`, the signed-in user's open tasks
  on any case). The progress-supplement interval is the agency setting
  `CaseSupplementIntervalDays` (default 30, 0 for off): the clock starts at the latest of the move
  to Active, the assignment and the last supplement, so a pending status stops it and a return to
  Active starts it again. `CaseClock` holds now, the agency time zone and both intervals.
- Not built for tasks: notifications (assignees see tasks in "My tasks" and on the case only),
  recurring tasks, an automatic first-victim-contact task on assignment, supervisor review
  tasks, tasks on cases the assignee may not otherwise see (restricted cases do not exist yet).
- Screening and solvability (step 4): `SolvabilityFactors` is a fixed list of ten codes with
  labels and hints (the table in `case-lifecycle.md`), not a picklist, because agencies use the
  research list as is and the codes are stored. `CaseSolvabilityAssessment`
  (`Modules.Records.Domain/Entities/CaseSolvabilityAssessment.cs`) records which are present, in
  its own append-only table like activities: the latest row is current and earlier rows show that
  the reporting officer answered one way and the screener changed it. Created by
  `Case.AssessSolvability` (not on a closed case); the reporting officer (incident `CreatedBy`),
  the primary investigator or a supervisor may answer. The case page pre-fills the checklist
  from the report; today that is only "suspect named" and "suspect located" when an arrest or
  citation is linked, because the incident has no involved persons, vehicles or property yet.
- The screening decision lives on the `Case` row (`ScreeningDecision`, `ScreeningDeclineReason`,
  `ScreenedAtUtc`, `ScreenedByUserId`). `AwaitingScreening` = unassigned, never assigned, not
  screened, so `ReportingOfficer` intake and any direct assignment skip screening without a
  separate step (rule 4 of the working method). `ScreenInCaseCommand` (supervisor) accepts it,
  optionally routes it to a unit and assigns an investigator in the same save; without one it
  waits in "Unassigned". `ScreenOutCaseCommand` (supervisor) takes a coded reason
  (`CaseScreening.DeclineReasons`: no workable factors, victim declines, non-criminal, handled by
  patrol, referred) and an explanation, optionally logs a victim-contact activity saying how the
  victim was told, and closes the case with "Closed at intake". `Case.Close` refuses that
  disposition now, so "closed at intake" always has a screening decision behind it. Reopening a
  screened-out case clears the decision and returns it to "To screen".
- Queue "To screen" (`CaseQueue.Screening`, the supervisor's default tab when it has cases):
  felonies first (most serious linked charge, by `OffenseLevel`), then the solvability score,
  then age; cases never assessed come after scored ones. Score = number of factors present, or
  the weighted sum under the agency setting `CaseSolvabilityWeights`
  ("SuspectNamed=5; WitnessExists=3", unset by default); `CaseSolvabilityThreshold` (0, off, by
  default) marks cases under it as "Below threshold". The score sorts and advises; nothing closes
  a case automatically.
- Events `CaseSolvabilityAssessed` (factor codes and count) and `CaseScreened` (decision, reason
  code, unit) carry codes only; the explanation stays in the status history.
- Not built for screening: a per-offense "always assign" rule (felonies are only sorted first
  and flagged on the screen-out form), screening intervals and an overdue-screening queue,
  factors derived from involved persons or property (they don't exist yet), the officer
  answering the checklist inside the incident report form (they answer it on the case page,
  linked from the incident's case panel), and a victim letter template.
- Suspension and closure approval (rest of step 3): `CaseClosureRequest`
  (`Modules.Records.Domain/Entities/CaseClosureRequest.cs`), owned by `Case` like the assignment and
  status history (`CaseClosureRequests` table), because asking changes what may happen to the case
  and must conflict with a concurrent reassignment. Kind `Suspend` or `Close`, the disposition and
  explanation asked for, requester and time, outcome (`Pending`, `Approved`, `Returned`,
  `Withdrawn`) with decider, time and note. At most one pending.
- The investigator asks (`RequestCaseSuspensionCommand`, `RequestCaseClosureCommand`: primary
  investigator only; the same rules as suspending or closing, including open tasks and "cleared by
  arrest" needing an arrest). A supervisor approves (`ApproveCaseClosureCommand`, optional note; the
  rules are checked again, so a task added since stops it) or returns it (`ReturnCaseClosureCommand`,
  note required). The requester or investigator withdraws (`WithdrawCaseClosureRequestCommand`).
  Reassigning, returning to the queue or reopening a suspended case withdraws a pending request.
- Separation of duties in the aggregate: the approver is neither the case's primary investigator
  nor whoever asked (`case.approve.own-case`, `case.approve.own-request`), so a sergeant working a
  case needs another supervisor. `SuspendCaseCommand` and `CloseCaseCommand` stay as the one-step form
  for an approver (a supervisor not on the case, or an unassigned case) and record the request already
  approved by them. The agency setting `CaseClosureApproval` (`Supervisor` default, `SelfApproval`)
  lets the investigator suspend or close their own case in one step (rule 4 of the working method).
- Queue "Awaiting approval" (`CaseQueue.Approvals`, oldest request first; a supervisor's default tab
  while it has requests); "Returned" badge in the investigator's list and a banner with the note on
  the case page; asking again pre-fills the returned request. History shows "Asked to suspend",
  "Suspension approved" or "Request ... returned/withdrawn"; one-step decisions show as the status
  change only. Events `CaseClosureRequested` and `CaseClosureRequestDecided` carry codes, not text.
- Not built for approval: notifications (the queue is the notice), a victim-notification field on the
  request (the investigator logs the contact as activity), the solvability prompt beyond a note on
  the approval form listing factors still present, evidence disposition before closing (there is no
  evidence module), editable disposition labels (dispositions are fixed codes), and approval routing
  by unit or chain of command (any supervisor in the agency approves).
- Filing with the prosecutor (step 6): `CaseFiling` (`Modules.Records.Domain/Entities/CaseFiling.cs`),
  stored in its own `CaseFilings` table like tasks, one defendant per filing, numbered within the case.
  Owned rows: `CaseFilingCharges` (copied from the charge catalog when chosen, with counts; the
  charges as accepted are kept beside those filed), `CaseFilingChecklistAnswers`,
  `CaseFilingDisclosures` and `CaseFilingDisclosedItems`. Status (`CaseFilings`): Draft, Filed,
  Returned, Accepted, Declined, Discarded. Custody at filing, delivery method and decline reasons are
  fixed codes; the receiving office (`ProsecutorOffice`) and the packet checklist
  (`FilingChecklistItem`) are agency picklists.
- `Case.StartFiling` (case assigned and open), `Case.File` (certification required; moves the case to
  Pending: prosecution), `Case.DiscloseToProsecutor` (filed or accepted; certification required) and
  `Case.RecordFilingDecision` (returned needs a note, declined a reason code; either puts a case that
  was pending prosecution back to Active unless another filing is with the prosecutor). A returned
  filing is refiled as a new filing that points to it. Suspending or closing refuses while a filing is
  a draft or waiting for a decision (`case.open-filings`). Who: the primary investigator, or a
  supervisor or admin.
- Disclosure tracking: the disclosable items are every narrative on the incident, every activity
  entry, struck ones included, every file on the case and on its incident (`CaseDisclosableItems`; files
  since roadmap 1.8 PR 7b), and the narratives, files and booking photos of the report's arrests, citations and
  property (`FilingRecords`; its two follow-ups say which stay out). Each disclosed item stores a content
  fingerprint (not the aggregate version, which locks also bump), so an edit or strike after sending
  shows as "changed since disclosure N". A supplemental disclosure sends everything not yet received;
  there is no picking.
- The packet (`FilingPacket`) is built from the record (`FilingPacketBuilder`): cover sheet, defendant,
  custody, arrest, charges, offense, officers, the people on the report (victims marked protected,
  under-17s marked juvenile), the narratives (the report's, then those of its arrests and citations), the activity log,
  the files, the checklist and the disclosure
  statement citing CCP art. 2A.209 and 39.14. It is stored as JSON with each disclosure
  (`CaseFilingPackets`) and the PDF (`FilingPacketPdfDocument`, `/cases/filings/{id}/packet`) is drawn
  from the stored copy; a draft's preview is built live and stamped. Every export writes a
  `CaseFilingExports` row whose event is the audit entry.
- Queue "To file" (`CaseQueue.Filing`): open cases with a draft, a returned filing not refiled, or an
  arrest linked to the incident that no filing covers (by arrest or defendant). In-custody drafts come
  first, by time since arrest (arrest times are agency wall-clock time and are converted). The agency
  setting `CaseFilingInCustodyDays` (0 off) flags drafts past the prosecutor's intake deadline;
  `CaseFilingChecklistMode` (`Warn` default, `Block`) decides whether unanswered checklist items stop
  filing.
- The packet lists the files with their SHA-256 and says which this disclosure sent; one ZIP holds the packet and
  those files (`ExportFilingPacketBundleCommand`). What a reader may not see is withheld from their copy each time
  it is made (`FilingPacketFiles.ForReaderAsync`). The report's arrests and citations send their narratives and files too, its property
  its files and each arrest its booking photos (`FilingRecords`; a juvenile's only when they are the defendant). The cover lists whose
  each is, and the cover and the officer's statement say what the packet does not hold (`FilingLeftOut`).
  Detail: `Documents/specs/1.8-attachments.md`, "As built: PR 7b" and its two follow-ups.
- Not built for filing: a per-offense checklist, the files of the report's people, places and
  vehicles (the statement excepts them), a structured (NIEM) export, court dispositions, co-defendant cross-references,
  the statutory release-readiness clock (art. 17.151), juvenile routing, and redaction for onward release.
- Exceptional clearance is built (roadmap 1.2): closing as "Cleared by exceptional means" clears the
  incident, and a holder of `incident.clear` sets or removes it directly only while the case is
  closed (removing is also allowed on a reopened case), never as the case's own investigator unless
  the agency allows self-approval, which the audit trail then marks. Clearance by arrest follows with
  the arrestee segment. On the case page (the Blazor page from 1.2 PR 7a; the React Close step since classic
  retirement B17, which removed the Blazor page) the close and request-closure forms offer
  "Cleared by exceptional means" with the reason, the date and the four conditions (to a holder of
  `incident.clear`, and to the primary investigator, whose closure then goes to a holder for approval
  even under self-approval), the pending request shows the clearance asked for, and an open case whose
  incident is cleared exceptionally says so, pointing to the incident's NIBRS section, where a holder
  can remove it. A clearance is set or changed there directly only once the case is closed, and the
  section offers only the changes the server would allow, saying why when it offers none.
- Not built: restricted cases, assisting investigators, bulk reassignment, notifications.

### The prerequisite for clearance: NIBRS segments on the incident

Built on the incident, not the case, because they describe the event and state reporting reads
them (owned by the `nibrs-ucr-reporting` skill; see its "Applying this in Authority.Records").

- `IncidentOffense` (DE 6 to 13), `IncidentVictim` (DE 23 to 35, relationships as DE 34/35 pairs)
  and `IncidentOffender` (DE 36 to 39A, offender 00 for "nothing known") are owned by `Incident`
  (`Entities/Incident.Nibrs.cs`), so the incident's lock and lifecycle apply. Codes are the FBI's
  (`Common/Nibrs/NibrsCodes.cs`); a victim or offender can link a name, whose descriptors and
  age on the incident date fill blank fields.
- `NibrsIncidentCheck` reports findings keyed by FBI error number, DPS T- number or `RMS-` id (`NibrsRules`); it
  never blocks a save. `NibrsOffenseFields` tells the screen which fields an offense uses.
- Built for NIBRS since (roadmap 1.2): the Administrative Segment's exceptional clearance (DE 4,
  DE 5) on the incident, with errors 155, 557 and 558, and the closing disposition "Cleared by
  exceptional means" that sets it; the arrestee segment (DE 40 to 52) from linked arrests and
  citations, which clears the incident by arrest; and Group B arrest reports. Not built yet:
  property (DE 14 to 22), the export file, and running the check at approval.

## Contents

- [Starting point](#starting-point)
- [Decisions](#decisions)
- [The Case aggregate](#the-case-aggregate)
- [Domain events](#domain-events)
- [Commands and queries](#commands-and-queries)
- [Read models](#read-models)
- [Who can do what](#who-can-do-what)
- [Build order](#build-order)
- [Tests to write](#tests-to-write)

## Starting point

What the code has at the time of writing:

- `Incident` (`Modules.Records.Domain/Entities/Incident.cs`): a lockable aggregate with
  `RecordStatus` Draft, Open, Closed, Archived, with supervisor reopen from Closed and the
  agency's required fields checked on Open and Close (issue #123). No assignee, no review state, no
  disposition, no clearance fields.
- `Narrative` with `NarrativeLink` and `NarrativeOwnerTypes`: narratives attached to
  records.
- `IncidentArrestLink`, `IncidentCitationLink`, `IncidentChargeLink`.
- Roles `Admin`, `Supervisor`, `Officer`, `Dispatcher`, `Super`. No investigator role, no
  units.
- The audit trail records domain events per aggregate.

## Decisions

| Question | Recommendation | Why |
|---|---|---|
| Field on `Incident` or a new aggregate? | New `Case` aggregate, one per incident to start, referencing `IncidentId` | Different owner, lifecycle and lock holder from the report. An investigator editing case notes must not hold the pessimistic lock on the incident |
| Reuse `RecordStatus`? | No. `Case` has its own `CaseStatus`. It can still inherit `LockableAggregateRoot<Case>` for locking, soft delete and concurrency if record status is kept to Open and Closed | `RecordStatus` is the report lifecycle and has close policies tied to it |
| Where do activities live? | Child entities of `Case`, append-only, saved with small commands that do not need the case lock | Two people log activity on the same case at once; a whole-record lock would block that |
| Where does clearance live? | On the incident, where state reporting reads it: NIBRS reports clearance once per incident (DE 4 Cleared Exceptionally and DE 5 its date; clearance by arrest comes from the arrestee segments). `Case` holds the disposition and a command that sets clearance through the incident | Clearance feeds NIBRS, which counts it per incident, not per offense |
| Case number | Reuse the incident number, displayed as the case number | What agencies do; avoids a second number for one event |
| Units | Depend on the organisation structure in `agency-structure-and-permissions`. Until it exists, `AssignedUnit` is an agency picklist value | Lets case management ship first |

## The Case aggregate

```
Case : LockableAggregateRoot<Case>, IMultiTenant
  Id, JurisdictionId, AgencyId
  IncidentId                      // required
  Status            : CaseStatus  // Unassigned, Active, PendingLab, PendingWarrant,
                                  // PendingProsecution, Suspended, Closed
  PrimaryInvestigatorUserId?      // null only while Unassigned
  AssignedUnit?                   // picklist reference
  OpenedOnUtc, AssignedOnUtc?, ClosedOnUtc?
  Disposition?                    // picklist reference; required when Closed or Suspended
  DispositionReason?
  NextReviewOn?
  IsRestricted                    // see agency-structure-and-permissions
  Solvability       : owned collection of (FactorCode, Value, SetByUserId)
  Assignments       : history of (FromUserId?, ToUserId?, Unit, ByUserId, OnUtc, Reason)
  StatusHistory     : history of (From, To, ByUserId, OnUtc, Reason)
  Activities        : (Id, TypeCode, PerformedOnUtc, PerformedByUserId, Summary,
                       NarrativeId?, StruckOnUtc?, StruckByUserId?, StrikeReason?)
  Tasks             : (Id, TypeCode, AssigneeUserId, DueOn, Status, CompletedActivityId?)
  Filings           : see case-filing.md
```

Invariants for the aggregate to enforce, not the handlers:

- Status Active or any Pending requires a primary investigator.
- Suspended and Closed require a disposition and a reason, and a different user from the
  primary investigator as approver unless the agency setting allows self-approval (small
  agencies).
- Closed requires no open tasks.
- Activities and history rows are never removed; striking an activity keeps it.
- Reopen from Suspended or Closed goes to Active when the previous investigator is still
  an active user, otherwise to Unassigned.
- A case cannot be created for a Draft incident. Whether the incident must be approved
  first depends on the review workflow in `rms-data-entry`; today that means `Open`.

Create through a `CaseFactory`, as the other aggregates do.

## Domain events

`CaseOpened`, `CaseScreened`, `CaseAssigned`, `CaseStatusChanged`, `CaseActivityLogged`,
`CaseActivityStruck`, `CaseTaskAssigned`, `CaseTaskCompleted`, `CaseSuspended`,
`CaseReopened`, `CaseClosed`, `CaseFiled`, `CaseFilingDecided`.

- Follow the existing naming (`...DomainEvent`) and register each in the domain event type
  registry so the outbox can deserialise it.
- Keep victim and suspect personal details out of event payloads. Carry ids and codes.
  SSNs were scrubbed from payloads once already; do not repeat that.
- Activity summaries are free text that can contain sensitive detail. Put the activity id
  in the event and leave the text in the table, so the audit trail does not become a
  second copy of case notes.

## Commands and queries

Feature folders under `Modules.Records.Application/Cases`:

| Command | Notes |
|---|---|
| `OpenCase(IncidentId)` | Run automatically when an incident moves to Open if the agency setting says so; idempotent per incident |
| `ScreenCase(CaseId, Assign or Decline, Reason, Factors)` | |
| `AssignCase(CaseId, UserId, Unit, Reason)` and `ReassignCases(FromUserId, ToUserId, Reason)` | The bulk form is what a sergeant needs on a transfer |
| `ChangeCaseStatus(CaseId, Status, Reason)` | Not for Suspended or Closed |
| `LogCaseActivity`, `StrikeCaseActivity`, `AssignCaseTask`, `CompleteCaseTask` | No case lock needed; use optimistic concurrency on the child |
| `RequestCaseSuspension` / `RequestCaseClosure`, `ApproveCaseClosure`, `ReturnCaseClosure` | Two-step, with the single-step variant when self-approval is allowed |
| `ReopenCase(CaseId, Reason)` | |
| `CreateCaseFiling`, `MarkCaseFiled`, `RecordFilingDecision` | |

Each is a `record` implementing `IRequest<T>` with a sealed handler and a FluentValidation
validator beside it. Commands that only supervisors may run carry
`[RequiresPermission(Permissions.CaseSupervise)]`; the rest of the case work needs `case.work`.

Queries: `GetCaseByIncident`, `GetMyCases`, `GetUnassignedCases`, `GetUnitCaseload`,
`GetStalledCases(days)`, `GetOverdueTasks`, `GetPendingApprovals`,
`GetInCustodyNotFiled`.

## Read models

| Read model | Serves |
|---|---|
| `CaseListReadModel` (one row per case: incident number, offense summary, status, investigator, unit, opened, assigned, last activity, next due, age in days) | Every queue |
| `CaseloadReadModel` (investigator, counts by status) | Supervisor dashboard |
| `CaseHistoryReadModel` or direct query on history tables | Open caseload on a past date, time-in-status measures |

Projection handlers must be idempotent and included in the read-model rebuild, like the
existing ones. "Last activity" is the most recent non-struck activity or supplement.

Show the case on the incident page as a panel (status, investigator, last activity, a link
to the case), and show a person's cases on the name record only to users who may open
them.

## Who can do what

Until permissions replace roles (see `agency-structure-and-permissions`):

| Action | Officer | Investigator (new role) | Supervisor | Admin |
|---|---|---|---|---|
| See own cases | yes | yes | yes | yes |
| See all unrestricted cases | read | read | yes | yes |
| Screen, assign, reassign | no | no | yes | yes |
| Log activity, complete own tasks | own cases | own and assisting | yes | yes |
| Request suspension or closure | own cases | own cases | yes | yes |
| Approve suspension or closure | no | no | yes, not own | yes |
| Close, or approve closure, as cleared exceptionally | no | no | yes, not own (needs `incident.clear` as well) | yes |
| Set or remove the incident's exceptional clearance directly | no | no | yes once the case is closed (remove also when reopened), not own unless self-approval | yes, same rules |
| Mark unfounded | no | no | yes | yes |
| Create and mark filings | own cases | own cases | yes | yes |
| Open a restricted case | only if named on it | only if named on it | only if named or holding the restricted-case permission | no, unless granted |

The `Investigator` role exists (`RoleNames.Investigator`). What a role may do is its bundle:
the default in `RolePermissions`, which each agency can change on the Roles page (roadmap 1.3). Giving it a new
power by default means adding a permission to its default bundle, not
editing request or page attributes, which name permissions rather than roles.

## Build order

Each step is shippable and demo-able by itself.

1. **Case with assignment.** `Case` aggregate, open on incident approval, assign and
   reassign, `CaseListReadModel`, "My cases" and "Unassigned" pages, case panel on the
   incident. This alone gives the investigator persona a home.
2. **Activity log and supplements.** Log and strike activities; link an activity to a
   narrative; "no activity in N days" queue.
3. **Status, suspension, closure with approval.** Status history, disposition picklists,
   approval queue, reopen.
4. **Screening and solvability.** Factors on the incident, screening queue, optional
   weights.
5. **Tasks and due dates.** Task assignment, overdue queues, progress-supplement interval
   as an agency configuration.
6. **Filing.** Filing record, packet checklist, PDF bundle, decision tracking,
   disclosure tracking.
7. **Clearance.** Only after victim, offender and offense structures exist on the incident
   for NIBRS; until then record disposition only and do not claim to report clearance. The
   structures now exist (`IncidentOffense`, `IncidentVictim`, `IncidentOffender`); clearance
   adds DE 4 and DE 5 to the incident, with error 557 (no exceptional clearance with only the
   unknown offender), 558 (one offender with known age, sex and race) and 071 (not after an
   arrest) in `NibrsRules`. Built (roadmap 1.2): DE 4 and DE 5 on the incident, 557 and 558, and
   `CaseDispositions.ClearedExceptionally`, whose closure request carries the reason and date and
   whose close or approval clears the incident (needing `incident.clear`). 071 and the refusal
   after an arrest come with the arrestee segment.

## Tests to write

Domain (`Modules.Records.Domain.Tests`), asserting state and raised events:

- Cannot activate without an investigator; cannot close with open tasks; cannot close
  without a disposition; self-approval blocked unless allowed.
- Reassign appends history and does not lose the previous row.
- Reopen goes to Unassigned when the previous investigator is inactive.
- Strike keeps the activity and records who and why.

Application and integration:

- `OpenCase` is idempotent per incident.
- Tenant isolation: a user in agency A cannot list or open agency B's case, including
  through the caseload query.
- A restricted case is absent from `GetUnassignedCases`, counts and the name record's
  involvement list for a user without access.
- Read-model rebuild reproduces `CaseListReadModel` exactly from the aggregate tables.
- Deactivating a user with active cases surfaces them for reassignment.
