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

- [ ] **PR 1. This specification** (no code), by itself. A fresh agent attacks it first and its findings are folded
      in (see [Review of this specification](#review-of-this-specification)).
- [ ] **PR 2. List and record, editing the arrest's own fields under the lock.**
  - `/app/arrests`: filters, sort and page in the URL; mugshot thumbnail; lock holder.
  - `/app/arrests/$arrestId` and `/app/arrests/by-number/$recordNumber`.
  - The details fields (arrest number, arrested at, arrest type) and the arrestee snapshot, under the lock, with the
    SSN keep-or-replace.
  - The charges, incidents and narratives shown read-only.
  - Navigation entry, router line, permission names, Vitest, Playwright and axe crawl entries.
- [ ] **PR 3. Links under the lock.**
  - Change the arrestee (name search).
  - Primary incident, linked incidents (incident search) and location (the incident session's `LocationPicker`).
  - Charges staged as adds and removes, with undo (the incident session's charge picker).
  - All sent in the one save.
- [ ] **PR 4. New arrest.**
  - `/app/arrests/new`, and `?incident=<id>` from an incident.
  - One screen: arrestee, time, number, type, primary and other incidents, location and charges, saved in one step.
  - "Save and new"; New (button and hotkey) opens it.
- [ ] **PR 5. Lifecycle and narratives.**
  - Open, finalize, close, archive, delete, with restore offered after a delete.
  - Narratives: list, add, edit under the narrative's own lock, delete.
  - Lock takeover through the shared `LockBanner` once #265 is on `master`.
- [ ] **Item finished.**
  - Update `ARCHITECTURE.md` and the conventions skill if a pattern changed.
  - Report to the conductor, with the API gaps below.

PRs 3 to 5 follow whichever shared pieces merge first; the order above is the preferred one.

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

The page does not have a NIBRS arrestee segment, booking, printing, juvenile handling, per-charge facts (counts,
offense date, warrant), or restore.

## The API (what the screens may call)

| Need | Endpoint | Permission (server) |
|---|---|---|
| List | `GET /arrests` (`suspectContains`, `arrestedFrom`, `arrestedTo`, `status`, `sort` = num, arrestnum, suspect, arrestedat or status, `descending`, `page`, `pageSize`) | `arrest.read` |
| Read | `GET /arrests/{id}`, `GET /arrests/by-number/{n}` | `arrest.read` |
| Create | `POST /arrests` (name, arrested at, incident record numbers, arrest #, primary incident, location, zone, choice, time unknown) | `arrest.write` |
| Save | `PUT /arrests/{id}`: every field, the snapshot, incident and charge adds and removes | `arrest.write` |
| Lifecycle | `POST /arrests/{id}/open`, `/finalize`, `/close`, `/archive` | `arrest.write` |
| Delete and restore | `DELETE /arrests/{id}`, `POST /arrests/{id}/restore` | `arrest.delete` |
| Lock | `POST /lock`, `/lock/renew`, `DELETE /lock`, `POST /lock/take-over` | `arrest.write` |
| Charges | `GET /arrests/{id}/charges` (a `RecordChargeDto` list) | `charge.read` |
| Incidents | `GET /arrests/{id}/incidents` | `arrest.read` |
| Narratives | `GET` and `POST /arrests/{id}/narratives`, then `/narratives/{id}` (read, save, lock, delete) | `records.read`, `records.write`, `records.delete` |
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
  - an archive by anyone but the lock holder;
  - a close when the agency's lifecycle rules are not met (422, no override);
  - a finalize unless the arrest is open or closed.
- **A deleted arrest is a 404** on every route but restore.
- **A create is rate-limited** by the demo's per-visitor quota (a 429 with its own problem code).

## What the screens do

### List, `/app/arrests`

The list copies `IncidentListScreen` and its `listSearch`. Every value is optional in the URL, and a bad one falls
back to its default.

- **Search parameters:** `q` (suspect contains), `from` and `to` (dates), `status`, `sort`, `desc`, `page`, `size`.
  The defaults are `num`, descending, page 1, 50 a page.
- **Filters:** in a `role="search"` form, open by default because suspect and date are the clerk's usual way in.
  - Suspect is a text field, applied on a typing pause and on Enter.
  - From and to are date fields.
  - Status is a select of the four record statuses (Draft, Open, Closed, Archived) with "Any". The server matches
    any text, so a bookmarked free-text value is still sent and shown as typed.
  - Clear, and the count of filters applied.
- **Columns:**
  - photo (the primary mugshot from `primaryMugshotUrl`, an `img` with alt "Mugshot of {suspect}", lazily loaded,
    hidden on phone width);
  - record #;
  - arrest # (or "—");
  - suspect, from `suspectName`, which is the linked name as it is now;
  - arrested at, the date and time in the arrest's zone with `arrestedAtZone`, or the date and "time unknown";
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
back to the list.

The header and the sections, on wide screens a two-column layout with a sticky section index and on phone width one
column:

- **Header:**
  - eyebrow "Arrest · #n";
  - title: the arrestee's name from the snapshot, else `suspectName`, else "Arrest #n";
  - meta: arrest #, arrested at with zone, status, "Final" when finalized, and the lock badge;
  - actions: "Related records" (classic, for `records.read`) and "Open in the classic view".
  - The primary mugshot is shown beside the title, read-only. Upload, make primary and remove stay on the classic page
    (see [API gaps](#api-gaps)).
- **Details:**
  - Arrest number: text, at most 50. Blank is allowed on a save, but the server does not generate one then; it
    generates one on create only.
  - Arrested at: see [Times](#times).
  - Arrest type: the ArrestType picklist. It is required when `/picklists/ArrestType/setting` says so, and an item
    that is retired or another agency's is kept, as `PicklistField` does for locations.
  - The arrestee, the primary incident and the location, each as a link to its record (React where the screen
    exists, else classic). In edit mode each is a picker (PR 3).
- **Arrestee at the time:** see [Arrestee snapshot](#arrestee-snapshot).
- **Charges** (`GET /arrests/{id}/charges`, needs `charge.read`):
  - Each row shows the offense, the server's own labels (`levelLabel`, `statuteLabel`, the DPS code and `nibrsLabel`),
    "Citation eligible", "Inactive" (dimmed, with the word), and the date linked.
  - In edit mode (PR 3), Add opens the incident session's charge picker, filtered to the arrest date (`effectiveOn`).
    Remove stages the removal, shows it struck through with Undo, and sends it with the save.
  - Without `charge.read` the section says the role cannot read charges, and the save sends no charge changes.
- **Incidents** (`GET /arrests/{id}/incidents`):
  - Each row shows the incident # and record #, linked to the incident, with "Primary" on the primary and the date
    linked.
  - In edit mode (PR 3), "Link incident" searches `/incidents/search`, and the primary has no Remove, because the
    server refuses it. Making another linked incident primary is one action.
- **Narratives** (PR 5): see [Narratives](#narratives). Until then the section lists them read-only.
- **Record:**
  - record #, created and updated (at and by: "you" or "another user", as `LocationScreen`);
  - "Last copied from the name" (`lastCopiedAtUtc`);
  - the lifecycle actions (PR 5).

**Editing.** Modify, Save and Release follow `LocationScreen`: `useRecordLock` with the agency's lock timeout,
renewal on input, Save keeps editing, and Release with unsaved changes asks first. `useBlocker` guards leaving.
`?modify=1` (set by the create screen) starts editing once the record and settings are read. A user who already
holds the lock (a reload) resumes editing, as the classic page does.

**The save body** (`toUpdateRequest`, typed `satisfies UpdateArrestRequest`) is built from the newest read of the
arrest:

- What the user did not change is sent exactly as that read has it.
- What they changed is sent as typed, with blanks as `null` where the contract allows it.
- The staged incident and charge adds and removes are sent; nothing else is.

This follows the conventions skill, so a save after a lapsed lock cannot revert a change another user made
meanwhile. When the API adds an expected version for saves, the conductor says so and it is sent too.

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
  - Until the save the section says "Will be copied from {name} when you save", shows the new name's current
    non-identifying details as a preview, and cannot be edited.
  - Editing the copied snapshot is a second save. This avoids sending a mask with a new name, which the API refuses.
- **"Copy from the name again"** (the classic "Copy current Name") cannot be done over the API for the same name: an
  `atTimeOfName` left out keeps the stored snapshot. The screen links to the classic page for it until the API
  offers a refresh (see [API gaps](#api-gaps)).

### Times

Arrested at is entered as a date and time in the agency's zone (`settings.timeZoneId`), as the classic page does. The
field's description names the zone, for example "Central time (America/Chicago)".

- **Loading:** `arrestedAt` is already the time on the clock in the arrest's own zone, so the field shows it as it
  came, without converting.
  - When `arrestedAtZone` differs from the agency's current abbreviation for that instant, the description adds
    "Recorded as {arrestedAtZone}". This covers an arrest entered in another zone.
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
  - On an existing arrest whose time is unknown, the field reads "Date only; time of day unknown". Entering a time
    makes the time known, as the server does. Making a known time unknown again is not possible over the API, as on
    the classic page.
- **"Now"** fills the current time in the agency's zone. A new arrest starts with it.
- **Charge search date:** the charge picker's `effectiveOn` is the date part of arrested at.

### New arrest, `/app/arrests/new` (PR 4)

One form, in the order an officer has the facts. The form never makes the officer come back to the record to finish
what the create could not take.

1. **Arrestee** (required). Search the name index as you type (`GET /names?NameContains=`). A row shows the name,
   date of birth, sex and race, and record #. Choose with Enter.
   - "New name…" opens the name index's create in the classic Names page in a new tab until the React Names create
     exists. The officer comes back and searches again. See [API gaps](#api-gaps) for the decision.
2. **Arrested at** (required), defaulting to now, with "Time unknown".
3. **Arrest number.** Optional, "Generated when left blank", as the server does.
4. **Arrest type.** Required when the agency's setting says so.
5. **Primary incident** and **other incidents**, by search.
   - From an incident (`?incident=<id>`), the incident is the primary, and Cancel and Save go back to it. The
     incident screens' "Add arrest" opens this screen (their PR 5).
6. **Location**, by the shared location picker.
7. **Charges**, by the charge picker filtered to the arrest date. They are staged in a list with Remove.

**Save** creates the arrest with what `POST /arrests` takes: name, time, number, incidents, location and zone. The
arrest type and the charges are not in the create contract, so when either was entered the screen then acquires the
lock, `PUT`s the created arrest's fields as read back with `arrestTypeId` and `chargeIdsToAdd`, and releases the lock.

- If that second step fails, the arrest exists. The screen opens it in edit mode with the type and charges still
  staged and the server's message shown: "Arrest #n was created, but its charges and type are not saved yet. Save
  to add them." It never creates the arrest twice.
- Afterwards it goes to the record ("Arrest #n created."), or back to the incident.
- "Save and new" keeps the incident (when there was one) and clears the rest.

Escape with data entered asks before discarding. A 429 from the demo quota is shown as its problem, with the data kept.

### Lifecycle (PR 5)

The record's actions, in the Record section and the header's action menu, each with a `ConfirmDialog` that says what
it does, using the classic page's wording:

| Action | Shown when | Note |
|---|---|---|
| Open | status Draft, `arrest.write` | "Its status changes from Draft to Open." |
| Finalize | status Open or Closed, not yet final, `arrest.write` | "It is marked final. Closing its incidents requires it." The server is the one that decides |
| Close | status Open, `arrest.write` | The 422 with the agency's unmet rules is shown as the server words it |
| Archive | status Closed, `arrest.write`, and the user is editing (holds the lock) | Only the lock holder may archive |
| Delete | `arrest.delete`, and the user is editing | The classic page offers it in modify mode |

None of the actions show while another user holds a live lock: the server refuses them, and the banner says why.
The table is the classic page's button visibility in one tested function (`arrestActions`), not a lifecycle the
client enforces. Every action still shows the server's refusal as a `ProblemMessage`, and the record is read again
after every action. When the API serves the actions it allows, the screen uses that instead and deletes the
function (see [API gaps](#api-gaps)).

After a delete the screen goes to the list with "Arrest #n deleted." and an "Undo" that restores it
(`POST /restore`, `arrest.delete`). This is the only way to restore over the API until a deleted-arrests list exists.

### Narratives (PR 5)

The section lists the narratives in display order, with title, the start of the text, and created and updated.

- "Add narrative" (`records.write`) is an inline title (at most 200) and text, saved at once with
  `POST /arrests/{id}/narratives`.
- Edit uses the narrative's own lock (`/narratives/{id}/lock`, with the agency's `narrativeLockTimeoutSeconds`),
  separate from the arrest's.
- Delete is for `records.delete`.
- The server refuses an add once the arrest is closed, archived or deleted (422), and the screen shows that.
- Add, edit and delete do not wait for the arrest's Save, as on the classic page. The section says so.

## Keyboard and accessibility

- **Hotkeys** from `useShortcuts`: New, Modify, Save, Release. Only the ones the screen allows at the moment are
  bound, and Escape inside a picker or dialog is left to it (the incident session's change to `shortcuts.ts`).
- **The pickers** are React Aria comboboxes (`SearchComboBox`):
  - typing searches after a pause;
  - arrows move, Enter chooses, Escape closes;
  - results are announced politely ("5 names found").
- **Everything the shell requires:** one `PageHeader` with the focus after navigation, labelled sections with
  headings, the error summary on a failed submit, Cancel focused in dialogs, `role="status"` and `role="alert"`
  messages, phone cards that keep every label, and touch targets from the tokens.
- **Status, final and lock** always carry text, never colour alone.
- **The axe crawl** (`scripts/demo-browser/a11y.js`) covers the list, a record, a record in Modify and the new form,
  at desktop and phone width, light and dark.

## Permissions

`web/src/auth/permissions.ts` gains `arrestWrite`, `arrestDelete`, `chargeRead`, `picklistRead`, `recordsWrite` and
`recordsDelete` (some may already be added by the incident session; merge, do not duplicate). The navigation entry
keeps `anyOf: [arrest.read]`, as `NavMenu.razor` has it. Permissions only hide what the server refuses, and every
call still handles a 403.

| Element | Shown for |
|---|---|
| Modify, Save, Release, New | `arrest.write` |
| Delete, Undo after delete | `arrest.delete` |
| Charges section, charge picker | `charge.read` |
| Arrestee picker | `name.read` |
| Incident picker and links | `incident.read` |
| Location picker | `location.read` |
| Narrative add, edit and delete | `records.write`; delete `records.delete` |

## Decisions taken

| Question | Decision | Why |
|---|---|---|
| Status filter | A select of the four statuses, still sending any value from the URL | Faster than typing; the server accepts any text, so the client must not refuse it |
| Filter panel | Open by default | Suspect and date are the usual way in; one less step |
| Changing the arrestee | The server copies the snapshot on save; the copy is edited in a second save | The API refuses a mask sent with a new name, and the screen must never handle the new number |
| Charges and type on create | Create, then one locked save | One step for the officer; the contract lacks both (gap below); a failed second step keeps the data staged on the record |
| Lifecycle buttons | The classic page's visibility in one tested function, shown also outside Modify for open, finalize and close | The API does not say which actions it allows; the server still refuses, and the function goes when it does |
| "Copy current Name" | Classic link | Not possible over the API for the same name |
| Mugshots, relationships, takeover until #265 | Classic links, only for users with the permission the server checks | No endpoints yet; the workflow stays whole |
| Name quick-create | The classic Names page in a new tab | No React Names create yet; building one here would duplicate the Names track |
| Age at arrest | Shown, labelled computed; no juvenile flag | A juvenile determination is state law, and not this item |
| Arrest number generation | No "Generate" button; blank means generated | No endpoint; the server generates on create anyway |

## API gaps

These are for the conductor and the API track. The screens work without them and are marked where they link to the
classic page.

1. **The allowed actions on an arrest**, for example `allowedActions: ["open", "finalize", …]` on `ArrestDto` for the
   caller, so the client stops mirroring button visibility.
2. **Arrest type and charges on create** (`arrestTypeId` and `chargeIds` on `CreateArrestRequest`), so a create is one
   call and cannot half-succeed.
3. **Refreshing the snapshot from the same name**, a flag on the save (`refreshAtTimeOfName`), for "Copy current Name".
4. **The arrest's entry zone id** (`arrestedAtTimeZoneId`) on `ArrestDto`. Today only the abbreviation comes back,
   so an arrest entered in another zone is re-entered in the agency's when its time changes, as on the classic page.
5. **Mugshots for an arrest:** list, upload, make primary, remove.
6. **A deleted-arrests list**, so a restore can be found later, as `GET /incidents/deleted` does for incidents.
7. **The related-records view** (1.25 slice F).
8. **Lock takeover** is in the API; the shared `LockBanner` brings it (#265).
9. **An expected version on saves** (announced by the conductor).

Not gaps, but other tracks' work: the NIBRS arrestee segment (NIBRS track), arrest report printing (Data track, 1.7),
booking (not in the sprint). The record screen leaves a place for each: a "NIBRS" section and a "Print" action appear
when their endpoints do.

## Testing

- **Vitest:**
  - the list's search schema and defaults;
  - `arrestForm`: each rule, blanks, untouched fields sent from the newest read, a changed time with its zone and
    choice, nonexistent and repeated times under each agency setting, SSN keep, replace and clear, a business hiding
    person fields, the server-field map;
  - age at arrest;
  - `arrestActions` for each status, lock state and permission;
  - the staged incidents and charges (add, remove, undo, the primary kept);
  - the create's two steps, including the second failing;
  - an axe check of the sections.
- **Playwright** (`web/e2e/arrests.spec.ts`, against the local demo):
  - filter, sort and page in the URL, restored with Back;
  - open an arrest and its by-number route;
  - Modify, edit the number and a snapshot field, Save, and the value re-read;
  - a client error in the summary;
  - a second visitor reads the record as locked and cannot act;
  - Release with unsaved changes asks;
  - the SSN never appears unmasked in the page or a request URL;
  - add and remove a charge and an incident;
  - create with charges, then "Save and new";
  - open, finalize and close;
  - delete and Undo;
  - add a narrative;
  - keyboard-only create;
  - no console or CSP errors.
- **The axe crawl entries** above.

## Not in this item

Not in this item:

- the NIBRS arrestee segment;
- printing;
- booking;
- custody, magistration, bond and tracking-number fields, which the arrest model does not have yet (see the
  `texas-arrest-to-court` skill, "Arrest additions");
- a juvenile variant;
- per-charge facts;
- mugshot management;
- the relationships view in React;
- removing or changing the Blazor pages;
- the incident screens' arrest section (the incident track's PR 5, which links here).

## Review of this specification

Not yet attacked.
