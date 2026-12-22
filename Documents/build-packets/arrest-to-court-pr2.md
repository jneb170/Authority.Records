# Arrest to court PR 2: the screens for charges and tracking numbers

**Spec:** [Arrest to court](../specs/arrest-to-court.md), Progress line "PR 2: the screens for PR 1"
**Base:** `ddc1ff3d` (22 December 2026)
**Risk, model, effort:** React screens over rules the server holds, with two small server reads and no migration → Opus `high`
**Review:** two rounds: Sonnet `high`, then Opus `high`. **Round 1 also reads three commits of #859 that no reviewer has seen: `d23eb3c0`, `85ec634d` and `ca4a99ba`** (the traffic stop screens' last fixes, tested only)
**Size:** M
**Depends on:** arrest to court PR 1 (its routes, contracts and `web/openapi/v1.json`)
**Collides with:** any packet that changes `web/src/features/arrests/ArrestScreen.tsx`, `Modules.Records.UI/Demo/DemoDataset.cs` or `scripts/demo-browser/a11y.js`; arrest to court PR 3 in `ArrestApiEndpoints.cs`, `GetArrestsPageQuery.cs`, `ConfigurationKeys`, `SettingsCatalog`, `StateProfile` and `web/openapi/v1.json`: both only add, so they may be built side by side, and the second to merge takes in `master` and runs `scripts/regen-snapshots.sh`

## Scope
- **Charges on the arrest** (create and page): one line per charge with its order (move up, move down), counts, offense date and family violence (Yes, No, Not answered), and "Add again" for the same charge on another date ([D1 to D3](../specs/arrest-to-court.md#decisions)). The screens send the whole list (`charges`), never `chargeIdsToAdd` again.
- **A "Booking and tracking numbers" section** on the arrest, with its own Edit and Save, under no lock ([D4](../specs/arrest-to-court.md#decisions)): booking number, TRN, SID, and a TRS for each count beside its charge. Names and hints come from the answer's `labels`. It shows "Same number on" the arrests of `sameNumber`.
- **"Tracking number missing"**: a tag and a filter on the arrests list, and a line on the arrest's page (not a readiness item: it never stops a close). An arrest lacks one when its state has a tracking number the state's file needs (Texas), it has no number, and a charge on it is one the arresting agency reports: Class B or above, or a Class C with family violence answered yes (CCP art. 66.252(b); [What the sources say](../specs/arrest-to-court.md#what-the-sources-say)). The page adds "due by" the seventh day after the arrest: make the days a setting, its default from `StateProfile`.
- **Finding an arrest by its numbers**: the search box finds an arrest by an exact booking number, TRN or SID, as typed with spaces or hyphens.
- **The case filing form** starts each charge from the arrest's counts (`FilingChargeOptionDto.Counts`).
- **The demo's arrests** get booking numbers, and those past booking a TRN (with a right check digit), SID and TRS; one recent arrest is left without, so the tag shows.

## Read first
- `Modules.Records.Application/Arrests/Tracking/ArrestTrackingRequests.cs`, `Modules.Records.Application/Arrests/ArrestChargeLines.cs` (PR 1): the requests, the refusals and their codes.
- `Modules.Records.UI/Api/ApiContracts.cs` (`UpdateArrestRequest`, `ArrestTrackingRequest`): what each field takes; server errors come back as `Charges[0].OffenseDate`.
- `web/src/features/arrests/ArrestCharges.tsx` (whole, 204 lines), `web/src/features/arrests/links.ts` (whole), `web/src/features/arrests/ArrestScreen.tsx:270-300`, `:385-400`, `:595-610` and `:1175-1215` (the linked charges and their unsaved changes), `web/src/features/arrests/createArrest.ts` (whole).
- `web/src/features/field-contacts/StopOnRecord.tsx` and `web/src/features/arrests/listSearch.ts`: the last section, tag and filter added to the arrest; follow them.
- `Modules.Records.Application/Arrests/Queries/GetArrestsPage/GetArrestsPageHandler.cs:25-60` and `Modules.Records.Application/Arrests/Queries/ArrestDtoMapper.cs:85-110` (`StopDataMissing`): the server half of a tag and a filter.
- `Modules.Records.Application/Search/Sources/ArrestSearchSource.cs` (whole): how the search box finds an arrest.
- `web/src/features/cases/FilingForms.tsx:150-170` and `:255-270` (`counts: '1'`).
- `Modules.Records.UI/Demo/DemoDataset.cs:1175-1240` (the arrests' `CreateArrestCommand`).

## Files
**Create**
- `web/src/features/arrests/ArrestTracking.tsx` (new), `web/src/features/arrests/ArrestChargeLines.tsx` (new, replacing `ArrestCharges.tsx`), `web/src/features/arrests/chargeLines.ts` (new: the list's state, no component), with Vitest files beside them.
**Change**
- `web/src/features/arrests/`: `ArrestScreen.tsx`, `ArrestCreateScreen.tsx`, `arrestForm.ts`, `createArrest.ts`, `links.ts`, `api.ts`, `ArrestListScreen.tsx`, `listSearch.ts`.
- `web/src/features/cases/FilingForms.tsx`: the counts.
- `Modules.Records.Application/Arrests/Queries/`: `TrackingMissing` on the page query, the mapper and `ArrestDto` (`CourtOrderReturnPackageContentTests` counts that DTO's fields); `Modules.Records.UI/Api/ArrestApiEndpoints.cs` and `OutputApiEndpoints.cs` (the list's filter and its export).
- `Modules.Records.Application/Search/Sources/ArrestSearchSource.cs`; `ConfigurationKeys`, `SettingsCatalog` and `StateProfile` for the days.
- `Modules.Records.UI/Demo/DemoDataset.cs`; `scripts/demo-browser/a11y.js` (the section, open for editing).

## Watch for
- **A line that loses its counts loses its suffixes.** The server does not stop a report save that takes off a line, or lowers counts below its TRS numbers. Say so before the save: "A001 goes with this charge." After lowering counts, the next save of the numbers is refused until one is taken out (`arrest.tracking.suffix-count`).
- **The two saves are apart.** The numbers' section is saved on its own version, not the arrest's; a new charge line has no `lineId` until the report is saved, so its TRS field appears after.
- The list may now hold a charge twice: no React `key` and no lookup by `chargeId` alone.
- The SID, the booking number and the TRN are searched in the body or in history state, never put in a URL.
- A user without `charge.read` gets `chargeNumbers: null`, and must send it as null.
- An arrest whose saved charges have no place (`sequence: null`) is unchanged until its charges change.

## Owner rulings
- None yet. The decisions in the spec are the builder's; the owner may change any of them.

## Tests
- Vitest: order, counts and dates sent as the whole list; the same charge twice; server errors on their line; the warning before a line with a suffix goes; the numbers' conflict message; labels from another state show no "TRN".
- `Infrastructure.IntegrationTests/Arrests/`: the tag and the filter (Class B, Class C with and without family violence, another state, a number present), and the search by each number, hidden for an arrest the reader may not see.
- Playwright: add to an existing arrest spec, at phone and desktop width; the axe crawl over the section.

## Migration
None expected. If the filter needs an index, it is additive.
