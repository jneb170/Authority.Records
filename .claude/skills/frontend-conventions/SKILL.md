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
   (the React route), with the `anyOf` permissions its requests need, in the group it is like (Patrol, Indexes,
   Investigations, Records, Reports, Administration's three parts) and, where a standard role comes to the menu for it, in that
   role's short list in `layout/dailyWork.ts` (the rest starts folded), then run `npm run menu` in `web/`: the pages the host
   still serves draw the same menu from the generated `Modules.Records.UI/Shared/menu.json`, and a test fails when it is
   behind (a change to `tokens.css` needs it too). That line and the one in `router.tsx` are the only shared lines
   between tracks.
5. Write Vitest tests next to the code (`*.test.ts(x)`), a Playwright test in `web/e2e/`, and add the screen to the
   axe crawl (`scripts/demo-browser/a11y.js`, the `/app/` entries).
6. Run `npm run lint`, `npm run typecheck` and `npm test` in `web/`, then the e2e specs you added or changed against
   the local demo (see [Testing](#testing-a-screen)). CI runs the whole suite and the crawls.

## Folder layout

| Path | What |
|---|---|
| `web/src/api/` | `client.ts` (the one HTTP client, and `postFormWithProgress`, the one `XMLHttpRequest`: an upload with progress), `attachments.ts` (a record's files, roadmap 1.8), `lookups.ts` (locations, charges, picklists shared by screens), `names.ts` (create a name and the search before create, for any "New name" form), `problems.ts` (ApiProblem), `agency.ts` (agency settings), `schema.gen.ts` (generated, gitignored) |
| `web/src/auth/` | Session (`session.ts`), cross-tab session events (`sessionEvents.ts`), the return-path check (`returnPath.ts`), permission names (`permissions.ts`) |
| `web/src/components/` | Shared components: `Button`, `fields.tsx`, `form.tsx`, `DataTable`, `Pager`, `PageHeader` (with a record's `summary`: `RecordSummary`), `EmptyParts` (a record's empty optional parts as one card, with `usePartFolding`), `StatusMessage`, `ProblemMessage`, `ConfirmDialog`, `FormDialog` (a modal that asks for a name or a choice, its form inside), `ReturnReviewDialog` (a reviewer's return of a report or supplement, with what to fix), `StatusBadge`, `LockBadge`, `SearchComboBox` (search-as-you-type picker over server results), `Tabs` (a labelled tab list over one panel, manual activation, the selection the screen's: a queue's tab in the URL), `LocationPicker`, `ChargePicker`, `DuplicateReview.tsx` (possible duplicate names: `MatchList` and `MatchCard`, and the 409 review `DuplicateReviewPanel` with `duplicateProblem`), `NarrativesSection` and `AttachmentsSection` (a record's narratives and files, each embedded through an owner adapter beside the screen; the four index records' files share `indexAttachments.ts` here), `FileField` in `fields.tsx` (a file chosen with a button or dropped, never drag-only), `DateTimeField` (a date and a typed time, with Now), `ChoiceField` (a question answered with one of a few radio buttons, `yesNo` among them; a longer or optional list is a `SelectField`), `HeightField` (a person's height typed as 510, 5-10, 5'10" or 70; `typedHeight.ts` reads it), `AddedFieldInput` (the answer to a field the agency added, by its kind, roadmap 4.11: in the page's preview now, on the incident from 4.11 PR 2), `InfoTip` (the (i) beside a label that shows a field's `help`), `useDebounced` |
| `web/src/locks/` | `useRecordLock.ts`, `LockBanner.tsx`, `TakeOverDialog.tsx`, `takeOverRoutes.ts`, `lockEvents.ts` |
| `web/src/layout/` | `AppFrame` (skip link, landmarks, drawer), `AppShell` (signed-in layout), `CommandPalette` (Ctrl+K), `navigation.tsx`, `shortcuts.ts`, `focusHeading.ts` and `useFocusOnNavigate.ts` |
| `web/src/routes/base.tsx`, `web/src/router.tsx` | Root, sign-in and signed-in routes; the route tree |
| `web/src/theme/` | `tokens.css` (every visual value), `global.css`, `fonts.ts`, `preferences.ts` (theme and density) |
| `web/src/maps/` | Google's Maps script loader (`loadGoogleMaps.ts`) and the map settings query (`mapSettings.ts`), shared by the location map and the analytics page's activity map |
| `web/src/time/zonedTime.ts` | Instants in an IANA zone, the agency's clock-change rules |
| `web/src/time/typedTime.ts` | A time of day as typed (1430, 14:30, 2:30p) and a date-and-time field's value |
| `web/src/time/enteredTime.ts` | A time entered on a record's clock and sent as wall-clock time: what to say of one the clocks skipped or repeated, and which of the two was meant (the arrest's custody record, the family violence section) |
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
- **What was entered is the heaviest text on a record screen; the app's own words step back** (the frontend-shell
  spec's "As built: the value look"). A value somebody typed or chose takes `--color-value` at `--value-weight`
  (long typed prose `--value-prose-weight`); a label, a note, a placeholder and a stand-in such as "Not recorded" take
  `--color-text-muted` at weight 400. The shared fields and the global `dt` and `dd` rules do this, so a screen writes
  a term's value as `<Dd>` (`web/src/components/Value.tsx`), never a bare `<dd>` (`valueLook.test.tsx`), and gives a
  stand-in outside a `<Dd>` to `<StandIn>`. `isStandIn` knows the words that can only be the app's; "None" and
  "Unknown" can be an officer's choice, so a screen that writes one for an empty value marks it (`<Dd standIn>`).
  Quiet text inside a value (a date beside a name) sets `font-weight: 400` with its muted colour.
- **Styles are CSS Modules** next to the component (`DataTable.tsx` with `DataTable.module.css`). No CSS-in-JS and
  no inline `<style>`: the CSP allows `'self'` styles only (`Modules.Records.UI/Middleware/SecurityHeadersMiddleware.cs`).
- **Controls are React Aria Components**, wrapped once in `web/src/components/` (`Button.tsx`, `fields.tsx`,
  `DataTable.tsx`, `ConfirmDialog.tsx`). Do not use a bare `<input>` or `<button>` in a screen; use or extend the
  wrapper so labels, errors and focus behave the same everywhere.
- **Sizes follow the device** (roadmap 1.23, D8 to D10). The density preference is Automatic by default: with no
  `data-density` on `<html>`, a device with a touch screen (`any-pointer: coarse`) gets 44 px `--control-height`,
  `--row-height`, `--touch-target` and `--link-target`, and 16 px `--control-font-size`; Standard, Touch and Compact
  are written to `data-density` and win. Size a control with these tokens, never a pixel value: a field's text takes
  `--control-font-size`, not `--body-size`, or iOS zooms the page on focus.
- **A field that names a person, a place or a vehicle takes one from the Recent panel** (roadmap 5.1,
  `features/recent/recordFields.tsx`): `useRecordField({ kind, label, enabled, value, take })`, with `fieldProps` on the
  field's element and `note` and `taken` in it. `LocationPicker` has it built in (`takesRecent`). `enabled` is whether the
  form is being edited, never anything about the record: a field that knows who may be added tells who is behind a pseudonym.
  `take` calls the function the field's own search calls, with `recentLabel` for the words, and no recent choices are shown beside
  a field (owner). Where the form only stages the record, pass `saved` (the record saved there), so that Undo goes with the save;
  give the `NameSearch` beside it `given`. Not in a dialog. A test gives a field a record with `test/recentFields.tsx`.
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
- **Nothing in browser storage** but seven things, none of them a record: the theme and density chosen on the
  device with a copy of the user's defaults, which the server keeps (`web/src/theme/preferences.ts`; roadmap 3.11 PR 8), the release notes a user has seen (`layout/releaseNotes.ts`), the menu groups they folded, whether the Recent panel stands open and whether they edit with every part open (`layout/deviceChoice.ts`), the stop a demo visitor is at in the guided tour (`features/tour/tourProgress.ts`), the
  maintenance notices dismissed for the session (`layout/maintenanceNotice.ts`), a reload-once flag after a deploy (`main.tsx`), and what the offline trial keeps where the host turned it on (`offline/trial/trialStore.ts`: a made-up sentence, sealed; roadmap 3.10, PR 4); an eighth use
  fails `web/src/theme/layoutRules.test.ts` (roadmap 1.23, R8). Records, tokens and the session never go into `localStorage`, `sessionStorage` or IndexedDB; the cache is cleared on every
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
  model are still GET parameters in its URL until its API has a POST form (its serial search is one already); the vehicle
  list keeps its typed model in history state, but still sends it in `GET /vehicles`, which has no POST form yet.
- **A filter form keeps its focus.** Do not key it on the URL's filters: every search would remount it and drop the
  keyboard focus to the page. Remount it only when the filters change from outside it (Back, Forward, a link; the key is a counter, not the URL's own key, or Back to the URL the form started on would not remount it), and
  after Clear put the focus back in the form (`formKey` and `filterKey` in
  `web/src/features/incidents/IncidentListScreen.tsx`, tested in `IncidentListScreen.test.tsx`).
- **Rows link to the record** with `DataTable`'s `rowHref` (full `/app/...` path), and the list fits its own width: the
  table when it has room for the columns' declared `width`s, the cards when it has not (never a sideways scroll); links to a Blazor page are plain
  `<a href>` (a full page load with the same cookie), as `CitationScreen.tsx`'s link to the Texas PDF.
- **Focus after navigation** moves to the page's `h1` (`web/src/layout/focusHeading.ts`, used by
  `web/src/layout/useFocusOnNavigate.ts`); every screen has exactly one `PageHeader` (`web/src/components/PageHeader.tsx`), which
  takes the focus when it mounts after its data loads. On the first load nothing is focused, so the skip link is the
  first Tab stop. Only a new path moves focus: a navigation on the same path (a search in the URL, a replace that
  clears history state) leaves it where it is, unless the control that had it went away or was disabled (a Clear
  button shown only while filtering, the pager at its end), and then the heading takes it.
- `document.title` is "{Page} — Authority Records" (`IncidentScreen.tsx`).

## Where the rest is

`references/as-built.md` is the React front end as built (the "React front end" section moved from
`ARCHITECTURE.md` on 12 December 2026): what each area's screens do today.

`references/forms-locks-shortcuts.md` holds three sections, headings unchanged (`grep -n '^## ' <file>`
lists them). Read the one the screen needs before you build it:

- **Forms**: any screen with a form, a field or a validation message (React Hook Form and Zod, the server
  as the authority, server errors on their fields, the error summary);
- **Record locks**: any screen that edits a record that takes a lock (`useRecordLock`, `LockBanner`,
  take-over);
- **Keyboard shortcuts**: a screen that adds or changes a shortcut.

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
    module it needs when that is the cause. `web/src/features/incidents/routes.tsx` shows it. A create route asks for
    the write permission instead (`Permissions.xWrite`, the same module key), as the classic create page did:
    `/incidents/new`, `/arrests/new` and `/citations/new` do. A 403
    `module-switched-off` from any request shows in `ProblemMessage` as "Switched off for this agency" with the server's
    detail.
  - **Counts, columns, sections and links** of another type show only for its read permission, and not when the API
    withholds the value (null): no header, no empty cell, no zero (the incident list's Arrests column).
  - **Landing:** a sign-in or a change of agency with no page asked for goes to `/app/start`, which sends the user on to their
    starting screen (Home, their first record list or Search: `layout/startingScreen.ts`, roadmap 3.11 PR 11). A new list of
    records gets `recordList` on its menu entry and its permission in `RecordListReads` (`SettingsCatalog.cs`); a test holds the
    two together. It also gets its columns and, where one is safe, its starting filters in `web/src/lists/recordLists.ts` and
    `ListSettings.cs`, `openList` in its route and `useRecordList` on its screen (3.11, "As built: PR 9b"). `/app` lands on the first screen of the menu the user can read (`landingEntry`), leaving out an entry
    marked `neverLanding` (Super's Installation notice). "Page not found" links there. Never hard-code a landing screen.
    A holder of `super.jurisdictions` with nowhere to land goes to the Super pages, as from the site's root
    (`homeBeforeLoad`, `layout/areas.ts`).
- **Session handling is the shell's**, not the screen's: an ended session (401 `unauthenticated`), a missing second
  factor (403 `mfa-required`), a password that must be changed first (403 `password-change-required`) and sign-outs in other tabs are handled in `web/src/auth/sessionEvents.ts` and
  `web/src/main.tsx`. A screen never redirects to sign-in itself. The header's "Sign out" lets the screen's unsaved-changes
  prompt ask first; once the session has ended sign-in shows without it, and when another user signs in `/app/` loads
  afresh without it, the page hidden first (`web/src/auth/session.ts`). A locked session (401 `session-locked`, roadmap 1.5)
  is never "signed out": the shell's lock screen (`layout/LockScreen.tsx`, PR 3b) covers the whole page, which keeps its
  state and unsaved work, and nothing is replayed; a read refused with it waits and is made again after the unlock
  (`retryQuery`). A screen does nothing of its own for it, and a new layer (a portal, a toast) is a child of the body
  so the cover hides it.
- **The password again before an administrator's change** (401 `reauthentication-required`, roadmap 1.5 PR 7b) is the
  client's and the shell's: `unwrap` waits, "Confirm it's you" (`layout/ReauthenticatePrompt.tsx`) asks, and the same
  request is sent again. A screen sees one slow request, or a `reauthentication-cancelled` problem that `ProblemMessage`
  shows as "Nothing was changed". A screen that sends changes without `unwrap` would show the refusal instead.
- **The active agency is the session's** (classic B0; `Documents/specs/classic-B0-active-agency.md`). The server keeps
  it on the session row and every `/api/v1` request states the agency the page loaded for (`X-Active-Agency`, set by
  `client.ts`); a request that disagrees is refused with 409 `agency-changed` and never replayed. The header shows the
  agency's name from `/auth/me`, or for a user of several agencies a select (`web/src/layout/AgencySwitcher.tsx`) that
  switches through `web/src/auth/activeAgency.ts` (`switchAgency`): confirm, `PUT /auth/active-agency`, clear the
  query cache, tell the other tabs (`agency-changed` on the session channel), load `/app/start`. It is disabled while the
  tab is editing. A tab that learns of a switch restarts if idle; if it is editing it keeps the work under a blocking
  notice (`web/src/layout/AgencyChangedNotice.tsx`): switch back, or discard. A query refused with `agency-changed`
  neither fails nor is re-sent: it keeps its data and waits (`retryQuery` in the query defaults), and is read anew after
  "Switch back"; so a query with `retry: false` still shows that refusal as its error. A screen never reads or chooses the
  agency itself, keeps nothing agency-specific in browser storage, and needs no agency in a query key (the cache is
  cleared whole). A link may name its agency (`?agency=<id>`): the shell asks before switching and takes it out of the
  address. A record's not-found page adds `OtherAgencyHint` (`web/src/layout/NotFoundScreen.tsx`).
- **"Editing" is a lock held or typed input** (`tabEditing()`, `activeAgency.ts`): a lock this tab edits under
  (`lockEvents`), or a form that reports unsaved input. Every form with typed input reports it: through
  `useUnsavedGuard` (`web/src/components/useUnsavedGuard.ts`) when it asks before leaving, or `useReportUnsaved` when it
  has no prompt (a dialog, a subform the parent's Submit waits for). `FormDialog` reports itself while open; a new
  dialog with typed fields calls `useReportUnsaved(true)` while shown. Never call `useBlocker` directly.
- **Agency settings** (`useAgencySettings()`, `web/src/api/agency.ts`, from `GET /api/v1/agency/settings`): time zone,
  clock, clock-change handling, lock timeouts, required incident fields, hotkeys. A screen that depends on them waits
  for them and shows the error if they cannot be read, never a guessed zone or timeout (`IncidentScreen`). A module that needs another
  setting adds it to `GetClientSettingsQuery` (`Modules.Records.Application/Configurations/Queries/GetClientSettings/`)
  with its code default, never to the screen. The shell, which a session in no agency also sees (a Super user, an agency
  deactivated), reads them only when the session works in one (`useAgencySettings({ enabled })`, `worksInAgency` in
  `web/src/layout/noAgency.ts`), since the server refuses the read otherwise or, to a jurisdiction administrator in no
  agency, answers with no agency's defaults; it shows the classic no-agency banner's message instead (`NoAgencyBanner`).

## Dates and times

The API writes UTC instants without a zone designator (`"2026-11-26T13:17:40.44"`): always read them with
`utcInstant` (`web/src/time/zonedTime.ts`), never `Date.parse` or `new Date(...)`, which would read them as the
browser's local time. Instants are shown and entered in the record's zone (`occurredOnTimeZoneId`, else the agency's) with
`web/src/time/zonedTime.ts`: `formatInstant` with the agency's 12- or 24-hour clock, `toLocalInput` for a
date-and-time field's value (`occurredOnValues` keeps which of a repeated hour a stored time is), `resolveLocal` plus the agency's `ambiguousLocalTime` and `nonexistentLocalTime` for what the
user typed (`incidentForm.ts`), and `toOffsetIso` for the API. `DateTimeField` names the zone beside the time by its short name ("CST", `zoneAbbreviationFor`), so no description says it; a note names a zone only when a stored time was recorded in another one.
A date and time is entered with `DateTimeField` (`FormDateTimeField` in a form), never a `datetime-local` input: the
time typed as 1430, 14:30 or 2:30p, Now on the field's zone, a half-entered value kept as typed (the frontend-shell
spec's "As built: `DateTimeField`").
A person's height is entered with `HeightField` (`FormHeightField` in a form), one box typed as 510, 5-10, 5'10" or
70, never feet and inches boxes of a screen's own (the frontend-shell spec's "As built: `HeightField`").
A field's note is `description` only when the user must see it while entering (an error, a refusal, a warning or
caution, the record's state, a short limit), in a few words; an explanation of what the field is for is `help`, shown
from the (i) beside the label (`InfoTip.tsx`) and read with the field; an example goes in the `placeholder` of a box
that is always editable, as does "blank means the next number" (the frontend-shell spec's "As built: `InfoTip`"). Code that focuses a field's first button
skips `[data-info-tip]`.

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
- Tables are React Aria grids with a label, `aria-sort` on sortable headers, and, when the list's own width has no room
  for its columns' widths, cards in which every value keeps a visible label and sorting has its own control
  (`DataTable.tsx`, roadmap 1.23 D16). A column declares `width` in rem where the default (title 12, badge or number 6,
  else 8) is wrong: a date and time 11.5; a column of buttons or of several lines is `wraps`, with the room its
  widest control needs (any other cell is one line cut with an ellipsis). A list of records never
  scrolls sideways and is never put in a scroll region; only a two-dimensional report table scrolls, in a
  `ScrollRegion` (D17). The pager is a labelled `nav` with a
  polite range (`Pager.tsx`).
- Dialogs are modal, labelled by their heading, trap focus and put focus on the safe choice (`ConfirmDialog.tsx`; its
  `announceBody` also reads out a body that is what the person agrees to). A new modal imports `ModalOverlay` from `layout/actionSlot.tsx` and takes its overlay, box and button row from
  `components/dialog.module.css` (or is a `FormDialog`): the box fits the viewport and scrolls, the button row (`.actions`,
  or a form's last child holding buttons) stays in view, and at 40 rem and below it is a sheet (roadmap 1.23 D13, R4).
- Colour is never the only signal: statuses and locks carry text (`StatusBadge.tsx`, `LockBadge.tsx`).
- Targets: every control, row and tab is at least `var(--touch-target)` or `var(--control-height)`, 44 px where a
  touch screen is present (48 px under Touch) and at least 24 px at a desk; the layout crawl's R2 checks it at every
  profile. A link that stands alone on its line (a record link in a fact list, "Show deleted reports") is a target too:
  give it the global `standaloneLink` class (`theme/global.css`, `--link-target`); breadcrumbs (`nav
  aria-label="Breadcrumb"`) and `summary` get it already. A link inside a sentence is exempt.
- `eslint-plugin-jsx-a11y` (strict) runs in `npm run lint`; a justified exception is disabled on its line with the
  reason (`ConfirmDialog.tsx`, `autoFocus`).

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
  role and accessible name, as a screen reader would (`web/e2e/incidents.spec.ts`). Visitors are supervisors unless you
  pass a role (`signInAsVisitor(page, 'Patrol officer')` or `'Records clerk'`); for a user the agency does not let do something, change the agency's setting as the admin (`signInAsAdmin`,
  `setAgencySetting`) and put it back afterwards (`web/e2e/lock-takeover.spec.ts`).
  Import `test` and `expect` from `./test`, not from `@playwright/test` (types such as `Page` still come from
  there): its fixture prints a failure report to the job log when a test fails (the comboboxes and their lists, the
  focus, scrolls, the last API calls with their answers, and the main region's accessibility tree), because the
  HTML report is only an artifact most readers cannot open. ESLint refuses the other import under `web/e2e`.
- **The axe crawl** (`scripts/demo-browser/a11y.js`) checks each `/app/` page at desktop and phone width in light and
  dark; add the new screens to its `/app/` entries.
- **The layout checks** (roadmap 1.23, `scripts/demo-browser/layout-checks.js`) ride the crawl: after axe, once per
  `/app/` page state, rules R1 to R5 (no sideways scroll or cut-off box, target size, field text, dialogs that fit, the
  share of the height taken by what is stuck) at five profiles: `desktop` 1280×800, and with a touch screen `laptop`
  1366×768, `tablet-landscape` 1024×768, `tablet-portrait` 768×1024 and `phone` 390×844, which also checks R1 at
  320×640. Locally `A11Y_VIEWPORTS` picks profiles and `A11Y_CHECKS=layout` skips axe. A finding not covered by
  `scripts/demo-browser/layout-baseline.json` (the debt list) fails the run, and so does an entry that covers nothing
  at a profile the run checked; the list may only shrink, so a new screen passes the rules or names, in a new entry,
  the 1.23 PR that clears it. `node --test scripts/demo-browser/*.test.js` tests the rules. Static rules (the three
  breakpoints, no `order` or reversed flex, browser storage, the viewport meta) are `web/src/theme/layoutRules.test.ts`.
  A screen's grids fall to fewer columns by the page's own room, `@container page (max-width: 52rem)`, never by the window's
  64 rem: the Recent panel can stand beside the page.
  Playwright's touch projects: `phone`, `tablet` and `laptop` run `layout.spec.ts`, `phone` and `tablet` the field
  tests (`field-*.spec.ts`), `laptop` the keyboard paths; a test that depends on the drawer keys on
  the viewport's width (52 rem and below), not on `isMobile`.
- CI: the `Front end` job (`.github/workflows/deploy.yml`) lints, typechecks, tests, audits and builds; the
  `Accessibility` workflow (`.github/workflows/a11y.yml`) runs the crawl (desktop and phone: axe and layout; `Layout`:
  the layout checks alone at the laptop and both tablets) and the e2e tests against a fresh local demo.

## Commands

```bash
cd web
npm ci
npm run dev          # Vite on :5173, proxying everything outside /app/ to the local demo on :8080
npm run lint && npm run typecheck && npm test && npm run build   # build writes Modules.Records.UI/wwwroot/app/
npx playwright test <spec> --trace off  # e2e, against scripts/run-local-demo.sh (E2E_BASE overrides the address)
```
