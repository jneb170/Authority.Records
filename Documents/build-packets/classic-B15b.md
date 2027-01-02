# Classic B15b: nicknames and the name index setting

**Spec:** [Retiring the classic Blazor pages](../classic-retirement-plan.md#group-b-ports-each-removes-its-page-ordered-by-queued-packets-unblocked), row B15 (second half). **Steps every port shares:** [classic-admin-ports](classic-admin-ports.md): read it first
**Base:** `bc82faf` (2 January 2027)
**Risk, model, effort:** two small administrator screens; one new request that must not widen who may load the list → Opus `high`
**Review:** two rounds: round 1 Sonnet `high`; round 2 Opus `high`
**Size:** S to M. **Depends on:** nothing. **Collides with:** the shared files named in the steps

## Scope
1. **Nicknames** at `/app/admin/nicknames` (`admin.name-index`): the region's pairs, found by either name, switched-off ones too, paged; add a pair, switch one off or on, add the
   standard pairs the table lacks. Over `/api/v1/admin/nicknames`, which lacks only the last.
2. **Name index settings** at `/app/admin/name-index-settings` (`admin.name-index`): whether a new person with a matching FBI number joins the existing one. An
   agency's administrator reads it; a region administrator (`jurisdiction.settings`) changes it.

## Read first
- `Modules.Records.UI/Pages/Admin/Nicknames.razor` whole (236 lines), `Modules.Records.UI/Pages/Admin/NameIndexSettings.razor:30-110` (`_mayChange`, `NeverMeans`).
- `Modules.Records.UI/Api/NicknameApiEndpoints.cs` whole (66 lines), `Modules.Records.UI.Tests/Api/NicknameApiTests.cs` whole (107 lines).
- `Modules.Records.Application/Names/Nicknames/Commands/LoadStandardNicknames/LoadStandardNicknamesCommand.cs` whole: it needs only `name.read`, because every name search may send it once.
- `Modules.Records.Application/Configurations/Settings/SettingsCatalog.cs:1024-1038` (`AutoLinkNamesOnDefinitiveIdentifier`): the setting's present words, more exact than the page's (a different surname, date of birth or sex stops the link).
- `web/src/features/region/api.ts:21-48` (`setRegionSetting`, `refreshRegionSettings`); `web/src/features/picklists/PicklistItemsScreen.tsx`: the model for the list.

## Files
**Create**
- `Modules.Records.Application/Names/Nicknames/Commands/AddMissingStandardNicknames/AddMissingStandardNicknamesCommand.cs` (new): `admin.name-index`, `[Audited(AuditKind.Admin)]`, answers how many were added; its handler shares the loading code of `LoadStandardNicknamesHandler`, moved to one internal helper (not one request sending the other, which would audit it twice)
- `web/src/features/names/matching/` (new folder): `web/src/features/names/matching/NicknamesScreen.tsx` (new), `web/src/features/names/matching/NameIndexSettingsScreen.tsx` (new), `web/src/features/names/matching/api.ts` (new), `web/src/features/names/matching/routes.tsx` (new), a CSS module and the two screens' tests
- `web/e2e/nicknames.spec.ts` (new)

**Change**
- `Modules.Records.UI/Api/NicknameApiEndpoints.cs:16-20` (`MapGroup`): `POST /admin/nicknames/add-standard`, answering `{ added }`; `GET /admin/name-index-settings` beside it, over `GetNameIndexSettingsQuery`
- `web/src/layout/AppShell.test.tsx:278-284` (`/admin/nicknames`) and `Modules.Records.UI.Tests/Navigation/NavMenuTests.cs:154-165` (`/admin/nicknames`): they use this page as the one the host serves; use `/admin/logs` with `audit.read`
- `web/e2e/classic-redirects.spec.ts:155-163` (`/admin/name-index-settings`): the drawer test needs a page still classic

**Delete**
- The two pages, `Modules.Records.UI/Services/INameIndexReviewService.cs`, `Modules.Records.UI/Services/NameIndexReviewService.cs` and their registration in `Modules.Records.UI/Program.cs`, and `Modules.Records.UI.Tests/Admin/RegionValuePagesTests.cs:225-250` (`An_agencys_admin_reads_the_regions_name_linking_and_cannot_change_it`)

## Rulings and defaults
Ruled: the agencies of a region share one name index, so the region decides (roadmap 3.11, D15). Ruled, 15 December ([rulings/1.25.md](../rulings/1.25.md), Q1): `LoadStandardNicknamesCommand` stays out of the API, because it needs only `name.read`; the new request is the administrator's own, under `admin.name-index`, so the ruling holds. Bring the comment on `NicknameApiEndpoints` up to date. Defaults, for the PR text:
1. The setting keeps its own screen, though it is also a card on Region settings: most who open it are an agency's administrators, who cannot see that screen. Its words come from the settings catalog, in one place.
2. It is saved with the region's own `PUT /region/settings/{key}`, unlocked (the region alone holds it, so there is nothing to lock).
3. A page shows 50 pairs with Previous and Next; the search waits for a pause in typing.
4. "Add missing standard pairs" says how many were added, or that none was missing.

## What must hold
- **The new request must not become a way for `name.read` to do an administrator's act**, nor the old one lose the searches that rely on it: `FindNameMatchesHandler` still sends `LoadStandardNicknamesCommand` with `OnlyWhenEmpty`.
- The page sent the administrator's load under `name.read`; a custom role with `admin.name-index` and no `name.read` could not use it. Now it can: say so in the PR.
- Pairs are never deleted. A standard pair switched off stays off when the list is added again.
- The table is the region's, so every agency's matches change: the screen says so, as the page does.
- A pair that is already there is refused on its field, with what to do if it is switched off.
- The count line ("412 of 430 pairs switched on") is the whole table's, not the search's.

## Tests
- `NicknameApiTests`: the load by `admin.name-index` only; 403 for an officer, with a `Denied` row; twice in a row adds nothing the second time; a pair switched off stays off.
- `RequestRolesBaseline.tsv` gains one row and the old request's row does not change.
- Screens: read-only view, change and its success message; search, switch off and on, add, a refused duplicate, an empty table.
- `web/e2e/nicknames.spec.ts`: add the standard pairs on a fresh database, find William, switch a pair off and on.

## Migration
None.

## Split
None.
