# Classic B14a: the agency's settings

**Spec:** [Retiring the classic Blazor pages](../classic-retirement-plan.md#group-b-ports-each-removes-its-page-ordered-by-queued-packets-unblocked), row B14 (first half). **Steps every port shares:** [classic-admin-ports](classic-admin-ports.md): read it first, but this half removes no page
**Base:** `bc82faf` (2 January 2027)
**Risk, model, effort:** one large administrator screen that changes access, sign-in and evidence rules; every rule stays on the server → Opus `high`
**Review:** two rounds: round 1 Sonnet `high`; round 2 Opus `high`, whose brief is "can this screen store a value the person did not choose, hide a lock, a refusal or a wait, or skip a question the page asked"
**Size:** L. **Depends on:** nothing; cheaper after B15a, which makes the folder. **Collides with:** the shared files named in the steps

## Scope
`/app/admin/configurations` (`admin.config`): every setting the agency can change, one area at a time, with a search over all of them; change, reset, and
delete a stored value that is no setting. The print logo and the configuration file stay on the classic page until [B14b](classic-B14b.md),
which also removes it: until then the menu opens the new screen, and the new screen links to the classic one for those two.

## Read first
- `Modules.Records.UI/Pages/Admin/Configurations.razor:57-211` (`FixedWords`, `StoredValueLockedOut`): all a setting shows; `:338-497` (`StartEdit`, `Display`): editing, saving and the words; `:557-622` (`EditorFor`): one editor for each kind. Of the rest, only the logo and the file panel (`:213` (`PrintLogoSettings`) and `:246` (`ConfigurationTransferPanel`)) are B14b's: the Region settings link in the header, the stored keys that are no setting and the number format tokens are this PR's.
- `web/src/features/region/RegionSettingsScreen.tsx:131-206` (`SettingCard`) and `web/src/features/region/RegionSettingDialog.tsx:72-135` (`RegionSettingDialog`), `:274-325` (`ValueField`): the card, the dialog and its focus rules. Copy them; there is no review step here.
- `web/src/features/admin/ConfirmRestrictedAccessDialog.tsx:25-60` (`useConfirmedChange`): the question before restricted access; `web/src/features/admin/UnitDialog.tsx` uses it inside a dialog.
- `Modules.Records.UI/Api/ConfigurationApiEndpoints.cs:22-60` (`MapConfigurationApi`): the three routes used here.
- `Modules.Records.Application/Configurations/Queries/GetAgencySettings/GetAgencySettingsQuery.cs:39-73` (`AgencySettingsView`, `AgencySettingDto`) and `:168-218` (`Describe`): the contract, and what `canChange` and `allowedValues` already leave out.
- `Modules.Records.UI/Components/ReleaseFeeRatesEditor.razor` whole (102 lines).

## Files
**Create**
- `web/src/features/agency-settings/` (new folder, or B15a's): `web/src/features/agency-settings/AgencySettingsScreen.tsx` (new), `web/src/features/agency-settings/AgencySettingDialog.tsx` (new), `web/src/features/agency-settings/agencySettings.ts` (new, the words and the value rules, with its test), `web/src/features/agency-settings/FeeRatesField.tsx` (new), `web/src/features/agency-settings/api.ts` (new), `web/src/features/agency-settings/routes.tsx` (new), a CSS module and the screens' tests
- `web/e2e/agency-settings.spec.ts` (new)

**Change**
- `Modules.Records.Application/Configurations/Queries/GetAgencySettings/GetAgencySettingsQuery.cs:39-73` (`AgencySettingsView`): three things only the page's own code knew. The view gains `StateName` and `ReleaseFeeRates`
  (each of `ReleaseFees.Rated` with code, label, unit, the state's amount and the most, both null with no law on file); a setting gains `ListsLeftOut`.
- `Modules.Records.UI/Api/ConfigurationApiEndpoints.cs:50-56` (`MapDelete`): `DELETE /configuration/unrecognised/{key}`, sending `DeleteAgencyConfigurationCommand`; and the words at `:37-39` (`unrecognisedKeys`) that say the API cannot
- `Modules.Records.Application/Configurations/Validators/AgencyConfigurationValidators.cs:83-105` (`DeleteAgencyConfigurationCommandValidator`): refuses a key of `ConfigurationKeys.RetiredSettings`. The page never offered one, but a route takes any key, and the previous image still reads that row
- `web/src/features/agencies/setupForm.ts:401-412` (`previewNumber`): moved to a shared file, used by both
- The links: `web/src/features/admin/UnitScopeReadiness.tsx:106` (`/admin/configurations`), `web/src/features/incidents/nibrs/AdministrativePanel.tsx:143` (`/admin/configurations`), `web/src/features/release/FeesCard.tsx:177` (`#area-recordsrelease`), the two tests that name the address, `web/src/layout/navigation.tsx:382-386` (`Agency Settings`), `web/src/features/help/HelpScreen.test.tsx:129` (`Open Agency Settings`), and B15a's location settings screen if it has merged
- `web/e2e/region-settings.spec.ts:49-56` (`SessionAbsoluteLimitHours`): reads the new screen
- `web/src/features/help/administratorGuide.ts:130-148` (`change-agency-settings`): the screen's labels, bold now. `scripts/demo-browser/a11y.js` and `smoke.js`: rows for the new screen beside the classic ones

## Defaults, for the PR text
1. **One area at a time.** The areas are a list beside the settings (a select on a phone), the first open at the start. The address says which: `#area-maps` and
   the others, the same names as on the classic page, so old links still land. Search looks in the title, the description and the key of every area.
2. Each area in the list says how many of its settings the agency has changed, and marks one that holds a refused value or a change that waits.
3. A setting is changed in a dialog, as on Region settings, and reset with a question that names the value it goes back to.
4. The legal basis and the printed wording stay folded or behind the (i); the key is shown small, as it is in the audit log and the file.
5. The number format tokens are help beside the two number formats, not a table at the foot of the page.
6. A reset that cannot be made is not offered; the card says why in the page's words.

## What must hold
- **The dialog starts from what the page started from** (`StartEdit`): a choice or a list from the value in use, anything else from the stored value, then the value in use.
  Saving with nothing changed must not alter what is stored without the person seeing it.
- **A list of codes left out** (`listsLeftOut`) ticks the codes that are chosen and sends the ones not ticked, in the order of `allowedValues`; an empty list is sent as `None`, never as blank.
- The value typed goes as typed. The server trims, normalizes and refuses; its words go on the field, and the focus goes there.
- A change the region locked (`Fixed`) offers no Change; with an own value kept it still offers Reset. `Limit` offers both. `canChange` false is "View only".
- Reset is offered only where the server would take it: not required, not already at its default, and for a choice only when the inherited value is among `allowedValues` (`MayReset`).
- 422 `confirmation-required`, on a save and on a reset: what it opens is listed, and only a yes sends it again with `confirmRestrictedAccess`. Cancel changes nothing. Another value chosen afterwards asks again.
- A setting that waits (`waiting`) says from when and to what, and how to withdraw it, and the message after saving says so too: otherwise a loosened evidence rule reads as in force.
- The password question (`web/src/auth/reauthentication.ts`) appears over the dialog, and cancelling it leaves what was typed.
- After any save, read everything again (`invalidateQueries()` with no key): the time zone, the lock times, the fee rates and the modules are in other screens' caches. This tab's own shell included.
- A time zone change warns that existing records keep theirs (the page's sentence, word for word). Times are shown in the agency's zone as it is after the save.
- The fee rates: an agency with none confirmed is offered the state's amounts and told they count only once saved; dollars on the screen, cents in the value; a box with no amount leaves its rate out, so the server refuses it. Outside Texas nothing is offered and no limit is named.
- No agency chosen: the screen says to choose one. No Texas name or citation reaches an agency of another state: all of it comes from the server.
- A key in the delete route is encoded. The command refuses required, system, audit and other layers' keys (and, with the new rule, retired ones). Any other setting's key it treats as a reset, no wider than `DELETE /configuration/settings/{key}`: it needs the setting's own permission, an evidence change still waits, and one that needs a confirmation is refused. Say so in the route's description, and do not add a rule in the endpoint. A key that holds a slash cannot be a path part: test one, and say so on the row if it cannot be deleted.

## Tests
- `agencySettings.ts` and the screen's Vitest, by name, the cases of `Modules.Records.UI.Tests/Admin/ConfigurationsSetByTests.cs:57-166` (`The_set_by_column_replaces_the_status_column`), `Modules.Records.UI.Tests/Admin/ConfigurationsConfirmationTests.cs:88-122` (`Cancelling_the_question_changes_nothing`),
  `Modules.Records.UI.Tests/Admin/ConfigurationsReleaseFeeRatesTests.cs:43-93` (`An_amount_left_out_is_no_full_list_so_the_server_refuses_it`) and the first six of `Modules.Records.UI.Tests/Admin/ConfigurationsPrintSectionsTests.cs:56-131` (`Unset_it_shows_and_ticks_every_section`). The C# ones stay until B14b deletes the page.
- One case for each `kind`, from one fixture that holds them all. Each `aria` rule of the dialog as `RegionSettingsScreen.test.tsx` tests it.
- `Modules.Records.UI.Tests/Api/ConfigurationApiTests.cs`: the three new members; an unrecognised key deleted, a required, a retired and an audit key refused, `OrganizationScope` refused where its reset would ask, an officer's 403, no antiforgery token.
- `web/e2e/agency-settings.spec.ts`: open from the menu, search, change a setting and reset it; `#area-maps` opens Maps.

## Migration
None.

## Split
None. B14b is the second half. If this one runs long, ship the three server additions with the delete route first.
