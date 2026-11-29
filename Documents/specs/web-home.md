# Home in React (`/app/`)

The React app's home page, brought to parity with the classic home page (`Modules.Records.UI/Pages/Index.razor`)
over the routes `/api/v1` already has. No API route is added for it.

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
| The counts: new incidents, arrests and citations of the past 7 days, "N open in total", "N issued need correction" | A link to the classic home page, for a user who can read one of those types | none (gap 1) |
| A tile per area (incidents, arrests, citations, names) with View all and New | The same, each only where the user can read the area and New only where they may write; a new citation is still the classic page | the React routes |
| Report review queues: awaiting my review, returned to me (10 rows each, with the total) | The same, each only for a role its route admits (incident.approve, incident.write), the section only when one holds a report | `GET /incidents/reviews/awaiting`, `GET /incidents/reviews/returned` |
| Recent activity (the user's last 20 records, else the agency's) | A link to the classic home page | none (gap 2) |
| Activity map with its window and layer filters, and "mapped events" | A link to the classic home page | none (gap 3) |

No count is taken from the record lists, though `GET /incidents?Status=Open` and
`GET /citations?IsIssued=true&NeedsCorrection=true` total the same as the classic open and needing-correction counts.
A list read is audited as a list (`AuditKind.List`) and names every record on its page, so a count read that way would
log, on every home page load, that the user listed records they never saw; the classic page's
`GetDashboardCountsQuery` is a reference read that names none. The 7-day counts could not be taken from the lists
anyway: the server counts records created since an instant, and the arrest and citation lists filter by the arrest or
issue date.

The review queues are read again each time the page is shown, so Back from a report just approved, returned or
resubmitted does not list it still.

## API gaps

1. **Dashboard counts:** `GetDashboardCountsQuery` (new incidents, arrests and citations created in the past 7 days,
   open incidents and issued citations needing correction, each withheld for a type the reader cannot read) has no
   route. It should be a reference read that names no records, as on the classic page.
2. **Recent activity:** `GetRecentActivityQuery` (the user's and the agency's latest records) has no route.
3. **Map markers:** `GetMapMarkersQuery` (the activity map's markers for a window) has no route;
   `GET /locations/map-settings` gives only the key and the start point.

When each has a route, its section replaces the classic link.

## Progress

- [x] PR 1. The home page as above.
