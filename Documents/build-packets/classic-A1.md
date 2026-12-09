# Classic retirement PR A1: the redirect table, and the home, list and create pages of incidents, arrests and citations removed

**Spec:** [Retiring the classic Blazor pages](../classic-retirement-plan.md#group-a-removals-with-redirects-parity-exists), row A1; its [Attack notes](../classic-retirement-plan.md#attack-notes), findings 1, 3, 4, 6 to 10, 14 and 17
**Base:** `e8af631` (9 December 2026)
**Risk, model, effort:** it moves seven pages' permission policies onto redirects, changes where every sign-in lands and what the audit trail records for a refused address: access control and audit → Opus 5.5 `xhigh`
**Review:** up to three rounds (the `xhigh` list); at least one Opus 5.5 `xhigh` and one non-Opus round (Sonnet 5.5 `high`); `security-review`
**Size:** M to L (see "Split")
**Depends on:** classic A0 on `master`. **Owner question 1 of the Attack notes** (a user of several agencies): B0 on `master`, or the owner's ruling that A1 may go first
**Collides with:** `scripts/demo-browser/a11y.js` (1.23 PR 2 edits around `DEFAULT_PAGES`; every React PR adds `/app/` rows below the ones this deletes); `web/src/layout/AppShell.tsx` (1.23 PR 3, 1.5 PR 3a and 3b: one at a time); `web/src/features/incidents/` and `web/src/features/arrests/` (1.23 PR 7, 1.10N's panels); `Modules.Records.UI/Shared/NavMenu.razor` (1.11 PR 9, 1.14 PR 5, 1.17 PR 8, 1.3R PR 6: each must drop its NavMenu edit, as the plan's "Packets to rewrite" says); `Modules.Records.Application.Tests/Authorization/RequestRolesBaseline.tsv`

Read the area maps first: [audit and access](../area-maps/audit-access.md) ("Outside MediatR" and the Review pack's "Refusals are recorded") and [web layout](../area-maps/web-layout.md) ("Entry points").

## Scope
- **`ClassicRedirects`**: one table, one row per removed route, mapped as GET and HEAD endpoints beside `MapWebApp`. A row has the classic route template, the fixed `/app/…` target template, the permission policies the removed page carried, and the query parameters it passes on. Answer: 302, `Cache-Control: no-store`, `PathBase` kept, route values written as numbers (findings 6 and 8). No lookup, no MediatR request, no rule of its own.
- **Rows:** `/` → `/app/`; `/incidents` → `/app/incidents`; `/incidents/create` → `/app/incidents/new`; `/arrests` → `/app/arrests`; `/arrests/create` → `/app/arrests/new`; `/citations` → `/app/citations` (passes `issued`); `/citations/create` → `/app/citations/new`; `/incidents/{n:long}/arrests/create` and `/incidents/{n:long}/citations/create` → `/app/incidents/by-number/{n}` (finding 7). No row for a page that stays.
- **Policies stay on the rows** (finding 4): a signed-out visitor is challenged to the server sign-in page and returns through the redirect; a signed-in user the page would have refused is refused the same way, with the `Denied` row, the 404 or the "module switched off" answer `PageRefusalResultHandler` already gives an endpoint.
- **Remove** `Index`, `IncidentList`, `IncidentCreate`, `ArrestList`, `ArrestCreate`, `CitationList`, `CitationCreate`, and what only they use. Before deleting each, read it against its React screen once more (the plan's Risk "Gaps hidden by stale comments") and list in the PR what was compared.
- **Every link and navigation to a removed route** in what stays goes to the React address (finding 3), and the React links that would loop through `/` go (finding 9).

## Read first
- `Modules.Records.UI/Endpoints/WebAppEndpoints.cs:43-56` (`MapWebApp`): **the model** for the endpoint class; `Modules.Records.UI/Program.cs:236-242` (`MapWebApp`, `MapRazorComponents`): where it is mapped.
- `Modules.Records.UI/Authorization/PageRefusalResultHandler.cs:24-76` (`HandleAsync`): what a refused endpoint gets; `Modules.Records.UI/Services/Audit/PageRefusalAuditRecorder.cs:145-189` (`RouteValuesOf`, `TargetOf`): the row names an endpoint by method and route template.
- `Modules.Records.UI/Routes.razor:1-22` (`NotFoundPage`): why a navigation in code to a removed route shows "not found" in place; `Modules.Records.UI/Shared/NavMenu.razor:279-322` (`OpenNewInterface`): **the model**, `NavigateTo("/app/", forceLoad: true)`.
- `Modules.Records.UI/Pages/Account/Login.cshtml.cs:60-93` (`OnPostAsync`) and `:163-176` (`DemoLandingUrl`): a sign-in without a return address lands on `~/`, which becomes the redirect.
- `web/src/features/arrests/routes.tsx:44-55` (`newSearch`) and `web/src/features/citations/routes.tsx:29-42` (`detailSearch`): the React create forms take the incident's id, not its number.
- `web/src/router.tsx:30-43` (`homeRoute`) and `web/src/layout/areas.ts:18-37` (`landingEntry`, `homeRedirect`): where `/app/` sends each role.

## Files
**Create**
- `Modules.Records.UI/Endpoints/ClassicRedirects.cs` (new): the table and `MapClassicRedirects`.
- `Modules.Records.UI.Tests/Api/ClassicRedirectTests.cs` (new), modelled on `Modules.Records.UI.Tests/Api/WebAppApiTests.cs:94-108` (`ClientRoutes_GetTheApp_NeverCached`) and `Modules.Records.UI.Tests/Api/PageRefusalAuditTests.cs:16-45` (`A_page_refused_by_its_policy_on_a_full_load_is_a_denied_row`).
- `Modules.Records.UI.Tests/Authorization/ClassicRedirectRolesBaseline.tsv` (new): the removed routes' rows, moved unchanged from `PageRolesBaseline.tsv`.
- `web/e2e/classic-redirects.spec.ts` (new), modelled on `web/e2e/home.spec.ts`.

**Change**
- `Modules.Records.UI/Pages/Incidents/IncidentDetails.razor:1035-1056` (`RequestNewAsync`), `Modules.Records.UI/Pages/Arrests/ArrestDetails.razor:1180-1215` (`RequestNewAsync`, `_pendingNewRecord`), `Modules.Records.UI/Pages/Citations/CitationDetails.razor:1491-1525` (`RequestNewAsync`, `_pendingNewRecord`): `forceLoad` to `/app/…/new`. `Modules.Records.UI/Pages/Incidents/IncidentDetails.razor:448-516` (`arrests/create`, `citations/create`): `/app/arrests/new?incident={id}` and `/app/citations/new?incident={id}`. The breadcrumb anchors to `/incidents`, `/arrests`, `/citations` in the three details pages.
- `Modules.Records.UI/Shared/NavMenu.razor:30-70` (`href="incidents"`, `href="arrests"`, `href="citations"`): plain anchors to `/app/…`; the brand link may keep `/`.
- `web/src/layout/AppShell.tsx:66-78` (`NavSectionList`): the "Classic view" section goes; `web/src/layout/NoScreensScreen.tsx` and `web/src/layout/NotFoundScreen.tsx:24-34` (`landing`): no link to `/`; the text points at the menu.
- `web/src/features/incidents/LinkedRecordsSections.tsx:218-226` (`citations/create`): the React create route. `web/src/features/arrests/ArrestCreateScreen.tsx:418-427` (`the classic page`): the sentence goes (finding 14; confirm first that the classic dialog refuses that role too).
- `Modules.Records.UI.Tests/Authorization/PageRolesBaseline.tsv`, `Modules.Records.UI.Tests/Authorization/PageRefusalTests.cs:27-100` (`A_page_of_a_switched_off_module_says_so`), `Modules.Records.UI.Tests/Authorization/PageNotAuthorizedTests.cs`, `Modules.Records.UI.Tests/Account/PageRefusalAuditRecorderTests.cs`, `Modules.Records.UI.Tests/Lists/ListStaleLoadTests.cs`, `Modules.Records.UI.Tests/Accessibility/FormMarkupAccessibilityTests.cs`, `Modules.Records.UI.Tests/Navigation/NavMenuAuthorizationTests.cs`: the removed pages' cases, each moved or dropped with its reason in the PR.
- `scripts/demo-browser/a11y.js:66-78` (`DEFAULT_PAGES`) and `scripts/demo-browser/smoke.js:1-15` (`routes`): the removed routes' rows; check each has its `/app/` row.
- `ARCHITECTURE.md`, `CLAUDE.md` ("Other endpoints are only…"), the `run-demo` skill, `Documents/classic-retirement-plan.md` (strike row A1).

**Delete**
- The seven pages; `Modules.Records.UI/Services/HomeService.cs` and `Modules.Records.UI/Services/IHomeService.cs`; the components only they use (`grep -w` each: `ReviewQueuesSection` is used by `Index` alone); `GetDashboardCountsQuery`, `GetRecentActivityQuery` and `GetMapMarkersQuery` with their handlers, tests and baseline rows, if nothing else sends them (finding 10).

## Owner rulings
- The redirect map is kept indefinitely; the home's counts, feed and map stay dropped; classic pages are frozen, and an edit a removal needs in a page that stays is part of the removal: `Documents/rulings/process.md`, 9 December, about 17:30 UTC.
- **Open, Attack notes:** question 1 (blocks this PR unless ruled otherwise), question 2 (the React guard's missing audit row; this PR keeps the row for the classic addresses either way), question 5 (nested create bookmarks land on the incident; built as recommended).

## Tests
- `ClassicRedirectTests`: each row answers 302 to its target with `no-store`; a listed query parameter is passed on and any other is dropped (`?returnUrl=https://example.org`, `?issued=correction&x=1`); `//example.org` and an encoded slash never appear in a `Location`; a non-numeric record number is a 404, not a redirect; POST is not mapped; signed out is the sign-in challenge with the classic address as `returnUrl`, and no audit row; a role the page refused is refused, with one `Denied` row naming the route template and never the query; no redirect template is also a page's route (finding 8).
- A role test over `ClassicRedirectRolesBaseline.tsv`, as `Modules.Records.UI.Tests/Authorization/PagePermissionBaselineTests.cs:27-44` (`Every_page_admits_the_same_roles_as_the_baseline`) does for pages: who may follow a redirect is who could open the page.
- `web/e2e/classic-redirects.spec.ts`: a signed-in visitor opening `/incidents`, `/citations?issued=correction` and `/` lands on the React screen; a signed-out visit to `/arrests` signs in on the server page and lands on `/app/arrests`; from a classic incident, "+ Add Arrest" and the New hotkey open the React forms (finding 3: both a clicked link and a navigation in code); a Super user and an Auditor sign in, land in `/app/` and reach their classic pages from the menu (finding 9). If the session refuses a Super user, leave `Index` in place and say so.
- `node scripts/demo-browser/check-deploy.js`, `node scripts/demo-browser/smoke.js` and the crawl against `scripts/run-local-demo.sh --fresh`. A green smoke run does not show a row was pruned (finding 17): read the list.
- `scripts/test-affected.py --full` once before pushing.

## Migration
None.

## Split
- **A1a: `ClassicRedirects`, its tests and baseline, and the six list and create pages.** Opus 5.5 `xhigh`. M.
- **A1b: `Index`**: the `/` row, the three React links, the Super and Auditor landing, `HomeService` and the three home requests. Opus 5.5 `xhigh`. S to M. It changes where every sign-in lands, so it is worth its own review.
