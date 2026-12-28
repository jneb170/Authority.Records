# Officers of record

Post-MVP queue item 1 (`/channel_private/post-mvp-queue.md` in project memory): the Patrol review's P3 and P23 and the
Records Administrator review's H3, L2 and L5. Until now a report named only who typed it in ("Created by", "Entered by");
an agency needs the officer who answers for it, the officers who helped, and on an arrest the arresting and transporting
officers, each with their badge or ID number, on the screen, in the list, in the API and on the print.

Two PRs. PR 1 ("As built: PR 1") covers badges and the incident. PR 2 ("As built: PR 2") covers the arrest, the citation and the demo.

## Decisions

The owner was asked four questions on 19 December 2026 (1:25 AM CST); with no answer in fifteen minutes the
recommendations stand under the project's rule, and the owner can change them:

1. **Who can be named.** The reporting officer is an agency user who may write reports (`incident.write`), by default
   whoever creates the report. Assisting officers are agency users, or an officer of another agency typed in by name,
   agency and badge.
2. **What naming gives.** The reporting officer works on the report as its writer does (the `OfficerOfRecord` grant, which
   own scope reads beside `Author`) and counts as one of its authors, so they cannot approve it. A reporting officer who is
   replaced loses that grant (the writer keeps their own). "Assigned to the reporting officer" case intake gives the case
   to the officer named.
   - **Departure from the question as asked:** assisting officers get no grant at all, rather than keeping sight of a
     restricted report. D21 of roadmap 1.3 says a grant is never a way to come to see a record, and naming someone must
     not open a restricted report to them; for the same reason, naming a reporting officer who could not already see a
     restricted report is refused (`officers.reporting.cannot-act`, worded as for a user who cannot write reports, so it
     does not say the report is restricted).
3. **Badges.** A badge or ID number per person per agency, on the person's page under Agency structure (`admin.org`),
   set by another administrator (nobody sets their own) and unique in the agency. It is copied onto a report when the
   person is named and kept there as it was, so a later change does not rewrite old reports.
4. **Split.** PR 1: badges, the incident's reporting and assisting officers (screen, list, API, access, approval rule,
   case intake) and the print's officers, approver and clearance. PR 2: the arrest's arresting, transporting and
   assisting officers, the citation's officer filled from the profile (P23), seeded officer accounts as the demo reports'
   officers (L5), and the served demo warrant linked to arrest 10000.

## As built: PR 1

- **Badge.** `Personnel.BadgeNumber` (at most 20, letters, digits, spaces and `- / . #`; kept trimmed, inner spaces made
  one, letters in capitals so two spellings are one number). `SetBadgeNumberCommand` (`PUT /api/v1/personnel/{userId}/badge`,
  `admin.org`): refuses one's own (403), a user of another agency (not found) and a number another person of the agency
  has (422 `personnel.badge.taken`; a unique filtered index, `IX_Personnel_OneBadge`, refuses two administrators giving
  one number to two people at once, answered as a change made meanwhile). A number stays taken by a person who has left
  the agency, so old reports never share it with a new officer; creates the personnel row when there is none and a number is given; audited as
  `BadgeChanged` (Warning, as an assignment change is). `GET /api/v1/personnel` answers `badgeNumber`. The person page
  (`web/src/features/admin/PersonScreen.tsx`) has a "Badge or ID number" section, read-only on one's own page.
- **Officers.** One table, `OfficersOfRecord` (`OfficerOfRecord`: owner type and id, role, user or typed name, badge,
  other agency, position, who named them and when), generic so PR 2 adds the arrest's roles. A unique filtered index keeps
  one reporting officer per record. The rules are `IncidentOfficers.Apply` (domain): one reporting officer, an agency
  user, who can be replaced but not removed once named (a report from before this has none until one is named); up to 20
  assisting officers; each officer once (a user by account, an officer of another agency by name, agency and badge, checked
  on the list before anyone is looked up, `IncidentOfficers.Validated`); a kept officer keeps the name and badge they were
  named with; the same assisting officers in a new order is a change ("assisting officers put in a new order"). Each change raises
  `OfficersOfRecordChangedDomainEvent` on the incident (a new content version, and an audit row `OfficersChanged`:
  "Officers of record changed: reporting officer A (#1) named; assisting officer B taken off.").
- **Writes.** `IncidentOfficersWriter` (application; `Officers/OfficersOfRecordWriter` since PR 2): `CreateIncidentHandler` names the creator the reporting officer;
  `SaveIncidentPageCommand.Officers` (the API's `UpdateIncidentRequest.officers`; null leaves them as they are) replaces
  the list under the page's lock and version. A newly named user must be an active user of the agency, of its jurisdiction (as the access reads
  list users, `AgencyUsers`), whose account has a name (`officers.user.unnamed`: the email such an account shows for one would be printed; the user saving may always
  name themselves, by their account's name or "Unnamed user"); a reporting officer must hold `incident.write` and, on a restricted report, already qualify
  for it. The juvenile restriction is decided after the write, from the people's ages on the incident's date, so a save
  that also moves that date (its day, as the juvenile rule reads it, not only its time: the form sends the time back at
  minute precision) names no other user the reporting officer (`officers.reporting.date-changed`: save the time
  first), whoever they are, so the refusal tells the writer nothing of a colleague's access. `GET /api/v1/incidents/officer-choices` (`incident.write`) lists the agency's named, active users with their
  badges and whether each may report.
- **Access.** `RecordRestrictionStamper` keeps an `OfficerOfRecord` grant for each incident's reporting officer, ending
  it when they are replaced (the read-model rebuild recomputes it with the rest). Own scope (`ScopeGrantTemplate`,
  `ReadScopeExtensions`) reads it beside `Author`. Assisting officers get none.
- **Review.** The officers are part of what approval fixes: `IncidentReviewFreeze` covers `OfficerOfRecord` (refused
  while waiting for review; an amendment once approved), and `IncidentReviewSupport` counts the reporting officer among
  the report's authors, so they cannot approve it (and, under self-approval, may as its writer); the approval queue
  (`GetReportsAwaitingReviewQuery`) leaves out, and offers, the same reports, and a report returned for changes is in its
  reporting officer's "Returned to me" queue as in its writer's. `ArrestReviewFreeze` already covers an
  arrest's rows for PR 2.
- **Case intake.** "Assigned to the reporting officer" gives the case to the named reporting officer (the creator on a
  report from before), when that user can hold cases; otherwise it waits in the queue. As with assigning a case to a
  colleague (the owner's ruling of 7 December 2026, `CaseVisibility.EnsureNotSelfGrantedAsync`), the investigator's
  grants then reach the report's linked arrests and citations; the writer who names the officer could already see the
  report.
- **Audit.** The officers' change notes hold what a writer typed for an officer of another agency, so the row scrubs them
  as typed text (`ChangeNotes`). The table is classed `PartOf` in `CourtOrderStoreCatalog`: its rows go with their record.
- **Print.** The incident print's front page adds "Reporting officer" ("Not named" when none), "Assisting officers"
  (when any), "Approved by" (name and time, when approved and review applies; "Last approved by … (changed since)" once
  the report has changed after that approval) and "Clearance" ("Cleared exceptionally: reason, date", "Cleared by
  arrest", "Not cleared", or "Not shown" to a printer who cannot read arrests or when an arrest a restriction hides from
  them is linked as the arrestee; a sealed arrest is not told of, so beside one alone it reads "Not cleared": 3.3, Progress,
  "Before PR 7b, what stands beside a sealed record"), before "Entered by".
- **Screen.** The incident editor has an "Officers" card after "When and where": read mode lists them; edit mode stages a
  reporting officer (from those who may report), assisting officers from the agency, or an officer of another agency by
  name, agency and badge, sent whole with the save (`officers.ts`, `OfficersSection.tsx`). The incident list has an
  "Officer" column (the reporting officer; "Reporting officer" on the phone card), and its description column gives up
  room so the list fits a laptop and the deleted list a tablet.
- **Tests.** Domain: `IncidentOfficersTests`, `PersonnelBadgeTests`. Integration: `Organization/OfficersOfRecordTests`
  (creation, naming and replacing, the grant at own scope and on rebuild, who may not be named, D21, the choices,
  badges), `Review/IncidentReviewFlowTests.Officers` (approval and the queue, case intake, the freeze),
  `Printing/IncidentPrintOfficersTests`, `Restrictions/OfficerOfRecordRestrictionTests`, and the two partial indexes in
  `Postgres/PostgresBehaviorTests`.
  API: `OfficersOfRecordApiTests`. Web: `officers.test.ts`, `OfficersSection.test.tsx`, `IncidentScreen.officers.test.tsx` (the save sends what was staged), the person screen's badge tests.

## As built: PR 2

The owner was asked four more questions on 19 December 2026 (about 5:10 AM CST); with no answer by 5:25 AM CST the
recommendations stand under the project's rule, and the owner can change them:

1. **The transporting officer.** One per arrest, an agency user or an officer of another agency typed in, who may also be
   the arresting officer.
2. **What naming gives on an arrest.** The arresting officer is to the arrest what the reporting officer is to the report:
   the creator by default, replaced but never taken off once named, the grant, one of its authors. The transporting and
   assisting officers get no access (as assisting officers on a report).
3. **The citation's officer.** A new citation's officer name and badge are filled from the creating user's account and
   badge; title and unit stay typed; all of it stays editable; nothing is filled for an account with no name.
4. **The demo.** Accounts that cannot sign in for the officers the narratives name (Ofc. J. Ramirez #214, Ofc. M. Chen
   #231, Sgt. L. Thompson #108), named on the seeded reports and arrests; the seeded citations' typed officers match the
   reports they came from; arrest 10000 finalized so the served burglary warrant links to it, served by Ramirez.

As built:

- **Rules.** The roles are per record type (`OfficerOfRecordRoles.For`): a report's Reporting and Assisting, an arrest's
  Arresting, Transporting and Assisting; a role of the other record is refused (`officers.role`). `RecordOfficers`
  (domain; `IncidentOfficers` keeps its two calls for the report) applies the same rules to either: one answering officer
  (reporting or arresting), an agency user, required once named (`officers.arresting.required`); at most one
  transporting officer (`officers.transporting.one`), user or typed; each officer once in a part, and an assisting
  officer in no other part (`officers.repeated`; an arresting officer may also drive). A unique filtered index,
  `IX_OfficersOfRecord_OneArrestingOneTransporting` (owner and role, for the two), backs the one-of-each rule against
  two saves at once (migration `ArrestOfficersOfRecord`, an index only). Change notes and the print order the parts
  answering, transporting, assisting. `Arrest.NoteOfficersChanged` raises the same event (`OfficersChanged` audit row).
- **Writes.** `OfficersOfRecordWriter` (moved to `Modules.Records.Application/Officers/`) serves both records.
  `CreateArrestHandler` names the creator the arresting officer; `SaveArrestPageCommand.Officers` (the API's
  `UpdateArrestRequest.officers`; null leaves them) replaces the list under the arrest's lock and version. An arresting
  officer must hold `arrest.write` and, on a restricted arrest, already qualify for it (`officers.arresting.cannot-act`,
  D21). An arrest's juvenile flag follows its date, its arrestee (and the birth date in its snapshot) and its linked
  reports, so a save that changes any of those names no other user the arresting officer
  (`officers.arresting.date-changed`), whoever they are; nor does one that chooses another primary incident, linked already
  or not, so that the answer does not tell of a hidden one it keeps the arrest on (the 1.27 follow-up of 24 December). A first copy of the same arrestee (an older arrest with none)
  is no change when its birth date is the name's, which the rule reads already; that is asked only for a user who may
  read the name, so for anyone else a first copy with a birth date counts as a change. `GET /api/v1/arrests/officer-choices`
  (`GetArrestOfficerChoicesQuery`, `arrest.write`) lists the agency's people with `canReport` meaning "may be the
  arresting officer".
- **Access and review.** `RecordRestrictionStamper` keeps the `OfficerOfRecord` grant for each arrest's arresting
  officer as for a report's reporting officer (its audit row names the part: "arresting officer"). `ArrestReviewSupport`
  counts the arresting officer among the arrest's authors (no approving it, unless self-approval), the approval queue
  leaves those arrests out for them, and an arrest returned for changes is in its arresting officer's "Returned to me"
  queue. `ArrestReviewFreeze` already held the rows while the arrest waits.
- **Print and reads.** The arrest print's front page adds "Arresting officer" ("Not named" for an arrest from before),
  "Transporting officer" and "Assisting officers" (when any), before "Entered by". `ArrestDto.officers` on the arrest
  and the arrests list.
- **Citation.** `CreateCitationHandler` gives a new citation an officer profile with the creating user's account name and
  their badge in the agency (`OfficersOfRecordWriter.IssuingOfficerAsync`), none for an account with no name. A save
  replaces the profile as before (a PUT without `officerProfile` removes it), so the screen and an API client send it
  back as read.
- **Screens.** The incident's `OfficersSection` and `officers.ts` take the record's parts (`incidentOfficerParts`,
  `arrestOfficerParts`). The arrest editor has the "Officers" card after "Details" (arresting officer from those who may
  arrest; a transporting officer from the agency or typed, with "Take X off as transporting officer"; assisting
  officers), staged and sent with the arrest's save; the arrest list has an "Officer" column ("Arresting officer" on the
  phone card).
- **Demo.** `DemoOfficers` makes the three accounts (Officer role, no password, so nobody signs in as them) once, gives
  them their badges on a fresh seed, and names them on the seeded reports and arrests in a save of their own after the
  report's first save (which moves its date). Arrest 10000 (`carter-warrant`) is finalized and left open, so
  `DemoWarrants` links the served burglary warrant to it, served by "Ofc. J. Ramirez #214".
- **Tests.** Domain: `ArrestOfficersTests`. Integration: `Restrictions/ArrestOfficerOfRecordTests` (create, the page,
  grants, the list and audit row, who may arrest, the juvenile guard and each of its triggers, a first copy, D21, the
  rebuild of the grant, print, the citation default),
  `Review/IncidentReviewFlowTests.ArrestOfficers` (approval, queues, the freeze), the arrest at own scope in
  `Organization/OfficersOfRecordTests`, the index in `Postgres/PostgresBehaviorTests`. API: `OfficersOfRecordApiTests`.
  Demo: `DemoDatasetSeedTests`. Web: `officers.test.ts`, `OfficersSection.test.tsx`, `ArrestScreen.test.tsx`.

## Not in either PR

Report facts and "citations by officer" counting incidents and arrests by officer of record (roadmap 1.21's measures)
are follow-ups.
