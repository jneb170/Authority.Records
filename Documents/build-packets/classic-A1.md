# Classic retirement PR A1: the redirect table, and the home, list and create pages of incidents, arrests and citations removed

**Spec:** [Retiring the classic Blazor pages](../classic-retirement-plan.md#group-a-removals-with-redirects-parity-exists), row A1; its [Attack notes](../classic-retirement-plan.md#attack-notes), findings 1, 3, 4, 6 to 10, 12, 14 and 17
**Base:** `e8af631` (9 December 2026)
**Risk, model, effort:** it moves seven pages' permission policies onto redirects, changes where every sign-in lands and what the audit trail records for a refused address: access control and audit → Opus 5.5 `xhigh`
**Review:** up to three rounds (the `xhigh` list); at least one Opus 5.5 `xhigh` and one non-Opus round (Sonnet 5.5 `high`); `security-review`
**Size:** M to L (see "Split")
**Depends on:** classic A0 on `master`. **Classic B0a and B0b on `master`** (a user of several agencies; the owner's ruling of 9 December, about 18:29 UTC, `Documents/rulings/process.md`)
**Collides with:** `scripts/demo-browser/a11y.js` (1.23 PR 2 edits around `DEFAULT_PAGES`; every React PR adds `/app/` rows below the ones this deletes); `web/src/layout/AppShell.tsx` (1.23 PR 3, 1.5 PR 3a and 3b: one at a time); `web/src/layout/AppShell.tsx` again (1.3R PR 5a, 1.5 PR 7a); `web/src/features/incidents/` and `web/src/features/arrests/` (1.23 PR 7, 1.10N's panels; web-citations PR 8 changes the same lines of `LinkedRecordsSections.tsx`); `Modules.Records.UI/Shared/NavMenu.razor` (1.14 PR 5, 1.17 PR 8, 1.3R PR 6: each must drop its NavMenu edit, as the plan's "Packets to rewrite" says); `Modules.Records.Application.Tests/Authorization/RequestRolesBaseline.tsv`

**A1a is built (#PRNUM); what follows is for A1b.** On `master`: `Modules.Records.UI/Endpoints/ClassicRedirects.cs` (the table and `LocationOf`; add the `/` row there), `Helpers/ClassicNavigation.cs` (`LeaveAfterRender`: a navigation in code to `/app/` from a page with a `NavigationLock`), `ClassicRedirectTests` and `ClassicRedirectRolesBaseline.tsv` (add `/`'s row, moved from `PageRolesBaseline.tsv`), `web/e2e/classic-redirects.spec.ts` (add the `/`, Super and Auditor cases). `Index.razor`'s anchors already point at `/app/`. Left for A1b: the `/` row (a Super user to `/super/jurisdictions`), the three React links to `/`, `Index`, `HomeService` and the home requests.

Read the area maps first: [audit and access](../area-maps/audit-access.md) ("Outside MediatR" and the Review pack's "Refusals are recorded") and [web layout](../area-maps/web-layout.md) ("Entry points").

## Scope
- **`ClassicRedirects`**: one table, one row per removed route, mapped as GET and HEAD endpoints beside `MapWebApp`. A row has the classic route template, the fixed `/app/…` target template, the permission policies the removed page carried, and the query parameters it passes on. Answer: 302, `Cache-Control: no-store`, `PathBase` kept, route values written as numbers (findings 6 and 8). No lookup, no MediatR request, no rule of its own.
- **Rows:** `/` → `/app/`; `/incidents` → `/app/incidents`; `/incidents/create` → `/app/incidents/new`; `/arrests` → `/app/arrests`; `/arrests/create` → `/app/arrests/new`; `/citations` → `/app/citations` (passes `issued`); `/citations/create` → `/app/citations/new`; `/incidents/{n:long}/arrests/create` and `/incidents/{n:long}/citations/create` → `/app/incidents/by-number/{n}`, or the plain create form for a caller without `incident.read` (finding 7). No row for a page that stays. Two rows choose their target from the principal alone, never from a record: the nested ones, and `/`, which sends a Super user to `/super/jurisdictions` as the classic layout does today (finding 9).
- **Policies stay on the rows** (finding 4): a signed-out visitor is challenged to the server sign-in page and returns through the redirect; a signed-in user the page would have refused is refused the same way, with the `Denied` row, the 404 or the "module switched off" answer `PageRefusalResultHandler` already gives an endpoint.
- **Remove** `Index`, `IncidentList`, `IncidentCreate`, `ArrestList`, `ArrestCreate`, `CitationList`, `CitationCreate`, and what only they use. Before deleting each, read it against its React screen once more (the plan's Risk "Gaps hidden by stale comments") and list in the PR what was compared.
- **Every link and navigation to a removed route** in what stays goes to the React address (finding 3: the New hotkey, the unsaved-changes prompt and the return after a delete), and the React links that would loop through `/` go (finding 9).
- **Two create guards settled** (finding 12): `/app/incidents/new` and `/app/arrests/new` ask for the read permission where the classic pages asked for write. Make them ask for write, as `/app/citations/new` does, or show by a test that no role loses the form.

## Read first
- `Modules.Records.UI/Endpoints/WebAppEndpoints.cs:43-56` (`MapWebApp`): **the model** for the endpoint class; `Modules.Records.UI/Program.cs:236-242` (`MapWebApp`, `MapRazorComponents`): where it is mapped.
- `Modules.Records.UI/Authorization/PageRefusalResultHandler.cs:24-76` (`HandleAsync`): what a refused endpoint gets; `Modules.Records.UI/Services/Audit/PageRefusalAuditRecorder.cs:145-189` (`RouteValuesOf`, `TargetOf`): the row names an endpoint by method and route template.
- `Modules.Records.UI/Routes.razor:1-22` (`NotFoundPage`): why a navigation in code to a removed route shows "not found" in place; `Modules.Records.UI/Shared/NavMenu.razor:279-322` (`OpenNewInterface`): **the model**, `NavigateTo("/app/", forceLoad: true)`.
- `Modules.Records.UI/Pages/Account/Login.cshtml.cs:60-93` (`OnPostAsync`) and `:163-176` (`DemoLandingUrl`): a sign-in without a return address lands on `~/`, which becomes the redirect.
- `web/src/features/arrests/routes.tsx:44-55` (`newSearch`) and `web/src/features/citations/routes.tsx:29-42` (`detailSearch`): the React create forms take the incident's id, not its number.
- `Modules.Records.UI/Shared/MainLayout.razor:243-250` (`OnLocationChanged`) and `:290-297` (`OnAfterRenderAsync`): a Super user is sent to `/super/jurisdictions` from any classic page outside `/super`.
- `web/src/features/citations/routes.tsx:34-42` (`citationWrite`): **the model** for a create route that asks for write; `web/src/features/incidents/routes.tsx:28-33` (`readable`) and `web/src/features/arrests/routes.tsx:48-55` (`readable`) are the two to change.
- `web/src/router.tsx:30-43` (`homeRoute`) and `web/src/layout/areas.ts:18-37` (`landingEntry`, `homeRedirect`): where `/app/` sends each role.

## Files
**Create**
- `Modules.Records.UI/Endpoints/ClassicRedirects.cs` (new): the table and `MapClassicRedirects`.
- `Modules.Records.UI.Tests/Api/ClassicRedirectTests.cs` (new), modelled on `Modules.Records.UI.Tests/Api/WebAppApiTests.cs:94-108` (`ClientRoutes_GetTheApp_NeverCached`) and `Modules.Records.UI.Tests/Api/PageRefusalAuditTests.cs:16-45` (`A_page_refused_by_its_policy_on_a_full_load_is_a_denied_row`).
- `Modules.Records.UI.Tests/Authorization/ClassicRedirectRolesBaseline.tsv` (new): the removed routes' rows, moved unchanged from `PageRolesBaseline.tsv`; copied to the output as that file is (`Modules.Records.UI.Tests/Modules.Records.UI.Tests.csproj:38` (`PageRolesBaseline.tsv`)).
- `web/e2e/classic-redirects.spec.ts` (new), modelled on `web/e2e/home.spec.ts`.

**Change**
- `Modules.Records.UI/Pages/Incidents/IncidentDetails.razor:1035-1092` (`RequestNewAsync`, `PendingReleaseTarget`), `Modules.Records.UI/Pages/Arrests/ArrestDetails.razor:1180-1238` (`RequestNewAsync`, `PendingReleaseTarget`), `Modules.Records.UI/Pages/Citations/CitationDetails.razor:1491-1548` (`RequestNewAsync`, `PendingReleaseTarget`): `/app/…/new`, and `forceLoad` on every `NavigateTo` there that can now carry an `/app/` address, the prompt's `Nav.NavigateTo(target)` included (one helper that decides `forceLoad` from the address is enough). The return after a delete: `Modules.Records.UI/Pages/Arrests/ArrestDetails.razor:1590-1598` (`IncidentReturnLinks`) and `Modules.Records.UI/Pages/Citations/CitationDetails.razor:1865-1873` (`IncidentReturnLinks`). `Modules.Records.UI/Pages/Incidents/IncidentDetails.razor:448-516` (`arrests/create`, `citations/create`): `/app/arrests/new?incident={id}` and `/app/citations/new?incident={id}`. The breadcrumb anchors to `/incidents`, `/arrests`, `/citations` in the three details pages.
- `Modules.Records.UI/Shared/NavMenu.razor:30-70` (`href="incidents"`, `href="arrests"`, `href="citations"`): plain anchors to `/app/…`; the brand link may keep `/`.
- `web/src/layout/AppShell.tsx:66-78` (`NavSectionList`): the "Classic view" section goes; `web/src/layout/NoScreensScreen.tsx` and `web/src/layout/NotFoundScreen.tsx:24-34` (`landing`): no link to `/`; the text points at the menu.
- `web/src/features/incidents/routes.tsx:28-33` (`readable`) and `web/src/features/arrests/routes.tsx:48-55` (`readable`): the create guards.
- `web/src/features/incidents/LinkedRecordsSections.tsx:218-226` (`citations/create`): the React create route. `web/src/features/arrests/ArrestCreateScreen.tsx:418-427` (`href="/arrests/create"`): the sentence goes (finding 14; confirm first that the classic dialog refuses that role too).
- `Modules.Records.UI.Tests/Authorization/PageRolesBaseline.tsv`, `Modules.Records.UI.Tests/Authorization/PageRefusalTests.cs:27-175` (`A_page_of_a_switched_off_module_says_so`), `Modules.Records.UI.Tests/Authorization/RefusedRecordPageTests.cs:27-45` (`/citations/create`), `:89-93` (`/citations`) and `:145-151` (`Sort by Arrests`), `Modules.Records.UI.Tests/Authorization/WithheldRecordPageTests.cs:78-82` (`/citations`), `Modules.Records.UI.Tests/Authorization/PageNotAuthorizedTests.cs`, `Modules.Records.UI.Tests/Account/PageRefusalAuditRecorderTests.cs`, `Modules.Records.UI.Tests/Lists/ListStaleLoadTests.cs`, `Modules.Records.UI.Tests/Accessibility/FormMarkupAccessibilityTests.cs`, `Modules.Records.UI.Tests/Navigation/NavMenuAuthorizationTests.cs`: the removed pages' cases, each moved or dropped with its reason in the PR.
- `scripts/demo-browser/a11y.js:66-78` (`DEFAULT_PAGES`) and `scripts/demo-browser/smoke.js:1-15` (`routes`): the removed routes' rows; check each has its `/app/` row. The two dialog rows on removed pages (`Add Charge`, `Assign Name`) move to a details page in Modify: the dialogs stay (finding 10).
- `ARCHITECTURE.md`, `CLAUDE.md` ("Other endpoints are only…"), the `run-demo` skill, `Documents/classic-retirement-plan.md` (strike row A1).

**Delete**
- The seven pages; `Modules.Records.UI/Services/HomeService.cs` and `Modules.Records.UI/Services/IHomeService.cs`; the components only they use (`grep -w` each: `ReviewQueuesSection` is used by `Index` alone); `GetDashboardCountsQuery`, `GetRecentActivityQuery`, `GetMapMarkersQuery` and `CountMapMarkersQuery` with their handlers, tests and baseline rows, if nothing else sends them (finding 10). `MarkerCoordinates` stays: the analytics map uses it.

## Owner rulings
- The redirect map is kept indefinitely; the home's counts, feed and map stay dropped; classic pages are frozen, and an edit a removal needs in a page that stays is part of the removal: `Documents/rulings/process.md`, 9 December, about 17:30 UTC.

## Tests
- `ClassicRedirectTests`: each row answers 302 to its target with `no-store`; a listed query parameter is passed on and any other is dropped (`?returnUrl=https://example.org`, `?issued=correction&x=1`); `//example.org` and an encoded slash never appear in a `Location`; a non-numeric record number is a 404, not a redirect; POST is not mapped; signed out is the sign-in challenge with the classic address as `returnUrl`, and no audit row; a role the page refused is refused, with one `Denied` row naming the route template and never the query; no redirect template is also a page's route (finding 8).
- A role test over `ClassicRedirectRolesBaseline.tsv`, as `Modules.Records.UI.Tests/Authorization/PagePermissionBaselineTests.cs:27-44` (`Every_page_admits_the_same_roles_as_the_baseline`) does for pages: who may follow a redirect is who could open the page.
- `web/e2e/classic-redirects.spec.ts`: a signed-in visitor opening `/incidents`, `/citations?issued=correction` and `/` lands on the React screen; a signed-out visit to `/arrests` signs in on the server page and lands on `/app/arrests`; from a classic incident, "+ Add Arrest", the New hotkey and "Save & New" from the unsaved-changes prompt open the React forms, and deleting a classic arrest that has no incident lands on `/app/arrests` (finding 3: a clicked link and each kind of navigation in code); a Super user signs in and lands on `/super/jurisdictions`, an Auditor lands in `/app/` and reaches `/admin/logs` from the menu (finding 9). If the React session refuses a Super user, say so in the PR.
- Vitest: the two create guards (a role with write and no read opens the form; one with neither gets "Page not found"), and `IncidentListScreen` hides the arrests sort and column from a role without `arrest.read`, the check `RefusedRecordPageTests` made on the classic list.
- `node scripts/demo-browser/check-deploy.js`, `node scripts/demo-browser/smoke.js` and the crawl against `scripts/run-local-demo.sh --fresh`. A green smoke run does not show a row was pruned (finding 17): read the list.
- `scripts/test-affected.py --full` once before pushing.

## Migration
None.

## Split
- ~~**A1a: `ClassicRedirects`, its tests and baseline, and the six list and create pages.** Opus 5.5 `xhigh`. M.~~ Built (#PRNUM): the table with the eight rows below `/`, the six pages and what only they used, every link and navigation to them in the pages that stay (the classic home's too, which A1b deletes), the two create guards, the React citation link and the arrest form's sentence. A1b adds the `/` row to the same table.
- **A1b: `Index`**: the `/` row, the three React links, the Super and Auditor landing, `HomeService` and the three home requests. Opus 5.5 `xhigh`. S to M. It changes where every sign-in lands, so it is worth its own review.

## Open for the owner
- **Users of several agencies** (Attack notes, question 1): answered, B0 first. Do not start before classic B0a and B0b are on `master`.
- **A refused React route writes no audit row** (question 2). Recommended: accept. This PR keeps the row for the classic addresses either way.
- **Nested create bookmarks land on the incident** (question 5). Recommended: yes; built so.
