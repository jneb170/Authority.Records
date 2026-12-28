# Home in React (`/app/`)

The React app's home page, over the routes `/api/v1` already has, and one added for it: `GET /api/v1/me/recent-work`
(PR 3), the user's own recent work.

**Decision (29 November 2026):** the classic home page's three agency-wide sections (the counts, recent activity and
the activity map) were **not** brought to React home. A specialist review found that home should show the work waiting
for the person signed in, and that agency counts need defined measures and the map needs care with locations. In the
agency feed's place is "My recent work": the signed-in user's own drafts and recently changed records, never a
colleague's (PR 3, below).

**Changed (27 December 2026):** the reports framework (roadmap 1.21) since gave the counts defined measures, counted
over the records the reader may open, so the agency's numbers are back on home, read from it and nothing else; and the
page is put in the order of the reader's own work, and since later that day shows the work of the reader's job, not
everything their permissions open ("The page by the person's job", below). The activity feed and
the map stay off home: the map is on the Analytics page.

## Who sees it

- `/app/` is the home page for a role the menu offers Home to: `records.read`, as the classic NavMenu. The menu's
  Home entry opens it.
- A role without `records.read` still lands on the first screen it can read, and one that can read none gets the
  page pointing to the menu, whose entries open the classic pages it works on (`layout/areas.ts`, `landingEntry`;
  until classic retirement A1b it linked to the classic home). A holder of `super.jurisdictions` that can read none
  goes to `/super/jurisdictions` instead, as the site's root sends it (`homeBeforeLoad`; rulings of 11 December, about
  07:06 UTC, in `Documents/rulings/classic-retirement.md`).
- A record type the user cannot read (its read permission missing, or its module switched off, #370) is not shown at
  all: no tile, no count, no review queue, and none of its routes is asked. The session's permissions already leave out
  a switched-off module's.

## What it shows

The review tables this table names (rows three to six and "Sent back by Records") are since 27 December lists a card of
"Waiting for you" opens, not a section of their own ("The review tables are off the page", below).

| Classic home | React home | Route |
| --- | --- | --- |
| Welcome line with the display name and the agency's date | The same | the session, `GET /agency/settings` |
| The counts: new incidents, arrests and citations of the past 7 days, "N open in total", "N issued need correction" | Dropped on 29 November; since 27 December **The agency's numbers** (below), the reports' own measures | `GET /analytics/summary`, `POST /reports/standard/offenses-by-period-and-area/run` |
| A tile per area (incidents, arrests, citations, names) with View all and New | Until 27 December the same. Now **Start** (below): a small button for each record the person may write, and Search; the lists are in the menu | the React routes |
| Report review queues: awaiting my review, supplements awaiting my review, returned to me (10 rows each, with the total) | The same, each only for a role its route admits (incident.approve, incident.write), the section only when one holds a report. Supplements were added in classic retirement A1b, when the classic home went: each opened its case, where it is decided; since post-MVP item 3 each opens its report, whose narratives carry the supplement's review (a supplement written on the incident may be on a report with no case) | `GET /incidents/reviews/awaiting`, `GET /incidents/reviews/supplements/awaiting`, `GET /incidents/reviews/returned` |
| (none) | **Arrest reports awaiting my review** (roadmap 1.1 PR 7), for `arrest.approve` only, in the same section (10 rows, with the total), each linked to its arrest. Empty unless the agency reviews arrest reports. **Arrest reports returned to me** (#499), for `arrest.write`, in the same section: what to fix, who returned it and when, each linked to its arrest (the server gives each row's comments only to the author it was returned to) | `GET /arrests/reviews/awaiting`, `GET /arrests/reviews/returned` |
| (none) | **My supplements to finish** (post-MVP item 3 PR 2, `Documents/specs/supplements-from-the-incident.md`), for `records.write` with `incident.read`, in the same section (10 rows, with the total): the supplements the user wrote that are not submitted, and those returned to them (as writer, or as the submitter of the returned round while they may still submit it) with what to fix, oldest first, each linked to its report, whose narratives carry the supplement's review. Only a supplement written while the agency reviewed supplements is ever owed (it stays owed if the agency stops: it may still be submitted) | `GET /incidents/reviews/supplements/to-finish` |
| (none) | **Requests to reopen** (roadmap 1.1 PR 8), for `incident.reopen` with `incident.read`, in the same section (10 rows, with the total): closed reports someone who wrote them asked to have reopened, oldest first, with the reason, each linked to its report, where the decider approves or declines | `GET /incidents/reopen-requests/awaiting` |
| Recent activity (the user's last 20 records, else the agency's) | Dropped by decision; in its place **My recent work**: only the user's own drafts, the reports returned to them and the records they created or changed, never the agency's (below) | `GET /me/recent-work` |
| Activity map with its window and layer filters, and "mapped events" | Dropped by decision (the map goes to a future analytics page) | none |
| (none) | **Sent back by Records** (post-MVP item 14, [records-review.md](records-review.md)), for `incident.write` with `incident.read` and only while the agency has Records check approved reports, in the same section (10 rows, with the total): approved reports Records sent back to their officer, with what to correct, who sent each back and when, each linked to its report | `GET /incidents/records-check/sent-back` |
| (none) | The case counts, for `case.read` with `incident.read`: since 27 December cards of **Waiting for you** (below), where until then they were a "Work waiting" block of their own. The user's own counts (your cases, your open tasks with how many are overdue, your requests returned) and, only for `case.supervise`, the agency queues a supervisor works (awaiting approval, to screen, unassigned, overdue, to file, no recent activity) on one card, each a link to its Cases tab, a zero left out. No task rows: `GET /cases/my-tasks` is audited as a list naming up to 500 cases, which home would log as viewed though it shows a few | `GET /cases/counts` (the Cases screens' own query; a reference read that names no records) |

No count is taken from the record lists, though `GET /incidents?Status=Open` and
`GET /citations?IsIssued=true&NeedsCorrection=true` total the same as the classic open and needing-correction counts.
A list read is audited as a list (`AuditKind.List`) and names every record on its page, so a count read that way would
log, on every home page load, that the user listed records they never saw; the classic page's
`GetDashboardCountsQuery` was a reference read that named none (removed with the classic home in classic retirement A1b).
What home counts, it counts in one of three ways, each of which keeps the audit trail true: a reference read that
names no record (the case counts, the incoming count), a report run (the agency's numbers, audited as a Report naming
none), or a queue's own list read at one row, with that row shown on the card ("Waiting for you").

The review queues are read again each time the page is shown, so Back from a report just approved, returned or
resubmitted does not list it still.

## The page by the person's job (27 December 2026)

Home opens on the work, without a click: what is waiting for this person, and no more. **Permission says what a person
may do; home shows what their job is.** The page of the morning (the heading above was "The page by what the person may
do") showed a card for every queue a permission let the person read, and a role is given wide permissions for coverage:
the standard Supervisor role holds `nibrs.report`, `name.merge`, `release.read` and `interface.review` so a night
sergeant can cover the records desk, and a patrol supervisor's page filled with the records unit's work. The owner asked
the same day for pages that are not cluttered, give quick access, and are one place to check the common work of a job.

**Kinds of work** (`layout.ts`). Each card of "Waiting for you" belongs to one:

| Kind | Its cards | Whose job (the permission that acts) | Who may open it (offered at the foot) |
| --- | --- | --- | --- |
| Review | Arrest reports, reports and supplements, field contacts to review; requests to reopen; the calls that need a report and nobody has taken | `incident.approve`, `arrest.approve`, `fieldcontact.review` | those, and `incident.reopen` |
| Case queues | Cases to screen, with no investigator, requests to approve; cases to watch | `case.supervise` | the same |
| Records queues | Reports for Records to check, incoming data, NIBRS reports to fix, possible duplicate names, records requests, cases ready to file | `nibrs.submit`, `release.prepare`, `incident.records-check` | `nibrs.report`, `name.merge`, `release.read`, `interface.review`, `incident.records-check` |
| The person's own | What was returned to them, their drafts and supplements to finish, their calls, their cases and tasks | always shown | |

**Five settings** say what a page shows, each for the agency, a role or a person (`SettingsCatalog`, area Display, layers
Agency, Role and User; the ordinary layer rules of roadmap 3.11 resolve them: the person's own, then the highest-ranked
role's stored value, the agency's, the default):

| Setting | Values | Default |
| --- | --- | --- |
| `HomeReviewWork`, `HomeCaseQueues`, `HomeRecordsWork` | Automatic, Shown, Not shown (`Hidden`) | Automatic |
| `HomeNewButtons` | Automatic, First on the page, Under what is waiting (`Lower`), Not shown | Automatic |
| `HomeNumbers` | Automatic, In full, Three counts (`Brief`), Not shown | Automatic |

The server only stores them. The web app reads the person's values with `GET /me/settings` and arranges the page; the
page waits for that read before it shows anything a setting decides, so no queue is read and then taken away, and where
the read fails the page of the person's roles shows. An agency sets them on Agency settings and on Settings by role (a
small agency whose sergeant does the records work sets "Home page: records queues" to Shown on its Supervisor role
once); a person sets their own in "Home page" on My settings (`mySettings/HomeSection.tsx`), which offers a choice only
for work they may open, buttons they may use and numbers they may run, and says what their roles and agency give them.

**Automatic** goes by the roles the person holds. A standard role has the page the product ships for that job
(`standardRoles`):

| Role | Kinds of work | New buttons | Numbers |
| --- | --- | --- | --- |
| Officer | own | first | none |
| Supervisor | review | under what is waiting | three counts |
| Investigator | own (their cases) | none | none |
| Investigations supervisor | case queues | none | three counts |
| Records, Records supervisor | records queues | none | none |
| Command, Analyst | none | none | in full |
| Admin, Dispatcher, Evidence technician, Custodian of records, Auditor, Internal affairs, Super | none | none | none |

- **A role the agency made** (and somebody with no role) gets the kinds of work where it may act, not only read (the
  third column of the first table); the buttons first for somebody who only writes, under the queues for a reviewer;
  three counts for a reviewer or case supervisor, the numbers in full for somebody who writes nothing and works no queue
  (`byWhatTheyMayDo`). **Beside a standard role** it adds only the kinds of work that role does not account for, and leaves
  the buttons and the numbers to it: the permissions are the person's, not each role's, so an administrator (who may
  approve and supervise by default) with a narrow extra role keeps the administrator's page, and an officer whose extra
  role approves reports is shown the review queues.
- **Several roles add together**: every kind of work of each, the more prominent place for the buttons (never first
  once the page has other people's work) and the fuller numbers. This is only for Automatic: a value stored for a role
  follows the layer rules, where the highest-ranked role speaks.
- **Permission is still the floor.** A setting shows a kind of work and never a record: every card is read with its own
  request and permission (`WorkWaiting.tsx` asks each only where the permission admits it and the page shows its kind
  of work), so "Shown" for somebody who may open none of it changes nothing on their page.
- **Never hidden:** the person's notifications and their own work, with what was returned to them.
- **A queue the page leaves out is not read**, so it writes nothing to the audit log. The kinds of work the person may
  open and their page leaves out are one line at the foot ("You can also work the records queues. Your home page leaves
  them out.") with "Show them", which reads them and shows them under "Waiting for you" until the person leaves the page or presses "Hide them", which
  takes a list opened from them away too. Where the person's own work is their page, it stays first, in cards.

**The order is fixed**, and document order is screen order at every width: the demo's tour panel, the New buttons when
first, Notifications, Waiting for you (a small heading over each kind of work when the page has more than one), the
person's own work, the lists a card opened, the New buttons when lower, pinned records, recently opened, my recent work,
my open locks, the agency's numbers, the line of other work.

### Notifications (`Notifications.tsx`, roadmap 4.4)

One small box across the page, for `records.read`: what happened to this person's work since they looked, a line each with a link
to its record. It never repeats a queue's count: that is "Waiting for you", below it. Empty, it takes one line. The specification
is [4.4](4.4-notifications.md).

### Waiting for you (`WorkWaiting.tsx`, `workCards.ts`, `workQueries.ts`)

A card for each queue that holds something: its count, its name, and the one to take first. A queue with a screen of its
own is a link to it. A queue is read only by somebody its route admits and whose page shows its kind of work, so nobody
is sent a refusal. With no card, the section says "Nothing is waiting for you.", but only when every read answered: with
one that failed it says so.

| Card | Kind | For | Read | The one named |
| --- | --- | --- | --- | --- |
| Arrest reports to review | review | `arrest.approve` | `GET /arrests/reviews/awaiting` | the oldest; first of its kind, since a clock runs on somebody in custody |
| Reports and supplements to review (Reports to review or Supplements to review when only one holds something) | review | `incident.approve` with `incident.read` | `GET /incidents/reviews/awaiting`, `GET /incidents/reviews/supplements/awaiting` | whichever has waited longer |
| Field contacts to review | review | `fieldcontact.review` | `GET /field-contacts/review-queue`, one row | the oldest |
| Requests to reopen a report | review | `incident.reopen` with `incident.read` | `GET /incidents/reopen-requests/awaiting` | the oldest |
| Calls that need a report | review, or the person's own | `call.read` with `incident.write`, **only when the person has none of their own and their page has the New buttons** | `POST /calls/search` (report needed, none written), one row | the longest waiting |
| Cases to screen, Cases with no investigator, Case requests to approve | case queues | `case.supervise` with `case.read` and `incident.read` | `GET /cases/counts` | none; each a link to its tab of the Cases screen |
| Cases to watch | case queues | the same | the same | one wide card: overdue, no recent activity, to file, a count and a link each, a zero left out, and how many to file in custody are past the deadline |
| Reports for Records to check | records | `incident.records-check` with `incident.read`, only while the agency has the check on | `GET /incidents/records-check`, one row | the oldest approval |
| Incoming from other systems | records | `interface.review` | `GET /suggestions/counts` (the menu's own count) | none; how many are overdue |
| NIBRS reports to fix | records | `nibrs.report` with a record read | `GET /nibrs/queue`, `GET /nibrs/queue/submitted` with `Kind=Rejected` and with `Kind=RejectedAfterAcceptance`, one row each | one card when more than one of the three holds a report, with how many of each, a link to each, and no total (a report rejected after acceptance and corrected since waits in two of them); one alone keeps its own name and names its latest |
| Possible duplicate names | records | `name.merge` | `GET /names/duplicates?Status=Open`, one row | the strongest match, by the two record numbers and the reason, never by a person's name |
| Records requests open | records | `release.read` | `GET /release-requests`, one row | the next due, with its date and business days left; "Overdue" or "Due soon" in words. One with no date left to meet (its response is recorded) is named with its status |
| Cases ready to file | records | `case.read` with `incident.read` | `GET /cases/counts` | none. The only case card the records unit sees |
| Returned to you (Reports returned to you, Arrest reports returned to you or Sent back by Records when only one holds something) | own | `incident.write` with `incident.read`; `arrest.write`; the last only while the agency has Records check reports | `GET /incidents/reviews/returned`, `GET /arrests/reviews/returned`, `GET /incidents/records-check/sent-back` | the latest, with what to fix |
| Drafts and supplements to finish (Drafts to finish, Supplements to finish) | own | a reader of incidents, arrests or citations; `records.write` with `incident.read` | `GET /me/recent-work` (its `toFinishCount`, which leaves out a report returned to the person and one a reviewer has), `GET /incidents/reviews/supplements/to-finish` | the oldest supplement owed, else the draft last worked on |
| Your calls that need a report | own | `call.read` with `incident.write` | `POST /calls/search` (mine, report needed, none written), one row | the longest waiting |
| Your cases (with their open tasks and how many are overdue), Your open tasks, Your requests returned | own | `case.read` with `incident.read` | `GET /cases/counts` | none |

- **Whose page is their own work** (no other kind shows) has their own work as cards. **Somebody with other people's
  work** has it first, and their own as one line under the cards ("Your own work": "2 returned to you", "1 draft to
  finish"), each a link to its screen or record, or the press that opens its list.
- **The review tables are off the page.** The queues that have no screen of their own (reports, supplements, arrest
  reports and requests to reopen awaiting the person; what was returned or sent back to them; the supplements they owe)
  open under the cards from the card's "Show all N" (`OpenedLists`, `HomeScreen.tsx`): ten rows each with the total,
  each row a link to its record, as the tables under "Reports needing you" were. A card with one record has no "Show
  all": it names the record. Where the lists hold less than the card counts the press says so: "Show 10 of 25", or "Show
  all 3 supplements" on a card that also counts drafts, which "My recent work" lists. Opening a list reads nothing: it shows the card's own answer.
- **Somebody new owns nothing**, so their own cards are empty. An officer's page then shows what the agency owes: the
  calls dispatch marked as needing a report that nobody has written. A reviewer has that card with the shift's reports.
  It is not asked for on a page without the New buttons: a records clerk or a detective may write a report, and the
  patrol shift's calls are still not theirs.
- **The audit trail.** Each list is read at page size one, or is the list the card opens, and the card shows that row,
  so the list row the audit log writes names exactly the records the page could show. Nothing is read to be counted and
  thrown away. The evidence the person holds is left off for that reason: `GET /evidence/mine` returns the whole list.
- **What the reader may see** is the server's business: every read is the queue's own request, with its own
  permission, agency scope, sealing and protected names. The card adds no filtering and shows no field the queue's own
  screen does not.
- The queues' one-row reads are made again whenever home is shown, and not on window focus (each is audited), but the
  two rejected ones are kept five minutes: to answer the first, the server builds each rejected report again. The
  counts of cases and incoming items keep the app's usual rules (read again on focus once older than their stale time).

### The agency's numbers (`AgencyNumbers.tsx`, `numbers.ts`)

For `reports.run`, as the Analytics page; the two charts also need `incident.read`, as the offenses report does. They
stand at the foot of the page, in the size the person's page has (`HomeNumbers`): **in full** (the counts, the trend and
the mix, below), **three counts** on one row with no charts (violent offenses, property offenses, and arrests, or open
cases on a page with the case queues; the twelve-month offenses report is not run then), or not at all.

- **Counts.** Incidents entered, violent offenses, property offenses, arrests, citations issued and open cases, from
  `GET /analytics/summary?period=Last28Days`: 28 days, so every weekday counts four times. Each says how it stands
  against the same days last year, in words with an arrow in the ordinary ink ("Up 20.0% from 10 last year"); more
  crime is not coloured good or bad. A percent is shown only where the server gives one (an earlier count of ten or
  more, 1.21 D4), otherwise the earlier figure alone. A tile the reader's answer lacks (a record type they cannot
  read, D11) is left out. A title is a link to the report behind the figure where the summary names one.
- **Trend.** The offenses of the last twelve months by month, a run of the standard report "Offenses by period and
  area" with the same months a year earlier, as a line with the earlier year behind it in the muted ink, a legend
  naming both, and each point's two figures in its tooltip and its accessible name. The earlier year starts at its
  first month that counted anything and is drawn only when at least six of its months have figures; the total is
  compared with last year's only when all twelve have: an agency in its first year on the system has no whole year to
  compare with, and a year of zeros would read as a year without crime. The last month reads "Dec 2026 so far" until it
  is over, and its earlier figure is of the same days.
- **Mix.** The five most reported offenses of the same twelve months and "All other offenses (n)", so the bars add
  up to the total.
- Under them: the report's own captions ("Counts include only the records you may open."), that the newest figures
  may still change, the time the figures are as of, and links to the Analytics page and the offenses report.
- **Home counts nothing itself.** Both reads are the reports' own, so permissions, the agency's scope, sealing and
  restricted records are applied where the reports apply them, and the figures agree with the Analytics page.
- **Audit and load.** Each read is audited as a report run. The answers are kept ten minutes, not read again on
  window focus or on each return to home, and "Refresh" reads both again.
- With nothing counted the section is not shown; when a read fails (the server answers 503 while the report figures
  are being built after a restart) it says so and shows what the other read gave.

### Start (`StartActions.tsx`)

One row of small buttons ("New", then Incident report, Arrest, Citation, Field contact, then Search; two short rows on a
phone): the owner asked on 27 December for no large boxes that take the room of the work. Each button only for somebody
who may read and write that record (a field contact also needs `location.read`, as its form does). Not shown to somebody
who may write none of them. Where it stands is the page's (`HomeNewButtons`): first for somebody who writes their own
reports in the field, under what is waiting for a reviewer who also writes, and not on a page whose job starts none (the
menu and each list's "New" still start one).

### What takes no room

Pinned records, recently opened, my recent work and my open locks show nothing at all while they are empty (each was one
line). An empty half of my recent work (no drafts, or no other record) is left out too. Releasing the last lock here leaves
"No open locks." in place of the list until the person leaves the page, so the press has an answer and the focus a place.

### Not on the page

Open arrests' legal clocks, warrants, hazard notes, the evidence a person holds and what a shift owes are not cards: none
has a request that reads "mine" at one row today. Each would be a small server change of its own (step 2 of the design
of 27 December). The evidence room's, command's and the administrator's own cards are step 3; until then those roles'
pages have no queue, and the line at the foot opens the ones the role may work.

## My recent work (PR 3)

For a role that reads at least one of incidents, arrests, citations and names (the block's read is not asked
otherwise). My drafts is left out for a role that reads only names, which have no drafts. One read, `GET /api/v1/me/recent-work` (`GetMyRecentWorkQuery`, `records.read`), which takes nothing: the
user, agency and jurisdiction come from the session.

- **My drafts**, with how many there are: the reports returned to the user (as creator or as the submitter of the
  returned submission, the review queue's own rule), newest return first, then the incidents, arrests and citations
  they started that are still drafts (an unissued citation is one), the one they worked on last first. A report
  waiting for review says "Awaiting review", a returned one "Returned for changes". When there are more than ten, the
  block says "The first 10 of your N drafts". A draft the interface engine started from a dispatch call (roadmap 1G.0,
  D17), which nobody created, is among the drafts of its reporting officer, whoever that is now, and says "Started for
  you from a dispatch call" until they change it.
- **Recently created or changed**: the other records (incidents, arrests, citations and names) the user created or
  changed, the one they worked on last first. A record the user changed stays theirs after a colleague changes it later
  (the owner's decision of 30 November, Brief Z). A record is in one list only: a draft the user started or a report
  returned to them is under My drafts.
- **Each row** links to its record's React screen and shows its number (or `#` and its record number), type, status,
  description (incidents and citations) and the user's last action with its time in the agency's zone: Created,
  Changed, or Submitted for a returned report whose returned submission was theirs and is the latest thing they did to
  it. An unissued citation's status is Pending, as on the citation screens. The time and the order are the user's own
  last change, else their creation, so no row and no order says what a colleague did, and no row names anyone.
- **Where "changed" comes from.** A record's own stamps name only its creator and its last modifier, so they forget the
  user's change once a colleague changes the record after them. The persistence layer therefore keeps, per user, agency
  and record, when the user last changed it (`UserRecordChanges`, `UserRecordChangeRecorder`), written in the save that
  changes the record: an edit that makes the user its "modified by" (status changes included), but not its creation (the
  record keeps its creator), a lock taken or released, a read, a step of a report's review (a submission shows as
  Submitted from the review itself, and a reviewer has not changed what the report says), or a record of another agency
  (a name merge relinks every agency's records). One row per user, agency and record: a new one is written in the
  save that changes the record, and once that save has succeeded the user's existing rows move forward in place and,
  whenever a new one was added, their rows in the agency are pruned to the newest 100 (a single save that changes more
  than 100 records keeps them all until the user's next such save). A save that fails changes none of them. The list reads the store and the
  creator stamp only, never "modified by", so a reviewer who approved or returned a report is not shown it as changed.
  The audit trail was the other candidate: it holds the same changes, but reading it for a home page would make every
  home page an audit read, and the trail is the largest table there is, while the store is a few rows per user.
- **Changes from before the store.** The store begins empty when it ships and is not backfilled, so a record the user
  changed before then is listed only if they created it. On the demo this lasts until the next reset: the Nightly run
  that deploys it resets the demo data straight after, rebuilding every record, but a deploy run by hand between nights
  is not followed by one.
- **Never the agency's records instead.** A user with no work of their own sees "Nothing yet", not the agency's latest
  records as the classic feed showed (`GetRecentActivityQuery`, removed with the classic home in classic retirement A1b).
- **Who sees what.** Each record type only for its read permission with its module switched on, and a restricted
  (juvenile, sensitive, sealed) record only for a user who qualifies or took part in it: the read models'
  `WhereVisibleTo`, as on the lists. A deleted incident and a name merged into another are left out.
- **Its audit.** At most ten rows a section, and the read is audited as a list naming exactly the rows it returns,
  which are the rows shown; the count of drafts names no record.
- **A returned report shows twice** for an author who holds `incident.write`: on the card "Reports returned to you" of
  "Waiting for you" (with what to fix; its list has who returned it), and under My drafts. The card is where the
  comments are; My drafts is the whole of what the user has unfinished.
- Read again whenever home is shown, as the review queues are.

## Progress

- [x] PR 1. The home page as above.
- [x] PR 2. The classic-only sections dropped by decision, the work-waiting block, the New citation card on React, and the classic-view markers (sidebar entries that open a classic page, and "Related records" on the arrest and citation screens).
- [x] PR 3. My recent work: `GET /api/v1/me/recent-work` and the home block (Brief U of the demo preparation, 30 November 2026).
- [x] PR 4. "Recently changed" keeps what the user changed after a colleague's later change: the per-user store of recent
  changes (Brief Z of the demo preparation, 30 November 2026).
- [x] Pinned records (roadmap 5.5): `GET /api/v1/me/pins` and the "Pinned records" block beside "My recent work", for `records.read`; each row links to the record's React page (a vehicle, which has none yet, is named, not linked). The block says only "Nothing pinned" when the list is empty, never why a pin is missing.
- [x] The page by what the person may do (27 December 2026): "Waiting for you", the agency's numbers, Start, the order by permission, and the folded empty sections. No new server request and no migration. The demo's records clerks start on Home (the dispatchers have Search in their place).
- [x] The page by the person's job, step 1 (27 December 2026): the kinds of work, the five settings (agency, role, person), the standard roles' pages, merged cards, the review tables opened from their cards, the numbers at the foot in three sizes, empty sections gone, "Home page" on My settings. No migration and no new request. Steps 2 (small "mine" reads) and 3 (evidence room, command and administrator cards) are not built.
- [x] Notifications (roadmap 4.4): `GET /api/v1/me/notices`, for `records.read` ([4.4](4.4-notifications.md)). A to-do list stood beside them for a day and was taken out.
- [x] Recently opened (roadmap 5.1): the latest five records the user opened, after the pinned records, for `records.read`: `GET /api/v1/me/recent?take=5` ([5.1](5.1-recent-records.md)).
