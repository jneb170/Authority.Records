# Front end: forms, record locks and keyboard shortcuts

Moved out of `SKILL.md` so a session reads them only when its screen has a form, takes a record lock or
adds a keyboard shortcut. The general rules in `SKILL.md` apply to all of them. The section names are
unchanged, so "Forms", "Record locks" and "Keyboard shortcuts" still name these sections.

## Forms

- **A field tells the on-screen keyboard what it holds** (roadmap 1.23, D11). `TextField` sets `autoComplete="off"`
  unless given a token (a browser must not offer the officer's own address for a suspect's; give one only for the
  signed-in user's own value, such as `current-password` or `one-time-code`), and passes `inputMode`,
  `enterKeyHint`, `autoCapitalize` and `spellCheck` to the input or text area, with `autocorrect="off"` for Safari where
  spelling is off. The kinds, the first, third and fourth of them ready to spread from
  `web/src/components/keyboardKinds.ts` (`typedInDigits`, `typedInCapitals`, `typedAsName`); a Vitest test per form
  asserts them. What may hold a letter or a minus sign (a street number, a coordinate) is not a number:

  | The field holds | Props |
  |---|---|
  | a number: record number, ZIP, height, weight, year, badge | `inputMode="numeric"` |
  | a phone number | `type="tel"` |
  | a plate, VIN, licence number, statute or other code | `autoCapitalize="characters"`, `spellCheck={false}` |
  | a person's or place's name | `autoCapitalize="words"`, `spellCheck={false}` |
  | an email address | `type="email"` |
  | a search box | `type="search"`, `enterKeyHint="search"` |
  | a narrative or description | nothing: the browser's sentence case and spelling |

- **React Hook Form with a Zod schema** (`web/src/features/incidents/incidentForm.ts`). The schema checks only what
  needs no server: required fields, lengths of the columns, formats. **Each rule names what it mirrors** (a validator,
  a column size, the Blazor page) in a comment. A rule that is a per-agency setting (required fields, numbering,
  clock-change handling) comes from `useAgencySettings()`, never a literal.
- **The request body is typed from the contract**: `toUpdateRequest(...)` returns `… satisfies UpdateIncidentRequest`,
  so a renamed contract field breaks `tsc`. A save replaces every field, so values the screen does not edit are sent
  back as the record has them, and a field the user did not touch is sent as the newest read has it, an unchanged
  time to the second (`toUpdateRequest`, `incidentForm.ts`; the next rule).
- **A save sends untouched fields from the newest read, not from the first load.** A lock can lapse with edits on
  screen while another user saves the record; when this user takes the lock again and saves, every field they did not
  edit must go back as the newest read has it, or the other user's change is silently reverted. Refresh the form from each new read with
  `useRefreshFromRead(form, latest)` (`web/src/components/formRefresh.ts`) and build the body from the dirty fields
  over the newest read (`withLatest` in `web/src/features/incidents/incidentForm.ts`, used in `IncidentScreen.tsx`).
- **A form refreshed from a read while it has edits resets with both `keepDirtyValues` and `keepDirty`**; never gate
  the reset on a render-time `formState.isDirty` (skipping the refresh while dirty loses the newer read's untouched
  fields, the problem the rule above solves). With `keepDirtyValues` alone react-hook-form 7.66 renders once with `isDirty`
  false, and in that render the leave guard lets go and the record version the edit began from follows the newer read,
  so a stale save is no longer refused. `useRefreshFromRead` does it, and `useEditBaseVersion` keeps the version
  (`formRefresh.test.tsx`).
- **Not while a save is out, and keep the errors.** A reset ends react-hook-form's `isSubmitting`, so a refresh landing
  while a save is still being answered (the save's own `setQueryData`, then the invalidation) offers Save again with the
  old base version, and the second save is refused as stale against the user's own; skip the refresh until the save is
  answered and gate Save, its shortcut and Enter on it. Pass `keepErrors` so a read does not clear the errors the user
  is fixing. The hook does both: `useRefreshFromRead(form, latest, { paused: sending })` holds the newest read while the
  screen's own save is out and applies it once the save is done (`sending` and `sendingRef` in
  `web/src/features/incidents/IncidentScreen.tsx`); a lifted pause with no newer read changes nothing, so a refused
  save stays submitted and its errors clear as the user fixes them.
- **No reset that unregisters the fields.** A `reset` without `keepDirtyValues` or `keepFieldsRef` empties
  react-hook-form's field registry until the next render, and a keystroke in between is dropped: the old text comes
  back and the form is clean (Release let a fresh edit go without asking when the lock's read landed as the user began
  typing). The hook's reset for a read equal to the screen keeps the fields (`formRefresh.race.test.tsx`).
- **A save sends the version its edit began with** (`expectedVersion`, #278; the "Record versions" rule in
  `Documents/sprint-2026-11.md`): never a version from a later read, which would never be stale (`useEditBaseVersion`).
  One exception: an entry with no version of its own that carries its record's (an incident's NIBRS victim and offender,
  and its person, vehicle and property entries carry `incidentVersion`, roadmap 1.27 follow-up). Its save reads the
  entry again and sends that read's version only while the entry is still exactly the one the editor opened on, else
  the version it opened with (`ensureUnchanged` in `NibrsSection.tsx`, `personRowSnapshot`, `factsSnapshot`): the
  record's own save leaves the entry as it was and must not refuse the editor, while a withdrawn victim pseudonym
  changes the screened entry and must. Do not "fix" it to the opened version alone.
  A 409 `concurrency` keeps the edits on screen: the names screen shows it as a lost lock (editing ends, the edits stay
  read only and guarded, no Save or Modify, and **Show the newest version** reads the record again once the discard is
  confirmed).
- **Versions from lists and lagging copies.** A list row or a record read is a copy of the record (its read model),
  and a copy that has not yet caught up with the record's last save carries a version that matches nothing, a new one
  on every read (`RecordVersionBehavior`; http-api-conventions, "Record versions"). So:
  - **A save takes its base version from the record's own read**, made when editing begins, never from a list row
    (the narrative editor reads `GET /narratives/{id}`, `readNarrative`, once it holds the lock).
  - **A 409 `concurrency` is worded "someone saved this meanwhile"**, never "someone else" (it may be the same user
    in another tab, or a read taken a moment before the copy caught up), with a way to read the record again
    (**Show the newest version**). `ProblemMessage`'s title for the code says so.
  - **Two different versions from two reads are not two saves.** Decide "someone saved meanwhile" from the content
    (the narrative editor compares the text) or from the save's refusal, and "a newer read has landed" from the
    query's own count of reads (`dataUpdateCount`, as `NameScreen` does), never from a version that differs.
  - **A refusal over unchanged content keeps what was typed.** When the read after a 409 still holds the content the
    edit began from (compared as the server stores it: a narrative's title trimmed), or content this screen's own
    earlier save replaced (a copy not caught up with that save), there is nothing newer to show:
    keep the typed text, take the read's version, and say "not saved yet, save again" (the narrative editor), never
    "Show the newest version", which would throw the typed text away. The record's own read is a copy too, so it can
    lag as well; this only stops a list read earlier from being older still.
- **The server is the authority.** After a 400 `validation`, `applyServerErrors` puts each error on the field it
  names, through one map from the validator's property names (`serverFields` in `IncidentScreen.tsx`); the rest go
  to the summary. Any other problem is a `ProblemMessage`, never a field error.
- **Fields** are `FormTextField` (bound to the form, `web/src/components/form.tsx`) or the plain `TextField`,
  `SelectField` and `CheckboxField` (`web/src/components/fields.tsx`; a checkbox takes `error` and `description`): label bound, required spelled out "(required)" for screen readers,
  description and error tied by `aria-describedby`, `aria-invalid`. A `SelectField` over more than 200 options
  becomes a combobox that lists the best 50 matches for what is typed (the NCIC makes run to 10,000), so a test
  drives it as `getByRole('combobox')`, not a button. Read mode is `isReadOnly`, not `isDisabled`, so
  values stay in the tab order and selectable.
- **The error summary** (`ErrorSummary`, `form.tsx`) lists every error as a link to its field and takes focus on a
  failed submit; `useForm({ shouldFocusError: false })` so focus goes to the summary, not the first field.
- **Unsaved changes** are guarded with `useUnsavedGuard(unsaved, options)` (`web/src/components/useUnsavedGuard.ts`,
  TanStack Router's `useBlocker` underneath: route changes and closing the tab) and a `ConfirmDialog`, whose Cancel
  takes focus (`IncidentScreen.tsx`). The hook also reports the input to the page, so a switch of agency in another
  tab shows this tab the notice instead of restarting it (classic B0, D17). A form with no prompt on leaving reports
  its input with `useReportUnsaved(unsaved)`. Never call `useBlocker` directly.

## Record locks

- `useRecordLock(recordKey, agency lock timeout, lockRoutes, onLockChanged)` (`web/src/locks/useRecordLock.ts`) runs
  Modify, renew, release and expiry; `LockBanner` (`web/src/locks/LockBanner.tsx`) shows the state and the actions.
  The lock routes come from the area's `api.ts` (`incidentLockRoutes`).
- **The mode bar** (roadmap 1.23 PR 6a): `LockBanner` renders through `StickyActions` (`web/src/components/StickyActions.tsx`)
  into the frame's action slot, `main`'s last child stuck to the bottom of the screen: the group "Viewing" with
  Modify, or the amber group "Editing" with the clock, Release and Save, and above that row the lapse warning, the
  lapsed and taken-over notices and a refused Modify. A user who may not edit (`canEdit` false) sees the read-only
  state above the form instead. Render the banner before the form as before; the slot puts it after the form in the
  tab order, and Save still names the form by its `form` attribute. Where Save would strand a subform's input (the
  incident's NIBRS editors; a person on an approved report), pass `saveBlocked` with the reason: Save is disabled with
  the reason beside it, and the screen also holds its Save hotkey and its form's submit (`IncidentScreen.tsx`).
- **Other actions in the bar.** `StickyActions` puts anything in the slot, and renders in place outside the frame
  and inside a dialog. A modal imports `ModalOverlay` from `web/src/layout/actionSlot.tsx`, never React Aria's (a
  static test fails otherwise), so a form inside it keeps its buttons in the dialog. A create form's Create and Cancel go
  in `CreateActions` (`web/src/components/CreateActions.tsx`), after the form, the submit button naming the form by its
  `form` attribute (`features/vehicles/VehicleCreateScreen.tsx`); a subform saved by itself keeps its own buttons beside it.
- **The Sections menu** (roadmap 1.23 D18, PR 6b): a record with four or more sections renders `SectionNav`
  (`web/src/components/SectionNav.tsx`) once, with every section it can show: `{ id, label, fields }`, the id being the
  heading's, kept in a list beside the screen (`features/incidents/incidentSections.ts`, or the area's `screenSections.ts`) with a test
  that reads the screen's source (`features/indexSections.test.ts`), and passed through `withErrors`
  with the form's errors. A section not on the page is not offered and the page decides the order, so a role or a state
  needs no condition there. Give each heading `tabIndex={-1}`. The command palette offers the same sections under
  "On this screen" with nothing more to do. A new card on such a screen adds its line to the list.
- **A record's header and its empty parts** (roadmap 4.13, D2 and D3; the incident is the pattern):
  - Pass `summary` to `PageHeader`: a headline, one sentence and the cells who, what, when and where; what must be acted
    on (warnings, review notices) goes in `notices`, above the cells; an approval with nothing left to do goes below the
    header. The words are a pure function beside the screen
    (`features/incidents/incidentSummary.ts`) over what the screen's own queries returned (`useIncidentSources.ts`),
    never a new read and never a name the server withheld.
  - Each read is a `Source` (`components/sourceState.ts`). Say "none" ("No victim listed") only when every read behind it
    is `read`; without the permission, or after a failure, leave the line out. The server leaves out linked records a
    reader may not see without saying so.
  - An optional part with nothing in it goes in `EmptyParts` (`components/EmptyParts.tsx`), with the words of its own Add
    buttons; `usePartFolding` keeps a part open once it was opened, filled or linked to. A part the agency requires is a
    `MissingPart`, one line where the part goes, and open while editing. A warning, a hold, a part that failed to load and
    a part this user may not see are never told as empty.
  - `goToSection`, the readiness links and Ctrl+K open a folded part on the way (`openFolded`); an anchor of your own must
    call it too. In an end-to-end test use `openPart` (`web/e2e/helpers.ts`).
- **A record reads as text, and Modify moves nothing** (roadmap 4.13, D4 and D6; the incident is the pattern,
  `IncidentScreen.tsx`):
  - One order, read or edited. Its values are facts (`<Dd>`) and prose, never read-only fields.
  - Each part of the record's form is a `FormPart` (`components/FormPart.tsx`): its text, and while the record is edited one
    "Change" button that puts its fields there instead. `useFormParts` keeps which are open; the screen gives it, for each
    part, whether something in it is not saved, has an error, or is asked for (a pure function beside the screen,
    `incidentFormParts.ts`). A part that holds something is open and offers no Close. Keep one `useForm`, one Save and one
    request: a closed part's values are in the form and are sent. What is staged beside the form (officers, charges, an entry
    half typed) lives in the screen, since a closing part takes its fields off the page. A test checks that every field is
    in exactly one part.
  - The bar's Save submits a hidden `<form id>`; each part has a form of its own for Enter.
  - Each part keeps one parent and one key in both modes: one that changes either is mounted anew and loses what was typed.
  - Every heading id stays on the page in both modes; a link to a field names a second target that is there while its part
    is closed (`readinessTargets`), and going to it opens the part (`anchors`). In an end-to-end test use `changePart`
    (`web/e2e/helpers.ts`) before a field of the form.
  - A list of things on the record is rows that open (`components/OpeningRow.tsx`): closed, the heading, its tags and the
    few facts somebody entered; opened, the rest and the actions. Pass `held` while the row holds a form, a question or a
    refusal (and to `useOpenedRow`, which keeps whether it is open). Rows are the same while the record is edited. A closed row keeps every
    warning and every "withheld" in the part's own words. In an end-to-end test use `openRow` (`web/e2e/helpers.ts`).
  - A whole part most readers do not need is one line that opens (D5; the state report, `nibrs/NibrsPart.tsx`): the heading,
    what it says in a few words, and `OpenToggle`. What asks somebody to act (a finding, a refusal, a message, an answer from
    outside) is drawn under the closed line, in the same place of the tree as in the open part. Each panel says what it holds
    (`useHold`), and a part that holds something is open and offers no Close. While closed it declares every heading id inside
    it (`declareFolded`), and a test compares that list with the headings of the open part.
  - Fields leave the page when a part closes or editing ends: `FormPart` gives their focus to the part's heading. After
    Modify only a lost focus is moved, to the bar's first button (`editingBarButton`). Never move the focus while somebody
    is typing (`isTyping`): a lock takes a moment.
  - A form that adds something and is not needed by most readers is a button until asked for (`foldAddLabel` on
    `NarrativesSection`); it never folds while it holds text.
- Renew on the user's input (`lock.noteActivity()` from a `watch` subscription), never on a timer. The timeout is
  the agency's (`settings.lockTimeoutSeconds`).
- Pass `onLockChanged` that invalidates the record's queries, so `isLocked` and `lockedByUserId` are re-read after
  Modify, Save and Release.
- A 409 lock conflict keeps the user's edits on screen; the banner names the holder when the 409 does. The record
  itself carries only the holder's id: for `records.read` holders, resolve it with `GET /users/display-names` and pass
  the name as `holder` (`displayNamesQuery` in `features/locations/api.ts`); without it, say "another user". The banner shows lock refusals itself, so
  a save's `catch` leaves them to it (`e instanceof ApiProblem && e.isLockConflict`, `IncidentScreen.tsx`) rather
  than show the same refusal twice.
- **Lock take-over** (issue #127) is the banner's, for every record type the API can take a lock over on
  (incidents, arrests, names, locations, narratives, property items, vehicles, protection orders, warrants: `web/src/locks/takeOverRoutes.ts`, found from the area's `releaseUrl`).
  A screen gets it by passing what it already passes; nothing else:
  - The banner offers **Modify** also while someone else holds the lock. The server's refusal names the holder and
    says whether this user's roles may take over (`canTakeOver`, the agency's `LockTakeoverRoles`); only then, and
    only when `canEdit`, does the banner offer **Take over the lock…**. It never decides who may take over itself.
    Pass `holder.userId` (the record's `lockedByUserId`): a refusal naming someone else is then out of date, and the
    banner neither names them nor offers to take their lock.
  - The take-over route moves whoever's lock it finds, so the hook asks for the lock first: free, the user simply
    gets it; held by someone other than the user the dialog named, nothing is taken and the new holder is offered.
    The take-over then names that holder (`expectedHolderUserId`), so a lock that changed hands in the moment between
    the check and the take-over is refused (409 `record.lock.takeover.conflict`), not taken. Editing then starts once the record on screen shows this user holding the
    lock, whatever `onLockChanged` returns; if that read does not come, the lock is let go and the dialog says so.
  - The dialog (`TakeOverDialog.tsx`) names whose lock it is, asks for a required reason (250 characters, the
    domain's limit; it goes in the audit trail), focuses the reason, sends on Enter and cancels on Escape. A refused
    reason (400) stays on the field; any other refusal (403, a lock freed or taken meanwhile) closes it and the
    banner says why, and focus goes to that message. A transient failure (offline, 429, 5xx) keeps the dialog and
    the reason. Returning the invalidation from `onLockChanged` (`() => queryClient.invalidateQueries(...)`) lets the
    hook wait for it too; the banner's own wait for the newest read does not depend on it.
  - The former holder finds out on their next save, renew or release: the HTTP client reports every lock refusal
    (`web/src/locks/lockEvents.ts`), and while a screen edits, **any other write about the record first renews the
    lock and is not sent if that is refused or gets no answer**, except where the area's lock routes name a sub-path the
    server writes without the lock (`writesWithoutLock`: a warrant's history, D26), which goes out unconfirmed. Names, locations and Draft incidents may be saved without the lock
    when nobody holds it, so without this a former holder's save after the new holder released would put stale
    values over the new ones. The banner then says who took the lock, when (the agency's zone and clock) and why,
    keeps what they typed on screen read only so they can copy it, offers no Save or Modify, and offers **Show the
    newest version**, which calls `onRelease`: the screen confirms discarding the changes and resets the form, as
    `IncidentScreen.tsx` does. A screen with a form must pass that `onRelease`.
  - An edit that ended unsaved (lapsed, lost) keeps its values protected: **Modify again** first renews, so a lock
    taken over meanwhile ends in the notice rather than a fresh lock over the new holder's work (and when that
    renewal gets no answer, it takes no lock and says so); a refused Modify again stays in that state; **Show the newest version** is always offered there; and take-over is offered only
    from a clean view, so a take-over never starts with stale values and nothing typed is dropped without the user
    choosing.
  - `classicHref` (the classic page, for take-over) is shown only for a record type the API cannot take over yet
    (every record type in the API can today, citations included); a screen may keep passing it.
- The record decides who may edit: `canEdit` is the permission (`hasPermission`) and the lifecycle state, and the
  server still refuses what it must.

## Keyboard shortcuts

`useShortcuts({ new, modify, save, release })` (`web/src/layout/shortcuts.ts`) binds the caller's hotkeys (their own
over the region's, roadmap 3.11) from `/agency/settings` while the screen is mounted, and returns them to show in `<kbd>` (`showBinding`). A key pressed
inside a dialog, menu or listbox is left to it, so Escape closes that first, and Escape typed in a combobox (a
`SearchComboBox` picker) is left to it too: Release is Escape by default, and closing a list must not release the lock
(`leftToControl`). Offer only the actions the screen currently allows (`IncidentScreen.tsx`). A subform saved by itself
inside a record being edited (a person on the report, a NIBRS offense, victim or offender) keeps the record's hotkeys
out with `useContainHotkeys` (`web/src/layout/containHotkeys.ts`): Save there saves the subform, and Release, New and
Modify do nothing, so Escape typed in it never releases the record's lock. A subform that stays on screen while it
cannot be saved (the lock lapsed) passes `letModifyThrough`, so Modify, which its note asks for, works from inside it.

**A user's own shortcuts** (roadmap 5.3, 3.11): `hotkeys` in `/agency/settings` is what applies to the signed-in user, the agency's shortcut
unless they set their own on My settings (`GET`/`PUT /api/v1/me/settings`, `features/mySettings/`; the demo account visitors share may not,
`canSave`), the region or the agency has locked it, or another action has its keys in this agency. So `useShortcuts` needs no
change and a screen never reads the agency's keys apart. A save goes through `useSaveMySettings`, which reads `/agency/settings` again. The server refuses a conflict, a key the browser keeps and the command palette's
Ctrl+K (`Modules.Records.Application/Hotkeys/HotkeyRules.cs`); a new shortcut that must not be rebound goes in its list.

**The command palette** (`web/src/layout/CommandPalette.tsx`, choices in `paletteItems.ts`) is the shell's: Ctrl+K, Cmd+K on a Mac,
and the header's "Go to" box, which it drops down from. It offers only the entries of `visibleNavigation` and, for a typed number, the types with
a `/by-number/{n}` route (add a type to `byNumberTypes` when its by-number route lands), and the open record's sections (above). An agency hotkey bound to the same key wins.

**Pickers** over server results are `SearchComboBox` (`web/src/components/SearchComboBox.tsx`): the screen owns the
typed text and a query keyed on it (debounced with `components/useDebounced.ts`), the component owns the keyboard.
The shared pickers are `components/LocationPicker.tsx` (location index search, with its New location dialog) and
`components/ChargePicker.tsx` (charge catalogue, `effectiveOn`, `citationEligibleOnly`); their queries are in
`api/lookups.ts`. Reuse them, never copy them into a feature.
Search before create is an extra option after the results ("New location…"). Its list stays closed below the search's
minimum length, so a choice that clears the text does not leave the page hidden behind an open, empty list.
