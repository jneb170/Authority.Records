# Supplements from the incident

Post-MVP queue item 3 (`/channel_private/post-mvp-queue.md` in project memory): the Records Administrator review's H1 and
the Patrol review's P13. Until now a supplement was written only on the case page, by the case's primary investigator or a
supervisor working cases, and only while the case was open. Once approval fixes a report's own narratives, a supplement is
the only way to add to it, so the backup officer's statement, a patrol officer's follow-up, an evidence technician's report or
a statement mailed to Records had nowhere to go on a report with no open case, which is most closed patrol reports.

Two PRs. PR 1 ("As built: PR 1") covers who may write, the rule on the server and "Write supplement" on the incident.
PR 2 ("As built: PR 2") covers what follows from supplements being everyone's: the Home list, the print, the demo.

## Decisions

The owner was asked four questions on 19 December 2026 (11:22 PM CST; 05:22 UTC on the 20th); with no answer in fifteen minutes the
recommendations stand under the project's rule, and the owner can change them:

1. **Who may write a supplement** is a per-agency setting, `SupplementWriting`, with three choices, each taking in the ones
   before it:
   - `Case`: those working the report's case (its primary investigator with `case.work`, or a holder of `case.supervise`,
     each at a scope that covers the case, while the case is open). This was the only rule before this item, and every
     choice keeps it.
   - `Involved` (**the default**, as the Records review proposed): also anyone who may edit the report (`incident.write` at
     a scope that covers it: its writer, the unit's supervisor, Records), and the officers named on it (reporting,
     assisting) who write reports (`incident.write` at any scope). The default Officer role holds `incident.write` at own
     scope, which a backup officer's report does not fall under (an assisting officer holds no grant, D21 of roadmap 1.3):
     being named is what lets them add to it. Only the report's editors name its officers.
     **Changed from the recommendation** (the security review): the recommendation also counted the officers named on an
     arrest linked to the report. Linking an arrest needs only the right to write the arrest, nothing of the report, so any
     writer of arrests could have linked one of theirs to any report they can read and written on it. An arresting officer
     who should add to the report is named on it as an assisting officer by its writer.
   - `ReportWriters`: also anyone who holds `incident.write` and can see the report.
   No choice reaches a report the writer cannot see: the command reads it through the query filters first (agency,
   restrictions, read scope), and its own permission (`records.write`) must still cover it. Naming an officer opens no
   restricted report to them, as the officers of record decided it.
2. **Closed reports.** Supplements are written from the incident on open and closed reports alike, with no case needed (the
   Patrol review had suggested sending a closed report to the case page; most closed patrol reports have no open case). The
   case page keeps writing them for those who work the case.
3. **After writing.** A writer changes only the supplements they wrote, until submitted or approved (the case's workers, as
   before, any narrative they wrote); nobody deletes one outside Modify, and none on a closed report. Supplement review
   (1.1 PR 6) is unchanged: a supplement written while the agency reviews supplements is submitted and approved as before.
4. **Split.** PR 1: the setting, the server rule and "Write supplement" on the incident. PR 2: the rest below.

## As built: PR 1

- **Setting.** `ConfigurationKeys.SupplementWriting`, declared in `SettingsCatalog` (Incidents area, "Who may write a
  supplement"), values `SupplementWriters` (`Modules.Records.Domain/Common/ReportApproval.cs`): `Case`, `Involved`
  (default), `ReportWriters`. An unset or unknown value is the default. The settings page shows it from the catalog.
- **Rule.** `SupplementWriting` (`Modules.Records.Application/Narratives/SupplementWriting.cs`) answers the way a user may
  write supplements on an incident (`Case`, `EditsTheReport`, `NamedOfficer`, `WritesReports`, or none) under the agency's
  choice (the incident's agency). `IncidentNarrativeGuard` uses it where it used the case page's rule alone:
  - adding a supplement (`CreateNarrativeCommand` with `AsSupplement`): refused `incident.supplement.case` under the Case
    choice (as before), `incident.supplement.writer` under the others, each in the choice's own words;
  - locking and editing a supplement: on a closed report, or by someone who
    may not edit the report, the writer changes only their own supplements (`incident.supplement.author`); someone admitted
    other than by the case changes no report narrative (a 403, as for anyone who may not edit the report);
  - deleting and restoring are unchanged: the report's editors on a report not closed; nobody on a closed one
    (`incident.supplement.remove`).
  A named officer is matched by account (`OfficerOfRecord.UserId`): an officer of another agency typed in by name is never
  a user. Only the incident's own officers count, never those of an arrest linked to it ("Decisions", 1).
- **What follows from more writers.** Two existing rules now reach everyone the choice admits, by design:
  - a supplement's writer is a contributor to the report (D21 and D44 of roadmap 1.3), as anyone who writes a narrative on
    a record they can see: they keep sight of it if it is restricted later. Being named on it alone gives no sight;
  - a supplement submitted for review holds the report's close, and a closed report's archive, until a reviewer acts
    (1.1 PR 6), whoever wrote it.
  Under `ReportWriters` both reach every report writer who can see the report; an agency that wants neither keeps `Case`
  or `Involved`.
- **Asking first.** `CreateNarrativeHandler` answers `ITransitionCheck` (its access check and the guard, saving nothing).
  `TransitionChecks.CheckSupplementAsync` asks it for a supplement, with the permission and scope checks the pipeline makes;
  the answer is `IncidentActionsDto.WriteSupplement` (`GET /incidents/{id}/actions`) and the incident review's
  `actions.canWriteSupplement` with `cannotWriteSupplementReason` (`GET /incidents/{id}/review`), which the incident screen
  already reads.
- **Incident screen.** While the report's own narratives are not open for editing (not in Modify, or an approved report in
  an amendment) and the review says the user may write a supplement, the Narratives card writes supplements
  (`incidentSupplementOwner`, `web/src/features/incidents/incidentNarratives.ts`): "Write supplement" (title "Supplement"),
  saved at once without the report's lock, each supplement's own lock to edit it, only one's own supplements editable, no
  delete, the supplement's review under it as before. In Modify on a draft or open report the card is the report's, as
  before; outside it, where Modify would open the report's narratives, a line says that Modify adds to them. Text typed
  in the add form keeps the kind it was typed as until it is added or discarded (`NarrativeOwner.onAddHasText`), so
  entering or leaving Modify never files the report's own text as a supplement, or a supplement as the report's; a
  supplement held into Modify says so above the form. With nothing typed, the form starts afresh for the other kind. The closed-report banner, the close confirmation, the approved-report note and the reopen request's lead no
  longer send the user to the case page.
- **Home.** "Supplements awaiting my review" opens the report for everyone (it opened the case for a case reader): a
  supplement written on the incident may be on a report with no case, whose case page would say there is none; the
  incident's narratives carry the supplement's review.
- **Tests.** `Infrastructure.IntegrationTests/Cases/SupplementWritingFlowTests.cs` (each choice, the named officer on the
  report but not on a linked arrest, an unnamed writer of the report, a named officer whose role writes no reports,
  own-supplement edits, an archived or deleted report, the restricted report and the writer's lasting sight of it, the
  draft, the review and the actions); the case-rule tests in `IncidentLifecycleFlowTests.cs` pinned to the Case choice;
  `NarrativeApiTests` (the Case choice over HTTP, the default over HTTP with the review and the actions);
  `SettingsCatalogTests` (the stored values and their reader); `IncidentScreen.supplements.test.tsx`;
  `HomeScreen.test.tsx`.

## As built: PR 2

Lane 5 of the demo sprint: what follows from supplements being everyone's.

- **Home: "My supplements to finish".** `GetSupplementsToFinishQuery`
  (`Modules.Records.Application/Incidents/Review/Supplements/SupplementsToFinish.cs`, `records.write`, audited as a list
  naming each row's report), `GET /api/v1/incidents/reviews/supplements/to-finish`: the supplements the user still owes, in
  their agency, oldest first by when each began to wait on them. A supplement is owed while it is `NotSubmitted` (only one
  written while the agency reviews supplements is, and it stays so if the agency stops, since it may still be submitted) by
  the user who wrote it (its link's creator), and while `Returned` by its writer and by whoever submitted the round that was
  returned, as a returned report is its creator's and its last submitter's; with the reviewer's comments and name. A
  submitter who is not one of its writers submitted it as a supervisor, so it is theirs only while their `case.supervise`
  still covers the report, as submitting asks. Someone who only changed a supplement's text (in Modify) may submit it too, but it is not
  listed for them: it stays its writer's to finish. Read from the links (the aggregate), only on reports the user can
  see (`WhereVisibleTo`) and their `records.write` reaches (the scope submitting asks), in the agency, never on a voided or
  archived report (where supplements are not reviewed) and never a deleted supplement. Titles and comments are screened for
  victim pseudonyms as the other queues are. The home page shows it in "Reports needing you" for `records.write` with
  `incident.read` (a supplement's writer need not write reports), each row opening its report, whose narratives carry the
  supplement and its review: "Where it stands", "To fix", "Since".
- **The print** (`PrintIncidentReportCommand`, the Narratives section). A supplement is printed "Supplement: title", then
  "Written by" its writer and its date, then where it stands in its own review: "approved by" its approver and when; "waiting
  for supervisor review", "returned by the reviewer" or "not submitted for supervisor review", each "not approved"; nothing
  where the agency reviewed no supplements when it was written. The report's approval on the front page never covers a
  supplement, so an unreviewed one never reads as part of what was approved. A report narrative prints as before.
- **The release copy** (`IncidentReleaseBuilder`). A supplement's element is "Supplement N", with "(not approved)" while it is
  not submitted, waiting or returned, as the report's status element says "not approved". Its value (title, writer and
  date, text) is unchanged, and the label is not part of the element's fingerprint, so a clerk's decision stands
  (`ReleaseCopyFlowTests.Supplements`). Where the clerk withholds it, the issued copy lists it by its plain label
  (`ReleaseElement.WithheldLabel`, used by `ReleaseCopyReport`), so the copy says nothing about a record the requester
  does not get.
- **Demo** (`Modules.Records.UI/Demo/DemoSupplements.cs`). Ofc. J. Ramirez #214, assisting officer on the closed taproom
  report (26-004530) and Doyle's arresting officer, writes "Assisting officer's statement" on it from the incident, in a
  scope of his own through the commands the incident screen sends (the default `Involved` choice admits him as a named
  officer), and submits it: a visitor finds it on the closed report, in its print as waiting for review, and in
  "Supplements awaiting my review" to approve or return. Written once; a later start leaves it as a visitor left it.
- **Tests.** `Infrastructure.IntegrationTests/Review/SupplementsToFinishFlowTests.cs` (owed until submitted and again once
  returned, the returned round's submitter, no review, a voided report, a deleted supplement),
  `SupplementWritingFlowTests.cs` (the backup officer's supplement on a closed report),
  `Printing/IncidentPrintSupplementsTests.cs` (each review state on the print and the release labels), `NarrativeApiTests`
  (the route), `DemoSupplementsTests`, `HomeScreen.test.tsx`, and the end-to-end `web/e2e/incident-supplements.spec.ts`
  (written on a closed report from the incident, found on Home, submitted from the report).

## Not in either PR

- The prosecutor's filing packet (`FilingPacketBuilder`) marking a supplement still in review: it prints title, author and
  date, as before.
- Narrative kinds, named authors on every narrative and the probable cause affidavit (post-MVP item 12).
- A supplement number or sequence per report.
- A separate permission for writing supplements: the setting decides who, among those who already write.
