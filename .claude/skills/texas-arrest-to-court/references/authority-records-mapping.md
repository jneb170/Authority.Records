# Mapping onto Authority.Records

The "today" statements were checked against the code when written. Re-check before
relying on them. The proposals are not built.

## Contents

- [What exists](#what-exists)
- [Gaps](#gaps)
- [Charge catalog redesign](#charge-catalog-redesign)
- [Arrest additions](#arrest-additions)
- [Juvenile handling](#juvenile-handling)
- [Settings, not constants](#settings-not-constants)
- [Build order](#build-order)
- [Tests](#tests)

## What exists

| Area | Code | State |
|---|---|---|
| Charge catalog | `Charge` aggregate (`Modules.Records.Domain/Entities/Charge.cs`): legacy `OffenseName`, `UcrCategory`, `NibrsGroup`, `CrimeAgainst`, `UcrCode`, `ChargeLevel`, `StateClass`, plus (2026-11-22) `OffenseLevel` (capital to Class C, from the DPS L/D codes), `StatuteCode`, `StatuteCitation`, `DpsOffenseCode`, `EffectiveFrom`/`EffectiveTo`, `DpsListVersion`, and NIBRS mapping fields: `NibrsMappingKind`, `NibrsCandidateCodes` and `NibrsMappingText`. Every row also records `State`, the state whose law it follows (2026-11-25): the seed's state, Texas for DPS rows, or the agency's state for a row an administrator adds. Pickers and the link handlers offer only the agency's own state's rows, and outside Texas a row may carry only `FelonyUnspecified` or `MisdemeanorUnspecified`. Agency-defined rows seeded from `Documents/charges.tx.json`; DPS rows imported from `Documents/dps/v20offensecodes.xls` by `ImportDpsOffenseCodesCommand`, with NIBRS codes from `Documents/dps/txucroffensecodetable.xlsx` by `ImportDpsNibrsMappingCommand` (Admin > Charges > Import DPS files; the demo imports both on startup) | Statute, degree, DPS code and effective dates done. DPS rows are read-only and versioned (closed, never edited). Pickers filter by the record's offense date. NIBRS mapping done; rows with several candidate codes leave the choice to the incident's offense entry, and agencies cannot yet override a DPS row's mapping (needed for `LAD` Class C rows). Still missing: a source attribute beyond "DPS or agency", fine-only flag separate from level, cite-and-release policy list |
| Arrest | `Arrest`: `NameId`, `ArrestedAt`, `ArrestNum`, `ArrestTypeId`, `PrimaryIncidentId`, `LocationId`, `IsFinalized`; `ArrestNameSnapshot` with identifiers and descriptors as of arrest; `ArrestChargeLink` (arrest, charge, who linked, when, and since 2026-12-22 its place, counts, offense date and family violence); `ArrestTracking` beside it (booking number, TRN, SID, and a TRS for each count of a charge line); `ArrestsLackingNumber` says which arrests lack a TRN the state is to be sent, by the `ArrestReportDays` setting; since 2026-12-23 `ArrestCustody` beside it (where the person went, jail, booked, medical release, magistrate, probable cause found, release, affidavit written, foreign national and consulate) with the 24 and 48 hour clocks (`ArrestCustodyClocks`, `ArrestsHeld`) by the agency's settings, and for a juvenile the answers, parts and clocks of their own (`JuvenileCustody`, `JuvenileCustodyClocks`); since 2026-12-28 `ArrestAffidavit` and `ArrestAffidavitFile` (the probable cause affidavit, sworn and kept) | No bail or warrant fields, no 17.033(c) postponement. A charge line has no attempt or conspiracy code, warrant reference or status |
| Citation | `Citation` with `CourtId`, `IssueDate`, `IsIssued`; `CitationOffenseDetails` (violation section, speed and zone, court appearance date and location, signatures, bond notes); `CitationTexasDetails`; `CitationVehicle`; `CitationViolationFlag`; a Texas citation PDF | The richest of the three. Since issue #124 `Citation.Issue` refuses until the elements in `CitationIssueRequirements` are present (name and address, offense, date/time/place, officer, court and court address, appearance after the issue time), plus the agency's `CitationIssueRequiredFields` (default: statute and section, officer ID) and `CitationMinimumDaysToAppearance` (default 10); the PDF marks drafts "not valid". `CitationOffenseDetails.DefendantDemandedEarlierHearing` records that the defendant demanded an earlier hearing (Transp. Code 543.006(a)): where the state profile has that exception (Texas), the appearance is then not held to the minimum days, on issue or in the issued-citation warning, and only has to be after the issue time; elsewhere the page does not offer it and the server does not keep it. The Texas PDF prints the art. 14.06(b)(4) notice (agency wording via `CitationFineAlternativesNotice`, default citing art. 45A.252) and the (5) admonishment word for word (#196). Other required notices (the TMCEC checklist) have not been reconciled |
| Person | `Name.DateOfBirth`; snapshots copy it | `JuvenileRule` (`RecordRestrictions.cs`) decides who is a juvenile for the conduct (the restriction, by `AdultCriminalAge`) and who was taken into custody as one (`IsInCustodyAsOne`) |
| Mugshots | `Mugshot`, `MugshotLink` | No recorded basis is asked for a juvenile's |

## Gaps

In order of how much they block a Texas agency:

1. The charge catalog cannot express a Texas charge (statute, degree, DPS code).
2. (Built 2026-12-22, but for attempt or conspiracy: `Documents/specs/arrest-to-court.md`.) Arrest charges
   cannot carry the facts state reporting and the prosecutor need.
3. (Built 2026-12-22.) No tracking number or state ID number on an arrest.
4. (Built: the restriction with roadmap 1.3; the custody record and its screens on 2026-12-23: `Documents/specs/juvenile-custody.md`.)
   No juvenile workflow or restriction. Still missing: destruction under 58.001(c), the school notice (CCP 15.27), the basis for
   photographs and fingerprints.
5. (Built 2026-12-23, but for bail: `Documents/specs/arrest-to-court.md`, PRs 3 and 4.) No record of magistration,
   bail or release, so the agency cannot show it met its deadlines.
6. Printed citation notices unverified against current law.

## Charge catalog redesign

Target attributes are listed in `offense-codes-and-criminal-history.md` ("What a charge
catalog row needs"). Migration approach:

- **Add, do not replace, columns** on `Charge`: statute source, statute citation, level
  (an enumerated code covering Class C to capital and unclassified), DPS offense code,
  fine-only, effective from and to, list version, agency-defined. Keep `UcrCode` as the
  NIBRS code. Follow the expand-and-contract rule in the `production-operations` skill;
  existing arrests and citations link to existing rows.
- **Import the DPS file** with a repeatable importer that upserts on DPS code plus
  version, closes rows that disappear in a new version and never edits a closed row.
  Record the file's version and date. The file must be downloaded from DPS by a person
  and committed or uploaded; do not have the build fetch it.
- **Keep the generic rows for the demo** unless a real DPS file is loaded, and mark
  them agency-defined. The demo seeder depends on names such as "Theft Under $100".
  A generic row being replaced by specific ones is retired, not deleted: it stays in
  `Documents/charges.tx.json` with `"isActive": false`, so the seed writes it (or, on a
  re-seed, turns it) inactive and records linked to it still resolve, while pickers and the
  link handlers no longer offer it for a new link. A record keeps it when saved again, and a
  case filing may carry it over from the defendant's own arrest or from a returned filing
  against the same defendant that it refiles. Since issue #210
  the generic "Fraud" row (no statute, NIBRS 26A) is retired this way and replaced by Credit
  Card or Debit Card Abuse (PC 32.31, DPS 26050014, state jail felony, NIBRS 26B) and
  Fraudulent Use or Possession of Identifying Information (Fewer Than 5 Items) (PC
  32.51(c)(1), DPS 26040042, state jail felony, NIBRS 26A),
  each the statute's base grade, from the DPS list and the Texas UCR Offense Code Table
  (2026-11-26). The same issue added Failure to Identify (Refusal After Arrest): PC
  38.02(a), Class C, citation eligible under CCP art. 14.06(b), NIBRS 90Z, and no DPS code,
  because the DPS list has none for it and the owner chose that over the generic `48999999
  OBSTRUCT POLICE CLASS C`. On 2026-11-26 the owner decided the same for a detained driver's
  refusal, typically at a traffic stop: Failure to Identify (Refusal by Detained Driver), PC
  38.02(b-1), Class C, citation eligible, NIBRS 90Z (the Texas UCR table maps its Class B grade,
  48990031, to 90Z), no DPS code. (b-1) took effect 2023-09-01 (S.B. 1551), and the row carries that
  date as its `effectiveFrom`, so pickers do not offer it for an earlier offense date. Neither refusal row has a row of its own for its Class B grade
  ((d)(1) for a fugitive, (d-1) for a driver who gave a false name): those depend on facts shown
  at trial, the Class B row covers them, and the DPS list has codes for both. The Class B
  "Failure to Identify" row (no statute; Class B is the grade of false information,
  38.02(b)) keeps its name and its links; pickers tell the three apart by their names and by
  the level and statute shown beside each. It names no statute, so a statute search ("PC
  38.02") does not find it, while a name search finds all three. Where a row has no DPS code,
  nothing prints one: pickers and record pages leave it out, the printed incident and arrest
  reports leave its DPS code cell empty, the filing packet shows "—" in its DPS column (or
  drops the column when no charge has a code), and the citation prints only the statute.
  Post-MVP item 8 (2026-12-20, `Documents/specs/class-c-charges.md`) added the same way 22 Class
  C rows a patrol officer writes most: 18 traffic rows (statute code `TRC`, the DPS list's name
  for the Transportation Code, whose `TC` is the Tax Code; no NIBRS code), assault by threat and by
  contact (PC 22.01(a)(2), 13C; (a)(3), 13B), criminal mischief under $100 (PC 28.03(b)(1)(A),
  290) and a minor's consumption of alcohol (ABC 106.04, 90G), each at its base grade, citation
  eligible and with no DPS code; and it gave the nine Class C rows already there their statutes,
  so every Class C seed row cites one. The texting row carries `effectiveFrom` 2017-09-01. The
  seed now has 55 rows, one of them retired. It runs once on an empty catalog in the demo; an agency seeded
  earlier gets the change only when the seed is run again (a demo reset; the Test Data page's Seed button went with classic A3).
- **Pickers search by literal, statute citation and code,** show the level, and hide
  rows not effective on the offense date. For a picker the search also reads shorthand and a value and
  orders by the agency's use (`Documents/specs/charge-search.md`); rows that cite a statute come before those that
  cite none only where nothing else parts them (Admin > Charges keeps the order by name: `SearchChargesQuery.StatuteFirst`),
  and the picker (React `ChargePicker`; the classic `ChargeSearchModal` went in classic retirement B11b) say "no statute" on a
  row that cites none: one with no section, such as the seed's generic "Burglary" (Felony,
  degree per statute) or an agency row typed without one, or a DPS generic Class C code,
  whose statute is the list's `X` and citation `CLASS C` (`ChargeStatutes`,
  `ChargeDto.CitesStatute`; write-flow audit item 6, 2026-11-30). It is the rule by which a
  citation prints and counts a charge's statute (`CitationChargeStatutes`), so the picker and
  the citation agree. Those rows stay offered: a
  Class C offense has no DPS code of its own, and the demo stories link the seed rows. When a
  broad word ("theft") matches more rows with a statute than the picker's cap of 100, up to 20
  places are kept for the rows without one (`SearchChargesHandler.NoStatuteReserve`). Only the
  order and the picker's label change; the catalog's data, a record's charge list and the
  prints are as before.
- `IsCitationEligible` becomes derived from fine-only plus the agency's cite-and-release
  policy list, with an override.
- The charges admin page is gated to `Admin` and `Supervisor` today. Imported state rows
  should be read-only; only agency-defined rows are editable.

## Arrest additions

Per arrest: arrest basis (warrantless or warrant, with warrant number and court),
tracking number (TRN), state ID number, custody disposition and times (booked where,
released when and how, cited and released), magistration (magistrate, time, probable
cause found), bail (type, amount, conditions), emergency protective order (issued,
expiry; since roadmap 1.18 an order is its own record, `ProtectionOrder`, with the Texas
types and their statutory durations as advisories, so the arrest only needs to link to it,
which 1.18's PR 3 adds), jail observations. The probable cause affidavit is built (`ArrestAffidavit`,
`Documents/specs/narrative-kinds.md`): written, printed, signed on paper, marked as sworn and kept.

Per arrest charge, turning `ArrestChargeLink` into a real charge instance: offense date,
counts, family violence flag, attempt or conspiracy, tracking suffix (TRS), warrant
reference, and status (filed, accepted, declined, disposed) once case filing exists.

Guidance (built in arrest to court PRs 1 and 3 but for bail, the emergency protective order and the jail observations):

- Group magistration, bail and release as an owned "custody" section or child entity so
  the arrest aggregate does not become a flat list of thirty nullable columns.
- Almost none of it is required to save. Requirements apply at finalisation, and several
  values arrive after finalisation from the jail; allow post-finalisation entry of those
  specific fields with audit, without reopening the arrest.
- `IsFinalized` exists. Decide which checks finalisation performs: charges present, each
  charge's level known, TRN present or a recorded reason, juvenile route chosen.
- Raise domain events for the additions and keep identifiers such as the state ID number
  out of event payloads where they are not needed.

## Juvenile handling

Guidance. Built on 2026-12-23 but for the third point and the "unknown" of the first
(`Documents/specs/juvenile-custody.md`):

- A domain service computes juvenile status from date of birth and offense date using
  configured ages. Unknown date of birth yields "unknown", which must be resolved before
  finalisation.
- The arrest page switches to the juvenile variant: custody vocabulary, parent
  notification fields, processing office times, referral or release outcome.
- Mugshot and fingerprint attachment requires a recorded basis.
- The record gets the Juvenile restriction from `agency-structure-and-permissions` (built, roadmap 1.3).

## Settings, not constants

Use the agency configuration mechanism that exists (`AgencyConfiguration`,
`ConfigurationKeys`, `SettingsCatalog`, the Admin Configurations page; a value a region may
hold declares the region layer, roadmap 3.11). Candidates:

| Setting | Default to seed (check the tag in the reference file first) |
|---|---|
| Juvenile minimum and maximum age | 10 and 16 (verified 2026-11-22) |
| Magistration warning and limit, hours from arrest | Agency choice below the limit, and 48 (verified 2026-11-22) |
| Probable cause release thresholds, misdemeanor and felony | 24 and 48 hours (verified 2026-11-22) |
| Juvenile processing office limit, hours | 6 (verified 2026-11-22, again 2026-12-23). Built as `JuvenileProcessingHours` |
| Juvenile referral window before destruction, days | 10 (verified 2026-11-22, again 2026-12-23). Built as `JuvenileReferralDays`, a reminder only |
| Criminal history reporting threshold, days from arrest | 7 (verified 2026-11-22) |
| In-custody filing warning, days | Prosecutor's intake rule |
| Cite-and-release offense list | Empty until the agency sets policy |
| Citation notice texts, with effective dates | From the current statute and the municipal courts checklist |
| Minimum days to court appearance on a citation | 10 for traffic notices to appear (verified 2026-11-22). Built as `CitationMinimumDaysToAppearance` (0 to 60; a value under the state's floor reads as the floor), applied to every citation because the record cannot reliably tell a traffic citation from another. An issued citation is not re-checked against the setting; one under the state's floor gets a warning, which recording the defendant's demand for an earlier hearing clears (#124). The demand waives the agency's minimum too, since that minimum is never below the floor. Only where the state profile has the exception (`StateProfile.CitationMinimumWaivedOnEarlierHearingDemand`, Texas); elsewhere the page does not offer the demand and the agency's minimum holds |

State defaults belong in a Texas profile applied when a jurisdiction's state is TX
(`Jurisdiction.State` exists), so another state could be added without forking code.

## Build order

1. **Charge catalog attributes and DPS import** (done 2026-11-22, NIBRS mapping included). Unblocks everything else and improves
   the demo immediately: real statute citations and degrees.
2. **Arrest charge instance facts,** then TRN, TRS and state ID (built 2026-12-22, screens included), then
   the reporting queue (1G.4).
3. **Custody section** on the arrest with elapsed-time display from settings.
4. **Citation notice reconciliation** against the current checklist; versioned notice
   texts.
5. **Juvenile determination and workflow,** together with the Juvenile restriction.
6. **Filing fields,** with the case management work (built 2026-11-22: `CaseFiling`, the art. 2A.209 disclosure statement and the in-custody filing setting; see `investigations-case-management`).

## Tests

- Catalog import: idempotent re-import; a new version closes and adds rows without
  altering rows linked to existing arrests; picker respects the offense date.
- Juvenile determination at the boundaries: the day before and the day of the 17th
  birthday, measured at the offense date; offense date before date of birth; unknown date
  of birth.
- Elapsed-time calculations across daylight saving changes in the agency's time zone, and
  with the arrest time stored in UTC.
- Finalisation rules: missing TRN requires a reason; juvenile arrests cannot enter the
  adult reporting queue.
- Reportability: Class C not reportable unless the family violence flag is set.
- Changing a setting changes the thresholds without a deploy, and a record keeps the
  notice text version it was printed with.
