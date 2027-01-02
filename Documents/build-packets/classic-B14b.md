# Classic B14b: the print logo, the configuration file, and the end of the classic settings page

**Spec:** [Retiring the classic Blazor pages](../classic-retirement-plan.md#group-b-ports-each-removes-its-page-ordered-by-queued-packets-unblocked), row B14 (second half). **Steps every port shares:** [classic-admin-ports](classic-admin-ports.md): read it first
**Base:** `bc82faf` (2 January 2027)
**Risk, model, effort:** an import can change roles and every setting at once; the preview, the fingerprint and the rules are on the server and built → Opus `high`
**Review:** two rounds: round 1 Sonnet `high`; round 2 Opus `high`, whose brief is "can an import apply something its comparison did not show"
**Size:** M. **Depends on:** [B14a](classic-B14a.md) merged. **Collides with:** the shared files named in the steps

## Scope
Two more places in the area list of `/app/admin/configurations` (both `admin.config`): **Print logo** (`#print-logo`) and **Export and import**
(`#configuration-transfer`), over endpoints that exist. Then the classic page goes, with all that only it used.

## Read first
- `Modules.Records.UI/Components/PrintLogoSettings.razor` whole (91 lines) and `Modules.Records.UI/Components/ConfigurationTransferPanel.razor` whole (310 lines): the words, the row rules and the order of events.
- `Modules.Records.UI/Api/ConfigurationApiEndpoints.cs:57-115` (`/export`, `/print-logo`: the last six routes), and `Modules.Records.UI/Api/ApiContracts.cs:1842-1863` (`PreviewConfigurationImportRequest`, `ImportConfigurationRequest`).
- `Modules.Records.Application/Configurations/Transfer/ConfigurationImportPlan.cs:61-95` (`ImportRow`, `ConfigurationImportPreview`): what a row says.
- `web/src/api/download.ts:23-62` (`fetchFile`, `saveFile`): saving the file. `web/src/components/fields.tsx:540-640` (`FileField`): choosing one. `web/src/features/nibrs/api.ts:235-260` (`bodySerializer`): a file as the whole body.
- `web/src/components/AttachmentsSection.tsx:798-811` (`createObjectURL`): an image read with `fetch` and shown from a blob address.

## Files
**Create**
- `web/src/features/agency-settings/PrintLogoArea.tsx` (new), `web/src/features/agency-settings/TransferArea.tsx` (new), `web/src/features/agency-settings/importRows.ts` (new, the words of a row, with its test) and the two areas' tests
- `web/e2e/agency-configuration-file.spec.ts` (new)

**Change**
- `web/src/features/agency-settings/AgencySettingsScreen.tsx` (by classic B14a): the two areas; its link to the classic page goes
- `web/src/features/agency-settings/api.ts` (by classic B14a), and `web/src/api/problems.ts:112-125` (`lastAdministrator`): the code `configuration-changed`
- `Modules.Records.UI/Endpoints/ClassicRedirects.cs`, both baselines, the crawl, the smoke list and the plan: the shared steps, 2, 3, 6 and 8
- `Modules.Records.UI.Tests/Api/ApiTenancyTests.cs:20` (`/admin/configurations`), `:66` (`/admin/configurations`) and `Modules.Records.UI.Tests/Api/IncidentApiTests.cs:334` (`/admin/configurations`): another classic page, `/admin/logs`
- `Modules.Records.UI.Tests/Architecture/SettingsTableAccessTests.cs:191` (`Configurations.razor`): the row goes
- `Modules.Records.UI.Tests/Accessibility/FormMarkupAccessibilityTests.cs:23-28` (`TheScanFindsTheFormPages`): it asserts this page is found; name another classic form page that stays, `Jurisdictions.razor`
- `Modules.Records.UI/Services/IAgencyConfigurationService.cs:7-33` (`IAgencyConfigurationService`): only `GetAsync` stays, for `AgencyClock`; its fake at `Modules.Records.UI.Tests/Printing/Fakes.cs:52` (`FakeAgencyConfigurationService`) shrinks with it
- `Modules.Records.UI/Api/ConfigurationApiEndpoints.cs:12-20` (`ConfigurationApiEndpoints`) and `:98` (`config.read`): words that name the Configurations page

**Delete**
- `Modules.Records.UI/Pages/Admin/Configurations.razor`, `Modules.Records.UI/Components/PrintLogoSettings.razor`, `Modules.Records.UI/Components/ConfigurationTransferPanel.razor`, `Modules.Records.UI/Components/ReleaseFeeRatesEditor.razor`, `Modules.Records.UI/wwwroot/js/download.js` with its script tag in `Modules.Records.UI/App.razor`. The query behind `GetAllAsync` stays: `AuditSettingsTests` uses it
- The four `Modules.Records.UI.Tests/Admin/` files named `Configurations…Tests.cs`, and `Modules.Records.UI.Tests/Admin/PasswordNeededTests.cs:190-222` (`A_setting_that_decides_sign_in_waits_for_the_password_with_its_editor_open`), whose case becomes the dialog's Vitest.
  The fakes at `Modules.Records.UI.Tests/Admin/ConfigurationsPrintSectionsTests.cs:251-316` (`SettingsService`) that `PasswordNeededTests.cs` and `RegionValuePagesTests.cs` (unless B15a deleted it) still use move to a file of their own first. `PasswordNeeded.razor` stays: Agencies, the Super pages and the integrity panel use it.

## Defaults, for the PR text
1. The comparison shows what would change, what is refused, what is skipped, and any unchanged row that has a reason (a value the region's lock keeps out of use), grouped by section, refused first. The page had one flat table of the same rows.
2. On a phone each row is a card: what, the result, now, from the file, why.
3. The section `chargeSearch`, which the page printed as its code, reads "Charge search".
4. The logo is shown at the size the page shows it, on white in both themes, as it prints.
5. Removing the logo asks first.

## What must hold
- **The file imported is the file compared.** The parsed file, the choice of state and time zone and the preview's `baseFingerprint` are kept together and sent together;
  choosing another file, or ticking the state box, drops the comparison and its button until the new one is there. Two comparisons under way: only the last one counts.
- 409 `configuration-changed`: compare again, say so, and let the person decide again. 409 `last-administrator`: its words and its date. 400 on refused rows: each message. Nothing is imported in any of them, and the screen says that.
- Import is off while a row is refused and when nothing would change; both say why.
- The state box appears only with `stateOrTimeZoneDiffers`, unticked, with the page's two warnings.
- What the agency and the file hold are shown as names where the row has `currentNames` and `incomingNames`; `null` reads "Default" or "The region's: …", empty text "(blank)", a row without a title "Not compared"; a value that lists what is left out says "Left out: …", but not the file's own value on a refused row.
- A file that is not JSON, is empty or is over 1 MB is refused before it is sent, in the page's words. Nothing of the file goes to browser storage, an address or a log.
- A new file can be chosen after a failure, the same one included, and the logo's picker likewise.
- After an import, everything is read again, as after a setting's change, and the counts are said where the focus lands.
- Export is a `GET` read with `fetch`, never a plain link: the request must carry the agency this tab works in (`X-Active-Agency`). The logo's image likewise, so `<img src>` never points at the route.
- The logo: 256 KB is checked before sending and by the server; its refusal (neither PNG nor JPEG) goes on the field. A 404 is "no logo", not an error. The stored type, not the file's name, decides what is shown.
- The fragment `#area-…` of an old bookmark must still open its area after the redirect: browsers keep it; test it.

## Tests
- `importRows.ts` and the areas' Vitest, by name, the last three cases of `Modules.Records.UI.Tests/Admin/ConfigurationsPrintSectionsTests.cs:146-247` (`The_import_preview_shows_what_the_region_gives_and_locks`); a file changed between the comparison and the import; the state box ticked; each refusal above.
- `ClassicRedirectTests`, `PagePermissionBaselineTests`, `NavMenuTests`, `SettingsTableAccessTests`. The API's own tests stay as they are: `Modules.Records.UI.Tests/Api/ConfigurationTransferApiTests.cs` and `Modules.Records.UI.Tests/Api/PrintLogoApiTests.cs`.
- `web/e2e/agency-configuration-file.spec.ts`: export, change one setting, import the file, and the setting is back; a logo set, shown and removed.

## Migration
None.

## Split
None.
