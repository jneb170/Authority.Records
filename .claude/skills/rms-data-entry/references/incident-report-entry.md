# Incident and offense report entry

What an incident report contains, how its parts relate, and how it moves from an
officer's draft to an approved record. Code values for the reportable fields are in the
`nibrs-ucr-reporting` skill; this file is about structure and workflow.

## Contents

- [Vocabulary](#vocabulary)
- [Report anatomy](#report-anatomy)
- [Administrative block](#administrative-block)
- [Offenses](#offenses)
- [Persons and roles](#persons-and-roles)
- [Victim-specific data](#victim-specific-data)
- [Suspects, offenders and arrestees](#suspects-offenders-and-arrestees)
- [Property and vehicles](#property-and-vehicles)
- [Narrative](#narrative)
- [Supplements](#supplements)
- [Review and approval workflow](#review-and-approval-workflow)
- [Report status, case status and clearance](#report-status-case-status-and-clearance)
- [Sensitive and restricted reports](#sensitive-and-restricted-reports)

## Vocabulary

Agencies use these words loosely; software cannot.

| Term | Meaning |
|---|---|
| Call for service (CFS) | A CAD event: someone asked for police, or an officer initiated activity. Most calls produce no report |
| Incident | Something that happened that the agency documents. One incident number. May involve no crime (found property, welfare check, death investigation) |
| Offense | A specific violation of law within an incident. One incident can hold several |
| Case | The investigative file opened on an incident. Often shares the incident number. Has an assignee, a status and a disposition |
| Report | A document within the case: the original (initial) report and any supplements |
| Charge | An offense alleged against a named person, on an arrest or citation |

The incident number is usually agency-formatted, commonly a two-digit year and a
sequence. The CAD call number is a different number and both are kept. This project
stores `IncidentNum`, `CFSNum` and an internal `RecordNumber`.

## Report anatomy

```
Incident
├── Administrative block (numbers, dates, location, officer, status)
├── Offenses[]            each with its own attributes
├── Persons[]             each a link to the name index with one or more roles
│     └── per-role data (victim data, suspect description, arrest reference)
├── Victim–offender relationships[]
├── Property[]            each a link to the property index with a loss type
├── Vehicles[]            each a link to the vehicle index with a role
├── Narrative             the original report text
├── Supplements[]         later narratives and data changes, each authored and dated
├── Attachments[]         photos, statements, forms
└── Review history[]      submissions, approvals, rejections with comments
```

A report with only the administrative block and a narrative is a valid non-criminal
incident. A report with an offense needs the persons, property and attributes that
offense makes mandatory.

## Administrative block

| Field | Notes |
|---|---|
| Incident number | Assigned on creation, never reused, never edited |
| CFS number | From CAD when the incident started as a call |
| Report date and time | When the incident was reported to police |
| Occurred from, occurred to | A range. Many crimes are discovered later ("between Friday 17:00 and Monday 08:00"). A single known time fills both. Reporting uses the start of the range, or the report date when the occurrence date is unknown, and NIBRS has an indicator for that substitution |
| Location | Link to the location index, plus beat, district and reporting area captured at the time |
| Reporting officer, assisting officers | Links to users or personnel, with badge or ID number |
| Incident type or nature | The agency's own classification for non-reportable sorting (welfare check, alarm, found property). Separate from offense codes |
| How received | Dispatched, on-view, walk-in, online, phone |
| Report status | See workflow below |
| Case status and disposition | See below |
| Flags | Juvenile involved, family violence, hate or bias, gang related, drug related, alcohol related, weapons involved, body camera footage exists. Several of these map to NIBRS or state reporting fields, so check before adding a free-standing boolean |

## Offenses

Each offense row carries:

| Field | Notes |
|---|---|
| Statute or local charge | Link to the charge table: state code citation, description, level and class |
| NIBRS offense code | Defaults from the charge. Must be editable where one statute covers several NIBRS offenses |
| Attempted or completed | |
| Counts | For charging. NIBRS does not use counts |
| Location type | Per offense in NIBRS |
| Offender suspected of using | Alcohol, drugs, computer equipment and others |
| Bias motivation | "None" is a value. Up to five |
| Weapon or force | Up to three, with an automatic-firearm indicator |
| Criminal activity or gang information | For specific offenses |
| Method of entry, premises entered | Burglary only |
| Cargo theft | For specific offenses |

Entry screens should show only the attributes the chosen offense uses. The mandatory set
per offense is in `nibrs-ucr-reporting/references/mandatories.md`.

NIBRS limits an incident to ten offenses, and some pairs cannot be reported together for
the same victim (lesser included and mutually exclusive offenses). The report itself may
hold more charges than that; the export picks what to send.

## Persons and roles

One person can have several roles on one report: a victim who is also the reporting
party, an arrestee who is also a victim of a different offense. Model roles on the link.

| Role | Meaning |
|---|---|
| Victim | Person, business, institution or society harmed by an offense. Linked to the specific offenses committed against them |
| Suspect | Person believed involved. In NIBRS terms an "offender". May be completely unknown |
| Arrestee | Person arrested in connection with the incident. References the arrest record |
| Reporting party or complainant | Who told the police |
| Witness | |
| Involved or mentioned | Present or relevant, no other role |
| Missing person, runaway | With the additional data missing-person entries need |
| Parent or guardian | For juveniles |
| Owner | Of property or a vehicle, when not otherwise involved |
| Driver, passenger | Vehicle-related incidents |
| Deceased | Death investigations |

For each person link record the sequence number, age or age range at the time, a snapshot
of descriptors, whether a statement was taken, and contact details as given.

Unknown people are entered deliberately. "Unknown suspect, male, 20 to 30, red hoodie" is
a suspect row with no name index link, an age range and a description. Reporting needs
to distinguish "nothing known about the offender" from "one unknown offender".

## Victim-specific data

| Field | Notes |
|---|---|
| Victim type | Individual, business, financial institution, government, religious organization, society or public, law enforcement officer, other, unknown. Crimes against persons need an individual or officer victim; crimes against society use society or public |
| Offenses connected | Which offenses on the report this victim suffered |
| Age, sex, race, ethnicity, resident status | For individuals. Age can be exact, a range, or coded for infants and the elderly |
| Injuries | Up to five types for specific offenses. "None" is a value |
| Circumstances | For aggravated assault and homicide |
| Relationship to each offender | One entry per victim and offender pair, phrased as what the victim is to the offender. The direction is a common entry error: a parent assaulted by their child is "victim was parent" |
| Officer-victim data | When the victim is an officer: activity, assignment, other agency |
| Victim services | Notification preferences, rights information given, compensation information given, protective order requested. State victim-rights statutes drive these |
| Confidentiality | Pseudonym in use, address confidential. See the restricted section below |

## Suspects, offenders and arrestees

- Suspect rows hold description (including clothing), weapon, direction of travel,
  vehicle link, and how identified.
- Offender demographics for reporting need age, sex, race and optionally ethnicity, each
  with an unknown value.
- An arrest is its own record linked to the incident. The incident shows the arrest; the
  arrest holds charges, time, location and booking data. An arrest in a later month still
  updates the original incident for reporting.
- Juveniles: record guardian notification and the disposition (handled within the
  department or referred onward). Juvenile suspects and arrestees trigger restricted
  handling.

## Property and vehicles

Each property row: link to the item, loss type (stolen, recovered, seized, damaged,
burned, counterfeited, found, safekeeping, evidence, none, unknown), description code,
quantity, value, date, owner, and for recoveries the recovery date, value and location.

Rules that entry screens should enforce or prompt for:

- Property offenses need a property row, even if it says "none" (an attempt) or
  "unknown".
- Value is the fair market value in whole dollars at the time, by the victim's estimate
  unless clearly unreasonable. Unknown value has a defined coded value in NIBRS.
- Recovered property is recorded against the original incident, not as a new incident, so
  the theft and the recovery tie together. Recovery date cannot precede the incident date.
- Stolen vehicles are both a vehicle link and a property row; the count of stolen and
  recovered motor vehicles is reported.
- Drugs seized need type, quantity and unit. Trace amounts have their own handling in
  NIBRS.
- An item taken as evidence gets an evidence involvement that the property room module
  picks up. Entering the item twice (once on the report, once in evidence) is the failure
  to design out.

## Narrative

- Free text, written in the first person, chronological, facts and observations, with
  who said what attributed.
- Give officers a real editor: spell check, autosave, templates per incident type, and
  no session timeout that discards work. Lost narratives are the most-hated RMS failure.
- Coded fields are not repeated as prose by the system, and prose is not parsed into
  codes. They are checked against each other by the reviewer.
- After approval the original narrative is immutable. This project stores narratives as
  their own aggregate with owner links, which suits one original plus many supplements.
- Narratives contain the most sensitive content in the system. They are the main target
  of redaction on public release.

## Supplements

A supplement adds to an approved report. Types: follow-up investigation, additional
information from another officer, correction, arrest made, property recovered, case
status change, lab results, victim or witness statement.

- Each supplement has an author, date, type, narrative and, optionally, structured
  changes (add a suspect, add recovered property, change an offense).
- Structured changes made through a supplement update the incident's current data while
  the history shows the supplement that made the change.
- Supplements go through the same review as originals.
- Reporting impact: a supplement that changes an offense, adds an arrest, records an
  exceptional clearance or recovers property triggers a NIBRS modification of the
  original incident.

## Review and approval workflow

The usual states of a report (original or supplement):

```
Draft ──submit──▶ Pending review ──approve──▶ Approved ──records check──▶ Finalized
   ▲                    │
   └──── returned ◀─────┘   (with reviewer comments, back to the author)
```

| Step | Who | What the system does |
|---|---|---|
| Draft | Author | Saves freely. Runs validation as warnings. Only the author and supervisors see it |
| Submit | Author | Runs completeness rules as hard stops. Locks the report for the author |
| Review | Supervisor | Reads, then approves or returns with comments. Comments are kept. A returned report goes back to draft for the author |
| Approve | Supervisor | Stamps approver and time. The report becomes the official record and is visible agency-wide according to permissions |
| Records check | Records unit | Checks classification, runs reporting validation, fixes coding with audit, routes copies (prosecutor, detective unit). Some agencies fold this into approval |
| Finalized | | Immutable except through supplements or audited records corrections |

Design points:

- Queues: "my drafts", "returned to me", "awaiting my approval", "awaiting records".
  Aging on each queue is a management measure.
- An approver should not approve their own report.
- Reassignment when an officer or supervisor is away.
- This project's `Incident` lifecycle is Draft, Open, Closed, Archived, with supervisor
  reopen from Closed. Draft to Open and Open to Closed check the agency's
  `IncidentRequiredFields` (issue #123). Review is built (roadmap 1.1): a review state beside
  the status and a history of submissions on the incident. Where the agency's
  `ReportApprovalRequired` names incidents, a draft is opened only by a reviewer's approval;
  a returned report keeps the reviewer's comments; a pending report is frozen. See
  `Documents/specs/1.1-report-approval.md` and the `Incident` section of `Documents/architecture/incidents-arrests-citations.md`.

## Report status, case status and clearance

Three different things:

- **Report status**: where the document is in the workflow above.
- **Case status**: where the investigation stands. Typical values: open or active,
  inactive or suspended (no leads), pending prosecution, closed.
- **Clearance or disposition**: how it ended. Cleared by arrest; cleared by exceptional
  means; unfounded (investigation showed no offense occurred); closed without clearance.

Exceptional clearance has a strict meaning for reporting: the offender is identified,
there is enough evidence to arrest and charge, the offender's location is known, and a
reason outside police control prevents arrest. NIBRS codes the reason (death of offender,
prosecution declined, in custody of another jurisdiction, victim refused to cooperate,
juvenile with no custody) and requires the date. An entry screen should ask for the
reason and date together and should not let "exceptionally cleared" be used as a general
"closed" value.

Case management adds: assignment to an investigator, solvability factors, due dates,
activity log, and prosecution referral with the charging decision returned.

## Sensitive and restricted reports

Some reports need tighter access than the agency default:

- Juvenile suspects or arrestees (state law usually requires separation from adult
  records and limits who may see them).
- Sexual assault, family violence, stalking and trafficking victims (identity protection,
  pseudonyms, address confidentiality).
- Internal or sensitive investigations (officer-involved incidents, cases involving
  employees or officials, active undercover work).
- Sealed or expunged records (must become invisible and, for expunction, be destroyed or
  de-identified on a court order).

Build restriction as a property of the report that the authorization layer checks
everywhere the report can surface: lists, search, involvements views, print, export and
the audit log display. A restricted report that still appears in a person's involvement
list has leaked. See the `modern-policing-practices` skill for the legal background.
