# Classic admin pages: the steps every port shares

Read with the packet of the port you were given (`classic-B15a` to `classic-B7`, and the audit log's `classic-B12a` and
`classic-B12b`). The port that lands last of them (B7 or B12b, whichever is later) deletes this file. **Base:** `bc82faf` (2 January 2027).

**Plan:** [Retiring the classic Blazor pages](../classic-retirement-plan.md#administration-and-super) (the page's row in the
inventory) and [Group B](../classic-retirement-plan.md#group-b-ports-each-removes-its-page-ordered-by-queued-packets-unblocked)
(the port's row: read that row only, each is long). Findings 3, 4, 6 and 8 of its attack notes are the reasons for the steps below.

## Before you write anything
Open the classic page whole, then the components it uses. What the page offers and the packet does not mention is a gap to
report, not a thing to drop. A user who could do it on the page can do it on the screen, or the packet says why not.

## The server part
- The screen sends the page's own MediatR requests through `/api/v1`. An endpoint adds no permission and no rule of its
  own: `.claude/skills/http-api-conventions/SKILL.md`. An agency or region never comes from the request body, but for B7's agency id.
- A new request needs `[RequiresPermission]`, `[Audited]`, a validator where it takes text, and its row in
  `Modules.Records.Application.Tests/Authorization/RequestRolesBaseline.tsv`; a changing one is judged by
  `Modules.Records.Application.Tests/Authorization/PrivilegedFunctionCoverageTests.cs`, which says what an administrator's change must ask.
- After any endpoint, contract or description change: `scripts/regen-snapshots.sh` (the API document and the types).

## The screen
- Closest models, by size: `web/src/features/charges/ChargesScreen.tsx` (a list with dialogs), `web/src/features/picklists/PicklistItemsScreen.tsx`
  (switch on and off), `web/src/features/region/RegionSettingsScreen.tsx` (settings as cards). `.claude/skills/frontend-conventions/SKILL.md` has the rules.
- The route keeps the page's address after `/app` and its permission: `requireAnyOf` in `web/src/layout/areas.ts:81-90` (`requireAnyOf`), as
  `web/src/features/picklists/routes.tsx` does, and is added in `web/src/router.tsx`.
- A change that asks for the password again needs nothing on the screen: `web/src/auth/reauthentication.ts` holds the request and sends it again.
- A refusal goes on its field; focus goes to the first refused field (`useFocusFirstInvalid`); an unsaved change is reported with `useReportUnsaved`.

## Taking the page away, in the same PR
1. Delete the `.razor` page and whatever only it called: `grep -rw` each service method, script and `app.css` rule first.
2. `Modules.Records.UI/Endpoints/ClassicRedirects.cs:118-124` (`/admin/users`): a row like these, with the page's exact policy. Add it to
   `Modules.Records.UI.Tests/Api/ClassicRedirectTests.cs:36-65` (`Rows`) and to the signed-out cases at `:383-398` (`/admin/users`).
3. Move the page's line, unchanged, from `Modules.Records.UI.Tests/Authorization/PageRolesBaseline.tsv` to
   `Modules.Records.UI.Tests/Authorization/ClassicRedirectRolesBaseline.tsv`.
4. `web/src/layout/navigation.tsx`: the entry's `href` becomes `to`. Then `npm run menu` in `web/`, which writes
   `Modules.Records.UI/Shared/menu.json`; never edit that file by hand.
5. Repoint every link to the old address (the packet lists them) and grep again: `grep -rn '<address>' web/src web/e2e scripts Modules.Records.UI Modules.Records.UI.Tests`.
6. `scripts/demo-browser/a11y.js:103-122` (`DEFAULT_PAGES`): delete the classic rows, add the same states to the `/app` rows
   (about line 300). `scripts/demo-browser/smoke.js` likewise. A stale layout-baseline entry fails the crawl.
7. Tests that use the page as "some classic page" move to one that is still classic (`/admin/logs`, then `/super/jurisdictions`); a test
   of the page's behavior moves to the screen's Vitest or the API's tests. List in the PR which test went where.
8. `Documents/classic-retirement-plan.md`: strike the inventory row and the port's row and write "Built" with what was not carried over.
   `scripts/check-area-maps.py` after removing lines from a mapped file. The administrator guide (`web/src/features/help/administratorGuide.ts`)
   where it names the page.

## Shared with other lanes
`ClassicRedirects.cs`, `navigation.tsx`, `menu.json`, `a11y.js`, the two baselines and the plan are also changed by B12 (the audit log pages, lane 5):
both only add or strike lines, so whichever is second merges the first and runs `npm run menu` again. `web/openapi/v1.json` is regenerated, never merged by hand.
The Super pages and `/admin/logs` are not this lane's. `NavMenu`, `MainLayout` and the circuit code stay until C2.

## Checks
The screen's Vitest, `ClassicRedirectTests`, `PagePermissionBaselineTests`, `NavMenuTests`, the host frame test (`npm run menu` shows no change left),
the port's Playwright test, and the demo opened at desktop, tablet and phone width in both themes. Nothing in a commit or PR names a model.
