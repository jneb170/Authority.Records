# Post-MVP 11 PR 1: find a charge by what officers type

**Spec:** none yet: this PR writes `Documents/specs/charge-search.md` (new) from "Decided for the builder", with an "As built" section, as `Documents/specs/class-c-charges.md` has. Queue item P10
**Base:** `b3d467c2` (24 December 2026)
**Risk, model, effort:** what an officer charges starts here, but nothing is chosen for them; one small table → Fable 5.2 `high` (the owner's plan of 24 December); if built after that, Opus 5.6 `high`
**Review:** up to three rounds (a migration): round 1 Opus 5.6 `xhigh`, one round not on Opus
**Size:** M, one PR
**Depends on:** nothing unmerged
**Collides with:** post-MVP 12, 14 and 17 only in the shared files named in the [index](README.md#post-mvp-items-11-12-14-and-17); 4.13 PR 6 and PRs 10 to 13 call `ChargePicker`: its props do not change here, so either order works

## Scope
Finding a charge by shorthand, statute or value, in the agency's own order, in the picker every record uses. Not: loading charges, bond or fines.

## Owner rulings
The owner answered every question about this item on 24 December: [rulings](../rulings/charge-search.md). No question is open.

## What master has
One search serves every picker (offenses, arrest lines, citations, filings, warrants, stops, report filters) and the admin catalog: `SearchChargesHandler`. A "PC 30.02" term is the code plus the *start* of the citation, so "PC 31.03" also lists 31.035; a bare "31.03" is only text found anywhere; every other word must be found somewhere in the row. Rows that cite a statute come first, then by name. Not built: shorthand, use, a section match, a value. So BMV, UUMV, POM, FV, DWLI, FSRA, "shoplift", "resisting arrest" and "speeding" find nothing, "PI" lists kidnapping first (the letters are in the word), and "theft" starts with burglary.

## Decided for the builder
1. **Shorthand.** A supplied list per state, in code, reached through `StateProfile`; Texas has one, every other state none. An entry is the typed words and what they mean: DPS codes, or a statute code and section, or both. The agency adds its own, or switches a supplied one off, in the new table; an agency's row with the same words replaces the supplied one. Matching ignores case, dots and spaces at the ends, on the **whole term**, or on its first word when a later word narrows the result ("BMV rail"). Shorthand adds rows; it never hides the ordinary matches, which follow.
2. **A statute is matched on the section, not on its letters.** "PC 31.03", "31.03", "31.03(e)" and "Sec. 31.03" match a citation equal to it or followed by "(": never 31.035. If nothing matches, the old prefix search answers, so "PC 31.0" still works. "TC 545.351" is tried as the Transportation Code (the DPS list writes TRC; its TC is the Tax Code) when no Tax Code row matches. 545.352 (what speed is evidence of speeding) leads to the 545.351 rows. These two are in the Texas list, not in the handler.
3. **Order**, for pickers only: exact statute or DPS code; shorthand; every word found at the start of a word in the name; the rest. Within a step: the agency's order (decision 4); then rows that cite a statute before those that cite none (today's rule, with `NoStatuteReserve` kept); then name. A name ending in "IAT" (300 rows of the list, many of them "previous conviction" forms; what the letters stand for: not verified) goes after the others of the same use.
4. **The agency's order**, three parts, so a new agency has a good list on its first day and the list then keeps following its work:
   - **Its own use, once there is enough of it:** a charge named on at least 10 of its records in the last 12 months, compared in doubling steps (10, 20, 40, 80 and so on), the higher step first. Fewer than 10 count as none: a few early arrests do not reshuffle the list, and the order never tells that one rare, perhaps sealed, case exists.
   - **Then the charges the agency moved up**, in its order, on the Charges screen. Nothing asks for it: the setup page's line about charges says it can be done, and skipping it is fine.
   - **Then the supplied starting order:** the Texas list's common codes (the value ladders and the first row of each shorthand), our judgment of what patrol charges most and not a statistic. Outside Texas there is none. These two also decide between charges on the same step of use.

   **It moves gradually and never between two searches:** the 12 months are whole days ending yesterday in the agency's zone, worked out once per agency per day (kept in memory until its next day, by the first search that needs it), so officers see the same order all day. A restart or a second instance works it out afresh, and may differ by what was entered since about earlier days: accepted, no stored snapshot. Charges on one step never swap on their numbers; one near the edge of a step may change place, at most once a day.

   Use is counted from the agency's own incident, arrest and citation charge links, by DPS code, else by statute and name, **never by row id** (a new state list closes rows and adds others), and dated by the **record's** date (arrested, issued, occurred), **never by `LinkedAtUtc`**: that is the moment of saving, so an import would make ten years of old charges look like this year's. The numbers are never returned.
   *A new agency's old records:* **no import carries charges today.** The only ones are the DPS list (the catalog itself), and the dispatch import; the legacy import is specified, not built (`Documents/specs/3.2-legacy-import.md`, its PR 6). When it is, a charge it matches to the catalog is an ordinary link and counts, if its record is of the last 12 months; one it cannot match ("Legacy charge, see original") never counts, so its row must not either.
5. **A value.** "theft 450", "shoplift $450" or "crim mischief 1,200": the words are searched without the number, and the row for that value comes first, marked "For a value of $450". A suggestion: nothing is chosen, and the officer's choice is not compared with it. Without a number, the common ladder rows come first, and the picker's help says "Add the value to see its grade". The amount is not stored, and not in the audit row's text beyond the term itself.
6. **A readable name** for the common rows ("Burglary of a vehicle" above BURGLARY OF VEHICLES), from the supplied list, as an added `readableName` on the search answer. The state's literal stays on the row, on prints, in filings and in state reports.
7. The admin catalog's order and search (`StatuteFirst` false) stay as they are.
8. **Ranking runs in memory** in a pure class over a light projection (id, name, codes, citation, level); the catalog of an agency is under 3,000 rows. Then the first `MaxResults` rows are read whole. No new query per typed word.

### The Texas list (what each must find)
Section titles read on the official text (tcss.legis.texas.gov, 24 December 2026); rows on the DPS list, version 20 (`Documents/dps/v20offensecodes.xls`). The abbreviations are common usage: **not verified against any source**, so each is easy to switch off.

| Typed | Finds first |
|---|---|
| BMV · BOH · BOB | PC 30.04(d), DPS 22990011 · PC 30.02(c)(2), 22990002 · 30.02(c)(1), 22990001 |
| UUMV, UUV · CT, "criminal trespass" | PC 31.07, 24110003 · PC 30.05(d)(1), 57070020 |
| theft, shoplift, shoplifting | the PC 31.03 ladder below |
| criminal mischief, crim mischief, graffiti (28.08 only) | the PC 28.03 ladder below |
| POM · PCS · POP, paraphernalia | HSC 481.121 · 481.115 to 481.118 · 481.125 |
| PI · DWI · DWI 2nd, DWI 3rd | PC 49.02 (the Class C seed row) · 49.04, 54040009 · 49.09, 54040010 and 54040011 |
| FV, AFV, "family violence" | PC 22.01 family rows: 13990031, 13990075, 13990076 |
| resisting, "resisting arrest" · evading · FTI | PC 38.03, 48010006 · 38.04, 48010017 · 38.02 |
| UCW · UPF · VPO, "protective order" | PC 46.02, 52030027 · 46.04, 52120009 · 25.07, 38990027 |
| "911", "interference 911" | PC 42.062, 53990010 |
| DWLI · speeding | TRC 521.457, its Class C seed row, then 54990067 · TRC 545.351 |
| FSRA · FSGI, "hit and run" | TRC 550.021 · 550.022 and 550.024 |
| MIP | ABC 106.05 |

**Ladders** (PC 31.03(e) and 28.03(b), read the same day; the steps are the same): under $100 Class C · $100 B · $750 A · $2,500 state jail · $30,000 third degree · $150,000 second · $300,000 or more first. By DPS code, since several rows share a citation ((e)(4)(A) is also livestock):
theft: seed row 31.03(e)(1), 23990191, 23990193, 23990194, 23990198, 23990201, 23990203; mischief: seed row 28.03(b)(1)(A), 29990042, 29990043, 29990044, 29990065, 29990070, 29990048.
Both sections grade some cases without regard to value (a firearm, from a person, livestock, metal, a fence, a catalytic converter, earlier convictions), and 31.03(f) raises a grade: so the suggestion carries the words "by value alone".

## Permissions, audit, settings
- Search keeps `charge.read` and `AuditKind.Reference`. The list is read with `charge.read` and changed with the permission the Charges screen's edits ask today, audited as `Admin`, naming the entry as its subject.
- No setting: the list is the choice. The configuration file (export and import) carries the agency's rows, by words and by DPS code or statute, never by row id.
- **State:** outside Texas the supplied list, the ladders and the TC rule are empty, and no DPS or Texas word is shown. An agency's own list works in any state.

## Must hold
- The state, active, citation-eligible and offense-date filters run first and unchanged: shorthand never offers a row `ChargeAvailability` would refuse. A list entry with no matching row is silent in pickers and marked "finds no charge" on the admin screen.
- `NibrsCandidateCodes` and the mapping are not read or written: the order must not steer a state report.
- A term is literal text (`SearchText.Escape`), lower-cased as `LowerAscii` does.
- No count, date or record leaves the handler.

## Read first
- `Modules.Records.Application/Charges/Queries/SearchCharges/SearchChargesHandler.cs:31-144` (`Handle`, `ToListAsync`, `ByNameAsync`, `StatuteTerm`) and `Modules.Records.Application/Charges/ChargeStatutes.cs:19-38` (`Cited`, `NotCited`).
- `Modules.Records.Application/Charges/ChargeAvailability.cs:20-114` (`EnsureOfferedAsync`, `EnsureInEffectAsync`).
- `Modules.Records.Domain/Common/AgencyStates.cs:54-81` (`StateProfile`, `HasDpsOffenseCodeList`).
- `Modules.Records.UI/Api/LookupApiEndpoints.cs:87-96` (`SearchChargesAsync`); `Modules.Records.UI/Api/ChargeAdminApiEndpoints.cs:102-125` (`SearchAsync`, `CreateAsync`).
- `web/src/components/ChargePicker.tsx:16-110` (`chargeSummary`, `ChargePicker`); `web/src/features/charges/ChargesScreen.tsx:85-281` (`Catalog`, `ChargeTable`).
- `Documents/specs/class-c-charges.md`, "Not in this PR".

## Files
**Create**
- `Modules.Records.Domain/Entities/ChargeSearchEntry.cs` (new): agency and kind: a shorthand (words, 60; what it means, up to 10 codes or sections; on or off), or a charge moved up (its code or statute and name; its place)
- `Modules.Records.Domain/Common/ChargeShorthands.cs` (new): the Texas list, common codes, readable names, ladders and the TC rule, reached by one `StateProfile` member
- `Modules.Records.Application/Charges/Queries/SearchCharges/ChargeRanking.cs` (new) and `ChargeUse.cs` (new) beside it
- `Modules.Records.Application/Charges/SearchEntries/` (new): the list, save, move and remove requests with validators
- `Shared.Infrastructure/Persistence/Configurations/ChargeSearchEntryConfiguration.cs` (new)
- `web/src/features/charges/ChargeSearchPanel.tsx` (new): shorthand, and the charges moved up

**Change**
- `SearchChargesHandler`, `ChargeDto` (`readableName`, `suggestedForValue`), `LookupApiEndpoints`, `ChargeAdminApiEndpoints`, `ApiContracts.cs`, `web/openapi/v1.json` (regenerated)
- `ChargePicker.tsx` (two lines per option; the value help), `ChargesScreen.tsx` (the panel)
- `Modules.Records.Application/CourtOrderRegister/CourtOrderStoreCatalog.cs`: the table as `NoPersonData`, as `NarrativeTemplates` is
- the configuration file: `Modules.Records.Application/Configurations/Transfer/`; the setup page's line on charges: `Modules.Records.Application/Configurations/Setup/GetAgencySetupDefaultsQuery.cs`

## Tests
- `ChargeRankingTests` (new, pure): every row of the table above against the real DPS list and the seed together (a test, not a claim: a code this packet has wrong fails here); "31.03" without 31.035; "TC 545.351" and "545.352"; the ladder at $99.99, $100, $749.99, $750, $2,499.99, $2,500, $30,000, $150,000, $300,000; "theft 450" with a comma, a dollar sign and cents; a bare "450".
- `Infrastructure.IntegrationTests/Charges/`: an agency with no records gets the starting order; a moved-up charge above it; 9 uses change nothing and 10 do; 45 against 41 changes nothing (one step), 41 against 39 and 80 against 45 do; a record saved at noon does not move the list until the next day; use survives a new list version; an old arrest linked today does not count; another agency's use and rows never count; a non-Texas agency; a switched-off and a replaced shorthand; the citation picker; an old offense date. `ChargeSearchOrderTests.cs` and `ChargeSearchPatternTests.cs` pass, changed only where decision 2 or 3 says so.
- `Modules.Records.UI.Tests/Api/ChargeAdminApiTests.cs`, `web/src/components/ChargePicker.test.tsx`, `web/e2e/charges.spec.ts`.

## Migration
One records migration: `ChargeSearchEntries`. No change to `Charges`.

## Not in this PR
Loading the seed's 33 Class C rows for a real agency (today only the demo loads `Documents/charges.tx.json`): until that exists, PI, speeding, MIP, DWLI and the under-$100 rows find nothing unless the agency adds those charges. Tell the owner in the final report. Defaults for bond or fines. Any AI.

## Also update
Strike item 11 in the queue note; delete this packet and its index row.
