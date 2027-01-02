# Texas DPS offense code list and UCR offense code table

`v20offensecodes.xls` is the Texas Department of Public Safety offense code list, **Version 20**,
exactly as published on the DPS Crime Records "Appendix K - Offense Codes" page
(`https://www.dps.texas.gov/section/crime-records/appendix-k-offense-codes`, file
`/administration/crime_records/docs/cjis/v20offensecodes.xls`). Downloaded 2026-11-22. Do not edit it.

| | |
|---|---|
| Version | 20, effective 2025-09-01 (DPS page); workbook last saved 2025-12-08, after the 12/04/2025 changes |
| SHA-256 | `2217836ae3f8ba1d0fade7e3be92aff2c2d33d2254f8c9102e4f1c06012ef6f7` |
| Rows | 2,704 offense codes, repeated on three sheets (code, alphabetical and statute order) |
| Columns | Code (8 digits), Literal, Citation, Statute (DPS abbreviation), L/D (level/degree) |

L/D values: `FX` capital, `F1`/`F2`/`F3` felony degrees, `FS` state jail felony, `F*` felony with the degree
set by the statute, `MA`/`MB`/`MC` misdemeanor classes, `M*` misdemeanor with the class set by the statute.
The `MC` rows with statute `X` are the generic Class C codes (`23999999 THEFT CLASS C` and so on).

## How it is used

- The demo agency imports it on startup (`DemoDataset`), once, through `ImportDpsOffenseCodesCommand`.
- An administrator imports a list into a real agency from **Admin > Charges > Import DPS files**.
- The importer (`Shared.Infrastructure/Charges/DpsOffenseCodeWorkbookReader.cs` and
  `Modules.Records.Application/Charges/Commands/ImportDpsOffenseCodes/`) never edits an imported row. A code
  a newer list changes or drops is closed the day before that list's effective date and a new row is added,
  so arrests keep the code and literal valid on their offense date.

## Not in this file

- **NIBRS codes.** These come from the UCR offense code table below.
- **Effective dates per row.** The workbook carries only the version. The list effective date is taken
  from the DPS page (`DpsOffenseCodeListVersions`).
- **Ordinances and most fine-only traffic offenses.** These stay agency-defined rows.

## Updating to a new version

DPS reissues the list after each legislative session (new laws mostly take effect September 1 of
odd-numbered years). Download the new `vNNoffensecodes.xls` and the changes workbook, check the effective
date on the DPS page, add the version and date to `DpsOffenseCodeListVersions`, add the file here, point the
UI project's `SeedData` link and `DpsOffenseCodeSeedFile` at it, and update this README.

# Texas UCR Offense Code Table (NIBRS mapping)

`txucroffensecodetable.xlsx` is the DPS **Texas UCR Offense Code Table**, exactly as published on the DPS
Crime Records "NIBRS Technical Documentation" page
(`https://www.dps.texas.gov/section/crime-records/nibrs-technical-documentation`, file
`/sites/default/files/documents/ucr/documents/txucroffensecodetable.xlsx`). Downloaded 2026-11-22. Do not edit it.

| | |
|---|---|
| Revision | Published for offense code list Version 20; page says "Updated as of 5/4/2026"; sheets named `12.2025` |
| SHA-256 | `e79f53b427f38b55d6d246b343ff0341a506929a6882a7f991db1a9efa646a9b` |
| Sheets | Information (legend), NIBRS Offense Codes, Updates 12.2025 (new, changed and discontinued codes), TX Code Table 12.2025 |
| Mapping | TX Code Table: the same 2,704 codes as Version 20, columns Offense Code (a number, so leading zeros are lost), Literal, Citation, Statute, L/D, NIBRS Offense Code |

The NIBRS cell is typed by hand. DPS describes it as a guideline ("agencies might interpret offense codes
differently"). It holds:

- One NIBRS code (`220`), or several (`13A, 13B`; `23A, 23B, ... 280`). With several, the incident facts
  decide which one applies.
- `999 - see information tab`: not reportable under UCR guidelines (100 codes).
- `LAD - see information tab`: Class C offenses, a local agency decision (the 43 generic Class C codes).
- `LOTR`: a Group B lesser offense, reported only when no higher offense is.
- A few mixed or conditional cells (`510, LAD`, `26A, 999`, and a victim-age rule for 22.011(b)(12)).

Separators and case vary (`64A,64B/40A`, `90z`, a trailing comma).

## How it is used

- `ImportDpsNibrsMappingCommand` (Admin > Charges > Import DPS files, or the demo on startup) applies it to
  the current DPS rows. A row with one code gets that code as its `UcrCode`, NIBRS group and crime against.
  A row with several keeps them as candidates (`NibrsCandidateCodes`) and an empty `UcrCode`. The DPS
  literal, statute and level are not touched.
- The mapping is not versioned: re-importing a revised table overwrites it.
- The records schedule reads it too, once and by hand: the retention band of each NIBRS code in Texas
  (`Modules.Records.Domain/Retention/TexasRetentionSchedule.cs`, 1.20R) is the gravest level this table has under it.
  `TexasOffenseBandTests` works it out again from the file, so a revised table that moves a code fails the build: correct
  the bands with it.
- Rows are matched on the DPS code and must agree on statute and level. The two DPS files are maintained
  separately and disagree on five Version 20 rows. Each of these is mapped and reported as a note:
  - 22990014 and 64110043: subsections (A) and (B) of PC 30.04(d)(3) are swapped.
  - 26070337: a typo, PROCEEEDS, is fixed in the table.
  - 36190007: PC 21.17(d) in the table, 31.17(d) in the list.
  - 73990759: CCP 2B.0110(b) in the table, 2B.0770(b) in the list.
- The table also gives citations as numbers, so trailing zeros are lost (TC 154.52 for 154.520). That is not
  treated as a difference.
