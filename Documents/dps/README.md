# Texas DPS offense code list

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
- An administrator imports a list into a real agency from **Admin > Charges > Import DPS list**.
- The importer (`Shared.Infrastructure/Charges/DpsOffenseCodeWorkbookReader.cs` and
  `Modules.Records.Application/Charges/Commands/ImportDpsOffenseCodes/`) never edits an imported row. A code
  a newer list changes or drops is closed the day before that list's effective date and a new row is added,
  so arrests keep the code and literal valid on their offense date.

## Not in this file

- **NIBRS codes.** DPS publishes the Texas UCR offense code mapping separately. Imported rows have no NIBRS
  code until that mapping is loaded.
- **Effective dates per row.** The workbook carries only the version. The list effective date is taken
  from the DPS page (`DpsOffenseCodeListVersions`).
- **Ordinances and most fine-only traffic offenses.** These stay agency-defined rows.

## Updating to a new version

DPS reissues the list after each legislative session (new laws mostly take effect September 1 of
odd-numbered years). Download the new `vNNoffensecodes.xls` and the changes workbook, check the effective
date on the DPS page, add the version and date to `DpsOffenseCodeListVersions`, add the file here, point the
UI project's `SeedData` link and `DpsOffenseCodeSeedFile` at it, and update this README.
