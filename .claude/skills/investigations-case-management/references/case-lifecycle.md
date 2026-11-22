# Case lifecycle

## Contents

- [How far to trust this file](#how-far-to-trust-this-file)
- [The flow](#the-flow)
- [Screening and solvability](#screening-and-solvability)
- [Assignment](#assignment)
- [Case status](#case-status)
- [Activities and tasks](#activities-and-tasks)
- [Supplements](#supplements)
- [Suspending and reopening](#suspending-and-reopening)
- [Disposition and clearance](#disposition-and-clearance)
- [Supervisor monitoring](#supervisor-monitoring)
- [Victim contact](#victim-contact)
- [Workload measures](#workload-measures)
- [Edge cases](#edge-cases)

## How far to trust this file

This describes common practice in United States municipal agencies, drawn from the LEITSC
functional standard (digest in the `rms-data-entry` skill, chapter 5) and from the
"managing criminal investigations" literature of the 1970s onward. Status names, time
limits and screening thresholds are agency policy, not law. Treat every list of values
here as a sensible default for an agency-editable picklist, and every number as an
example. Ask the agency for its investigations general order before hard-coding anything.

## The flow

```
Report approved
      │
      ▼
  Screening ──not assigned──▶ Closed at intake (reason recorded, victim told)
      │
   assigned
      ▼
   Active ◀──────────reopen───────────┐
      │                               │
      ├──no leads──▶ Suspended ───────┘
      │
      ├──waiting on someone else──▶ Pending (lab, warrant, prosecutor) ──▶ Active
      │
      ▼
   Closed (disposition recorded; clearance reported if it applies)
```

Small agencies skip screening: the reporting officer keeps the case and it starts Active.
The model must allow that without a separate step.

## Screening and solvability

After a report is approved, someone (an investigations sergeant, or the patrol sergeant at
a small agency) decides whether follow-up is worth assigning. The decision rests on:

- **Seriousness.** Most agencies assign every homicide, sexual assault, robbery, felony
  assault and missing child regardless of leads.
- **Solvability factors.** Facts in the initial report that research found to predict
  whether follow-up can identify an offender. The commonly used list:

| Factor | Captured where in the report |
|---|---|
| A witness to the offense exists | Person with role witness |
| A suspect is named | Suspect linked to a master name record |
| A suspect can be located | Suspect address or known location |
| A suspect can be described | Suspect descriptors |
| A suspect can be identified (the victim or a witness would recognise them) | Statement, a yes/no on the suspect entry |
| A suspect vehicle is identified | Vehicle with role suspect vehicle; plate is the strong form |
| Stolen property is traceable | Property with a serial number or unique marking |
| A significant method of operation is present | MO fields or narrative |
| Significant physical evidence exists | Evidence items, prints, DNA, video |
| The offense could only have been committed by a limited number of people | Narrative; a yes/no |

Design points:

- Capture the factors as yes/no answers at the end of the initial report, pre-filled from
  what was entered (a named suspect sets "suspect named"). The officer confirms; the
  screener can change them.
- Some agencies weight the factors and set a threshold. Make weights and threshold
  configuration, default them to "not used", and never let a score close a case by itself.
  The screener decides; the score sorts the queue.
- Record the screening decision as its own fact: who, when, assigned or not, reason.
  Typical "not assigned" reasons: no solvability factors, victim declines prosecution,
  civil matter, handled by patrol, referred to another agency.
- A case not assigned still gets a disposition and the victim is still told. It appears in
  "cases closed at intake" counts, not in nobody's list.

## Assignment

- **One primary investigator** at a time, plus optional assisting investigators. The
  primary is a person, not a unit.
- **The unit is recorded too** (burglary, crimes against persons, juvenile, traffic
  investigations) because workload and routing are by unit, and because a case can sit in
  a unit's unassigned queue before a sergeant gives it to a person.
- **Assignment history is kept**, never overwritten: from whom, to whom, by whom, when,
  why. Reassignment on transfer, leave, retirement or workload is routine and must be
  possible in bulk ("move all of Detective A's active cases to Detective B").
- **Assignment notifies** the investigator and starts any due-date clock.
- **Due dates.** Common policy: first victim contact within a few working days of
  assignment, a progress supplement every 30 days while active, supervisor review at
  intervals. Make the intervals agency settings.
- **Patrol follow-up.** A sergeant can assign a case back to the reporting officer. It is
  the same mechanism with a patrol officer as primary.

## Case status

Status says where the work stands now. Recommended defaults for an editable picklist:

| Status | Meaning | Who usually sets it |
|---|---|---|
| Unassigned | Report approved, awaiting screening or a person | System |
| Active | Being worked | Supervisor on assignment; investigator on reopen |
| Pending: lab | Waiting on forensic results | Investigator |
| Pending: warrant | Arrest warrant issued, suspect not in custody | Investigator |
| Pending: prosecution | Filed with the prosecutor, awaiting decision or trial | Investigator |
| Suspended | No workable leads; not being worked | Investigator with supervisor approval |
| Closed | Work finished; a disposition is required | Investigator with supervisor approval |

Rules:

- Status changes are events with who, when and (for Suspended and Closed) a required
  reason.
- "Pending" statuses stop the progress-supplement clock but keep the case in the
  investigator's list with its own aging.
- Keep the stored value a stable code and the label editable, so reports and queues do not
  break when an agency renames "Suspended" to "Inactive".

## Activities and tasks

The activity log is the investigator's running record and the supervisor's evidence that a
case is moving.

| Field | Notes |
|---|---|
| Type | Agency picklist: victim contact, witness interview, suspect interview, canvass, records or subpoena request, search warrant, arrest warrant, lab submission, lineup, surveillance, video review, pawn check, prosecutor conference |
| Date and time performed | Not the entry time; both are kept |
| Performed by | Defaults to the current user |
| Persons involved | Links to master name records where there are any |
| Summary | Short text. Long accounts belong in a supplement, linked from the activity |
| Time spent | Optional; only worth having if the agency reports on it |

A **task** is an activity that has not happened yet: it has an assignee, a due date and a
status of open, done or cancelled. Completing a task records the activity. The primary
investigator can assign tasks to others without giving up the case. Overdue tasks surface
to the assignee and to the case's supervisor.

Activities are never deleted. A mistaken entry is struck through with a reason, by its
author or a supervisor, and stays visible.

## Supplements

- Anyone with a part in the case can add a supplement to the incident. Each has an author,
  a date, a type (follow-up, arrest, property recovery, lab result, statement, correction)
  and goes through the same supervisor review as the original report.
- A supplement can change coded data (a suspect is identified, property is recovered, the
  offense is reclassified). The change is made through the supplement so the incident
  keeps both the original and the updated values with dates. These updates are what drive
  resubmission to state reporting; see `nibrs-ucr-reporting`.
- The filing packet includes every approved supplement, in date order.
- In this codebase narratives are `Narrative` records linked through `NarrativeLink`.
  Check whether a supplement type and an approval state exist before assuming.

## Suspending and reopening

Suspension is the honest outcome for most property crime. Requirements:

- A reason from a picklist (leads exhausted, victim uncooperative, victim cannot be
  reached, suspect unidentified) and a closing supplement that says what was done.
- Supervisor approval. A case with unreviewed solvability factors still marked "yes"
  should prompt the supervisor.
- A victim notification recorded (letter, call, email) with its date.
- The case leaves the investigator's active list and stops counting toward caseload.

Reopening must be one action and must happen automatically, or at least be prompted, when
something new attaches to the incident: recovered property, a lab hit, an arrest elsewhere
that names the incident, a new supplement by another officer. The reopen records why and
who, and the case returns to its last primary investigator or to the unit queue if that
person has left.

## Disposition and clearance

**Disposition** is the agency's answer to "how did our work on this end?" Defaults:

| Disposition | Clears the offense for reporting? |
|---|---|
| Cleared by arrest | Yes, when the FBI conditions are met |
| Cleared by exceptional means | Yes, with a coded reason and date |
| Unfounded | No clearance; the offense is removed from counts as false or baseless |
| Suspended, no leads | No |
| Closed, referred to another agency | No |
| Closed, prosecution declined | Only if it qualifies as an exceptional clearance |
| Closed, non-criminal or civil | No |
| Closed at intake, not assigned | No |

Rules that software must enforce:

- Clearance is per offense in incident-based reporting, not per case. A case with a
  burglary and an assault can have one cleared and the other not. Store clearance where
  the reporting module needs it and derive the case-level summary.
- "Cleared by arrest" requires a linked arrest (or a juvenile referral, or a citation or
  summons to appear, for the offenses where that counts). Do not accept it as free choice.
- "Cleared by exceptional means" requires the reason code and the date together and must
  not be offered as a generic close. The four conditions are in
  `rms-data-entry/references/incident-report-entry.md`; the codes are in
  `nibrs-ucr-reporting`.
- "Unfounded" is a finding that no offense occurred, made after investigation and usually
  restricted to a supervisor. A victim who stops cooperating does not make a case
  unfounded.
- Closing requires that open tasks are done or cancelled, that evidence has a disposition
  decision or a hold, and that the supervisor approves.

## Supervisor monitoring

The investigations supervisor's screen is a set of queues, each with a count and aging:

| Queue | Why it matters |
|---|---|
| Unassigned cases | Nothing should sit here beyond the agency's screening interval |
| Active cases by investigator | Caseload balance |
| Cases with no activity in N days | Stalled work |
| Overdue tasks and overdue progress supplements | Policy compliance |
| Suspension and closure requests awaiting approval | The supervisor's own backlog |
| Pending prosecution older than N days | Follow up with the prosecutor |
| Cases with an in-custody defendant not yet filed | The most time-critical queue; see `case-filing.md` |

A case review is itself a logged activity (reviewer, date, comments, next review date).

## Victim contact

Record each contact as an activity with a type of victim contact. Agencies commonly
require contact on assignment, on any arrest, on suspension and on closing, and Texas
gives crime victims statutory rights to information about the case; see
`texas-arrest-to-court` and `modern-policing-practices`. Keep victim contact details on
the incident involvement, with the victim's preferred method and any safety instruction
("do not leave voicemail", "do not send mail to the home"), and show that instruction
wherever a contact is logged.

## Workload measures

Exact definitions belong to `police-analytics`. The data this module has to make
available:

- Cases assigned, per investigator and unit, per period.
- Open caseload on a date (requires assignment and status history, not just current
  values).
- Days from report to assignment, assignment to first activity, assignment to close.
- Outcomes by disposition, by offense type.
- Cases suspended and later reopened.

All of these need the history tables. If status and assignee are stored only as current
values, none of them can be computed for a past date.

## Edge cases

- **One case, several incidents.** A burglary series or a fraud with many victims is
  worked as one investigation. Allow a case to link additional incidents, with one marked
  primary; clearance still attaches to each incident's offenses.
- **Several agencies or units.** A task force case has a primary agency. Assisting
  investigators from other units need access without becoming primary.
- **The reporting officer is the suspect, victim or a witness.** The case must be
  restrictable and assignable away from that officer's chain of command.
- **Juvenile suspects.** The case inherits juvenile confidentiality; see
  `agency-structure-and-permissions`.
- **Cold cases.** Suspended cases with no statute of limitations (murder, some sexual
  offenses) are periodically reviewed. A "next review date" on a suspended case covers it.
- **Investigator leaves the agency.** Deactivating a user with active cases must force
  reassignment or drop the cases into the unit's unassigned queue, visibly.
- **Case opened with no incident.** Intelligence or proactive investigations sometimes
  start without a report. Decide explicitly whether to allow it; the simple answer is to
  require an incident, which can be a short "information" report.
