# Home in React (`/app/`)

The React app's home page, over the routes `/api/v1` already has. No API route is added for it.

**Decision (29 November 2026):** the classic home page's three agency-wide sections (the counts, recent activity and
the activity map) are **not** brought to React home, and home no longer links to them. A specialist review found that
home should show the work waiting for the person signed in, not agency counts, an agency activity feed or a pin map.
Agency counts need defined measures and the map needs care with locations, so both belong on a future analytics page.
Home instead has a "Work waiting" block (below).

## Who sees it

- `/app/` is the home page for a role the menu offers Home to: `records.read`, as the classic NavMenu. The menu's
  Home entry opens it.
- A role without `records.read` still lands on the first screen it can read, and one that can read none gets the
  page pointing to the classic app (`layout/areas.ts`, `landingEntry`).
- A record type the user cannot read (its read permission missing, or its module switched off, #370) is not shown at
  all: no tile, no count, no review queue, and none of its routes is asked. The session's permissions already leave out
  a switched-off module's.

## What it shows

| Classic home | React home | Route |
| --- | --- | --- |
| Welcome line with the display name and the agency's date | The same | the session, `GET /agency/settings` |
| The counts: new incidents, arrests and citations of the past 7 days, "N open in total", "N issued need correction" | Dropped by decision (agency counts go to a future analytics page) | none |
| A tile per area (incidents, arrests, citations, names) with View all and New | The same, each only where the user can read the area and New only where they may write; a new citation goes to `/app/citations/new` (it was left on the classic page only because the React create screen, PR 6 of `web-citations.md`, came later) | the React routes |
| Report review queues: awaiting my review, returned to me (10 rows each, with the total) | The same, each only for a role its route admits (incident.approve, incident.write), the section only when one holds a report | `GET /incidents/reviews/awaiting`, `GET /incidents/reviews/returned` |
| Recent activity (the user's last 20 records, else the agency's) | Dropped by decision | none |
| Activity map with its window and layer filters, and "mapped events" | Dropped by decision (the map goes to a future analytics page) | none |
| (none) | **Work waiting**, for `case.read`: the user's own counts (my cases, my open and overdue tasks, my returned requests) and, only for `case.supervise`, the agency queues a supervisor works (awaiting approval, to screen, unassigned, overdue cases, to file, no recent activity), each a link to its Cases tab, a zero left out, the section absent when all are zero (the task count links to the Cases My tasks tab). No task rows: `GET /cases/my-tasks` is audited as a list naming up to 500 cases, which home would log as viewed though it shows a few | `GET /cases/counts` (the Cases screens' own query; a reference read that names no records) |

No count is taken from the record lists, though `GET /incidents?Status=Open` and
`GET /citations?IsIssued=true&NeedsCorrection=true` total the same as the classic open and needing-correction counts.
A list read is audited as a list (`AuditKind.List`) and names every record on its page, so a count read that way would
log, on every home page load, that the user listed records they never saw; the classic page's
`GetDashboardCountsQuery` is a reference read that names none. The 7-day counts could not be taken from the lists
anyway: the server counts records created since an instant, and the arrest and citation lists filter by the arrest or
issue date.

The review queues are read again each time the page is shown, so Back from a report just approved, returned or
resubmitted does not list it still.

## Progress

- [x] PR 1. The home page as above.
- [x] PR 2. The classic-only sections dropped by decision, the work-waiting block, the New citation card on React, and the classic-view markers (sidebar entries that open a classic page, and "Related records" on the arrest and citation screens).
