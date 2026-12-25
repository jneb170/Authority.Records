# Arrests in the React app

The arrest screens in the React app at `/app/arrests`, to parity with the Blazor arrest pages
(`Modules.Records.UI/Pages/Arrests/`), with the workflow improved where it helps the people who use them.
Sprint track: Front end (`Documents/sprint-2026-11.md`). Model and effort: Opus 5.5 `high`. These are screens over
existing endpoints and add no permission, audit or API change. An arrest report is a legal record, so every slice
gets the rule book's independent review.

Read this with `.claude/skills/frontend-conventions/SKILL.md` and `Documents/specs/frontend-shell.md`, which it
does not repeat. `web/src/features/incidents/` and `web/src/features/locations/` are the patterns it copies. The API
is `Modules.Records.UI/Api/ArrestApiEndpoints.cs` (PR #266) and its tests, `Modules.Records.UI.Tests/Api/ArrestApiTests.cs`.

## Progress

Keep this list current. A restarted session picks up from the first unchecked line. Each PR goes through `/ship`
with the rule book's changes. After every merge of `master`, re-check `web/openapi/v1.json`, the shared
`LockBanner` (#265) and the incident session's pickers (`SearchComboBox`, `LocationPicker`, the charge picker).

- [x] **PR 1. This specification** (#273, merged 2026-11-26, no code), by itself. Attacked by a fresh agent on
      2026-11-26; its findings are folded in (see [Review of this specification](#review-of-this-specification)).
- [x] **PR 2. List and record, editing the arrest's own fields under the lock** (#280, merged 2026-11-26).
  - `/app/arrests`: filters, sort and page in the URL; mugshot thumbnail; lock holder.
  - `/app/arrests/$arrestId` and `/app/arrests/by-number/$recordNumber`.
  - The details fields (arrest number, arrested at, arrest type) and the arrestee snapshot, under the lock, with the
    SSN keep-or-replace.
  - The charges, incidents and narratives shown read-only.
  - Navigation entry, router line, permission names, Vitest, Playwright and axe crawl entries.
- [x] **PR 3. The arrestee and the incidents, under the lock** (#289, merged 2026-11-26). One open thread for the
  owner: the incident search sends the start of an SSN typed without separators (API gap 13).
  - Change the arrestee (name search, `SearchComboBox`); the server copies the snapshot on save.
  - Link and unlink incidents (incident search), make one primary; staged and sent in the one save, reconciled with
    the newest read; a refusal for an incident under review shown on the Incidents section, naming the staged
    incidents that wait for review.
- [x] **PR 3b. Location and charges, under the lock** (#301, merged 2026-11-27), with the shared `LocationPicker`, `ChargePicker`
  and `useDebounced` from `web/src/components/` (#282).
  - The location: the shared picker in Modify (search, or a new location), a form field sent as typed or, untouched,
    as the newest read has it; read mode shows its address, linked to its record.
  - Charges staged as adds and removes, with undo, filtered to the arrest date. Once the arrest date changes, a staged
    charge whose catalogue dates leave out the new date is marked "Not in effect on {date}" (a warning; the save does
    not check it). It is never marked for the date the search offered it for: the server chose it for that date.
  - Record versions (#278): the save sends `expectedVersion` from the read the edit began from, so a save over
    someone else's (made while this user's lock had lapsed) is refused. A 409 `concurrency` ends the edit as a lost
    lock does: the lock is released, the values stay on screen read only, Save and Modify go, focus moves to the
    message, and "Show the newest version" resets the form.
- [x] **PR 4. New arrest** (#311).
  - `/app/arrests/new`, and `?incident=<id>` from an incident.
  - One screen: arrestee, time, number, type, primary and other incidents, location and charges, saved in one press.
  - "Create and start another"; New (button and hotkey) opens it.
- [x] **PR 4b. A new name from the new-arrest form** (#347). "New name…" (name.write): last, first, middle,
  date of birth, sex and race; the index searched first (`POST /names/matches`) with a match to choose instead; the
  create carries the matches passed over, and the server's duplicate check is the shared review panel
  (`components/DuplicateReview.tsx`, `api/names.ts`, #315). Also: a link refused for a voided or archived incident
  (`incident.link.voided`, `incident.link.archived`, #317) is named and marked on its row from the refusal's
  `incidentId`, and the pickers leave out archived incidents as well as voided ones.
- [x] **PR 5a. Lifecycle** (#327). Open, Finalize, Close, Archive (once final), Delete for a draft, with Undo on
  the list. Outside edit mode, and only while nobody else holds the lock.
  - After a delete no read of the arrest runs again: each one's `enabled` asks the cache when a fetch is decided
    (`unlessDeleted`, `api.ts`), and Undo clears the mark.
  - A save refused for a link to a voided or archived incident (`record.voided`, `record.archived`) is shown on the
    Incidents section in the server's words, everything staged kept.
  - A newer read never wipes an edit the last render had not shown (`keepDirtyValues`, `keepDirty`).
- [x] **PR 5b. Narratives** (#335), on the shared narratives card (`components/NarrativesSection.tsx`, #318):
  add, edit under the narrative's own lock, delete, while the arrest is being edited in Draft or Open
  (`arrestNarratives.ts`). The record's refresh and edit version move onto the shared `formRefresh` hooks.
- [x] **PR 5. Lifecycle and narratives**, split into 5a (#327) and 5b (#335) above.
  - Lock take-over is the shared `LockBanner`'s (#265, on `master` since PR 3): the record passes `holder.userId`, has no
    classic take-over link, and leaves lock refusals on save to the banner.
- [x] **PR 6. "Not in effect" asks the server** (after #353). The charge warnings on the record and the new-arrest
  form come from `GET /charges/in-effect` (`useChargesInEffect.ts`), not from a charge's raw dates, which wrongly
  flagged the first state list's rows; linked charges are checked too, and a failed check says so.
- [x] **Waiting on the API track** (the conductor, 2026-11-26), not worked around on the client. On `master` and used:
  - #278, record versions: every save sends `ExpectedVersion` (since PR 3b).
  - API PR 6: archive under the transition rules, column-width checks on every arrest string, `canTakeOver` in the
    lock refusal (the shared `LockBanner`).
- [ ] **On `master` but not used yet**, left to whoever takes the arrests screens next:
  - `arrestTypeId` and `chargeIds` on create: the create still adds the type and charges with a second save
    (`needsFollowUpSave` in `createArrest.ts`, the `partly-saved` outcome), which these can replace.
  - `arrestedAtTimeUnknown` on the save (sent as `null`; the create sends it). (`refreshAtTimeOfName` is sent by "Copy
    from the name record" since classic retirement B11a.)
  - `arrestedAtUtc`, `arrestedAtTimeZoneId` and `lockExpiresAtUtc` on `ArrestDto` (nothing reads them).
- [ ] **Still to come from the API track:**
  - A deleted-arrests list (the list has no deleted view; Undo after a delete is the only way back here). Served
    since 1.25 PR 8 (#697): `GET /arrests/deleted` and `POST /arrests/deleted/search` (`arrest.delete`, within its
    scope; the list's parameters and rows). The screen's "show deleted" view is still to build.
  - API PR 9: the allowed lifecycle actions with refusal reasons are on `master` (#364, `GET /arrests/{id}/actions`),
    but `arrestActions` in `lifecycle.ts` still decides the screen's actions; switching it over is left.
  - Mugshot routes: on `master` with the names slice (#373); the arrest screen manages the photos since classic
    retirement B11a (see [As built: classic retirement B11a](#as-built-classic-retirement-b11a)).
- [ ] **Item finished.**
  - [x] `ARCHITECTURE.md` updated (the arrests line under "Screens so far"); the conventions skill needed no change.
  - [ ] Report to the conductor, with the API gaps above, once this PR merges.

PRs 3 to 5 follow whichever shared pieces merge first; the order above is the preferred one.

## As built: classic retirement B11a

What only the classic arrest page (`ArrestDetails.razor`) still offered moved here, so classic B11b can remove it:

- **Copy from the name record** (the classic "Copy current Name"): in the snapshot card while the arrest is edited, for
  a reader of names (the server copies under `name.read`) and only with no other arrestee staged. It is staged like a
  link (`StagedLinks.refreshSnapshot`, links.ts), counts as an unsaved change, and Save sends
  `refreshAtTimeOfName: true` with no `atTimeOfName` (`toUpdateRequest`), so the server copies the details afresh.
  Until then the card says the details will be copied again and offers "Keep the details recorded"; with edits to the
  details it asks first ("Discard your changes to the arrestee's details?") and discards them. Choosing another
  arrestee drops a staged copy (that person's details are copied anyway).
- **Photos** (the classic `MugshotGallery`): the shared `RecordPhotos` card (`web/src/features/photos/`, moved from
  the name screen's B8c gallery and given an owner: a name or an arrest), over `/api/v1/arrests/{id}/mugshots`. Shown
  to `records.read`; added, made primary and removed, each saved at once, while the arrest is edited, for
  `records.write` and `arrest.write` on a Draft or Open arrest (the server's `MugshotOwnerRules` decide: free on a
  draft, the editor's lock afterwards, never once closed). A change reads the arrest again (its header and the list
  show the primary photo).
- **NIBRS** (the classic `ArrestNibrsSection`): the citation's `ArresteeNibrsSection` with an arrest owner
  (`arrestNibrs.ts`): DE 43 and 45 to 52 edited while the arrest is edited, the linked incidents' "reported as its
  arrestee" switches, the apprehension's other records (each opening its React screen's section), the findings and a
  Group B report's status with the state's acceptance and deletion. Its lists come from a new
  `GET /api/v1/arrests/nibrs/code-lists` (`GetArrestNibrsCodeListsQuery`, `arrest.read`, a reference read), so an
  arrest's reader needs neither `incident.read` nor `citation.read`. NIBRS fields typed and not saved hold Release
  ("Discard your changes?") and leaving the screen, as on the citation.
- The NIBRS work queue, the submission screen's items, the incident's arrestee rows and the citation's NIBRS section
  open an arrest at `/app/arrests/{id}#sec-nibrs`, no longer the classic page.
- Without `name.read`, an arrest with no linked name says someone who can search names must choose the arrestee (the
  classic page's name search needed `name.read` too, classic retirement plan finding 14), with no classic link.
- Left for B11b: the header's "Open in the classic view", the page itself, its redirect rows and the server links
  (`GetNameLinksHandler`, `AuditLogQueryExecutor`) to `/arrests/{n}`.

## As built: classic retirement B11b

The classic arrest page, the last classic record page, is removed:

- `/arrests/{n}` and `/incidents/{i}/arrests/{n}` are `ClassicRedirects` rows to `/app/arrests/by-number/{n}` under the
  page's `arrest.read` policy, the number named `ArrestRecordNumber` (and the incident's `IncidentRecordNumber`), so a
  refusal names the arrest first and then the incident, as the page's did. The page's `?autoModify=true` (read as the
  page bound it) becomes `?modify=1`, which the `by-number` route now carries on to the arrest's own address
  (`ArrestByNumberScreen`); nothing else the address carried is passed on.
- `?modify=1` on arrival goes through Modify (`modifyOnArrival`), not a plain lock: an approved arrest report asks why
  first, as the Modify button does, and nothing is locked until the user answers. The create screen's hand-over uses
  the same switch on a draft, which needs no reason.
- The header's "Open in the classic view" is gone. A name's links (`GetNameLinksHandler`, its own arrests and an
  involvement on an arrest) and the audit log's arrest rows (`AuditLogQueryExecutor`) open `/app/arrests/by-number/{n}`.
- The classic page's warrant line (`ActiveWarrantsLine`) is the React arrest's "Warrants on the arrestee" section;
  its print dialog is the React Print report; its photos and NIBRS section came over in B11a.

## As built: warn, don't block, on drafts

Usability item 7 (`Documents/backlog-react-usability.md`; rulings in `Documents/rulings/usability.md`). Where the
agency's ArrestType picklist setting requires a type:

- **Create and save warn.** New arrest and an arrest that is not final are saved without a type. The field says "Your
  agency needs an arrest type before the arrest is finalized. You can save without one for now." while it is empty
  (`arrestTypeDraftWarning`, `arrestForm.ts`), and the record's readiness checklist lists "an arrest type"
  (`GetArrestReadinessQuery`).
- **Finalize and Close block.** `FinalizeArrestHandler` (on an open arrest) and `CloseArrestHandler` refuse an arrest
  without a type with the 422 `arrest.finalize.type-required` or `arrest.close.type-required` (`ArrestTypeRequirement`;
  each asks after the arrest's own rules, and Close's force does not skip it), so the actions answer says why each is
  not offered, and the record does not offer them (`arrestActions`, `typeMissing`). Close
  blocks too because a closed arrest is no longer edited, so it would never get the type. Open and Submit for review
  do not ask for it.
- **A final arrest's save blocks**, as before ("Arrest type is required.", `SaveArrestPageCommandValidator`), so a
  save never takes the type off a final arrest; the field is then marked required.
- **What finalizing asks of a closed arrest.** Finalize asks for the type of an open arrest only. A closed arrest cannot
  be locked to add one, and an incident in a jurisdiction that requires its arrests final closes only once they are, so
  a closed arrest left without a type (closed before this rule, or before the agency required the type) can still be
  finalized; finalizing an arrest that is already final asks nothing either.
- **The warning shows while editing**, and on New arrest, never in view mode, where nothing can be saved.
- **The classic arrest page** (`ArrestDetails.razor`) refused a save without the type, the old stricter rule; it was
  not changed under the React-only rule and went in classic retirement B11b.

## Who it is for

From `Documents/personas.md`, the `rms-data-entry` skill (`references/arrest-booking-citation-entry.md`) and the
`texas-arrest-to-court` skill:

- **Patrol officer.** Writes the arrest from an in-car computer, often straight after the incident report.
  - Type each fact once: the person comes from the name index, the incident and place from their indices, and the
    offense from the charge catalogue.
  - Enter it all in one form, keyboard only, without a second visit to add charges.
  - See at once what is still missing.
- **Patrol sergeant.** Reads the arrest and its state at a glance, takes the lifecycle steps their role holds, and
  reads who changed it.
- **Records clerk.** Dense, sortable lists. Finds an arrest by number, suspect or date. Checks that the arrestee
  snapshot, charges and incident links are right before the record goes to the state.
- **Investigator.** Reads the arrest and follows its links to the incident, the name and the location.

An arrest report is a legal record. The arrestee snapshot is the person as they were at the arrest. It is not the
name index record, and the screen never blurs the two.

## What the Blazor pages do today

The Blazor pages are ArrestList.razor (AL), ArrestCreate.razor (AC), ArrestDetails.razor (AD) and ArrestRelationships.razor (AR), each in `Modules.Records.UI/Pages/Arrests/`. The inventory below was taken on 2026-11-26.

| Page | What it does |
|---|---|
| AL (`/arrests`) | Filters, in a collapsed panel (applied on a typing pause or Enter; Clear): suspect name contains, arrested from, arrested to, status contains (free text). Count and "n filters applied". Columns: mugshot thumbnail, record #, arrest # (falls back to "#n"), suspect, arrested at (date only), status, lock (with the holder's name). Sorts on every column but photo and lock; a new column starts ascending; the default is record # descending. 50 a page; nothing is kept in the URL. "New Arrest" for `arrest.write` |
| AC (`/arrests/create`, `/incidents/{n}/arrests/create`) | Suspect (required; name search modal, Person only, quick-create with a duplicate check). Arrested at (required; defaults to now; "Time unknown" switches to a date). Arrest number (optional; "Generate", else generated by the server). Primary incident (search modal). Additional incidents (a multi-select of every incident in the jurisdiction). Charges (picker filtered to the arrest date; added after the create, one call each, with no rollback). No arrest type, location or snapshot here. Navigates to the record with `?autoModify=true`, or back to the incident. Escape with data entered asks Submit or Discard |
| AD (`/arrests/{n}`, `/incidents/{n}/arrests/{n}`) | Header: arrest # or "Arrest #n", mugshot, status and lock badges. Details card: suspect (link to the name), arrested at (zone label), arrest number, arrest type (picklist, required when the agency's setting says so), primary incident, location (with a mini map). "At Time Of Name" card: the full snapshot (see [Arrestee snapshot](#arrestee-snapshot)), "Copy current Name", "Last copied … by …". Charges table; linked incidents table; mugshots (upload, make primary, remove, at once); narratives (own locks); created and modified. Modify (F2) under the lock with a countdown; renew on input; Save (Alt+S) keeps the lock; Release (Esc) asks Save & Release / Discard; New (Alt+N) asks Save & New / Discard & New; takeover for the agency's roles. Lifecycle in modify mode only: Draft → Open; Open → Finalize, Close; Closed → Archive; Delete for `arrest.delete`. No restore and no reopen in the UI |
| AR (`/arrests/{n}/relationships`) | The related-records panel |

The page does not have a NIBRS arrestee segment, booking, juvenile handling, per-charge facts (counts,
offense date, warrant), or restore.

## The API (what the screens may call)

| Need | Endpoint | Permission (server) |
|---|---|---|
| List | `GET /arrests` (`suspectContains`, `arrestedFrom`, `arrestedTo`, `status`, `sort` = num, arrestnum, suspect, arrestedat or status, `descending`, `page`, `pageSize`) | `arrest.read` |
| Read | `GET /arrests/{id}`, `GET /arrests/by-number/{n}` | `arrest.read` |
| Create | `POST /arrests` (name, arrested at, incident record numbers, arrest #, primary incident, location, zone, choice, time unknown) | `arrest.write` |
| Save | `PUT /arrests/{id}`: every field, the snapshot, incident and charge adds and removes. Needs the caller's lock past Draft; a Draft nobody has locked saves without it (`DefaultAuthorizationPolicy.EnsureCanModify`, `Arrest.UpdateDetails`). Refused on a Closed or Archived arrest (`record.closed.modify`) | `arrest.write` |
| Completeness checklist (roadmap 2.6) | `GET /arrests/{id}/readiness` | `arrest.read` |
| Lifecycle | `POST /arrests/{id}/open`, `/finalize`, `/close`, `/archive` | `arrest.write` |
| Delete and restore | `DELETE /arrests/{id}`, `POST /arrests/{id}/restore` | `arrest.delete` |
| Lock | `POST /lock`, `/lock/renew`, `DELETE /lock`, `POST /lock/take-over`. A Closed or Archived arrest cannot be locked or taken over (`record.closed.lock`) | `arrest.write` |
| Charges | `GET /arrests/{id}/charges` (a `RecordChargeDto` list) | `charge.read` |
| Incidents | `GET /arrests/{id}/incidents` | `arrest.read` |
| Narratives | `GET` and `POST /arrests/{id}/narratives`, then `/narratives/{id}` (read, save, lock, delete). Add, edit and delete also need `arrest.write` and are refused once the arrest is Closed, Archived or deleted (`IncidentNarrativeGuard.EnsureMayWriteOwnerRecordAsync`) | read `records.read`; add and edit `records.write` + `arrest.write`; delete `records.delete` + `arrest.write` |
| On an incident | `GET /incidents/{id}/arrests` | `arrest.read`, `incident.read` |
| Pickers | `GET /names` (`NameContains`), `GET /incidents/search` (`q`), `GET /locations`, `GET /charges` (`q`, `effectiveOn`) | `name.read`, `incident.read`, `location.read`, `charge.read` |
| Picklists | `GET /picklists/{type}`, `/picklists/{type}/setting` (whether ArrestType is required), `GET /picklist-items` (labels by id) | `picklist.read` |
| Lock holder names | `GET /users/display-names` | signed in |

Rules from the API that the screens depend on:

- **Arrested at** is the time on the clock with `entryTimeZoneId`, with no offset and no `Z`; the API refuses one
  with an offset.
  - A time in the repeated hour at a clock change needs `arrestedAtChoice`: 1 for the first (daylight), 0 for the
    second (standard). Without it the API answers 400 when the agency's setting is Ask.
  - A time sent back as a read returned it keeps the arrest's own time and zone (`RecordTimeZone.IsSameWallClock`).
  - `arrestedAtZone` ("CDT") is the label of the stored instant.
- **The snapshot's SSN** comes back masked (`***-**-1234`).
  - The mask sent back with the same `nameId` keeps the stored number. Any other mask is refused as not an SSN.
  - Leaving `atTimeOfName` out copies it from the name when the name changes or the arrest has none, and otherwise
    keeps it.
- **A save replaces every field it carries.** A field left out is cleared.
- **The server refuses:**
  - a transition or a delete under another user's live lock;
  - an archive by anyone but the lock holder (`ArchiveArrestHandler`, `RecordLockRules.EnsureHeldByCaller`). Since a
    Closed arrest cannot be locked, Archive is reachable only by the user who closed the arrest while holding its
    lock, before that lock lapses;
  - a close when the agency's lifecycle rules are not met (422, no override);
  - a finalize unless the arrest is open or closed.
- **A deleted arrest is a 404** on every route but restore.
- **The demo quota** (`DemoRateLimitBehavior`) answers 429 `demo-limit` on a create, and also on any write whose
  size passes its cap (saves, narratives). A name created elsewhere counts towards the same quota.
- **A create answers 201 once it has happened**, with the record, or with only `{ recordNumber }` for a role that
  may create but not read it. `incidentRecordNumbers` it cannot find in the agency are dropped without an error
  (`CreateArrestHandler`).
- **`arrestedAt` in every answer is the time on the clock in the arrest's own zone**, not a UTC instant: it is
  never read with `utcInstant` or formatted with `formatInstant`; it is shown as it came, with `arrestedAtZone`
  beside it.

## What the screens do

### List, `/app/arrests`

The list copies `IncidentListScreen` and its `listSearch`. Every value is optional in the URL, and a bad one falls
back to its default.

- **Search parameters:** `q` (suspect contains), `from` and `to` (dates), `status`, `sort`, `desc`, `page`, `size`.
  The defaults are `num`, descending, page 1, 50 a page.
- **Filters:** in a `role="search"` form, open by default because suspect and date are the clerk's usual way in.
  - Suspect is a text field, applied on a typing pause and on Enter.
  - From and to are date fields.
  - Status is a select of the four statuses an arrest can have (Draft, Open, Closed, Archived; arrests have no void)
    with "Any". The server matches any text, so a value from a bookmarked URL that is not one of the four is still
    sent, and appears as an extra option holding exactly that text.
  - Clear, and the count of filters applied.
  - **No identifier in a URL.** A term shaped like an SSN (`^\d{3}-?\d{2}-?\d{4}$`, by shape only) is neither put in
    the app's URL nor sent; the field says "Search by name. An SSN is never searched here, because it would be kept in
    the address." The Names API takes its identifier searches as a POST for the same reason (`/names/matches`). The same
    rule applies to every search box on these screens (the arrestee, incident, location and charge pickers). Because a
    search runs at each typing pause, the start of an SSN typed with its separators ("123-45", "123 45 67") is kept
    back too, and a name search keeps back any term with four or more digits in all (`searchTerm.ts`).
- **Columns:**
  - photo (the primary mugshot from `primaryMugshotUrl`, an `img` with alt "Mugshot of {suspect}", lazily loaded,
    hidden on phone width);
  - record #;
  - arrest # (or "—");
  - suspect, from `suspectName`, which is the linked name as it is now;
  - arrested at: `arrestedAt` as it came (the time on the clock, in the agency's 12- or 24-hour format) with
    `arrestedAtZone`, or the date and "time unknown";
  - status (`StatusBadge`);
  - a "Final" mark when `isFinalized`;
  - lock (`LockBadge`, with the holder's name from `/users/display-names`).
- **Sort:** every column but photo, final and lock. Rows link to `/app/arrests/{id}`.
- **"New arrest"** shows for `arrest.write`, as does the New hotkey (from PR 4; before that it links to the classic
  create page).
- **Empty states:** as the classic list. When filters match nothing it says so and offers Clear.

### Record, `/app/arrests/$arrestId`

`/app/arrests/by-number/$recordNumber` reads by number and replaces itself with the id route. Links from Blazor pages
and from other records use it, because they know the number. A bad id or a 404 shows "Arrest not found" with a link
back to the list. Opened from an incident (`?incident=<id>`), the breadcrumb is Incidents › that incident › the
arrest, as the classic `/incidents/{n}/arrests/{n}` route shows it.

The header and the sections, on wide screens a two-column layout with a sticky section index and on phone width one
column:

- **Header:**
  - who, what, when and where, since roadmap 4.13 PR 2 ([as built](4.13-record-screens.md#as-built-pr-2)): the heading is
    "Arrest #n" and the charge, and the arrestee's name (from the snapshot, else `suspectName`) is under Who;
  - meta: arrest #, arrested at with zone, status, "Final" when finalized, and the lock badge;
  - actions: "Related records" (classic, for `records.read`) and "Open in the classic view" (gone with the classic page in
    classic retirement B11b).
  - The primary mugshot is shown under Who, read-only. Upload, make primary and remove are on the Photos card
    since classic B11a.
- **Details:**
  - Arrest number: text, at most 50 (the column; the validators have no rule, see [API gaps](#api-gaps)). Blank is
    allowed on a save, but the server does not generate one then, so clearing a saved number asks first: "This
    arrest will have no arrest number. A blank number is generated only when an arrest is created."
  - Arrested at: see [Times](#times).
  - Arrest type: the ArrestType picklist. Where `/picklists/ArrestType/setting` requires it, an arrest that is not
    final is saved (and created) without one and the field warns; a final arrest's save needs one, and Finalize and
    Close are refused without one (see [As built: warn, don't block, on drafts](#as-built-warn-dont-block-on-drafts)). An item
    that is retired or another agency's is kept, as `PicklistField` does for locations.
  - The arrestee, the primary incident and the location, each as a link to its record (React where the screen
    exists, else classic). In edit mode each is a picker (PR 3).
- **Arrestee at the time:** see [Arrestee snapshot](#arrestee-snapshot).
- **Charges** (`GET /arrests/{id}/charges`, needs `charge.read`):
  - Each row shows the offense, the server's own labels (`levelLabel`, `statuteLabel`, the DPS code when the charge
    has one, and `nibrsLabel`), "Citation eligible", "Inactive" (dimmed, with the word), and the date linked.
  - Since [arrest to court PR 2](arrest-to-court.md#pr-2-the-screens-for-charges-and-tracking-numbers) each row is a line
    with its counts, offense date and family violence answer, in the arrest's own order, and the save sends the whole
    list. The section "Booking and tracking numbers" stands below it.
  - In edit mode (PR 3), Add opens the charge picker, filtered to the arrest date (`effectiveOn`). Remove stages the
    removal, shows it struck through with Undo, and sends it with the save.
  - When arrested at changes, each staged or linked charge not in effect on the new date (`effectiveFrom`,
    `effectiveTo`) is marked "Not in effect on {date}", as the incident screens do. The save does not check effective
    dates, so this is a warning, not a block.
  - Without `charge.read` the section is not rendered at all, and the save sends no charge changes.
- **Incidents** (`GET /arrests/{id}/incidents`):
  - Each row shows the incident # and record #, linked to the incident, with "Primary" on the primary and the date
    linked.
  - In edit mode (PR 3), "Link incident" searches `/incidents/search`, and the primary has no Remove, because the
    server refuses it. Making another linked incident primary is one action.
  - A Voided incident is not offered, in this picker or the new-arrest one: linking to one is refused (the conductor's
    ruling, 2026-11-27). The filter is the client's until the search has its own; a refusal still shows here.
- **Narratives** (PR 5): see [Narratives](#narratives). Until then the section lists them read-only.
- **A record type the user cannot read is not rendered at all** (the conductor's rule from QA, 2026-11-26): its
  module switched off for the agency, or its read permission missing, both of which `/auth/me` reports as a missing
  permission. Without `incident.read` there is no Incidents section and no primary-incident row; without `name.read`
  no arrestee or name-record link; without `location.read` no location row or address link; without `charge.read` no
  Charges section; without `records.read` no Narratives section. Never an empty section or "None", which would be a
  false statement about the arrest. The arrestee snapshot is the arrest's own record and is always shown.
- **Record:**
  - record #, created and updated, each at a time and by a person, with names from `/users/display-names` ("you"
    for the user);
  - "Last copied from the name" (`lastCopiedAtUtc`, a UTC instant, by `lastCopiedByUserId`);
  - the lifecycle actions (PR 5).

**Editing.** Modify, Save and Release follow `LocationScreen` and the shared `LockBanner`: `useRecordLock` with the
agency's lock timeout, renewal on input, Save keeps editing, and Release with unsaved changes asks first. `useBlocker`
guards leaving.

- **Modify is offered on a Draft or Open arrest only**, for `arrest.write`. The server refuses to lock a Closed or
  Archived arrest, and refuses a save on one. This is the `canEdit` the conventions skill describes, permission and
  lifecycle state; the server still refuses what it must.
- `?modify=1` (set by the create screen) starts editing once the record and settings are read. A user who already
  holds the lock (a reload) resumes editing, as the classic page does. On a Closed arrest that this user still holds,
  that means Archive and Release only (see [Lifecycle](#lifecycle-pr-5)).
- **Renew before any other write.** While the screen edits, every other write about the arrest (a lifecycle step, a
  delete, a narrative change) first renews the arrest's lock, and is not sent if the renew is refused or gets no
  answer. This is the take-over branch's rule (#265), and it matters here because a Draft arrest saves without a lock.
- **A transition with unsaved edits asks first** ("Save your changes before you close the arrest?", Save and
  continue / Discard and continue / Cancel), because after Close the server refuses the save and the edits would be
  lost.
- **An arrest without a linked name**, or whose name was deleted, cannot be saved: the save needs a name, and the
  server answers "Linked name not found". Until PR 3 adds the arrestee picker, such an arrest shows "Choose the
  arrestee on the classic page to edit this arrest", with the link, and no Modify.

**The save body** (`toUpdateRequest`, typed `satisfies UpdateArrestRequest`) is built from the newest read of the
arrest, using the incident branch's `withLatest` and `reset(latest, { keepDirtyValues: true })` once they are on
`master`:

- What the user did not change is sent exactly as that read has it.
- What they changed is sent as typed, with blanks as `null` where the contract allows it.
- **When the newest read has a different arrestee** from the one the user started from (another user changed it),
  and the user has edited the snapshot, the save stops and says so: "{Other user} changed the arrestee to {name}
  while you were editing. Your changes to the arrestee details were made for {old name}." It offers "Show the newest
  version". The edits are never merged into another person's snapshot.
- **An incident waiting for supervisor review** (report approval, #250) refuses any change to its links: an arrest
  save that adds or removes a link to it answers 422 `incident.review.pending`, whose detail names no incident. The
  screen shows the refusal in the Incidents section, in the server's words, and names the staged incidents whose
  report waits for review (the incident search reports `reviewStatus`; a linked incident's is not in the API, so
  for an unlink the refusal says one of the changed incidents waits). The search marks such incidents before they
  are chosen. Everything typed and staged is kept, and the refusal goes once the staged links change.
- **The staged incident adds and removes are reconciled with the newest read.** An add that is already linked, or a
  remove that is no longer linked, is dropped. A remove of the incident that is now the primary is shown as a
  conflict on that row and not sent. Nothing else is sent. **Charges are sent as the whole ordered list** (`charges`),
  or null when unchanged; charges someone else changed since the edit began are the version conflict.
- **`expectedVersion`** is the version of the read the edit began from: the form's last reset (a newer read moves it
  only while nothing is typed or staged, since a staged arrestee, primary, link or charge dates from it too), or the
  last save under the same lock (a 204's version from the read after it; when that read fails, none is sent, which the server
  does not check, rather than one this user's own save replaced). Never the newest read's version, which would let a
  save over another user's through. A 409 `concurrency` ends the edit as a lost lock does: the lock is released, the
  values stay on screen, read only (leaving the page asks first), Save and Modify go until "Show the newest version"
  resets the form (asking first when values were typed), and focus moves to the message, then to the Details heading.

This follows the conventions skill, so a save after a lapsed lock cannot revert a change another user made meanwhile.
When the API adds an expected version for saves, the conductor says so and it is sent too.

### Arrestee snapshot

The snapshot is shown in its own section, "Arrestee at the time of arrest". Its description says "As recorded on this
arrest. Changes here do not change the name record." It has a link to the name record, and to the name's current
details when `nameRecordNumber` is set.

- **Fields:** the contract's, grouped as the classic card groups them.
  - Identity: name type (Person or Business), last or business name, first, middle, suffix.
  - Born: date of birth, age at arrest, place of birth, US citizen, deceased date.
  - Description: sex, race, height, weight, hair, eye.
  - Identifiers: SSN, FBI #, local #, licence number and state.
  - Contact: three phones with extensions.
  - Addresses: the primary and secondary address text, with a link to the location they came from. The text is
    editable and the link is not.
  - Person-only fields are hidden for a business.
- **Limits:** the server's validator (`SaveArrestPageCommandValidator`): names 250 and 100; place of birth 100; FBI
  and local 20; licence 50; phone 25 and extension 10; address text 500; height 1 to 120; weight 1 to 1000; a date
  of birth not in the future; a deceased date after the birth. Each Zod rule names it.
- **Age at arrest** is computed from the date of birth and the arrest date, and labelled "Age at arrest (computed)".
  It is display only: it is not a juvenile determination, which depends on the state and on the age at the offense
  (see [Not in this item](#not-in-this-item)).
- **SSN:**
  - Read mode shows the mask the API returns, and nothing more.
  - Edit mode with a stored number shows the mask read-only, with "Replace". Replace opens an empty field (format
    `123-45-6789`, `autocomplete="off"`), and "Keep current" restores the mask.
  - The save sends the mask back (keep) or the new number (replace). An empty replace clears the number, and says so
    before the save.
  - The number is never put in a URL, a query key, a log or browser storage, and is never shown beyond what the API
    returned.
- **Changing the arrestee (PR 3).** Choosing another name in the arrestee picker sends `nameId` with `atTimeOfName`
  left out, so the server copies the snapshot from the new name, SSN included, and the screen never handles that
  number.
  - When the snapshot has unsaved edits, choosing another name asks first: "Your changes to the arrestee details
    will be discarded. The new arrestee's details are copied from the name record when you save."
  - Until the save the section says "Will be copied from {name} when you save" and cannot be edited. It shows only
    the new name's display name and date of birth, as the picker did, and no identifiers.
  - Editing the copied snapshot is a second save. This avoids sending a mask with a new name, which the API refuses.
- **"Copy from the name again"** (the classic "Copy current Name"): built in classic B11a as "Copy from the name
  record", over the save's `refreshAtTimeOfName` (see [As built: classic retirement B11a](#as-built-classic-retirement-b11a)).

### Times

Arrested at is entered as a date and time in the agency's zone (`settings.timeZoneId`), as the classic page does. The
field's description names the zone, for example "Central time (America/Chicago)".

- **Loading:** `arrestedAt` is already the time on the clock in the arrest's own zone, so the field shows it as it
  came, without converting. `arrestedAtZone` ("CST") is always shown beside it. The screen does not try to tell
  whether that zone is the agency's: the DTO has neither the zone id nor the instant, and the browser's short zone
  names differ from the server's (see [API gaps](#api-gaps)).
- **An untouched field** is sent back exactly as read, with no `arrestedAtChoice`, so the arrest keeps its time and
  zone.
- **A changed field** is sent as `yyyy-MM-ddTHH:mm:00` with `entryTimeZoneId` = the agency's zone, checked with
  `resolveLocal`:
  - A time that does not exist (the clocks went forward) is refused with the suggestion, when the agency's
    `nonexistentLocalTime` is Reject. Otherwise it is sent, and the server shifts it.
  - A time in the repeated hour asks "Which 1:30?", with the two choices and their zone labels, when the agency's
    `ambiguousLocalTime` is Ask. The choice is sent as `arrestedAtChoice`. With AssumeDaylight or AssumeStandard it is
    sent without a choice, and the server applies the setting.
  - Re-answering the choice on an unchanged repeated-hour time counts as a change, as on the classic page, so a CDT
    entered wrongly can be corrected to CST.
- **"Time unknown":**
  - On create, a checkbox switches the field to a date and sends `arrestedAtTimeUnknown`.
  - On an existing arrest whose time is unknown, the field reads "Date only; time of day unknown". The save has no
    time-unknown flag, and the server records any changed date and time as a known time. So changing the date also
    requires a time: the field asks for both and says "Saving a new date records the time you enter as the time of
    arrest." It never sends midnight as if it were known. Making a known time unknown again is not possible over the
    API, as on the classic page.
- **"Now"** fills the current time in the agency's zone. A new arrest starts with it.
- **Charge search date:** the charge picker's `effectiveOn` is the date part of arrested at.
- **Instants that are UTC** (`createdAtUtc`, `updatedAtUtc`, `linkedAtUtc`, `lastCopiedAtUtc`) are read with
  `utcInstant` and shown with `formatInstant` in the agency's zone, as everywhere else.

### New arrest, `/app/arrests/new` (PR 4)

One form, in the order an officer has the facts. The form never makes the officer come back to the record to finish
what the create could not take.

1. **Arrestee** (required). Search the name index as you type (`GET /names?NameContains=`, never an SSN-shaped
   term). A row shows the name, date of birth, sex and race, and record #. Choose with Enter.
   - "New name…" (for `name.write`) opens a dialog in the form: last, first, middle, date of birth, sex and race. It
     searches before it creates (`POST /names/matches`, then `POST /names`), offers the matches it finds, and chooses
     the new or matched name as the arrestee. The full name record is completed on the Names screens later. This keeps
     the officer in one form. If the React Names track has shipped its own create dialog by then, use theirs.
2. **Arrested at** (required), defaulting to now, with "Time unknown".
3. **Arrest number.** Optional, "Generated when left blank", as the server does.
4. **Arrest type.** Where the agency's setting requires it, the field warns and the arrest is created without it (see
   [As built: warn, don't block, on drafts](#as-built-warn-dont-block-on-drafts)).
5. **Primary incident** and **other incidents**, by search.
   - From an incident (`?incident=<incident id>`), the incident is the primary. Create waits until it is read.
     Cancel goes back to it; a created arrest opens with "Back to incident …" in its notice, since the incident screen
     would not say the arrest was created.
     The incident screens' "Add arrest" opens this screen (their PR 5; the conductor is told).
6. **Location**, by the shared location picker.
7. **Charges**, by the charge picker filtered to the arrest date. They are staged in a list with Remove.

**Save** creates the arrest with what `POST /arrests` takes: name, time, number, incident record numbers, primary
incident, location and zone.

- **Never twice.** Save is disabled while the create is pending; the mutation never retries. If the create gets no
  answer (offline, a timeout), the screen does not send it again: it says "We could not tell whether the arrest was
  created", and links to the list filtered by the arrestee.
- **The second step.** The arrest type and the charges are not in the create contract. When either was entered, the
  screen then acquires the lock and `PUT`s, built from the create's 201 body: the fields as created, `arrestTypeId`,
  `charges` (the whole list), and `atTimeOfName` left out so the server keeps the snapshot. Then it releases the lock.
  - If that step fails, the arrest exists. The screen opens it in edit mode with the type and charges still staged and
    the server's message shown: "Arrest #n was created, but its arrest type and charges are not saved yet. Save to add
    them." It never creates the arrest twice.
  - If the 201 holds only `{ recordNumber }` (a role that may create but not read arrests), there is no second step
    and no record to open. The screen says "Arrest #n was created. Your role cannot open it, so its arrest type and
    charges could not be added." It does not stage what it cannot save; with that role, the type and charges fields
    are not offered at all (`arrest.read` is needed for them).
- **The links are checked on the read-back.** An incident that the create dropped (not found in the agency) is named
  in a warning on the record.
- Afterwards it goes to the record ("Arrest #n created.", with a link back to the incident it was started from).
- "Save and new" keeps the incident (when there was one) and clears the rest.

Escape with data entered asks before discarding. Escape that a picker or dialog handles (`leftToControl`) does not ask.
A 429 `demo-limit` is shown as its problem, with the data kept.

### Lifecycle (PR 5)

The record's actions, in the Record section's **Status** card, each with a `ConfirmDialog` that says what it does,
using the classic page's wording. All of them are offered outside edit mode only, never while edits wait unsaved
(after a lapsed or lost lock, or a version conflict) or while Modify is taking the lock, and not while another user's
lock is recorded (see "Decisions taken"):

| Action | Shown when | Note |
|---|---|---|
| Open | status Draft, `arrest.write` | "Its status changes from Draft to Open." |
| Finalize | status Open or Closed, not yet final, `arrest.write` | "It is marked final. Closing its incidents requires it, and it must be final before it is archived." The server is the one that decides |
| Close | status Open, `arrest.write` | "A closed arrest cannot be edited. Once it is final it can be archived." The 422 with the agency's unmet rules is shown as the server words it |
| Archive | status Closed and final, `arrest.write` | "Archiving cannot be undone. An archived arrest is the permanent record." A closed arrest that is not final is offered Finalize first |
| Delete | status Draft, `arrest.delete` | The owner decided on 2026-11-26 that only a draft arrest can be deleted (the conductor's note). The server does not refuse a delete in another status yet (see [API gaps](#api-gaps)) |

- **No action needs this user's lock.** Every handler checks only that nobody else is editing
  (`RecordLockRules.EnsureNotBeingEditedByAnother`), so Close and Archive are offered outside edit mode, and a closed
  arrest can be archived once it is final.
- **While another user holds the lock**, the shared `LockBanner` says who; the lifecycle actions are not shown,
  because the server refuses them.
- **After an action**, the result takes focus (the button pressed may be gone), and the arrest and its incidents are
  read again; after a refusal too, so the buttons and the banner follow the server.
- **One function.** The table is the classic page's button visibility in one tested function (`arrestActions`), not
  a lifecycle the client enforces. An unknown status offers nothing. Every action still shows the server's refusal as
  a `ProblemMessage`, and the record is read again after every action, refused or not. When the API serves the actions it allows, the
  screen uses that instead and deletes the function (see [API gaps](#api-gaps)).

- **Supervisor review** (roadmap 1.1 PR 7, off unless the agency adds Arrest to "Reports that need approval"; spec
  `1.1-report-approval.md`, "Arrests"). Below the Status card, the review panel (`ArrestReview.tsx`) shows where the
  arrest report stands, the steps `GET /arrests/{id}/review` allows (submit, approve my arrest report, approve, return,
  withdraw), the reason a step is withheld, the last return's comments and the history; Submit waits while the arrest
  is being edited or someone else holds it. The Status card follows the review's gates: no Open where only an approval
  opens the draft, no Close or Finalize on an open arrest until it is approved, and no Open or Delete while it waits.
  An approved arrest report is changed only in an amendment (the owner's ruling on #501, as an incident report's):
  Modify asks first whether the review read says `actions.modifyNeedsAmendment`, and if so asks why
  (`locks/AmendmentReasonDialog.tsx`) and takes the lock through `POST /arrests/{id}/amendments`; a plain lock refused
  with `arrest.amendment.required` opens the same dialog. The panel lists the amendments (who, when, why) and says when
  the report changed after approval. Where Return is withheld from an author who may approve their own report, the
  panel says why (`cannotReturnReason`, #499).

After a delete the screen goes to the list with "Arrest #n deleted." and an "Undo" that restores it
(`POST /restore`, `arrest.delete`). This is the screen's only way back until it shows the deleted-arrests list, which
the API serves since 1.25 PR 8 (`GET /arrests/deleted`).
A deleted record of any type is visible only to holders of that type's delete permission (owner decision,
2026-11-26), so the list of deleted arrests, when it comes, is shown for `arrest.delete` only.

### Narratives (PR 5)

The section lists the narratives in display order, with title, the start of the text, and created and updated.

- "Add narrative" (`records.write` and `arrest.write`) is an inline title (at most 200) and text, saved at once with
  `POST /arrests/{id}/narratives`.
- Edit (`records.write` and `arrest.write`) uses the narrative's own lock (`/narratives/{id}/lock`, with the
  agency's `narrativeLockTimeoutSeconds`), separate from the arrest's.
- Delete is for `records.delete` and `arrest.write`.
- Add, edit and delete are offered only while the arrest is being edited (Modify) in Draft or Open, as on the
  classic page. The server refuses all three once it is closed, archived, void or deleted
  (`IncidentNarrativeGuard.EnsureMayWriteOwnerRecordAsync`), and without `arrest.write`.
- The card is the incident screens' (`components/NarrativesSection.tsx`), with the arrest as its owner
  (`arrestNarratives.ts`); it is not rendered at all without `records.read`.
- Add, edit and delete do not wait for the arrest's Save, as on the classic page, and the section says so. Typing in
  a narrative renews the arrest's lock too (the card's `onActivity`), so a long narrative does not let it lapse.
- Text typed into "Add a narrative" goes with the screen when a Draft is deleted from view mode (unless the card's
  leave guard stops the navigation); the server would refuse it on a deleted arrest anyway.
- After the arrest is deleted in this tab, its narratives are not read again: the owner's read answers from the cache
  (`arrestNarratives.ts`), since the shared card sets the query's `enabled` itself.

## Keyboard and accessibility

- **Hotkeys** from `useShortcuts`: New, Modify, Save, Release. Only the ones the screen allows at the moment are
  bound, and Escape inside a picker or dialog is left to it (`leftToControl`, the incident session's change to
  `shortcuts.ts`).
- **The pickers** are React Aria comboboxes (`SearchComboBox`):
  - typing searches after a pause;
  - arrows move, Enter chooses, Escape closes;
  - results are announced politely ("5 names found").
- **Everything the shell requires:** one `PageHeader` with the focus after navigation, labelled sections with
  headings, the error summary on a failed submit, Cancel focused in dialogs, `role="status"` and `role="alert"`
  messages, phone cards that keep every label, and touch targets from the tokens.
- **Status, final and lock** always carry text, never colour alone.
- **The axe crawl** (`scripts/demo-browser/a11y.js`) covers the list, a record, a record in Modify and the new form,
  at desktop and phone width, light and dark. The dialogs ("Which 1:30?", the confirms, the new-name dialog) are
  checked with axe in Vitest, because the crawl covers pages only.

## Permissions

`web/src/auth/permissions.ts` gains `arrestWrite`, `arrestDelete`, `recordsWrite` and `recordsDelete`. The incident
branch already adds `chargeRead`, `picklistRead` and `locationWrite`; merge, do not duplicate. The navigation entry
keeps `anyOf: [arrest.read]`, as `NavMenu.razor` has it. Permissions only hide what the server refuses, and every
call still handles a 403. Every arrest route (the list, a record by id or number, a new arrest) answers "Page not
found" to a user without `arrest.read` (`requireRead` in `web/src/layout/areas.ts`, from #308), so a role with
`arrest.write` alone reaches none of them.

| Element | Shown for |
|---|---|
| Modify, Save, Release, New, Open, Finalize, Close, Archive | `arrest.write` |
| Delete, Undo after delete | `arrest.delete` (and `arrest.write` for the lock Delete is offered under) |
| Charges section, charge picker | `charge.read` |
| Arrestee picker | `name.read`; "New name…" also `name.write` |
| Incident picker and links | `incident.read` |
| Location picker | `location.read` |
| Narrative add and edit | `records.write` and `arrest.write` |
| Narrative delete | `records.delete` and `arrest.write` |

The demo visitor is a Supervisor and holds all of these, so the e2e tests that check hiding use the admin's
agency-setting approach of the lock take-over branch, or Vitest with a stubbed user.

## Decisions taken

| Question | Decision | Why |
|---|---|---|
| Status filter | A select of the four statuses, plus any other value from the URL as its own option | Faster than typing; the server accepts any text, so the client must not refuse it |
| Filter panel | Open by default | Suspect and date are the usual way in; one less step |
| SSN-shaped search terms | Not sent and not put in the URL, in every search box | An identifier must not travel in a URL (the Names API's rule) |
| Changing the arrestee | The server copies the snapshot on save; the copy is edited in a second save | The API refuses a mask sent with a new name, and the screen must never handle the new number |
| Charges and type on create | Create, then one save of the Draft built from the 201 body, without the lock (a Draft saves without it, as `Arrest.UpdateDetails` allows and the incident create does) | One step for the officer; the contract lacks both (gap below); a failed second step opens the arrest in Modify with them staged and the server's answer shown |
| Lifecycle actions | Outside edit mode only, never while edits wait unsaved (after a lapsed or lost lock, or a version conflict), and not while someone else holds the lock; Archive only once final | Every handler checks only that nobody else is editing (`RecordLockRules`), none needs this user's lock; a save or release first means no action runs over unsaved edits; Archive refuses a non-final arrest (`arrest.archive.not-final`), so Finalize is offered first |
| Which actions are offered | The classic page's visibility by status in one tested function (`arrestActions`), within the rule above | The API does not say which actions it allows; the server still refuses, and the function goes when it does |
| Date change on a time-unknown arrest | Requires a time | The server records any changed time as known; a legal record must not gain a midnight nobody entered |
| Name quick-create | A search-before-create dialog in the form (`/names/matches`, `POST /names`) | The officer types each fact once and stays in one form |
| "Copy current Name" | "Copy from the name record" in Modify, sent as `refreshAtTimeOfName` (classic retirement B11a) | The save's flag (1.25 PR 8) copies the same name's details afresh |
| Mugshots, relationships | The Photos card (`RecordPhotos`, classic retirement B11a) and the React Relationships screen (classic B3), each only for users with the permission the server checks | The endpoints are on `master` (mugshots 1.25 PR 12b, relationships #698) |
| Lock take-over | The shared `LockBanner` (#265); no classic link once it is on `master` | Arrests are in its `takeOverRoutes` |
| Shared pickers | `LocationPicker`, the charge picker and `useDebounced` move from `features/incidents/` to `components/` with the incident session's agreement, rather than being imported across features or copied. Until they move, no merged PR imports from `features/incidents` (the conductor, 2026-11-26) | One picker per index across the app |
| Age at arrest | Shown, labelled computed; no juvenile flag | A juvenile determination is state law, and not this item |
| Arrest number generation | No "Generate" button; blank means generated, on create only | No endpoint; the server generates on create anyway |

## API gaps

These are for the conductor and the API track. The screens work without them and are marked where they link to the
classic page.

1. **The allowed actions on an arrest**, for example `allowedActions: ["open", "finalize", …]` on `ArrestDto` for the
   caller, so the client stops mirroring button visibility.
2. **Archive without a lock nobody can take.** A Closed arrest cannot be locked, and Archive needs the caller's lock,
   so once the closer's lock lapses the arrest can never be archived.
3. **Arrest type and charges on create** (`arrestTypeId` and `chargeIds` on `CreateArrestRequest`), so a create is one
   call and cannot half-succeed.
4. **`arrestedAtTimeUnknown` on the save**, so a date-only arrest can have its date corrected and stay date-only.
5. **Refreshing the snapshot from the same name**, a flag on the save (`refreshAtTimeOfName`), for "Copy current Name".
6. **The arrest's entry zone id** (`arrestedAtTimeZoneId`) and the UTC instant on `ArrestDto`. Today only the
   abbreviation comes back.
7. **A length rule for `ArrestNum`.** The column is 50 (`ArrestConfiguration`), but neither `CreateArrestCommandValidator`
   nor `SaveArrestPageCommandValidator` checks it, so a longer number is a 500 on SQL Server and PostgreSQL rather than
   a 400.
8. **The lock's expiry on `ArrestDto`.** `isLocked` can stay true for up to a minute after a lock lapses
   (`LockCleanupOptions.CheckInterval`).
9. **Mugshots for an arrest:** list, upload, make primary, remove.
10. ~~**A deleted-arrests list**, so a restore can be found later, as `GET /incidents/deleted` does for incidents.~~ On
    `master` with 1.25 PR 8 (#697): `GET /arrests/deleted` and `POST /arrests/deleted/search`.
11. ~~**The related-records view** (1.25 slice F).~~ On `master` with 1.25 PR 13 (#698): `GET /arrests/by-number/{n}/relationships`.
12. ~~**An expected version on saves**~~: on `master` with #278; the screen sends it since PR 3b.
13. **An incident search that keeps the term out of the URL** (a POST, as `/names/matches`). `GET /incidents/search?Q=`
    must take bare digits (the ID, local and CFS numbers), so the start of an SSN typed without separators is sent as
    `Q` at a typing pause; only a full SSN and the start of one typed with separators are held back (PR 3 review,
    round 3).
14. ~~**Only a draft arrest can be deleted, on the server.**~~ On `master` with #317: a delete past Draft answers 422
    `arrest.delete.not-draft` (`Arrest.Delete`), shown by the Status card as the server words it.
15. ~~**A link-specific refusal code.**~~ On `master` with #317: `incident.link.voided` and `incident.link.archived`
    (422, with `incidentId` and `incidentRecordNumber`) on the create, the save and the link commands. The Incidents
    section names and marks the incident; `record.voided` and `record.archived` are only ever the arrest itself.

Not gaps, but other tracks' work: the NIBRS arrestee segment (NIBRS track) and booking (not in the sprint). The
record screen leaves a place for the "NIBRS" section. Arrest report printing and the list's CSV export are built
(Print report in the header, Export to CSV on the list, 1.7).

## Testing

- **Vitest:**
  - the list's search schema and defaults, including a free-text status;
  - SSN-shaped terms neither sent nor put in the URL, in each search box;
  - `arrestForm`: each rule, blanks, untouched fields sent from the newest read, a changed time with its zone and
    choice, nonexistent and repeated times under each agency setting, a date change on a time-unknown arrest, SSN
    keep, replace and clear, a business hiding person fields, the server-field map;
  - the newest-read merge: another user changed the arrestee; staged adds and removes reconciled; a staged remove of
    the new primary;
  - age at arrest;
  - `arrestActions` for each status (an unknown one included), lock state and permission;
  - the staged incidents and charges (add, remove, undo, the primary kept, effective-date marks);
  - the create: a double press sends once, no retry after no answer, the second step (and its failure), the
    `{ recordNumber }`-only answer, a dropped incident link;
  - narrative actions hidden on a Closed arrest and without `arrest.write`;
  - axe checks of the sections and of each dialog.
- **Playwright** (`web/e2e/arrests.spec.ts`, against the local demo):
  - filter, sort and page in the URL, restored with Back;
  - open an arrest and its by-number route;
  - keyboard only: Modify, edit the number and a snapshot field, Save, and the value re-read;
  - a client error in the summary;
  - a second visitor sees the record as locked: no lifecycle actions, and Modify answered by the banner;
  - Release with unsaved changes asks;
  - the SSN never appears unmasked in the page or in any request URL;
  - add and remove a charge and an incident;
  - create with charges, then "Save and new"; keyboard-only create;
  - open, finalize, close, then archive in the same edit; no Modify on the closed arrest;
  - delete and Undo;
  - add a narrative; none offered on a closed arrest;
  - a `demo-limit` answer on a save keeps the edits;
  - no console or CSP errors.
- **The axe crawl entries** above.

## Not in this item

Not in this item:

- the NIBRS arrestee segment;
- (printing is built: see the record header);
- booking;
- custody, magistration and bond fields, which the arrest model does not have yet
  ([arrest to court](arrest-to-court.md), PRs 3 and 4);
- a juvenile variant (built since: [juvenile custody](juvenile-custody.md));
- mugshot management;
- the relationships view in React (built later in classic retirement B3);
- removing or changing the Blazor pages;
- the incident screens' arrest section (the incident track's PR 5, which links here).

## Review of this specification

Attacked by a fresh agent on 2026-11-26. It verified the claims against the handlers, validators, domain and API
tests. These checked out:

- the list parameters and sort keys;
- every permission in the API table;
- the rules for an `atTimeOfName` left out, and for the mask;
- that the primary incident cannot be removed;
- that finalize needs Open or Closed;
- deleted arrests answer 404;
- the agency's clock-change settings;
- a retired arrest type is kept;
- the validator limits;
- that arrests have no void.

Its findings, all folded in above:

1. **Close outside edit mode** would leave an arrest nobody can archive. Modify was also offered on Closed and
   Archived arrests, which the server refuses. Close is now inside edit mode only, there is no Modify past Open, and
   API gap 2 was added.
2. **A Draft saves without the lock.** The API table now says so, and every write while editing renews the lock first.
   A transition with unsaved edits asks first.
3. **An SSN typed in a search box** would travel in a URL. Such terms are no longer sent.
4. **Time handling:**
   - a date change on a time-unknown arrest records a time nobody entered, so it now requires a time;
   - `arrestedAtZone` is always shown;
   - `arrestedAt` is never read as UTC;
   - effective-date marks on charges.
5. **Narrative permissions** needed `arrest.write`, and narratives are frozen once the arrest is closed.
6. **The newest-read merge:**
   - another user's arrestee change;
   - reconciling staged links;
   - discarding pending snapshot edits on a change of arrestee;
   - an arrest without a name.
7. **The create:**
   - never twice;
   - the `{ recordNumber }`-only answer;
   - `atTimeOfName` left out in the second step;
   - dropped incident numbers;
   - `demo-limit` on saves too.
8. **Work in flight:**
   - the take-over banner offers Modify under another's lock;
   - the pickers to move to `components/`;
   - the permission names the incident branch adds;
   - `withLatest`.
9. **Parity:**
   - name quick-create in the form, not a new tab;
   - a warning on clearing the arrest number;
   - user names for created and updated;
   - the breadcrumb from an incident;
   - Delete's status choice spelled out;
   - the free-text status option.
10. **API gaps 2, 4, 7 and 8.**
11. **Tests:** the cases above, and axe on the dialogs.
