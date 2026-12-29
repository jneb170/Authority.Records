# Incidents in the React app

Sprint track: Front end (`Documents/sprint-2026-11.md`). Takes the incident list and editor, the shell's reference
screens (`Documents/specs/frontend-shell.md`), to parity with the Blazor incident pages
(`Modules.Records.UI/Pages/Incidents/`), and improves the report-writing workflow on the way. Model and effort:
Opus 5.5 `high` (tier 1 front-end work that adds no permission, audit or API change), except PR 6, which is NIBRS
work and runs at Opus 5.5 `xhigh` (`CLAUDE.md`).

## Progress

Keep this list current. A restarted session picks up from the first unchecked line. Each PR goes through `/ship`
with the rule book's changes, and re-checks `web/openapi/v1.json` after every merge of `master`.

- [x] **PR 1. This specification** (#254, merged 2026-11-26), by itself. Attacked by a fresh agent on 2026-11-26; its findings are
      folded in (see [Review of this specification](#review-of-this-specification)).
- [x] **PR 2. Start a report, location and charges** (#268, merged 2026-11-26). Also the stale-save fix (untouched
      fields from the newest read) and the server's length limits from #241.
- [x] **PR 3. Lifecycle and readiness** (#282, merged 2026-11-26). Open, close, archive, void, reopen, delete and
      restore, gated by report approval through `GET /incidents/{id}/review`; the readiness checklist; the status and
      review banners; the deleted list; the possible-duplicate warning; `/app/incidents/by-number/{n}`; the shared
      pickers in `components/`.
- [x] **PR 4. Narratives** (#294, merged 2026-11-26). List, add, edit under the narrative's own lock, delete; record
      versions (#278) on incident and narrative saves; take-over of a narrative's lock (#302, merged).
- [x] **Shell: landing and withheld areas** (#308, merged 2026-11-27, asked by the conductor after #284). `/app` lands on the first
      screen the user can read, "Page not found" links there, and a route of a type the user cannot read answers as not
      found (`web/src/layout/areas.ts`, `requireRead`). The "{Module} is switched off" wording follows the
      Permissions track's `/auth/me` field.
- [x] **Shared narratives section** (#318, merged 2026-11-27, asked by the conductor for the Arrests screens), with
      the form refresh fix (`components/formRefresh.ts`).
      `components/NarrativesSection.tsx` behind a `NarrativeOwner` adapter; the report is its first owner
      (`features/incidents/incidentNarratives.ts`).
- [x] **Print and Export** (#332, merged 2026-11-27, with the form refresh fixes). `PrintReportButton` and `ExportCsvButton` in `components/DownloadButtons.tsx`
      on the incident list and record; `unlessDeleted` in `api/deletedRecords.ts`; "Add arrest" on the record.
- [x] **Open and Close from the review's gates** (#349, merged 2026-11-27), with Add arrest off on voided and archived reports.
- [x] **The charge warning from the server** (#353, merged 2026-11-27): "Not in effect on the date it occurred" (the wording since post-MVP item 2; "the occurred-on date" before) from `GET /charges/in-effect` (#329).
- [x] **PR 5. People, arrests and citations on the report.** Report persons (find or create a name, role, the
      details at the time, refresh, remove); the linked arrests and citations with "Add arrest" and "Add citation".
  - [x] **5a. Arrests and citations** (#383, merged 2026-11-27): the report's linked arrests and citations
        (`features/incidents/LinkedRecordsSections.tsx`, from `GET /incidents/{id}/arrests` and `/citations`), each
        row opening its record; "Add arrest" (`/app/arrests/new?incident=`) and "Add citation" (the classic create page
        until citations have a React one), withheld where the server refuses the link (voided, archived, review
        pending). Lock holders' names from `api/users.ts`.
  - [x] **5b. People** (in review): the People card (`features/incidents/PeopleSection.tsx`, `people.ts`) over
        `/incidents/{id}/persons` (1.25 slice F, #387) replaces the link to the classic page. See
        [People, arrests and citations](#people-arrests-and-citations-pr-5).
- [x] **PR 6. NIBRS segments** (Opus 5.5 `xhigh`, in review). Offenses (with "Add from charges"), victims, offenders, the
      check findings, and the administrative segment and clearance (`features/incidents/nibrs/`; see [NIBRS](#nibrs-pr-6)).
      Over the NIBRS track's `/incidents/{id}/nibrs`
      routes and segment writes (1.2 PRs 6a and 6b, #386 and #390) and its code lists and field rules
      (`GET /nibrs/code-lists`, 1.2 PR 6c, asked on 4 December when this PR found the screen would otherwise have to
      copy the FBI's lists and `NibrsOffenseFields`).
- [x] **Correct incident number** (the owner's ruling of 14 December 2026, `Documents/rulings/web-incidents.md`): the
      separate, permitted, audited action with a reason; see
      [As built: Correct incident number](#as-built-correct-incident-number).
- [ ] **Item finished**: `ARCHITECTURE.md`, the conventions skill if a pattern changed, report.

PRs 3 to 6 follow whichever endpoints merge first; the order above is the preferred one.

## Who it is for

- **Patrol officer** (`Documents/personas.md`): the incident report is the main entry screen. Finish it fast,
  keyboard only, never type a place or an offense twice, and see before opening the report what is still missing.
- **Sergeant and records clerk**: read the report and its state at a glance; the lifecycle actions their
  permissions hold, each with what it does spelled out; the deleted list.
- **The Incidents track (1.1)**: a place in the editor for the approval screens (see
  [Room for report approval](#room-for-report-approval)).

## What is on `master` and what this item uses

| Need | Route | State |
|---|---|---|
| List, search, read, save | `GET /incidents`, `GET /incidents/search`, `GET`/`PUT /incidents/{id}`, lock steps | on `master`, used by the shell |
| Create a draft | `POST /incidents` (numbers and description only) | on `master` |
| Locations: search, read, create | `GET /locations`, `GET /locations/{id}`, `POST /locations` | on `master` |
| Charge search | `GET /charges?q=&effectiveOn=` (`charge.read`) | on `master` |
| Charges on the incident | `GET /incidents/{id}/charges` (`RecordChargeDto[]`); changes go in the `PUT` | on `master` |
| Narratives | `GET`/`POST /incidents/{id}/narratives`, and `/narratives/{id}` with its lock steps | on `master` (#241) |
| Picklists | `GET /picklists/{type}` (active items); labels by id, inactive included, `GET /picklist-items?ids=` | on `master` (#241) |
| Lifecycle, delete, restore, deleted list, readiness, duplicates, by number, lock takeover | 1.25 slice A | on `master` (#241) |
| User display names (voided by, reopened by) | a small 1.25 PR after slice A | planned |
| Narrative authors | post-MVP item 12 PR 1: the narrative's own answer names them (`Documents/specs/narrative-kinds.md`) | built |
| Arrests, citations and their links to incidents | 1.25 slices B and C | planned |
| Report persons | `/incidents/{id}/persons` (1.25 slice F, 13a) | on `master` (#387) |
| Relationships, the map key | `/incidents/by-number/{n}/relationships` (1.25 PR 13); the map key in `/locations/map-settings` | on `master` (#698) |
| The case on an incident | 1.25 slice D | planned |
| NIBRS view, segments, administrative segment, clearance | `/incidents/{id}/nibrs` and its writes (1.2 PR 6a and 6b) | on `master` (#386, #390) |
| NIBRS code lists and field rules | `GET /nibrs/code-lists` (1.2 PR 6c) | #494 |
| Submit, approve, return, withdraw, the review queues | 1.1 PR 4 (Incidents track) | on `master` (#279); the screens are 1.1's (PR 5b) |
| Whether the agency requires report approval now, and what this user may do in review | `GET /incidents/{id}/review` (`approvalRequired`, `actions`) | on `master` (#279) |

## Screens

### Start a report (`/app/incidents/new`, PR 2)

The Blazor create page takes the numbers, a description and charges, and leaves time and place to the details page.
Here the officer enters the whole first page of the report once, in the order of the paper form:

1. **Report numbers**: incident number (blank takes the agency's next number, which `CreateIncidentHandler`
   generates; the field's description says so), CFS number, local number.
2. **When and where**: occurred from, occurred to and reported on (agency zone, the editor's clock-change handling;
   post-MVP item 2) and the location picker.
3. **What happened**: description, and the offenses as charges (the charge picker).

**Create report** (button and the agency's Save hotkey):

1. Both are disabled while a create is in flight, so one press creates one report. `POST /incidents` with the
   numbers and description.
2. Only when time, place or charges were entered, `PUT /incidents/{id}` with them. A Draft saves without the lock
   (`Incident.UpdateDetails` checks lock ownership only past Draft), so no lock is taken here. The body is built
   from the `IncidentDto` the `POST` answered (which carries the generated number) plus the time, place and
   charges, never from the form's blank number: the `PUT` replaces every field and refuses a blank number.
3. Navigate to `/app/incidents/{id}?edit=1` past the unsaved-changes blocker. The editor acquires the lock on
   mount, as Modify does (a new draft needs no reason), so the officer lands editing with nothing typed twice. The focus goes to the page's
   `h1`, as on every navigation; the report rail (below) shows what is still missing.

Failures:

- **The `POST` answers with no id** (`CreatedRecordResponse`, when its read-back failed): the report exists. Say
  "Created as ID n" with a link to it (by number once PR 3 adds that route, the classic page before) and keep the
  values on screen with a note that time, place and charges were not saved; the create button is not offered
  again.
- **The `PUT` fails** after a created `POST`: open the new report anyway, with the values the server did not take
  handed to the editor as unsaved changes and the problem shown; Save sends them once the editor holds the lock.
  The hand-over (`features/incidents/handover.ts`) is held in the query cache under its own root, not under the
  incident keys (whose invalidations would touch it), so it is in memory only, cleared with the cache on sign-in,
  sign-out and change of user, and read once. Never router history state or browser storage (the browser keeps
  those).
  If the editor cannot get the lock, the handed-over values stay on screen as unsaved changes with the lock
  banner's refusal, as after a lapsed lock.
- **A network error or a 5xx from the `POST`**: the create may have happened. Do not retry; say so and show the
  user's newest drafts (`GET /incidents?Status=Draft`, newest first) with a link to each, before offering Create
  again.
- A 400 puts its errors on the fields (`applyServerErrors`); a 403, the demo limit (`demo-limit`) and a 422 "no
  active agency" are a `ProblemMessage`.
- Leaving with anything typed asks first (`useBlocker`), as the editor does.
- Needs `incident.write` (the page's `[Authorize]`); without it the route says so and links back to the list.
- The possible-duplicate warning joins in PR 3 (below).

### The incident editor (`/app/incidents/$incidentId`)

One page, sections in report order, with a **report rail** beside it on desktop (a `nav` of in-page links, above
the sections on phone width): Details, Offenses, People, Arrests and citations, Narratives, NIBRS, Record. Each
link shows the section's count or state in text ("2 charges", "Missing: location"), never colour alone.
`?edit=1` acquires the lock on mount when the record can be edited, then drops the parameter. It goes through
Modify, so a report the server says needs a reason (an approved one) asks why first, as the classic page's
`?autoModify=true` did (classic retirement B4).

| Section | Content | PR |
|---|---|---|
| Header and banners | Status, lock, and a banner per state: deleted (read only, Restore), voided (when, why, and who once display names land), closed, archived, reopened (when, why, who) | 3 |
| Lifecycle bar | See [Lifecycle](#lifecycle-pr-3) | 3 |
| Readiness | What the agency requires before Open and Close (`GET /readiness`), each missing item a link that moves focus to the field that supplies it | 3 |
| Details | Numbers, occurred from, occurred to, reported on, location (picker in edit mode), description (as in the shell) | 2 for the location |
| Offenses | Linked charges (`RecordChargeDto`): offense, level, statute, the codes the charge carries, "Retired" in text for an inactive one; add and remove in edit mode, staged and sent with Save, as the page does | 2 |
| People | Report persons with role and sequence ("Victim 1"), the snapshot at the time, arrestees from linked arrests and citations | 5 |
| Arrests and citations | Linked records with status and lock, links to their pages (classic until those move); "Add arrest" and "Add citation" in edit mode for `arrest.write` and `citation.write`, opening the classic create page that pre-links the incident | 5 (count and link before) |
| Narratives | See [Narratives](#narratives-pr-4) | 4 |
| NIBRS | See [NIBRS](#nibrs-pr-6) | 6 |
| Case | The case's status, a link to the case page (classic), "Open case" for `case.supervise` | with 1.25 slice D |
| Record | Created, updated, by whom; Relationships (the React screen since classic retirement B3); no classic view link since B4 removed the classic page | 3 |

Until a section's endpoints exist it shows what the record already carries (`arrestCount`, `citationCount`) and a
link to the classic page, never an empty list that looks like "none".

### Location picker (PR 2)

A combobox labelled "Location". Typing searches `GET /locations?AddressContains=` (which also matches the common
place name; debounced; the first page of 25), each option showing the street line, city and ZIP and the record
number. Enter chooses; a chosen location can be cleared; read mode shows the address.

**Search before create**, for `location.write` only (the server's permission; the Blazor modal does not gate it,
the server refuses with 403): the last option is "New location…", which opens a dialog prefilled from the typed
text (street number and street as typed), with street and city required (`CreateLocationCommandValidator`), state
defaulting to the agency's state through the `State` picklist's values, ZIP and common place name. Before the
`POST /locations` the dialog searches again on street and city and shows any match to choose instead. A location
created this way stays in the index if the report is not saved, and counts as a create against the demo quota; the
dialog says the first. No map: the map key comes with 1.25 slice F.

### Charge picker (PR 2)

Shown for `charge.read` (the search's permission). A combobox labelled "Add an offense": type words, a statute or
a code. It searches `GET /charges` with `effectiveOn` set to the occurred-on date in the field's own zone (the
record's zone for an unchanged stored time, as the page's offense date is), and without it when no time is entered
(the server then answers the charges in effect today). Each option shows the offense, level, statute and the codes
the charge carries. The server finds and orders them ([charge-search](charge-search.md)); one that cites no statute (`citesStatute`
false: no section recorded, or a DPS generic Class C code's `X CLASS C`) says "no statute". Enter adds the charge to the list and clears the box for the next one; a charge already on the
report is marked and not added twice.

**No Texas content for other states.** The screen labels a code by the field that carries it (`dpsOffenseCode` as
"DPS code") and shows it only when the charge has one; the DPS list exists only for agencies whose `StateProfile`
has it (`HasDpsOffenseCodeList`, `DpsListAvailability`), so another state's charges never carry one. The picker's
hint names no state's code list. The screen checks no state.

**Effective dates.** The `PUT` checks only that a charge is active and of the agency's state, not its effective
dates. When occurred-on changes, the screen warns beside each staged charge whose `effectiveFrom` or `effectiveTo`
excludes the new date ("Not in effect on that date"); it does not block. A linked charge (`RecordChargeDto`) carries
no effective dates, so it is not checked. A server rule is asked for (below).

### Lifecycle (PR 3)

The bar shows, per action, what the Blazor page offers, so nothing it hides appears here: Open, Close and Delete
while editing; Reopen, Archive and Void in read mode (`IncidentDetails.razor:147-208`).

| Action | Offered when | Permission | Asks | Request | After |
|---|---|---|---|---|---|
| Open report | Draft, editing | `incident.write` | Confirm: becomes part of the record, can no longer be deleted, only voided by someone who holds `incident.void`; may open a case where the agency's case intake does so | `POST /open` | re-read |
| Close report | Open, editing | `incident.write` | Confirm: details and narratives become read only; follow-up goes in supplements; reopening needs `incident.reopen` | `POST /close` | leave edit mode |
| Archive | Closed, read mode | `incident.archive` | Confirm: final, leaves the list | `POST /archive` | re-read |
| Reopen | Closed, read mode | `incident.reopen` | Reason (required, 500) | `POST /reopen` | re-read |
| Ask to reopen, and the request's approve, decline and withdraw (1.1 PR 8) | Closed; offered by the review read's actions, in the reopen request slot (`review/ReopenRequestSlot.tsx`), not on this bar | `incident.write` (a writer of the report without `incident.reopen`) to ask and withdraw; `incident.reopen` to decide | Reason (required, 500) to ask and to decline; confirm to approve | `POST /reopen-request`, `/reopen-request/withdraw`, `/approve`, `/decline` | the review read back, then re-read |
| Void | Open, Closed or Archived, read mode | `incident.void` | Reason (required, 500); cannot be undone | `POST /void` | lock released (`markReleased`) |
| Delete draft | Draft, editing | `incident.delete` | Confirm: can be restored | `DELETE` | lock released |
| Restore | Deleted | `incident.delete` | None | `POST /restore` | re-read |

The server decides the rest, and it refuses more than the page shows: Close also needs the linked arrests
finalized and citations issued (and, where the jurisdiction requires it, arrests closed), no narrative being
edited, and no other user's live lock; approval (1.1) will refuse a direct Open or Close where review is required.
Copying those rules into the client would drift, so:

- **Asked of the API track:** server-computed allowed actions on the incident (each lifecycle action with
  whether it is allowed and, if not, the reason the domain would give), from the same rules the handlers apply.
  When it lands, the bar renders from it and the table above becomes only the order and the wording.
- **Until then** the bar follows the table, and a refusal (422 with the domain's code and its `detail`, 409 for
  the lock, 403) is a `ProblemMessage` beside the bar, written for users by the server.

Workflow improvements over the page:

- **No dead ends.** With readiness incomplete, Open and Close stay visible and list what is missing, each item a
  link to its field, instead of a disabled button with a hint. The one exception, by the owner's audit decision
  (29 November): Submit for review (and Approve my report) is disabled, with what is missing named beside it, while
  the panel lists gaps; the server check stays. Submit also waits while an Add person or Add property form holds
  input, and an Add form keeps what was typed when Save releases the lock.
- **Save and open in one step.** With unsaved edits the page refuses ("Save your changes first"); here the confirm
  dialog offers "Save and open" (or "Save and close"): save, re-read readiness, send the transition, stop at the
  first refusal and say which step failed.
- After each transition the record and readiness are read again, and a success message that names what happened
  ("Report opened.") takes the focus.
- **The deleted list**: a "Show deleted reports" link on the list for `incident.delete` (`?deleted=true` in the URL,
  `GET /incidents/deleted`). A row opens the report, whose lifecycle bar offers Restore (the list's rows are links,
  so a button inside one is not offered).
- **The possible-duplicate warning** (`POST /incidents/possible-duplicates`) runs on create (CFS number, location,
  occurred on) and on a draft in edit mode, as `IncidentDuplicateWarning` does, after the input settles. It warns
  and never blocks, except that Create report with matches on screen asks once ("It is a different call, or I have
  checked"), as the page does. Its matches link to each report.
- `/app/incidents/by-number/{n}` reads `GET /incidents/by-number/{n}` and replaces itself with the id URL, so
  links built from record numbers work (and a create that answered only a number can be opened). It carries
  `?edit=1` on, so the classic address's `?autoModify=true` opens the report editing (classic retirement B4).

### Narratives (PR 4)

The list in display order; each narrative shows its title, time and its author with their badge number, and a
"Supplement" badge where it is one, then its kind where it has one (post-MVP item 12, `Documents/specs/narrative-kinds.md`). Outside the report's own edit, where the server says the user may write a
supplement (`actions.canWriteSupplement` on the review read, by the agency's `SupplementWriting` setting), the card
writes supplements and edits only the user's own (post-MVP item 3, `Documents/specs/supplements-from-the-incident.md`);
before that they were written only on the case page. While the report is Draft or Open and being edited, a supplement can be changed or deleted like any narrative, as on the classic
incident page and as `IncidentNarrativeGuard` allows (decided in #294's review: hiding it hid what the server allows).
Where the agency reviews supplements, each one carries its review as on the case page (`SupplementReviewPanel`, given
through the owner's `renderReview`): its state, the steps this user may take and its history. The classic incident page
offered it, so a reviewer who cannot read cases decides it here (classic retirement B4).

In edit mode, for the permissions the server checks (`incident.write` and `records.write` to add and edit,
`records.delete` to delete, after #241):

- **Add narrative** (title 200, content `NarrativeContent`'s limit, from the validator) saves at once, as the page
  does, and refreshes readiness.
- **Edit** acquires the narrative's own lock (`narrativeLockTimeoutSeconds`, `useRecordLock` with the narrative's
  lock routes), saves with `PUT /narratives/{id}`, and releases. **Save and keep editing** saves without releasing.
  Typing in a narrative also renews the incident's lock (`noteActivity`), so a long narrative does not let the
  report's lock lapse.
- **Lost text is the worst failure** (`rms-data-entry`): on a lapsed or lost lock, a refused save or the demo
  limit (`demo-limit`, the demo caps a write well below the content limit) the text stays in the box with the
  problem beside it; leaving with an unsaved narrative asks first. Nothing goes into browser storage.
- **Delete** confirms first. It is disabled while the list shows another user editing the narrative, because the
  server's delete does not check the narrative's lock until the API track's PR 6.
- **No lost text on a refresh or a newer save** (#294's review): a failed refresh of the list keeps the list it had and
  every form's text; an editor whose narrative a refresh no longer lists stays, saying so; taking the lock again after a
  lapse reads the narrative again and, when someone else saved meanwhile, says so and offers the newest version.
- **The report's hotkeys stop at a narrative field**: Save there saves the narrative and keeps editing; Release and New
  do nothing, so a key pressed while writing never saves or releases the report.
- **Focus**: Edit focuses the narrative's title; leaving the editor returns the focus to its Edit button; after a delete
  the section heading takes it.
- **Take-over of a narrative's lock** (#265's `TakeOverDialog` and `useRecordLock.takeOver`): a refused Edit offers
  "Take over the lock" where the server's refusal allows it (`canTakeOver`), and only before anything is typed; the
  editor then starts from the newest version and focuses the title.
- **Record versions (#278)**: a narrative save sends the version the editor's text began from (`expectedVersion`), so
  a save over a version someone else saved meanwhile is refused with `concurrency`; the editor then offers the newest
  version. The incident editor does the same: its base version follows each read while nothing is changed and stays
  from the first change, and a `concurrency` refusal keeps the edits on screen with "Discard my changes and show the
  newest version".
- "Save and close" on the report handles `incident.close.narrative-being-edited` by naming the narrative.

### People, arrests and citations (PR 5)

As the Blazor sections (see the table above): find or create a name through the name search the Arrests track
built (`features/arrests/ArresteePicker.tsx`'s `NameSearch` and `NewNameDialog.tsx`, people only, as the classic
`NameSearchModal`; reused, not copied), the role picklist (`NameInvolvementRole`, required), and the details at the
time (statement taken, estimated age when there is no date of birth, description). Remove confirms and says the
sequence number is not reused. Permissions as the server checks them for each request. Identifiers stay masked as the
API sends them.

**People are changed without the report's lock (5b).** The person commands take none, as the report's property does,
so the card offers each change wherever the server takes it (`peopleRules` in `people.ts`), not only in Modify as the
classic page does: never hide what the server allows. Every change needs `records.write`; a voided, archived, deleted
or pending report takes none; a closed one keeps its copies (no refresh); an approved report takes one only under this
user's open amendment (`incident.amendment.required`, 1.1 PR 3c), which the review lists while their lock holds, so
the card says to press Modify and give the reason. Adding and refreshing copy the name record and need `name.read`; a
role is chosen with `picklist.read`, and without it a row is saved with its role unchanged. A user without `name.read`
sees the report's copies without the name index's numbers, as the API sends them. Input in the card renews the lock
while the report is being edited.

### NIBRS (PR 6)

The segments the Blazor `IncidentNibrsSection` edits (offenses with "Add from charges", victims, offenders with
"Nothing known (00)"), the findings with their source, and, from 1.2, the administrative segment and exceptional
clearance. Fields appear only where they apply, as the API's view says, and a non-Texas agency never sees a Texas
panel: the screen draws what the response contains and holds no NIBRS rule of its own. 1.2's PR 7 changes the
Blazor section at the same time; this PR follows the same API view so both show the same thing.

As built (`features/incidents/nibrs/`):

- **Two reads.** The incident's view (`GET /incidents/{id}/nibrs`) and the code lists and field rules (`GET
  /nibrs/code-lists`, read once a session). Every value offered, every field shown, every limit and every value that
  stands alone comes from the lists (`forms.ts`); the meanings shown are the FBI's. A saved value the lists no longer
  hold stays on screen as it is.
- **Changes while editing.** As on the classic page, an offense, victim or offender is added, edited and removed while
  the report is edited under the user's lock (`editability.sections.nibrs`), each saved at once by itself; cargo theft
  likewise. Removing asks first. A write while editing renews the lock first (`lockEvents`), and a lock refusal is the
  banner's. An editor keeps what was typed when the lock lapses or is lost, and Save waits for Modify again. The
  report's hotkeys stop inside an editor (`layout/containHotkeys.ts`, shared with the People card): Save saves the
  editor and Escape does not release the report; Modify goes through while the editor cannot save. A save first
  checks the entry is still the one the editor opened (the segments carry no version of their own), and an editor whose
  entry was removed meanwhile stays, with a warning, to copy from. A victim's or offender's save also sends the
  `incidentVersion` of that check's read, whose entry is the one the editor opened on (roadmap 1.27 follow-up), which
  the server refuses once the incident has moved on, as after a victim's pseudonym is withdrawn. An editor with unsaved input asks before leaving and holds
  Submit.
- **What a field offers.** An offense shows DE 10, 11, 12 and 13 only where it uses them, offers cyberspace only where
  allowed, its weapons without those it cannot take and only 88 for 09C's bias; a victim's fields follow its type and
  the union of its offenses' rules (injury, circumstances, relationships, the officer type); relationships are to the
  numbered offenders only. A save sends only the fields shown; a value saved earlier that the offense or the lists no
  longer allow stays in its field, marked "not allowed here", until the user changes it. What is missing or
  inconsistent is the check's findings, listed with their source ("FBI error 221", "DPS warning T-221", "RMS check").
- **The administrative segment.** The ORI (or where to set it), cargo theft where the agency reports it and an offense
  uses it, "cleared by arrest", and the exceptional clearance for `incident.clear`: set, changed or removed with the
  reason and the four conditions, offered only where the view's refusals allow (the case's rule), never on a voided,
  archived or deleted report, and taking no lock.
- **The rest of the classic section (classic B4, first part).** What the section had left on the classic page is
  here, and the link to it is gone:
  - *Arrestees* (`ArresteesPanel.tsx`, `arrestees.ts`): each Arrestee segment with its arrest or citation (linked to
    that record's classic NIBRS section until classic B6 and B11), the arrestee's description, DE 44 and DE 45, and
    the findings about it; an arrestee from a record the reader cannot open shows its line without the record, as the
    API withholds it. The meanings of DE 44, DE 45 and DE 52 are the server's (`IncidentArresteeDto`'s
    `MultipleArresteeMeaning`, `ArrestOffenseLabel`, `TypeOfArrestMeaning`), so no list is held here. The section's
    check lists the other findings, without those shown under an arrestee; while the section is one closed line (roadmap 4.13,
    PR 5) no arrestee is drawn and it lists them all.
  - *Texas segments*, shown only when the view carries `texas` and the lists carry their Texas part: the family
    violence indicator (`FamilyViolencePanel.tsx`; the derived answer and its reason, and the override for an editor,
    with "clear the override" where only the override keeps Segment 8), sexual assault lines (Segment 9,
    `SexualAssaultPanel.tsx`; added, edited and removed one at a time, the extended person fields only for the codes
    the lists say take them) and the drug seizure (Segment 8, `DrugSeizurePanel.tsx`: fields and gardens, labs and
    precursor chemicals, entered or cleared as one; emptying every field clears it too), with the drug entries past
    the two reported first. Every list, limit and number range comes from `GET /nibrs/code-lists`'s Texas part, which
    now gives the Segment 9 victim and offender number ranges (T-904, T-905); the helpers are `texas.ts`. They follow
    the segments' rules above: saved at once under the lock, an editor kept through a lapse, a save checked against
    the line or seizure the editor opened, one editor of the section at a time.
  - *Report status* (`ReportStatusPanel.tsx`, above the last submission): what the state has and whether it changed
    since, and, for `nibrs.report`, recording the state's acceptance (against the fingerprint read, so a report that
    changed meanwhile is read again and asked about anew) or deletion. Neither takes the lock.
  The NIBRS work queue opens an incident's row here (`/app/incidents/{id}#sec-nibrs`); an arrest's or a citation's
  still opens its classic page. Classic B4's second part removed the classic incident page: its address
  (`/incidents/{n}`, `?autoModify=true`) redirects to `/app/incidents/by-number/{n}` (with `?edit=1`).

## As built: Correct incident number

The owner's ruling of 14 December 2026: a report whose number is wrong (NIBRS rejects a blank, malformed or too long
number) is fixed by a separate action, audited, with a reason, for users granted it; the number stays read only
everywhere else.

- **Read only on the server too.** `Incident.UpdateDetails` refuses a save whose number differs from the report's
  (`incident.number.read-only`, 422, naming the action), whatever page or client sends it; blanks around either
  number are no change, and the stored number is kept as it is. A save with no number at all was refused already
  (`incident.incidentnum.empty`). Only `Incident.CorrectIncidentNumber` (`Incident.NumberCorrection.cs`) changes it.
  The NIBRS check's DE 2 findings (115, 117, RMS-001) name the action.
- **Who.** `CorrectIncidentNumberCommand` (`Incidents/Commands/CorrectIncidentNumber/`) requires
  `incident.correct-number` ("Correct a report's incident number, with a reason"; requires `incident.read`), held by
  default by Records, Records supervisor and Admin, not Officer or Supervisor. A role an agency edited does not gain it
  (it is not in `RolePermissions.AsOfRoleEditor`), and no data step gives it (owner decision of 15 December): 1.3R R9
  shows it as pending once PR 4 ships. Until then it is added on the Roles page, and only by someone who holds it (D37).
  So an agency that edited its Admin role, and whose administrators hold no unedited Records or Records supervisor role,
  has nobody who may add it: a Super user adds it or resets the role.
- **The number.** Trimmed and put in capitals, then held to NIBRS data element 2
  (`IncidentNumberCorrectionRules`, in the validator and the domain): required, no blank (error 115), only A to Z,
  0 to 9 and hyphens (117), at most 12 characters, and not the number the report has now. No other incident of the
  agency may have it, deleted and restricted ones included, in any letter case and with blanks around a stored number
  ignored, as NIBRS sends it (`incident.number.taken`, so the refusal names no report). The list of numbers in use
  (`3.10-record-numbers.md`) refuses the same at the save, so two corrections at the same moment can't both have it. The reason is required, at most 500 characters.
- **When.** On a Draft, Open or Closed report, approved ones included, with no amendment and no return for
  re-approval: a records act, not authorship (`IncidentReviewFreeze` treats `IncidentNumberCorrectedDomainEvent` as a
  status change, so the corrector does not become an author). Refused on a deleted, voided or archived report, while
  it waits for review (`incident.review.pending`), and while another user holds its lock (409 `record.locked`); the
  corrector's own lock is no bar.
- **What is kept.** The latest correction on the incident and its read model and DTO: `PreviousIncidentNum`,
  `NumberCorrectionReason`, `NumberCorrectedAtUtc`, `NumberCorrectedByUserId` (migration `IncidentNumberCorrection`,
  four nullable columns on each table). Every correction is a change row at Warning, action `NumberCorrected`:
  "Incident number corrected from A to B. Reason: ..." (the reason scrubbed as typed text), besides the request's own
  access row. The case read model and the NIBRS report tracker follow the new number; the arrest and citation link
  read models keep the copy they had, as before, since every reader joins `IncidentReadModels` for the number.
- **API and screen.** `POST /api/v1/incidents/{id}/correct-number` with `{ incidentNumber, reason }` returns the
  incident; `GET /incidents/{id}/actions` has `correctNumber`. On the editor's Report numbers card, in read mode, a
  holder sees "Correct incident number" on a Draft, Open or Closed report not waiting for review;
  `CorrectNumberDialog.tsx` asks for the number and the reason, says the server's refusals on their fields and keeps
  what was typed on any other. Every reader sees "Number corrected from ... on ... Reason: ..." under the numbers.
- **The classic editor is gone.** `IncidentDetails.razor`, which offered the Incident Number field in Modify mode (the
  server refused a change there like any other save), was removed in classic retirement B4; `/incidents/{n}` redirects
  to this screen.

## As built: unidentified person from Add person

Usability item 5 (`Documents/backlog-react-usability.md`): "unknown suspect, male, 20 to 30, red hoodie" is entered
from the People card's Add a person, not by a trip to the Names screen first. As the master-indices plan has it, an
unknown person is a name marked unidentified, with the estimated age and the description on the report.

- **Where.** Add a person has a "Not identified (an unknown person)" box, shown only to a user with `name.write` (the
  person is a new name record); everyone else is told it is done on the Names screen. Ticked, it replaces the name
  search with the role, how the person looked (sex, race, ethnicity, the one height box, weight, hair, eyes: the name
  record's fields), the estimated age from and to, and the description and clothing at the time.
- **What is sent** (`features/incidents/unidentified.ts`): the three requests a writer could send one at a time, so
  every permission, validation, audit and demo-quota rule applies as it does to them, and no endpoint was added.
  `POST /names` creates a person marked unidentified whose last name is "Unknown" (the server requires one; an
  unidentified name is matched on nothing and found by its record number), with no search before create, since an
  unidentified name matches no other; `POST /incidents/{id}/persons` puts it on the report in the role; and, only
  when an age or a description was given, `PUT .../persons/{involvementId}` saves the row in the same role.
- **When one is refused.** Checked first in the validators' words (height, weight 1 to 1000 lb, ages 0 to 120 with the
  lower not above the higher, the description at most 2,000), listed in the error summary; the name create's own
  field errors go on their fields. If the report refuses the person after their name record was created, the form
  keeps that record (No. shown), fixes how they looked and its box, and the next press puts the same record on the
  report rather than creating another (Cancel then leaves that record in the index, on no report, and says so). If
  the row's save is refused after the person is on the report, the card says they were added but the age and
  description were not saved, with the server's reason and what was typed, to give them again on the row.
- **Tests.** `unidentified.test.ts`; `PeopleSection.test.tsx`, "someone not identified (usability item 5)";
  `web/e2e/incident-people.spec.ts`, the unidentified person read back from the server.

## As built: NIBRS victims and offenders from the report's people

Usability item 6 (`Documents/backlog-react-usability.md`): a NIBRS victim or offender who is already on the report is
linked from its People, not found again in the name index. Where the people are offered is the owner's ruling
(`Documents/rulings/usability.md`, 19 December). No rule or permission changed; the persons read gained two fields
on a linked arrest's or citation's person (below).

- **Where.** In the victim and offender editors' name link (`NibrsFields.tsx`, `NameLink`), above the name index
  search, a group "Add from people on this report" ("Or link someone else on this report" once someone is linked)
  holds one button per person, named "Link {name} ({entries})", for example "Link LEE, Ann (Victim 1)". Pressing one
  links that person, as choosing them in the search would: the server fills the blank age, sex, race and ethnicity
  from their record on save. The person pressed leaves the list, and the focus goes on to the search below it. A new
  offender's editor focuses its first control, so the first person offered takes the focus and Enter links them. A
  victim shows the name link only for a person victim type, so a business or society victim is offered no one.
- **Who is offered** (`reportPeople.ts`, `reportPersonChoices`): the report's People entries, and for an offender also
  the people its linked arrests and citations name (an arrestee or a cited person is an offender, not a victim). Each
  person once, with all their entries ("Witness 2, Victim 1"), and "pseudonym on file" where a victim pseudonym is in
  force. Left out: whom the server would not link (a victim whose pseudonym hides their name from the user, whose
  entry carries no name id; a People entry whose name record was deleted, `nameRecordDeleted`; an arrest's or a
  citation's person whose name record the user's index does not find, deleted or hidden from them, which the persons
  read now says with `LinkedArresteeDto.NameNotInIndex`, never set for a reader without `name.read` or on a row the
  pseudonym withholds; a business, by the copy's name type, `LinkedArresteeDto.NameType` for a linked record's person;
  a People entry with no copy, whose type is unknown), whoever another victim (for a victim) or another
  offender (for an offender) already links, as the server refuses a second link (`nibrs.victim.duplicate-name`,
  `nibrs.offender.duplicate-name`), and the person this form links now. A victim may also be an offender, so the two
  lists are independent.
- **Order.** People in the entry's own role first: the `Victim` role for a victim; the `Suspect` and `Arrestee` roles
  and the linked arrests' and citations' people for an offender. These are the NameInvolvementRole picklist's default
  values; an agency's own roles follow in the report's order. The order is a convenience, not a rule: everyone
  eligible is offered.
- **When.** The section reads `GET /api/v1/incidents/{id}/persons` (the People section's own query and cache, so a
  person added there is offered here at once) only while the report is edited and the segments can change, and only
  for a user with `records.read` (the People read) and `name.read` (linking a name needs it, `EnsureMayLinkAsync`);
  otherwise the editors are as before. If the read fails, nothing is offered and the search still works.
- **Tests.** `reportPeople.test.ts`; `NibrsSection.test.tsx`, "add from people (usability item 6)";
  `web/e2e/incident-nibrs.spec.ts`, a victim and an offender linked from the report's people.

## As built: the reviewer's checks beside Approve and Return

Usability item 11 (`Documents/backlog-react-usability.md`): a reviewer deciding a report sees, beside Approve and
Return, what the report lacks and what the NIBRS check finds, without scrolling to the NIBRS card. Front end only: no
rule, permission or API changed.

- **Where.** In the review slot (`review/ReviewSlot.tsx`), above the review actions, a region "Before you decide"
  (`review/ReviewChecks.tsx`) with two lines.
- **Who.** Only while the report waits for review and Approve or Return is offered to this user (`decidesReview`): not
  to its author, who sees the readiness panel and the NIBRS card's summary before submitting, and not to a reader. The
  slot observes the NIBRS view only then (the card reads it anyway, so it usually comes from the cache). The region and
  the review actions appear together, once both reads have answered or failed (a NIBRS read being tried again is not
  waited for), so no line arrives late above Approve and Return and moves them under the pointer.
- **What the agency requires.** From the readiness read the slot already makes (`GET /incidents/{id}/readiness`, the
  agency's `IncidentRequiredFields`): "Everything your agency requires is on the report", or "Missing, though your
  agency requires it:" with each item a link to the field that supplies it (the readiness panel's targets, one
  constant in `IncidentScreen.tsx`; an item with no field on the screen is text). Submitting already needs them, so a
  waiting report lacks one only when the setting changed after it was submitted, or when the family violence section is asked for by
  an arrest that the reviewer may see and the author may not (`Documents/specs/family-violence.md`, D9). On a draft, where approving opens the
  report and the approve command refuses one that lacks a required item, the line adds that approving is refused until
  it is added and the report should be returned. Approve is not held back on the client: the server decides.
- **NIBRS.** The counts of the NIBRS view (`GET /incidents/{id}/nibrs`, the NIBRS card's own read and cache, so they
  match the findings listed there): "The NIBRS check finds 2 errors and 1 warning", with a link to the card's "NIBRS
  check" findings, "finds nothing to fix", or "has no Group A offense to check". Where Approve is offered and there are
  errors, it says approving records them with the approval (the agency's `ReportApprovalNibrsErrors` is `Warn`); under
  `Block` Approve is withheld and the slot already gives the server's reason. The counts are the view's, as this reader
  sees it: its extra RMS checks (RMS-008, the same-person check) are warnings, so its errors are the approval's, except
  that the findings about an arrestee the reader may not open are one finding (`NibrsArresteeViews.Redact`), so they
  can count fewer. A line whose read failed is left out.
- **Tests.** `review/ReviewSlot.test.tsx`, "the reviewer's checks (usability item 11)";
  `web/e2e/incident-review.spec.ts`, the approve test.

## As built: officers of record

Post-MVP item 1: the editor's "Officers" card (reporting and assisting officers) and the list's "Officer" column (the
reporting officer; the description column shrinks, with an ellipsis, so the list fits). The rules, access and print are in `Documents/specs/officers-of-record.md`.

## As built: when it happened

Post-MVP item 2: the "When and where" card's three times, Occurred from (the stored `occurredOn`), Occurred to and
Reported on, drawn by `WhenFields.tsx` on both screens; Start a report fills Reported on with the minute it opened. The
rules, the API's `when` and NIBRS DE 3 are in `Documents/specs/when-it-happened.md`.

## Room for report approval

The conductor's brief says the Incidents track (1.1) builds its approval screens in React; `1.1-report-approval.md`
still plans PR 5 in Blazor and says the incident pages stay in Blazor. The conductor is asked to settle it. Either
way, this item leaves the hooks 1.1 needs, so it does not edit this item's components:

- `IncidentScreen` renders a `ReviewSlot` between the header and the lifecycle bar, empty in this item; 1.1 fills
  it from `features/incidents/review/` with one line.
- Editability is one function, `incidentEditability(incident, user)` in `features/incidents/editability.ts`,
  returning a structure, not a boolean: whether Modify is offered, whether it needs a reason (an approved report
  is edited through an amendment, `POST /{id}/amendments`, which answers with the lock), and per section whether
  it can change (details, offenses, people, narratives, supplements, NIBRS). Every control reads it. 1.1 extends
  it with the review state once `IncidentDto` carries one (it does not yet).
- `useRecordLock` takes its lock routes from the area; 1.1 can pass an acquire that sends the amendment's reason.
- The lifecycle bar takes its actions from a list, so 1.1 adds Submit and Withdraw beside Open, and removes Open
  where review is required.

## Decisions taken

| Question | Decision | Why |
|---|---|---|
| How the editor knows whether the agency requires approval, which a report's `reviewStatus` cannot say (a new draft is `NotSubmitted` either way) | One place, `review/approval.ts`, answers `required` or `off` from the report's review (`GET /incidents/{id}/review`, `approvalRequired`), and `unknown` until it answers, which follows the recommended default (no Open on a draft). Where review is off, Open and Close follow the status alone. The banners say only what is true under the answer, and promise no screen that does not exist: submitting is 1.1's, and an author who may approve their own reports is sent to the classic Open, which approves and opens it | The server decides at open and close time from the setting, so the screen asks the server rather than guess (#282 review) |
| Create page or the editor in a "new" state | A create screen with the first page of the report, handing over to the editor, which takes the lock | The API creates a draft without time, place or charges; one screen for both states would mix a record that does not exist with its lock |
| Time, place and charges on create | Entered on create, saved by an unlocked `PUT` right after the `POST` (a Draft needs no lock) | Enter once |
| A failure after the create | Never repeat the create; open the report, hand the values over in memory | Never create twice, never lose typed values, nothing in browser storage |
| Charges | Staged and sent with Save, as the page does | The `PUT` takes them; one save, one lock |
| Lifecycle rules | Ask the server for allowed actions; until then mirror the page's offers and show the server's refusal | The server is the authority, and its close rules are more than a client can copy |
| Readiness with items missing | Actions stay visible and list what is missing as links | No dead ends (`rms-data-entry`, "Warn, then block") |
| Save before a transition | "Save and open" in the confirm dialog | The page's refusal sends the officer back for one more press |
| Arrest and citation creation | The classic create pages, which pre-link the incident, until those modules move | No Blazor page is deleted or copied; the links keep the workflow whole |
| Narratives | Saved on Add, edited under their own lock, with Save and keep editing | As the server models them; protect long text |
| Focus after create | The `h1`, as after every navigation (conventions); the rail shows what is missing | One focus rule across the app |
| URLs | Record ids, plus a by-number route that redirects | The conventions use ids; the classic pages and people use numbers |
| Section navigation | A report rail of in-page links with each section's state in text | Long report; no new global hotkeys that could clash with the agency's |
| State-specific codes | Shown when the charge carries them, labelled by field; no state check in the client | `StateProfile` decides on the server which charges carry a DPS code |
| Escape in a picker | Left to the picker (`shortcuts.ts` skips `[role="combobox"]`) | The default Release key is Escape; closing a list must not release the lock |
| Map on the location | None until slice F gives the map key | Nothing guessed |

## What the API cannot do yet

Asked of the conductor:

1. **Response schemas** for every route the screens read (asked 2026-11-26): merged with #241
   (`OpenApiContractTests`).
2. **Allowed lifecycle actions** computed by the server, with the refusal reason, on the incident or its
   readiness (see [Lifecycle](#lifecycle-pr-3)). PR 3 ships without it if it is not planned.
3. **Charge effective dates on save**: the `PUT` does not check that a charge was in effect on the occurred-on
   date. A rule for the Incidents or NIBRS track (refuse, or flag at Open); the screen warns meanwhile.
4. **Who owns the NIBRS offense, victim and offender write endpoints**: settled, 1.2 built them (PR 6b, #390), and
   the code lists and field rules the editors follow (PR 6c).
5. **Who owns users' display names**: the conductor says a small 1.25 PR after #241.
6. **React or Blazor for 1.1's approval screens** (see [Room for report approval](#room-for-report-approval)).
7. The incident number the agency would generate (the create page's "Generate" button) has no endpoint. Not
   needed: a blank number is generated by the create handler.

## Accessibility and keyboard

- Everything in the conventions skill applies. The pickers are React Aria `ComboBox`, wrapped once in
  `web/src/components/SearchComboBox.tsx`: bound label, the option count announced, Escape closes the list (and
  is not the Release hotkey there), Enter chooses, the "New location…" option reachable by arrow keys.
- The agency's hotkeys: New opens "What happened?" (`/app/incidents/start`, since 4.13 PR 10a) from the list and the editor (asking first with unsaved
  changes), Save creates on the create screen, Modify, Save and Release on the editor as in the shell.
- Confirm and reason dialogs are `ConfirmDialog` (the reason a bound, required `TextField` with its error tied to
  it); focus goes to the safe choice.
- After a transition the success or refusal message takes the focus.
- The axe crawl covers `/app/incidents/new`, an editor in read and in edit mode, and the deleted list.

## Testing

- **Vitest**: the create sequence (`createIncident.test.ts`: the `PUT` body from the `POST`'s answer, no `PUT`
  when nothing beyond the numbers was entered, the hand-over after a failed `PUT`, the no-id answer); the charge
  staging (add, remove, re-add, the effective-date warning); `incidentEditability`; the lifecycle action list per
  status, mode and permission; `shortcuts.ts` ignoring Escape in a combobox; the pickers with a stubbed client and
  an axe check.
- **Playwright** (`web/e2e/incidents.spec.ts`, against the local demo): create a report with time, place and a
  charge by keyboard only and land editing; add and remove a charge; quick-create a location; open with readiness
  incomplete, follow the missing link, save and open; void with a reason; delete and restore a draft; a lock
  conflict between two visitors; no console errors or CSP violations.
- `npm run lint`, `typecheck`, `test`, `build` on every PR; the `Front end` job and the `Accessibility` workflow in
  CI.

## Out of scope

- Lock takeover in `LockBanner` (another session; it touches access control).
- The approval screens (1.1; this item leaves room).
- Arrest, citation, case and name screens themselves (their own items).
- Printing (the Data track, 1.7).
- Changes to `/api/v1` (asked of the tracks that own them, above) and to Blazor pages.

## Review of this specification

A fresh agent attacked the first draft on 2026-11-26. What it found, and what changed:

1. The create sequence would fail with a blank (generated) number and needed no lock: the `PUT` is now built
   from the `POST`'s answer and sent without the lock, the editor takes the lock, the no-id answer, a network
   failure and the hand-over store are specified.
2. The lifecycle table copied server rules and missed the close checks and the read and edit mode split: the
   table now mirrors the page's offers, and server-computed allowed actions are asked for.
3. The approval hooks were too thin and the two specs disagree on React: editability is a structure with
   amendments in mind, and the conductor is asked.
4. PR 2 needed schemas `master` lacks: PRs 2 to 4 wait for #241.
5. "DPS" would reach other states: codes are shown only when a charge carries them.
6. Charge effective dates are not checked by the server: the screen warns, and a rule is asked for; the date uses
   the field's own zone; the picker needs `charge.read`.
7. Location quick-create: street and city required, state through the picklist, `location.write`, a search
   before the `POST`, the demo quota; the search size corrected.
8. Narratives: permissions named, supplements written here only where the server allows (post-MVP item 3), the incident lock renewed while typing, Save and
   keep editing, text kept on every failure.
9. Escape is the default Release key: pickers keep it.
10. Focus after create follows the conventions (the `h1`).
11. Slicing: PR 6 at `xhigh`; the NIBRS writes' owner asked; picklist labels are in #241.
12. Smaller points: lock release after delete and void, the case intake note on Open, permissions named instead
    of roles, the Relationships view, retired charges in text, no active agency.

## Notes

- The Blazor pages stay; the classic links stay until the React screen of the linked record lands.
- Shared edits with the Names and Locations tracks: one line in `web/src/router.tsx` and one in
  `web/src/layout/navigation.tsx`. A shared component added here gets its own file (`SearchComboBox.tsx`) so
  parallel tracks do not edit the same one; `shortcuts.ts`'s one-line combobox exception is announced to them.
