# NIBRS flat-file record layouts

Source: FBI 2025.0 NIBRS Technical Specification (document date 06/16/2025), section 6
(figures 6-1 to 6-10) and section 2. Positions are 1-based and inclusive. Every record is
fixed length, initialised to blanks, one segment per line.

Where a figure shows only the first and last occurrence of a repeating group, the
positions in between are filled in here by arithmetic from the group width; those rows are
marked "(computed)". Rules for padding, justification and action types are in
`submission-specifications.md`. Valid values for each field are in `data-elements-1-22.md`
and `data-elements-23-52.md`.

## Contents

- [Segment levels and lengths](#segment-levels-and-lengths)
- [Common header (positions 1-37)](#common-header-positions-1-37)
- [Level 1: Administrative segment](#level-1-administrative-segment)
- [Level 2: Offense segment](#level-2-offense-segment)
- [Level 3: Property segment](#level-3-property-segment)
- [Level 4: Victim segment](#level-4-victim-segment)
- [Level 5: Offender segment](#level-5-offender-segment)
- [Level 6: Arrestee segment](#level-6-arrestee-segment)
- [Level 7: Group B Arrest Report segment](#level-7-group-b-arrest-report-segment)
- [Level 0: Zero Report segment](#level-0-zero-report-segment)
- [Error Data Set (EDS) record](#error-data-set-eds-record)
- [Warning Data Set (WDS) record](#warning-data-set-wds-record)
- [Implementation notes for this codebase](#implementation-notes-for-this-codebase)

## Segment levels and lengths

| Level | Segment | Segment length | Notes |
|---|---|---|---|
| 1 | Administrative | 0087 | 0088 with Cargo Theft; 0088 for federal agencies (line is 91 characters with the Judicial District Code, segment length stays 0088) |
| 2 | Offense | 0063 | 0071 when bias motivations 2-5 are sent |
| 3 | Property | 0307 | |
| 4 | Victim | 0129 | 0141 with LEOKA elements |
| 5 | Offender | 0045 | 0046 with offender ethnicity |
| 6 | Arrestee | 0110 | |
| 7 | Group B Arrest Report | 0066 | Federal line is 69 characters, segment length stays 0066 |
| 0 | Zero Report | 0043 | |

Texas adds Segment Levels 8 and 9, which go to DPS only. See `texas-reporting.md`.

## Common header (positions 1-37)

Levels 0 to 6 share this header. Level 7 differs from position 26 on.

| Position | Length | Field |
|---|---|---|
| 1-4 | 4 | Segment Length |
| 5 | 1 | Segment Level |
| 6 | 1 | Segment Action Type |
| 7-8 | 2 | Month of Submission |
| 9-12 | 4 | Year of Submission |
| 13-16 | 4 | City Indicator |
| 17-25 | 9 | ORI (DE 1) |
| 26-37 | 12 | Incident Number (DE 2) |

## Level 1: Administrative segment

| Position | Length | Field |
|---|---|---|
| 1-37 | 37 | Common header |
| 38-45 | 8 | Incident Date (DE 3) |
| 46 | 1 | Report Date Indicator (DE 3) |
| 47-48 | 2 | Incident Hour (DE 3) |
| 49 | 1 | Cleared Exceptionally (DE 4) |
| 50-57 | 8 | Exceptional Clearance Date (DE 5) |
| 58-87 | 30 | Exceptional Clearance Offense Code #1-#10, 3 characters each. Used only by Time-Window submissions; error 159 requires these positions to be blank unless the action type is W |
| 88 | 1 | Cargo Theft (DE 2A), optional |
| 89-91 | 3 | Federal Judicial District Code (DE 1A), federal agencies only |

## Level 2: Offense segment

| Position | Length | Field |
|---|---|---|
| 1-37 | 37 | Common header |
| 38-40 | 3 | UCR Offense Code (DE 6) |
| 41 | 1 | Offense Attempted/Completed (DE 7) |
| 42 | 1 | Offender Suspected of Using #1 (DE 8) |
| 43 | 1 | Offender Suspected of Using #2 (computed) |
| 44 | 1 | Offender Suspected of Using #3 |
| 45-46 | 2 | Location Type (DE 9) |
| 47-48 | 2 | Number of Premises Entered (DE 10) |
| 49 | 1 | Method of Entry (DE 11) |
| 50 | 1 | Type Criminal Activity/Gang Information #1 (DE 12) |
| 51 | 1 | Type Criminal Activity/Gang Information #2 (computed) |
| 52 | 1 | Type Criminal Activity/Gang Information #3 |
| 53-54 | 2 | Type Weapon/Force Involved #1 (DE 13) |
| 55 | 1 | Automatic Weapon Indicator #1 (DE 13) |
| 56-57 | 2 | Type Weapon/Force Involved #2 (computed) |
| 58 | 1 | Automatic Weapon Indicator #2 (computed) |
| 59-60 | 2 | Type Weapon/Force Involved #3 |
| 61 | 1 | Automatic Weapon Indicator #3 |
| 62-63 | 2 | Bias Motivation #1 (DE 8A) |
| 64-65 | 2 | Bias Motivation #2, optional |
| 66-67 | 2 | Bias Motivation #3, optional (computed) |
| 68-69 | 2 | Bias Motivation #4, optional (computed) |
| 70-71 | 2 | Bias Motivation #5, optional |

## Level 3: Property segment

One property segment per Type Property Loss/Etc. value in the incident.

| Position | Length | Field |
|---|---|---|
| 1-37 | 37 | Common header |
| 38 | 1 | Type Property Loss/Etc. (DE 14) |
| 39-228 | 190 | Ten property groups of 19 characters. Group *n* starts at 39 + 19 x (*n* - 1) |
| 229-230 | 2 | Number of Stolen Motor Vehicles (DE 18) |
| 231-232 | 2 | Number of Recovered Motor Vehicles (DE 19) |
| 233-277 | 45 | Three drug groups of 15 characters. Group *n* starts at 233 + 15 x (*n* - 1) |
| 278-307 | 30 | Blank |

Inside each property group:

| Offset in group | Length | Field | Group #1 | Group #10 |
|---|---|---|---|---|
| 0-1 | 2 | Property Description (DE 15) | 39-40 | 210-211 |
| 2-10 | 9 | Value of Property (DE 16) | 41-49 | 212-220 |
| 11-18 | 8 | Date Recovered (DE 17) | 50-57 | 221-228 |

Inside each drug group:

| Offset in group | Length | Field | Group #1 | Group #3 |
|---|---|---|---|---|
| 0 | 1 | Suspected Drug Type (DE 20) | 233 | 263 |
| 1-12 | 12 | Estimated Drug Quantity (DE 21) | 234-245 | 264-275 |
| 13-14 | 2 | Type Drug Measurement (DE 22) | 246-247 | 276-277 |

## Level 4: Victim segment

| Position | Length | Field |
|---|---|---|
| 1-37 | 37 | Common header |
| 38-40 | 3 | Victim Sequence Number (DE 23) |
| 41-70 | 30 | Victim Connected to UCR Offense Code #1-#10 (DE 24), 3 characters each. #1 is 41-43, #10 is 68-70 |
| 71 | 1 | Type of Victim (DE 25) |
| 72-75 | 4 | Age of Victim (DE 26) |
| 76 | 1 | Sex of Victim (DE 27) |
| 77 | 1 | Race of Victim (DE 28) |
| 78 | 1 | Ethnicity of Victim (DE 29) |
| 79 | 1 | Resident Status of Victim (DE 30) |
| 80-81 | 2 | Aggravated Assault/Homicide Circumstances #1 (DE 31) |
| 82-83 | 2 | Aggravated Assault/Homicide Circumstances #2 (DE 31) |
| 84 | 1 | Additional Justifiable Homicide Circumstances (DE 32) |
| 85-89 | 5 | Type Injury #1-#5 (DE 33), 1 character each |
| 90-129 | 40 | Ten groups of 4: Offender Number to be Related (DE 34, 2 characters) then Relationship of Victim to Offender (DE 35, 2 characters). Group #1 is 90-91 and 92-93; group #10 is 126-127 and 128-129 |
| 130-131 | 2 | Type of Officer Activity/Circumstance (DE 25A), LEOKA, optional |
| 132 | 1 | Officer Assignment Type (DE 25B), LEOKA, optional |
| 133-141 | 9 | Officer ORI Other Jurisdiction (DE 25C), LEOKA, optional |

## Level 5: Offender segment

| Position | Length | Field |
|---|---|---|
| 1-37 | 37 | Common header |
| 38-39 | 2 | Offender Sequence Number (DE 36) |
| 40-43 | 4 | Age of Offender (DE 37) |
| 44 | 1 | Sex of Offender (DE 38) |
| 45 | 1 | Race of Offender (DE 39) |
| 46 | 1 | Ethnicity of Offender (DE 39A), optional |

## Level 6: Arrestee segment

| Position | Length | Field |
|---|---|---|
| 1-37 | 37 | Common header |
| 38-39 | 2 | Arrestee Sequence Number (DE 40) |
| 40-51 | 12 | Arrest Transaction Number (DE 41) |
| 52-59 | 8 | Arrest Date (DE 42) |
| 60 | 1 | Type of Arrest (DE 43) |
| 61 | 1 | Multiple Arrestee Segments Indicator (DE 44) |
| 62-64 | 3 | UCR Arrest Offense Code (DE 45) |
| 65-66 | 2 | Arrestee Was Armed With #1 (DE 46) |
| 67 | 1 | Automatic Weapon Indicator #1 (DE 46) |
| 68-69 | 2 | Arrestee Was Armed With #2 (DE 46) |
| 70 | 1 | Automatic Weapon Indicator #2 (DE 46) |
| 71-74 | 4 | Age of Arrestee (DE 47) |
| 75 | 1 | Sex of Arrestee (DE 48) |
| 76 | 1 | Race of Arrestee (DE 49) |
| 77 | 1 | Ethnicity of Arrestee (DE 50) |
| 78 | 1 | Resident Status of Arrestee (DE 51) |
| 79 | 1 | Disposition of Arrestee Under 18 (DE 52) |
| 80 | 1 | Clearance Indicator (Time-Window submissions) |
| 81-110 | 30 | Clearance Offense Code #1-#10, 3 characters each (Time-Window submissions) |

## Level 7: Group B Arrest Report segment

The Arrest Transaction Number takes the place of the Incident Number, and the sequence
number follows it. This is the reverse of the Level 6 order.

| Position | Length | Field |
|---|---|---|
| 1-4 | 4 | Segment Length |
| 5 | 1 | Segment Level |
| 6 | 1 | Segment Action Type |
| 7-8 | 2 | Month of Submission |
| 9-12 | 4 | Year of Submission |
| 13-16 | 4 | City Indicator |
| 17-25 | 9 | ORI (DE 1) |
| 26-37 | 12 | Arrest Transaction Number (DE 41) |
| 38-39 | 2 | Arrestee Sequence Number (DE 40) |
| 40-47 | 8 | Arrest Date (DE 42) |
| 48 | 1 | Type of Arrest (DE 43) |
| 49-51 | 3 | UCR Arrest Offense Code (DE 45) |
| 52-53 | 2 | Arrestee Was Armed With #1 (DE 46) |
| 54 | 1 | Automatic Weapon Indicator #1 (DE 46) |
| 55-56 | 2 | Arrestee Was Armed With #2 (DE 46) |
| 57 | 1 | Automatic Weapon Indicator #2 (DE 46) |
| 58-61 | 4 | Age of Arrestee (DE 47) |
| 62 | 1 | Sex of Arrestee (DE 48) |
| 63 | 1 | Race of Arrestee (DE 49) |
| 64 | 1 | Ethnicity of Arrestee (DE 50) |
| 65 | 1 | Resident Status of Arrestee (DE 51) |
| 66 | 1 | Disposition of Arrestee Under 18 (DE 52) |
| 67-69 | 3 | Federal Judicial District Code (DE 1A), federal agencies only |

## Level 0: Zero Report segment

Sent only when the agency states that no offense, arrest or recovered property occurred in
the month. A state program must not generate it automatically for an agency that simply
sent nothing: "no crime occurred" and "no data submitted" are different facts.

| Position | Length | Field |
|---|---|---|
| 1-25 | 25 | Header through ORI |
| 26-37 | 12 | Incident Number (DE 2): must be all zeros |
| 38-39 | 2 | Zero Report Month |
| 40-43 | 4 | Zero Report Year |

## Error Data Set (EDS) record

Returned by the FBI (or state program) for each rejected segment. Length 146.

| Position | Length | Field |
|---|---|---|
| 1-4 | 4 | Year |
| 5-6 | 2 | Month |
| 7-13 | 7 | Submission Record Number |
| 14 | 1 | Segment Action Type |
| 15-23 | 9 | ORI |
| 24-35 | 12 | Incident Number |
| 36 | 1 | Segment Level |
| 37-39 | 3 | UCR Offense Code |
| 40-42 | 3 | Person Sequence Number |
| 43 | 1 | Type Property Loss/Etc. |
| 44-46 | 3 | Data Element Number |
| 47-49 | 3 | Error Number |
| 50-61 | 12 | Data Value in Error |
| 62-140 | 79 | Error Message |
| 141-146 | 6 | Unused |

## Warning Data Set (WDS) record

Returned for data quality checks. The data was accepted. Length 149.

| Position | Length | Field |
|---|---|---|
| 1-4 | 4 | Report Year |
| 5-6 | 2 | Report Month |
| 7-13 | 7 | Submission Record Number |
| 14 | 1 | Segment Action Type |
| 15-23 | 9 | ORI |
| 24-35 | 12 | Incident Number |
| 36 | 1 | Publication Effect |
| 37-39 | 3 | UCR Offense Code |
| 40 | 1 | Segment Level |
| 41-43 | 3 | Person Sequence Number |
| 44 | 1 | Type Property Loss/Etc. |
| 45-47 | 3 | Data Element Number |
| 48-59 | 12 | Violation Number |
| 60-71 | 12 | Data Value in Violation |
| 72-149 | 78 | Violation Message |

The figure for this record is cramped in the source PDF. Confirm the order of Violation
Number and Data Value in Violation against a real WDS file before relying on it. In
Authority.Records the reader follows this table (`NibrsResponseLayouts.WarningDataSet`, roadmap
1.15 PR 5c) and `ResponseReaderTests` pins it, so a correction is that one table.

## Implementation notes for this codebase

- Model each segment as an immutable record with typed properties, and put the position
  map in one place (a table of field, start, length, padding rule) so the writer, the
  EDS/WDS reader and the tests share it. Do not scatter `Substring` calls.
- Write a round-trip test per segment: build a segment, serialise, assert total length
  equals the declared Segment Length, parse it back and compare.
- Keep a neutral "NIBRS incident" model that both a flat-file writer and an XML writer can
  consume, because the FBI also accepts NIBRS XML and state programs differ in which they
  take. In Authority.Records that model is the 1.2 projection, and the flat-file writer is
  pure and sits beside it in the domain (`Common/Nibrs/Submission/`, roadmap 1.15 D6), not
  in an infrastructure adapter: what varies by agency is the channel, which is the adapter.
- Time-Window fields (positions 58-87 of level 1, 80-110 of level 6) should stay blank.
  The specification tells implementers not to code for Time-Window submissions in new
  systems.
