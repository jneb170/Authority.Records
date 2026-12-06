---
name: frontend-conventions
description: How a screen is built in the Authority.Records React front end (web/, served at /app/ by Modules.Records.UI) - the folder layout, routes and URL search parameters, the design tokens and CSS Modules over React Aria components, server data with TanStack Query over the typed openapi-fetch client, forms with React Hook Form and Zod while the server stays the authority (server validation errors on their fields, the error summary), record locks with useRecordLock and LockBanner, problem-details errors by code, permissions and the session, agency settings and time zones, keyboard shortcuts, the accessibility rules carried over from the Blazor pages, the TypeScript types generated from the committed OpenAPI snapshot, and how a screen is tested with Vitest, Playwright and the axe crawl. Use whenever a task adds, changes or reviews anything under web/, builds a React screen for a module (new modules get React screens only during the sprint), adds a navigation entry, a route, a form, a list, a lock flow or an e2e test, changes the design tokens, or changes an /api/v1 contract the screens use.
---

# Front-end conventions

The React front end lives in `web/` and is served by `Modules.Records.UI` at `/app/`, beside the Blazor pages that
remain (`Modules.Records.UI/Endpoints/WebAppEndpoints.cs`). It talks only to `/api/v1` and decides nothing the
server decides. The reasons behind every choice here are in `Documents/specs/frontend-shell.md`; the API side is the
`http-api-conventions` skill. **The incident list and editor are the reference screens**: when in doubt, copy
`web/src/features/incidents/`.

## Adding a screen: the checklist

1. The endpoints exist under `/api/v1` and `web/openapi/v1.json` is current (see [Types](#types-from-the-openapi-document)).
   No endpoint, no screen: ask the API session, never call anything else.
2. Put the screen in `web/src/features/<area>/`: `api.ts` (query options, mutations, lock routes), one
   `*Screen.tsx` per screen, `routes.tsx`, and the area's `*.module.css`. Copy `features/incidents/`.
3. Add the area's routes on one line in `web/src/router.tsx` (`...incidentRoutes`), hung from `signedInRoute`
   (`web/src/routes/base.tsx`), which checks the session and wraps the screen in the layout.
4. Change the area's navigation entry in `web/src/layout/navigation.tsx` from `href` (the Blazor page) to `to`
   (the React route), with the same `anyOf` permissions as `Modules.Records.UI/Shared/NavMenu.razor`. That line and
   the one in `router.tsx` are the only shared lines between tracks.
5. Write Vitest tests next to the code (`*.test.ts(x)`), a Playwright test in `web/e2e/`, and add the screen to the
   axe crawl (`scripts/demo-browser/a11y.js`, the `/app/` entries).
6. Run `npm run lint`, `npm run typecheck`, `npm test`, `npm run build` in `web/`, then the e2e tests against the
   local demo (see [Testing](#testing-a-screen)).

## Folder layout

| Path | What |
|---|---|
| `web/src/api/` | `client.ts` (the one HTTP client), `lookups.ts` (locations, charges, picklists shared by screens), `names.ts` (create a name and the search before create, for any "New name" form), `problems.ts` (ApiProblem), `agency.ts` (agency settings), `schema.gen.ts` (generated, gitignored) |
| `web/src/auth/` | Session (`session.ts`), cross-tab session events (`sessionEvents.ts`), the return-path check (`returnPath.ts`), permission names (`permissions.ts`) |
| `web/src/components/` | Shared components: `Button`, `fields.tsx`, `form.tsx`, `DataTable`, `Pager`, `PageHeader`, `StatusMessage`, `ProblemMessage`, `ConfirmDialog`, `FormDialog` (a modal that asks for a name or a choice, its form inside), `ReturnReviewDialog` (a reviewer's return of a report or supplement, with what to fix), `StatusBadge`, `LockBadge`, `SearchComboBox` (search-as-you-type picker over server results), `Tabs` (a labelled tab list over one panel, manual activation, the selection the screen's: a queue's tab in the URL), `LocationPicker`, `ChargePicker`, `DuplicateReview.tsx` (possible duplicate names: `MatchList` and `MatchCard`, and the 409 review `DuplicateReviewPanel` with `duplicateProblem`), `useDebounced` |
| `web/src/locks/` | `useRecordLock.ts`, `LockBanner.tsx`, `TakeOverDialog.tsx`, `takeOverRoutes.ts`, `lockEvents.ts` |
| `web/src/layout/` | `AppFrame` (skip link, landmarks, drawer), `AppShell` (signed-in layout), `CommandPalette` (Ctrl+K), `navigation.tsx`, `shortcuts.ts`, `focusHeading.ts` and `useFocusOnNavigate.ts` |
| `web/src/routes/base.tsx`, `web/src/router.tsx` | Root, sign-in and signed-in routes; the route tree |
| `web/src/theme/` | `tokens.css` (every visual value), `global.css`, `fonts.ts`, `preferences.ts` (theme and density) |
| `web/src/maps/` | Google's Maps script loader (`loadGoogleMaps.ts`) and the map settings query (`mapSettings.ts`), shared by the location map and the analytics page's activity map |
| `web/src/time/zonedTime.ts` | Instants in an IANA zone, the agency's clock-change rules |
| `web/src/features/<area>/` | One area's screens |
| `web/e2e/` | Playwright tests against the published host |
| `web/src/prototypes/` | The theme prototypes (`prototypes.html`, dev only; `Documents/frontend-prototypes/`) |

## Components and styling

- **Every colour, type, spacing, radius and density value is a token** in `web/src/theme/tokens.css`. Component CSS
  uses only `var(--…)` tokens (`web/src/components/StatusMessage.module.css`). No raw colours, no new font, no
  inline style except a computed value (a progress width). The app ships the Night shift direction
  (`web/src/theme/preferences.ts`, `direction`); changing direction is a change of that one value.
- **Contrast is tested.** A new text or UI colour pair goes into `web/src/theme/tokens.test.ts`, which checks WCAG
  AA (4.5:1 text, 3:1 UI) in every direction and theme.
- **Styles are CSS Modules** next to the component (`DataTable.tsx` with `DataTable.module.css`). No CSS-in-JS and
  no inline `<style>`: the CSP allows `'self'` styles only (`Modules.Records.UI/Middleware/SecurityHeadersMiddleware.cs`).
- **Controls are React Aria Components**, wrapped once in `web/src/components/` (`Button.tsx`, `fields.tsx`,
  `DataTable.tsx`, `ConfirmDialog.tsx`). Do not use a bare `<input>` or `<button>` in a screen; use or extend the
  wrapper so labels, errors and focus behave the same everywhere.
- **Icons** are `lucide-react`, always `aria-hidden="true"`; an icon-only button has an `aria-label`
  (`web/src/components/Pager.tsx`).

## Server data

- **One client:** `api` and `unwrap` from `web/src/api/client.ts`. `unwrap(() => api.GET('/api/v1/…', …))` returns the
  data or throws an `ApiProblem`. It adds the antiforgery header on POST, PUT and DELETE, retries once after an
  `antiforgery` refusal only if the same user is still signed in, and reports an ended session or a missing second
  factor to `sessionEvents`. Never call `fetch` directly from a screen.
- **Query options per area** with a key factory (`incidentKeys`, `incidentListQuery`, `incidentQuery` in
  `web/src/features/incidents/api.ts`). A mutation invalidates the keys it changed (`IncidentScreen.tsx`, after a
  save). Lists use `placeholderData: keepPreviousData` so paging does not flash.
- **A deleted record's sub-reads stay off.** A read the deleted record no longer has (readiness, review, related
  lists: 404 once deleted) takes `enabled: unlessDeleted(queryClient, <area>Keys.detail(id))` from
  `web/src/api/deletedRecords.ts`, checked from the cache when a fetch is decided; on delete, `setQueryData` the record
  as deleted first (`LifecycleBar.tsx`). Not a per-area copy: features do not import each other. The shared
  `NarrativesSection` takes it as its owner's `enabled`, and `offersModify` (true only where the record's Modify is
  shown and would open its narratives) for the empty list's "Press Modify to add one".
- **No polling while the user is idle.** Queries refetch on window focus and after the user's own actions
  only, never on reconnect (`web/src/main.tsx`, the QueryClient defaults). A timer that keeps calling the API keeps the session alive and
  defeats the idle sign-out (spec, "No background keep-alive").
- **Nothing in browser storage** but the theme and density preferences (`web/src/theme/preferences.ts`) and a
  reload-once flag after a deploy (`main.tsx`). Records, tokens and the session never go into `localStorage`, `sessionStorage` or IndexedDB; the cache is cleared on every
  sign-in, sign-out and change of user (`web/src/auth/session.ts`, `web/src/main.tsx`).

## Routing and the URL

- **Code-based routes, one file per area** (`web/src/features/incidents/routes.tsx`). Path parameters are record ids
  (GUIDs); client paths never contain a dot (the host's fallback is `{**path:nonfile}`).
- **List state lives in the URL**: filters, sort, page and page size are search parameters validated by a Zod schema
  in which every value is optional and a bad value falls back to its default (`listSearch` and `withDefaults` in
  `web/src/features/incidents/listSearch.ts`, kept out of `routes.tsx` so the screen can type its search callbacks
  without a circular import). A list can be bookmarked, shared and restored with Back.
- **Typed search text never goes in a URL** (#342): a name, an address, a date of birth, an age, height or weight, or
  a description is sent in the `POST /…/search` body, never a GET's query string, and the list keeps it in its
  history entry's state, never its search parameters, so Back and Forward still restore it but the address bar,
  the URLs in browser history and the server's request logs never hold it (it is in the tab's session history state,
  which the browser keeps with the tab, as the citation list's description is). Codes (status, a picklist id), dates
  of a record (not of a person), the sort and the page stay in the URL. Use `components/typedSearch.ts`: `useTypedSearch(list)` reads the
  page's own entry (not the next one while a navigation away is pending), `typedSearchState(list, values)` is the
  `state` for a `navigate` or `Link` (no `values` keeps the search: a sort or page change), and `sameBurst` decides
  whether a typing pause replaces the entry of the burst's first pause (`burstGapMs`, after #365). Check a typed
  field again when it is read back (`readNameTyped` in `features/names/listSearch.ts`), as the URL's are. A link that
  opens a list with a search (a breadcrumb, "See all", a seed for a new record) passes it in `state` too. Pickers
  send their text in the body (`nameSearchQuery`, `incidentSearchQuery`, `locationSearchQuery`). A list route's
  `validateSearch` is `urlSearchWithout(schema, typedKeys)` and its `beforeLoad` calls `dropTypedFromAddress`: the
  router merges the validated search into the raw one, so a key the schema only leaves out would still be read from an
  old bookmark and carried on; those two replace such an address with the list without it (tested with a real router
  in `components/typedSearchRoutes.test.ts`). Not yet everywhere: the incident list's incident number stays a URL
  parameter (a record's number; `GET /incidents` has no POST twin), and the property list's description, make and
  model are still GET parameters in its URL until its API has a POST form (its serial search is one already).
- **A filter form keeps its focus.** Do not key it on the URL's filters: every search would remount it and drop the
  keyboard focus to the page. Remount it only when the filters change from outside it (Back, Forward, a link; the key is a counter, not the URL's own key, or Back to the URL the form started on would not remount it), and
  after Clear put the focus back in the form (`formKey` and `filterKey` in
  `web/src/features/incidents/IncidentListScreen.tsx`, tested in `IncidentListScreen.test.tsx`).
- **Rows link to the record** with `DataTable`'s `rowHref` (full `/app/...` path); links to a Blazor page are plain
  `<a href>` (a full page load with the same cookie), as in `IncidentScreen.tsx`'s "Open in the classic view".
- **Focus after navigation** moves to the page's `h1` (`web/src/layout/focusHeading.ts`, used by
  `web/src/layout/useFocusOnNavigate.ts`); every screen has exactly one `PageHeader` (`web/src/components/PageHeader.tsx`), which
  takes the focus when it mounts after its data loads. On the first load nothing is focused, so the skip link is the
  first Tab stop. Only a new path moves focus: a navigation on the same path (a search in the URL, a replace that
  clears history state) leaves it where it is, unless the control that had it went away or was disabled (a Clear
  button shown only while filtering, the pager at its end), and then the heading takes it.
- `document.title` is "{Page} — Authority Records" (`IncidentScreen.tsx`).

## Forms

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
  description and error tied by `aria-describedby`, `aria-invalid`. Read mode is `isReadOnly`, not `isDisabled`, so
  values stay in the tab order and selectable.
- **The error summary** (`ErrorSummary`, `form.tsx`) lists every error as a link to its field and takes focus on a
  failed submit; `useForm({ shouldFocusError: false })` so focus goes to the summary, not the first field.
- **Unsaved changes** are guarded with TanStack Router's `useBlocker` (route changes and closing the tab) and a
  `ConfirmDialog`, whose Cancel takes focus (`IncidentScreen.tsx`).

## Record locks

- `useRecordLock(recordKey, agency lock timeout, lockRoutes, onLockChanged)` (`web/src/locks/useRecordLock.ts`) runs
  Modify, renew, release and expiry; `LockBanner` (`web/src/locks/LockBanner.tsx`) shows the state and the actions.
  The lock routes come from the area's `api.ts` (`incidentLockRoutes`).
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
  (incidents, arrests, names, locations, narratives, property items, protection orders, warrants: `web/src/locks/takeOverRoutes.ts`, found from the area's `releaseUrl`).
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

## Errors, permissions and the session

- **Errors by code, never by status** (`web/src/api/problems.ts`, `ProblemCodes`). Show them with
  `ProblemMessage` (`web/src/components/ProblemMessage.tsx`): the server's `detail` is written for users, and a
  `server-error` shows its trace id.
- **Permissions** come from `/auth/me` (`useCurrentUser()`, `hasPermission(user, Permissions.x)`;
  `web/src/auth/permissions.ts` mirrors `Permissions.cs`). They only hide what the server would refuse; every screen
  still handles a 403 (`ProblemMessage`), because roles can change mid-session.
- **A record type the user cannot read is withheld, never shown empty** (rule of 2026-11-26). Its module may be
  switched off or its read permission missing; `/auth/me` already leaves out a switched-off module's permissions.
  - **Routes:** every route of an area has
    `beforeLoad: ({ context }) => requireRead(context.user, Permissions.xRead, '<module key>')` (`web/src/layout/areas.ts`;
    the key is the area's `ModuleCatalog` key: `incidents`, `arrests`, `citations`, `cases`…). The user then gets "Page
    not found" inside the layout (`NotFoundScreen`), never the screen with a refusal; where the agency has switched the
    module off (`/auth/me`'s `switchedOffModules`), the page says "{Module} is switched off for this agency", with the
    module it needs when that is the cause. `web/src/features/incidents/routes.tsx` shows it. A 403
    `module-switched-off` from any request shows in `ProblemMessage` as "Switched off for this agency" with the server's
    detail.
  - **Counts, columns, sections and links** of another type show only for its read permission, and not when the API
    withholds the value (null): no header, no empty cell, no zero (the incident list's Arrests column).
  - **Landing:** `/app` lands on the first screen of the menu the user can read (`landingEntry`). "Page not found"
    links there. Never hard-code a landing screen.
- **Session handling is the shell's**, not the screen's: an ended session (401 `unauthenticated`), a missing second
  factor (403 `mfa-required`) and sign-outs in other tabs are handled in `web/src/auth/sessionEvents.ts` and
  `web/src/main.tsx`. A screen never redirects to sign-in itself.
- **Agency settings** (`useAgencySettings()`, `web/src/api/agency.ts`, from `GET /api/v1/agency/settings`): time zone,
  clock, clock-change handling, lock timeouts, required incident fields, hotkeys. A screen that depends on them waits
  for them and shows the error if they cannot be read, never a guessed zone or timeout (`IncidentScreen`). A module that needs another
  setting adds it to `GetClientSettingsQuery` (`Modules.Records.Application/Configurations/Queries/GetClientSettings/`)
  with its code default, never to the screen.

## Dates and times

The API writes UTC instants without a zone designator (`"2026-11-26T13:17:40.44"`): always read them with
`utcInstant` (`web/src/time/zonedTime.ts`), never `Date.parse` or `new Date(...)`, which would read them as the
browser's local time. Instants are shown and entered in the record's zone (`occurredOnTimeZoneId`, else the agency's) with
`web/src/time/zonedTime.ts`: `formatInstant` with the agency's 12- or 24-hour clock, `toLocalInput` for a
`datetime-local` field (`occurredOnValues` keeps which of a repeated hour a stored time is), `resolveLocal` plus the agency's `ambiguousLocalTime` and `nonexistentLocalTime` for what the
user typed (`incidentForm.ts`), and `toOffsetIso` for the API. The field's description says which zone it is in.

## Accessibility (WCAG 2.1 AA, carried over from the Blazor pages)

- Skip link first and a focusable `main` (`web/src/layout/AppFrame.tsx`); `nav aria-label="Primary"`.
- One `h1` per page through `PageHeader`; focus moves to it after in-app navigation.
- A screen that focuses something itself once a navigation lands (a notice read from history state) calls
  `claimFocus(element)` (`focusHeading.ts`), never `element.focus()` or a timer, so the heading does not take it back a
  moment later (`NameListScreen.tsx`).
- Every control has a bound label; required is spelled out; errors are tied to their control and listed in the
  summary (`fields.tsx`, `form.tsx`).
- Messages: errors `role="alert"` assertive, the rest `role="status"` polite, dismissible, never auto-hidden
  (`StatusMessage.tsx`).
- Tables are React Aria grids with a label, `aria-sort` on sortable headers, and on phone width cards in which every
  value keeps a visible label and sorting has its own control (`DataTable.tsx`). The pager is a labelled `nav` with a
  polite range (`Pager.tsx`).
- Dialogs are modal, labelled by their heading, trap focus and put focus on the safe choice (`ConfirmDialog.tsx`).
- Colour is never the only signal: statuses and locks carry text (`StatusBadge.tsx`, `LockBadge.tsx`).
- Touch targets are `var(--touch-target)`; the Touch density raises them to 48 px (`tokens.css`).
- `eslint-plugin-jsx-a11y` (strict) runs in `npm run lint`; a justified exception is disabled on its line with the
  reason (`ConfirmDialog.tsx`, `autoFocus`).

## Keyboard shortcuts

`useShortcuts({ new, modify, save, release })` (`web/src/layout/shortcuts.ts`) binds the jurisdiction's hotkeys from
`/agency/settings` while the screen is mounted, and returns them to show in `<kbd>` (`showBinding`). A key pressed
inside a dialog, menu or listbox is left to it, so Escape closes that first, and Escape typed in a combobox (a
`SearchComboBox` picker) is left to it too: Release is Escape by default, and closing a list must not release the lock
(`leftToControl`). Offer only the actions the screen currently allows (`IncidentScreen.tsx`). A subform saved by itself
inside a record being edited (a person on the report, a NIBRS offense, victim or offender) keeps the record's hotkeys
out with `useContainHotkeys` (`web/src/layout/containHotkeys.ts`): Save there saves the subform, and Release, New and
Modify do nothing, so Escape typed in it never releases the record's lock. A subform that stays on screen while it
cannot be saved (the lock lapsed) passes `letModifyThrough`, so Modify, which its note asks for, works from inside it.

**A user's own shortcuts** (roadmap 5.3): `hotkeys` in `/agency/settings` is what applies to the signed-in user, the agency's shortcut
unless they set their own (`GET`/`PUT /api/v1/me/hotkeys`, the "My shortcuts" screen in `features/hotkeys/`), so `useShortcuts` needs no
change and a screen never reads the agency's keys apart. The server refuses a conflict, a key the browser keeps and the command palette's
Ctrl+K (`Modules.Records.Application/Hotkeys/HotkeyRules.cs`); a new shortcut that must not be rebound goes in its list.

**The command palette** (`web/src/layout/CommandPalette.tsx`, choices in `commandPalette.ts`) is the shell's: Ctrl+K, Cmd+K on a Mac,
and the header's "Go to…" button. It offers only the entries of `visibleNavigation` and, for a typed number, the types with
a `/by-number/{n}` route (add a type to `byNumberTypes` when its by-number route lands). An agency hotkey bound to the same key wins.

**Pickers** over server results are `SearchComboBox` (`web/src/components/SearchComboBox.tsx`): the screen owns the
typed text and a query keyed on it (debounced with `components/useDebounced.ts`), the component owns the keyboard.
The shared pickers are `components/LocationPicker.tsx` (location index search, with its New location dialog) and
`components/ChargePicker.tsx` (charge catalogue, `effectiveOn`, `citationEligibleOnly`); their queries are in
`api/lookups.ts`. Reuse them, never copy them into a feature.
Search before create is an extra option after the results ("New location…"). Its list stays closed below the search's
minimum length, so a choice that clears the text does not leave the page hidden behind an open, empty list.

## Types from the OpenAPI document

- `web/openapi/v1.json` is a committed, normalised snapshot of `/api/v1/openapi.json`, checked by
  `Modules.Records.UI.Tests/Api/OpenApiSnapshotTests.cs`. `npm run gen:api` turns it into
  `web/src/api/schema.gen.ts` (`openapi-typescript`), and `typecheck`, `test` and `build` run it first.
- **After changing the API**, regenerate the snapshot and commit it:
  `UPDATE_OPENAPI_SNAPSHOT=1 dotnet test ./Modules.Records.UI.Tests/Modules.Records.UI.Tests.csproj -c Release --filter "FullyQualifiedName~OpenApiSnapshotTests"`,
  then `npm run typecheck` in `web/` shows every screen the change affects. **Never hand-merge the snapshot**: after
  merging `master`, regenerate it.
- Use the generated types (`components['schemas']['IncidentDto']`, the `paths` of `api.GET`); never write a DTO type
  by hand. An endpoint whose response has no schema needs `.Produces<T>()` on the route
  (`Modules.Records.UI/Api/IncidentApiEndpoints.cs`).

## Testing a screen

- **Vitest** (`npm test` in `web/`, jsdom): behaviour and an axe check for components
  (`web/src/components/shell.test.tsx`), pure logic (`incidentForm.test.ts`, `zonedTime.test.ts`), hooks with fake
  timers (`web/src/locks/useRecordLock.test.ts`) and the client with a stubbed `fetch` (`web/src/api/client.test.ts`).
- **Playwright** (`web/e2e/`, `web/playwright.config.ts`) against the published host:
  `scripts/run-local-demo.sh --fresh`, then `cd web && npx playwright test`. Sign in with `signInAsVisitor` (each
  visitor is its own user, so two contexts can test a lock conflict) and fail on console errors and CSP violations
  with `watchForErrors` (`web/e2e/helpers.ts`; pass the statuses a test provokes on purpose, such as 409). Query by
  role and accessible name, as a screen reader would (`web/e2e/incidents.spec.ts`). Visitors are Supervisors; for a
  user the agency does not let do something, change the agency's setting as the admin (`signInAsAdmin`,
  `setAgencySetting`) and put it back afterwards (`web/e2e/lock-takeover.spec.ts`).
  Import `test` and `expect` from `./test`, not from `@playwright/test` (types such as `Page` still come from
  there): its fixture prints a failure report to the job log when a test fails (the comboboxes and their lists, the
  focus, scrolls, the last API calls with their answers, and the main region's accessibility tree), because the
  HTML report is only an artifact most readers cannot open. ESLint refuses the other import under `web/e2e`.
- **The axe crawl** (`scripts/demo-browser/a11y.js`) checks each `/app/` page at desktop and phone width in light and
  dark; add the new screens to its `/app/` entries.
- CI: the `Front end` job (`.github/workflows/deploy.yml`) lints, typechecks, tests, audits and builds; the
  `Accessibility` workflow (`.github/workflows/a11y.yml`) runs the crawl and the e2e tests against a fresh local demo.

## Commands

```bash
cd web
npm ci
npm run dev          # Vite on :5173, proxying everything outside /app/ to the local demo on :8080
npm run lint && npm run typecheck && npm test && npm run build   # build writes Modules.Records.UI/wwwroot/app/
npx playwright test  # e2e, against scripts/run-local-demo.sh (E2E_BASE overrides the address)
```
