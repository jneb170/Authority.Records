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
| "N open in total" (incidents) | Open incidents, linking to the list filtered to Open | `GET /incidents?Status=Open` (its total) |
| "N issued need correction" (citations) | The same, linking to the list's filter | `GET /citations?IsIssued=true&NeedsCorrection=true` (its total) |
| New incidents, arrests and citations of the past 7 days | A link to the classic home page | none (gap 1) |
| A tile per area (incidents, arrests, citations, names) with View all and New | The same, each only where the user can read the area and New only where they may write; a new citation is still the classic page | the React routes |
| Report review queues: awaiting my review, returned to me (10 rows each, with the total) | The same, each only for a role its route admits (incident.approve, incident.write), the section only when one holds a report | `GET /incidents/reviews/awaiting`, `GET /incidents/reviews/returned` |
| Recent activity (the user's last 20 records, else the agency's) | A link to the classic home page | none (gap 2) |
| Activity map with its window and layer filters, and "mapped events" | A link to the classic home page | none (gap 3) |

The incident and citation counts are the lists' own totals, so they apply the same visibility rules the lists do and
match the classic page's (`GetDashboardCountsHandler` counts the same). The 7-day counts are not taken from the lists:
the server counts records created since an instant, and the arrest and citation lists filter by the arrest or issue
date, so their totals would count something else.

## API gaps

1. **Dashboard counts:** `GetDashboardCountsQuery` (new incidents, arrests and citations created in the past 7 days,
   withheld per readable type) has no route.
2. **Recent activity:** `GetRecentActivityQuery` (the user's and the agency's latest records) has no route.
3. **Map markers:** `GetMapMarkersQuery` (the activity map's markers for a window) has no route;
   `GET /locations/map-settings` gives only the key and the start point.

When each has a route, its section replaces the classic link.

## Progress

- [ ] PR 1. The home page as above.
