# Records' check of a report after a supervisor approves it

Post-MVP item 14 (queue item M1). Not a core item. The owner ruled on it on 19 and 24 December 2026:
[rulings](../rulings/records-review.md). In many agencies the records unit reads every approved report once more before it is
used for state reporting, copies and filings, and sends an officer the ones that need a correction. This is that step, for
agencies that want it. An agency that does not turn it on sees nothing of it.

## Progress

- [x] PR 1: the setting, the check and its three steps, the two lists, the Home cards, the plain mark
- [ ] Later, not planned: a notification when a report is sent back or answered; arrests, citations and attachments;
  "Records work" on Home (queue item S1)

## What it is

1. **Off until the agency turns it on.** The setting "Records checks approved reports" (`RecordsReviewFrom`) is `Off` or a day.
   Reports approved from that day, in the agency's time zone, are covered; older reports never are. Typing `On` stores today, or
   keeps the day already in use, so it never lets go of reports still waiting. A day before today is refused, unless it is the
   day already in use. Turned off and on again, it starts from the new day.
   Where the agency does not require approval of incident reports, nothing is ever approved, so nothing is covered.
2. **A row beside the report, never a state of it.** Each step adds an `IncidentRecordsCheck` row: the outcome (`Checked`,
   `SentBack`, `Answered`), who, when, a note, and the *basis*: how far the report's changes went when the person looked. Rows
   are never changed. The report's review state, lock, version, amendments and contributors do not move.
3. **Whether a report is due is worked out, not stored.** A covered report is *due* when its latest change is newer than the
   basis of its last row, or its last row is the officer's answer. A change is: an approval; a supplement approved, or, where
   supplements need no approval, added or its text changed later; a change saved in an amendment. So a supplement next month
   brings the report back, and the page says what is new since Records last looked. While somebody is changing the report
   under a live lock it is not listed and cannot be checked.
4. **Records checked.** No note. The page sends back what it read: the basis, and the latest step. If something newer is on the
   report, or somebody took a step since, the step is refused (`records-review.changed`) and the report is read again, so a page
   left open cannot undo a colleague's send-back. The same holds for a send-back and an answer; the words typed are kept for
   the next try.
5. **Send back for a correction.** A note is required (2,000 characters). The report stays approved. It leaves "To check",
   stands in "With the officer", and shows on the Home page of its reporting officer, its creator and whoever submitted its
   approved version, with the note. It returns to Records by itself when a change of point 3 is made, or when one of those
   three answers "Nothing to change" or "Fixed" with a few words. Records may take a request back by checking the report. Where
   the correction needs approval again (the report is reopened for it, or the agency has amendments approved), the report is
   not covered until it is approved; its page then says it is being corrected and keeps Records' note in view.
6. **Records can still fix it themselves,** by an amendment, as before. The change brings the report back to the list, and
   the same person may then check it.
7. **Who may check.** Holders of `incident.records-check`, over the scope it is held at. Not a writer of the report, not the
   submitter of its approved version, and not the person who approved it, unless the agency allows self-approval. An amendment
   after approval does not make its writer a writer in this sense. (A clerk whose own amendment was returned to them and then
   changed does count as a writer, the stricter side: another clerk checks that report.) Nor does a supplement make its writer or
   its approver one: whoever in Records adds a supplement may check the report with it (a question to the owner, below).
8. **Nothing waits for it.** State reporting, release copies, filings, closing and archiving go on as before. Where Records
   prepares those, the report carries a plain mark, "Not yet checked by Records" or "Sent back Jan 3, with the officer": on the
   incident page, the NIBRS work queue and the page that prepares a release copy. Never on a print or a copy.
9. **Two lists for Records:** a Home card for whoever holds the permission, the oldest approval first, and a page with "To
   check" and "With the officer", by unit, officer and age. Counts are of what this person may see.
10. Incident reports only.

## As built: PR 1

### The data

- `IncidentRecordsCheck` (`IncidentRecordsChecks`, one migration: `AddIncidentRecordsChecks`), with indexes on the incident
  and basis, and on the incident and `StepNumber`: 1 for the report's first step, unique on a report. It is the order of the
  steps, and of two people who take one at the same moment the second is refused (`records-review.changed`). It joins `CourtOrderStoreCatalog` as part of the incident, its note a free text the
  court order text review reads, and the save-time freeze leaves it alone by name (`ReviewFreezeCoverageTests`).
- `IncidentAmendment.LastChangedAtUtc` (new): set at every change saved in an amendment. An amendment's `EndedAtUtc` stays
  empty when a lock lapses, so the end of an amendment is never what brings a report back.
- `IncidentContributor.WroteAtUtc` (new): set when a person changes the report before it is approved (or while it is amended
  by somebody else). "A writer of the report" in point 7 is a contributor with this date, the report's creator or its
  reporting officer. Existing
  contributor rows are treated as writers (the migration copies their last change date).

### One place says when a report is due

`Modules.Records.Application/Incidents/RecordsChecks/RecordsCheckDue.cs` holds both forms of the rule: the query form
(`Covered`, `Due`, `WithOfficer`, `NotChecked`) for the lists and the marks, and the reading of one report (`ReadAsync`) for
its page and the three commands. The flow tests assert both forms on every state (`StandsAsync`), so they cannot drift apart.

### The requests

| Request | Permission | Audit |
|---|---|---|
| `GetIncidentRecordsCheckQuery` | `incident.read` | view of the incident |
| `GetReportsForRecordsCheckQuery` (To check, With the officer; by unit, officer, age) | `incident.records-check`, in the handler's scope | list |
| `GetReportsSentBackByRecordsToMeQuery` | `incident.read`, and only the reports the reader's `incident.write` reaches | list |
| `CheckIncidentForRecordsCommand`, `SendIncidentBackFromRecordsCommand` | `incident.records-check` over the report | change |
| `AnswerRecordsCheckCommand` | `incident.write` over the report, and one of the three people of point 5 | change |

HTTP: `GET /api/v1/incidents/records-check` (404 while the check is off), `GET .../records-check/sent-back`,
`GET /api/v1/incidents/{id}/records-check`, and `POST .../records-check/check`, `/send-back` and `/answer`. The other reads
answer `on: false` while it is off. Each POST takes `latestStepId`, the id of the read's last step
(null for none), and the first two its `basisUtc`; a dialog sends what the page showed when it was opened. Refusals carry a code: `records-review.off`, `.not-covered`, `.being-changed`,
`.changed`, `.checked`, `.own-report`, `.with-officer`, `.not-with-officer`, `.not-yours`.

- Each list goes through `WhereVisibleTo` and the scope of its permission: a restricted or sealed report is on nobody's list
  but as those allow, and a report its officer may no longer see leaves their Home page without a word.
- A report the reader wrote or approved is listed with why somebody else checks it, so every clerk sees the same counts.
- A note is given only to those who act on it: holders of `incident.records-check` and the report's three people. Other
  readers of the report see that a step was taken, by whom and when. Notes and descriptions pass through `ScreenPseudonyms`,
  as review comments do.
- The list is asked once for the ids it holds, in its order; the page's reports are then read by id. On 100,000 approved
  reports on PostgreSQL each list answers in about 0.3 seconds.

### Who holds the permission

`incident.records-check` is in the default Records and Records Supervisor roles. It is a restricted-access permission, so
Admin does not hold it by default and an agency gives it deliberately. It opens no report: reading stays `incident.read`.

An agency that edited one of those roles keeps its own list. The permission then waits as a pending default, and restricted
access is given only by somebody who holds it, so where both roles were edited nobody in the agency can give it: Super resets the
role to its default, or a one-time step gives it, as 1.15 did for `nibrs.submit` (`EditedRecordsRoleNibrsSubmitGrant`). No
agency is in that position when this ships, so no such step was built; the owner may ask for one.

### The screens

- **The list**, `/app/incidents/records-check` (`RecordsCheckScreen.tsx`): two tabs with their counts, the filters in the
  address, each row a link to its report. The page and its menu entry ("Reports to check", under Records) exist only while
  the agency has the check on; both menus know an entry that waits for a setting (`whenOn`).
- **The incident page** (`review/RecordsCheck.tsx`): a box under the review box with the mark, what is new since Records
  last looked, the officer's answer or Records' note, the steps the read allows, and the steps so far. While a report sent
  back is taken back for its correction the box stays, with the note, and offers no step (`beingCorrected`).
- **Home**: "Reports for Records to check" for holders of the permission and "Sent back by Records" for the officer, each a
  "Waiting for you" card with its count and the first report. The officer's reports are also listed under "Reports needing
  you" (up to ten, each with what to correct, who sent it back and when), from the card's own read. Neither read is made
  while the check is off; while the agency's settings are being read or could not be, Home does not say that nothing waits.
- **The marks**: on the NIBRS work queue (`NibrsWorkQueueItemDto.RecordsCheckState`) and on the page that prepares a release
  copy (`ReleaseCopyDto.RecordsCheckState`, while the copy is a draft). The copy's content and version, and the report's NIBRS
  reading, are the same with and without a check (`IncidentRecordsCheckFlowTests`).

### Defaults the owner may change

1. `incident.records-check` is restricted access, so Admin does not hold it. The other way: Admin holds it like any permission.
2. The setting is typed as `Off`, `On` or a day, on the agency settings page. It is never exported or imported with a
   configuration file: it says when one agency began.
3. Existing contributors count as writers of their reports.
4. Home shows Records a card with the count and the first report, as the other queues do, not ten rows.
5. Nobody is notified: the officer's Home card is worked out from the report, so it is always right. A notification
   (roadmap 4.4) could not be withdrawn when a supplement returns the report.
6. Both lists are ordered by the oldest approval.
7. The writer or approver of a supplement may check the report it is on (point 7 keeps out the report's own writers).
8. A report being changed is out of "To check" until the change is saved or let go, and still carries the mark.

### Limits

- A list that holds many thousands of reports reads all their ids for its count. That is an agency that turned the check on
  and never used it.
- A closed report sent back is corrected by a supplement or a reopening, as before; the page says which.
- If a deploy is rolled back to the version before this one, a person who first changes a report while the older version runs is
  not recorded as one of its writers (`WroteAtUtc` stays empty), so after the next deploy they could check that report. Its
  creator, submitter and approver are still kept from it.
