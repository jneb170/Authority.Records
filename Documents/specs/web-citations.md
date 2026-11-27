# Citations in the React app

The citation screens in the React app at `/app/citations`, to parity with the Blazor citation pages
(`Modules.Records.UI/Pages/Citations/`), with the workflow improved where it helps the people who use them.
Sprint track: Front end (`Documents/sprint-2026-11.md`). Model and effort: Opus 5.5 `high`. These are screens over
the citations API (#296, `Modules.Records.UI/Api/CitationApiEndpoints.cs`, with its tests in
`Modules.Records.UI.Tests/Api/CitationApiTests.cs`) and add no permission, audit or API change of their own. A
citation is a charging instrument the defendant holds, so every slice gets the rule book's independent review.

Read this with `.claude/skills/frontend-conventions/SKILL.md` and `Documents/specs/frontend-shell.md`, which it does
not repeat. `web/src/features/arrests/` (`Documents/specs/web-arrests.md`) is the pattern it copies most closely:
a record with a person snapshot, staged incident and charge links, a lifecycle and narratives, edited under the lock.
`web/src/features/locations/` (`Documents/specs/web-locations.md`) is the pattern for delete with Undo.

## Progress

Keep this list current. A restarted session picks up from the first unchecked line. Each PR goes through `/ship`
with the rule book's changes. After every merge of `master`, re-check `web/openapi/v1.json` and the shared pieces
listed under [Build on what exists](#build-on-what-exists).

- [ ] **PR 1. This specification**, by itself, no code. Attacked by a fresh agent before it merges; its findings are
      folded in (see [Review of this specification](#review-of-this-specification)).
- [ ] **PR 2. List and record, read only.**
  - `/app/citations`: filters, sort and page in the URL (the description search kept out of it), the lock holder,
    "Issued" and "Needs correction".
  - `/app/citations/$citationId` and `/app/citations/by-number/$recordNumber`: every section the classic page shows,
    read only, including the issue checklist.
  - Navigation entry moves to `to`, the router line, permission names, route guards, Vitest, Playwright and axe
    crawl entries.
- [ ] **PR 3. Editing the citation under the lock: details, defendant and snapshot.**
  - Citation number, description, issue date and time, court, location (the shared `LocationPicker`).
  - The defendant (name search; a new name through `DuplicateReview`) and the snapshot ("At time of citation").
  - Modify, Save and Release with the shared `LockBanner`, record versions, the shared form refresh.
- [ ] **PR 4. The rest of the form, under the lock:** officer, vehicle, offense and court appearance, the
      state's form fields, violation flags.
- [ ] **PR 5. Charges and incidents, under the lock**, staged and sent in the one save.
- [ ] **PR 6. New citation**, `/app/citations/new` and `?incident=<id>`, in one press.
- [ ] **PR 7. Issue and delete.** The issue checklist before Issue, Issue under the lock, delete for a draft with
      Undo on the list.
- [ ] **PR 8. Narratives, print and export.** The shared `NarrativesSection`; the state's printed citation (a link
      to the classic PDF route); the list's CSV export.
- [ ] **Item finished.** `ARCHITECTURE.md` and the conventions skill if a pattern changed; report to the conductor
      with the API gaps below.

PRs 3 to 8 may merge in another order when the API or a shared piece lands first; the order above is the preferred
one.

## Who it is for

From `Documents/personas.md`, the `rms-data-entry` skill (`references/arrest-booking-citation-entry.md`) and the
`texas-arrest-to-court` skill (`references/citations-and-juveniles.md`):

- **Patrol officer.** Writes the citation at the roadside or straight after, from an in-car computer.
  - The form follows the order of the paper citation: the citation, the violator, the vehicle, the violation, the
    place and time, the court, the officer, the acknowledgement.
  - Each fact is typed once: the person comes from the name index, the place from the location index, the offense
    from the charge catalogue.
  - Before issuing, the screen says what the citation still lacks, in the server's words, and why.
- **Patrol sergeant.** Reads the citation and its state at a glance, sees what an issued citation lacks ("Needs
  correction"), and reads who changed it.
- **Records or court clerk.** Dense, sortable lists; finds a citation by number, date or description; exports the
  list; prints the state's form.

A citation is a charging instrument. The defendant snapshot is the person as they were when cited, not the name
index record, and the screen never blurs the two. Once issued it is the document the defendant holds: the screen
never lets it slide back to a draft, and says plainly that an edit after issue does not change the copy the
defendant was given.

## What the Blazor pages do today

Inventory taken on 2026-11-27 from `CitationList.razor` (CL), `CitationCreate.razor` (CC), `CitationDetails.razor`
(CD), `CitationRelationships.razor` (CR), `CitationTexasPrint.razor` and `TexasCitationPdf.cshtml` (the PDF).

| Page | What it does |
|---|---|
| CL (`/citations`) | Filters in a collapsed panel, applied as you type: description contains (at most 200), issue date from and to (to includes the whole day), Issued: All, Issued, Pending, "Issued, needs correction". `?issued=correction` presets the last (the dashboard links to it). Columns: record #, citation # (falls back to "#n"), description (truncated), issue date, Issued or Pending, lock with the holder's name. Sorts on num (default, descending), citationnum, description, issuedate, issued. Paged; a page past the end shows the last. Count, "n filters applied", empty states "No citations match your filters." and "No citations recorded." CSV export of the filtered list. "New Citation" and the New hotkey for `citation.write` |
| CC (`/citations/create`, `/incidents/{n}/citations/create`) | Description (at most 500, optional), issue date and time (required, defaults to now, "time unknown" makes it a date, not in the future), citation number (at most 50, "Generate", else assigned by the agency's format), incidents (multi-select, for `incident.read`), charges (citation-eligible, in effect on the issue date). No defendant, location or court here |
| CD (`/citations/{n}`, `/incidents/{n}/citations/{n}`) | Header: citation number, Issued or Pending, lock badge, Print (when the state has a printed form). The issue checklist (problems, red once issued: "issued without everything a citation must carry… prints marked 'Draft – not valid'") and the warnings. Sections: details (number, defendant, description, issue date, court, issued, location); "At Time Of Name" (the snapshot); officer or complainant; vehicle; the citation form fields (offense, speed, court appearance, signatures, bond, the state's docket and page); violation flags; charges; linked incidents (for `incident.read`); narratives. Modify under the lock with a countdown and take-over; Save keeps the lock; Release with unsaved changes asks. In Modify only: Issue ("Issue this citation? An issued citation can't be set back to pending. Unsaved changes are saved first.") while not issued, and Delete for `citation.delete` |
| CR | The related-records panel |
| Print and PDF | `/citations/{n}/texas-print` and `/citations/{n}/texas-pdf?size=letter|4&download=1`: the Texas uniform citation, `citation.read`, 404 unless the agency's state has the Texas form; every print is logged before the file is served; `no-store` |

There is no void, no reopen, no restore and no court disposition on these pages. The lifecycle is Pending → Issued
(`isIssued`), and soft delete.

## The API (what the screens may call)

From #296. Paths are under `/api/v1`. Reads need `citation.read`; create, save, issue and the lock routes
`citation.write`; delete and restore `citation.delete`.

| Need | Endpoint | Notes |
|---|---|---|
| List | `GET /citations` (`issuedFrom`, `issuedTo`, `isIssued`, `needsCorrection`, `sort` = num, citationnum, description, issuedate or issued, `descending`, `page`, `pageSize`) | `PagedResult<CitationDto>` |
| Search | `POST /citations/search` | The same, with `descriptionContains` in the body: typed text never goes in a URL |
| Read | `GET /citations/{id}`, `GET /citations/by-number/{n}` | |
| Create | `POST /citations` (`issueDate` required; `description`, `incidentRecordNumbers`, `citationNum`, `entryTimeZoneId`, `issueDateChoice`, `issueTimeUnknown`) | 201 with the record, or only `{ recordNumber }` for a role that may create but not read |
| Save | `PUT /citations/{id}` (`UpdateCitationRequest`) | Replaces every field it carries: a field left out is cleared (`violationFlags` left out is kept). Incident and charge adds and removes. `expectedVersion`. A draft nobody holds saves without the lock; an issued citation only under the caller's lock |
| Issue | `POST /citations/{id}/issue` | Needs the caller's lock (409 `record.lock.required`); cannot be undone; 422 `citation.issue.incomplete` with `problems` |
| Issue check | `GET /citations/{id}/issue-check` | `{ problems, warnings }`, each `{ code, message }` |
| Delete and restore | `DELETE /citations/{id}`, `POST /citations/{id}/restore` | A non-draft is refused, 422 `citation.delete.not-draft` |
| Lock | `POST /lock`, `/lock/renew`, `DELETE /lock`, `POST /lock/take-over` | The shared `LockBanner` |
| Charges | `GET /citations/{id}/charges` | `RecordChargeDto[]`, needs `charge.read` |
| Statute from charges | `GET /citations/{id}/charge-statute` | What the print uses when the citation's own section is blank; 204 when none |
| Incidents | `GET /citations/{id}/incidents` | 403 to a reader without `incident.read` (withheld, not empty) |
| On an incident | `GET /incidents/{id}/citations` | |
| Narratives | `GET` and `POST /citations/{id}/narratives`, then `/narratives/{id}` | The shared narrative routes |
| Print notices | `GET /citations/print-notices` | The state's notices; null outside Texas |
| Export | `POST /citations/export` | CSV of the filtered list, `records.export` |
| Print | `GET /citations/{n}/texas-pdf` (classic, not `/api/v1`) | See [Print and export](#print-and-export-pr-8) |
| Pickers | `GET /names`, `POST /names/matches`, `POST /names`; `GET /locations`; `GET /charges` (`q`, `effectiveOn`); `GET /incidents/search` | Through the shared pickers and `web/src/api/names.ts` |
| Picklists | `GET /picklists/{type}`, `/picklists/{type}/setting` (whether Court is required), `GET /picklist-items` | Court, ViolationSourceType, ViolationGroup, SpeedBand, the state and plate-state lists |

Rules from the API the screens depend on:

- **Issue date** is the time on the clock with `entryTimeZoneId`, no offset and no `Z`, as arrests (see
  [Times](#times)). A time in the repeated hour needs `issueDateChoice` when the agency's setting is Ask.
  `issueDate` in every answer is the time on the clock in the citation's own zone, shown as it came with
  `issuedAtZone` beside it. The court appearance is a wall-clock time too, with `courtAppearanceZone`.
- **The snapshot's SSN** comes back masked; the mask sent back with the same defendant keeps the stored number.
- **The server refuses** a save on an issued citation without the caller's lock, an issue without it, any write
  under another user's live lock, an issue date in the future (`citation.date.invalid`), a change to incident links
  by a caller without `incident.read`, and a new defendant by a caller without `name.read`.
- **Incident links** change only through the save. An incident waiting for review refuses the link change with
  `incident.review.pending`. The citation save does not yet refuse a link to a voided or archived incident, as the
  arrest save does since #317 (`incident.link.voided`, `incident.link.archived`, with `incidentId` and
  `incidentRecordNumber`): see [API gaps](#api-gaps). The screens handle those codes already, so nothing changes
  when the server adds them.
- **A deleted citation is a 404** on every route but restore.
- **The demo quota** answers 429 `demo-limit` on a create, and on a write past its size cap.

## What the screens do

### List, `/app/citations`

The list copies `ArrestListScreen` and its `listSearch`. Every URL value is optional, and a bad one falls back to its
default.

- **Search parameters:** `from` and `to` (dates), `issued` (`issued`, `pending` or `correction`), `sort`, `desc`,
  `page`, `size`. Defaults: `num`, descending, page 1, 50 a page. `?issued=correction` keeps working, so the
  dashboard's link does.
- **Description search** is not in the URL: the API takes it in a POST body so the typed text is never in an address
  (#296, API PR 15). The screen keeps it in the router's history state, so Back restores it, and calls
  `POST /citations/search` while it holds text, `GET /citations` otherwise. It is applied on a typing pause and on
  Enter, at most 200 characters, and the SSN rule of the other lists applies (a term shaped like one is not sent).
- **Filters:** in a `role="search"` form, open by default. Issued is a select: Any, Issued, Pending, "Issued, needs
  correction" (`isIssued=true&needsCorrection=true`). Clear, and the count of filters applied.
- **Columns:** record #; citation # (or "—"); defendant, from `defendantName` (not rendered without `name.read`);
  description (truncated, the full text in its title); issue date as it came, in the agency's 12- or 24-hour format,
  with `issuedAtZone`, or the date and "time unknown"; Issued or Pending (`StatusBadge`, with "Needs correction"
  when the filter says so); lock (`LockBadge`, with the holder's name from `/users/display-names`).
- **Sort:** num, citation #, description, issue date, issued. Rows link to `/app/citations/{id}`.
- **"New citation"** shows for `citation.write`, as does the New hotkey (from PR 6; before that it links to the
  classic create page).
- **Export** (PR 8): the shared `ExportCsvButton` with the list's filters and sort.
- **Empty states:** as the classic list. When filters match nothing it says so and offers Clear.

### Record, `/app/citations/$citationId`

`/app/citations/by-number/$recordNumber` reads by number and replaces itself with the id route; links from Blazor
pages and other records use it. A bad id or a 404 shows "Citation not found" with a link to the list. Opened from an
incident (`?incident=<id>`), the breadcrumb is Incidents › that incident › the citation.

The layout is the arrest record's: two columns with a sticky section index on wide screens, one column on a phone.
The sections, in the paper citation's order:

- **Header:** eyebrow "Citation · #n"; title the citation number, else "Citation #n"; meta: the defendant's name
  from the snapshot, issue date with zone, Issued or Pending, and the lock badge; actions "Related records"
  (classic, for `records.read`), Print (PR 8) and "Open in the classic view".
- **Issue checklist** (`GET /citations/{id}/issue-check`), under the header:
  - On a pending citation with problems: "Before this citation can be issued:" and the server's messages, as a
    list. Without problems: "Ready to issue." Warnings follow, as warnings.
  - On an issued citation with problems: an alert, "This citation was issued without everything a citation must
    carry. Its printed copy is marked 'Draft – not valid'. Correct it, or deal with it as your agency's procedure
    says.", and the list. This is the "Needs correction" state of the list.
  - It is read again after every save, so it is always the server's current answer. The screen never works out a
    requirement itself: the requirements are the state's and the agency's (`CitationIssueRequiredFields`,
    `CitationMinimumDaysToAppearance`), and only the server knows them.
- **Citation:** citation number (at most 50; blank on a saved citation asks first, as arrests: a number is assigned
  only on create), issue date and time (see [Times](#times)), description (at most 500), court (the Court picklist;
  required when `/picklists/Court/setting` says so; a retired item or another agency's is kept, as `PicklistField`
  does), issued (read only).
- **Defendant at the time of the citation** (the snapshot), with a link to the name record. Its description:
  "As recorded on this citation. Changes here do not change the name record." Fields as the classic card: name type,
  last or business name, first, middle, date of birth, sex, race, driver licence number and state, height, weight,
  SSN, primary address. Person-only fields are hidden for a business. Limits from `NameSnapshotInputValidator`,
  named in each Zod rule.
- **Vehicle:** plate number (20), plate state, plate year, model year, make, style, colour (50 each), commercial
  vehicle, hazardous material.
- **Violation:** violation source (ViolationSourceType), section (50), violation group (ViolationGroup), primary
  violation description (250), speed and zone (whole numbers, 0 or more), speed band (SpeedBand), other violations
  (1000), occurred at (free text, 250), the violation flags (`violationFlags`). The flags become a checkbox grid in
  the catalogue's groups once the API gives their labels and groups; until then they are listed read only and
  edited on the classic page, and the save leaves them out, which keeps them (see [API gaps](#api-gaps)).
- **Place:** the location (shared `LocationPicker`; read mode shows the address, linked to its record).
- **Court appearance:** date and time (wall clock, with `courtAppearanceZone`), appearance location
  (`LocationPicker`), "Defendant demanded an earlier hearing" (only where the state's law lets the demand waive the
  minimum days; see [API gaps](#api-gaps)).
- **Officer or complainant:** officer name (required once any officer field is filled, 250), title (100), badge or
  ID (50), unit (50), optionally taken from a name record (`sourceNameId`).
- **Acknowledgement and bond:** affidavit signed date, complainant signature (150), defendant signature (150; the
  word "refused" is what the issue requirement accepts), receipt number (50), accepted bond notes (500).
- **The state's form fields:** docket number (50) and page number (25), only where the state has its own printed
  form (see [API gaps](#api-gaps)), or when the record already holds them.
- **Charges** (`charge.read`): offense, the server's labels (level, statute, DPS code, NIBRS), "Citation
  eligible", "Inactive" (dimmed, with the word), date linked. In Modify (PR 5): add with the charge picker,
  citation-eligible charges only, in effect on the issue date; remove staged with Undo; a staged or linked charge not
  in effect on a changed issue date is marked "Not in effect on {date}" (a warning).
- **Incidents** (`incident.read`): incident # and record #, linked, date linked. In Modify (PR 5): link with the
  incident search (a voided incident not offered), unlink staged with Undo.
- **Narratives** (PR 8, `records.read`).
- **Record:** record #, created and updated, each at a time and by a person ("you" for the user).
- **A record type the user cannot read is not rendered at all**, never as an empty section or "None": without
  `incident.read` no Incidents section; without `name.read` no name link and no defendant column; without
  `location.read` no location or appearance-location link (the address text the citation holds is still its own);
  without `charge.read` no Charges section; without `records.read` no Narratives. The snapshot, vehicle, violation
  and officer sections are the citation's own record and are always shown.

**Editing** follows the arrest record and the shared pieces:

- Modify, Save and Release with `useRecordLock` and `LockBanner` (`holder` with `userId`, take-over from the
  banner); renewal on input; Save keeps editing; Release with unsaved changes asks; `useBlocker` guards leaving.
- **Modify is offered** for `citation.write`, on a pending citation and on an issued one. The server allows editing
  an issued citation under the lock, and the screen does not hide what the server allows. On an issued citation
  Modify first says: "This citation has been issued. The defendant holds the copy issued to them; a change here does
  not change that copy. Correct it as your agency's procedure says." (Continue / Cancel.)
- **Renew before any other write**, as arrests: while editing, Issue, Delete and a narrative change first renew
  the lock and are not sent if the renew fails.
- **The save body** (`toUpdateCitationRequest`, typed `satisfies Required<UpdateCitationRequest>`) is built from
  the newest read: an untouched field goes back as that read has it, a changed one as typed, blanks as `null` where
  the contract allows. The form refreshes from each newer read with `useRefreshFromRead(form, latest, { paused:
  saving })` and the version the edit began from is `useEditBaseVersion`; the save sends it as `expectedVersion`. A
  409 `concurrency` ends the edit as a lost lock, with "Show the newest version", as on every record screen.
- **Changing the defendant:** as arrests, the server copies the snapshot from the new name on save; the copy is
  edited in a second save, and an SSN mask is never sent with a new name.
- **Staged incident and charge changes** are reconciled with the newest read as on arrests: an add already linked
  or a remove no longer linked is dropped. A refusal for a linked incident (`incident.link.voided`,
  `incident.link.archived`, `incident.review.pending`) is shown on the Incidents section in the server's words,
  naming the incident, with everything staged kept.

### Times

As on the arrest record (`Documents/specs/web-arrests.md`, Times), for the issue date and the court appearance:
entered in the agency's zone, the zone named in the description; an untouched field sent back exactly as read, with
no choice; a changed one checked with `resolveLocal` against the agency's `nonexistentLocalTime` and
`ambiguousLocalTime` ("Which 1:30?"); "Now" for the issue date; a citation whose issue time is unknown reads "Date
only; time of day unknown", and changing its date asks for a time too. The court appearance has no choice field in
the contract, so a changed appearance time in the repeated hour is sent as typed and the server applies the agency's
setting (see [API gaps](#api-gaps)). The issue date may not be in the future: the form says so before the server
does, using the agency's clock, and the server still decides. The charge search date is the date part of the issue
date.

### New citation, `/app/citations/new` (PR 6)

One screen, saved in one press, in the paper order: issue date and time (defaults to now; "time unknown"), citation
number (blank: assigned by the agency's format), description, defendant (name search, or "New name…" with the
search-before-create dialog and `DuplicateReview`), location, court, the primary incident and others
(`?incident=<id>` preselects one), charges (citation-eligible, in effect on the issue date).

The create takes only the issue date, number, description, time unknown and incident record numbers, so the screen
creates, then saves the rest (defendant, location, court, charges) as one save of the new draft built from the 201
answer, without the lock (a draft nobody holds saves without it). If the second step fails, the citation opens in
Modify with those values staged and the server's answer shown; nothing typed is lost. "Create and start another"
keeps the issue date, court and location. The New hotkey opens the screen.

### Issue and delete (PR 7)

- **Issue** is offered for `citation.write` on a pending citation, in Modify (the server needs the caller's lock).
  - With unsaved changes it saves first, as the classic page does.
  - It asks: "Issue citation {number}? An issued citation is the document the defendant holds, and it cannot be
    set back to pending." with the checklist's current problems listed when there are any.
  - The server decides: 422 `citation.issue.incomplete` shows its `problems` in the checklist, in its words, and
    focus moves there. Nothing is issued until the server says so.
  - After it: "Issued.", the checklist and the record read again, and the lock released.
- **Delete** is offered for `citation.delete`, on a pending citation only, and not while another user holds the
  lock. The server refuses an issued one with `citation.delete.not-draft`, which is shown as worded. While editing,
  the lock is released first and the delete is sent once the lock has left edit mode, as the location screen does.
  After it, the list says "Citation #n deleted." with Undo, which restores it. No read of a deleted citation runs
  again (`unlessDeleted` from `web/src/api/deletedRecords.ts`).

### Print and export (PR 8)

- **Print**: where the agency's state has a printed citation form, the header's Print offers the form in two sizes
  (letter and 4-inch), as links to the classic PDF route `/citations/{recordNumber}/texas-pdf?size=…`, which opens
  in a new tab. That route logs every print before it serves the file and refuses outside Texas, so the screen only
  links to it. It is shown for `citation.read` and only where the state has the form (see [API gaps](#api-gaps)).
  The screen prints nothing itself and never assembles a citation's legal text.
- **Export**: the shared `ExportCsvButton` (`records.export` and `citation.read`) sends the list's filters and sort
  to `POST /citations/export`.

### Narratives (PR 8)

The shared `NarrativesSection` (`components/NarrativesSection.tsx`) with a citation owner
(`citationNarratives.ts`, as `arrestNarratives.ts`): list, add, edit under the narrative's own lock, delete, while
the citation is being edited. Add and edit need `records.write` and `citation.write`; delete `records.delete` and
`citation.write`; the server refuses them on a deleted citation.

## Build on what exists

Not forked; if one lacks something it is changed in place, and the Incidents (web) session is told first:

- `useRecordLock` and `LockBanner` (take-over); `useRefreshFromRead` with `paused`, `useEditBaseVersion`
  (`components/formRefresh.ts`); `unlessDeleted` (`api/deletedRecords.ts`); `requireRead` (`layout/areas.ts`);
  `claimFocus`.
- `SearchComboBox`, `LocationPicker`, `ChargePicker`, `useDebounced`; `DuplicateReview` and `web/src/api/names.ts`
  for a new defendant; `NarrativesSection`; `DownloadButtons`.
- e2e specs import `test` and `expect` from `./test`.

## Keyboard and accessibility

As the arrest record: hotkeys New, Modify, Save, Release, bound only when allowed, with Escape inside a picker or
dialog left to it; pickers as React Aria comboboxes; one `PageHeader` with focus after navigation; labelled
sections; the error summary on a failed submit; Cancel focused in dialogs; `role="status"` and `role="alert"`
messages; phone cards that keep every label. Issued, Pending, "Needs correction" and the lock always carry text,
never colour alone. The axe crawl covers the list, a pending and an issued record, a record in Modify and the new
form, at desktop and phone width, light and dark; dialogs are checked with axe in Vitest.

## Permissions

`web/src/auth/permissions.ts` gains `citationWrite` and `citationDelete` (the others exist). Permissions only hide
what the server refuses, and every call still handles a 403. Every citation route answers "Page not found" to a
user without `citation.read` (`requireRead`), and, once the API says which modules are switched off, "Citations is
switched off for this agency" when the agency has switched the module off.

| Element | Shown for |
|---|---|
| Modify, Save, Release, New, Issue | `citation.write` |
| Delete, Undo after delete | `citation.delete` (and `citation.write` for the lock Delete is offered under) |
| Charges section, charge picker | `charge.read` |
| Defendant picker | `name.read`; "New name…" also `name.write` |
| Incident section, picker and links | `incident.read` |
| Location pickers and links | `location.read` |
| Narratives | read `records.read`; add and edit `records.write` + `citation.write`; delete `records.delete` + `citation.write` |
| Export | `records.export` + `citation.read` |

## Decisions taken

| Question | Decision | Why |
|---|---|---|
| Description search in the URL | Kept out; in history state, sent by POST | The API keeps typed text out of addresses (API PR 15); Back still restores it |
| Modify on an issued citation | Offered, with a warning first | The server allows it under the lock; the screen must not hide what the server allows, and must not imply the defendant's copy changes |
| Issue requirements | Shown only from `issue-check` and the 422's `problems` | They are the state's and the agency's; the client must not restate or loosen them |
| Issue with unsaved changes | Saves first, then issues | As the classic page; an issue over unsaved edits would issue what the officer did not mean |
| Delete | Pending only, offered outside other users' locks | Draft-only delete is the owner's rule and the server's (`citation.delete.not-draft`) |
| Print | Links to the classic PDF route | It logs every print and gates on the state; no `/api/v1` print route yet |
| State-specific fields | Shown only where the API says the state has them | `StateProfile` decides, never a check for "TX" on the client |
| Charges and defendant on create | Create, then one save of the new draft | The create contract lacks them; one press for the officer |
| Void | Not built | The domain has no void; voids need a reason and supervisor approval (`rms-data-entry`), which is a roadmap item, not a screen |

## API gaps

Sent to the citations session (session_01NCKqUjFmwigY47FNFP6sEE) as they were found; none is worked around on the
client. Its answer (2026-11-27): 8 in its cases PR, straight after #296; 1, 2, 4 and 5 in its "citations to page
parity" PR after that; 3 is the Data track's (prints, `OutputApiEndpoints`), and until then the classic PDF link is
the way it works; 6 waits on the API session's PR 10 (`TransitionChecks`), then the citations session adds issue,
delete and restore; 7 waits on the Permissions track's deleted-records filter, then `GET /citations/deleted`.

1. **The state's citation profile on the client.** `ClientSettingsDto` carries `state` only. The screens need, from
   `StateProfile`: whether the state has its own printed citation form (Print, docket and page) and whether a
   demanded earlier hearing waives the minimum days. Coming as two booleans on `ClientSettingsDto` (working names
   `hasStateCitationForm`, `earlierHearingWaivesMinimum`). Until then those inputs show only where the record
   already holds a value, and Print is not offered.
2. **The violation flag catalogue's labels and groups** over HTTP (coming as `GET /citations/violation-flags`). The contract has the keys (`ViolationFlagKey`,
   an enum of names such as `UnableToStop`), not what the form calls them or how it groups them; the grid must not
   invent either. Until then the flags are shown read only, by key, and edited on the classic page.
3. **A print route under `/api/v1`**, or confirmation that linking to `/citations/{n}/texas-pdf` is the intended
   way for the React app.
4. **Create with the defendant, location, court and charges**, so a new citation is one call (as arrests' API PR 7).
5. **A choice field for a court appearance in the repeated hour**, as `issueDateChoice`.
6. **Allowed actions with refusal reasons** (API PR 10): then the client stops deciding when Issue and Delete are
   offered.
7. **A deleted-citations list**, so a delete can be restored after the Undo notice is gone.
8. **The citation save does not apply `IncidentLinkRules`**: a link to a voided or archived incident is accepted,
   where the arrest save refuses it (#317, the conductor's ruling of 2026-11-27). The incident picker does not offer
   a voided incident meanwhile.

## Testing

- **Vitest:** routes guarded without `citation.read`; list search params, including the description kept out of
  the URL; `toUpdateCitationRequest` (untouched fields from the newest read, blanks as null, `satisfies`); the
  issue checklist (pending, issued, warnings); Modify on an issued citation warns first; Issue saves first, shows
  `problems` from a 422; delete hidden on an issued citation, `citation.delete.not-draft` shown as worded; a
  hidden record type renders no section; the form refresh (a newer read during an edit keeps the edit and the
  base version); axe on each screen and dialog.
- **Playwright** (`web/e2e/citations.spec.ts`, importing from `./test`): the list in the URL with Back; Modify,
  Save and Release under the lock; a second visitor sees the holder and the take-over; a newer read during an edit;
  a new citation from the keyboard; Issue refused with the checklist, then issued once complete; delete a pending
  citation and Undo; the needs-correction filter.
- **Axe crawl:** the routes above in `scripts/demo-browser/a11y.js`.

## Not in this item

- **Void, amend after issue, court disposition, e-citation devices, stop data, juvenile confidentiality on
  citations:** not in the domain or the API; roadmap items, not screens.
- **The related-records view:** a classic link, as on the other record screens.
- **Printing in the browser:** the server's PDF only.

## Review of this specification

To be filled in by the fresh agent's attack before PR 1 merges.
