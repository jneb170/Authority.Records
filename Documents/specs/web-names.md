# Names in the React app

Step 4 of the migration sequence in `Documents/frontend-stack-decision.md` ("move one
read-heavy module first"), carried through to the whole Names module: name search, the
name profile, and create and edit under the record lock, at `/app/names`. Sprint track:
Front end (`Documents/sprint-2026-11.md`). Model and effort: Opus 5.5 `high`.

Read with `.claude/skills/frontend-conventions/SKILL.md` and
`Documents/specs/frontend-shell.md`, which this specification does not repeat. The
incident screens (`web/src/features/incidents/`) are the pattern; this item copies them.

## Progress

Keep this list current. A restarted session picks up from the first unchecked line.

- [ ] **PR 1. This specification** (no code), attacked by a fresh agent first.
- [ ] **PR 2. Search and profile (read).** `web/src/features/names/`: the search-first list
  (`/app/names`) and the read-only profile (`/app/names/$nameId`); picklist labels; the
  navigation entry moves to `to: '/names'`; `nameWrite` and `nameDelete` in
  `web/src/auth/permissions.ts`; Vitest, Playwright, the axe crawl.
- [ ] **PR 3. Edit under the lock.** Modify, Save and Release on the profile; the SSN
  "replace" field; Person/Business switch; the possible-duplicate review on save
  (409 `name.possible-duplicate` and `name.duplicate-blocked`); delete once
  `DELETE /api/v1/names/{id}` is on `master` (API slice A, #241).
- [ ] **PR 4. Create with search before create.** `/app/names/new`: the live
  possible-matches panel (`POST /api/v1/names/matches`), the duplicate review on submit,
  the "linked to an existing record" answer; "New name" from a search carries the search
  into the form. Needs `CreateNameResponse` in the OpenAPI document (see
  [API gaps](#what-the-api-cannot-do-yet)).
- [ ] **Item finished**: `ARCHITECTURE.md`, the conventions skill if a pattern changed,
  the roadmap's status line, report to the conductor.

## Who it is for

- **Patrol officer** (`Documents/personas.md`): finds a person by whatever a witness gave
  (part of a name, an age, a sex and race), never re-types someone the index already has,
  and enters a new person from the keyboard without leaving the search.
- **Records clerk**: dense, sortable results; a profile that shows everything on one
  screen; clear duplicate warnings with the evidence.
- **Investigator**: opens a profile quickly from a search and reads it on a phone or
  tablet as well as at a desk.

## What is on `master` and what this item uses

| Endpoint | Used for |
|---|---|
| `GET /api/v1/names` | The list: name type, name contains, sex, race, hair, eye, date of birth range, height and weight ranges, sort, page, page size |
| `GET /api/v1/names/{id}` | The profile (SSN masked `***-**-1234`) |
| `POST /api/v1/names/matches` | Search before create (identifiers in the body, never the URL) |
| `POST /api/v1/names`, `PUT /api/v1/names/{id}` | Create; save the name's details |
| `POST`, `DELETE /api/v1/names/{id}/lock`, `POST .../lock/renew` | The record lock |
| `GET /api/v1/picklists/{type}` | Sex, Race, Ethnicity, HairColor, EyeColor, SkinTone, Suffix, State (active items) |
| `GET /api/v1/locations/{id}` | The primary and secondary address lines |
| `GET /api/v1/agency/settings` | Time zone (for "today" and ages), clock, lock timeout, hotkeys |
| `GET /api/v1/auth/me` | Permissions: `name.read`, `name.write`, `name.delete`, `name.merge` |

Coming from API slice A (#241, open): `GET /names/by-number/{n}`, `DELETE /names/{id}`,
`POST /names/{id}/restore`, `POST /names/{id}/lock/take-over`,
`GET /lookups/picklist-items?ids=` (labels of inactive items). Each is used by the PR that
follows its merge; until then the screen links to the classic page for it.

## Screens

### Name search (`/app/names`)

Search-first (issue #211): the page opens on the search form, its first field focused
after in-app navigation, with the results below.

- **One search box first**, "Name", matching last or business, first and middle names
  (`nameContains`). A typed "Smith, John" or "John Smith" is sent as typed: the server
  decides how it matches; no client-side splitting that the server does not do.
- **Refine** (always visible on desktop, a disclosure on phone width): type (All, Person,
  Business), sex, race, hair, eye, date of birth from and to, **age from and to** (0 to
  120), height from and to (feet and inches), weight from and to (lb). Age is turned into a
  date-of-birth range exactly as the Blazor list does (min age sets "born on or before
  today minus min years"; max age sets "born on or after today minus (max + 1) years plus
  one day"), with "today" in the agency's time zone, and an age overrides a typed date of
  birth bound on the same side, as on the Blazor list. Filters apply on Search or Enter,
  never on each keystroke.
- **Before any search** the results show the jurisdiction's names newest first (the
  Blazor list's default), titled "Recently added". Decision 1 explains why this is not
  hidden.
- **Columns:** photo (the primary mugshot thumbnail when `primaryMugshotUrl` is set,
  `alt` naming the person; nothing when unset), record number, type, last or business
  name, first, middle, date of birth, age, lock. Sort by record number (default,
  descending), type, last name, first name, date of birth, age (`NameListSortFields`).
  Page sizes from `Pager` (25, 50, 100; default 50). A summary line says the total and how
  many filters are applied.
- **Every filter, sort and page is in the URL** (`routes.tsx`, Zod with fallbacks). The
  URL never carries an identifier; the list has no identifier filters.
- **Phone width:** cards with name as title, type badge, date of birth and age labelled.
- **"New name"** (with `name.write`, and the agency's New hotkey) opens `/app/names/new`
  carrying the searched name and the refine values that map to fields (type, sex, race,
  date of birth when the range is a single day), so an officer who did not find the person
  does not type them again (PR 4; until then it opens the classic create page).
- **The licence search** of the Blazor list is not offered (the API leaves it out on
  purpose: an identifier never travels in a URL). A "Search by licence in the classic
  view" link stays until an identifier search exists in the API (gap 1).

### Name profile (`/app/names/$nameId`)

Everything the Blazor details page shows that `/api/v1` returns, read-only in PR 2:

- **Header:** breadcrumb to the search (with the search it came from, through router
  history), the name ("Last, First Middle Suffix", or the business name), the type, age
  (from date of birth, today in the agency zone) or "Deceased", the primary mugshot, the
  record number, the lock badge, "Open in the classic view" (`/names/{recordNumber}`).
- **Merged-away banner:** a name with `mergedIntoNameId` says "Merged into name
  No. {mergedIntoRecordNumber}" with a link to that name in this app, and offers no edit.
- **Sections (cards):** Identity (names, suffix, place of birth, date of birth, deceased
  date, US citizen, unidentified); Phones (primary, work or "secondary" for a business,
  other, with extensions); Physical description (sex, race, ethnicity, height as ft and in,
  weight, hair, eye, skin tone); Identification (SSN exactly as the API returns it, FBI
  number, local number, fingerprint classification); Driver's licence (number and state);
  Modus operandi; Addresses (primary and secondary location lines from
  `GET /locations/{id}`, each linking to the location: the React location screen once the
  Locations track has it, else the classic page); Record (created and updated, in the
  agency zone and clock). A business shows no person-only section.
- **Picklist values** are shown by label. A value whose item is not in the active list (an
  item since deactivated) shows "Inactive value" until `GET /lookups/picklist-items` is on
  `master`, then its label.
- **Not yet in the API** (gaps 2 to 9): aliases, other dates of birth, identifiers, scars
  and tattoos, address history, emails, employers, description history, the mugshot
  gallery, proposed updates, merge history, linked records, relationships, print. One card
  "More in the classic view" lists them with a link to `/names/{recordNumber}` (and
  `/names/{recordNumber}/relationships`, `/names/{recordNumber}/print`), shown only to
  users the classic page would show each to (merge history and links: `name.merge`).
- **Merge** ("Merge with another name", `name.merge`) is a link to the classic
  `/names/merge?first={recordNumber}` (gap 7).

### Edit under the lock (PR 3)

- **Modify** (`name.write`, not merged away, not held by someone else) acquires the lock
  through `useRecordLock` and turns the cards into fields in place, as `IncidentScreen`
  does. Renew on input, Release with a discard confirm, unsaved-changes blocker, the
  agency's Modify, Save, Release hotkeys, `LockBanner`. A 409 lock conflict keeps the
  edits; takeover links to the classic page until slice A's takeover route merges.
- **Fields and their client checks**, each mirroring the server (comment names the
  source): last or business name required (`UpdateNameDetailsValidator`); lengths from
  `Name`'s constants and column sizes; fingerprint classification upper-cased, at most
  `Name.FingerprintClassificationMaxLength`; modus operandi at most
  `Name.ModusOperandiMaxLength`; date of birth not after today in the agency zone;
  deceased not before birth. Height is entered as feet and inches and sent as inches.
  Anything else is the server's 400, put on its field by `serverFields`.
- **SSN:** a stored SSN shows masked with a "Replace" button; replacing opens an empty
  input with "Keep current". Kept, the masked value is sent back (the API keeps the stored
  number); cleared on purpose, `null`. The full number never appears on screen once saved.
- **Person or Business:** a switch with a confirm ("Saving as a business clears the
  person-only details"); the person-only values are then sent as `null`, as the Blazor
  page does.
- **Fields this screen does not edit** (the two location ids until a location picker
  exists) are sent back exactly as loaded (`toUpdateRequest`, like `incidentForm.ts`).
- **Possible duplicate on save:** a 409 `name.possible-duplicate` shows the review panel
  (below) under the form; "Save anyway" resends with `reviewedMatchNameIds` (every match's
  `nameId`) and `notDuplicateReason`. `name.duplicate-blocked` shows the matches with no
  override.
- **Delete** (`name.delete`), once `DELETE /names/{id}` is on `master`: in edit mode, with
  a confirm whose Cancel takes focus, then back to the search with a status message.
  Restore has no Blazor button; it is not added here (decision 5).

### Create with search before create (PR 4)

- **`/app/names/new`** (`name.write`): the same field cards as edit, Person by default, the
  first field focused.
- **Possible matches while typing:** once a last or business name is entered, the form
  sends `POST /names/matches` (at most 10, the Blazor panel's number) 400 ms after the
  user stops typing in a field the check reads (type, names, date of birth, sex, licence,
  FBI number, SSN once it has 9 digits, primary phone, unidentified), only when those
  values changed, and cancels the previous request. This is the user's input, not a timer
  (no polling while idle). The panel ("Possible matches already in the index", a polite
  live region announcing only the count) lists each candidate: record number and name
  linking to its profile (new tab, so the form is kept), date of birth, strength and
  score, and the evidence for and against as text, not colour alone. "Use this record"
  opens it in place of creating (after the unsaved-changes confirm).
- **On submit:** 409 `name.possible-duplicate` → the review panel: matches with evidence,
  "I have checked these records and this is a different person or business" (checkbox),
  the reason (required when `reasonRequired`, at most 500 characters,
  `CreateNameCommand.MaxNotDuplicateReasonLength`), "Create new record anyway" resending
  with `reviewedMatchNameIds` and `notDuplicateReason`; `reasonMissing` puts the error on
  the reason. `name.duplicate-blocked` → the matches and "Open this record", no override.
- **Success:** 201 opens the new profile read-only with "Created." (decision 4). 200 with `linkedToExisting` opens the existing record with
  the notice the Blazor page gives ("This person was already in the index…", and whether
  details were proposed, listing `detailsProposed`).
- **Licence scan** (the keyboard-wedge AAMVA panel) needs slice E's
  `POST /names/licence-scan`: until then a "Scan a licence in the classic view" link
  (gap 6).

## Decisions taken

1. **Search-first, but the newest names still show before a search.** Issue #211 defers
   removing "list all" until a real agency's data is loaded, and the API allows the
   unfiltered list to every `name.read` user, so hiding it would hide what the server
   allows. The screen leads with the search and labels the unfiltered view "Recently
   added". Removing it for a large agency is a server-side choice (a per-agency setting in
   the list query), recorded on #211, not a screen rule.
2. **Routes use the name's id** (GUID), as the conventions require; the classic links use
   the record number. When `GET /names/by-number/{n}` merges, `/app/names/by-number/$n`
   redirects to the id route so a record number from paperwork opens directly.
3. **The profile and the editor are one screen** with the cards switching to fields under
   the lock, as the incident editor does, rather than a separate edit page.
4. **After create, the new profile opens read-only**, not in modify mode as the Blazor
   page does (`?autoModify=true`): the lock would otherwise be taken on every create and
   left to lapse when the officer goes back to the report. A "Modify" is one key away.
5. **No restore button**: the Blazor pages have none, and a deleted name is not reachable
   from the list. Restore belongs with a deleted-names view, out of scope here.
6. **The live match panel's delay is 400 ms** (Blazor: 300 ms over SignalR); not an agency
   setting, as it changes nothing an agency decides.

## What the API cannot do yet

For the conductor and the API track (slice E unless noted). The screen links to the
classic page for each until the endpoint is on `master`.

1. **Identifier search** (licence number and state on the list): left out of `GET /names`
   on purpose. Needs a POST search, or `POST /names/matches` without a required last name.
2. **Profile items**: aliases, other dates of birth, identifiers, scars, marks and tattoos,
   address history, emails, employers (slice E).
3. **Description history** (descriptors) (slice E).
4. **Proposed updates** and resolving them (slice E).
5. **Mugshot gallery**: list, upload, set primary, remove (slice E). The primary image is
   already shown through `primaryMugshotUrl`.
6. **Licence barcode read** and adding its address (slice E).
7. **Merge, unmerge, merge history, linked records, relink, the duplicates queue**
   (slice E).
8. **Relationships** (slice F). **Print** (Data track, 1.7).
9. **Who created and last changed the name**: `createdBy` and `modifiedBy` are user ids;
   there is no user display-name lookup. The profile shows the times only.
10. **`POST /api/v1/names` has no response schema** in the OpenAPI document
    (`CreateNameResponse` is missing), so the generated types cannot type the create's
    answer. Needs `.Produces<CreateNameResponse>(201)` and `(200)` on the route, a
    documentation-only change with a snapshot regeneration. PR 4 adds it if the API track
    has not, following the snapshot rule, and says so.
11. **Lock takeover, by record number, delete, restore, inactive picklist labels**: slice
    A (#241), in review.
12. **Choosing a primary or secondary address**: a location picker over `GET /locations`
    is possible today but belongs with the Locations track's React screens; until then the
    two ids are kept as loaded and changed in the classic view.

## Accessibility and keyboard

As the conventions: one `PageHeader`; the search is a `form role="search"`; the results a
labelled `DataTable` with `aria-sort`; the pager a labelled `nav`; matches as a list with
the count in a polite live region; the duplicate review takes focus when it appears on a
failed save or create (an `h2` with `tabIndex=-1`); every evidence item has text; the
mugshot has `alt` text; dialogs put focus on the safe choice. New, Modify, Save, Release
are the agency's hotkeys. The axe crawl covers the search (with and without results), the
profile (person and business) and, from PR 3 and 4, edit mode and the create form with
matches, at desktop and phone width in light and dark.

## Testing

- **Vitest:** the form mapping (`toUpdateRequest`, `toCreateRequest`: SSN kept, replaced
  and cleared; height feet and inches; business clears person-only fields; untouched
  values sent as loaded), the age-to-date-of-birth range in a zone near midnight, the URL
  schema's fallbacks, the match panel and review panel with an axe check.
- **Playwright** (`web/e2e/names.spec.ts`, signed in as a visitor): search by part of a
  seeded name and open the profile; sort and page; Modify, change a phone, Save, see it
  saved; a second visitor sees the lock; create a name that matches a seeded one, see the
  matches, create anyway with a reason; no console errors or CSP violations.
- **axe crawl:** the `/app/names` entries in `scripts/demo-browser/a11y.js`.

## Out of scope

- Removing the Blazor Names pages (a later step), and any change to them.
- Any `/api/v1` change except gap 10's documentation fix.
- The duplicates queue, merge and the other slice E tools as React screens: they follow
  when the endpoints exist, as a later item.
- A deleted-names view and restore.

## Notes

- Inventory of the Blazor pages: `Modules.Records.UI/Pages/Names/` (2026-11-26).
- Related: issue #211 (search-first), #128 (duplicate check), #121 (SSN masking),
  `Documents/specs/1.25-http-api-remaining.md` (slices A and E).
