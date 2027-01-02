# Classic B16: the read model rebuild

**Spec:** [Retiring the classic Blazor pages](../classic-retirement-plan.md#group-b-ports-each-removes-its-page-ordered-by-queued-packets-unblocked), row B16. **Steps every port shares:** [classic-admin-ports](classic-admin-ports.md): read it first
**Base:** `bc82faf` (2 January 2027)
**Risk, model, effort:** one button over an endpoint that exists; a page's policy moves to a redirect, the plan's rating → Opus `high`
**Review:** one round, Sonnet `high`: "does the screen ever say a rebuild finished, or failed, when it did not"
**Size:** S. **Depends on:** nothing. **Collides with:** the shared files named in the steps

## Scope
`/app/admin/read-model-rebuild` (`admin.maintenance`): what a rebuild does and when one runs by itself, a button that asks first, and the counts when it is
done. The classic page goes.

## Read first
- `Modules.Records.UI/Pages/Admin/ReadModelRebuild.razor` whole (132 lines): its words.
- `Modules.Records.UI/Api/MaintenanceApiEndpoints.cs:12-28` (`MapMaintenanceApi`): why the server does not stop when the browser does.
- `Modules.Records.Application/Admin/Commands/RebuildReadModels/RebuildReadModelsResult.cs` whole, and `Modules.Records.Application/Admin/Commands/RebuildReadModels/RebuildReadModelsHandler.cs:41-71` (`AlreadyRunningCode`): one rebuild per jurisdiction at a time.
- `web/src/features/picklists/routes.tsx:1-33` (`requireAnyOf`) and `web/src/components/ConfirmDialog.tsx`: the route's guard and the question.

## Files
**Create**
- `web/src/features/maintenance/RebuildScreen.tsx` (new) with its test, `web/src/features/maintenance/api.ts` (new) and `web/src/features/maintenance/routes.tsx` (new)

**Change**
- `web/src/layout/navigation.tsx:441-445` (`Read model rebuild`), `web/src/api/problems.ts:61-125` (`ProblemCodes`): the code `read-models.rebuild.running`; `web/src/router.tsx`
- The shared steps: redirect, both baselines, crawl, `scripts/demo-browser/smoke.js:22` (`/admin/read-model-rebuild`), the plan
- `Modules.Records.UI/Services/IAdminService.cs:14` (`RebuildReadModelsAsync`), its class, and any fake that has it. The rest of the service is B12's
- `Modules.Records.UI/Api/MaintenanceApiEndpoints.cs:6-9` (`Rebuild Read Models page`): the words

**Delete**
- `Modules.Records.UI/Pages/Admin/ReadModelRebuild.razor`

## Defaults, for the PR text
1. The screen and its menu entry are called **"Refresh lists"**, with what it does in one line: "Checks every list and search against its records and corrects what differs."
   "Read model" means nothing to a records clerk. The address stays.
2. The counts are in one short list, all fourteen of `RebuildReadModelsResult`: the page showed six (names, arrests, citations, incidents and the two kinds of links) and left out photos and their links, cases, people on reports (`InvolvementsRebuilt`), name search keys, property, vehicles and field contacts. A count of none is left out.
   They are headed **"Checked"**, not "rebuilt": each is how many rows the records make (`RebuildRowsAsync`), not how many were wrong. The page's heading misled.
3. When a rebuild runs by itself is behind the (i), not in a card of its own.

## What must hold
- While it runs the button is busy, the screen says it can take minutes and that leaving the page does not stop it. Nothing starts a second one from this tab.
- A lost connection, a proxy's timeout or a closed laptop is **not** a failure of the rebuild: say that it may still be running, and offer to try again. The server's
  own failure (a 500) says the lists were corrected as far as it got.
- 409 `read-models.rebuild.running` reads "One is already running", not an error in red.
- It is never sent again by itself: the request has no retry, and the client's renewal of an expired antiforgery token is the one exception.
- After it ends, every list in this tab is read again (`invalidateQueries()` with no key), and the focus goes to the result, which is announced.
- It works for the whole jurisdiction: the question says so, and that other agencies' lists are corrected too.

## Tests
- Vitest: the question, cancelled and confirmed; busy; the counts, none left out but the zeros; the 409; a dropped connection; a 500; axe.
- `Modules.Records.UI.Tests/Api/NicknameApiTests.cs:94-108` (`AnAdministrator_RebuildsTheReadModels`) stays as it is. `ClassicRedirectTests`, `PagePermissionBaselineTests`, `NavMenuTests`, and `web/src/layout/navigation.test.ts:233` (`Read model rebuild`).

## Migration
None.

## Split
None.
