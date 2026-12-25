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

- [x] **PR 1. This specification** (#251, merged 2026-11-26). Attacked by a fresh agent
  on 2026-11-26; its 12 findings are folded in.
- [x] **PR 2. Search and profile (read)** (#260, merged 2026-11-26). The name routes are
  typed, and stored picklist values are labelled through `GET /picklist-items`.
- [x] **PR 3. Edit under the lock** (#272, merged 2026-11-26), with delete, the lock
  holder's name (#262) and untouched fields sent as the newest read has them (the Locations
  screen's rule). Modify, Save and Release on the profile; the SSN "replace" field;
  Person/Business switch; the possible-duplicate review on save (409
  `name.possible-duplicate` and `name.duplicate-blocked`); unsaved changes kept and guarded
  through a lapsed, lost or failed re-lock.
- [x] **PR 4. Create with search before create** (#287, merged 2026-11-27). `/app/names/new`: the live
  possible-matches panel (`POST /api/v1/names/matches`, results shown only for what is
  typed now), the duplicate review on submit, the "linked to an existing record" answer
  (also for a role that may create but not read names); "New name" from a search carries
  the search into the form (a "Last, First" search seeds the last name; never an
  identifier). The profile's created or linked notice is said once and takes focus. The
  editor takes a lock over through the shared `LockBanner` (#265).
- [x] **Item finished** (the closing PR): the record version on save (#278: the version the
  edit began with; a 409 `concurrency` shown as a lost lock), the profile's section slot for
  other areas (`profileSections.tsx`, for protection orders, 1.18), the round 2 review nits,
  `ARCHITECTURE.md` and the conventions skill. No roadmap row tracks the React move of a
  module (step 4 of `Documents/frontend-stack-decision.md`), so the roadmap is unchanged.
  Then report to the conductor with "What the API cannot do yet".
- [x] **Shared form refresh** (after #332): the editor's refresh from the newest read and
  the version its edit began with use `useRefreshFromRead(form, latest, { paused: sending })`
  and `useEditBaseVersion` (`web/src/components/formRefresh.ts`) in place of its own copies.
- [x] **Name index detail** (classic retirement B8a): the profile's repeating detail and
  description history, read and changed on the React profile. See "As built: name index
  detail (B8a)" below.
- [x] **Proposed updates, addresses and licence search** (classic retirement B8b): see "As
  built: proposed updates, addresses and licence search (B8b)" below.
- [x] **Photos, merge history and linked records** (classic retirement B8c): see "As built:
  photos, merge history and linked records (B8c)" below.
- [x] **Classic retirement B8d**: removes the classic `NameList` and `NameDetails`
  (`Documents/classic-retirement-plan.md`, B8). See "As built: the classic name list and name page removed (B8d)".
- [x] **Possible duplicates and merging two names** (classic retirement B9): the React queue and merge
  screen, and the classic `NameDuplicates` and `NameMerge` removed. See "As built: possible duplicates and
  merging two names (B9)" below.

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

Search-first (issue #211): the page opens on the search form, with the results below.

- **One search box first**, "Part of a name" (`nameContains`, at most 100 characters and six
  words, `GetNamesPageQueryValidator`; its 400 key `Criteria.NameContains` goes on the field,
  and the screen refuses more than six words itself). Since roadmap 1.14 PR 3b (its A8,
  usability item 2) the server matches it as the search box does (`NameSearchMatcher`):
  every word the start of a word of the last, first or middle name or of an alias, "Smith,
  John" for a surname and first name, a date or year of birth beside the name, digits alone
  the record number, and with the agency's sounds-like setting on, a person whose name sounds
  like it, listed after the others. A fragment from inside a word ("ann" in Joanne) no longer
  matches (this closes gap 13). Where only organizations are listed (type `Business`, or a
  filter that keeps organizations alone), the term is read as an organization's name (1.14
  PR 6): legal-form words such as "Co" or "Inc" left out, a final S dropped, and several
  words typed whole matching a trade name, as the search box's organizations group does.
- **No identifier in the name box.** An SSN shape, or a run of five or more digits (a
  licence, FBI or local number), typed into the wrong box would go into the address: the
  screen refuses it as an error on the field and points to the driver's licence search. Business
  names with digits (7-Eleven, Route 66 Diner) search as usual. A bad age, height or
  weight is an error on its field too; nothing typed is dropped silently.
- **Refine** (a disclosure under the search box, "Refine", open by itself whenever a
  refine filter is set, so the page stays search-first at every width): type (All, Person,
  Business), sex, race, hair, eye, date of birth from and to, **age from and to** (0 to
  120), height from and to (one box each, typed as the name form's height), weight from and to (lb). Age is turned into a
  date-of-birth range exactly as the Blazor list does (min age sets "born on or before
  today minus min years"; max age sets "born on or after today minus (max + 1) years plus
  one day"), with "today" in the agency's time zone, and an age overrides a typed date of
  birth bound on the same side, as on the Blazor list. .NET's `AddYears` turns 29
  February into 28 February; the screen does the same. An "age from" above "age to" is
  sent as the Blazor list sends it (an empty result), with the description "Age from is
  above age to" under the fields, not a block. Filters apply on Search or Enter, never on
  each keystroke.
- **Focus:** as the conventions, focus goes to the `h1` after in-app navigation; the
  search box is the first Tab stop after it (and the skip link's target on first load is
  `main`, whose first control is the search box).
- **Before any search** the results show the jurisdiction's names newest first (the
  Blazor list's default), titled "Recently added". Decision 1 explains why this is not
  hidden.
- **Columns:** photo (the primary mugshot thumbnail when `primaryMugshotUrl` is set,
  `alt` naming the person; "None" when unset), last or business name, first, middle,
  type, date of birth, age, record number, lock ("Locked by you" or "Locked"; the API
  carries the holder's id only, gap 9). Sort by record number (default,
  descending), type, last name, first name, date of birth, age (`NameListSortFields`).
  Page sizes from `Pager` (25, 50, 100, 200; default 50). A summary line says the total and how
  many filters are applied.
- **Every filter, sort and page is in the URL** (`routes.tsx`, Zod with fallbacks). The
  URL never carries an identifier (SSN, licence, FBI number); the driver's licence search
  (B8b) is kept in the screen's memory only. A name fragment and a date of birth do reach browser history and proxy logs,
  as `GET /names` accepts today, the same as the Blazor list's address.
- **Phone width:** cards with name as title, type badge, date of birth and age labelled.
- **"New name"** (with `name.write`, and the agency's New hotkey) opens `/app/names/new`
  carrying the searched name and the refine values that map to fields (type, sex, race,
  date of birth when the range is a single day; never an identifier), so an officer who did not find the person
  does not type them again (PR 4; until then it opens the classic create page).
- **The licence search** of the Blazor list: built in classic retirement B8b (see "As built:
  proposed updates, addresses and licence search (B8b)").

### Name profile (`/app/names/$nameId`)

Everything the Blazor details page shows that `/api/v1` returns, read-only in PR 2:

- **Header** (since roadmap 4.13 PR 3 it says who, what, when and where at the top: `4.13-record-screens.md`,
  "As built: PR 3"; a deceased person's age is
  counted to the day they died; the rest of this line is how PR 2 of this specification built it): breadcrumb to the search (with the last search shown, kept in memory only
  and only for the user who made it), the name ("Last, First Middle Suffix", or the
  business name), the type, age (from date of birth, today in the agency zone, as .NET
  counts a 29 February birthday) and "Deceased" with the date, as the Blazor page, and
  "Open in the classic view" (`/names/{recordNumber}`). The side card holds the record
  number, the created and updated times and the primary mugshot.
- **Merged-away banner:** a name with `mergedIntoNameId` says "Merged into name
  No. {mergedIntoRecordNumber}" (or "another name" when the number is missing, as the
  Blazor page) with a link to that name in this app, and offers no edit.
- **Not found:** a bad id, a name in another jurisdiction or a deleted name is a 404:
  the not-found screen with a link back to the search. A 403 is a `ProblemMessage`.
- **Sections (cards):** Identity (names, suffix, place of birth, date of birth, deceased
  date, US citizen, unidentified); Phones (primary, work or "secondary" for a business,
  other, with extensions); Physical description (sex, race, ethnicity, height in one box (`HeightField`),
  weight, hair, eye, skin tone); Identification (SSN exactly as the API returns it, FBI
  number, local number, fingerprint classification, driver's licence number and state);
  Modus operandi; Addresses (primary and secondary location lines from
  `GET /locations/{id}`, each linking to the location: the React location screen once the
  Locations track has it, else the classic page; a 403 or 404 there affects that card only,
  saying "You cannot open this address" or "Address not found"; without `location.read`
  nothing is asked and it says "Your role cannot read locations"); Record (created and updated, in the
  agency zone and clock). A business shows no person-only section.
- **Picklist values** are shown by label, read by id through `GET /picklist-items?ids=`,
  which covers the whole jurisdiction and inactive items, as the Blazor page reads them
  (`GetPicklistItemsByIdsQuery`). Names are shared by every agency in the jurisdiction,
  and `GET /picklists/{type}` lists only the caller's agency's active items, so it gives a
  select's options, never a stored value's label. An id with no label shows "Unknown
  value", and labels that could not be read show "Could not load this value": never blank,
  never hidden (`labelFor` in `picklists.ts`).
- **Name index detail:** built in classic retirement B8a (see "As built: name index detail
  (B8a)").
- **Proposed updates and the addresses:** built in classic retirement B8b (see "As built:
  proposed updates, addresses and licence search (B8b)").
- **Photos, merge history and linked records:** built in classic retirement B8c (see "As
  built: photos, merge history and linked records (B8c)").
- **Not yet on this screen** (gaps 7 and 8; both since built, B9 and B10): print and merging two names. One card
  "More in the classic view" lists them with a link to `/names/{recordNumber}` (and
  `/names/{recordNumber}/print`; relationships moved to the React Relationships screen, linked
  from the header, in classic retirement B3).
- **Merge** ("Merge with another name", `name.merge`, not while another user holds the
  lock, as the Blazor page) was a link to the classic `/names/merge?first={recordNumber}`
  (gap 7); since classic retirement B9 it is the "Merge" card's link to the React `/app/names/merge?first={recordNumber}`. Relationships shows with `records.read`, which its query needs.

### Edit under the lock (PR 3)

- **Modify** (`name.write`, not merged away) acquires the lock
  through `useRecordLock` and turns the cards into fields in place, as `IncidentScreen`
  does. On a name someone else holds, the server refuses, and the banner names the holder
  and offers take-over where the agency allows it (PR #265). Renew on input, Release with a discard confirm, unsaved-changes blocker, the
  agency's Modify, Save, Release hotkeys, `LockBanner`. A 409 lock conflict keeps the
  edits; lock take-over is `LockBanner`'s own (PR #265; frontend-conventions, "Record locks").
- **Fields and their client checks**, each mirroring the server (comment names the
  source, `CreateNameCommandValidator` and `UpdateNameDetailsCommandValidator` in
  `Modules.Records.Application/Names/Validators/`): last or business name required;
  lengths from `Name`'s constants and the validators; height 1 to 120 inches and weight 1
  to 1000 lb as the validators; fingerprint classification letters and digits only,
  upper-cased, at most `Name.FingerprintClassificationMaxLength`; modus operandi at most
  `Name.ModusOperandiMaxLength`; deceased not before birth; date of birth not after
  today in the agency's zone (`NameDetailsRules`, since #262). Height is one box, typed as 510, 5-10, 5'10" or 70 (inches) and sent as inches (`HeightField`, the frontend-shell spec's "As built: `HeightField`"). Last, first,
  middle and place of birth are put in name case on leaving the field, as the Blazor
  pages do (`NameCaseConverter`; mirrored in TypeScript with its tests' cases). Anything
  else is the server's 400, put on its field by `serverFields`.
- **Picklist selects keep a value they do not list.** A stored value that is not among
  the agency's active items (another agency's, or deactivated) is shown as an extra
  option with its label and is sent back unchanged unless the user picks another (a
  Vitest case covers it).
- **Identifier inputs** (SSN, licence number, FBI number, local number) have
  `autocomplete="off"`, as `SsnField.razor`, so the browser does not store them.
- **SSN:** a stored SSN shows masked with a "Replace" button; replacing opens an empty
  input with "Keep current". Kept, the masked value is sent back (the API keeps the stored
  number); cleared on purpose, `null`. The full number never appears on screen once saved.
  A proposed update's SSN (B8b) shows masked too, with "Type another" and "Keep current".
- **Person or Organization** (a business name; the screens say Organization since 1.13 PR 5a): a switch with a
  confirm ("Change this name to an organization?"); the person-only values are then sent as `null`, as the Blazor
  page did. An organization with a type or a closed date cannot become a person (1.13, D2).
- **The primary and secondary address** are chosen with the shared `LocationPicker` since
  B8b; a field the user did not touch is sent as the newest read has it (`toUpdateRequest`,
  like `incidentForm.ts`).
- **Possible duplicate on save:** a 409 `name.possible-duplicate` shows the review panel
  (below) under the form; "Save anyway" resends with `reviewedMatchNameIds` (every match's
  `nameId`) and `notDuplicateReason`. `name.duplicate-blocked` shows the matches with no
  override. Each match, in both, has "Open this record" (`NameDuplicateReview.razor`).
- **A name deleted or merged while being edited**: the save's 404 or 422 is a
  `ProblemMessage`, the edits stay on screen, and the unsaved-changes blocker still asks.
- **Delete** (`name.delete`), once `DELETE /names/{id}` is on `master`: in edit mode, with
  a confirm whose Cancel takes focus, then back to the search with a status message.
  Restore has no Blazor button; it is not added here (decision 5).

### Create with search before create (PR 4)

- **`/app/names/new`** (`name.write`): the same field cards as edit, Person by default;
  focus on the `h1` as the conventions, the name type the first Tab stop after it.
- **Possible matches while typing** (only with `name.read`, which
  `FindNameMatchesQuery` requires): once the last or business name has at least 2
  characters, the form sends `POST /names/matches` (at most 10, the Blazor panel's
  number) 400 ms after the user stops typing in a field the check reads (type, names, date
  of birth, sex, licence number and state, FBI number, SSN once it has 9 digits, primary
  phone, unidentified; person-only values as `null` for a business; since 1.13 PR 5a an organization's premises
  as `locationId` and its identifiers once each is valid), as
  `NameMatchPanel.razor` does, only when those values changed, and cancels the previous
  request. This is the user's input, not a timer (no polling while idle). It is a
  mutation, not a query, so no identifier becomes a query-cache key, and nothing of it is
  kept after the form closes. A 400 shows nothing; any other failure says "Possible
  matches could not be loaded; you can still create the name", as the Blazor panel. The panel ("Possible matches already in the index", a polite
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
- **Success:** 201 opens the new profile read-only with "Created." (decision 4). A role
  that may create but not read names gets no name in the answer: the form clears and says
  "Name No. {recordNumber} created". 200 with `linkedToExisting` opens the existing record with
  the notice the Blazor page gives ("This person was already in the index…", and whether
  details were proposed, listing `detailsProposed`).
- **Licence scan** (the keyboard-wedge AAMVA panel, roadmap 2.1): `LicenceScanPanel` posts the scanner's text to
  `POST /names/licence-scan`, clears the box at once and fills the form from the answer (a field the card left empty
  keeps what was typed). The server's reason shows when a card cannot be read. The card's address is added after the
  create with `POST /names/{id}/licence-address` when its box is ticked, never for a name automatic linking used; a
  refusal keeps the new name and says so.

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

## As built: name index detail (B8a)

`web/src/features/names/profile/` (`NameIndexDetail.tsx`, `profileDialogs.tsx`, `profileApi.ts`,
`BusinessPicker.tsx`), mounted under the profile's cards in `NameScreen.tsx`, ports the Blazor
`NameProfilePanel`:

- **Read:** one card, "Name index detail", over `GET /names/{id}/profile` (`name.read`), with a
  section per kind: aliases ("Trade names and aliases" for a business), other dates of birth,
  identifiers, scars, marks and tattoos, address history, e-mail addresses, employment and the
  description history. A business shows aliases, identifiers, addresses and e-mail addresses only
  (the server refuses the person-only kinds on one). Each entry says when it was recorded, by whom
  for a user who may read display names (`records.read`, as the record card), and the report it
  came from, linked by its `by-number` address when the reader may see it (otherwise "a report
  (type) you cannot open"). An address links its location's `by-number` address; one the server
  withholds (no `location.read`) says "An address your role cannot read". An employer linked to a
  business links that name.
- **Change:** only while the user edits the name (holds its lock) and may write it, as the Blazor
  panel's `CanModify`: Add, Correct and Remove per entry, each saved at once in a dialog
  (`FormDialog`) and put in the cache from the profile the server answers; otherwise a writer is
  told "Press Modify to add, correct or remove these details". Remove asks first; the server keeps
  the entry in the name's history. Each change counts as activity on the lock. The dialogs check
  what the commands' validators check (required fields, lengths, no date after the agency's today,
  an end date not before its start, a date of birth after 1900) and put the server's validation
  errors on their fields. An identifier that matches another name (409 `name.possible-duplicate`)
  shows the shared `DuplicateReviewPanel` in the dialog, and Save anyway sends the review. An
  address is chosen with the shared `LocationPicker` (`location.read`, and `location.write` to
  create one); an employer is typed, and may link a business found by name (`BusinessPicker`,
  `POST /names/search` with `nameType: Business`). Add address is not offered without
  `location.read` (the section says why); an address already on the name can still be
  corrected. A refused save puts the focus on the first field marked invalid
  (`useFocusFirstInvalid`, moved to `web/src/components/` from the admin screens). An add
  the name already had answers that entry, and the screen says so ("already on the name");
  after a Remove the focus goes to the section's heading. Once the lock is let go, lapses or is
  lost, an open dialog or Remove question is withdrawn (as the panel's form was). The identifier
  type list leaves out the Social Security types the server refuses (`SOC`, `SSN`, a label
  naming it), and a number written as an SSN is refused before sending; a duplicate review is
  dropped once the type or number changes, so Save anyway never sends a review of another value.
- **Description:** "Record a description" (person only) sends `PUT /names/{id}/descriptors` with the
  date (today by default) and any of height (the same one box), weight, hair, eyes and skin tone; at
  least one is needed (a description already in effect on that date records nothing, and the
  screen says so). The newest entry changes the name, so the profile reads the name again; the
  form takes the new values where the user has not changed them (the dialog stays busy until
  that read lands, so the name's Save cannot go out over the replaced version meanwhile), and the save that follows is
  checked against the version the description made when nothing else had moved it (the Blazor
  page's `OnProfileDescriptorsChangedAsync`).
- **Not carried over:** the panel's per-row table layout (entries are cards, which fit a phone).

## As built: proposed updates, addresses and licence search (B8b)

- **Proposed updates** (`web/src/features/names/proposals/`: `ProposedUpdates.tsx`,
  `proposalValues.ts`, `proposalsApi.ts`), as the Blazor page's "Proposed update" cards: one
  card, "Proposed updates", under the other areas' sections (warrants stay first), over
  `GET /names/{id}/proposed-updates` (`name.read`), shown only when one waits and never on a
  merged-away name (the server shows them on the survivor). Each says when it was entered (the
  agency's zone and clock) and by whom for a reader of display names (`records.read`), numbered
  when there are several ("Update 1 of 2", since two can share the minute and the user), why
  (automatic linking matched the FBI number), and a table of each detail it holds: what the
  record holds now and what was entered. Picklist values by label, read with the record's; an
  SSN only as the API answers it, both masked. With `name.write` (not merged away, no refused
  stale save, not taken over, no save under way): **Copy into the record** takes the lock
  (Modify) unless held, and then, with nothing unsaved, reads the name again and begins the edit
  from that version (the holder may have saved meanwhile; the Blazor page's
  `StartModifyModeAsync` reloads the same way). It puts only the proposal's details over the
  form's, each marked changed (a phone is its number
  and extension together, as the Blazor page copies them), and says, focused, that they are in
  the form and the save applies them. The save then marks the proposal applied
  (`POST /name-proposed-updates/{id}/resolve`, `applied: true`) after `PUT /names/{id}` and
  before the release, while the lock the server checks is still held; "Saved." says it was
  applied, and a refusal there says the name was saved but the proposal could not be marked
  applied (it stays waiting). Released, discarded or replaced by the newest version unsaved,
  the proposal waits again. **Dismiss** asks first ("Dismiss these details?", or "Dismiss update
  2 of 3?" when there are several; Keep takes focus), needs no lock, and says, focused, that the
  record was not changed.
- **A proposed SSN** goes into the form as the proposal's id and masked value
  (`ssnProposalId`, `ssnProposalMasked`), never digits: the SSN field shows it masked with
  "Type another" and "Keep current", and the save sends the masked value with
  `socialSecurityNumberProposalId` (1.25 PR 12a), so the server takes the number, which never
  leaves it in full. A business sends neither.
- **The primary and secondary address** (`AddressFields` in `nameCards.tsx`): two shared
  `LocationPicker`s under the lock (search, choose, clear, or a new location with
  `location.write`; `location.read` to search, or the picker says why and the stored ids go
  back as read). Read only after a lapse or a lost lock, they show as the form holds them. The
  server checks a new address is a location in the jurisdiction.
- **The driver's licence search** (`LicenceSearchForm` in `NameListScreen.tsx`): "Search by
  driver's license" opens a small form (the whole number, upper-cased and trimmed, at most 50
  characters, and a state from the agency's list, or any). It sends `POST /names/search` with
  `driversLicenseNumber` and `driversLicenseStateId` only (`nameLicenceQuery`, not cached once
  nothing shows it): the number is never in the URL or the history entry, so Back or a reload
  forgets it. Its results replace the name search's, sorted and paged in the screen's memory,
  with no export, until Clear or any change of the name search. The server matches the whole
  number ignoring case and audits the search with the number masked.
- **Not carried over:** the Blazor proposal card's warning colours (a card like the others),
  its location mini maps (the React picker has none, as elsewhere), and the Blazor list's
  licence filters combined with the name and other filters, or a licence state alone: the
  licence search here is the whole number (and its state), on its own, because the name
  search's filters are kept in the address and history, where the number may not go.

## As built: photos, merge history and linked records (B8c)

No server change: the three cards use the routes of 1.25 PR 12b and 12c.

- **Photos** (`web/src/features/photos/`: `RecordPhotos.tsx`, `PhotoDialog.tsx`, `photosApi.ts`, shared with the
  arrest since classic B11a; they were `NameMugshots.tsx` and `photos/` under names), as the Blazor
  `MugshotGallery`: shown to a reader of `records.read` (the gallery and the image route need it), the
  primary photo large and the others as thumbnails. While the user edits the name (holds its lock) and
  may change its photos (`records.write` and `name.write`, the name not merged away, no refused stale
  save, not taken over), each photo is listed with "Make primary" and "Remove" (Remove asks first, and
  says another photo becomes the primary one when it was), and "Add a photo" opens a dialog: one JPEG,
  PNG or WebP of at most 5 MB, chosen with a button or dropped (`FileField`), and "Make it the primary
  photo" (the first photo on a name is the primary one, and the dialog says so). The upload is one
  multipart `POST /names/{id}/mugshots` through `postFormWithProgress` (its progress said, a "Stop
  sending" button), and the gallery it answers is shown without another read; the type and size checked
  before sending are a hint, the server reads the kind from the bytes. Each change is saved at once,
  counts as activity on the lock, and reads the name list again (its thumbnail is the primary photo).
  Otherwise a writer is told "Press Modify to add, change or remove photos". Once the lock is let go,
  lapses or is lost, an open dialog or question is withdrawn and an upload under way stops. A refusal
  of Make primary or Remove (another user's lock) is shown, the photos are read again and the focus goes
  to the card's heading. A refused upload (the server's check of the file) is shown in the dialog, which
  keeps the file; a sending stopped or failed reads the photos again, since the server may have kept the
  photo. A photo change does not move the name's version, so the name's own save is unaffected, and a
  change's notice goes when the edit ends (a refusal stays).
- **Merge history** (`merges/NameMergeHistory.tsx`), as the Blazor `NameMergeHistory`: nothing until the
  name took part in a merge (`GET /names/{id}/merges`, `name.read`), on either name's profile, the
  retired one's too. Each merge says which record was merged into which (each linked by its
  `by-number` address), when (the agency's zone and clock) and by whom for a reader of display names
  (`records.read`), the reason, the evidence's descriptions, and when an undone merge was undone, by
  whom and why. A holder of `name.merge` undoes a merge the server says can be undone (`canUndo`) with
  "Undo merge": a dialog asks the reason (required, at most 500 characters, kept with the merge) and
  says what comes back (once sent, it stays open for the answer: Escape and a press outside wait), then `POST /name-merges/{mergeId}/unmerge`; the result says how many links and
  rows went back, how many fields were put back and how many were kept, every query is read again (the
  name, its details and photos, the other areas' sections and the lists) before the dialog closes, and the
  focus goes to the card's heading. A failed read again (the window refocused) keeps the history shown,
  with the problem above it; the linked records do the same. **Not while the name is edited** (the lock held, or changes not saved): the undo may put
  back the survivor's own fields, which would leave the edit's save refused as stale, so the card says
  "Save or release the name to undo this merge" (the Blazor page offered it in Modify mode and reloaded
  its form).
- **Linked records** (`merges/NameLinks.tsx`), as the Blazor `NameLinksPanel`: for a holder of `name.merge`,
  not on a name merged away (its records moved to the survivor), `GET /names/{id}/links`: the user's
  agency's records that point at the name, of the types they may read (the server decides, and an empty
  list names no type), each linked to its record (an address under `/app` opens in the app, an arrest's
  classic page until B11) with its date as the calendar date it holds, as the Blazor panel showed it.
  "Move to another name" opens a form in the entry: a person found in the name index (the arrest
  screens' `NameSearch`, people only, as the Blazor `NameSearchModal`), or a new one (`NewNameDialog`,
  with `name.write`), never this same name, and a reason (required, at most 500 characters); `POST
  /names/relink` moves the record's link and keeps its snapshot of the person. The result names the new
  name's number, every query is read again and the focus goes to the card's heading. A link the server
  withholds (a victim's pseudonym, roadmap 1.27) names no record and offers no move. A protection
  order's party or a warrant's subject offers no move without `protection-order.write` or
  `warrant.write` (the server refuses it whatever the name): the entry says which permission it needs.
  The server's validation errors for the reason or the name chosen (a 400's `errors`) go on their fields,
  any other refusal beside the form (only a validation error goes on a field, as on every screen): the
  name chosen already on the report, a business where a person is needed. The form stays, "Moving…",
  until the list is read again, so the moved record is never offered again meanwhile. The form
  takes the focus (its name search) when it opens and gives it back to its button on Cancel, counts as
  unsaved once a name is chosen or a reason typed (leaving asks first, "Leave without moving the
  record?", except while the move is sent), and keeps the name screen's keys to itself: Save moves the record, and Release, New
  and Modify stop there, so Escape never releases the name's lock while a reason is typed.
- **Pin:** not offered on a name merged away (the header showed it, and the server's pinnable records
  leave merged names out, so its state could not be read); the survivor is the record to pin.
- **Not carried over:** the Blazor gallery's collapsed section and its several files in one choice (one
  photo a dialog, as the attachments' upload), the merge history's undo in Modify mode (above). The
  "More in the classic view" card kept print (B10) and merging two names (B9; print only since B9).

## As built: the classic name list and name page removed (B8d)

- **Removed:** `NameList` (`/names`) and `NameDetails` (`/names/{n}`), with the components only they used
  (`NameProfilePanel`, `NameMergeHistory`, `NameLinksPanel`, `NameProtectionOrders`, `ExportCsvButton`,
  `ListLockCell`), `EditNameViewModel`, `NameProfileService`, and the `INameService` and
  `INameIndexReviewService` methods only they called. The MediatR requests stay, as the API sends them;
  `GetNamesByJurisdictionQuery`, which nothing sent before, is left for the cleanup PR.
- **Redirects** (`ClassicRedirects`): `/names` to `/app/names` and `/names/{n}` to `/app/names/by-number/{n}`, both
  with no policy, as the pages named none (reading names is the requests' `name.read`, as on the React screens), the
  number named `NameRecordNumber`. The list read no query parameter; the page's `?autoModify=true`, which only the
  create form removed in A2 sent, is not passed on, so the name opens to read. `/names/duplicates`, `/names/merge` and
  `/names/{n}/print` stayed classic pages (the first two until B9); `ClassicNavigation` now matches a removed route only
  when its `long` values are numbers, so a navigation in code to those two words stayed in the Blazor router until B9
  made them redirect rows too. As in A4, a signed-in user without
  `name.read` no longer leaves a `Denied` row: the pages' requests were refused and recorded, while the React screens
  answer "Page not found" without asking.
- **Links:** the classic menu's Names entry is a plain link to `/app/names`, lit on the classic name pages left; the
  arrest page's suspect, the duplicate queue's and the merge page's names, and the audit log's name rows
  (`AuditLogQueryExecutor`) link `/app/names/by-number/{n}`. The React name lost "Open in the classic view" and "The
  full record"; its "More in the classic view" card kept print and merging two names (until B9 and B10).
- **Deploy check:** `check-deploy.js`'s classic step opens the arrest page of the first arrest listed and its print
  dialog (the circuit proof), in place of the name search (until B11b removed that page: the step now negotiates with
  the Blazor hub and completes its WebSocket handshake).

## As built: possible duplicates and merging two names (B9)

One server change, additive: the queue's page says when its last-scan counts may be withheld
(`lastScanCountsWithheld`): a reviewer from whom a juvenile-only name is hidden (D15) is given 0s that are
not counts. The flag is true when the counts given are all 0 after a scan and the reviewer does not see every
name, as the classic page decided on screen; it is worked out from the counts and the reviewer's access only,
so it says nothing the counts did not about whether a hidden name exists. The rest uses the routes of 1.25 PR 12c.

- **Queue** (`/app/names/duplicates`, `duplicates/NameDuplicatesScreen.tsx`, `name.merge`, as the page's
  policy): tabs "To review" (with the open count), "Not the same", "No longer matching" and "Merged", the
  tab and page in the address (`?status=dismissed&page=2`; none for the first tab and page). Each pair is
  a card: "No. A and No. B", its strength and score, when it was found and last seen, when and by whom it
  was reviewed (the reviewer named only to a holder of `records.read`, as `GET /users/display-names`
  needs), both names with their dates of birth (each a link to the name, in a new tab, for a reader of
  `name.read`) and the evidence, each line marked as for, against or a note in words as well as an icon.
  An open pair with both names there offers "Compare and merge" (to the merge screen with both numbers)
  and "Not the same"; a set-aside pair offers "Put back on the queue". One decision at a time: the pair
  says "Saving…" until the queue is read again. "Scan now" runs the incremental scan and says what it
  checked, added and took off, or that a scan is already running. The last scan's time is always shown;
  its counts only when not withheld. A page past the end (a pair decided on the last page) goes to the
  last page. Times are in the agency's zone and clock.
- **Merge** (`/app/names/merge?first=&second=`, `duplicates/NameMergeScreen.tsx`, `name.merge`): two
  record number fields ("Compare" puts them in the address, or reads the same pair again), then
  `POST /names/merge-preview`. The lower number survives unless the reviewer picks the other ("Which
  record survives?", each choice with its name, date of birth and the counts of what is linked to it,
  null counts left out: the server gives null for a kind the reviewer may not read); each field that
  differs is a choice of the two values, by default the survivor's, or the other's where the survivor's is
  blank (as the classic page), and the ones taken from the retired record are sent as `fieldsFromRetired`. The
  preview's problems (locked, merged away, another type) are shown and the merge button is disabled while the
  server says it cannot merge, or while the record number fields say other numbers than the two shown (until
  they are compared or put back). Compare of the same two reads them again, after a merge too. A reason is required
  (500 characters); "Merge No. R into No. S" asks first ("Merge names?") and then `POST /names/merge`; the
  result says what moved and what was kept, with a link to the survivor and back to the queue, and takes
  focus. A refusal shows its problem, reads the preview again and gives the focus back to the merge button; a
  reason error goes on the field.
  Leaving with a survivor picked, a field picked or a reason typed asks first ("Leave without merging?"), but not
  while the merge is being sent (the server finishes it either way; the name's merge history then shows it).
- **Name screen:** a "Merge" card links the merge screen with the name's number filled in, for a holder
  of `name.merge`, when the name is not merged away and nobody else holds it. The "More in the classic
  view" card kept print only, until B10 replaced it with Print report. The menu's "Possible duplicate names" is a React route.
- **Removed:** `NameDuplicates` (`/names/duplicates`) and `NameMerge` (`/names/merge`), the
  `INameIndexReviewService` methods only they called (the nickname ones stay) and the
  `.name-duplicate-side` rule. `NameDuplicateReview` stays (the name search dialog uses it).
- **Redirects** (`ClassicRedirects`): `/names/duplicates` to `/app/names/duplicates` and `/names/merge` to
  `/app/names/merge`, both under `name.merge` as the pages were, so a role without it still gets a `Denied`
  row naming the route. The merge row passes on `first` and `second` (each only as a short word; the React route
  reads numbers only); the queue read nothing
  from its address. The classic menu's entry links the React queue.

## As built: the name print (B10)

The classic print page (`NamePrint`, a browser-printed sheet under `PrintLayout`) went; the name record prints as a
PDF, as the incident, arrest and case do (the owner's ruling of 18 December, `Documents/rulings/classic-retirement.md`):
it reuses the tested report drawer and button, keeps the pseudonym withholding on the server, and needs no print
layout in the React app.

- **Server:** `PrintNameReportCommand` (`Printing/Reports/`, by id or record number, `records.print` then `name.read`)
  reads the name through the query its screen uses, so a name the user may not see (D15) is not found, and builds a
  `RecordReport`: identity, physical description, identification (the SSN's last four only, as the page printed it),
  driver's licence and the record's created and changed times; a business prints its name and the record only. A
  merged record says it was merged, without naming the name it went into. It is logged (`RecordOutputs.NamePrint`, now in the format `Pdf`, with each section printed), and a
  person under the agency's adult age marks the print as juvenile, as the other prints do. Where the agency's screens
  show pseudonyms (`PseudonymOnScreens`; the name print follows the screens), a victim with a pseudonym in force (roadmap
  1.27), or a record merged into one (`ScreenPseudonyms.ForNameAsync` now follows a merged record to its survivor), is printed without their name, date and place of birth, identifiers, licence or record number,
  in the label and so the file name too; the pseudonym is named only to a printer who may see the true name, as the
  page decided. `RecordNamePrintCommand` and `RecordedPrint` went with the page.
- **API:** `POST /names/{id}/report` and `POST /names/by-number/{n}/report` (`OutputApiEndpoints`), the body's
  `recipient` printed on it; `sections` must be absent or empty (400 otherwise).
- **React:** the name's header has Print report (`PrintReportButton`, offered with `records.print` and `name.read`;
  it prints the saved record and says so while there are unsaved changes). The "More in the classic view" card went.
- **Redirect:** `/names/{n}/print` lands on `/app/names/by-number/{n}` under `name.read` and `records.print`, the
  page's two policies, so a role without `records.print` still gets the role message and a `Denied` row naming the
  name. Arriving prints nothing: the page printed as it opened, the screen when asked. `PrintLayout` and
  `wwwroot/js/print.js`, used by this page only, went too.

## What the API cannot do yet

For the conductor and the API track (slice E unless noted). The screen links to the
classic page for each until the endpoint is on `master`.

1. **Identifier search** (licence number and state on the list): done in classic retirement
   B8b over `POST /names/search` (the number in the body), kept in the screen's memory only.
2. **Profile items**: aliases, other dates of birth, identifiers, scars, marks and tattoos,
   address history, emails, employers: done (the API in slice E, the screen in classic
   retirement B8a).
3. **Description history** (descriptors): done, as item 2.
4. **Proposed updates** and resolving them: done (the API in 1.25 PR 12a, the screen in
   classic retirement B8b).
5. **Mugshot gallery**: list, upload, set primary, remove: done (the API in slice E, #373; the display
   as a photo card, #418; the changes in classic retirement B8c). Five demo names have synthetic
   placeholder photos (#432).
6. **Licence barcode read** and adding its address (slice E).
7. **Merge, unmerge, merge history, linked records, relink, the duplicates queue**
   (slice E): the merge history with its undo and the linked records with their move are done in
   classic retirement B8c; merging two names and the duplicates queue in B9.
8. **Relationships** (slice F). **Print** (Data track, 1.7).
9. **Who holds the lock, who created and last changed the name**: done by #262,
   `GET /users/display-names` (needs `records.read`). The list and the profile name the
   holder and the profile the author and last editor; without `records.read` they say
   "Locked" and show the times only.
10. **Response schemas for the name routes**: done by #241, which added them to the
    OpenAPI document, so the generated types now cover `GET /names/{id}`, `PUT /names/{id}`
    and `POST /names`. The 409 duplicate body
    (`matches`, `blocked`, `reasonRequired`, `reasonMissing`) is typed in
    `web/src/features/names/DuplicateReview.tsx` from `ApiProblems.PossibleDuplicate`, as the
    lock fields are in `web/src/api/problems.ts`.
11. **Lock takeover, by record number, delete, restore, inactive picklist labels**: in the
    API since slice A (#241). Delete and inactive labels are used here; takeover comes with
    the shared `LockBanner` (#265), and restore has no button (see Decisions).
12. **Choosing a primary or secondary address**: done in classic retirement B8b with the
    shared `LocationPicker`.
13. **A search by full name or alias**: done by roadmap 1.14 PR 3b's first part (A8): the
    Names list and search use the search box's name matcher, which splits "John Smith" into
    words and searches aliases.
14. **"Date of birth not after today"**: done by #262 (`NameDetailsRules`); the screen
    keeps the same check before sending.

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
  and cleared; height as typed to inches; business clears person-only fields; untouched
  values sent as loaded; a picklist value not in the options kept), name case, the
  age-to-date-of-birth range in a zone near midnight and on 29 February, the URL schema's
  fallbacks, the match panel and review panel with an axe check.
- **Playwright** (`web/e2e/names.spec.ts`, signed in as a visitor): search by part of a
  seeded name and open the profile; sort and page; Modify, change a phone, Save, see it
  saved; a second visitor sees the lock; create a name that matches a seeded one, see the
  matches, create anyway with a reason; a stale link to an unknown id shows not found; no
  console errors or CSP violations.
- **axe crawl:** the `/app/names` entries in `scripts/demo-browser/a11y.js`.

## Out of scope

- Removing the Blazor Names pages (a later step), and any change to them.
- Any `/api/v1` change except gap 10's documentation fix, if the API track does not make
  it.
- The duplicates queue, merge and the other slice E tools as React screens: they follow
  when the endpoints exist, as a later item.
- A deleted-names view and restore.

## Notes

- Inventory of the Blazor pages: `Modules.Records.UI/Pages/Names/` (2026-11-26).
- Related: issue #211 (search-first), #128 (duplicate check), #121 (SSN masking),
  `Documents/specs/1.25-http-api-remaining.md` (slices A and E).
