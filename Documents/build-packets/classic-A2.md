# Classic retirement PR A2: the location list and create pages, the case list and the name create page removed

**Spec:** [Retiring the classic Blazor pages](../classic-retirement-plan.md#group-a-removals-with-redirects-parity-exists), row A2; its [Attack notes](../classic-retirement-plan.md#attack-notes), findings 2, 3, 10, 11 and 12
**Base:** `e8af631` (9 December 2026)
**Risk, model, effort:** four pages' permission policies move onto redirects, and two React route guards are compared with the policies they replace: access control → Opus 5.5 `xhigh`
**Review:** up to three rounds (the `xhigh` list); at least one Opus 5.5 `xhigh` and one non-Opus round (Sonnet 5.5 `high`); `security-review`
**Size:** M
**Depends on:** classic A1 (A1a is enough: `ClassicRedirects` (by classic PR A1) and its tests). Classic B0a and B0b on `master`, as A1
**Collides with:** 1.12 PR 10 (it edits `Modules.Records.UI/Pages/Locations/LocationCreate.razor`, which this PR deletes: A2 first, and 1.12 PR 10 drops those lines); 1.12 PR 2 and PR 8, 1.13 PR 5 and 1.23 PR 8 (`web/src/features/locations/`); 1.14's search screens and 1.23 PR 8 (`web/src/features/names/`); `scripts/demo-browser/a11y.js` (1.23 PR 2, every React PR); `Modules.Records.UI/Shared/NavMenu.razor` (as A1)

Read the area map first: [audit and access](../area-maps/audit-access.md), the Review pack's "The server decides, not the page".

## Scope
- **`CaseDetails` is not in this PR.** It is not at parity (finding 2: exceptional clearance on close, the still-cleared warning) and goes with B17. `CaseScreen.tsx`'s "Open in the classic view" link stays until then.
- **Remove** `LocationList`, `LocationCreate`, `CaseList`, `NameCreate`. Before deleting each, read it against its React screen (`LocationListScreen`, `LocationNewScreen`, `CaseListScreen`, `NameCreateScreen`) and list in the PR what was compared: search fields, sort, paging, export, the hotkeys, the possible-match and search-before-create steps, the licence scan on `NameCreate`.
- **Rows added to `ClassicRedirects`:** `/locations` → `/app/locations` (a signed-in user; the page had no policy); `/locations/create` → `/app/locations/new` (`location.write`); `/cases` → `/app/cases` (`case.read` and `incident.read`; passes `queue`); `/names/create` → `/app/names/new` (`name.write`). `/locations/{n}` and `/names/{n}` get no row: their pages stay.
- **Two guards settled** (finding 12): a role with `location.write` and no `location.read` opens the classic create page and is turned away by `/app/locations/new`; `/cases` asked for `incident.read` as well as `case.read`, and `/app/cases` asks for `case.read` alone. For each, either the React guard is changed to match or the PR shows by a test that the requests decide the same way.
- **Every link and navigation** to a removed route in what stays goes to the React address, as in A1 (finding 3).

## Read first
- `Modules.Records.UI/Endpoints/ClassicRedirects.cs` (by classic PR A1) and `Modules.Records.UI.Tests/Api/ClassicRedirectTests.cs` (by classic PR A1): add rows and cases; do not change the mechanism.
- `web/src/features/names/routes.tsx:40-52` (`creatable`) with `web/src/features/names/guards.ts`: **the model** for a create route a role may open without reading the type; `web/src/features/locations/routes.tsx:40-46` (`readable`): the location create route's guard today.
- `web/src/features/cases/routes.tsx:14-36` (`readable`, `requireRead`): `/app/cases` against `/app/cases/by-incident/{n}`, which does ask for `incident.read`; `Modules.Records.UI/Pages/Cases/CaseList.razor:1-6` (`Permissions.IncidentRead`): the two policies.
- `Modules.Records.UI/Pages/Cases/CaseList.razor:488-494` (`QueueParam`) and `:578-584` (`TasksKey`) with `web/src/features/cases/listSearch.ts:9-20` (`tabKeys`): the `queue` values on both sides; the classic page reads them ignoring case, React does not.
- `Modules.Records.UI/Pages/Locations/LocationDetails.razor:630-680` (`/locations/create`, `PendingReleaseTarget`) and `:850-858` (`/locations`); `Modules.Records.UI/Pages/Names/NameDetails.razor:1178-1246` (`/names/create`, `PendingReleaseTarget`); `Modules.Records.UI/Pages/Names/NameList.razor:284` (`HandleShortcutNew`): navigations in code to routes this PR removes, in pages that stay: the New hotkey, the unsaved-changes prompt's bare `Nav.NavigateTo(target)`, the return after a delete. Each needs `forceLoad`, as A1 did for its three pages.

## Files
**Change**
- `Modules.Records.UI/Endpoints/ClassicRedirects.cs` (by classic PR A1): the four rows.
- `Modules.Records.UI/Pages/Locations/LocationDetails.razor`, `Modules.Records.UI/Pages/Names/NameDetails.razor`, `Modules.Records.UI/Pages/Names/NameList.razor`, `Modules.Records.UI/Pages/Cases/CaseDetails.razor`: the anchors and `NavigateTo` calls to `/locations`, `/locations/create`, `/names/create` and `/cases` (the ranges above; `forceLoad` for those in code).
- `Modules.Records.UI/Shared/NavMenu.razor:44-50` (`href="cases"`) and `:90-96` (`href="locations"`): plain anchors to `/app/…`.
- `web/src/features/locations/routes.tsx:40-46` (`readable`) and, if the guard changes, a `guards.ts` beside it; `web/src/features/cases/routes.tsx:17-23` (`readable`) if `/app/cases` is to ask for `incident.read`.
- `Modules.Records.UI.Tests/Authorization/PageRolesBaseline.tsv` and `Modules.Records.UI.Tests/Authorization/ClassicRedirectRolesBaseline.tsv` (by classic PR A1): the four routes' rows move; `Modules.Records.UI.Tests/Authorization/PageRefusalTests.cs:27-140` (`Pages.Cases.CaseList`): its `CaseList` cases move to the redirect tests, `CaseDetails` cases stay; `Modules.Records.UI.Tests/Authorization/RefusedRecordPageTests.cs:57-61` (`/cases`) and `Modules.Records.UI.Tests/Authorization/WithheldRecordPageTests.cs:16-23` (`CasesLink`): they load `/cases` and read the menu's `href="cases"`; `Modules.Records.UI.Tests/Lists/ListStaleLoadTests.cs` and `Modules.Records.UI.Tests/Accessibility/FormMarkupAccessibilityTests.cs`: the removed pages' cases.
- `scripts/demo-browser/a11y.js:66-90` (`DEFAULT_PAGES`): the rows `/cases`, `/locations`, `/locations/create`, `/names/create`; `scripts/demo-browser/smoke.js:1-15` (`routes`).
- `Documents/build-packets/1.12-pr10.md`: drop its `LocationCreate.razor` lines. `Documents/classic-retirement-plan.md`: strike row A2.

**Delete**
- The four pages, and what only they use (`grep -w` each): `Modules.Records.UI/Components/DriversLicenseScanPanel.razor` is hosted by `NameCreate` alone, so it and `Modules.Records.UI.Tests/Names/DriversLicenseScanPanelTests.cs` go if the React licence scan's tests cover what that test asserts (name them); `CreateLocationViewModel` only if `LocationSearchModal` does not use it.

## Owner rulings
- As A1: `Documents/rulings/process.md`, 9 December, about 17:30 UTC.

## Tests
- `ClassicRedirectTests`: the four rows, as A1's cases; `/cases?queue=tasks` keeps `queue`; `/cases` refused to a role that reads cases but not incidents, with its `Denied` row (the case `PageRefusalTests` has today for the page).
- The baseline role test over the moved rows.
- Vitest beside `web/src/features/locations/routes.tsx` and `web/src/features/cases/routes.tsx` for the two guards, modelled on the names guard's test; `Modules.Records.UI.Tests/Api/` cases showing what the requests answer a role with `location.write` and no `location.read`, and a role with `case.read` and no `incident.read` (does the case list carry an incident field to it?).
- `web/e2e/classic-redirects.spec.ts` (by classic PR A1): `/locations`, `/cases?queue=tasks`, `/names/create`; from a classic location and a classic name, the New hotkey and "Save & New" from the unsaved-changes prompt open the React form, and deleting a classic location lands on `/app/locations`.
- The crawl, `smoke.js` and `check-deploy.js` against `scripts/run-local-demo.sh --fresh`; `scripts/test-affected.py --full` once before pushing.

## Migration
None.

## Open for the owner
- **Users of several agencies** (Attack notes, question 1): answered, B0 first; as A1, this PR does not start before classic B0a and B0b are on `master`.
- **`CaseDetails`** (question 3). Recommended: port the exceptional clearance first (B17). This PR leaves the page either way.
