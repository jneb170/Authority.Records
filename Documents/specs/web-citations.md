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

- [x] **PR 1. This specification** (#351), by itself, no code. Attacked by a fresh agent on 2026-11-27; its 15
      findings are folded in (see [Review of this specification](#review-of-this-specification)).
- [x] **PR 2. List and record, read only.**
  - `/app/citations`: filters, sort and page in the URL (the description search kept out of it), the lock holder,
    "Issued" and "Needs correction".
  - `/app/citations/$citationId` and `/app/citations/by-number/$recordNumber`: every section the classic page shows,
    read only, including the issue checklist.
  - Navigation entry moves to `to`, the router line, permission names, route guards, Vitest, Playwright and axe
    crawl entries.
- [x] **PR 3a. Editing the citation's own details under the lock.** Modify, Save and Release with the shared
      `LockBanner`, record versions and the shared form refresh; citation number, description, issue date and time
      (the repeated hour, a zone other than the agency's), court, location (the shared `LocationPicker`). An issued
      citation through "Correct issued citation…" with its warning (`LockBanner` gained `modifyLabel`). Built with PR 6
      as one PR, "entry and correction". The save sends every part it does not edit back exactly as read
      (`citationForm.ts`, `toUpdateCitationRequest`), because a part left out is deleted.
- [x] **PR 3b. The defendant and the snapshot, under the lock** (#492). The defendant (name search; a new name through
      `DuplicateReview`), the snapshot ("Defendant at the time of the citation") with the SSN keep-or-replace.
- [x] **PR 4. The rest of the form, under the lock:** officer, vehicle, offense and court appearance, the
      state's form fields, violation flags (`CitationParts.tsx`). Each part goes back exactly as the newest read has it
      unless one of its fields changed; then the changed fields as typed over that read, and the part as null (deleted)
      only when every field of it is blank (`toPartRequests`). The flags are the catalogue's boxes
      (`GET /citations/violation-flags`), the hand-ticked ones sent once changed, a charge's shown and never sent. The
      docket and page are edited only where `hasStateCitationForm`, the earlier-hearing demand shown only where
      `citationMinimumWaivedOnEarlierHearingDemand`. The officer can be taken from a name record (`sourceNameId` and its
      number). The citation's vehicle stays its own text: 1.9 PR 7 (#722) links it to the vehicle index beside it (`CitationVehicleLink`), never changing it.
- [x] **PR 5. Charges and incidents, under the lock**, staged and sent in the one save (see
      [As built: charges and incidents](#as-built-charges-and-incidents)).
- [x] **PR 6. New citation**, `/app/citations/new` and `?incident=<id>`, in one press: since #382 one POST carries the
      defendant, place, court, incidents and charges, so there is no second step.
- [x] **PR 7. Issue and delete.** The issue checklist before Issue, Issue under the lock, delete for a draft with
      Undo on the list (see [As built: issue and delete](#as-built-issue-and-delete)).
- [x] **PR 8. Narratives, print and export.** The shared `NarrativesSection`; the state's printed citation (a link
      to the classic print page); the list's CSV export (built, Export to CSV on the list). See
      [As built: narratives and print](#as-built-narratives-and-print).
- [x] **Item finished.** No pattern changed, so `ARCHITECTURE.md` and the conventions skill keep their text (the
      React citations line of the conventions' as-built note is brought up to date); the API gaps still open are
      reported to the conductor.

## As built: narratives and print

- **Narratives.** The shared `NarrativesSection` in a "Narratives" card, with a citation owner
  (`citationNarratives.ts`, as `incidentNarratives.ts`): add, edit under the narrative's own lock, and delete while the
  citation is being edited, pending or issued. On an issued citation that is while it is corrected, as the server
  allows (owner ruling, `Documents/rulings/web-citations.md`); each change is saved at once, asks for no correction
  reason and is not listed in "Corrections after issue", and both the correction's question and its warning say so.
  "Press Modify to add one" shows only where the plain Modify is offered (a pending citation), never beside "Correct
  issued citation…". Add and edit need `citation.write` and `records.write`, delete `citation.write` and
  `records.delete`; the list needs `records.read`, and is not read once the citation is deleted here.
- **Print.** Where `hasStateCitationForm`, the header links to the classic print page in both sizes ("Print citation
  (letter)", "Print citation (4-inch)", `/citations/{n}/texas-print?size=letter|4`), in a new tab and said so to a
  screen reader; never to `/texas-pdf`. The note beside the record now names only the defendant's removal as classic.
  Since classic retirement B6a both went: see [As built: classic retirement B6a](#as-built-classic-retirement-b6a).
- **Export** was built before (`ExportCsvButton` on the list, `outputRequests.test.ts`).
- **Not here.** The incident screen's citation rows and "Add citation" already open the React screens (#682). The
  location screen's own being-deleted gate stays in `locations/api.ts`: like the citation's, it is not the shared
  `deletedRecords.ts` helper's kind (a deleted location answers 404, with no `isDeleted` to read), and moving it
  would change the location screen for no gain here.

PRs 3 to 8 may merge in another order when the API or a shared piece lands first; the order above is the preferred
one.

## As built: issue and delete

PR 7. `CitationActions.tsx`, in a "Status" card under the issue checklist; the calls in `api.ts` (`issueCitation`,
`deleteCitation`, `restoreCitation`).

- **When offered.** No allowed-actions route exists (API gaps, 6), so the screen decides and the server still does:
  Issue for `citation.write` on a pending citation while this user edits it (the server issues only under the caller's
  lock); Delete for `citation.delete` on a pending citation not locked by another user. Neither on an issued citation,
  even while it is corrected. The button reads "Issue…" whether or not it saves first: a name starting "Save" would read
  as the form's Save.
- **Issue.** With unsaved changes (typed, or a defendant, copy or link staged) the hook's `saveForIssue` saves first
  through the same rules as Save and keeps the lock; a save that fails, is refused or stops on a question sends no
  Issue, its own message shown and the edit kept. Then `issue-check` is read again (`staleTime: 0`) and the
  confirmation ("Issue citation {number}?") lists that check's problems. A 422 `citation.issue.incomplete` puts the
  refusal's `problems` in the checklist ("The citation was not issued"), in the server's words, focus on the
  checklist, until a newer check is read; the edit goes on. Issued: "Issued.", the lock released, every citation read
  again.
- **Delete.** Asked first ("Delete this pending citation?", saying unsaved changes are discarded). While editing, the
  edits are dropped and this user's lock released, and the delete is sent once the lock has left edit mode (the location
  screen's way); a lock this user holds in another tab is released first. From the moment it is sent the citation is
  marked deleted in this tab's cache (`markCitationDeleted`), and every read of it (the record, the checklist, charges,
  incidents, corrections, narratives) is gated by `unlessDeleted` from `api.ts`; a refused delete clears the mark,
  shows the refusal as worded (`citation.delete.not-draft`) and reads the citation again. Deleted, the list says
  "Citation #n deleted." once (history state `citationDeleted`, never the URL) with Undo, which restores the citation
  and opens it. Back to it in the same tab says "Citation not found" with Try again, which clears the mark and reads it
  again (restored elsewhere meanwhile), as the arrest screen does. Edits still shown after an edit that ended unsaved
  (lapsed, a version conflict) are discarded too, so the list opens without the leave prompt.
- **Not here.** The location screen's own being-deleted gate stays in `locations/api.ts` (PR 8's line); citations use
  the arrests' cache mark, not `web/src/api/deletedRecords.ts`: that helper reads `isDeleted` from the cached record,
  and the citation read has no such field (a deleted citation is a 404). The accessibility crawl has no pending citation to show Issue on (the demo seeds issued
  ones), so the dialogs are checked by axe in the Vitest tests.

## As built: charges and incidents

PR 5. Owner rulings for this item: `Documents/rulings/web-citations.md`.

- **Sections.** `CitationCharges.tsx` and `CitationIncidents.tsx`, returned by `useCitationEditing` (`parts.charges`,
  `parts.incidents`) and rendered in read mode too, each only for a role that may read its type (`charge.read`,
  `incident.read`). The charge search is the shared `ChargePicker` (citation-eligible only, `effectiveOn` the issue
  date's date part as typed); the incident search is the arrest's `IncidentSearch` (voided and archived incidents left
  out by the server).
- **Staging.** `citationLinks.ts` stages incidents with the arrest's `stageAdd` and `undoRemove` (`arrests/links.ts`),
  with no arrestee and no primary, and holds the charges' own staging (an arrest's charges are whole lines). Each staging button replaces itself, focus goes to the row (or the search when the row is gone), and a
  polite status says what changed. Staging renews the lock, as typing in either search does.
- **The save.** With the newest citation it reads the linked incidents and charges whose changes are staged
  (`staleTime: 0`), reconciles (`reconcileCitationLinks`: an add already linked, a remove no longer linked, dropped)
  and sends the four lists in the one `PUT` (`toUpdateCitationRequest`'s `links`). Saved, nothing stays staged.
- **Refusals.** `incident.review.pending`, `incident.link.voided` and `incident.link.archived` show on the Incidents
  section (naming the incident from the problem's `incidentId`), `charge.not-in-effect` on the Charges section, focus
  on the section's heading, everything staged kept and the edit going on. For a role without the section, the same
  refusal is the save's own error.
- **Unsaved.** Staged links that still change the citation (against the links as last read) count as unsaved: Release
  asks, leaving asks, and the version the edit began from stays.
- **In effect.** Every row, linked or staged, is asked about on the issue date (`useChargesInEffect`); a "Not in effect
  on …" line where the server says so, none on a row being removed or while the answer is unknown.

## As built: warn, don't block, on drafts

Usability item 7 (`Documents/backlog-react-usability.md`; rulings in `Documents/rulings/usability.md`). Where the
agency's Court picklist setting requires a court:

- **Create and save warn.** New citation and a pending citation are saved without a court. The field says "Your agency
  needs a court before the citation is issued. You can save without one for now." while it is empty
  (`courtDraftWarning`, `citationForm.ts`), and the issue checklist lists the court as a problem.
- **Issue blocks.** Issuing needs a court whatever the setting, as the law does (`CitationIssueRequirements`, the 422
  `citation.issue.incomplete`).
- **An issued citation's save blocks**, as before ("Court is required.", `SaveCitationPageCommandValidator`): a
  correction cannot clear the court; the field is then marked required.
- **The warning shows while editing**, and on New citation, never in view mode, where nothing can be saved.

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
- **Records or court clerk.** Dense, sortable lists; finds a citation by date or description, or sorts by
  citation number (the list has no number filter; see [API gaps](#api-gaps)); exports the list; prints the state's
  form.

A citation is a charging instrument. The defendant snapshot is the person as they were when cited, not the name
index record, and the screen never blurs the two. Once issued it is the document the defendant holds: the screen
never lets it slide back to a draft. The `rms-data-entry` skill says an issued citation is locked and corrected
through the court or a formal amendment, not an edit; the server today allows an edit under the lock. The screen
offers that edit only as an explicit correction, says that it does not change the defendant's copy, and the owner
decides the rule (see [Decisions taken](#decisions-taken)).

## What the Blazor pages do today

Inventory taken on 2026-11-27 from `CitationList.razor` (CL), `CitationCreate.razor` (CC), `CitationDetails.razor`
(CD), `CitationRelationships.razor` (CR), `CitationTexasPrint.razor` and `TexasCitationPdf.cshtml` (the PDF).

| Page | What it does |
|---|---|
| CL (`/citations`) | Filters in a collapsed panel, applied as you type: description contains (at most 200), issue date from and to (to includes the whole day), Issued: All, Issued, Pending, "Issued, needs correction". `?issued=correction` presets the last (the dashboard links to it). Columns: record #, citation # (falls back to "#n"), description (truncated), issue date, Issued or Pending, lock with the holder's name. Sorts on num (default, descending), citationnum, description, issuedate, issued. Paged; a page past the end shows the last. Count, "n filters applied", empty states "No citations match your filters." and "No citations recorded." CSV export of the filtered list. "New Citation" and the New hotkey for `citation.write` |
| CC (`/citations/create`, `/incidents/{n}/citations/create`) | Description (at most 500, optional), issue date and time (required, defaults to now, "time unknown" makes it a date, not in the future), citation number (at most 50, "Generate", else assigned by the agency's format), incidents (multi-select, for `incident.read`), charges (citation-eligible, in effect on the issue date). No defendant, location or court here |
| CD (`/citations/{n}`, `/incidents/{n}/citations/{n}`) | Header: citation number, Issued or Pending, lock badge, Print (when the state has a printed form). The issue checklist (problems, red once issued: "issued without everything a citation must carry… prints marked 'Draft – not valid'") and the warnings. Sections: details (number, defendant, description, issue date, court, issued, location); "At Time Of Name" (the snapshot); officer or complainant; vehicle; the citation form fields (offense, speed, court appearance, signatures, bond, the state's docket and page); violation flags; charges; linked incidents (for `incident.read`); narratives. Modify under the lock with a countdown and take-over; Save saves and releases the lock (as on the incident, 30 November); Release with unsaved changes asks. In Modify only: Issue ("Issue this citation? An issued citation can't be set back to pending. Unsaved changes are saved first.") while not issued, and Delete for `citation.delete` |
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
| Create | `POST /citations` (`issueDate` required; `description`, `incidentRecordNumbers`, `citationNum`, `entryTimeZoneId`, `issueDateChoice`, `issueTimeUnknown`, and since #382 `defendantNameId`, `locationId`, `courtId`, `chargeIds`) | 201 with the record, or only `{ recordNumber }` for a role that may create but not read |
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
| Print | `/citations/{n}/texas-pdf?size=…` (a Razor Page, not `/api/v1`), each load logged as a print | See [Print and export](#print-and-export-pr-8) and [B6a](#as-built-classic-retirement-b6a) |
| NIBRS | `GET` and `PUT /citations/{id}/nibrs`, `PUT /citations/{id}/nibrs/links/{incidentId}`, `POST /citations/{id}/nibrs/acceptance` and `/deletion`, `GET /citations/nibrs/code-lists` | See [B6a](#as-built-classic-retirement-b6a) |
| Pickers | `GET /names`, `POST /names/matches`, `POST /names`; `GET /locations`; `GET /charges` (`q`, `effectiveOn`); `GET /incidents/search` | Through the shared pickers and `web/src/api/names.ts`. The name and incident searches still send the typed text in a URL; API PR 15 moves search text out of URLs, and the shared pickers follow it (see [API gaps](#api-gaps)) |
| Picklists | `GET /picklists/{type}`, `/picklists/{type}/setting` (whether Court is required), `GET /picklist-items` | Court, ViolationSourceType, ViolationGroup, SpeedBand, the state and plate-state lists |

Rules from the API the screens depend on:

- **Issue date** is the time on the clock with `entryTimeZoneId`, no offset and no `Z`, as arrests (see
  [Times](#times)). A time in the repeated hour needs `issueDateChoice` when the agency's setting is Ask.
  `issueDate` in every answer is the time on the clock in the citation's own zone, shown as it came with
  `issuedAtZone` beside it. The court appearance is a wall-clock time too, with `courtAppearanceZone`.
- **The snapshot's SSN** comes back masked; the mask sent back with the same defendant keeps the stored number.
- **The server refuses** a save on an issued citation without the caller's lock, an issue without it, any write
  under another user's live lock, an issue time in the future (400 validation, "Issue time cannot be in the
  future."), a blank number on an issued citation ("An issued citation keeps its citation number."), a save of an
  issued citation without `correctionReason` while the agency's `CitationCorrectionReason` setting requires it (400 on
  `correctionReason`, "Say why you are correcting this issued citation.", checked before the lock), a change to
  incident links by a caller without `incident.read`, and a new defendant by a caller without `name.read`.
- **The court requirement is checked on an issued citation's save only**: where the agency's Court picklist setting
  requires a court, a pending citation is created and saved without one, and Issue refuses it (a court is a legal
  element whatever the setting); see [As built: warn, don't block, on drafts](#as-built-warn-dont-block-on-drafts).
- **A save replaces `texasDetails`** too: a save that leaves it out clears the docket and page number, so the body
  always carries it as read. `violationFlags` sent as `null` keeps the flags.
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
  Enter, trimmed, at most 200 characters. The first pause of a burst of typing adds a history entry and the later
  ones replace it; pauses more than two seconds apart are separate bursts, so a second search has its own entry. The SSN rule of the other lists does not apply: those guard a term that would go
  into a URL, and this one goes in a POST body, which the server audits with the search text masked (#330).
- **Filters:** in a `role="search"` form, open by default. Issued is a select: Any, Issued, Pending, "Issued, needs
  correction" (`isIssued=true&needsCorrection=true`). Clear, and the count of filters applied.
- **Columns:** record #; citation # (or "—"); defendant, from the snapshot (`atTimeOfName`: last or business name,
  first), the person as cited, never `defendantName`, which is the name record as it is now; description
  (truncated, the full text in its title); issue date as it came, in the agency's 12- or 24-hour format, with
  `issuedAtZone`, or the date and "time unknown"; Issued or Pending (`StatusBadge`); lock (`LockBadge`, with the
  holder's name from `/users/display-names`).
- **"Needs correction"** is both a filter and, since #382 (`needsCorrection` on `CitationDto`), a flag on every row
  and on the record of an issued citation that lacks an element. The filter's description says "Issued citations that
  lack something a citation must carry".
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

- **Header:** who, what, when and where, since roadmap 4.13 PR 2 ([as built](4.13-record-screens.md#as-built-pr-2)):
  the heading is the citation number, else "Citation #n", and the violation; the defendant's name from the snapshot
  is under Who and the issue date with zone under When; Issued or Pending, and the lock badge; actions "Related records"
  (classic, for `records.read`), Print (PR 8) and "Open in the classic view" (removed in classic retirement B6b).
- **Issue checklist** (`GET /citations/{id}/issue-check`), under the header:
  - On a pending citation with problems: "Before this citation can be issued:" and the server's messages, as a
    list. Without problems: "Ready to issue." Warnings follow, as warnings.
  - On an issued citation with problems: an alert, "This citation was issued without everything a citation must
    carry. Its printed copy is marked 'Draft – not valid'. Correct it, or deal with it as your agency's procedure
    says.", and the list. This is the "Needs correction" state of the list.
  - It is read again after every save, so it is always the server's current answer. The screen never works out a
    requirement itself: the requirements are the state's and the agency's (`CitationIssueRequiredFields`,
    `CitationMinimumDaysToAppearance`), and only the server knows them.
- **Citation:** citation number (at most 50; on a pending citation, clearing a saved number asks first, as arrests:
  a number is assigned only on create; on an issued one it cannot be cleared, "An issued citation keeps its citation
  number."), issue date and time (see [Times](#times)), description (at most 500), court (the Court picklist;
  where `/picklists/Court/setting` requires it, an issued citation's save needs it and a pending one's only warns, see
  [As built: warn, don't block, on drafts](#as-built-warn-dont-block-on-drafts); a retired item or another agency's is kept, as `PicklistField`
  does), issued (read only).
- **Defendant at the time of the citation** (the snapshot), with a link to the name record. Its description:
  "Kept on this citation, apart from the name record." Fields as the classic card: name type,
  last or business name, first, middle, date of birth, sex, race, driver licence number and state, height, weight,
  SSN, primary address. Person-only fields are hidden for a business unless they hold values. Limits from `NameSnapshotInputValidator`,
  named in each Zod rule. The SSN comes masked and goes back unchanged with the same defendant (the stored number is
  kept); a replacement is typed in full; a mask is never sent with a new defendant. "Copy from the name record" (the
  classic page's "Copy current Name") is staged and sent as `refreshAtTimeOfName` with no snapshot, so the server copies
  the name's details, SSN included, and the browser never handles the number; it needs `name.read` and a linked name,
  and asks first when it would discard edits to the snapshot. The snapshot is sent only when one of its fields is
  edited, and a save is not sent when another user changed the defendant after the snapshot was edited for the one the
  user started with. The section shows when the snapshot was last recorded, and by whom (the server stamps a copy and a
  save of typed details alike, so it does not say which). Removing the defendant without another was the classic
  page's ("Clear Name") until classic retirement B6a: see [As built: classic retirement B6a](#as-built-classic-retirement-b6a).
- **Vehicle:** plate number (20), plate state, plate year, model year, make, style, colour (50 each), commercial
  vehicle, hazardous material.
- **Violation:** violation source (ViolationSourceType), section (50), violation group (ViolationGroup), primary
  violation description (250), speed and zone (whole numbers, 0 or more), speed band (SpeedBand), other violations
  (1000), occurred at (free text, 250), the violation flags (`violationFlags`): a checkbox grid in the catalogue's
  sections and order (`GET /citations/violation-flags`), with its labels. Only the flags ticked by hand are edited;
  one a charge brought shows ticked, "(from a charge)", and cannot be changed here (the server owns it). The save
  sends the hand-ticked list once it changed, and `null` (kept) otherwise.
- **Place:** the location (shared `LocationPicker`; read mode shows the address, linked to its record).
- **Court appearance:** date and time (wall clock, labelled with `courtAppearanceZone`; see [Times](#times)),
  appearance location
  (`LocationPicker`, labelled "Appearance location"), "Defendant demanded an earlier hearing" (only where the state's
  law lets the demand waive the minimum days, `citationMinimumWaivedOnEarlierHearingDemand`; elsewhere not shown, and
  the server keeps none).
- **Officer or complainant:** officer name (required once any officer field is filled, 250), title (100), badge or
  ID (50), unit (50), optionally taken from a name record (`sourceNameId`).
- **Acknowledgement and bond:** affidavit signed date, complainant signature (150), defendant signature (150),
  receipt number (50), accepted bond notes (500). The fields carry the server's labels and no hint of what to type:
  what a refusal to sign means is the law's (in Texas, Transportation Code 543.002(a) sends the person before a
  magistrate), not a value this form suggests.
- **The state's form fields:** docket number (50) and page number (25), edited only where the state has its own
  printed form (`hasStateCitationForm`); where it has not, shown read only when the record already holds them (the
  server neither writes nor removes them there), and not at all otherwise.
- **Charges** (`charge.read`): offense, the server's labels (`levelLabel`, `statuteLabel`, `nibrsLabel`, and the
  state code only where the server gives one, so an agency outside Texas never sees a DPS code), "Citation
  eligible", "Inactive" (dimmed, with the word), date linked. In Modify (PR 5): add with the charge picker,
  citation-eligible charges only, searched as in effect on the issue date (`effectiveOn`); remove staged with Undo.
  Whether a charge is in effect on the issue date (as typed while editing) is the server's answer
  (`GET /charges/in-effect`), shown as a warning as on arrests, never compared on screen; the save refuses a new charge
  not in effect (`charge.not-in-effect`), shown on the section (the owner's ruling of 15 December 2026,
  `Documents/rulings/web-citations.md`).
- **Incidents** (`incident.read`): incident # and record #, linked, date linked. In Modify (PR 5): link with the
  incident search (no voided or archived incident offered), unlink staged with Undo.
- **Narratives** (PR 8, `records.read`): changed while the citation is edited, an issued one's while it is corrected
  (see [As built: narratives and print](#as-built-narratives-and-print)).
- **Record:** record #, created and updated, each at a time and by a person ("you" for the user).
- **A record type the user cannot read is not rendered at all**, never as an empty section or "None": without
  `incident.read` no Incidents section; without `name.read` no name link and no defendant column; without
  `location.read` no location or appearance location at all (the citation holds only their ids; its own
  "occurred at" text is still shown);
  without `charge.read` no Charges section; without `records.read` no Narratives. The snapshot, vehicle, violation
  and officer sections are the citation's own record and are always shown.

**Editing** follows the arrest record and the shared pieces:

- Modify, Save and Release with `useRecordLock` and `LockBanner` (`holder` with `userId`, take-over from the
  banner); renewal on input; Save saves and releases the lock; Release with unsaved changes asks; `useBlocker` guards leaving.
- **Modify** is offered for `citation.write` on a pending citation. On an issued one the action is "Correct issued
  citation…", a separate button, never the plain Modify or its hotkey, and it asks first: "This citation has been
  issued. The defendant holds the copy issued to them, and a change here does not change it. Correct it here only
  as your agency's procedure allows." (Continue / Cancel.) The server allows the edit under the lock, so the screen
  offers it; the domain skill says corrections after issue go through the court or a formal amendment, so it is an
  explicit step, and the owner decides the rule (see [Decisions taken](#decisions-taken) and
  [API gaps](#api-gaps): a correction reason and the roles that may correct). The owner decided on 30 November 2026
  that a correction needs a reason by default: the correction asks for it ("Reason for the correction", required
  while `citationCorrectionReasonRequired` in `/agency/settings` is true, the agency's `CitationCorrectionReason`
  setting), the server's 400 on `correctionReason` goes on the field, and the record lists every correction after
  issue, newest first, with who and why (`GET /citations/{id}/corrections`, "Corrections after issue").
- **Renew before any other write**, as arrests: while editing, Issue, Delete and a narrative change first renew
  the lock and are not sent if the renew fails.
- **The save body** (`toUpdateCitationRequest`, typed `satisfies Required<UpdateCitationRequest>`) is built from
  the newest read: an untouched field goes back as that read has it, a changed one as typed, blanks as `null` where
  the contract allows. The form refreshes from each newer read with `useRefreshFromRead(form, latest, { paused:
  saving })` and the version the edit began from is `useEditBaseVersion`; the save sends it as `expectedVersion`. A
  409 `concurrency` ends the edit as a lost lock, with "Show the newest version", as on every record screen.
- **Changing the defendant:** as arrests, chosen with the name search or created with "New name…" (search before
  create, `DuplicateReview`), staged with Undo; the server copies the snapshot from the new name on save, none of the
  previous person's details is shown under the new name, the copy is edited in a second save, and an SSN mask is never
  sent with a new name. Choosing another defendant with edits to the snapshot asks to discard them first.
- **Staged incident and charge changes** are reconciled with the newest read as on arrests: an add already linked
  or a remove no longer linked is dropped. A refusal for a linked incident (`incident.link.voided`,
  `incident.link.archived`, `incident.review.pending`) is shown on the Incidents section in the server's words,
  naming the incident, with everything staged kept.

### Times

As on the arrest record (`Documents/specs/web-arrests.md`, Times), for the issue date and the court appearance:
entered in the agency's zone, the zone named in the description; an untouched field sent back exactly as read, with
no choice; a changed one checked with `resolveLocal` against the agency's `nonexistentLocalTime` and
`ambiguousLocalTime` ("Which 1:30?"); "Now" for the issue date; a citation whose issue time is unknown reads "Date
only; time of day unknown", and changing its date asks for a time too.

The court appearance is different: the server stores it as a time on the clock with a zone and resolves nothing
(`Citation.cs`, the appearance and its zone). So it is shown as it came, labelled with `courtAppearanceZone`, and a
changed one is sent as typed; its zone becomes the save's entry zone (the agency's), and the field's description
says so. No "Which 1:30?" for it: there is no instant to choose. A citation whose zone differs from the agency's
shows both labels, never one converted into the other. The issue date may not be in the future: the form says so before the server
does, using the agency's clock, and the server still decides. The charge search date is the date part of the issue
date.

### New citation, `/app/citations/new` (PR 6)

One screen, saved in one press, in the paper order: issue date and time (defaults to now), citation number (blank:
assigned by the agency's format), description, defendant (name search, or "New name…" with the
search-before-create dialog and `DuplicateReview`; asked for before Create when the role can search and create names, though the
server accepts none), location, court, incidents (`?incident=<id>` preselects one;
citations have no primary incident), charges (citation-eligible, searched as in effect on the issue date).

- **"Time unknown"** is a checkbox under the time, not prominent, and says: "The date and time of the offence is
  something a citation must carry. Use this only when the time is truly unknown." The issue check does not yet count
  an unknown time as missing (see [API gaps](#api-gaps)).
- **The route** needs `citation.write`, as the classic create does, not `citation.read`: a role that may create but
  not read reaches it (its own guard, `requireWrite`-shaped, in `routes.tsx`).
- **`?incident=<id>`** is read with `GET /incidents/{id}` (needs `incident.read`) to get its record number, which the
  create takes; without `incident.read`, or when it cannot be read, the incident is not preselected and the form
  says so.
- **Before anything is sent**, the whole form passes its Zod rules. The court is not among them: where
  `/picklists/Court/setting` requires it, the field warns and the citation is created without it, since a pending
  citation's save does not need it either (see [As built: warn, don't block, on drafts](#as-built-warn-dont-block-on-drafts)).
- **The create takes everything the form holds** (#382: `defendantNameId`, `locationId`, `courtId`, `chargeIds`, with
  the issue date, number, description, time unknown and incident record numbers), so the screen sends one POST and
  nothing is saved in a second step. The court is still checked only on the save (`SaveCitationPageCommandValidator`),
  so the form asks for it first where the agency requires it.
- **If the 201 carries only `{ recordNumber }`** (a role that may create but not read), the screen says "Citation #n
  was created. Your role cannot open it." Everything typed went in the one POST, so nothing is left unsaved.
- **An incident the create would refuse** (voided, archived, or a report waiting for review: `IncidentLinkRules`) is
  not preselected from `?incident=`, and the Incidents section says why.
- "Create and start another" keeps the issue date, court and location, and the incident the screen was opened from. The New hotkey opens the screen.

**As built: scan a licence for the defendant (roadmap 2.1).** Under Defendant, **Scan licence…** (for a role that
holds `name.read` and `name.write`) opens the new-name page's scan panel (`POST /names/licence-scan`; the text is
cleared at once and never kept). What the card says is checked with the search before create (`POST /names/matches`:
name, date of birth, sex, licence number and state). Nobody is chosen without a press: a person on file is chosen as
the defendant and is not changed by the scan; otherwise **Add this person…** opens the new-name dialog filled from the
card, listing what else will be saved, and adds the card's address to the new record (not to one the agency's automatic
linking used). The citation is not created while a scan is being read.

### Issue and delete (PR 7)

- **Issue** is offered for `citation.write` on a pending citation, in Modify (the server needs the caller's lock).
  - With unsaved changes it saves first, as the classic page does. A failed save sends no Issue: the save's error
    is shown and the edit stays.
  - Then it reads `issue-check` again and asks: "Issue citation {number}? An issued citation is the document the
    defendant holds, and it cannot be set back to pending." with that fresh check's problems listed when there are
    any, never the ones from before the save.
  - The server decides: 422 `citation.issue.incomplete` shows its `problems` in the checklist, in its words, and
    focus moves there. Nothing is issued until the server says so.
  - After it: "Issued.", the checklist and the record read again, and the lock released.
- **Delete** is offered for `citation.delete`, on a pending citation only, and not while another user holds the
  lock. The server refuses an issued one with `citation.delete.not-draft`, which is shown as worded. While editing,
  the lock is released first and the delete is sent once the lock has left edit mode, as the location screen does.
  After it, the list says "Citation #n deleted." with Undo, which restores it. No read of a deleted citation runs
  again (a cache mark, as the arrests'; see "As built: issue and delete").

### Print and export (PR 8)

- **Print**: where the agency's state has a printed citation form, the header's Print offers the form in two sizes
  (letter and 4-inch), as links to the classic print page `/citations/{recordNumber}/texas-print?size=…`, which
  opens in a new tab, as the classic header does. Not to `/texas-pdf` itself: every load of the PDF is a logged
  print, and the print page loads it once, when it is interactive. The PDF route refuses outside Texas, so the
  screen only links. It is shown for `citation.read` and only where the state has the form (see [API gaps](#api-gaps)).
  The screen prints nothing itself and never assembles a citation's legal text. Since classic retirement B6a the
  links go to `/texas-pdf` itself and the print page is no longer linked: see
  [As built: classic retirement B6a](#as-built-classic-retirement-b6a).
- **Export**: the shared `ExportCsvButton` (`records.export` and `citation.read`) sends the list's filters and sort
  to `POST /citations/export`.

### Narratives (PR 8)

The shared `NarrativesSection` (`components/NarrativesSection.tsx`) with a citation owner
(`citationNarratives.ts`, as `incidentNarratives.ts`): list, add, edit under the narrative's own lock, delete, while
the citation is being edited, an issued one's while it is corrected (owner ruling). Add and edit need `records.write`
and `citation.write`; delete `records.delete` and `citation.write`; the server refuses them on a deleted citation.

## Build on what exists

Not forked; if one lacks something it is changed in place, and the Incidents (web) session is told first:

- `useRecordLock` and `LockBanner` (take-over); `useRefreshFromRead` with `paused`, `useEditBaseVersion`
  (`components/formRefresh.ts`); `unlessDeleted` (`api/deletedRecords.ts`, for a record whose read carries
  `isDeleted`; the citation's has none, so its gate is a cache mark in `api.ts`); `requireRead` (`layout/areas.ts`);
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
what the server refuses, and every call still handles a 403. The list and the record answer "Page not found" to a
user without `citation.read` (`requireRead`); New needs `citation.write` only, as the classic create does. And, once the API says which modules are switched off, "Citations is
switched off for this agency" when the agency has switched the module off.

| Element | Shown for |
|---|---|
| Modify, Save, Release, New, Issue, "Correct issued citation…" | `citation.write` |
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
| Editing an issued citation | A separate "Correct issued citation…" action with a warning, never the plain Modify, asking for a reason; the reason is required by default (the owner, 30 November 2026: the `CitationCorrectionReason` setting); who may correct is still `citation.write` | The server allows it under the lock and the screen must not hide what the server allows, but the domain skill says an issued citation is corrected through the court or a formal amendment; each correction is kept in the citation's history and the audit trail with its reason |
| Defendant in the list | The snapshot's name | `defendantName` is the name record as it is now (for a reader without `name.read`, the snapshot's); the citation is about the person as cited |
| Issue requirements | Shown only from `issue-check` and the 422's `problems` | They are the state's and the agency's; the client must not restate or loosen them |
| Issue with unsaved changes | Saves first, then issues | As the classic page; an issue over unsaved edits would issue what the officer did not mean |
| Delete | Pending only, offered outside other users' locks | Draft-only delete is the owner's rule and the server's (`citation.delete.not-draft`) |
| Print | Links the server PDF (`/texas-pdf`) in a new tab (since classic B6a; the classic print page before) | One load, one logged print; the route gates on the state; no `/api/v1` print route yet |
| State-specific fields | Shown only where the API says the state has them | `StateProfile` decides, never a check for "TX" on the client |
| Charges and defendant on create | One POST (since #382) | The create contract takes them; one press for the officer, and nothing left half saved |
| Violation flags | Shown to every agency, as neutral driving facts. Each state's printed form chooses which boxes to print (the owner, 6 December 2026) | The flags describe what happened, not a state's form. A follow-up adds a description slot (`aria-describedby`) to the shared `CheckboxField` |
| Void | Not built | The domain has no void; voids need a reason and supervisor approval (`rms-data-entry`), which is a roadmap item, not a screen |

## API gaps

**Since #382 merged (2026-11-29):** 1 (`hasStateCitationForm`, `citationMinimumWaivedOnEarlierHearingDemand`), 2
(`GET /citations/violation-flags`), 4 (the create takes the defendant, place, court and charges), 8 (the create applies
`IncidentLinkRules`), 10 (`refreshAtTimeOfName`), 11 (`needsCorrection`, now shown on every list row and the record), 12,
13 and 15 (`citationNumber` on the search) are on master. The screens use 1, 2, 4, 8, 10 and 11 so far; the rest are
for the slices that edit those parts. 9 still waits on the owner, 6 and 7 as below.

Sent to the citations session (session_01NCKqUjFmwigY47FNFP6sEE) as they were found; none is worked around on the
client. Its answer (2026-11-27): 8 in its cases PR, straight after #296; 1, 2, 4 and 5 in its "citations to page
parity" PR after that; 3 is the Data track's (prints, `OutputApiEndpoints`), and until then the classic PDF link is
the way it works; 6 waits on the API session's PR 10 (`TransitionChecks`), then the citations session adds issue,
delete and restore; 7 waits on the Permissions track's deleted-records filter, then `GET /citations/deleted`.

Its second answer (2026-11-27, after #296 merged) supersedes the first where they differ: everything but 9 and 14
goes in its "citations to page parity" PR, after its cases PR (#352). That PR carries 1 (`hasStateCitationForm` and
`citationMinimumWaivedOnEarlierHearingDemand` on `ClientSettingsDto`), 2 (`GET /citations/violation-flags`), 4, 10, 11, 12, 13, 15,
and the take-over's `expectedHolderUserId` with the citations line of `takeOverRoutes.ts`, which it owns. 5 is
answered: the appearance stays a time on the clock with its zone, and no `courtAppearanceChoice` is coming. 9 waits
on the owner. 14 is the API session's PR 15. 3 stays with the Data track. 6 and 7 wait as above.

1. **The state's citation profile on the client.** `ClientSettingsDto` carries `state` only. The screens need, from
   `StateProfile`: whether the state has its own printed citation form (Print, docket and page) and whether a
   demanded earlier hearing waives the minimum days. Coming as two booleans on `ClientSettingsDto` (working names
   `hasStateCitationForm`, `citationMinimumWaivedOnEarlierHearingDemand`). Built (#382) and used since PR 4 for the
   docket and page and the earlier-hearing demand, and since PR 8 for Print.
2. **The violation flag catalogue's labels and groups** over HTTP (coming as `GET /citations/violation-flags`). The contract has the keys (`ViolationFlagKey`,
   an enum of names such as `UnableToStop`), not what the form calls them or how it groups them; the grid must not
   invent either. Built (#382): since PR 4 the flags are the catalogue's boxes, by its labels and sections.
3. **A print route under `/api/v1`**, or confirmation that linking to `/citations/{n}/texas-pdf` is the intended
   way for the React app.
4. **Create with the defendant, location, court and charges**, so a new citation is one call (as arrests' API PR 7).
5. **The court appearance's time model.** It is stored as a time on the clock with a zone, resolved to no instant
   (`Citation.cs`), so a choice field like `issueDateChoice` has nothing to choose. Asked: is that the intended
   model? If the appearance should become an instant, a `courtAppearanceChoice` follows; if not, none is needed.
6. **Allowed actions with refusal reasons** (API PR 10): then the client stops deciding when Issue and Delete are
   offered.
7. **A deleted-citations list**, so a delete can be restored after the Undo notice is gone.
8. **The citation save does not apply `IncidentLinkRules`**: a link to a voided or archived incident is accepted,
   where the arrest save refuses it (#317, the conductor's ruling of 2026-11-27). The incident picker does not offer
   a voided incident meanwhile. Built: the save applies `IncidentLinkRules` to the links it adds or removes
   (`incident.link.voided`, `incident.link.archived`), shown on the Incidents section since PR 5.
9. **Correcting an issued citation:** a required correction reason, kept in the record's history and the audit, and
   an agency setting for the roles that may correct an issued citation, with a default the owner sets. The reason is
   built (the owner's decision of 30 November 2026): `correctionReason` on the save, required while the agency's
   `CitationCorrectionReason` setting says so (default `Required`), each correction in `GET /citations/{id}/corrections`
   and on its audit row. The roles that may correct are still open: the server's `citation.write` and lock rules
   decide.
10. **`refreshAtTimeOfName` on the citation save**, as the arrest save has, for "Copy current name".
11. **`needsCorrection` on `CitationDto`**, so the list and record can mark an issued citation that lacks an
    element without the filter.
12. **The citation save does not check that a charge is in effect on the issue date** (`SaveArrestPageHandler`
    does, `ChargeEffectivePeriods`). Built: the save refuses a new charge not in effect on the issue date
    (`ChargeAvailability.EnsureInEffectAsync`, `charge.not-in-effect`), shown on the Charges section since PR 5.
13. **The issue check does not count an unknown issue time as missing** the date and time of the offence, an
    element every citation must carry (`CitationIssueRequirements`, the offence date and time).
14. **Search text out of URLs** (API PR 15): the name and incident searches the shared pickers use.
15. **A citation-number filter on the list**, so a clerk can find a citation by its number.

## Testing

- **Vitest:** routes guarded without `citation.read`; list search params, including the description kept out of
  the URL; `toUpdateCitationRequest` (untouched fields from the newest read, blanks as null, `satisfies`); the
  issue checklist (pending, issued, warnings); Modify on an issued citation warns first; Issue saves first, shows
  `problems` from a 422; delete hidden on an issued citation, `citation.delete.not-draft` shown as worded; a
  hidden record type renders no section; the form refresh (a newer read during an edit keeps the edit and the
  base version); axe on each screen and dialog. And:
  - the SSN mask goes back unchanged with the same defendant, is never sent with a new one, and Zod accepts
    `***-**-1234`;
  - `texasDetails` always goes back as read (leaving it out clears the docket and page);
  - `violationFlags` is sent as `null` (keeps them) until a box is changed, then the hand-ticked list, never a
    charge's;
  - each part (officer, vehicle, offense, the state's fields) goes back as read unless one of its fields changed, a
    changed field over the newest read, and null only when every field is blank;
  - where the picklist setting requires a court, a pending citation and New warn and save without one, and an issued
    citation's correction refuses none before anything is sent;
  - an issue time in the repeated hour, and a citation whose zone differs from the agency's;
  - a create answered with only `{ recordNumber }` sends no save and says so;
  - a failed save before Issue sends no Issue, and the confirm lists the fresh check's problems;
  - "Correct issued citation…" is the only way into editing an issued citation, and it asks first;
  - the list's defendant column comes from the snapshot.
- **Playwright** (`web/e2e/citations.spec.ts`, importing from `./test`): the list in the URL with Back; Modify,
  Save and Release under the lock; a second visitor sees the holder and the take-over; a newer read during an edit;
  a new citation from the keyboard; Issue refused with the checklist, then issued once complete; delete a pending
  citation and Undo; the needs-correction filter; the SSN round trip (masked, kept, replaced).
- **Axe crawl:** the routes above in `scripts/demo-browser/a11y.js`.

## As built: classic retirement B6a

Classic retirement B6 (`Documents/classic-retirement-plan.md`) removes the classic citation page; its first PR, B6a,
gave the React citation what only that page offered.

- **Print** links `/citations/{recordNumber}/texas-pdf?size=letter|4` itself, in a new tab, said so to a screen
  reader. The PDF opens inline in the browser's viewer, which prints and saves it; the route logs each load as a print,
  so one press is one logged print (the classic print page loaded it once to show it, and its Print button loaded it again).
- **Remove the defendant** (in Modify, for `citation.write`, with or without `name.read`) stages the removal as the
  other defendant changes are staged: the card shows the name record struck through, "Keep the defendant" undoes it,
  and Save sends `defendantNameId: null`. Choosing or copying a name drops the staged removal; one over edited snapshot
  fields asks first, as a copy does. The snapshot stays, as the classic "Clear Name" kept it, but the save now unlinks
  it from the name record (`CitationNameSnapshot.UnlinkSource`), so the report's persons list and the API's
  `atTimeOfName.sourceNameId` no longer link the removed person (the NIBRS arrestee suggestions already read nobody
  for a citation without a defendant).
- **NIBRS** (`#sec-nibrs`, for a citation not deleted): `ArresteeNibrsSection`
  (`web/src/features/nibrs/arrestee/`, written for the arrest's B11 too) shows the arrestee fields (DE 43 shown as
  "Summoned/Cited"), and "Edit NIBRS fields" in Modify for `citation.write` edits them under the citation's lock with
  the code lists of a new `GET /api/v1/citations/nibrs/code-lists` (`GetCitationNibrsCodeListsQuery`, `citation.read`,
  audited as reference: `/nibrs/code-lists` needs `incident.read`; the tables are the ones the save validates against).
  An edit open when the server's details change is closed with a warning; ending Modify drops it. Fields typed there
  and not saved count as unsaved: leaving asks, Release asks, and the citation's Save keeps the edit open for them (a
  typed state's answer, which needs no lock, makes only leaving ask). The section lists the apprehension's other records, the linked incidents with
  "Reported as the arrestee of incident X" (for `incident.read`, sent at once), the findings, the report status with the
  state's acceptance and deletion (`ReportStatusPanel`) and the last submission. The status is the apprehension's:
  when its report is held by another of its records (the primary, or the one the state accepted), the section names
  that record and sends the state's answers to it (`nibrs/arrestee/reportStatusApi.ts`), as the classic panel did. The NIBRS
  queue, the submission screen and the incident's arrestees open a citation's row there.
- **Warrants on the defendant** (roadmap 1.16, D29): the classic page's line under its header (`ActiveWarrantsLine`)
  is the React arrest's warning (`web/src/features/warrants/ArrestWarrants.tsx` with `subject="defendant"`), at the
  top of the record, for the defendant as saved and only for a reader of both warrants and names; a citation serves no
  warrant, so it offers no service.
- Not carried over: the classic page's location mini map (`LocationMiniMap`), as on the other React records; the place
  links its location.
- The classic page and the "Open in the classic view" link stayed until B6b (below) removed them.

## As built: classic retirement B6b

The classic citation page (`/citations/{n}`, `/incidents/{i}/citations/{n}`) and its print page
(`/citations/{n}/texas-print`) are gone; each address redirects to `/app/citations/by-number/{n}` under `citation.read`
(`ClassicRedirects`), which replaces itself with the citation's own address. The page's `?autoModify=true` and the
print page's `?size=` are not passed on: the React citation has no Modify switch, and its Print offers both sizes of
`/citations/{n}/texas-pdf`, which stays. The React citation's "Open in the classic view" link went; the property item's
reports, a name's links and the audit log open the React citation.

## Not in this item

- **Void, amend after issue, court disposition, e-citation devices, stop data, juvenile confidentiality on
  citations:** not in the domain or the API; roadmap items, not screens.
- **The related-records view:** a link to the React Relationships screen (classic retirement B3), as on the other
  record screens.
- **Printing in the browser:** the server's PDF only.

## Review of this specification

A fresh agent attacked this specification on 2026-11-27 against #296 at 151545a0, master and the skills. All 15
findings held when checked and are folded in:

1. Editing an issued citation conflicts with the domain skill: now a separate, explicit "Correct issued
   citation…" step, on the owner's list, with API gap 9.
2. Create then save: the whole form is validated first (the court rule included), a `{ recordNumber }`-only 201
   sends nothing more, New is guarded by `citation.write`, a 429 on the second step is handled.
3. "Copy current name" is missing: API gap 10, a classic link meanwhile.
4. The list's defendant came from the name record: now the snapshot.
5. "Needs correction" can only follow the filter: API gap 11.
6. "Not in effect" was judged on the client without the dates or the rule: dropped, API gap 12.
7. The court appearance is a wall-clock time with a zone and nothing resolves it: Times rewritten, gap 5 reworded.
8. A hint that "refused" satisfies the signature was wrong and legally risky: removed.
9. "Time unknown" on a charging instrument: kept out of the way, with a warning, and API gap 13.
10. Citations have no primary incident; `?incident=` needs its record number: fixed.
11. Issue must save first, stop if the save fails, then re-check: fixed.
12. The print link goes to the print page, not the logged PDF: fixed.
13. Typed names in URLs: API gap 14 (API PR 15).
14. Smaller statements: an issued citation keeps its number; the citation holds no address text; a future issue
    time is a 400; the state's offence code only where the server gives one; no number filter (API gap 15).
15. PR 3 split into 3a and 3b; the incident screen's links to the record; the missing tests added.
