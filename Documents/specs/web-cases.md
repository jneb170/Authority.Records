# Cases in the React app

The case screens in the React app at `/app/cases`, to parity with the classic case pages
(`Modules.Records.UI/Pages/Cases/CaseList.razor`, `CaseDetails.razor`,
`Components/CaseFilingsSection.razor`, `Components/CasePanel.razor`). Sprint track: Front end
(`Documents/sprint-2026-11.md`). Model and effort: Opus 5.5 `high`. These are screens over the cases
endpoints of API slice D (PR #352, `Modules.Records.UI/Api/CaseApiEndpoints.cs`) and add no permission,
audit or API change of their own. If a slice turns out to change who can see or do what on the server,
it stops and the conductor decides.

Read with `.claude/skills/frontend-conventions/SKILL.md`, `Documents/specs/frontend-shell.md` and the
`investigations-case-management` skill (status, disposition and clearance are three values; one
accountable person; nothing silently dropped). `web/src/features/arrests/` and
`web/src/features/incidents/` are the patterns.

## Progress

Keep this list current. A restarted session picks up from the first unchecked line. Since the sprint
pause (2026-11-27) `CLAUDE.md` and the `ship` skill apply again: each PR is checked locally (lint, type
check, unit tests, the affected e2e, the full front-end suite), opened as a draft, marked ready once the
three required checks are green on a head that contains current `master`, and merged by the conductor,
one at a time. The PRs come from one branch (`claude/sprint-web-cases`), each after the previous merged.

- [x] **PR a. This specification** (#356, merged), by itself. Attacked by a fresh agent (see
  [Review of this specification](#review-of-this-specification)).
- [x] **PR b. The queues and the case page (read)** (#378, merged). Reviewed by a fresh agent before the pause; its
  10 findings are fixed.
  - The queues: `/app/cases`, the tabs with their counts (the shared `Tabs`, `web/src/components/Tabs.tsx`),
    each queue's columns and badges, the search, paging, "My tasks", the supervisor's caseload, CSV export
    of the queue. Navigation entry to `to`, router line, Vitest, Playwright, axe crawl entries.
  - The case page: `/app/cases/$caseId` and `/app/cases/by-incident/$recordNumber`: summary, approval
    banner, solvability, tasks, activity log, report and supplements (read), the incident's arrests,
    filings with what each prosecutor has not received, history, the case report PDF. No case on an
    incident: the "no case" page, with **Open case** for a supervisor (the only write here).
  - A switched-off Cases module reads as "Page not found" until #370 (Incidents web) gives `requireRead`
    the module's key; passing `'cases'` is then a one-line follow-up.
- [x] **PR c. The case's steps and the work log** (#380, merged). Assign and reassign, return to the queue, change
  status, suspend and close in one step or by asking, approve, return and withdraw a request (naming the
  request, #352), reopen, screen in and out; log and strike activity; assign, change, complete and cancel
  tasks; record the solvability factors; write and edit supplements on the shared narratives card, which
  gains a per-narrative edit rule, its own add label and default title (`offersModify: false` from #361
  for the empty-list hint). Two independent reviews (the first found important issues); both rounds fixed.
- [x] **PR d. Filings** (#381, merged). Start and edit a draft (defendant, arrest, custody, office, charges with the
  shared `ChargePicker`, checklist), discard, file with the certification, disclose what was not sent,
  record the prosecutor's decision, the prosecutor's number, refile a returned filing, the packet. Two
  independent reviews (the first found important issues); both rounds fixed. Left for later: an Accepted
  decision cannot clear the prosecutor's number (the server keeps it when none is sent), and Edit and
  Refile still ask for `name.read`.
- [x] **Later: a stale step during a send** (from #380's reviews). If the case changes while a step is
  being sent and the send then fails with anything but a 409, the form can stay open on the old step or
  request (`CaseSteps.tsx`, the stale-read effect keyed on `[stale, pendingId]`). Fixed: the effect also runs
  when the send ends, and a 409 still keeps the form with the server's words.
- [x] **PR e. The case on the React incident screen**: `features/cases/IncidentCaseCard({ incident })`,
  gated on `case.read` inside it; the Incidents web session adds the one line in `IncidentScreen`'s
  "Record" aside. A card with the case's status, investigator and next due work, linking to the case
  page, **Open case** where the classic `CasePanel` offers it, and its screening line. Done 1 December on
  the owner's word (`IncidentCaseCard.tsx`, one line in `IncidentScreen`; the by-incident read, no new endpoint).
- [x] **Classic retirement B17: the exceptional clearance** (#681). The Close step offers "Cleared by exceptional
  means" (reason, date, the four conditions) and the reopened case says the incident is still cleared, as the classic
  page did; decision 5 is reversed for it. The classic case page (`/incidents/{n}/case`) is removed: its address
  redirects to `/app/cases/by-incident/{n}`, and the header's "Open in the classic view" link is gone.
- [ ] **Item finished.** `ARCHITECTURE.md`'s screen list, the conventions skill if a shared piece
  changed, the final report to the conductor.

No new slice starts after 2026-11-28 17:30 UTC; whatever is unchecked then is listed under
[Not in this item](#not-in-this-item) with its reason.

## Who it is for

From `Documents/personas.md` and the `investigations-case-management` skill:

- **Investigator.** Opens "My cases" and "My tasks" first; sees at once what is overdue, quiet or
  returned; logs work and writes supplements from the case page without taking the incident's lock;
  asks a supervisor to suspend or close.
- **Investigations supervisor.** Lands on their own cases if they hold any, else on "Awaiting approval",
  "To screen" or "Unassigned" (the classic default);
  screens new cases with the solvability score in view; assigns and reassigns with the caseload beside
  the list; approves or returns requests; reopens.
- **Small agency.** The reporting officer keeps the case (`CaseIntakeMode`), and where the agency allows
  it (`CaseClosureApproval` = `SelfApproval`) closes it in one step. The screen offers what the server's
  answer says applies; it never requires a second person the agency does not have.
- **Prosecutor liaison / investigator filing.** Starts a filing from an arrest, checks the packet
  checklist, files, and later sends what the prosecutor has not received.

## What the classic pages do

The inventory below was taken on 2026-11-27 from the files named at the top.

| Page | What it does |
|---|---|
| `/cases?queue=` | Tabs in this order, each with a count: My cases, My tasks, To screen, Awaiting approval, To file, Unassigned, All open, Overdue, No recent activity, Suspended, Closed. Default tab: My tasks if no cases of one's own but tasks; else My cases if any; else for a supervisor Awaiting approval, To screen or Unassigned, the first with cases; else All open. One search box (case number or summary). No paging (the whole queue, capped at 500). Columns per queue (below). CSV export (not on My tasks). For a supervisor, the "Open caseload" table |
| `/incidents/{n}/case` | Breadcrumb, "Case File", print. No case: "No case is open on this incident" and Open case (supervisor, not a Draft report). Summary card; approval banner; an action toolbar opening one inline form at a time; solvability; tasks; activity log; report and supplements; filings (`#filing`); history |
| Incident page | `CasePanel`: the case's status, investigator, last activity, due work, filing and approval lines, "Open case file", or Open case for a supervisor |

The classic page offers exceptional clearance since roadmap 1.2 PR 7a ("Cleared by exceptional means" with
the reason, date and four conditions in its close and request-closure dialogs). This item did not (see
[Not in this item](#not-in-this-item)); classic retirement B17 (#681) ported it to the React Close step and removed
the classic page (decision 5).

## The API (what the screens may call)

From #352 unless marked "master". Every route answers 404 for a case, task, entry or filing another
agency owns, and 403 `module-switched-off` when the agency has switched Cases off.

| Need | Endpoint | Server permission |
|---|---|---|
| A queue | `GET /cases?queue=&investigatorUserId=&page=&pageSize=`; with search text `POST /cases/search` (typed text never in a URL) | `case.read` |
| Tab counts | `GET /cases/counts` (`toFileInCustodyOverdue` null without `arrest.read`) | `case.read` |
| Caseload | `GET /cases/caseload` | `case.supervise` |
| Assignees | `GET /cases/assignees` (user, name, role) | `case.read` |
| My tasks | `GET /cases/my-tasks` (up to 500) | `case.read` |
| A case | `GET /cases/{id}`; `GET /incidents/by-number/{n}/case` (404: no case or not visible) | `case.read` |
| Open a case | `POST /incidents/{id}/case` (201 with the case, or `{ id }` only) | `case.supervise` |
| Steps | `POST /cases/{id}/assign`, `unassign`, `reopen`, `screen-in`, `screen-out`, `approve-closure`, `return-closure` (`case.supervise`); `status`, `suspend`, `request-suspension`, `close`, `request-closure`, `withdraw-closure-request`, `solvability` (`case.work`): each answers the case read back (200) or 204 | as named, plus the command's own rule (primary investigator, requester, separation of duties) |
| Activity | `POST /cases/{id}/activity` (201 `{ id }`), `POST /case-activities/{id}/strike` | `case.work` |
| Tasks | `POST /cases/{id}/tasks` (201), `PUT /case-tasks/{id}`, `POST /case-tasks/{id}/complete` (201, the entry it logged), `POST /case-tasks/{id}/cancel` | `case.work` |
| Filings | `GET /cases/{id}/filings` (filings, undisclosed items, the form's choices; `defendants` null without `name.read`, `arrests` null without `arrest.read`), `POST /cases/{id}/filings` (201), `PUT`/`DELETE /filings/{id}` (204), `POST /filings/{id}/file` and `disclose` (`{ disclosureNumber }`), `decision` and `case-number` (204), `packet` (JSON) | `case.work`; file, disclose and the packet build the packet, which also needs `case.read`, `name.read`, `location.read` and `records.read` (`FilingPacketBuilder`) |
| Case report | `POST /cases/{id}/report` (PDF; sections screening, activities, tasks, filings) — master | `records.print` + `case.read` |
| Queue export | `POST /cases/export` (`queue`, `investigatorUserId`, `search`; CSV, 500 rows) — master | `records.export` + `case.read` |
| Report and supplements | `GET`/`POST /incidents/{id}/narratives` (`asSupplement`), `/narratives/{id}` — master | `records.read` and `incident.read`; writing `records.write`, as the case's primary investigator or a supervisor, both with `case.work` (`IncidentNarrativeGuard`) |
| Supplement review | `GET /incidents/{id}/supplements/{narrativeId}/review`; `POST .../review/submit`, `withdraw`, `approve`, `return` (1.1 PR 6, the review as it now stands, or 204) — master | `incident.read`; submit and withdraw `records.write` (a writer or `case.supervise`; withdraw its creator or submitter); approve and return `incident.approve` and the reviewer scope, never an author (approve by a writer only where the agency allows self-approval) |
| The incident's arrests | `GET /incidents/{id}/arrests` — master | `arrest.read` + `incident.read` |
| Units | `GET /units` — master | signed in |
| The incident | `GET /incidents/by-number/{n}` (the "no case" page: its id, status, and whether it exists) — master | `incident.read` |
| Activity and task types | `GET /picklists/CaseActivityType`; labels of stored values `GET /picklist-items?ids=` — master | `picklist.read` |
| Charges for a filing | `GET /charges?q=&effectiveOn=` (`ChargePicker`) — master | `charge.read` |

Rules from the API the screens depend on:

- **Cases have no edit lock.** Every step is a command on the case; the case page has no Modify, no
  `useRecordLock` and no `LockBanner`. Supplements are narratives, edited under the narrative's own lock
  through the shared `NarrativesSection`, which brings its own lock handling.
- **Who may do what is the server's.** The DTO carries the facts (`primaryInvestigatorUserId`,
  `approval.selfApprovalAllowed`, the requester, the reporting officer, each task's assignee and
  assigner, each entry's author); the screen offers a step on the same rule the classic page uses
  (below), and a refusal (403, 409, 422) is shown in the server's words.
- **What a write answers, and what it makes stale.** The steps on `/cases/{id}/...` answer the case read
  back (200), which the screen puts in the cache (`setQueryData`); their 204 (a role that may act but not
  read cases) says the step was taken and shows no stale details. Creates answer 201 `{ id }`; task
  change and cancel, strike, filing save, discard, decision and case number answer 204; file and disclose
  answer `{ disclosureNumber }`. After any of these the screen reads the case again. Every write also
  invalidates the counts and the queues; one that adds to the log or the narratives also invalidates the
  filings (their "not yet disclosed" items), and a filing write also invalidates the case (its summary
  and the To file queue), as the classic page reloads both. A 409 `concurrency` (someone changed the case
  meanwhile) keeps the form and its values, says so, and reads the case again.
- **Times.** Instants come as UTC without a zone (`utcInstant`) and are shown in the agency's zone and
  clock (`formatInstant`). Due dates and `today` are agency dates (`2026-11-30`), shown as dates, never
  converted. "Done on" is entered as the agency's wall-clock time with `resolveLocal` and the agency's
  clock-change settings, and sent with `toOffsetIso`.
- **Withheld, never none.** `incidentHasLinkedArrest`, `toFileInCustodyOverdue`, `isInCustodyFilingOverdue`,
  `unfiledArrestAtUtc`, `filingInCustodySinceUtc`, `daysInCustodyUnfiled`, `solvability.suggested`, the
  filing form's `defendants` and `arrests` are null for a reader who cannot read their type: the screen
  then shows nothing for them (no "0", no "none", no empty list), and a filing with `namesHiddenArrest`
  says it names an arrest the user cannot read and offers no change. A To file row whose only reason is
  withheld (an unfiled arrest, for a reader without `arrest.read`) says "To file" and nothing more.
- **The demo quota.** Any write may answer 429 `demo-limit` (the quota on the rate-limited commands,
  the size cap on every write); shown as the server words it, the form kept.

## The screens

### Queues, `/app/cases`

- **Route and URL.** `/app/cases?queue=mine|tasks|screening|approvals|filing|unassigned|open|overdue|stalled|suspended|closed&page=&pageSize=`,
  Zod with fallbacks (`listSearch.ts`). Queue keys map to `CaseQueue` numbers in one table. The search
  text is **not** in the URL (the API keeps it out of URLs on purpose): it lives in the screen's state
  and goes in the `POST /cases/search` body; Back restores the queue and page but not the text.
- **Tabs** in the classic order, as a React Aria `Tabs` list with `keyboardActivation="manual"` (arrow
  keys move between tabs, Enter or Space opens one, so arrowing does not fetch a queue per key), each with
  its count from `/cases/counts`. A count that matters (Unassigned, To screen, Awaiting approval, Overdue, and
  My tasks or To file when something is overdue) carries a text badge, not colour alone ("3 overdue").
  To file's in-custody alert shows only when `toFileInCustodyOverdue` is a number.
- **Default tab** when the URL names none, exactly the classic rule (`CaseList.razor`): My tasks when the
  user has no cases but has tasks; else My cases when they have any; else, for `case.supervise`, Awaiting
  approval when it has requests, else To screen when it has cases, else Unassigned; else All open. The default is not written into the URL until
  the user picks a tab, so a reload chooses again from fresh counts.
- **Each queue** has the classic one-line description (Overdue and No recent activity name the agency's
  `supplementIntervalDays` and `stalledAfterDays` from the counts) and the classic empty message.
- **Columns** (`DataTable`, rows linking to `/app/cases/$caseId`; at phone width cards with labelled
  values):
  - *Default* (My cases, Unassigned, All open, Overdue, No recent activity, Suspended, Closed): case
    (incident number, with badges "Overdue", "Awaiting approval", "Returned"), summary, status (with the
    disposition's label), investigator ("Unassigned" as text, unit), age or "Ended" (date), in status
    (No recent activity: "Quiet for"; Overdue: task due and supplement due dates), last activity.
  - *To screen:* case, summary, offense (top charge, "Felony" or its level, "No charge linked"),
    solvability ("N factors" or "N points" when weighted, "Below threshold" with its explanation as text,
    the factor labels, "Not recorded"), waiting (days).
  - *Awaiting approval:* case, summary, asked for (Suspend or Close and the reason or disposition), asked
    by (and "Investigator: X" when different; "You asked" when it is the user's own), waiting (days); a
    request that carries an exceptional clearance shows its code's label and date.
  - *To file:* case (links to the case page's filings section), summary, to file ("Draft filing",
    "Returned: refile", "Arrest not filed", "N with the prosecutor"), custody ("In custody N days", marked
    past the deadline in text when `isInCustodyFilingOverdue`; else "Arrested N ago" from
    `unfiledArrestAtUtc`; nothing when those are null), investigator.
  - *My tasks* (`/cases/my-tasks`, not paged, up to 500): due (date, "N days overdue"), task (type and
    instructions), case, summary, investigator. The search filters these rows on screen, as the classic
    tab does, since the list is already loaded.
  - The classic row buttons (Assign, Screen, Review, Open) are not repeated: the row is the link, and the
    step is on the case page (decision 3).
- **Search** ("Case number or summary", at most 200 characters, `GetCasesPageQueryValidator`) applies on Search
  or Enter; Clear puts focus back in the form (the incident list's `formKey` rule).
- **Paging** with `Pager` (25, 50, 100, 200; default 50), `keepPreviousData`.
- **Export** (`DownloadButtons`, `records.export`): the current queue and search as CSV, not on My
  tasks (the server has no task export).
- **Caseload** (`case.supervise`): a "Open caseload" table below the list from `/cases/caseload`: person,
  active, pending, quiet, overdue, oldest. Its empty text is the classic one.

### Case page, `/app/cases/$caseId`

`/app/cases/by-incident/$recordNumber` reads the incident (`GET /incidents/by-number/{n}`; its 404 is
"Page not found", as the classic page) and then its case (`GET /incidents/by-number/{n}/case`), and
replaces itself with the id route, so a link from an incident number or the classic page opens directly.
An incident with no case is the "no case" page: "No case is open on Incident {n}", and for
`case.supervise` **Open case** unless the report is a Draft ("A case opens when the incident report is
opened"). This route and the report section need `incident.read`; without it the route is "Page not
found" and the case page leaves out the report and supplements. A 404 on the id route is "Page not
found".

Page order, as the classic page, but for roadmap 4.13 PR 2 ([as built](4.13-record-screens.md#as-built-pr-2)): the header
also says who, what, when and where, and the approval banner and the still-cleared warning (3) stand in it, above those four
and the summary card:

1. **Header:** "Case {incident number}", the status badge (text), "Awaiting approval", the incident's
   summary, the link "Incident {n}" (the React incident screen), and **Print** (`DownloadButtons`, the case report).
   The "Open in the classic view" link went with the classic page (classic retirement B17), whose address now
   redirects to `/app/cases/by-incident/{n}`.
2. **Summary card:** status and days in it; primary investigator and since; unit; screening (waiting,
   screened in or out with when and by whom, assigned without screening); opened; last activity (and
   "No recent activity in N days" when stalled); open tasks (next due or overdue since); progress
   supplement due (only when the agency requires them: "every N days"); disposition or suspension reason
   and its explanation. On a case closed "Cleared by arrest", the classic note that the disposition is
   the agency's record and does not report a NIBRS clearance.
3. **Approval banner:** the waiting request (who asked to suspend or close, what, when, why, and an
   exceptional clearance's code label and date when it carries one) or the returned one (who returned it,
   the note). Where the user is a supervisor who may not approve this one,
   the classic sentence why ("You work this case, so another supervisor approves it." / "You asked for
   this, so another supervisor approves it."), and for a request that clears the incident, to a supervisor
   without `incident.clear`: "Approving it needs the clearance permission, which your role does not hold." (B17).
   Between the summary and the banner, on a case that is open again while its incident is still cleared
   exceptionally (`incidentClearance`), the classic warning: reopening does not remove the clearance; it is removed
   in the incident's NIBRS section (a link for a holder of `incident.clear`), or no longer can be on a voided,
   deleted or archived incident (B17).
4. **Steps** (PR 4; read-only before): a toolbar of the steps the user may take now, each opening one
   form at a time in place, with Cancel. See [Steps](#steps-pr-4).
5. **Solvability:** score of the maximum ("points" when weighted), the threshold line when the agency has
   one, recorded when and by whom, each factor as present or absent (text), earlier answers in a
   disclosure. PR 5 adds Record or Change.
6. **Tasks:** open tasks by due date ("Overdue N days", "Due today" as text), each with type,
   instructions, assignee, assigned by and when; done and cancelled tasks in a disclosure. PR 5 adds the
   actions.
7. **Activity log:** newest performed first: type, done on, by, logged on when different, summary, the
   supplement it links to; struck entries kept and marked "Struck" with who, when and why. PR 5 adds Log
   and Strike.
8. **Report and supplements** (with `incident.read` and `records.read`): the incident's narratives on the
   shared `NarrativesSection` (noun "report"), read-only in PR 3; in PR 5 the case's primary investigator
   or a supervisor (with `case.work` and `records.write`) adds a supplement ("Write supplement", default
   title "Follow-up supplement", sent with `asSupplement`) while the case is not Closed and the report is
   Open or Closed; deleting stays on the incident. Each supplement the agency reviews (`supplementReviewStatus`
   other than `NotRequired`; 1.1 PR 6b, `SupplementReview.tsx`) carries its review under its text, as the
   incident editor's review slot shows the report's: its state; when it was submitted, approved (and whether by
   its author) or returned, with the comments to fix where the read returns them; Submit, Approve, Return (asking
   for the comments) and Withdraw as the read allows; the reason Approve or Submit is withheld; and the history.
   While a supplement waits for review or once it is approved, the card offers no Edit or Delete on it.
9. **Arrests on the incident** (only with `arrest.read`): number, arrestee, arrested at, linking to the
   React arrest screen. The classic page shows none; it is here because "the link back to the incident and
   its arrests" is what an investigator follows first and the filing form needs them.
10. **Filings** (`id="filing"`): each filing with its status, defendant, office, custody (in-custody days,
    past the deadline in text), arrest, refiles / refiled by, prosecutor's number, charges and the
    charges as accepted when they differ, filed or started by, decision with its reason and note,
    checklist progress, the disclosures sent, and "Not yet disclosed (N)" with "changed since disclosure
    N" per item. PR 6 adds the actions.
11. **History:** newest first: kind, title, detail, reason, when, by.

`document.title` is "Case {incident number} — Authority Records". The page waits for the agency
settings (zone, clock) and shows their error if they cannot be read.

### Steps (PR 4)

Each step is offered on the classic page's rule (CaseDetails.razor, 2026-11-27), computed in one tested
function (`caseActions.ts`) from the session's permissions and the case: *supervisor* = `case.supervise`;
*primary* = the user is the primary investigator; *working* = Active or one of the Pending statuses;
*ask* = primary and the agency does not allow self-approval (`approval.selfApprovalAllowed` false),
whether or not the user is also a supervisor. Every step on a `case.work` route also needs `case.work`
(an agency may take it from a role), every step on a `case.supervise` route `case.supervise`.

| Step | Offered when | Asks for | Route |
|---|---|---|---|
| Approve suspension / closure | supervisor, a request waits, and (self-approval allowed, or the user is neither the primary investigator nor the requester); for a request carrying an exceptional clearance, also `incident.clear` | note (optional); the open-tasks and open-filings warnings | `approve-closure` |
| Return request | supervisor, a request waits, the user is not its requester | what still has to be done (required) | `return-closure` |
| Withdraw request | a request waits, and the user asked or is primary | — (confirm) | `withdraw-closure-request` |
| Screen in | supervisor, awaiting screening | investigator (optional, with open-case counts from the caseload), unit, note | `screen-in` |
| Don't assign (screen out) | supervisor, awaiting screening | why not (decline reason, required), victim told (method or "Not yet"), explanation (required); warnings for a felony, factors present, open tasks | `screen-out` |
| Assign / Reassign | supervisor, not Suspended or Closed, not awaiting screening | investigator (required, each with their open-case count from the caseload), unit, note | `assign` |
| Change status | working, supervisor or primary | new status (the working statuses but the current), note | `status` |
| Return to queue | supervisor, working | reason (required) | `unassign` |
| Suspend / Ask to suspend | no request waiting, working, supervisor or primary; "Ask" when *ask* | suspension reason, explanation (both required); open-tasks and open-filings warnings; prefilled from a returned request | `suspend` or `request-suspension` |
| Close case / Ask to close | no request waiting, not Closed, supervisor or primary; "Ask" when *ask* | disposition (the closing ones but "closed at intake"; "Cleared by arrest" only when `incidentHasLinkedArrest` is true; "Cleared by exceptional means" as decision 5 says), explanation; open-tasks and open-filings warnings | `close` or `request-closure`; `request-closure` also for "Cleared by exceptional means" chosen without `incident.clear` |
| Reopen | supervisor, Suspended or Closed | reason (required) | `reopen` |
| Open case | supervisor, no case, report not a Draft | — | `POST /incidents/{id}/case` |

A supervisor who is also the primary investigator asks, as on the classic page, unless the agency allows
self-approval (the domain refuses the one-step form with `case.approve.own-case`). Approve and Return
send the id of the request on screen (`requestId`, #352 after gap 5): when another request is waiting
now, the server refuses with 409 `concurrency`, and the screen keeps the form, says so in the server's
words and reads the case again. The open-filings warning names the drafts and filings awaiting a decision, which
block suspending and closing (`case.open-filings`). Forms use
`FormTextField` and `SelectField`, the error summary, server errors on their fields (`serverFields`), and
the unsaved-changes guard while a form has input.

### Work log (PR 5)

- **Log activity** (case not Closed; supervisor or primary): type (`CaseActivityType`, required), done on
  (agency wall-clock, required, not in the future), the supplement it records (optional, the incident's
  narratives), summary (required, `CaseActivity.MaxSummaryLength`).
- **Strike** an entry (not struck; supervisor or its author): reason (required, 1000).
- **Assign task** (not Suspended or Closed; supervisor or primary): type, for (assignee, default the
  primary investigator, else the user), due by (agency date, not before `today`, default `today` + 7),
  what to do (required, `CaseTask.MaxInstructionsLength`).
- **Done** (open; supervisor, primary or its assignee): done on, supplement, what was done → the entry it
  logs; **Change** and **Cancel task** (open; supervisor, primary or whoever assigned it): assignee and due
  date; reason.
- **Record / Change factors** (case not Closed; supervisor, primary or the reporting officer): the ten
  factors with label and hint (and points when weighted), prefilled from the current answer or the
  report's suggestion (with the reasons), the running score.
- **Supplements** as above on `NarrativesSection`: the owner's `add` posts with `asSupplement: true`;
  `isEditing` is "may write a supplement now"; `onActivity` does nothing (no case lock). The section
  today offers Edit on every narrative and Delete wherever `mayDelete`, and a "Press Modify" hint; the
  classic page lets a user edit only their own narratives (on a Closed report only their own
  supplements) and never deletes there. So PR 5 first adds to the shared section a per-narrative
  `canEdit(narrative)`, an `addLabel` and `defaultTitle`, and a hint for owners with no Modify, with
  `mayDelete: false` from the case page; the other owners keep today's behaviour by default.

### Filings (PR 6)

- **Start a filing** (supervisor or primary; `canStartFiling`; at least one office, else the classic
  message pointing to the Prosecutor Office picklist): defendant (from `defendants`, the likely one
  first, with their arrest and its charges, in custody, and the office when there is only one), arrest
  (only when `arrests` is not null, and only the chosen defendant's or no one's; choosing one sets the
  defendant, and its charges when none is listed yet; choosing another defendant clears an arrest of
  someone else), custody now, prosecutor's office, charges (`ChargePicker` with `effectiveOn` = the
  offense's date in the agency's zone, never the UTC date, as the server resolves the charges and the
  classic page converts it; counts 1 to `CaseFiling.MaxCounts`). **Edit** a draft adds the checklist (answer and note per item).
- **File, Disclose and the packet** are offered only with `case.read`, `name.read`, `location.read` and
  `records.read` besides `case.work`, which building the packet needs.
- **File with prosecutor:** sent by (method), the prosecutor's intake number (optional), the
  certification checkbox, and the unanswered-checklist warning (a block when `checklistBlocks`). The
  certification wording comes from the server (gap 2); until it does, the screen's sentence cites no
  statute, so no agency outside Texas sees a Texas one.
- **Disclose to prosecutor** (something not yet disclosed): the certification only; answers the
  disclosure number.
- **Record decision** (filed): accepted (prosecutor's number, charges as accepted), returned (what the
  prosecutor asked for, optional task with type and due date), declined (reason).
- **Prosecutor's number** (filed or accepted), **Discard** (draft, confirm), **Refile** (returned, not
  refiled).
- **Packet:** each disclosure sent, and a draft's preview, as a PDF: a download button that posts to
  `POST /api/v1/filings/{id}/packet/pdf` (with `disclosureNumber`, or without it for the preview), each one
  logged on the filing (gap 3, done).
- A filing with `namesHiddenArrest` shows the classic sentence and no action.
- **A defendant the user may not see by name** (`nameWithheld`, roadmap 1.27; `filingDefendants.ts`) is shown by the pseudonym. The form offers them by
  their arrest, which then goes with them, or as the filing's own defendant, and sends `defendantNameId: null`. On a draft against them nobody else
  is offered, and the form says why. On a refiling only the returned filing's own arrest goes with them:
  another protected person's arrest names that person. Who may see the name sees the pseudonym beside it, there and on the case's arrests.

### Module switched off

Cases can be switched off for an agency. `requireRead(user, Permissions.caseRead)` guards every route;
when `/auth/me`'s `switchedOffModules` lists `cases`, the not-found page says "Cases is switched off for
this agency" (and what it depends on, when it says). That is a change to the shared `requireRead` and
`NotFoundScreen` (`web/src/layout/`): it takes the module's key and reads the session. The Incidents web
session is told before it lands; other areas can then pass their key on their own line. A 403
`module-switched-off` from any read (the module switched off mid-session) is a `ProblemMessage` in the
server's words.

## Decisions taken

1. **Routes use the case's id** (`/app/cases/$caseId`), as the API addresses a case, with
   `/app/cases/by-incident/$recordNumber` redirecting to it for links that carry an incident number.
2. **The search text stays out of the URL**, because the API keeps typed text out of URLs; the queue and
   page are in it.
3. **No row buttons in the queues.** The classic Assign, Screen and Review buttons only open the case
   page, so the row link does it; the step is taken there, with the case in view.
4. **Fixed code lists are mirrored in one file until the API offers them** (gap 1): dispositions,
   suspension reasons, screening decline reasons, victim notification methods, the ten solvability factors
   with labels and hints, status labels, custody statuses, filing methods, decisions, filing decline
   reasons, checklist answers. `caseCodes.ts` names the C# source of each (`CaseDispositions`,
   `CaseScreening`, `SolvabilityFactors`, `CaseFilings`), shows an unknown code as itself, and is deleted
   when the endpoint lands. Picklists (activity types, offices, checklist items) and units come from the
   API already.
5. **No exceptional clearance on close.** The classic page offers it since roadmap 1.2 PR 7a, but it is a
   NIBRS clearance with conditions and `incident.clear`, so the React close dialog gets it with the NIBRS
   track's React screen work, not with parity. A request that already carries one (sent through the API) is shown
   with its code and date, and approved only by a holder of `incident.clear`, as the server requires.
   **Reversed by classic retirement B17** (#681; the owner's answer to the plan's question 3, port first): the Close
   step offers "Cleared by exceptional means" on the classic page's rule (`CaseClosureChoices.For`, now
   `offersExceptionalClearance` in `caseActions.ts`): on an incident the page read whose clearance may still change
   (not voided, deleted or archived), to a holder of `incident.clear` and to the primary investigator, never to a
   reader for whom the incident is hidden. It asks the reason (DE 4), the date (DE 5, not after the agency's today)
   and the four conditions, from `GET /nibrs/code-lists`, and is sent as a request whenever the user may not clear
   the incident (`closureAsks`).
6. **The arrests card is added** to the case page (with `arrest.read`) although the classic page has
   none; the investigator's first link out is to the arrest, and the filing form already lists them.
7. **Default tab not written to the URL**, so a reload picks again from fresh counts, as the classic page.

## API gaps

Sent to the API session (session_01NCKqUjFmwigY47FNFP6sEE) on 2026-11-27. The screen works around each as
written until the endpoint is on `master`.

1. **The fixed code lists of cases and filings** (decision 4): a `GET /cases/choices` (or the same in
   `GET /cases/{id}/filings`) with code, label, and for factors the hint; or a `dispositionLabel` beside
   `CaseListItemDto.disposition`, which is a code (the history entries already come as text).
2. **The filing certification statement** for the agency's state: the sentence with `FilingStatementStatute`
   and `DisclosureLaw(...)` that the classic page shows beside the checkbox
   (`AgencyStateProfile.FilingStatementStatute`, `CaseFilingDisclosureLaw`), e.g. a
   `certificationStatement` on `CaseFilingsDto`. Until then the checkbox cites no statute.
3. **The filing packet as a PDF under `/api/v1`** (the Data track's, 1.7, as every print): done.
   `POST /filings/{id}/packet/pdf` sends the export command the classic Razor page sends and answers its PDF;
   the Filings section's packet buttons use it.
4. **The allowed steps on `CaseDetailDto`** (nice to have): the screen mirrors the classic page's rules in
   `caseActions.ts`; the server's own list would remove the copy, as API PR 9 does for arrests.
5. **Approve and return name the request**: done in #352 (`requestId` on `approve-closure` and
   `return-closure`, 409 `concurrency` when another request is waiting now).

## Accessibility and keyboard

As the conventions: one `PageHeader` whose `h1` takes focus after navigation; the tabs a React Aria
`Tabs` with each count in its accessible name ("Overdue, 3"); the queue a labelled `DataTable`, the pager
a labelled `nav`; statuses, badges, overdue and in-custody marks always carry text; each step's form takes
focus on its first field when opened (`claimFocus`), Cancel returns it to the step's button, a success
message is a polite status that takes focus, and a refusal is an alert. Confirmations (withdraw, discard)
are `ConfirmDialog`s with the safe choice focused. Keyboard only throughout; no case hotkeys beyond the
shell's (no Modify or Save: there is no lock). The axe crawl covers the queues (each tab with rows, an
empty tab), the case page (an active case with tasks and filings, a screened-out case, a pending request)
and each step's open form, at desktop and phone width, light and dark.

## Testing

- **Vitest** beside each screen: the queue URL schema and its fallbacks; the default-tab rule; the column
  sets per queue; withheld values (null) rendered as nothing; `caseActions.ts` for every row of the steps
  table (each rule a case that fails without it); the forms' mapping to the request bodies (`satisfies`
  the generated types), the "done on" time in the agency zone near a clock change; the filing form's
  arrest-sets-defendant rule; an axe check of each section.
- **Playwright** (`web/e2e/cases.spec.ts`, importing `test` and `expect` from `./test`). Visitors are
  Supervisors who can hold cases. **No test changes a seeded case**: the demo seeds one waiting request
  and three cases to screen, which a first run would use up, so a retry (`retries: 1`) or a second local
  run would fail. Each test that writes creates its own incident (with `ReportApprovalRequired=None` set
  for the agency through `setAgencySetting`, put back after) and opens it, so its case is new, and no test
  asserts an exact count (other specs open incidents too). Read tests open the seeded queues and cases
  without changing them. Flows: the queues, tabs and search, opening a case; screen in to a unit and to
  oneself; log an activity and see it; assign and complete a task; visitor A asks to close, visitor B (a
  second `signInAsVisitor` context) returns it, A asks again, B approves; start a filing from an arrest on
  the test's own incident and file it.
- **axe crawl:** `/app/cases` entries in `scripts/demo-browser/a11y.js`, as above.

## Not in this item

- Exceptional clearance (decision 5): built by classic retirement B17 (#681), not by this item.
- Bulk reassignment, assisting investigators, restricted cases, notifications: not built on the server.
- Removing the classic case pages, and any change to them: the case list went in classic retirement A2, the case page
  in B17.
- Any `/api/v1` change: gaps go to the API session.

## Review of this specification

A fresh agent attacked this specification on 2026-11-27 against the classic pages, the #352 branch and
the rule book. All 17 findings were accepted and folded in:

1. A supervisor who is the primary investigator asks unless self-approval is allowed (the earlier text
   said the opposite of the classic page and the domain).
2. The e2e plan used up seeded cases (one waiting request) and assumed a visitor cannot hold cases; each
   writing test now makes its own incident and case, and two visitors play investigator and supervisor.
3. Approve and return carry no request id or version: the screen re-reads before sending, and gap 5.
4. A request may carry an exceptional clearance: shown, and Approve needs `incident.clear`.
5. Every `case.work` step needs `case.work`.
6. `NarrativesSection` cannot yet edit only one's own narratives or hide delete: a shared change in PR 5;
   supplements need `records.write` and are allowed on a Suspended case.
7. The charge picker's date is the offense's local date, not its UTC date.
8. Not every write answers the case: which answer what, and what each makes stale.
9. File, disclose and the packet need the packet builder's permissions.
10. PR 2's rows link to the classic case page until PR 3.
11. The default tab copies the classic rule exactly.
12. The "no case" page reads the incident first; an unknown incident is "Page not found".
13. Any write may answer 429.
14. Three more arrest facts are withheld; the "Arrested N ago" cell.
15. Return is refused only to the requester.
16. Tabs use manual activation.
17. Classic details carried over: warnings on close and approve, the open-filings block, open-case
    counts on assign, the incident card's screening line, the "own request" marker.

## Notes

- Inventory of the classic pages: 2026-11-27, `Modules.Records.UI/Pages/Cases/`,
  `Components/CaseFilingsSection.razor`, `Components/CasePanel.razor`.
- The API: PR #352 (`Modules.Records.UI/Api/CaseApiEndpoints.cs`, `Modules.Records.UI.Tests/Api/CaseApiTests.cs`).
- The domain: `.claude/skills/investigations-case-management/references/authority-records-design.md`, "What is built".
