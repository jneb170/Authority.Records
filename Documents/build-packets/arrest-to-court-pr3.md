# Arrest to court PR 3: the custody section and the arrest types, on the server

**Spec:** [Arrest to court](../specs/arrest-to-court.md), Progress line "PR 3: the custody section and the arrest types"
**Base:** arrest to court PR 2 (#873, 22 December 2026)
**Risk, model, effort:** a migration, statutory clocks and a NIBRS mapping, all on the `next-steps` skill's `xhigh` list → Opus `xhigh`
**Review:** up to three rounds: Sonnet `high`, then Opus `xhigh`, whose brief has a section on the clocks and on what an agency outside Texas is shown; `security-review` first
**Size:** L
**Depends on:** arrest to court PRs 1 and 2, both built
**Collides with:** `SettingsCatalog` and `ConfigurationKeys` with every build that adds a setting; `PicklistDefaults.cs`; the interface engine's PRs 12 to 20 (1G.0), which read the custody answer. Items 6 (juvenile custody) and 12 (probable cause affidavit) build on this one

## Scope
Findings P8 and P9 of the Patrol review.
- **Where the arrested person went (P8).** One answer per arrest, from a fixed list: taken to jail, cited and released, released without charges, held at a hospital, turned over to another agency. An emergency detention is not an arrest and is not on the list; a child's custody is item 6's. The interface engine's booking message reads this answer ([1G.0, D26](../specs/1G.0-interface-engine.md#decisions-taken)), so its codes are fixed, not a picklist.
- **The custody record**, beside the arrest as the tracking numbers are ([D4](../specs/arrest-to-court.md#decisions)): the jail (a picklist, `BookingFacility`, agency-defined), when booked, when seen by a magistrate and by whom, when and how released, whether the probable cause affidavit is written (item 12 replaces the tick with the document), whether the person is a foreign national, of which country, and when the consulate was told. The transporting officer is the arrest's officer of record, not a new field; the booking number is PR 1's. Bond, holds and housing stay with 1.22.
- **The clocks**, worked out from the arrest's instant and shown, never stored: the magistrate (48 hours), and the release limits for an arrest without a warrant where no magistrate has found probable cause (24 hours for a misdemeanor, 48 for a felony). Hours, and when they turn amber, are settings whose defaults come from `StateProfile`; a state with none on file shows elapsed hours and no limit. Texas may be set stricter, not looser.
- **Two filters on the arrests list, on the server**: "Magistrate due" (not yet seen, and past the amber hours) and "Held past a limit" (past the magistrate or a release limit, neither seen nor released). The list is paged by the server, so each is a parameter of `GetArrestsPageQuery`, its endpoint and its export, asked in the query from cutoff instants worked out once from the settings, never by reading every arrest. PR 4 only shows them.
- **The arrest types (P9).** New agencies start with: on view, warrant, warrant from another agency, turned self in, summons or citation, other agency. "Custodial" and "Probable cause" are no longer defaults, because they say how a person was held or why, not how the arrest came about. **An agency that has them keeps them**: no row is changed or switched off. The NIBRS map gets the new values.

## Read first
- [Texas arrest to court](../../.claude/skills/texas-arrest-to-court/references/statutes-and-deadlines.md): the arrest, magistrate and release rows (CCP 14.06, 15.17, 17.033). **Check each again at the source before it becomes a default**; [What the sources say](../specs/arrest-to-court.md#what-the-sources-say) has the copies a session can reach.
- `Modules.Records.Domain/Entities/ArrestTracking.cs`, `Modules.Records.Application/Arrests/Tracking/ArrestTrackingRequests.cs` and `Shared.Infrastructure/Persistence/Configurations/ArrestTrackingConfiguration.cs` (PR 1): the closest model, whole.
- `Modules.Records.Domain/Common/PicklistDefaults.cs:20-35` (`ArrestType`), `Modules.Records.Domain/Common/NibrsSettings.cs:80-165` (`NibrsArrestTypeMap`), `Modules.Records.Application/Nibrs/Arrestees/NibrsArresteeSources.cs:30-90` (how a type becomes the arrestee's NIBRS type).
- `Modules.Records.Domain/Common/AgencyStates.cs` (`StateProfile`): where a state's hours go.
- `Modules.Records.Application/Arrests/Commands/SaveArrestPage/SaveArrestPageHandler.cs:125-150` (`EnteredRecordTime`): every typed time here is read the same way, in the arrest's zone, and must not come before the arrest or after now.

- `Modules.Records.Application/Arrests/Tracking/ArrestsLackingNumber.cs` (PR 2), whole: one rule asked three ways (the list's filter, the flag on its rows, the day on the arrest's page), a setting that switches it on, and why an archived arrest is not asked.
- `ArrestReportDays` in `SettingsCatalog.cs` (area "Arrests", which the hours here join) and in `StateProfile` (`ArrestReportDays`, `ArrestReportAuthority`): a bound with a value in Texas and none elsewhere, stricter allowed and looser refused.

## From PR 2, as built
- A setting bounded by the state (`StricterIs`) with no value in a state is allowed (`SettingDefinition.RegionCounts`); the catalog tests skip the comparison there.
- A new property on `ArrestDto` moves the counts in `CourtOrderReturnPackageContentTests`, which asks whether the court's copy shows it.
- State wording comes from the server (`labels` on the tracking answer), so the screens hold no Texas word. Send the clocks' names, limits and the law they rest on the same way: PR 4 shows them.
- The section's save takes no lock and has its own version. On a conflict the form keeps what was typed, so answer the `concurrency` code and one code per field, as `arrest.tracking.*` does.

## Files
**Create**
- `Modules.Records.Domain/Entities/ArrestCustody.cs` (new), its event, its configuration, `Modules.Records.Application/Arrests/Custody/ArrestCustodyRequests.cs` (new).
**Change**
- What PR 1 changed for `ArrestTracking`: `IApplicationDbContext`, `AppDbContext`, five test contexts, `DeletedRecordCatalog`, `CourtOrderStoreCatalog`, `ReviewFreezeCoverageTests`, `RecordRemainderBuilder` (the court's copy), the arrest print, the filing packet (custody at filing can start from the answer), `CourtOrderExecutorHarness`.
- `PicklistTypes`, `PicklistDefaults`, `NibrsSettings`, `ConfigurationKeys`, `SettingsCatalog`, `StateProfile`; `Modules.Records.UI/Api/ArrestApiEndpoints.cs` (`GET` and `PUT /arrests/{id}/custody`, and the list's two filters).
- `Modules.Records.Application/Arrests/Queries/GetArrestsPage/` (the query and `GetArrestsPageHandler.cs:25-60`, where `TrackingMissing` is the filter to follow) and `Modules.Records.UI/Api/OutputApiEndpoints.cs` (the export takes the same filters).

## Settle in the spec first
1. **Is the answer part of the report?** Recommended: no, as the numbers are not (D4), because it is known hours after the report and changes; but it raises its own event with the old and new answer, since the jail is told by it.
2. **Citation and release and NIBRS.** An arrest type "summons or citation" and the answer "cited and released" can disagree. Recommended: the page warns, nothing is changed by the system.
3. **Which consulates must be told whether or not the person asks** is a State Department list that changes. Recommended: do not store the list; ask for the country and show the general rule with a link, unless the list is read at its source and dated.
4. **Whether a nationality is printed.** Recommended: on the arrest print yes, on nothing released to the public.

## Owner rulings
- P8 and P9 as reviewed, 19 December 2026 (`Documents/build-packets/README.md`'s rule applies: the spec's decisions are the builder's until the owner rules).

## Tests
- Domain: each clock at its edge, across a daylight-saving change, with a time unknown (count from the day's start and say "at least"), and after the person is released or seen.
- Integration: each filter at its edge, with an arrest the reader may not see left out, and the export giving the same rows; a Texas agency, one of another state (no Texas statute, no limit), a stricter setting, a looser one refused; an existing agency's arrest types and its NIBRS submissions unchanged by the start-up; a new agency's seed.
- PostgreSQL: the image before this one still writes an arrest on the migrated database.

## Migration
One, additive (`ArrestCustodies`); no column of an existing table changes.

## Split
If it grows: 3a the custody record and its clocks (Opus `xhigh`), 3b the arrest types and the NIBRS map (Opus `high`). They share only the spec.
