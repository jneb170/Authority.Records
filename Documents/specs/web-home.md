# Home in React (`/app/`)

The React app's home page, over the routes `/api/v1` already has, and one added for it: `GET /api/v1/me/recent-work`
(PR 3), the user's own recent work.

**Decision (29 November 2026):** the classic home page's three agency-wide sections (the counts, recent activity and
the activity map) are **not** brought to React home, and home no longer links to them. A specialist review found that
home should show the work waiting for the person signed in, not agency counts, an agency activity feed or a pin map.
Agency counts need defined measures and the map needs care with locations, so both belong on a future analytics page.
Home instead has a "Work waiting" block (below), and in the agency feed's place "My recent work": the signed-in user's own
drafts and recently changed records, never a colleague's (PR 3, below).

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

| Classic home | React home | Route |
| --- | --- | --- |
| Welcome line with the display name and the agency's date | The same | the session, `GET /agency/settings` |
| The counts: new incidents, arrests and citations of the past 7 days, "N open in total", "N issued need correction" | Dropped by decision (agency counts go to a future analytics page) | none |
| A tile per area (incidents, arrests, citations, names) with View all and New | The same, each only where the user can read the area and New only where they may write; a new citation goes to `/app/citations/new` (it was left on the classic page only because the React create screen, PR 6 of `web-citations.md`, came later) | the React routes |
| Report review queues: awaiting my review, supplements awaiting my review, returned to me (10 rows each, with the total) | The same, each only for a role its route admits (incident.approve, incident.write), the section only when one holds a report. Supplements were added in classic retirement A1b, when the classic home went: each opened its case, where it is decided; since post-MVP item 3 each opens its report, whose narratives carry the supplement's review (a supplement written on the incident may be on a report with no case) | `GET /incidents/reviews/awaiting`, `GET /incidents/reviews/supplements/awaiting`, `GET /incidents/reviews/returned` |
| (none) | **Arrest reports awaiting my review** (roadmap 1.1 PR 7), for `arrest.approve` only, in the same section (10 rows, with the total), each linked to its arrest. Empty unless the agency reviews arrest reports. **Arrest reports returned to me** (#499), for `arrest.write`, in the same section: what to fix, who returned it and when, each linked to its arrest (the server gives each row's comments only to the author it was returned to) | `GET /arrests/reviews/awaiting`, `GET /arrests/reviews/returned` |
| (none) | **My supplements to finish** (post-MVP item 3 PR 2, `Documents/specs/supplements-from-the-incident.md`), for `records.write` with `incident.read`, in the same section (10 rows, with the total): the supplements the user wrote that are not submitted, and those returned to them (as writer, or as the submitter of the returned round while they may still submit it) with what to fix, oldest first, each linked to its report, whose narratives carry the supplement's review. Only a supplement written while the agency reviewed supplements is ever owed (it stays owed if the agency stops: it may still be submitted) | `GET /incidents/reviews/supplements/to-finish` |
| (none) | **Requests to reopen** (roadmap 1.1 PR 8), for `incident.reopen` with `incident.read`, in the same section (10 rows, with the total): closed reports someone who wrote them asked to have reopened, oldest first, with the reason, each linked to its report, where the decider approves or declines | `GET /incidents/reopen-requests/awaiting` |
| Recent activity (the user's last 20 records, else the agency's) | Dropped by decision; in its place **My recent work**: only the user's own drafts, the reports returned to them and the records they created or changed, never the agency's (below) | `GET /me/recent-work` |
| Activity map with its window and layer filters, and "mapped events" | Dropped by decision (the map goes to a future analytics page) | none |
| (none) | **Work waiting**, for `case.read`: the user's own counts (my cases, my open and overdue tasks, my returned requests) and, only for `case.supervise`, the agency queues a supervisor works (awaiting approval, to screen, unassigned, overdue cases, to file, no recent activity), each a link to its Cases tab, a zero left out, the section absent when all are zero (the task count links to the Cases My tasks tab). No task rows: `GET /cases/my-tasks` is audited as a list naming up to 500 cases, which home would log as viewed though it shows a few | `GET /cases/counts` (the Cases screens' own query; a reference read that names no records) |

No count is taken from the record lists, though `GET /incidents?Status=Open` and
`GET /citations?IsIssued=true&NeedsCorrection=true` total the same as the classic open and needing-correction counts.
A list read is audited as a list (`AuditKind.List`) and names every record on its page, so a count read that way would
log, on every home page load, that the user listed records they never saw; the classic page's
`GetDashboardCountsQuery` was a reference read that named none (removed with the classic home in classic retirement A1b). The 7-day counts could not be taken from the lists
anyway: the server counts records created since an instant, and the arrest and citation lists filter by the arrest or
issue date.

The review queues are read again each time the page is shown, so Back from a report just approved, returned or
resubmitted does not list it still.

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
- **A returned report shows twice** for an author who holds `incident.write`: under "Reports needing you", Returned to
  me (with what to fix and who returned it), and under My drafts. The queue is where the comments are; My drafts is
  the whole of what the user has unfinished.
- Read again whenever home is shown, as the review queues are.

## Progress

- [x] PR 1. The home page as above.
- [x] PR 2. The classic-only sections dropped by decision, the work-waiting block, the New citation card on React, and the classic-view markers (sidebar entries that open a classic page, and "Related records" on the arrest and citation screens).
- [x] PR 3. My recent work: `GET /api/v1/me/recent-work` and the home block (Brief U of the demo preparation, 30 November 2026).
- [x] PR 4. "Recently changed" keeps what the user changed after a colleague's later change: the per-user store of recent
  changes (Brief Z of the demo preparation, 30 November 2026).
- [x] Pinned records (roadmap 5.5): `GET /api/v1/me/pins` and the "Pinned records" block beside "My recent work", for `records.read`; each row links to the record's React page (a vehicle, which has none yet, is named, not linked). The block says only "Nothing pinned" when the list is empty, never why a pin is missing.
