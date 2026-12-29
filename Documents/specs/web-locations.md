# Locations in the React app

The Master Location Index (MLI) screens in the React app at `/app/locations`, to parity
with the Blazor Locations pages (`Modules.Records.UI/Pages/Locations/`), with the workflow
improved where it helps the people who use it. Sprint track: Front end
(`Documents/sprint-2026-11.md`). Model and effort: Opus 5.5 `high` (screens over existing
endpoints; no access-control, audit or data change in this track).

Read with `.claude/skills/frontend-conventions/SKILL.md` and
`Documents/specs/frontend-shell.md`, which this specification does not repeat: every screen
here follows them, and `web/src/features/incidents/` is the pattern it copies.

## Progress

Keep this list current. A restarted session picks up from the first unchecked line.

- [x] **PR 1: this specification** (#252, merged 2026-11-26), by itself. Attacked by a fresh
      agent on 2026-11-26; its 13 findings are folded in.
- [x] **PR 2: list, record, edit and new** (#256, merged 2026-11-26). `/app/locations` (search, filters, sort
      and paging in the URL), `/app/locations/$locationId` (every field the Blazor page shows;
      Modify, Save and Release under the record lock; links to the classic page for what the
      API could not do yet, removed with that page in classic retirement A4) and `/app/locations/new` (the possible-match check, "Save and
      new"); the navigation entry moves to `to`; the router line; Vitest, Playwright and the
      axe crawl entries. The planned PR 3 (new location) was folded into this PR.
- [x] **PR 3: what #241 and #262 unblocked, and the map** (#274). Users' names for the lock holder
      and for created and updated by (`GET /users/display-names`, `records.read`); labels for
      picklist items outside the agency's list (`GET /picklist-items`); Delete on the record
      for `location.delete` (not while another user holds the lock) and Undo on the list,
      which restores it; the map (`GET /locations/map-settings`, `location.read`). The
      planned PR 4 (the map) is folded into this PR.
- [x] **Item finished** (#274): `ARCHITECTURE.md`, the conventions skill (the lock holder's
      name), report to the conductor. Left for later: the relationships view, lock takeover
      in the shared banner, open by record number, and the possible-duplicate check on save
      (built in roadmap 1.12 PR 8a); the map is untested against a real key (the demo has none).

## Who it is for

From `Documents/personas.md` and the `rms-data-entry` skill:

- **Patrol officer**, between calls on an in-car computer: find the address the index
  already has instead of typing a duplicate, keyboard-first, readable at night, no stall
  on a weak connection.
- **Records clerk**: keeps the index clean. Dense, sortable lists; entering several
  addresses in a row; seeing at once when an address already exists.
- **Dispatcher** (lookup only): a fast search by address or common place name.
- **Investigator**: a location's record and, through the relationships view, every report
  it appears in.

## What the Blazor pages do today

| Page | What it does |
|---|---|
| `LocationList.razor` (`/locations`) | Collapsed filter panel: address contains, city, state, ZIP, common place name; Search and Clear. Count and "n filters applied". Table: record #, address (street line), city, ZIP, common place, lock (with the holder's name). Sort by each column but lock (the first click on a new column sorts ascending), paged in the database, 50 a page by default. New (Alt+N) for `location.write` |
| `LocationDetails.razor` (`/locations/{recordNumber}`; removed in classic retirement A4, the address a redirect to `/app/locations/by-number/{recordNumber}`) | Breadcrumb; header with the full address and the lock badge; Details and Relationships tabs. Three cards: street address (street #, pre-direction, street name, street type, post-direction, apt/suite), city/state/ZIP (city, state, ZIP, country), additional info (common place name, GPS coordinates, full address, comments). A map of the coordinates in read mode; "Pick from map" in modify mode. Created by and when; modified by and when only once someone has modified it. Modify (F2) under the lock with a countdown, Save (Alt+S, keeps the lock), Release (Esc) with an unsaved-changes dialog (Save & Release, Discard, Cancel). New (Alt+N) while editing asks Save & New, Discard & New or Cancel. Delete (soft) in modify mode for `location.delete`. Lock takeover for a supervisor. `?autoModify=true` opens in modify mode. Resumes modify mode when the user already holds the lock |
| `LocationCreate.razor` (`/locations/create`) | The same three cards and the map picker; Submit (Alt+S); Escape asks before discarding; on success goes to the new record with `?autoModify=true` |
| `LocationRelationships.razor` (`/locations/{recordNumber}/relationships`) | The related-records graph (`RecordRelationshipsPanel`) |

The map (`wwwroot/js/googleMaps.js`, `IGoogleMapsInterop`, both removed with the classic arrest page in classic retirement B11b): shown only when the
jurisdiction has a Google Maps API key (set on Location settings). Read mode shows a static
map with a marker at the coordinates. The picker centres on the record's coordinates, else
the agency's `MapStartCoordinates` setting, else the centre of the United States
(39.8283, -98.5795); a Places search box, a click on the map or a dragged marker fills
street #, apt/suite, city, ZIP, full address and coordinates (a value Google returns
replaces the field, one it does not return keeps what is there), parses the route into
pre-direction, street name and street type (`LocationParseHelper.ParseRoute`, untested and
blind to post-directions), and matches the state and country to picklist items.

## What the API offers today

`Modules.Records.UI/Api/LocationApiEndpoints.cs`, the same MediatR requests as the pages:

| Route | Request | Permission |
|---|---|---|
| `GET /locations` | `GetLocationsPageQuery`: `addressContains` (contains on the street name, on "number street name", or on the common place name), `city` (contains), `stateId`, `zip` (starts with), `commonPlaceName` (contains); sort `num`, `address` (street name, then number), `city`, `zip`, `place`; `descending`; page; page size up to the cap | `location.read` |
| `GET /locations/{id}` | `GetLocationByIdQuery`; another jurisdiction's location is a 404 | `location.read` |
| `POST /locations` | `CreateLocationCommand` (the demo create quota applies); 201 with the read-back location, or `{ recordNumber }` when it cannot be read back | `location.write` |
| `PUT /locations/{id}` | `SaveLocationCommand`, every field replaced, `kind` required; 200 with the read-back, or 204 | `location.write` |
| `POST`, `DELETE /locations/{id}/lock`, `POST /lock/renew` | lock steps | `location.write` |
| `GET /picklists/{type}` | the caller's **agency's** active items of `Direction`, `StreetType`, `State`, `Country` | `picklist.read` |

Locations are shared by every agency in the jurisdiction (issue #118): the list is the
jurisdiction's index, and the server decides that, not the screen. Picklist items are not
shared: each agency has its own, so a location entered by a sibling agency carries item ids
that are not in this user's lists. The location's `streetLine` is resolved on the server
across the jurisdiction, so the address line is always right.

## The screens

Routes in `web/src/features/locations/routes.tsx`, added on one line in `web/src/router.tsx`.
The navigation entry "Locations" in `web/src/layout/navigation.tsx` changes from
`href: '/locations'` to `to: '/locations'`, same `anyOf: [location.read]` as `NavMenu.razor`.
`web/src/auth/permissions.ts` gains `locationWrite` and `locationDelete`.

### List: `/app/locations`

- **Search parameters** (Zod in `listSearch.ts`, every one optional, a bad value falls back
  to its default): `q` (address contains), `city`, `state` (picklist item id), `zip`,
  `place`, `kind`, `layer` with `area`, `from`, `to`, `cross`, `near` with `within`, `sort` (`num`, `address`, `city`, `zip`, `place`, and
  `distance` from the point), `desc`, `page`, `size`. What is typed is kept in the history entry, never the URL (`locationTypedKeys`).
  Defaults: record number, descending, page 1, 50 a page, as on the Blazor list.
- **The common filters are visible** (address or place, city, ZIP, area); the others are behind "More filters", which stays open while
  one of them filters (`LocationFilters.tsx`, roadmap 1.12 PR 8b; what each does is in [1.12, "PR 8b"](1.12-location-index.md#pr-8b-hazard-notes-areas-verify-filters-and-the-review-queue)): "Address or place" first (the server's
  `addressContains` already matches the street, "number street" and the common place name,
  so a dispatcher types "walmart" or "4521 maple" in one box), then city, ZIP and area. They apply on Search or Enter, never per keystroke (weak connections).
  Clear appears only when a filter is applied. Lengths as `GetLocationsPageQueryValidator`
  (200, 100, 10, 200).
- **The state filter** offers the user's agency's states and filters by that item's id, so
  it misses a sibling agency's locations in the same state. The Blazor list has the same
  limit; filtering by state code is a gap.
- **Columns**: Address (the street line, with a mark where a person has verified it, the row header and the phone-card title; the row
  links to the record), Record # (mono), City, ZIP, Common place, Lock. Sortable as on the
  server (Address sorts by street name, then number); Lock is not.
- **Count** in the header meta ("1,204 locations"); the empty state says whether filters
  are applied and offers to clear them.
- **New location** (header action, Alt+N) for `location.write` only, to `/app/locations/new`.
- **Lock column**: "Locked by you", or "Locked · {name}" (`LockBadge`) with the holder's name from
  `GET /users/display-names` for `records.read` holders (PR 3), else "Locked".

### Record: `/app/locations/$locationId`

- Path parameter is the location's id (a GUID); anything else, and a 404 from the API, is a
  "Location not found" screen with a link back to the list (as `RecordNotFound`).
- **Breadcrumb** Locations › street line. **Header**: eyebrow "Location · #recordNumber",
  title the street line, meta the apt/suite, city, state and ZIP, the common place name and
  the lock badge. Action: "Related records", the React Relationships screen by record number
  (classic retirement B3); the "Open in the classic view" link went with the classic page in A4.
- **Hazard notes, then the areas and Verify** (roadmap 1.12 PR 8b), above the lock and the form: see
  [1.12, "PR 8b"](1.12-location-index.md#pr-8b-hazard-notes-areas-verify-filters-and-the-review-queue).
- **The form is by kind** (roadmap 1.12 PR 8a; the rules and what each choice settled are in
  [1.12, "PR 8a"](1.12-location-index.md#pr-8a-the-location-form-by-kind)). A street address, intersection, named place,
  described place or coordinates only: chosen first while editing; while reading, the header's meta line says it for every kind but a street address. Then, each part only
  where the kind has it:
  1. **Where it is**: the street (with a second one for an intersection), unit type and number, city, state, ZIP, county and
     country; a named place's name or a described place's description comes before them.
  2. **Coordinates**: latitude and longitude, where the point came from, and the map (see [The map](#the-map)).
     Coordinate text nobody could read (`legacyCoordinatesText`) is shown here, with a tick to take it away.
  3. **About the place**: names, premise type, floors, full address and comments.

  Parts 2 and 3 are one line of buttons ("Not entered yet", `EmptyParts`) while they are blank, and a blank field is left out while reading.
- **How 1.12 extends it.** Each section is a file in `web/src/features/locations/sections/`
  with its part of the Zod schema, its labels and its server-field map; `locationForm.ts`
  merges them, and `LocationFields.tsx` lays them out. Rules that cross sections (1.12's
  "an intersection has no street number but two streets") go in one form-level
  `superRefine` in `locationForm.ts`, not in a section (what each kind needs, since PR 8a). A map pick becomes form values in
  one pure function, `map/placeFields.ts`; a section that 1.12 adds and that a map pick
  should fill (an intersection's second street, a beat) adds its fields there.
- **Record facts** aside: record #, created, and updated only when the record has been
  modified (agency zone and clock, `formatInstant`), each "by you" when the id is the
  signed-in user, else by name from `GET /users/display-names` for `records.read` holders
  (PR 3), else "by another user".
- **Picklists**: read mode shows the item's label in a read-only field; edit mode is a select
  with "Not set" first. An item id that is not in the user's agency's active list (retired,
  or a sibling agency's) is named from `GET /picklist-items` ("Ter (not in your agency's
  list)", PR 3; "Not in your agency's list" when that label cannot be read) and stays an
  option in edit mode, so a save sends it back unchanged unless the user picks another. Without
  `picklist.read` (a 403) the fields read "Not available" and are not editable, and the
  save sends the loaded ids.
- **Delete** (PR 3): a "Delete location" button for `location.delete`, hidden while another
  user holds the lock (the server refuses then); a confirmation names the record and says
  unsaved changes are lost. The list it returns to says "Location #n deleted." with
  **Undo**, which restores it and opens it again. **Lock take-over** is `LockBanner`'s own, over
  `POST /locations/{id}/lock/take-over` (PR #265); `classicHref` is no longer shown for it.

### Editing

- As the incident editor: `useRecordLock('location:{id}', settings.lockTimeoutSeconds,
  locationLockRoutes(id), invalidate)`, `LockBanner` with the countdown, the expiry warning
  and Resume editing when the user already holds the lock; renew on input (`watch` →
  `noteActivity`); F2 Modify, Alt+S Save, Escape Release, from the agency's hotkeys.
- `canEdit` is `location.write`. Locations have no lifecycle state.
- **Save** sends every field with its `kind`: `toUpdateLocationRequest(values, location)` builds the body with
  `satisfies Required<LocationRequest>`, so a field the contract gains is a type
  error until the screen handles it. A field the user did not change goes back exactly as
  loaded; a changed field that is blank, and a field the kind does not have, is sent as `null`.
- **Possible matches** (1.12 PR 8a): a save asks the server's check too (`checkMatches`), which looks only where the kind,
  the address or a named place's names changed. A 409 `location.possible-duplicate` shows the review above the form
  ([New](#new-applocationsnew)); nothing was saved, and the lock is kept.
- **Record versions** (#278): the save body is `UpdateLocationRequest`
  (`toUpdateLocationRequest`), whose `expectedVersion` is the version of the read the
  form's values were loaded from: the screen moves it only while the form is clean, so a
  fresh read taken after the user typed never makes a stale edit look current. That read
  still replaces every field the user has not edited, and keeps the edits and the leave
  guard (`useRefreshFromRead` and `useEditBaseVersion`, `components/formRefresh.ts`). A 409
  `concurrency` (someone else saved after this edit began, e.g. while the lock had
  lapsed) is shown as a lost lock: the lock is let go, what was typed stays read only to
  copy, Modify is not offered, and **Show the newest version** re-reads and replaces it.
- After a save: the record is re-read, "Saved.", and the lock is released (Blazor keeps it;
  see [Decisions](#decisions-taken)). A failed release only leaves the lock to lapse.
- Release with unsaved edits asks: Discard and release, or Cancel (focus on Cancel).
  Leaving the route or closing the tab with unsaved edits asks first (`useBlocker`).
- A 400 `validation` puts each error on its field (`locationServerFields`); anything
  else is a `ProblemMessage`, the edits kept on screen (a 409 names the holder when the 409
  does; a 404, the location deleted by another user meanwhile, says so).

### New: `/app/locations/new`

- `location.write` only; without it the screen says so and links back to the list.
- The same sections, editable from the start, no lock. **State defaults** to the agency's
  state (`settings.state`, matched to the State picklist item by its value), so a Texas
  agency starts at Texas and any other agency at its own.
- **Search before create** (`rms-data-entry`: duplicate master records are the most
  expensive data-quality problem), on the server's matcher since roadmap 1.12 PR 8a (`LocationMatches.tsx`,
  `useMatchRequest.ts`). When the focus leaves a field, or the map fills them, and what is typed names a place, the screen
  asks `POST /locations/matches`: one request per field exit, never per keystroke, and the typed address travels in the
  body only. "May already be in the index" follows the address, so it is seen before Save: the three likeliest first, each
  a link that opens in a new tab, with its strength and why it is listed. It is a labelled region with a
  polite count, and it stops nothing by itself; a refusal (a role that may create but not read) hides it.
- **The save checks again** (`checkMatches`). Where the agency asks for it (`LocationDuplicateOnCreate`, `Confirm`), a strong match is a
  409 and nothing is created: "Is it one of these?" lists every one of them and takes the focus, and "Create anyway" after "I have checked" sends
  the ids shown as `confirmedDifferentFrom`. Typing another place ends the review. A deleted match offers **Restore** to a
  holder of `location.delete`.
- **Save** (Alt+S) creates and opens the new record in read mode with "Location #n
  created." (Blazor drops into modify mode with a fresh lock nobody asked for).
- **Save and new** (Alt+N on this screen) creates and stays on a blank form with "Location
  #n created" as a link, focus on the first field of the kind (Street # for an address), for a clerk entering several.
  The kind, city, state, county and country carry over (a batch is usually one kind in one city) and become the form's new
  defaults, so the unsaved-changes guard does not count them; every other field clears,
  coordinates and full address included, and the match panel resets.
- Escape or Cancel with entered data asks first; without data it goes back to the list.
- The demo create quota (429 `demo-limit`) and any other refusal is a `ProblemMessage`;
  the entered values stay.
- A 201 that carries only `{ recordNumber }` (a role that may create but not read) shows
  "Location #n created" without a link.

### New, from another screen

The picker on a report, arrest or citation opens the same form in a window, with "Use this one" on each match (`NewLocationDialog.tsx`,
roadmap 1.12 PR 8b). Its save never submits the report under it, and a location created there stays in the index if the report is not saved.

### Review: `/app/locations/review`

`location.write` only. Tabs All, Hazard notes, Not verified, Address or point, and No area (`show` in the URL), each row with why it is there and what
settles it, and Verify where that is all it takes (`LocationReviewScreen.tsx`, `reviewReasons.ts`; roadmap 1.12 PR 8b). A verified row goes at once and the
focus moves to the next Verify.

### Form rules (Zod)

Each mirrors `LocationRules.Check` or the save's validator (the same rules on a create and a save), named in a comment beside it.

| Kind | Needs |
|---|---|
| Street address | street name, city |
| Intersection | both streets, city |
| Named place | a name (not asked where the server showed none), and a city or a point |
| Described place | a description, and a city or a point |
| Coordinates only | a point |

| Field | Rule |
|---|---|
| Street name, cross street name | ≤ 200 |
| City, county | ≤ 100 |
| Street # | ≤ 20 |
| ZIP | ≤ 10 |
| Unit number | ≤ 50 |
| Latitude, longitude | decimal degrees in range, both or neither, not 0, 0 (`sections/point.ts`); a pair south and east is questioned in a note, not refused |
| Place names | at most 10 in all, each ≤ 250 |
| Description, comments, full address | ≤ 500 |

A location field an agency requires (`LocationRequiredFields`: ZIP, county, a point) is the server's to say, on its field; the client does
not mark it.

### The map

The map is a convenience over the typed fields, never the only way to enter or read an
address: keyboard and screen-reader users type the fields.

- **Read**: when the record has coordinates and a key is available, a "Show map" button,
  not a map that loads by itself: every map load sends the coordinates to Google, and the
  index holds victims' and informants' addresses. Opening loads a labelled map ("Map of
  {street line}") with a marker. A per-agency "load the map automatically" setting can
  follow if agencies ask (default off).
- **Edit and new**: "Pick from map" opens a map centred on the record's coordinates, else
  the agency's start point. A labelled "Search for an address" box, a click on the map, or
  a dragged marker fills the fields (`map/placeFields.ts`): a value Google returns replaces
  the field, and one it does not return keeps what is there, except that a new street (a
  route) replaces the whole street, so a street number, unit, direction or type Google does
  not give is cleared rather than kept from the old street. A picklist field is never
  touched while its list is unavailable. The route is parsed into
  pre-direction, street name, post-direction and street type by `parseStreet.ts`, a port of
  `Modules.Records.Application/Locations/StreetParser.cs` with its test cases
  (`StreetParserTests.cs`), which handles post-directions; the state and country match the
  agency's picklist items by value. Since 1.12 PR 8a a pick follows the kind: it fills the county, an intersection's two streets where Google names a corner, and no street for a described place or a bare point; and it says where the point came from (`Geocoder` with the
  geocoder's quality, or `MapPin`). Filled fields are marked dirty and announced ("Address
  filled from the map") in a polite live region. Coordinates typed into the two boxes move the
  marker once the typing pauses, and their source is `Typed`.
- **What reaches Google**: while a map is open, its coordinates, what is typed into the
  map's search box, the point picked, and coordinates typed into the form's latitude and longitude (the
  map pans there once the typing pauses). Nothing typed into the form's other fields, and nothing while the map
  is closed. The note above the map says so.
- **Keyboard**: Escape inside the map's search box is left to it (the Release and Cancel
  shortcuts ignore it there); elsewhere in the map section Escape releases or cancels as on
  the rest of the form; the map container has a label; Google's
  own axe findings, if any, go into the crawl's baseline with a reason.
- **Built in PR 3** with `GET /locations/map-settings` (`location.read`): the key (the
  section is not shown without one, as on the Blazor page) and the agency's start point.
  Two choices changed from the plan above, both recorded under Decisions:
  - **The search is our own labelled field and a Find button**, geocoded by Google's
    `Geocoder`, rather than Google's `PlaceAutocompleteElement`. That element draws its own
    input inside Google's markup, where our label, error wiring and keyboard handling cannot
    reach; ours is keyboard-first and passes the axe checks. Enter in it searches, and
    Escape in it stays there. There are no suggestions while typing; Find picks Google's best match.
  - **The pin is `google.maps.Marker`**, not `AdvancedMarkerElement`, which needs a map id
    no setting provides yet. `Marker` is deprecated (a console warning, not an error) but
    supported; moving to `AdvancedMarkerElement` is a follow-up once a map id setting exists.
  - Loaded only when the user opens the map (`map/loadGoogleMaps.ts`, no inline script);
    `@types/google.maps` is a dev dependency. Tested in Vitest against a stub of
    `google.maps` (`map/LocationMap.test.tsx`), because the demo and CI have no key.

## API gaps

What the Blazor Locations pages do that `/api/v1` cannot do yet. This track does not
change `/api/v1`; each goes to the conductor for the API track.

| Gap | Blazor source | Needed for | Planned in |
|---|---|---|---|
| The map key and start point. Blazor gives the key only to the location pages and the location search modal, while `GET /agency/settings` needs only `config.read`, which every role holds. So: served to `location.read` holders only (its own route, such as `GET /locations/map-settings`, or a field filled only for them), `null` when the jurisdiction has none; the start point from `MapStartCoordinates`, code default 39.8283, -98.5795, whose validation 1.26 owns; and the map id `AdvancedMarkerElement` needs | `IGoogleMapsConfigService`, `ConfigurationKeys.MapStartCoordinates` | the map (PR 3) | On `master` (#262): `GET /locations/map-settings`; used by the map (PR 3) |
| Response schemas on `POST /locations` (201 `LocationDto` or `CreatedRecordResponse`) and `PUT /locations/{id}` (200 `LocationDto`, 204), as `IncidentApiEndpoints.cs` has them | – | typed create and save answers; until then `api.ts` checks the answer at run time | On `master` (#241); the 201 that carries only `{ recordNumber }` is still undocumented, so `api.ts` keeps its run-time check |
| Soft delete `DELETE /locations/{id}` and `POST /{id}/restore` | `SoftDeleteLocationCommand`, `RestoreLocationCommand` | Delete on the record | On `master` (#241); used in PR 3 |
| Lock takeover `POST /locations/{id}/lock/take-over` | `TakeOverLocationLockCommand` | takeover in the lock banner | On `master` (#241); the shared lock banner's (another session), not this item's |
| Read by record number `GET /locations/by-number/{n}` | `GetLocationByRecordNumberQuery` | a typed record # or a classic URL | On `master` (#241); not used yet: the screens address a location by id |
| Relationships `GET /locations/by-number/{n}/relationships` | `GetRecordRelationshipsQuery` | the Relationships tab | On `master` (#698) |
| A possible-duplicate check for an unsaved location (a POST, as the 1.25 spec chose for checks on unsaved forms, so typed addresses stay out of URLs and logs), matching on normalised parts | – (Blazor has none) | the search before create | Built in roadmap 1.12 PR 4b: `POST /locations/matches`; used since PR 8a |
| Users' display names: the lock holder on list rows, created by and modified by | `IUserLookupService` | names instead of "another user" | On `master` (#262): `GET /users/display-names`; used in PR 3 |
| Picklist labels by id across the jurisdiction (inactive and sibling agencies' items) | `GetPicklistItemsByIdsQuery` | labels instead of "Not in your agency's list" | On `master` (#241): `GET /picklist-items?ids=`, labels jurisdiction-wide, retired items included. Used in PR 3 |
| Filter the list by state code rather than by one agency's item id | – (Blazor has the same limit) | the state filter across the jurisdiction | not planned; noted |

Each gap is shown honestly on screen: a link to the classic page where it did the job (until
classic retirement A4 removed that page), a neutral label where it does not.

## Decisions taken

| Question | Decision | Why |
|---|---|---|
| Record URL | `/app/locations/{id}` (GUID), as incidents | The conventions skill; by-number read is a gap. Classic links use the record number |
| Filters | Always visible, applied on Search | Faster for the dispatcher and clerk than a collapsed panel; no request per keystroke |
| After a save | Release the lock (Blazor keeps it) | The same as the React incident editor; a lock held after the work is done blocks others until it lapses |
| After create | Open the record read-only, no lock; plus "Save and new" | No lock nobody asked for; batches of addresses are a clerk's real workflow |
| Possible matches | The server's matcher (roadmap 1.12 PR 8a), on leaving a field; the save asks to confirm where the agency chose so | Search before create without a request per keystroke; until PR 8a this was a contains search of the list that never blocked |
| Coordinates | Two numbers with a source (roadmap 1.12 PR 8a) | Every reader needs numbers; the text of before is only shown where nobody could read it |
| Map in read mode | "Show map", not loaded by itself | Each load sends a location to Google; the user decides |
| Map search | Our own labelled field geocoded by Google, not `PlaceAutocompleteElement` | Its input lives in Google's markup, out of reach of our label, errors and keys |
| Map pin | `google.maps.Marker` until a map id setting exists | `AdvancedMarkerElement` needs a map id; `Marker` still works |
| Route parsing | Port `StreetParser.cs` with its tests, not `LocationParseHelper.cs` | Tested, and handles post-directions |
| State on a new location | The agency's state | Texas first, any state: the default comes from the agency |

## Accessibility and keyboard

As the shell: one `PageHeader` per screen, focus to `h1` after navigation, labelled
sections, `role="search"` filters, sortable headers with `aria-sort`, phone cards that keep
every label, the error summary on a failed submit, Cancel focused in dialogs, status and
errors in live regions. Every screen is added to the axe crawl
(`scripts/demo-browser/a11y.js`): the list, a record, a record in Modify, and the new form,
at desktop and phone width, light and dark.

## Testing

- **Vitest**: the list's search schema and defaults; `locationForm` (each rule, blanks and
  spaces refused, untouched fields sent as loaded, changed blanks sent as `null`, the
  server-field map); the picklist options and labels (the foreign or retired item kept);
  the address lines; what each kind needs and sends, and the point's source; `parseStreet` (the `StreetParserTests` cases);
  the possible-match request and the 409 review; the map's fill rule by kind against a `google.maps` stub.
- **Playwright** (`web/e2e/locations.spec.ts`, against the local demo): filter, sort and
  page in the URL and restored with Back; open a record from the list; Modify, edit, Save
  and the value re-read; a client error in the summary; a second visitor reads the record
  as locked; release with unsaved changes asks; create with a possible match shown, confirmed as another place, then
  Save and new; an intersection, and places with no address; keyboard-only create; no console or CSP errors.
- The axe crawl entries above.

## Not in this item

The location picker on other screens (incident, name), the relationships view in React,
opening a location by record number (both built later, in classic retirement B3), the location index upgrade (1.12), removing the
Blazor pages.
