# Area map: web layout

**Checked at `153d1c8ed996377e580dbe67deada1f2c055675e` (master, 9 December 2026).** Line numbers drift; member names do not: `grep -n '<member>' <file>` and read about 60 lines from there. Update the ranges here in the PR that moves a member by more than a screen. The checker reads `.ts`, `.tsx`, `.js` and `.yml` rows; the stylesheet rows were checked by hand.

## What it covers

The parts of the React app (`web/`, served at `/app/`) that every screen shares, and the checks that run on them: the frame and navigation, the route tree, the shared components, the design tokens and density, the record-lock banner, the axe crawl and the Playwright setup. Roadmap 1.23 (field-usable layout on tablets and phones) changes exactly these; specification `Documents/specs/1.23-field-usable-layout.md`, whose `## Progress` ticks PR 1 and PR 2 (the layout checks: nothing a user sees), so the shell itself is still as it was before the item. Conventions: the `frontend-conventions` skill (`.claude/skills/frontend-conventions/SKILL.md`) and its reference `references/forms-locks-shortcuts.md`; the reasons behind them: `Documents/specs/frontend-shell.md`. Not here: a feature folder's own screens (each has its specification, `Documents/specs/web-incidents.md` and its siblings), server data and the API client, sign-in and the session.

Flow: `web/src/main.tsx` → `router.tsx` → `signedInRoute` → `AppShell` → `AppFrame` (sidebar, header, `main`) → a feature's screen, built from `web/src/components/` and styled only with the tokens of `web/src/theme/tokens.css`.

## Key types

The frame, navigation and routes, under `web/src/`:

| File | Lines | Members | What it is |
|---|---|---|---|
| `layout/AppFrame.tsx` | 5-76 | `AppFrameProps` (5), `NavDrawer` (22), `useCloseNavDrawer` (25), `AppFrame` (27), `navOpen` (28) | Skip link, `nav` (the sidebar), header with the Menu button, banners, `main`. The drawer is the same `nav` shown by a class: **no focus move, no Escape, the page behind stays reachable**. |
| `layout/AppFrame.tsx` | 78-103 | `focusMain` (79), `NavSectionList` (96) | The skip link focuses `main`; a titled list of navigation links. |
| `layout/AppShell.tsx` | 24-134 | `AppShell` (24), `SignedInShell` (31), `inAgency` (51), `CommandPalette` (94) | The signed-in layout: fills the frame's `nav` and `header` (the agency through `AgencySwitcher`), the demo, no-agency and maintenance banners and the session's warnings; mounts the agency notice and the link prompt once; starts the idle lock (`auth/sessionLock.ts`, roadmap 1.5 PR 3a) and puts the lock screen beside the frame (PR 3b). For a session in no agency it reads neither the agency's settings nor its maintenance notice (`inAgency`), which the server refuses (403, classic B0 D10), or for a jurisdiction administrator answers with no agency's defaults. |
| `layout/noAgency.ts` | 12-30 | `superRole` (12), `worksInAgency` (15), `noAgencyMessage` (25) | A session in no agency (a Super user, an agency deactivated, a jurisdiction administrator with none active) and the classic layout's banner message for it (`MainLayout.razor`, `AgencyBannerMessage`), none to a Super user; shown by `layout/NoAgencyBanner.tsx`. |
| `layout/LockScreen.tsx` | 22-308 | `lockedTitle` (22), `LockScreen` (28), `UnlockForm` (111), `useHideOutside` (234), `keepShown` (269), `useLockedTitle` (282), `useReadAgainAfterUnlock` (301) | The idle lock's screen (roadmap 1.5 PR 3b, CJIS AC-11): a React Aria modal in a portal, `z-index` 100, over the whole viewport; while locked every other child of the body (the app, every other portal, one opening meanwhile) is `inert`, `aria-hidden` and hidden (`data-session-hidden`), and the title is the lock's; the unlock form (password, the code from 30 minutes, "Continue" for a demo session) and "Sign out". |
| `layout/SessionWarning.tsx` | 12-57 | `SessionWarning` (15) | Two live regions in the banner slot: two minutes before the lock, with "Stay signed in", and 15 and 5 minutes before the absolute limit. A warning's text does not change while shown. |
| `layout/AgencySwitcher.tsx` | 19-112 | `reasons` (19), `AgencySwitcher` (24), `AgencySelect` (36), `SwitchProblem` (97) | The header's agency (classic B0, D16): the name for one agency; for several a select labelled "Agency", a confirmation, disabled with the reason as its description while the tab is editing. |
| `layout/AgencyChangedNotice.tsx` | 36-205 | `AgencyChangedNotice` (41), `NoticeDialog` (47), `withoutAgencyParameter` (136), `AgencyLinkPrompt` (142) | The blocking notice for an editing tab whose session moved (D17: switch back, or discard), and the `?agency=` prompt (D21), which switches only on a click. |
| `layout/NotFoundScreen.tsx` | 15-66 | `NotFoundScreen` (15), `OtherAgencyHint` (46), `OtherAgencySentence` (50), `RootNotFoundScreen` (61) | "Page not found", and for a user of several agencies the sentence that the record may be in another (D20); record screens' own not-found pages add `OtherAgencyHint`. |
| `auth/activeAgency.ts` | 22-229 | `agenciesOf` (22), `tabEditing` (30), `useTabEditing` (46), `page` (51), `isAgencyChanged` (76), `isSessionLocked` (81), `retryQuery` (97), `readAfterUnlock` (110), `switchAgency` (138), `switchBack` (151), `discardAndContinue` (163), `followAgencyChange` (173) | The switch (request, cache, broadcast, load), "is this tab editing" (a lock it edits under, or a form reporting unsaved input), and the query retry rule that keeps a read refused for `agency-changed` or `session-locked` waiting rather than failing (read again after "Switch back" or the unlock). |
| `layout/AppShell.tsx` | 137-183 | `AppNavLink` (137), `Preferences` (154), `setDensity` (179) | A navigation link that closes the drawer; the Theme and Density selects, inside the navigation. Density offers Standard, Touch (`comfortable`), Compact. |
| `layout/navigation.tsx` | 46-243 | `NavEntry` (46), `navigation` (68), `isCurrentScreen` (220), `visibleNavigation` (228), `entryAllowed` (238) | Every menu entry with its permissions: `to` for a React route, `href` for a classic page. |
| `layout/CommandPalette.tsx` | 16-153 | `CommandPalette` (16), `ModalOverlay` (44), `PaletteBody` (55) | Ctrl+K and the header's "Go to…" button; a modal dialog whose overlay scrolls. Choices: `layout/commandPalette.ts` (`PaletteItem`, `byNumberTypes`). |
| `layout/shortcuts.ts` | 9-72 | `ShortcutAction` (9), `matchesBinding` (12), `leftToControl` (35), `useShortcuts` (43), `showBinding` (72) | The four hotkeys (New, Modify, Save, Release) from the agency's or the user's bindings. `layout/containHotkeys.ts` (`useContainHotkeys`) keeps them out of a subform. |
| `layout/focusHeading.ts` | 8-45 | `requestHeadingFocus` (8), `takePendingHeadingFocus` (19), `claimFocus` (30), `focusHeadingAfterNavigation` (43) | Focus goes to the page's `h1` after a navigation; a screen that focuses something itself claims it. Used by `layout/useFocusOnNavigate.ts`. |
| `routes/base.tsx` | 14-76 | `RouterContext` (14), `rootRoute` (18), `signInRoute` (32), `signedInRoute` (43) | Root, sign-in and the signed-in parent every area hangs from. |
| `router.tsx` | 45-84 | `routeTree` (45), `incidentRoutes` (49) | One line per area; 17 areas. |

Shared components, under `web/src/components/` (each with its `.module.css` beside it):

| File | Lines | Members | What it is |
|---|---|---|---|
| `DataTable.tsx` | 9-44 | `DataColumn` (9), `phone` (22), `TableSort` (27), `DataTableProps` (32), `rowHref` (39) | A column: header, cell, sort key, and how it shows in the phone card (`title`, `badge`, `detail`, `hidden`). **No width.** |
| `DataTable.tsx` | 46-145 | `DataTable` (46), `phoneSort` (67), `Table` (81), `Row` (121), `cellLabel` (133) | React Aria table; a "Sort by" select and a visible label per cell, both shown only by the stylesheet's 40 rem query. |
| `fields.tsx` | 22-124 | `FieldChrome` (22), `FieldLabel` (34), `TextFieldProps` (50), `autoComplete` (61), `TextField` (73) | Label, description, error; `type` is text, search, date, datetime-local, email or password. **No `inputMode`, `enterKeyHint`, `autoCapitalize`.** |
| `fields.tsx` | 126-237 | `SelectFieldProps` (126), `SelectField` (135), `CheckboxFieldProps` (181), `CheckboxField` (202) | React Aria select (with its hidden native select, clipped to 1 px) and checkbox. |
| `form.tsx` | 19-153 | `fieldId` (19), `applyServerErrors` (26), `ErrorSummary` (59), `focusTarget` (101), `FormTextField` (124), `Form` (147) | Server errors onto fields; the summary that links to each field and focuses it. |
| `Button.tsx` | 5-23 | `ButtonVariant` (5), `ButtonProps` (7), `Button` (14) | The one button. Height from `--control-height`. |
| `PageHeader.tsx` | 7-43 | `PageHeaderProps` (7), `eyebrow` (10), `PageHeader` (23) | The one `h1`, the breadcrumb above it (`eyebrow`), actions. |
| `Pager.tsx` | 6-47 | `pageSizes` (6), `PagerProps` (8), `Pager` (19) | Previous, next, rows per page, a polite range. |
| `Tabs.tsx` | 9-67 | `TabItem` (9), `TabsProps` (21), `Tabs` (30) | A tab list over one panel; wraps. |
| `ConfirmDialog.tsx` | 6-52 | `ConfirmDialogProps` (6), `ConfirmDialog` (21), `ModalOverlay` (31) | Modal confirm; `ReturnReviewDialog.tsx`, `NewLocationDialog.tsx` and the arrests' `NewNameDialog.tsx` use its stylesheet. `FormDialog.tsx` (`FormDialog`) has its own, and the lock dialogs (`locks/TakeOverDialog.tsx`, `locks/AmendmentReasonDialog.tsx`) a third. **None has a maximum height or a scrolling body.** |
| `useUnsavedGuard.ts` | 10-87 | `unsavedChanges` (18), `useReportUnsaved` (47), `useUnsavedGuard` (72) | Every form with typed input reports it (classic B0, D17); `useUnsavedGuard` also asks before leaving (TanStack Router's `useBlocker`, which no screen calls directly). `FormDialog` reports itself while open. |
| `SearchComboBox.tsx` | 15-143 | `SearchComboBoxProps` (15), `SearchComboBox` (51) | Search-as-you-type picker; under `LocationPicker.tsx`, `ChargePicker.tsx`. `NewLocationDialog.tsx` (`NewLocationDialog`) is the picker's create dialog. |
| `StatusMessage.tsx` | 5-52 | `StatusKind` (5), `StatusMessageProps` (7), `StatusMessage` (21) | Alert or status, dismissible. |
| `NarrativesSection.tsx` | 153-271 | `NarrativesSectionProps` (153), `NarrativesSection` (169) | The narratives of a report, arrest or citation: the largest shared component (1,065 lines), with its own editors and guard. |

Locks, theme and the reference screen, under `web/src/`:

| File | Lines | Members | What it is |
|---|---|---|---|
| `locks/LockBanner.tsx` | 15-235 | `LockBannerProps` (15), `LockBanner` (73), `banner` (221), `actions` (229) | The lock state above the form. Edit mode is a `role="group"` named "Editing": the clock, Release, Save. **In the page flow, before the form, not sticky.** |
| `locks/LockBanner.tsx` | 355-420 | `bar` (361), `TakenOverNotice` (394) | Read mode: who holds the lock, Modify. |
| `locks/useRecordLock.ts` | 21-146 | `LockRoutes` (21), `LockMode` (46), `RecordLockState` (51), `isTransient` (105), `isRefusal` (114), `useRecordLock` (146) | Acquire, renew, release, lapse; a request that cannot reach the server, or is answered `session-locked` (roadmap 1.5 PR 3b), leaves edit mode as it is. |
| `theme/preferences.ts` | 5-71 | `ThemeChoice` (5), `DensityChoice` (6), `direction` (9), `applyPreferences` (37), `setDensity` (56), `usePreferences` (67) | Theme and density in `localStorage`, written to `data-theme` and `data-density` on the root; Standard removes `data-density`. |
| `theme/tokens.test.ts` | 6-109 | `block` (9), `luminance` (21), `contrast` (30) | Reads the token file and checks contrast pairs. **Checks no size.** |
| `features/incidents/IncidentScreen.tsx` | 118-142 | `IncidentScreen` (118), `IncidentEditor` (140) | The reference screen. |
| `features/incidents/IncidentScreen.tsx` | 413-617 | `useShortcuts` (413), `LockBanner` (539), `ErrorSummary` (594), `layout` (602), `Form` (604) | Hotkeys offered by state; banner, summary, then a two-column layout: the form's sections and an aside. |
| `features/incidents/IncidentScreen.tsx` | 605-877 | `card` (605), `cardTitle` (606), `anchorTarget` (703), `aside` (866) | Thirteen `h2` sections as cards; some headings take focus (`tabIndex={-1}`) for the readiness links. No section navigation. |

Stylesheets (ranges by hand):

| File | Lines | What it holds |
|---|---|---|
| `web/src/theme/tokens.css` | 18-45 | The root tokens: spacing, type sizes, `--sidebar-width` 15 rem, `--header-height` 3.5 rem, `--touch-target` 2.75 rem, `--control-height` 2.5 rem, `--row-height` 3 rem. |
| `web/src/theme/tokens.css` | 49-78 | The Night shift direction (the one shipped): `--body-size` 0.875 rem, `--control-height` 2.25 rem, `--row-height` 2.5 rem. Its colours: 80-169. |
| `web/src/theme/tokens.css` | 419-432 | Density: `comfortable` sets control, row and target to 3 rem; `compact` to 2 rem, 2.25 rem and 2 rem. After the directions, so it wins. |
| `web/src/theme/global.css` | 1-94 | Base element styles, the focus ring (58), `.sr-only` (75), reduced motion (87). No scroll padding. |
| `web/src/layout/AppFrame.module.css` | 1-35, 123-145, 238-287 | The grid, the sticky sidebar and header, the Menu button, `main`; the 52 rem query that turns the sidebar into the drawer (246). |
| `web/src/components/DataTable.module.css` | 1-7, 79-87, 102-171 | The wrapper (`overflow: hidden`, 6), a cell at `--row-height`, and the 40 rem query that makes rows cards (102). |
| `web/src/components/fields.module.css` | 22-31, 130-137 | A control: `--control-height`, type at `--body-size` (30). The checkbox: `--touch-target` (134). |
| `web/src/components/Button.module.css` | 1-8 | `min-height: var(--control-height)`, `min-width: var(--touch-target)`. |
| `web/src/components/ConfirmDialog.module.css` | 1-26 | A fixed overlay, a 28 rem modal, the dialog box. |
| `web/src/locks/LockBanner.module.css` | 1-62 | Banner and bar; at 40 rem the actions take the full width and the key hints hide (50). |

Media queries in `web/src` use three widths: 40 rem (640 px), 52 rem (832 px), 64 rem (1,024 px); the feature stylesheets use 40 and 64, and three of them 40.01 rem as the other side of 40. Nothing names them. Thirteen files open a modal (`ModalOverlay`): the six shared dialogs, `layout/CommandPalette.tsx`, `layout/WhatsNewPanel.tsx`, `layout/AgencyChangedNotice.tsx`, and four in feature folders (`NewNameDialog.tsx`, `LifecycleBar.tsx`, two `HistoryActions.tsx`). Four files use browser storage, none for a record: `theme/preferences.ts`, `layout/releaseNotes.ts`, `layout/maintenanceNotice.ts` and `web/src/main.tsx`.

## Entry points

- **Routes.** `web/src/router.tsx:44-68` (`routeTree`): each area's `routes.tsx` under `web/src/features/`: incidents, locations, names, arrests, citations, property, vehicles, agencies, hotkeys, narrative-templates, cases, protection-orders, warrants, nibrs, reports (with `builder` and `public`), analytics, release, admin, users (classic B1b); plus home and sign-in from `web/src/routes/base.tsx`. A screen is added by the checklist in the `frontend-conventions` skill.
- **The axe crawl**, `scripts/demo-browser/a11y.js`: `ALL_VIEWPORTS` (48: the profiles of `layout-checks.js`) and `VIEWPORTS` (57, from `A11Y_VIEWPORTS`), `runs` (from `A11Y_CHECKS`); `DEFAULT_PAGES` (89-279), the classic pages first, then the `/app/` entries (128-278), each a route with optional `clicks`, `waitFor` and `as`; the drivers `showLockScreen` (377), `gotoReady` (394), `enterModify` (458), `releaseReactLock` (501), `crawlTakeOver` (514); `runAxe` (545), `recordLayout` (574, the layout rules once per `/app/` state, and R1 at the 320 px floor after the phone's), `recordState` and `recordAxe` (615); the loop over profiles and users (631); the baseline match, the stale list and the layout classification (705-734); the exit code (768). The browser comes from `scripts/demo-browser/lib.js:30-77` (`start`, `newContext`): a viewport and `hasTouch`. The axe baseline file beside it is empty.
- **The layout checks** (1.23 PR 2), `scripts/demo-browser/layout-checks.js`: `PROFILES` and `FLOOR` (the five profiles and 320×640, D1), `rulesAt`, `parseBaseline` (the debt list's refusals), `classify` (uncovered findings and stale entries, per profile), `measureInPage` (R1 to R5, run in the page). The debt list: `scripts/demo-browser/layout-baseline.json`; tests: `scripts/demo-browser/layout-checks.test.js` (`node --test scripts/demo-browser/*.test.js`). Static rules: `web/src/theme/layoutRules.test.ts`.
- **Playwright**, `web/playwright.config.ts:21-35` (`projects`): `desktop` runs every file of `web/e2e/`; `phone` (Pixel 7), `tablet` (768×1024, touch) and `laptop` (1366×768, touch) run `layout.spec.ts` only. Helpers: `web/e2e/helpers.ts:11-343` (`signInAsVisitor`, `watchForErrors`, `openFreeIncident`, `pressModify`, `signInAsAdmin`, `superAccount`, `signInAsSuper`, `twoStepCodeOf`, `signInWithPassword`, `setAgencySetting`, `focusInView`, `createUserOnUsersScreen`: a user opened on the React Users screen, its temporary password returned); the fixture that prints a failure report: `web/e2e/test.ts:118-171` (`test`).
- **CI**, `.github/workflows/a11y.yml`: `publish` (183) builds the app once; `a11y` (318-397) is a matrix over `viewport: [desktop, phone]` that runs the crawl (axe and layout) with `A11Y_VIEWPORTS`; `layout` (401-480, the `Layout` job) tests the layout checks with `node --test` and runs the crawl with `A11Y_CHECKS=layout` at the laptop and both tablets; `e2e` (483-574) runs `npx playwright test`, then restarts the app with `--test-clock` and runs `session-lock.spec.ts` alone; `crawl` (575-593) is the required check and fails unless `publish`, `a11y`, `layout` and `e2e` succeeded. A draft PR runs only `changes` (61). `.github/workflows/deploy.yml:505-545` (`front-end`): lint, typecheck, Vitest, audit, build.
- **Locally:** `scripts/run-local-demo.sh --fresh`, then `node scripts/demo-browser/a11y.js` (a route as an argument checks one page) and, in `web/`, `npx playwright test --trace off`; `npm run lint && npm run typecheck && npm test && npm run build`.

## Tests

- Vitest beside the code, under `web/src/`: `components/shell.test.tsx` (`StatusMessage`, `DataTable`, `Pager`, server validation errors, `ErrorSummary`, with axe), `components/components.test.tsx`, `components/fields.test.tsx`, `components/SearchComboBox.test.tsx`, `locks/LockBanner.test.tsx`, `locks/AmendmentReasonDialog.test.tsx`, `locks/useRecordLock.test.ts`, `layout/AppShell.test.tsx` (with a session in no agency: no agency read, the banner), `layout/noAgency.test.tsx`, `layout/AgencySwitcher.test.tsx` (the header's agency, the `?agency=` prompt, the not-found sentence), `layout/AgencyChangedNotice.test.tsx` (an idle tab restarts, an editing one keeps its work), `layout/LockScreen.test.tsx` (the cover hides the page and an open dialog, the title, the unlock form, unsaved text kept), `layout/SessionWarning.test.tsx`, `auth/sessionLock.test.ts`, `components/useUnsavedGuard.test.tsx`, `layout/commandPalette.test.ts`, `layout/shortcuts.test.ts`, `layout/useFocusOnNavigate.test.tsx`, `theme/tokens.test.ts`, `theme/layoutRules.test.ts`. The density preference and the dialogs' own layout have no test.
- Playwright: `web/e2e/layout.spec.ts` (skip link, landmarks, focus; the drawer on a phone; headers; one agency: no selector), `web/e2e/command-palette.spec.ts`, `web/e2e/incidents.spec.ts` (the editor by keyboard), `web/e2e/lock-takeover.spec.ts`, `web/e2e/session-lock.spec.ts` (the lock screen on a Development host with the test clock; skipped elsewhere).
- The crawl: axe on every `/app/` page state at desktop and phone in two themes, the lock screen over a form included (`lockScreen`: the page's status read is answered as locked, `showLockScreen`).
- The layout checks (1.23 PR 2): the crawl measures R1 to R5 (overflow, target size, field text, dialogs, what is stuck) at five profiles against `scripts/demo-browser/layout-baseline.json`; `scripts/demo-browser/layout-checks.test.js` tests the rules on small pages; `web/src/theme/layoutRules.test.ts` the breakpoints, reordering, browser storage and the viewport meta. Playwright's `tablet` and `laptop` projects run `layout.spec.ts`.

## Shared files

See "Shared files" and "Order between items" in `Documents/build-packets/README.md`.

- **Every React PR of every item** adds entries to `scripts/demo-browser/a11y.js` (the `/app/` list) and lines to `web/src/router.tsx` and `web/src/layout/navigation.tsx`. 1.23 PR 2 left the list where it is for that reason, but for `/app/reports/public`, which it moved after the two Prepare entries so the outputs list holds rows in every job.
- **Within 1.23**: `a11y.js` (PRs 2, 9), `web/playwright.config.ts` (2), `.github/workflows/a11y.yml` (2); `tokens.css`, `preferences.ts`, `fields.tsx` (3); `AppFrame.tsx` and its stylesheet (4, 6); the dialogs (4); `DataTable.tsx` (5); `LockBanner.tsx`, `CommandPalette.tsx`, `IncidentScreen.tsx` (6); the feature folders (7 to 9). PRs 3 to 6 change files every screen imports: one at a time.
- **Other items' React screens** (1.11, 1.12 PRs 8 and 9, 1.13 PR 5, 1.14, 1.17, the citation screens) meet 1.23 in the feature folders and in the shared components they copy from.

What the 1.23 packets add (`Documents/build-packets/1.23-*.md`; PR 2's is built and deleted):

- **PR 2** (built): four touch profiles beside the desktop one; layout rules R1 to R5 run by the crawl after axe, with a debt list that may only shrink; a `Layout` job; `tablet` and `laptop` Playwright projects; static tests.
- **PR 3**: an Automatic density that follows `any-pointer: coarse`; 44 px controls and 16 px field text there; standalone links at least 24 px; keyboard attributes on `TextField`.
- **PR 4**: the drawer as a modal with its own Close button; every modal fits the viewport and is a sheet on a phone; scroll padding under the header.
- **PR 5**: `DataTable` chooses table or cards from its own width and its columns' widths; a scroll region for two-dimensional report tables.
- **PR 6**: an action slot at the end of `main`, stuck to the bottom; the lock banner's edit group, lapse warning and notices in it; a Sections menu, and sections in the command palette.
- **PRs 7 to 9**: each feature folder brought under the rules, with three field tests on a tablet and a phone.

## Review pack

For a diff under `web/`, `scripts/demo-browser/` or the accessibility workflow. Items marked (1.23 PR n) are not enforced until that PR; until then the reviewer checks them by reading.

- [ ] **Tokens only.** A stylesheet uses `var(--…)` for every colour, size and space; no raw value, no inline style but a computed one. A new colour pair is in `tokens.test.ts`.
- [ ] **Three breakpoints.** A media query uses 40, 52 or 64 rem and no other width (static test: `web/src/theme/layoutRules.test.ts`). A component that depends on its own room measures itself or uses a container query, not the viewport.
- [ ] **Nothing scrolls sideways or is cut off** at 1366, 1024, 768, 390 and 320 px (R1; the crawl, `layout-checks.js`). `overflow: hidden` on a box whose content can be wider than it is the bug `DataTable`'s wrapper has today.
- [ ] **A list of records is a `DataTable`**, never a table in a scroll region; a scroll region is only for a two-dimensional report table and is labelled and focusable (1.23 PR 5).
- [ ] **Targets.** A control takes `--control-height` or `--touch-target`, never a fixed height; a link that stands alone is at least 24 px, and 44 px where a touch screen is present (R2, checked by the crawl; the sizes: 1.23 PR 3).
- [ ] **Field text** comes from the control font token, 16 px where a touch screen is present (R3: 1.23 PR 3). A new field says what it holds to the on-screen keyboard (1.23 PR 3).
- [ ] **Controls are the wrappers** in `web/src/components/`: no bare `input` or `button` in a screen.
- [ ] **A dialog fits the viewport**, scrolls its body and keeps its buttons in view (R4: 1.23 PR 4). It is modal, labelled, and puts focus on the safe choice: `components/shell.test.tsx`.
- [ ] **Save is in view while editing**, after the form in the tab order, with the lock's lapse warning beside it (1.23 PR 6), and does what the banner's button did. A form inside a dialog keeps its buttons in the dialog. Nothing stuck covers the focused control (R6), and what is stuck takes at most a quarter of the height (R5).
- [ ] **Keyboard paths kept.** The four hotkeys through `useShortcuts`, offered only for what the screen allows; a subform contains them (`useContainHotkeys`); Escape in a picker or dialog is left to it (`leftToControl`): `layout/shortcuts.test.ts`, `web/e2e/incidents.spec.ts`. No `order` or reversed flex direction, so tab order is reading order (static test: `web/src/theme/layoutRules.test.ts`).
- [ ] **Focus after navigation** goes to the `h1`; a screen that focuses something itself uses `claimFocus`: `web/e2e/layout.spec.ts`.
- [ ] **What a width hides is reachable another way at that width.** Hiding a control is never how a permission is applied: the server refuses, and the screen handles the 403.
- [ ] **Nothing only on hover**, and no value only in a `title`.
- [ ] **Online only.** No service worker, no manifest, and no browser storage beyond the four files that use it today (static test: `web/src/theme/layoutRules.test.ts`). Roadmap decision D1 and item 3.10 are not this area's to decide.
- [ ] **No polling while idle**, and no timer that keeps a session alive.
- [ ] **The lock screen covers everything** (roadmap 1.5 PR 3b, CJIS AC-11). A new layer (a portal, a toast, the action slot) is a child of the body or inside `#root`, so `useHideOutside` hides it, and the cover's `z-index` (100) stays the highest; the cover keeps `data-react-aria-top-layer`, so a modal that opens while locked cannot make it inert, and the router's first blocker (`lockedNavigationBlocker`, `main.tsx`) keeps the app from navigating behind it; a 401 `session-locked` never signs out, and a read refused with it waits for the unlock: `layout/LockScreen.test.tsx`, `auth/sessionLock.test.ts`, `web/e2e/session-lock.spec.ts`.
- [ ] **Editing is reported, and the agency is the session's** (classic B0). A form with typed input reports it through `useUnsavedGuard` or `useReportUnsaved` (a dialog with typed fields while it is shown), never a bare `useBlocker` (lint: `no-restricted-imports` in `web/eslint.config.js`), so a switch in another tab shows the notice rather than restarting over it: `layout/AgencyChangedNotice.test.tsx`. Hotkeys never act behind an alert dialog (`leftToControl`): `layout/AgencySwitcher.test.tsx`. A screen never chooses or stores the agency, keys no query by it, and keeps nothing agency-specific in browser storage (D18); the switch goes only through `auth/activeAgency.ts`: `layout/AgencySwitcher.test.tsx`.
- [ ] **A new screen is in the crawl** (its list, a record, the record in Modify, its dialogs), and passes the layout rules at every profile or enters the debt list with the 1.23 PR that clears it.
- [ ] **The debt list only shrinks**: a PR deletes or narrows entries and adds none for a screen that existed before it (`layout-checks.js` fails an entry that covers nothing).
- [ ] **A workflow change** follows the `production-operations` skill's runbook, and the required check `Accessibility crawl` still fails when any job it needs fails.
