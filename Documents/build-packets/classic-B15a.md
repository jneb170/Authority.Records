# Classic B15a: the agency's shortcuts and the region's maps key

**Spec:** [Retiring the classic Blazor pages](../classic-retirement-plan.md#group-b-ports-each-removes-its-page-ordered-by-queued-packets-unblocked), row B15 (first half). **Steps every port shares:** [classic-admin-ports](classic-admin-ports.md): read it first
**Base:** `bc82faf` (2 January 2027)
**Risk, model, effort:** two small administrator screens; one new read beside a secret, two page policies that move to redirects → Opus `high`
**Review:** two rounds: round 1 Sonnet `high`; round 2 Opus `high`, whose brief is "can the maps key, or a colleague's choice, be lost or shown by this"
**Size:** M. **Depends on:** nothing. **Collides with:** the shared files named in the steps; lane 6's 1.12 PR 11 only if it touches the map settings read

## Scope
Two React screens over requests that exist, and the two pages removed.

1. **Keyboard shortcuts** at `/app/admin/hotkeys` (`admin.config`): New, Modify, Save and Release; for each the keys in use, whose they are (this agency,
   the region, the product), the agency's own, "Same for everyone", a way back to what it inherits (on each row that has its own, and "Remove all of our own"), and one Save for all four.
2. **Location settings** at `/app/admin/location-settings` (`admin.config`): whether the region has a Google Maps key; for a region administrator, a field
   to set a new one and a button to remove it. Below it, where the map starts, which is an agency setting (a link).

## Read first
- `Modules.Records.UI/Pages/Admin/HotkeySettings.razor:182-217` (`Row`) and `:299-345` (`SaveAsync`): the save's rules, which move to the screen.
- `Modules.Records.Application/Hotkeys/AgencyHotkeyRequests.cs:20-96` (`AgencyHotkeyDto`, `UpdateAgencyHotkeysCommand`): the contract and its words.
- `web/src/features/mySettings/ShortcutsSection.tsx` whole (227 lines): the same four rows for one person. Copy its shape.
- `Modules.Records.UI/Pages/Admin/LocationSettings.razor:36-118` (`_mayChange`): the two views.
- `Modules.Records.Application/Configurations/Commands/UpdateJurisdictionGoogleMapsApiKey/UpdateJurisdictionGoogleMapsApiKeyCommand.cs` whole.
- `Modules.Records.Application/Locations/Queries/GetLocationMapSettings/GetLocationMapSettingsQuery.cs:22-60` (`GetLocationMapSettingsHandler`): how the key is read.
- `Modules.Records.UI/Api/RegionApiEndpoints.cs:15-44` (`MapRegionApi`) and `Modules.Records.UI/Api/ApiContracts.cs:861-873` (`SetSettingRequest`, `SetRegionSettingRequest`): a body whose missing member is refused.

## Files
**Create**
- `Modules.Records.Application/Configurations/Queries/GetRegionMapsKeyStatus/GetRegionMapsKeyStatusQuery.cs` (new): `admin.config`, `[Audited(AuditKind.Reference)]`; answers `isSet` and nothing else
- `Modules.Records.UI.Tests/Api/AgencyShortcutApiTests.cs` (new), `Modules.Records.UI.Tests/Api/RegionMapsKeyApiTests.cs` (new), modelled on `Modules.Records.UI.Tests/Api/NicknameApiTests.cs`
- `web/src/features/agency-settings/` (new folder; B14 uses it too): `web/src/features/agency-settings/ShortcutsScreen.tsx` (new), `web/src/features/agency-settings/agencyShortcuts.ts` (new, the row rules, with its test), `web/src/features/agency-settings/LocationSettingsScreen.tsx` (new), `web/src/features/agency-settings/api.ts` (new), `web/src/features/agency-settings/routes.tsx` (new), a CSS module and the two screens' tests
- `web/e2e/agency-shortcuts.spec.ts` (new)

**Change**
- `Modules.Records.UI/Api/ConfigurationApiEndpoints.cs:22-24` (`MapConfigurationApi`): `GET` and `PUT /configuration/shortcuts`
- `Modules.Records.UI/Api/RegionApiEndpoints.cs:15-17` (`MapRegionApi`): `GET`, `PUT` and `DELETE /region/maps-key`
- `web/src/features/region/RegionSettingsScreen.tsx:63-73` (`/admin/location-settings`) and its test: the link is a React one
- `Modules.Records.UI.Tests/Navigation/NavMenuTests.cs:180` (`/admin/hotkeys`)

**Delete**
- `Modules.Records.UI/Pages/Admin/HotkeySettings.razor`, `Modules.Records.UI/Pages/Admin/LocationSettings.razor`, `Modules.Records.UI/wwwroot/js/keyCapture.js`, `Modules.Records.UI/Services/IGoogleMapsConfigService.cs`, `Modules.Records.UI/Services/GoogleMapsConfigService.cs` with their line in `Modules.Records.UI/Program.cs:244-245` (`IGoogleMapsConfigService`), and the part of `Modules.Records.UI.Tests/Admin/RegionValuePagesTests.cs:47-277` (`Each_shortcut_says_whose_it_is_and_a_locked_one_offers_no_change`, `A_region_administrator_changes_the_maps_key`) about these two pages. `IHotkeyConfigService` stays: `Modules.Records.UI/Shared/KeyboardShortcutHandler.razor` and two components use it

## Rulings and defaults
Ruled (roadmap 3.11, `Documents/specs/3.11-customization-layers.md`): a region's lock keeps the agency's own keys and does not delete them (D7); the agency may lock its own against its
people (D20); the maps key is the region's (D15). Defaults, for the PR text:
1. Keys are **typed**, as on My settings, not recorded by pressing them. One way to enter a shortcut everywhere, it works on a phone and with a screen reader, and the recording script goes.
2. The maps key is **never sent to this screen**, not even to a region administrator: it says "A key is set". The page could show it.
   What the page said about "the key that is already saved" goes; the server ignores an unchanged key.
3. Removing the key is its own button with a question ("Maps stop working for every agency of the region"), not an emptied field.
4. The screen is called "Keyboard shortcuts" and the menu entry too; the address keeps `hotkeys`.

## What must hold
- **Only what was changed here is sent as this person's choice.** Read the four again just before saving and send the others as they are then
  (the page's `SaveAsync`). A lock left alone is sent as null. A lock ticked again after the agency's own keys were removed is sent (`SendsLock`).
- All four keys are **required members** of the PUT body, null allowed: a member left out must be a 400, because null takes the agency's own keys away.
- A region-locked row offers no change, and says the agency's own are kept.
- Two rows that would share keys are refused before sending and by the server; a clash the region made since is pointed out without blocking a save of something else.
- After a save, refresh `/agency/settings`, so this tab's own shortcuts change at once. Another person's change when they next load a page.
- No agency chosen: the list is empty, the screen says to choose one, and a PUT is a clear 4xx, never a 500 (the handler throws `InvalidOperationException`: check what the API makes of it).
- The maps key is in no answer, log, audit row, problem detail or test snapshot. The field is `autocomplete="off"`, its value leaves the page's memory once saved.
- A holder of `admin.config` without `jurisdiction.settings` sees the state and who can change it, and no field.

## Tests
- `agencyShortcuts.ts`: every case of the deleted page tests at `Modules.Records.UI.Tests/Admin/RegionValuePagesTests.cs:86-210` (`Saving_sends_the_agencys_own_choices_and_none_for_what_it_inherits`), by name.
- API: the key never in the GET, before and after a PUT; PUT by an agency administrator is a 403 with its `Denied` row; a missing member is a 400; a region lock is a 400 on its field.
- `web/e2e/agency-shortcuts.spec.ts`: change New, save, and the incident list opens the create form with it; put it back.
- Handler tests stay as they are: `Infrastructure.IntegrationTests/Configurations/OwnSettingsTests.cs`, `Infrastructure.IntegrationTests/Audit/SettingsAuditTests.cs`.

## Migration
None.

## Split
None. If the build runs long, ship the shortcuts first.
