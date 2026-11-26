---
name: investigations-case-management
description: How police investigations are managed after the patrol report - case screening and solvability factors, assignment to an investigator or unit, case status versus disposition versus clearance, the activity log, tasks and due dates, supplements, suspending and reopening, investigator workload and supervisor monitoring, and assembling the case filing packet for the prosecutor - plus the Case aggregate in Authority.Records (assignment, status with approval of suspension and closure, the activity log, tasks with due dates, screening with solvability factors, and prosecutor filing with disclosure tracking built; exceptional clearance built, clearance by arrest coming with the arrestee segment). Use this whenever work touches follow-up on an incident, a detective or investigator, CID, assigning or reassigning a report, "who is working this", case status, solvability, leads, case notes, supplements written by someone other than the original officer, caseload or workload reports, an overdue or unassigned queue, closing or clearing a case, or sending a case to the district or county attorney. Read it before adding any status, assignee, due date or disposition field to an incident, even if the request does not say "case management".
---

# Investigations case management

A patrol report records what happened. A case records what the agency is doing about it.
The patrol officer and sergeant finish with the report within a shift; the case can stay
open for months, change hands, go quiet, wake up when a lab result or a pawn hit arrives,
and end in a courtroom or in a file drawer.

Most design mistakes in this area come from treating the two as one thing. Hold on to
these:

1. **The case is a separate record that points at the incident.** It has its own owner,
   status, dates and history. The incident report stays the approved account of the event
   and does not change because a detective was assigned.
2. **Three separate values, never one dropdown.** *Case status* is where the work stands
   now. *Disposition* is how the agency's work ended. *Clearance* is a reporting fact
   with FBI definitions. An agency that has one "Status" picklist containing "Active",
   "Cleared by arrest" and "Sent to DA" cannot answer a single workload question
   correctly.
3. **Every case has exactly one accountable person at any moment, or is visibly
   unassigned.** "The unit owns it" means nobody does.
4. **Nothing is silently dropped.** A case that will not be worked is screened out or
   suspended with a recorded reason and a letter or call to the victim. That decision is
   as much a part of the record as an arrest.
5. **The investigator's work product is supplements and logged activity,** not edits to
   the original report.

## Which reference to read

| You are working on | Read |
|---|---|
| Screening, solvability, assignment, statuses, activities, tasks, suspension, closing, supervisor review, workload measures | `references/case-lifecycle.md` |
| What the prosecutor needs, the filing packet, discovery duties, tracking the charging decision, returned and declined cases | `references/case-filing.md` |
| Adding this to the codebase: the proposed `Case` aggregate, events, read models, permissions, what to build first | `references/authority-records-design.md` |

Related skills: `rms-data-entry` owns the incident report, supplements and the review
workflow, and holds the national functional standard (LEITSC chapter 5 is case
management). `nibrs-ucr-reporting` owns the definitions of clearance. `texas-arrest-to-court`
owns the Texas statutes behind filing and discovery. `police-analytics` owns how
clearance rates and workload are counted. `agency-structure-and-permissions` owns units,
supervisors and who may see a restricted case.

## Working method

1. **Check what exists.** Authority.Records now has a `Case` aggregate with assignment,
   status, suspension, closure and reopening, an activity log with supplements and a
   "no recent activity" queue, an `Investigator` role and case queues (see "What is built"
   in `references/authority-records-design.md`), tasks with due dates, an "Overdue" queue, a
   progress-supplement interval, screening: a solvability checklist, a "To screen" queue and
   screen-in / screen-out decisions, and supervisor approval of suspension and closure (request,
   approve, return, an "Awaiting approval" queue, and a self-approval setting for small agencies).
   It also has prosecutor filing: filings with catalog charges, a packet checklist, a stored
   PDF packet, disclosure tracking and a "To file" queue. Exceptional clearance is built (roadmap 1.2): closing a case as "Cleared by exceptional means" (`CaseDispositions.ClearedExceptionally`) carries the NIBRS DE 4 reason and DE 5 date and clears the incident, which needs `incident.clear`. Clearance by arrest comes from the incident's arrestee segments, which 1.2 is adding.
   `Incident` has a lifecycle of Draft, Open, Closed, Archived, which is a report lifecycle. Do not overload it with
   investigative meaning; see `references/authority-records-design.md`.
2. **Name which of the three values you are touching** (status, disposition, clearance)
   before adding a field or a picklist item. If a request says "add a status for sent to
   the DA", work out which one it really is. That one is a status ("pending prosecution"),
   and the charging decision that comes back belongs to the filing record.
3. **Write the transition, not just the value.** For each new state say who can move a
   case into it, what must be true first, what is recorded (who, when, reason) and what
   it does to the queues.
4. **Keep small agencies working.** At a five-officer department the officer who took the
   report is also the investigator and the sergeant is the chief. Assignment must default
   sensibly (the reporting officer keeps the case) and no step may require a second
   person who does not exist, except approving one's own work where the agency has
   someone else to do it.
5. **Decide the reporting consequence.** Clearing a case changes what is sent to the
   state. Closing or suspending it does not. Test both.
6. **Add the queue with the feature.** A status nobody can list is a place cases go to be
   forgotten. Every status needs a view that shows what is sitting in it and for how long.

## Vocabulary

| Term | Meaning here |
|---|---|
| Case | The investigative file opened on one incident (occasionally several linked incidents) |
| Screening | The decision, after report approval, whether to assign the case for follow-up |
| Solvability factors | Facts in the initial report that predict whether follow-up can identify an offender |
| Primary investigator | The one person accountable for the case now |
| Activity | A logged piece of work on a case: interview, canvass, records request, lab submission |
| Task | An activity assigned to someone, with a due date, not yet done |
| Supplement | A dated narrative added to the incident after approval, by any officer |
| Suspended, inactive | No workable leads; not being worked, can be reopened |
| Filing, referral | Sending the case to the prosecutor for a charging decision |
| Clearance | The FBI reporting outcome: by arrest or by exceptional means |

## Things not to do

- Do not let "Closed" on the incident mean "investigation finished". Reports close when
  they are approved and finalised; cases close when the work ends.
- Do not use exceptional clearance as a general way to close a case. It has four
  conditions and a coded reason; see `nibrs-ucr-reporting`.
- Do not store the investigator's running notes in the incident narrative. Notes are
  activities; conclusions go in a supplement.
- Do not publish per-investigator clearance rates as a ranking without reading
  `police-analytics` on case mix. Burglary and homicide detectives cannot be compared.
- Do not show a restricted case's existence through counts, queues or a person's
  involvement list to users who cannot open it.
