# NIBRS data elements: header fields and Data Elements 1-22

Transcribed from the FBI 2025.0 NIBRS Technical Specification (06/16/2025), sections 3.1-3.3.4.
The companion file `data-elements-23-52.md` covers the rest (Data Elements 23-52).

## Contents

- [Sections 3.1-3.3: data elements, data values and attribute notation](#sections-31-33-data-elements-data-values-and-attribute-notation)
- [Section 3.3.1: Header Data Elements](#section-331-header-data-elements)
  - [Segment Length](#segment-length)
  - [Segment Level](#segment-level)
  - [Segment Action Type](#segment-action-type)
  - [Month of Submission](#month-of-submission)
  - [Year of Submission](#year-of-submission)
  - [City Indicator](#city-indicator)
- [Section 3.3.2: Administrative Segment](#section-332-administrative-segment)
  - [DE 1: ORI](#de-1-ori)
  - [DE 1A: Federal Judicial District (JD)](#de-1a-federal-judicial-district-jd)
  - [DE 2: Incident Number](#de-2-incident-number)
  - [DE 2A: Cargo Theft](#de-2a-cargo-theft)
  - [DE 3: Incident Date](#de-3-incident-date)
  - [DE 3: Report Date Indicator](#de-3-report-date-indicator)
  - [DE 3: Incident Hour](#de-3-incident-hour)
  - [DE 4: Cleared Exceptionally](#de-4-cleared-exceptionally)
  - [DE 5: Exceptional Clearance Date](#de-5-exceptional-clearance-date)
- [Section 3.3.3: Offense Segment](#section-333-offense-segment)
  - [DE 6: UCR Offense Code](#de-6-ucr-offense-code)
  - [DE 7: Offense Attempted/Completed/Unfounded](#de-7-offense-attemptedcompletedunfounded)
  - [DE 8: Offender Suspected of Using](#de-8-offender-suspected-of-using)
  - [DE 8A: Bias Motivation](#de-8a-bias-motivation)
  - [DE 9: Location Type](#de-9-location-type)
  - [DE 10: Number of Premises Entered](#de-10-number-of-premises-entered)
  - [DE 11: Method of Entry](#de-11-method-of-entry)
  - [DE 12: Type Criminal Activity/Gang Information](#de-12-type-criminal-activitygang-information)
  - [DE 13: Type Weapon/Force Involved](#de-13-type-weaponforce-involved)
  - [DE 13: Automatic Weapon Indicator](#de-13-automatic-weapon-indicator)
- [Section 3.3.4: Property Segment](#section-334-property-segment)
  - [DE 14: Type Property Loss/Etc.](#de-14-type-property-lossetc)
  - [DE 15: Property Description](#de-15-property-description)
  - [DE 16: Value of Property](#de-16-value-of-property)
  - [DE 17: Date Recovered](#de-17-date-recovered)
  - [DE 18: Number of Stolen Motor Vehicles](#de-18-number-of-stolen-motor-vehicles)
  - [DE 19: Number of Recovered Motor Vehicles](#de-19-number-of-recovered-motor-vehicles)
  - [DE 20: Suspected Drug Type](#de-20-suspected-drug-type)
  - [DE 21: Estimated Drug Quantity](#de-21-estimated-drug-quantity)
  - [DE 22: Type Drug Measurement](#de-22-type-drug-measurement)

## Sections 3.1-3.3: data elements, data values and attribute notation

- **Data elements (3.1):** LEAs must use a series of established data elements, i.e., data fields, within each segment of the Group A Incident Report and in the Group B Arrest Report to describe the details of each component of a crime. Examples given: Data Element 2 (Incident Number), Data Element 6 (UCR Offense Code), Data Element 25 (Type of Victim).
- **Data values (3.2):** For each data element, reporting agencies should choose the most appropriate data value(s), i.e., specific characteristics or types of the field being reported that have assigned codes. Some data values require a specific format; most are codes from an approved list, each followed by an equal sign ( = ) and a description of the data value. Examples given: Data Element 3 (Incident Date) has the specific format YYYYMMDD; Data Element 27 (Sex of Victim) allows M = Male, F = Female, or U = Unknown; Data Element 48 (Sex of Arrestee) allows only M = Male or F = Female.
- **Grouping (3.3):** The data elements are grouped by the type of data they represent (e.g., administrative data, offense data, arrestee data). Some data elements overlap and are present throughout the various segments.

The spec describes every data element with these attributes:

| Attribute | Definition |
|---|---|
| Group | Whether the data element is used in only the Group A Incident Report or in both the Group A Incident Report and the Group B Arrest Report. A = Group A; B = Group B. |
| Format | The number of characters allowed for the data element in the segment and whether the characters must be numeric, alphabetic, or alphanumeric. |
| Position | The physical position on the segment where the data element occurs. Example: Positions 56-57 indicates the data must be written beginning in the 56th position and ending in the 57th position in the segment. |
| Occurrence | How many times the data element occurs in a segment or incident. |
| Mandatory | Some data elements are required to have a complete/valid data submission, i.e., they are mandatory. Others are conditional based on the data values submitted for other data elements. Data elements that are reported at the discretion of the agency submitting the incident are considered optional. |
| Edits | Specific conditions that must be met for the data element to be completed. Each edit table gives a description of the edit and the associated error number. A numerical listing of Error Numbers with the associated Error Message and Error Description is in Section 5: Errors. |
| Data Values | The specific data values that are allowed in completing the data element. |

Notation in this file: `DE n` stands for the spec's "Data Element n". An asterisk after an offense (for example `26H = Money Laundering*`) is the spec's own marker, "Denotes offenses for federal and tribal LEA reporting only".

## Section 3.3.1: Header Data Elements

Header data elements describe the type of data in a submission. They appear at the beginning of each segment level to identify the segment and indicate the processing action required, as well as to connect all of an agency's data to a particular submission.

## Segment Length
Indicates the number of characters submitted in the segment. Segment lengths differ depending on the number and type of data elements and corresponding values that are required.

- **Group:** A, B
- **Format:** 4-Character Numeric
- **Position:** 1-4 (every segment)
- **Occurrence:** Once per Segment
- **Mandatory:** Yes

**Edits**

| Error | Rule |
|---|---|
| 001, 101, 201, 301, 401, 501, 601, 701 | Must contain data when the data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |

**Data values**

| Code | Meaning |
|---|---|
| 0087 | Level 1 Administrative Segment WITHOUT Cargo Theft (Data Element 2A) |
| 0088 | Level 1 Administrative Segment WITH Cargo Theft (Data Element 2A) |
| 0063 | Level 2 Offense Segment WITH Bias Motivation #1 (Data Element 8A) |
| 0071 | Level 2 Offense Segment WITH Bias Motivations #2–#5 (Data Element 8A) |
| 0307 | Level 3 Property Segment |
| 0129 | Level 4 Victim Segment WITHOUT LEOKA (Data Elements 25A–C) |
| 0141 | Level 4 Victim Segment WITH LEOKA (Data Elements 25A–C) |
| 0045 | Level 5 Offender Segment WITHOUT Offender Ethnicity (Data Element 39A) |
| 0046 | Level 5 Offender Segment WITH Offender Ethnicity (Data Element 39A) |
| 0110 | Level 6 Arrestee Segment |
| 0066 | Level 7 Group B Arrest Report Segment |
| 0043 | Level 0 Zero Report Segment |

## Segment Level
Identifies the segment in a submission.

- **Group:** A, B
- **Format:** 1-Character Alphanumeric
- **Position:** 5 (every segment)
- **Occurrence:** Once per Segment
- **Mandatory:** Yes

**Edits**

| Error | Rule |
|---|---|
| 001, 101, 201, 301, 401, 501, 601, 701 | Must contain data when the data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 931 | The ORI already exists in the reference table for a different agency. Verify that the ORI is accurate. |
| 932 | The ORI submitted was not found in the reference data table. Verification is needed to ensure that the submitting agency is providing an accurate ORI for the data submission. |
| 933 | The ORI submitted is currently in a covered by status. Verification is needed to ensure that the information being provided is accurate and/or that the submitting agency is now providing its own information and is no longer in covered by status. |
| 934 | The ORI submitted is in dormant status. Verification is needed to ensure this is accurate. |
| 050 | Segment Levels in a Group A Incident Report must be organized in numerical order. Example: an incident having segments 1, 2, 2, 3, 4, 4, 4, 5 must be written in that order, not as 1, 2, 2, 5, 3, 4, 4, 4. |
| 051 | Segment Level must contain a valid data value 0-7. |
| 055 | Segment Level 1 (Administrative Segment) with Segment Action Type I = Incident Report must be the first segment submitted for each Group A Incident Report. |
| 065 | Segment Level 2 (Offense Segment) must have at least one Segment Level 4 (Victim Segment) connected to it by entering the offense code identified in DE 6 (UCR Offense Code) in DE 24 (Victim Connected to UCR Offense Code). |
| 070 | DE 34 (Offender Numbers To Be Related) has a value that does not have a corresponding Offender Segment. Example: if the value in DE 34 is 15, an Offender Segment does not exist with a value of 15 in DE 36 (Offender Sequence Number). |
| 071 | Segment Level 6 (Arrestee Segment) with Segment Action Type I = Incident Report cannot be submitted with DE 42 (Arrest Date) containing an arrest date on or earlier than the date entered in DE 5 (Exceptional Clearance Date) when DE 4 (Cleared Exceptionally) contains a data value other than N = Not Applicable (indicating the incident is cleared exceptionally). |
| 072 | Segment Level 3 (Property Segment) must be submitted with DE 14 (Type Property Loss/Etc.) as 7 = Stolen/Etc. before it can be submitted as 5 = Recovered for the same property in DE 15 (Property Description). Any property being reported as recovered must first be reported as stolen. Exceptions: (1) DE 6 (UCR Offense Code) contains an offense that allows property to be recovered without first being stolen in that same incident (i.e., 250 = Counterfeiting/Forgery and 280 = Stolen Property Offenses, 58B = Export Violations*); (2) a vehicle was stolen and the recovered property in DE 15 (Property Description) is 38 = Vehicle Parts/Accessories. |
| 073 | Segment Level 3 (Property Segment) with Segment Action Type I = Incident Report must contain a data value in DE 18 (Number of Stolen Motor Vehicles) greater than or equal to the data value entered in DE 19 (Number of Recovered Motor Vehicles) within the same incident. |
| 074 | Segment Level 3 (Property Segment) with Segment Action Type I = Incident Report must be submitted when DE 6 (UCR Offense Code) contains an offense of Crimes Against Property, 100 = Kidnapping/Abduction, 35A = Drug/Narcotic Offenses, or Gambling Offenses. |
| 075 | Segment Levels 1, 2, 4, and 5 (Administrative Segment, Offense Segment, Victim Segment, and Offender Segment) with Segment Action Type I = Incident Report must be submitted for each Group A Incident Report; they are mandatory. |
| 076 | Segment Level 3 (Property Segment) with Segment Action Type I = Incident Report cannot be submitted unless DE 6 (UCR Offense Code) contains an offense of Crimes Against Property, 100 = Kidnapping/Abduction, 35A = Drug/Narcotic Offenses, 521 = Violation of National Firearm Act of 1934*, 522 = Weapons of Mass Destruction*, 526 = Explosives*, 26H = Money Laundering*, Commerce Violations*, or Gambling Offenses. |
| 080 | The Group A Incident Report submission contains only offense(s) that are Crimes Against Society. When this is so, DE 25 (Type of Victim) must be S = Society/Public, and only one victim may be submitted. Exception: Type of Victim must be G = Government for offenses 26H = Money Laundering*; 521 = National Firearm Act 1934*; 522 = Weapons of Mass Destruction*; 526 = Explosives*; 58A = Import Violations*; 58B = Export Violations*; 61A = Federal Liquor Offenses*; 61B = Federal Tobacco Offenses*; 620 = Wildlife Trafficking*. |
| 085 | Segment Level 4 (Victim Segment) with a data value in DE 24 (Victim Connected to UCR Offense Code) of a Crime Against Person or Robbery must contain at least two offender sequence numbers in DE 34 (Offender Number to be Related) when there are two or more Segment Level 5 (Offender Segment) records submitted for the incident, and DE 25 (Type of Victim) is I = Individual or L = Law Enforcement Officer. |
| 088 | Segment Level 6 (Arrestee Segment) and Segment Level 7 (Group B Arrest Report Segment) cannot have the same data values entered in DE 2 (Incident Number) and DE 41 (Arrest Transaction Number), respectively, for the same ORI. |
| 178 | Segment Length for the Administrative Segment (Level 1) must be 87 characters (not reporting Cargo Theft) or 88 characters (reporting Cargo Theft). Once an agency begins participation in reporting Cargo Theft, indicated by 0088 in the Record Descriptor Word (RDW), all future Administrative Segments within that ORI must be formatted using 0088. Only exception: data prior to the agency starting to report Cargo Theft could be submitted with the original 0087 RDW. |
| 262 | (Offense Segment) When a Group A Incident Report is submitted, the individual segments comprising the incident cannot contain duplicates. In this case, two Offense Segments were submitted having the same offense in DE 6 (UCR Offense Code). |
| 263 | (Offense Segment) May be submitted only 10 times for each Group A Incident Report; 10 offense codes are allowed for each incident. |
| 284 | Segment Length for the Offense Segment (Level 2) must be 63 characters (reporting only Bias Motivation #1) or 71 characters (reporting Bias Motivations #2-#5). Once an agency begins participation in reporting Bias Motivations #2-#5, indicated by 0071 in the RDW, all future Offense Segments within that ORI must be formatted using 0071. Only exception: data prior to the agency starting to report Bias Motivations #2-#5 could be submitted with the original 0063 RDW. |
| 376 | (Property Segment) When a Group A Incident Report is submitted, the individual segments comprising the incident cannot contain duplicates. Example: two Property Segments cannot be submitted having the same entry in DE 14 (Type Property Loss/Etc.). |
| 382 | (Property Segment) Cannot be submitted with 10 = Drugs/Narcotics in DE 15 (Property Description) and blanks in DE 16 (Value of Property) unless DE 6 (UCR Offense Code) is 35A = Drug/Narcotic Violations. |
| 451 | (Victim Segment) When a Group A Incident Report is submitted, the individual segments comprising the incident cannot contain duplicates. In this case, two Victim Segments were submitted having the same entry in DE 23 (Victim Sequence Number). |
| 466 | (Victim Segment) Each UCR Offense Code entered into DE 24 (Victim Connected to UCR Offense Codes) must have the Offense Segment for the value. In this case, the victim was connected to offenses that were not submitted as Offense Segments. A victim cannot be connected to an offense when the offense itself is not present. |
| 470 | (Victim Segment) DE 35 (Relationship of Victim to Offender) has a relationship of VO = Victim Was Offender. When this code is entered, a minimum of two victim and two offender segments must be submitted. In this case, only one victim and/or one offender segment was submitted. The entry of VO on one or more of the victims indicates situations such as brawls and domestic disputes. In most cases, each victim is also the offender; therefore, every victim record would contain a VO code. |
| 474 | (Victim Segment) Cannot be submitted multiple times with VO = Victim Was Offender in DE 35 (Relationship of Victim to Offender) when DE 34 (Offender Number to be Related) contains the same data value (indicating the same offender). |
| 476 | (Victim Segment) An offender can only have one spousal relationship. In this instance, two or more victims have a relationship of SE = Spouse to the same offender. |
| 551 | (Offender Segment) When a Group A Incident Report is submitted, the individual segments comprising the incident cannot contain duplicates. In this case, two Offender Segments were submitted having the same entry in DE 36 (Offender Sequence Number). |
| 555 | (Offender Segment) When multiple Offender Segments are submitted, none can contain a 00 = Unknown value because the presence of 00 indicates that the number of offenders is unknown. In this case, multiple offenders were submitted, but one of the segments contains the 00 = Unknown value. |
| 558 | (Offender Segment) None of the Offender Segments contain all known values for Age, Sex, and Race. When an incident is cleared exceptionally (DE 4 contains an A through E), one offender must have all known values for age, sex and race. |
| 559 | (Offender Segment) The incident was submitted with DE 6 (UCR Offense Code) value of 09C = Justifiable Homicide or 360 = Failure to Register as a Sex Offender*, but unknown information was submitted for all the offender(s). At least one of the offenders must have known information for age, sex, and race. |
| 584 | Segment Length for the Offender Segment (Level 5) must be 45 characters (not reporting Offender Ethnicity) or 46 characters (reporting Offender Ethnicity). Once an agency begins participation in reporting the Offender Ethnicity, indicated by 0046 in the RDW, all future Offender Segments within that ORI must be formatted using 0046. Only exception: data prior to the agency starting to report Offender Ethnicity could be submitted with the original 0045 RDW. |
| 656 | (Arrestee Segment) A Group A Incident Report was submitted with more arrestees than offenders. The number (nn) of offenders is shown within the message. The incident must be resubmitted with additional Offender Segments. This message will also occur if an arrestee was submitted and DE 36 (Offender Sequence Number) was 00 = Unknown. Exception: an additional arrest is reported for a pre-NIBRS incident. In this case, Segment Level 6 (Arrestee Segment) will contain A = Add, but the data value in DE 2 (Incident Number) will not match an incident already on file in the national UCR database. The segment will be processed but used only for SRS purposes and will not be included in the agency's NIBRS figures. |
| 661 | (Arrestee Segment) Segment Level 6 (Arrestee Segment) cannot contain duplicate data values in DE 40 (Arrestee Sequence Number) when two or more Arrestee Segments are submitted for the same incident. DE 41 (Arrest Transaction Number) is the number assigned by the reporting agency to an arrest report to identify it uniquely. If multiple arrestees are reported, each having the same data value in DE 40 (Arrestee Sequence Number), ensure that DE 41 (Arrest Transaction Number) is unique for each arrestee submitted so that duplication does not occur. |
| 669 | (Arrestee Segment) Group A Incident Reports cannot have arrests when DE 6 (UCR Offense Code) is 09C = Justifiable Homicide. By definition, a justifiable homicide never involves an arrest of the offender (the person who committed the justifiable homicide). |
| 751 | (Group B Arrest Report Segment) When a Group B Arrest Report (Level 7) has two or more arrestees, the individual segments comprising the report cannot contain duplicates. In this case, two arrestee segments were submitted having the same entry in DE 40 (Arrestee Sequence Number). Error should only be thrown when the action type is A = Add. DE 41 (Arrest Transaction Number) is the number assigned by the reporting agency to an arrest report to identify it uniquely. If multiple arrestees are reported, each having the same data value in DE 40 (Arrestee Sequence Number), ensure that DE 41 (Arrest Transaction Number) is unique for each arrestee submitted so that duplication does not occur. |
| 759 | (Group B Arrest Report Segment) The Group B Arrest Report (Level 7) submitted as an A = Add is currently active in the FBI's database; therefore, it was rejected. If multiple arrestees are involved in the incident, ensure that DE 40 (Arrestee Sequence Number) is unique for each Arrestee Segment submitted so that duplication does not occur. |

`*` Denotes offenses for federal and tribal LEA reporting only.

**Data values**

| Code | Meaning |
|---|---|
| 0 | Level 0 (Zero Report Segment) |
| 1 | Level 1 (Administrative Segment) |
| 2 | Level 2 (Offense Segment) |
| 3 | Level 3 (Property Segment) |
| 4 | Level 4 (Victim Segment) |
| 5 | Level 5 (Offender Segment) |
| 6 | Level 6 (Arrestee Segment) |
| 7 | Level 7 (Group B Arrest Report Segment) |

## Segment Action Type
Determines the kind of database activity that is to be performed. The spec points to Section 4.6: Segment Action Types for definitions of the Segment Action Type data values.

- **Group:** A, B
- **Format:** 1-Character Alphabetic
- **Position:** 6 (every segment)
- **Occurrence:** Once per Segment
- **Mandatory:** Yes

**Edits**

| Error | Rule |
|---|---|
| 001, 101, 201, 301, 401, 501, 601, 701 | Must contain data when the data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |

**Data values**

| Code | Meaning |
|---|---|
| I | Incident Report |
| A | Add |
| D | Delete |

Allowed values by segment:

| Segment | Allowed values |
|---|---|
| Segment 1–Administrative Segment | I = Incident Report; D = Delete |
| Segment 2–Offense Segment | I = Incident Report |
| Segment 3–Property Segment | I = Incident Report |
| Segment 4–Victim Segment | I = Incident Report |
| Segment 5–Offender Segment | I = Incident Report |
| Segment 6–Arrestee Segment | I = Incident Report |
| Segment 7–Group B Arrest Report Segment | A = Add; D = Delete |
| Segment 0–Zero Report Segment | A = Add; D = Delete |

## Month of Submission
The month the submission is created. Each segment in a submission must have the same Month of Submission and Year of Submission.

- **Group:** A, B
- **Format:** 2-Character Numeric (MM)
- **Position:** 7-8 (every segment)
- **Occurrence:** Once per Segment
- **Mandatory:** Yes

**Edits**

| Error | Rule |
|---|---|
| 001, 101, 201, 301, 401, 501, 601, 701 | Must contain data when the data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |

**Data values**

| Code | Meaning |
|---|---|
| 01 | January |
| 02 | February |
| 03 | March |
| 04 | April |
| 05 | May |
| 06 | June |
| 07 | July |
| 08 | August |
| 09 | September |
| 10 | October |
| 11 | November |
| 12 | December |

## Year of Submission
The year in which the Month of Submission occurs. Each segment in a submission must have the same Month of Submission and Year of Submission.

- **Group:** A, B
- **Format:** 4-Character Numeric (YYYY)
- **Position:** 9-12 (every segment)
- **Occurrence:** Once per Segment
- **Mandatory:** Yes

**Edits**

| Error | Rule |
|---|---|
| 001, 101, 201, 301, 401, 501, 601, 701 | Must contain data when the data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |

**Data values**

| Code | Meaning |
|---|---|
| 1991–Current Year | Valid range of years |

## City Indicator
The FBI assigns a City Indicator code to cities that submit directly to the FBI because their UCR program does not participate in NIBRS.

- **Group:** A, B
- **Format:** 4-Character Alphanumeric
- **Position:** 13-16 (every segment)
- **Occurrence:** Once per Segment
- **Mandatory:** Conditional

**Edits**

| Error | Rule |
|---|---|
| 104, 204, 304, 404, 504, 604, 704 | Must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |

**Data values**

The FBI's UCR Program assigns data values on an individual agency basis. The spec's only example:

| Code | Meaning |
|---|---|
| GAA7 | Anytown, GA (example) |

## Section 3.3.2: Administrative Segment

The Administrative Segment is the master segment and contains identifying data information for organizational purposes that are applicable to the entire incident report (e.g., the unique case number assigned to the incident and the date and hour that the incident occurred). A single Administrative Segment should be submitted for each incident report.

## DE 1: ORI
A unique nine-character National Crime Information Center (NCIC) Originating Agency Identifier (ORI) assigned to each LEA. The NCIC assigns all ORI numbers to any agency that is going to be participating in Uniform Crime Reporting; this ORI might not be the same as the ORI assigned to the same agency for NCIC reporting (ORI discrepancies are addressed with the Crime and Law Enforcement Statistics Unit statistical assistant). The element must be included in each segment of the Group A Incident Report, in the Group B Arrest Report Segment and in the Zero Report Segment; the edits listed include the errors for each segment to which it applies.

- **Group:** A, B
- **Format:** 9-Character Alphanumeric
- **Position:** 17-25 (every segment)
- **Occurrence:** Once per Segment
- **Mandatory:** Yes

**Edits**

| Error | Rule |
|---|---|
| 001, 101, 201, 301, 401, 501, 601, 701 | (ORI) Must contain data when the data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 952, 931-934 | (ORI) Must be a valid nine-character NCIC ORI. |
| 059 | (ORI) First two positions must be the code of the state (e.g., SC, MD) in which the incident occurred. For nonfederal participants, every record must have the same code. |

**Data values**

Valid ORI values are assigned by the NCIC and contain these characters:

| Code | Meaning |
|---|---|
| A–Z | Capital letters only |
| 0–9 | Digits |

## DE 1A: Federal Judicial District (JD)
Federal submissions only. A Federal Judicial District is a defined legal district that denotes a territory for which a federal court has jurisdiction; the JD describes what court will hear a federal case. The spec says there are currently 95 federal judicial districts across the United States and its territories. <!-- VERIFY: the description says 95 districts but the data value list has 94 entries (no 007, 072, 092 or 096), source lines 1577 and 1603-1702 --> This element describes where the crime(s) took place by designating the JD in which the incident occurred; federal agencies can reflect the incident location as the JD code to give a better geographical location of the incident (the spec refers to "Definition of an Incident" in the NIBRS User Manual for time and place requirements). This data element is mandatory for federal submitters.

- **Group:** A, B
- **Format:** 3-Character Alphanumeric
- **Position:** 89-91 in Level 1 (Administrative Segment); 67-69 in Level 7 (Group B Arrest Report Segment) <!-- VERIFY: these positions lie beyond the Segment Length values listed for Level 1 (0087/0088) and Level 7 (0066); transcribed as printed, source lines 1586-1587 versus 1114-1124 -->
- **Occurrence:** Once per Segment
- **Mandatory:** Yes (Mandatory for federal agencies only)

**Edits**

| Error | Rule |
|---|---|
| 101, 701 | (JD) Must contain data when the data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |

**Data values**

| Code | Meaning |
|---|---|
| 001 | Alabama, Northern District |
| 002 | Alabama, Middle District |
| 003 | Alabama, Southern District |
| 004 | Florida, Southern District |
| 005 | Northern Mariana Islands |
| 006 | Alaska |
| 008 | Arizona |
| 009 | Arkansas, Eastern District |
| 010 | Arkansas, Western District |
| 011 | California, Northern District |
| 012 | California, Central District |
| 013 | Colorado |
| 014 | Connecticut |
| 015 | Delaware |
| 016 | District of Columbia |
| 017 | Florida, Northern District |
| 018 | Florida, Middle District |
| 019 | Georgia, Northern District |
| 020 | Georgia, Middle District |
| 021 | Georgia, Southern District |
| 022 | Hawaii |
| 023 | Idaho |
| 024 | Illinois, Northern District |
| 025 | Illinois, Southern District |
| 026 | Illinois, Central District |
| 027 | Indiana, Northern District |
| 028 | Indiana, Southern District |
| 029 | Iowa, Northern District |
| 030 | Iowa, Southern District |
| 031 | Kansas |
| 032 | Kentucky, Eastern District |
| 033 | Kentucky, Western District |
| 034 | Louisiana, Eastern District |
| 035 | Louisiana, Western District |
| 036 | Maine |
| 037 | Maryland |
| 038 | Massachusetts |
| 039 | Michigan, Eastern District |
| 040 | Michigan, Western District |
| 041 | Minnesota |
| 042 | Mississippi, Northern District |
| 043 | Mississippi, Southern District |
| 044 | Missouri, Eastern District |
| 045 | Missouri, Western District |
| 046 | Montana |
| 047 | Nebraska |
| 048 | Nevada |
| 049 | New Hampshire |
| 050 | New Jersey |
| 051 | New Mexico |
| 052 | New York, Northern District |
| 053 | New York, Eastern District |
| 054 | New York, Southern District |
| 055 | New York, Western District |
| 056 | North Carolina, Eastern District |
| 057 | North Carolina, Middle District |
| 058 | North Carolina, Western District |
| 059 | North Dakota |
| 060 | Ohio, Northern District |
| 061 | Ohio, Southern District |
| 062 | Oklahoma, Northern District |
| 063 | Oklahoma, Eastern District |
| 064 | Oklahoma, Western District |
| 065 | Oregon |
| 066 | Pennsylvania, Eastern District |
| 067 | Pennsylvania, Middle District |
| 068 | Pennsylvania, Western District |
| 069 | Puerto Rico |
| 070 | Rhode Island |
| 071 | South Carolina |
| 073 | South Dakota |
| 074 | Tennessee, Eastern |
| 075 | Tennessee, Middle |
| 076 | Tennessee, Western |
| 077 | Texas, Northern |
| 078 | Texas, Eastern |
| 079 | Texas, Southern |
| 080 | Texas, Western |
| 081 | Utah |
| 082 | Vermont |
| 083 | Virginia, Eastern |
| 084 | Virginia, Western |
| 085 | Washington, Eastern |
| 086 | Washington, Western |
| 087 | West Virginia, Northern |
| 088 | West Virginia, Southern |
| 089 | Wisconsin, Eastern |
| 090 | Wisconsin, Western |
| 091 | Wyoming |
| 093 | Guam |
| 094 | Virgin Islands |
| 095 | Louisiana, Middle District |
| 097 | California, Eastern District |
| 098 | California, Southern District |

## DE 2: Incident Number
The number assigned by the reporting agency to each Group A Incident Report to uniquely identify the incident (e.g., the LEA's Case Number); it can be up to 12 characters long. It must be included in each segment of the Group A Incident Report, in addition to the Zero Report Segment; it is not used in the Group B Arrest Report Segment, where it is replaced by DE 41 (Arrest Transaction Number). The edits listed include the errors for each segment to which it applies. Per error 056, no incident numbers should ever repeat even if the year in which the incident number is generated is different; the spec's suggested simple fix is to append the year to the end of the incident number so that incident numbers are unique every year. The 12 characters allow an agency to have or store more than 999 billion unique incidents.

- **Group:** A
- **Format:** 12-Character Alphanumeric
- **Position:** 26-37 (Level 1-6 segments; in the Zero Report Segment positions 26-37 hold zeros)
- **Occurrence:** Once per Segment
- **Mandatory:** Yes

**Edits**

| Error | Rule |
|---|---|
| 001, 101, 201, 301, 401, 501, 601 | (Incident Number) Must contain data when the data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 056 | (Incident Number) For each submitting agency, as identified in Section 3.3.2.1, the value must be a unique number: no two incidents can have the same incident number. Some agencies ensure uniqueness by prefixing every incident number with a two-digit year followed by a number starting with 1, while others just increment the number by 1 for each new incident. |
| 088 | A Group A Incident Number and a Group B Arrest Report Arrest Transaction Number cannot have the same number within the same ORI. |
| 092 | (Incident Number) Zero-Reporting Segment (Level 0) must contain 12 zeros as the Incident Number. |
| 115, 215, 315, 415, 515, 615 | (Incident Number) Must be blank right-fill if under 12 characters in length. Cannot have embedded blanks between the first and last characters entered. |
| 116, 216, 316, 416, 516, 616 | (Incident Number) Must be left-justified with blank right-fill if under 12 characters in length. |
| 117, 217, 317, 417, 517, 617 | (Incident Number) Must contain a valid character combination of the following: A–Z (capital letters only), 0–9, Hyphen. Example: `11-123-SC` is valid, but `11+123*SC` is not valid. |

**Data values**

Applies to the Administrative Segment (Level 1), Offense Segment (Level 2), Property Segment (Level 3), Victim Segment (Level 4), Offender Segment (Level 5) and Arrestee Segment (Level 6). Allowed characters:

| Code | Meaning |
|---|---|
| A–Z | Capital letters only |
| 0–9 | Digits |
| Hyphen | Hyphen character |

- Group B Arrest Report Segment (Level 7): DE 2 (Incident Number) is not used in the Group B Arrest Report. DE 41 (Arrest Transaction Number) is used in its place (the spec refers to Section 3.3.7, Arrestee Segment/Group B Arrest Report Segment, Arrest Transaction Number).
- Zero Report Segment (Level 0): DE 2 (Incident Number) is not used in the Zero Report Segment. Record positions 26-37 should default to all zeros.

## DE 2A: Cargo Theft
Indicates whether or not the incident involved a Cargo Theft. It is an optional data element, but once added to a submission it becomes conditional and must be populated with a valid data value or left blank depending on the offenses in the incident: with the Segment Length of "0088" for Cargo Theft, incidents with a Cargo Theft-related offense must contain a valid data value in record position 88, and any incident without one of these offenses must contain a blank in position 88.

- **Group:** A
- **Format:** 1-Character Alphabetic
- **Position:** 88 (Administrative Segment)
- **Occurrence:** Once per Administrative Segment
- **Mandatory:** Optional/Conditional

**Edits**

| Error | Rule |
|---|---|
| 104 | (Cargo Theft) Must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 119 | (Cargo Theft) Must be blank, unless DE 6 (UCR Offense Code) includes at least one of the following: 120 = Robbery; 210 = Extortion/Blackmail; 220 = Burglary/Breaking & Entering; 23D = Theft From Building; 23F = Theft From Motor Vehicle; 23H = All Other Larceny; 240 = Motor Vehicle Theft; 26A = False Pretenses/Swindle/Confidence Game; 26B = Credit Card/Automated Teller Machine Fraud; 26C = Impersonation; 26E = Wire Fraud; 26F = Identity Theft; 26G = Hacking/Computer Invasion; 270 = Embezzlement; 510 = Bribery. |
| 122 | (Cargo Theft) Must be populated with a Y = Yes or N = No only when DE 6 (UCR Offense Code) includes at least one of the following: 120 = Robbery; 210 = Extortion/Blackmail; 220 = Burglary/Breaking & Entering; 23D = Theft From Building; 23F = Theft From Motor Vehicle; 23H = All Other Larceny; 240 = Motor Vehicle Theft; 26A = False Pretenses/Swindle/Confidence Game; 26B = Credit Card/Automated Teller Machine Fraud; 26C = Impersonation; 26E = Wire Fraud; 26F = Identity Theft; 26G = Hacking/Computer Invasion; 270 = Embezzlement; 510 = Bribery. |

**Data values**

| Code | Meaning |
|---|---|
| Y | Yes |
| N | No |
| (Blank) | Not a Cargo Theft offense |

Cargo Theft-related offenses (as listed in the element description):

| Offense code | Offense |
|---|---|
| 120 | Robbery |
| 210 | Extortion/Blackmail |
| 220 | Burglary/Breaking & Entering |
| 23D | Theft From Building |
| 23F | Theft From Motor Vehicle |
| 23H | All Other Larceny |
| 240 | Motor Vehicle Theft |
| 26A | False Pretenses/Swindle/Confidence Game |
| 26B | Credit Card/Automated Teller Machine Fraud |
| 26C | Impersonation |
| 26E | Wire Fraud |
| 26F | Identity Theft |
| 26G | Hacking/Computer Invasion |
| 510 | Bribery |
| 270 | Embezzlement |

## DE 3: Incident Date
The year, month, and day (YYYYMMDD) when the incident occurred or the beginning of the time period in which it occurred, as appropriate. When the date of the incident is unknown, enter the date the incident was reported and enter R = Report Date in Report Date Indicator (record position 46).

- **Group:** A
- **Format:** 8-Character Numeric (YYYYMMDD)
- **Position:** 38-45 (Administrative Segment)
- **Occurrence:** Once per Administrative Segment
- **Mandatory:** Yes

**Edits**

| Error | Rule |
|---|---|
| 101 | Must contain data when the data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 105 | (Incident Date) The date is not entered correctly. Each component of the date must be valid: months must be 01 through 12, days must be 01 through 31, and year must include the century (i.e., 19xx, 20xx). Days cannot exceed the maximum for the month (e.g., June cannot have 31 days). The date cannot exceed the current date. |
| 170 | (Incident Date) The date cannot be later than the year and month the electronic submission represents. Example: the May 1999 electronic submission cannot contain incidents happening after this date. |
| 172 | (Incident Date) Cannot be earlier than 01/01/1991. This edit precludes dates that are obviously incorrect, since the FBI began accepting NIBRS data on this date. |
| 197 | (Incident Date) Is missing for a Group A Incident Report with a Segment Action Type of D = Delete; must be populated with a valid data value and cannot be blank. |

**Data values**

DE 3 (Incident Date) must be a valid date in YYYYMMDD format:

| Code | Meaning |
|---|---|
| YYYY | Year: 1991–Current |
| MM | Month: 01 = January, 02 = February, 03 = March, 04 = April, 05 = May, 06 = June, 07 = July, 08 = August, 09 = September, 10 = October, 11 = November, 12 = December |
| DD | Day of the Month: 01–31 (depending on the month) |

## DE 3: Report Date Indicator
Designates that the date entered in DE 3 (Incident Date) is the Report Date rather than the Incident Date.

- **Group:** A
- **Format:** 1-Character Alphabetic
- **Position:** 46 (Administrative Segment)
- **Occurrence:** Once per Administrative Segment
- **Mandatory:** Conditional

**Edits**

| Error | Rule |
|---|---|
| 104 | (Report Date Indicator) Must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. <!-- VERIFY: the error-code column of Table 3-12 is headed "Data Element" instead of "Associated Error Code" in the source; codes 104 and 151 read from that column, source lines 1955-1967 --> |
| 151 | (Report Date Indicator) This field must be blank if the Incident Date is known. If the Incident Date is unknown, then the Report Date would be entered instead and must be indicated with an "R" in the Report Indicator field within the Administrative Segment. |

**Data values**

| Code | Meaning |
|---|---|
| R | Report Date |

## DE 3: Incident Hour
The hour when the incident occurred or the beginning of the time period in which it occurred, as appropriate.

- **Group:** A
- **Format:** 2-Character Numeric (HH)
- **Position:** 47-48 (Administrative Segment)
- **Occurrence:** Once per Administrative Segment
- **Mandatory:** Conditional, if known it must be entered

**Edits**

| Error | Rule |
|---|---|
| 104 | (Incident Hour) Must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 152 | (Incident Hour) If Hour is entered within DE 3 (Incident Date/Hour), it must be 00 through 23. If 00 = Midnight is entered, be careful that the Incident Date is entered as if the time was 1 minute past midnight. Note: when an incident occurs exactly at midnight, DE 3 (Incident Date) would be entered as if the time is 1 minute past midnight. Example: when a crime occurred exactly at midnight on Thursday, Friday's date would be entered. |

**Data values**

| Code | Meaning |
|---|---|
| 00–23 | Hour of the incident (00 = Midnight per edit 152) |

## DE 4: Cleared Exceptionally
Indicates whether or not the incident is cleared by exceptional means. In a multiple-offense incident, the exceptional clearance of one offense clears the entire incident. An incident cannot be cleared exceptionally if it was previously or concurrently cleared by an arrest, i.e., if an Arrestee Segment (Level 6) is submitted.

- **Group:** A
- **Format:** 1-Character Alphabetic
- **Position:** 49 (Administrative Segment)
- **Occurrence:** Once per Administrative Segment
- **Mandatory:** Yes

**Edits**

| Error | Rule |
|---|---|
| 071 | Segment Level 6 (Arrestee Segment) with Segment Action Type I = Incident Report cannot be submitted with DE 42 (Arrest Date) containing an arrest date on or earlier than the date entered in DE 5 (Exceptional Clearance Date) when DE 4 (Cleared Exceptionally) contains a data value other than N = Not Applicable (indicating the incident is cleared exceptionally). |
| 101 | (Cleared Exceptionally) Must contain data when the data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 104 | (Cleared Exceptionally) Must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 153 | (Cleared Exceptionally) Cannot be N = Not Applicable if DE 5 (Exceptional Clearance Date) is entered. |

**Data values**

| Code | Meaning |
|---|---|
| A | Death of Offender |
| B | Prosecution Declined (by the prosecutor for a reason other than lack of probable cause) |
| C | In Custody of Other Jurisdiction (includes extradition denied) |
| D | Victim Refused to Cooperate (in the prosecution) |
| E | Juvenile/No Custody (the handling of a juvenile without taking him/her into custody, but rather by oral or written notice given to the parents or legal guardian in a case involving a minor offense, such as petty larceny). |
| N | Not Applicable (not cleared exceptionally). |

## DE 5: Exceptional Clearance Date
The date the incident is cleared by exceptional means, i.e., a code other than N = Not Applicable is entered in DE 4 (Cleared Exceptionally).

- **Group:** A
- **Format:** 8-Character Numeric (YYYYMMDD)
- **Position:** 50-57 (Administrative Segment)
- **Occurrence:** Once per Administrative Segment
- **Mandatory:** Conditional. Mandatory when DE 4 (Cleared Exceptionally) contains data values A–E (the incident is cleared by exceptional means).

**Edits**

| Error | Rule |
|---|---|
| 104 | (Exceptional Clearance Date) Must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 105 | (Exceptional Clearance Date) The date is not entered correctly. Each component of the date must be valid: months must be 01 through 12, days must be 01 through 31, and year must include the century (i.e., 19xx, 20xx). Days cannot exceed the maximum for the month (e.g., June cannot have 31 days). The date cannot be later than that entered within the Month of Electronic submission and Year of Electronic submission fields on the data record. Example: if Month of Electronic submission and Year of Electronic submission are 06/1999, the recovered date cannot contain any date 07/01/1999 or later. The date cannot exceed the current date. |
| 155 | (Exceptional Clearance Date) Is earlier than DE 3 (Incident Date/Hour). |
| 156 | (Exceptional Clearance Date) Must be present if the case was cleared exceptionally. DE 4 (Cleared Exceptionally) has an entry of A through E; therefore, the date must also be entered. |

**Data values**

DE 5 (Exceptional Clearance Date) must be a valid date in YYYYMMDD format: <!-- VERIFY: after the DE 5 date values the source prints a stray line "Data Values: Refer to Appendix A–Group A Offenses", which appears to belong to DE 6, source line 2107 -->

| Code | Meaning |
|---|---|
| YYYY | Year: 1991–Current |
| MM | Month: 01 = January, 02 = February, 03 = March, 04 = April, 05 = May, 06 = June, 07 = July, 08 = August, 09 = September, 10 = October, 11 = November, 12 = December |
| DD | Day of the Month: 01–31 (depending on the month) |

## Section 3.3.3: Offense Segment

The Offense Segment describes the various types of offenses involved in the incident and is submitted for up to ten of the most serious Group A offenses in the incident (as determined by the reporting agency). Only one Offense Segment should be submitted for each reported UCR Offense Code (DE 6) even though there may have been more than one victim of the crime. At least one Offense Segment must be submitted for each Group A Incident Report.

Each offense must be reported if it is a separate, distinct crime, rather than just a part of another offense. Example: every robbery includes some type of assault, but because the assault is an element that makes up the crime of Robbery, only Robbery should be reported. If during a robbery the victim is forced to engage in sexual relations, both Robbery and a Sex Offense should be reported, because sexual intercourse without the consent of the victim is not an element of Robbery.

In addition to the data elements below, the Offense Segment also contains the Header Data Elements (Section 3.3.1), DE 1 (ORI) and DE 2 (Incident Number).

## DE 6: UCR Offense Code
The data values of the Group A offenses that occurred in the incident.

- **Group:** A
- **Format:** 3-Character Alphanumeric
- **Position:** 38-40 (Offense Segment)
- **Occurrence:** Once per Offense Segment
- **Mandatory:** Yes

**Edits**

| Error | Rule |
|---|---|
| 201 | (UCR Offense Code) Must contain data when the data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 204 | (UCR Offense Code) Must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 250 | The following values for DE 6 (UCR Offense Code) are only valid for use by federal and tribal agencies: 26H = Money Laundering; 101 = Treason; 103 = Espionage; 30A = Illegal Entry into the United States; 30B = False Citizenship; 30C = Smuggling Aliens; 30D = Re-entry after Deportation; 360 = Failure to Register as a Sex Offender; 49A = Harboring Escapee/Concealing from Arrest; 49B = Flight to Avoid Prosecution; 49C = Flight to Avoid Deportation; 521 = Violation of National Firearm Act of 1934; 522 = Weapons of Mass Destruction; 526 = Explosives; 58A = Import Violations; 58B = Export Violations; 61A = Federal Liquor Offenses; 61B = Federal Tobacco Offenses; 620 = Wildlife Trafficking. |
| 262 | When a Group A Incident Report is submitted, the individual segments comprising the incident cannot contain duplicates. In this case, two Offense Segments were submitted having the same offense in DE 6 (UCR Offense Code). |
| 264 | (UCR Offense Code) DE 6 must be a Group A UCR Offense Code, not a Group B Offense Code. |
| 266 | When a Justifiable Homicide is reported, no other offense may be reported in the Group A Incident Report. These should be submitted on another Group A Incident Report. |
| 268 | When DE 6 (UCR Offense Code) is a (23A-23H) = Larceny/Theft Offense and a Property Segment exists with DE 14 (Type Property Loss/Etc.) of 7 = Stolen/Etc. and DE 15 (Property Description) of 03 = Automobiles, 05 = Buses, 24 = Other Motor Vehicles, 28 = Recreational Vehicles, or 37 = Trucks, then the incident must contain another Offense Segment with DE 6 (UCR Offense Code) containing a Crime Against Property other than a Larceny/Theft offense (the spec refers to Appendix E: Mandatories for each Crime Against Property offense). |

**Data values**

The spec does not list the codes in this section: "Refer to Appendix A–Group A Offenses".

## DE 7: Offense Attempted/Completed/Unfounded
Indicates whether each offense in the incident was attempted or completed. When an offense occurs more than once within an incident and one of the offenses is completed, then C = Completed must be entered. Agencies should report U = Unfounded when a previously reported offense was determined not to be a crime. Note: Attempted Murder should be reported as Aggravated Assault and all Assault Offenses should be classified as C = Completed.

- **Group:** A
- **Format:** 1-Character Alphabetic
- **Position:** 41 (Offense Segment)
- **Occurrence:** Once per Offense Segment
- **Mandatory:** Yes

**Edits**

| Error | Rule |
|---|---|
| 201 | (Offense Attempted/Completed/Unfounded) Must contain data when the data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 251 | (Offense Attempted/Completed/Unfounded) Must be a valid code of A = Attempted or C = Completed, U = Unfounded. |
| 256 | (Offense Attempted/Completed/Unfounded) Code must be C = Completed if DE 6 (UCR Offense Code) is an Assault, Homicide, or 360 = Failure to Register as a Sex Offender*. |

`*` Denotes offenses for federal and tribal LEA reporting only.

**Data values**

| Code | Meaning |
|---|---|
| A | Attempted |
| C | Completed |
| U | Unfounded |

## DE 8: Offender Suspected of Using
Indicates whether any of the offenders in the incident were suspected of consuming alcohol or using drugs/narcotics during or shortly before the incident, or of using computer equipment to perpetrate the crime.

- **Group:** A
- **Format:** 1-Character Alphabetic
- **Position:** 42 (Activity 1), 43 (Activity 2), 44 (Activity 3) (Offense Segment)
- **Occurrence:** 3 times per Offense Segment
- **Mandatory:** Yes

**Edits**

| Error | Rule |
|---|---|
| 201 | (Offender Suspected of Using) Must contain data when the data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 204 | (Offender Suspected of Using) Must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 206 | (Offender Suspected of Using) The data element contains multiple data values. When more than one code is entered, none can be duplicate codes. |
| 207 | (Offender Suspected of Using) The data element can have multiple data values and was entered with multiple values. However, mutually exclusive values cannot be entered with any other data value. Refer to individual data elements for mutually exclusive data values. Sub-codes listed: 207A ERROR MUTUALLY EXCLUSIVE VALUE - SUSPECTED OF USING; 207B ERROR MUTUALLY EXCLUSIVE VALUE - BIAS MOTIVATION; 207C ERROR MUTUALLY EXCLUSIVE VALUE - CRIMINAL ACTIVITY / GANG INFORMATION; 207D ERROR MUTUALLY EXCLUSIVE VALUE - WEAPON CODE. |

**Data values**

| Code | Meaning |
|---|---|
| A | Alcohol |
| C | Computer Equipment (Handheld Devices) |
| D | Drugs/Narcotics |
| N | Not Applicable (Mutually Exclusive) |
| R | Drone/ Unmanned aircraft system |

## DE 8A: Bias Motivation
Indicates whether or not the offense was motivated by the offender's bias and, if so, what kind.

- **Group:** A
- **Format:** 2-Character Numeric
- **Position:** 62-63 (Bias Motivation 1), 64-65 (Bias Motivation 2), 66-67 (Bias Motivation 3), 68-69 (Bias Motivation 4), 70-71 (Bias Motivation 5) (Offense Segment)
- **Occurrence:** Once to 5 times per Offense Segment
- **Mandatory:** Yes for Bias Motivation 1; Optional for Bias Motivations 2–5

**Edits**

| Error | Rule |
|---|---|
| 201 | (Bias Motivation) Must contain data when the data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 204 | (Bias Motivation) Must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 206 | (Bias Motivation) The data element contains multiple data values. When more than one code is entered, none can be duplicate codes. |
| 207 | (Bias Motivation) The data element can have multiple data values and was entered with multiple values. However, mutually exclusive values cannot be entered with any other data value. Refer to individual data elements for mutually exclusive data values. Sub-codes listed: 207A ERROR MUTUALLY EXCLUSIVE VALUE – SUSPECTED OF USING; 207B ERROR MUTUALLY EXCLUSIVE VALUE – BIAS MOTIVATION; 207C ERROR MUTUALLY EXCLUSIVE VALUE – CRIMINAL ACTIVITY/GANG INFORMATION; 207D ERROR MUTUALLY EXCLUSIVE VALUE – WEAPON CODE. |
| 270 | (Bias Motivation) Must be 88 = None when DE 6 (UCR Offense Code) is 09C = Justifiable Homicide. |

**Data values**

Race/Ethnicity/Ancestry:

| Code | Meaning |
|---|---|
| 11 | Anti-White |
| 12 | Anti-Black or African American |
| 13 | Anti-American Indian or Alaska Native |
| 14 | Anti-Asian |
| 15 | Anti-Multiple Races, Group |
| 16 | Anti-Native Hawaiian or Other Pacific Islander |
| 31 | Anti-Arab |
| 32 | Anti-Hispanic or Latino |
| 33 | Anti-Other Race/Ethnicity/Ancestry |

Religion:

| Code | Meaning |
|---|---|
| 21 | Anti-Jewish |
| 22 | Anti-Catholic |
| 23 | Anti-Protestant |
| 24 | Anti-Islamic (Muslim) |
| 25 | Anti-Other Religion |
| 26 | Anti-Multiple Religions, Group |
| 27 | Anti-Atheism/Agnosticism |
| 28 | Anti-Church of Jesus Christ |
| 29 | Anti-Jehovah’s Witness |
| 81 | Anti-Eastern Orthodox (Russian, Greek, Other) |
| 82 | Anti-Other Christian |
| 83 | Anti-Buddhist |
| 84 | Anti-Hindu |
| 85 | Anti-Sikh |

Sexual Orientation:

| Code | Meaning |
|---|---|
| 41 | Anti-Gay (Male) |
| 42 | Anti-Lesbian (Female) |
| 43 | Anti-Lesbian, Gay, Bisexual, or Transgender (Mixed Group) |
| 44 | Anti-Heterosexual |
| 45 | Anti-Bisexual |

Disability:

| Code | Meaning |
|---|---|
| 51 | Anti-Physical Disability |
| 52 | Anti-Mental Disability |

Gender:

| Code | Meaning |
|---|---|
| 61 | Anti-Male |
| 62 | Anti-Female |

Gender Identity:

| Code | Meaning |
|---|---|
| 71 | Anti-Transgender |
| 72 | Anti-Gender Non-Conforming |

None/Unknown:

| Code | Meaning |
|---|---|
| 88 | None (no bias) (mutually exclusive) |
| 99 | Unknown (offender’s motivation not known) (mutually exclusive) |

## DE 9: Location Type
The type of location/premises where each offense took place. Only one location type may be entered for each offense.

- **Group:** A
- **Format:** 2-Character Numeric
- **Position:** 45-46 (Offense Segment)
- **Occurrence:** Once per Offense Segment
- **Mandatory:** Yes

**Edits**

| Error | Rule |
|---|---|
| 201 | (Location Type) Must contain data when the data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 204 | (Location Type) Must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 205 | DE 9 (Location Type) of 58 = Cyberspace can only be entered when DE 6 Offense Code is one of the violations listed: 210 = Extortion/Blackmail; 250 = Counterfeiting/Forgery; 270 = Embezzlement; 280 = Stolen Property Offenses; 290 = Destruction/Damage/Vandalism of Property; 370 = Pornography/Obscene Material; 510 = Bribery; 26A = False Pretenses/Swindle/Confidence Game; 26B = Credit Card/Automated Teller Machine Fraud; 26C = Impersonation; 26D = Welfare Fraud; 26E = Wire Fraud; 26F = Identity Theft; 26G = Hacking/Computer Invasion; 26H = Money Laundering*; 39A = Betting/Wagering; 39B = Operating/Promoting/Assisting Gambling; 39C = Gambling Equipment Violations; 13C = Intimidation; 35A = Drug/Narcotic Violations; 35B = Drug Equipment Violations; 520 = Weapon Law Violations; 521 = Violation of National Firearm Act of 1934*; 526 = Explosives*; 64A = Human Trafficking, Commercial Sex Acts; 64B = Human Trafficking, Involuntary Servitude; 40A = Prostitution; 40B = Assisting or Promoting Prostitution; 40C = Purchasing Prostitution; 101 = Treason*; 103 = Espionage*. |

`*` Denotes offenses for federal and tribal LEA reporting only.

**Data values**

| Code | Meaning |
|---|---|
| 01 | Air/Bus/Train Terminal |
| 02 | Bank/Savings and Loan |
| 03 | Bar/Nightclub |
| 04 | Church/Synagogue/Temple/Mosque |
| 05 | Commercial/Office Building |
| 06 | Construction Site |
| 07 | Convenience Store |
| 08 | Department/Discount Store |
| 09 | Drug Store/Doctor’s Office/Hospital |
| 10 | Field/Woods |
| 11 | Government/Public Building |
| 12 | Grocery/Supermarket |
| 13 | Highway/Road/Alley/Street/Sidewalk |
| 14 | Hotel/Motel/Etc. |
| 15 | Jail/Prison/Penitentiary/Corrections Facility |
| 16 | Lake/Waterway/Beach |
| 17 | Liquor Store |
| 18 | Parking/Drop Lot/Garage |
| 19 | Rental Storage Facility |
| 20 | Residence/Home |
| 21 | Restaurant |
| 23 | Service/Gas Station |
| 24 | Specialty Store |
| 25 | Other/Unknown |
| 37 | Abandoned/Condemned Structure |
| 38 | Amusement Park |
| 39 | Arena/Stadium/Fairgrounds/Coliseum |
| 40 | ATM Separate from Bank |
| 41 | Auto Dealership New/Used |
| 42 | Camp/Campground |
| 44 | Daycare Facility |
| 45 | Dock/Wharf/Freight/Modal Terminal |
| 46 | Farm Facility |
| 47 | Gambling Facility/Casino/Race Track |
| 48 | Industrial Site |
| 49 | Military Installation |
| 50 | Park/Playground |
| 51 | Rest Area |
| 52 | School–College/University |
| 53 | School–Elementary/Secondary |
| 54 | Shelter–Mission/Homeless |
| 55 | Shopping Mall |
| 56 | Tribal Lands |
| 57 | Community Center |
| 58 | Cyberspace |

The source list has no entries for 22, 26-36 or 43.

## DE 10: Number of Premises Entered
The total number of structures (premises) entered when DE 6 (UCR Offense Code) is 220 = Burglary/Breaking & Entering and DE 9 (Location Type) is 14 = Hotel/Motel/Etc. or 19 = Rental Storage Facility. Premises may be the number of individual rooms, units, suites, storage compartments, etc. entered.

- **Group:** A
- **Format:** 2-Character Numeric
- **Position:** 47-48 (Offense Segment)
- **Occurrence:** Once per Offense Segment
- **Mandatory:** Conditional. Mandatory when DE 6 (UCR Offense Code) is 220 = Burglary/Breaking & Entering and DE 9 (Location Type) is 14 = Hotel/Motel/Etc. or 19 = Rental Storage Facility.

**Edits**

| Error | Rule |
|---|---|
| 202 | DE 10 (Number of Premises Entered) is not a numeric entry of 01 through 99. |
| 252 | (Number of Premises Entered) When DE 10 (Number of Premises Entered) is entered, DE 9 (Location Type) must be 14 = Hotel/Motel/Etc. or 19 = Rental Storage Facility, and DE 6 (UCR Offense Code) must be 220 = Burglary/Breaking & Entering. |
| 257 | (Number of Premises Entered) Must be entered if offense code is 220 = Burglary/Breaking & Entering and if DE 9 (Location Type) contains 14 = Hotel/Motel/Etc. or 19 = Rental Storage Facility. |

**Data values**

| Code | Meaning |
|---|---|
| 01–99 | Number of premises entered |

## DE 11: Method of Entry
Used when DE 6 (UCR Offense Code) is 220 = Burglary/Breaking & Entering to report whether Force or No Force was used by the burglar to enter the structure.

- **Group:** A
- **Format:** 1-Character Alphabetic
- **Position:** 49 (Offense Segment)
- **Occurrence:** Once per Offense Segment
- **Mandatory:** Conditional. Mandatory when DE 6 (UCR Offense Code) is 220 = Burglary/Breaking & Entering.

**Edits**

| Error | Rule |
|---|---|
| 204 | (Method of Entry) Must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 253 | (Method of Entry) Data element was not entered; it must be entered when UCR Offense Code of 220 = Burglary/Breaking & Entering has been entered. |
| 254 | (Method of Entry) Data element only applies to UCR Offense Code of 220 = Burglary/Breaking & Entering. Since a Burglary offense was not entered, the Method of Entry should not have been entered. |

**Data values**

| Code | Meaning |
|---|---|
| F | Force |
| N | No Force |

## DE 12: Type Criminal Activity/Gang Information
Indicates the criminal activity/gang information of the offenders for certain offenses.

- **Group:** A
- **Format:** 1-Character Alphabetic
- **Position:** 50 (Activity 1), 51 (Activity 2), 52 (Activity 3) (Offense Segment)
- **Occurrence:** 3 times per Offense Segment
- **Mandatory:** Conditional. Mandatory when DE 6 (UCR Offense Code) is: 250 = Counterfeiting/Forgery; 280 = Stolen Property Offenses; 30C = Smuggling Illegal Aliens*; 35A = Drug/Narcotic Violations; 35B = Drug Equipment Violations; 39C = Gambling Equipment Violations; 370 = Pornography/Obscene Material; 49A = Harboring Escapee/Concealing Arrest*; 520 = Weapon Law Violations; 521 = Violation of National Firearms Act of 1934*; 522 = Weapons of Mass Destruction*; 526 = Explosives*; 58A = Import Violations*; 58B = Export Violations*; 61A = Federal Liquor Offenses*; 61B = Federal Tobacco Offenses*; 620 = Wildlife Trafficking*; 720 = Animal Cruelty.

`*` Denotes offenses for federal and tribal LEA reporting only.

**Edits**

| Error | Rule |
|---|---|
| 204 | (Type Criminal Activity/Gang Information) Must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 206 | (Type Criminal Activity/Gang Information) The data element contains multiple data values. When more than one code is entered, none can be duplicate codes. |
| 207 | (Type Criminal Activity/Gang Information) The data element can have multiple data values and was entered with multiple values. However, mutually exclusive values cannot be entered with any other data value. Refer to individual data elements for mutually exclusive data values. |
| 219 | Type Criminal Activity codes of B, C, D, E, O, P, T or U are mandatory; W is conditional for the following offenses: 250 = Counterfeiting/Forgery; 30C = Smuggling Illegal Aliens*; 39C = Gambling Equipment Violations; 370 = Pornography/Obscene Material; 49A = Harboring Escapee/Concealing Arrest*; 522 = Weapons of Mass Destruction*; 526 = Explosives*; 58A = Import Violations*; 58B = Export Violations*; 61A = Federal Liquor Offenses*; 61B = Federal Tobacco Offenses*; 620 = Wildlife Trafficking*. <!-- VERIFY: the source prints error code 219 once for one multi-part table cell; this row and the nine 219 rows below are the parts of that cell, source lines 2635-2738 (code at line 2654) --> |
| 219 | Type Criminal Activity codes of B, C, D, E, O, P, T or U are mandatory; J, G, N and W are conditional for the following offenses: 280 = Stolen Property Offenses; 35A = Drug/Narcotic Violations; 35B = Drug Equipment Violations. |
| 219 | Type Criminal Activity codes of B, C, D, E, O, P, T or U are mandatory; R, and W are conditional for the following offenses: 520 = Weapon Law Violations; 521 = Violation of National Firearm Act of 1934*. |
| 219 | Gang information codes of J, G, N, O, W, and R are valid codes for the following offenses: 09A = Murder and Nonnegligent Manslaughter; 09B = Negligent Manslaughter; 100 = Kidnapping/Abduction; 11A = Rape; 11B = Sodomy; 11C = Sexual Assault With An Object; 11D = Criminal Sexual Contact; 120 = Robbery; 13A = Aggravated Assault; 13B = Simple Assault; 13C = Intimidation; 210 = Extortion/Blackmail. <!-- VERIFY: 13C and 09B each appear in two 219 lists with different allowed codes (13C here and in the J, G, N, O, W list; 09B here and in the J, G, N, R list), source lines 2665, 2677, 2682, 2727 --> |
| 219 | Gang information codes of J, G, N, O, and W are applicable for the following offenses: 13C = Intimidation; 200 = Arson; 220 = Burglary; 240 = Motor Vehicle Theft; 270 = Embezzlement; 290 = Destruction/Damage/Vandalism of Property; 510 = Bribery; 23A = Pocket-picking; 23B = Purse-snatching; 23C = Shoplifting; 23D = Theft from Building; 23E = Theft from Coin-operated Machine or Device; 23F = Theft from Motor Vehicle; 23G = Theft of Motor Vehicle parts or accessories; 23H = All other Larceny; 26A = False Pretenses/Swindle/Confidence Game; 26B = Credit Card/Automated teller machine fraud; 26C = Impersonation; 26E = Wire fraud; 26G = Hacking/ Computer Invasion; 39A = Betting/Wagering; 39B = Operating/Promoting/Assisting gambling; 39D = Sports tampering; 40A = Prostitution; 40B = Assisting or Promoting Prostitution. |
| 219 | Gang information codes of J, G, N, E, T, W and R are applicable for the following offenses: 64A = Human Trafficking, Commercial Sex Acts; 64B = Human Trafficking, Involuntary servitude. |
| 219 | Gang information codes of J, G, N, D, O, and W are applicable for the following offense: 26F = Identity theft. |
| 219 | Gang information codes of J, G, N, and R are applicable for the following offense: 09B = Negligent Manslaughter. |
| 219 | Gang information codes of O, and W are applicable for the following offenses: 26D = Welfare fraud; 101 = Treason*; 103 = Espionage*; 26H = Money laundering*. |
| 219 | Criminal Activity codes of A, F, I, or S are mandatory; J, G, N, O, and W are conditional for the following offense: 720 = Animal Cruelty. |
| 220 | DE 12 (Type Criminal Activity/Gang Information) must be populated with a valid data value and cannot be blank when DE 6 (UCR Offense Code) is: 250 = Counterfeiting/Forgery; 280 = Stolen Property Offenses; 30C = Smuggling Illegal Aliens*; 35A = Drug/Narcotic Violations; 35B = Drug Equipment Violations; 39C = Gambling Equipment Violations; 370 = Pornography/Obscene Material; 49A = Harboring Escapee/Concealing Arrest*; 520 = Weapon Law Violations; 521 = Violation of National Firearms Act of 1934*; 522 = Weapons of Mass Destruction*; 526 = Explosives*; 58A = Import Violations*; 58B = Export Violations*; 61A = Federal Liquor Offenses*; 61B = Federal Tobacco Offenses*; 620 = Wildlife Trafficking*; 720 = Animal Cruelty. |

`*` Denotes offenses for federal and tribal LEA reporting only.

**Data values**

Criminal Activity:

| Code | Meaning |
|---|---|
| A | Simple/Gross neglect (unintentionally, intentionally, or knowingly failing to provide food, water, shelter, veterinary care, hoarding, etc.) |
| B | Buying/Receiving |
| C | Cultivating |
| D | Distributing/Selling |
| E | Exploiting Children |
| F | Organized Abuse (Dog Fighting and Cock Fighting) |
| I | Intentional Abuse and Torture (tormenting, mutilating, maiming, poisoning, or abandonment) |
| O | Operating/Promoting/ Assisting/Abetting |
| P | Possessing/Concealing |
| R | Stolen Firearm |
| S | Animal Sexual Abuse (Bestiality) |
| T | Transporting/Transmitting/Importing |
| U | Using/Consuming |
| W | Conspiracy |

Gang Information:

| Code | Meaning |
|---|---|
| J | Juvenile Gang |
| G | Other Gang |
| N | None/Unknown (Mutually Exclusive with value of J and G only) |

## DE 13: Type Weapon/Force Involved
The type of weapon or force used by the offender.

- **Group:** A
- **Format:** 2-Character Numeric
- **Position:** 53-54 (Weapon 1), 56-57 (Weapon 2), 59-60 (Weapon 3) (Offense Segment)
- **Occurrence:** 3 times per Offense Segment
- **Mandatory:** Conditional. Mandatory when DE 6 (UCR Offense Code) is: 09A = Murder and Nonnegligent Manslaughter; 09B = Negligent Manslaughter; 09C = Justifiable Homicide; 100 = Kidnapping/Abduction; 11A = Rape; 11B = Sodomy; 11C = Sexual Assault With An Object; 11D = Criminal Sexual Contact; 120 = Robbery; 13A = Aggravated Assault; 13B = Simple Assault; 210 = Extortion; 520 = Weapon Law Violations; 521 = Violation of National Firearm Act of 1934*; 522 = Weapons of Mass Destruction*; 526 = Explosives*; 64A = Human Trafficking, Commercial Sex Acts; 64B = Human Trafficking, Involuntary Servitude.

`*` Denotes offenses for federal and tribal LEA reporting only.

**Edits**

| Error | Rule |
|---|---|
| 204 | (Type Weapon/Force Involved) Must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 206 | (Type Weapon/Force Involved) The data element contains multiple data values. When more than one code is entered, none can be duplicate codes. |
| 207 | (Type Weapon/Force Involved) The data element can have multiple data values and was entered with multiple values. However, mutually exclusive values cannot be entered with any other data value. Refer to individual data elements for mutually exclusive data values. |
| 221 | (Type Weapon/Force Involved) Must be populated with a valid data value and cannot be blank when DE 6 (UCR Offense Code) is: 09A = Murder and Nonnegligent Manslaughter; 09B = Negligent Manslaughter; 09C = Justifiable Homicide; 100 = Kidnapping/Abduction; 11A = Rape; 11B = Sodomy; 11C = Sexual Assault With An Object; 11D = Criminal Sexual Contact; 120 = Robbery; 13A = Aggravated Assault; 13B = Simple Assault; 210 = Extortion/Blackmail; 520 = Weapon Law Violations; 521 = Violation of National Firearm Act of 1934*; 522 = Weapons of Mass Destruction*; 526 = Explosives*; 64A = Human Trafficking, Commercial Sex Acts; 64B = Human Trafficking, Involuntary Servitude. |
| 222 | (Type of Weapon/Force Involved) Type of Weapon/Force Involved can only be entered when the UCR Offense Code is: 09A = Murder and Nonnegligent Manslaughter; 09B = Negligent Manslaughter; 09C = Justifiable Homicide; 100 = Kidnapping/Abduction; 11A = Rape; 11B = Sodomy; 11C = Sexual Assault With An Object; 11D = Criminal Sexual Contact; 120 = Robbery; 13A = Aggravated Assault; 13B = Simple Assault; 210 = Extortion/Blackmail; 520 = Weapon Law Violations; 521 = Violation of National Firearm Act of 1934*; 522 = Weapons of Mass Destruction*; 526 = Explosives*; 64A = Human Trafficking, Commercial Sex Acts; 64B = Human Trafficking, Involuntary Servitude. |
| 267 | (Type Weapon/Force Involved) If a homicide offense is submitted, DE 13 (Type Weapon/Force Involved) cannot have 99 = None. Some type of weapon/force must be used in a homicide offense. |
| 269 | (Type Weapon/Force Involved) If DE 6 (UCR Offense Code) is 13B = Simple Assault and the weapon involved is 11 = Firearm, 12 = Handgun, 13 = Rifle, 14 = Shotgun, or 15 = Other Firearm, then the offense should instead be classified as 13A = Aggravated Assault. |

`*` Denotes offenses for federal and tribal LEA reporting only.

**Data values**

| Code | Meaning |
|---|---|
| 11 | Firearm |
| 12 | Handgun |
| 13 | Rifle |
| 14 | Shotgun |
| 15 | Other Firearm |
| 20 | Knife/Cutting Instrument (knives, razors, hatchets, axes, cleavers, scissors, glass, broken bottles, ice picks, etc.) |
| 30 | Blunt Object (baseball bats, butt of handgun, clubs, bricks, jack handles, tire irons, bottles, etc.) |
| 35 | Motor Vehicle/Vessel |
| 40 | Personal Weapons (hands, fist, feet, arms, teeth, etc.) |
| 50 | Poison |
| 60 | Explosives |
| 65 | Fire/Incendiary Device |
| 70 | Drugs/Narcotics/Sleeping Pills |
| 85 | Asphyxiation |
| 90 | Other (BB guns, pellet guns, tasers, pepper spray, stun guns, deadly/ dangerous/communicable diseases, etc.) |
| 95 | Unknown |
| 99 | None (Mutually Exclusive) |

## DE 13: Automatic Weapon Indicator
Indicates whether a firearm identified in DE 13 (Type Weapons/Force Involved) is an automatic firearm, i.e., any firearm that shoots or is designed to shoot more than one shot at a time by a single pull of the trigger without manual reloading. Reporting agencies should insert the letter "A" to indicate an automatic weapon was involved in an incident and leave the data element blank if an automatic weapon was not involved in the incident.

- **Group:** A
- **Format:** 1-Character Alphabetic
- **Position:** 55 (Indicator 1), 58 (Indicator 2), 61 (Indicator 3) (Offense Segment)
- **Occurrence:** 3 times per Offense Segment
- **Mandatory:** Conditional

**Edits**

| Error | Rule |
|---|---|
| 204 | (Automatic Weapon Indicator) Must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 255 | (Automatic Weapon Indicator) Must be A = Fully Automatic or blank = Not Fully Automatic. |

**Data values**

| Code | Meaning |
|---|---|
| A | Automatic |
| (blank) | Not Automatic |

Each indicator position follows its weapon position: Weapon 1 at 53-54 with Indicator 1 at 55, Weapon 2 at 56-57 with Indicator 2 at 58, Weapon 3 at 59-60 with Indicator 3 at 61. This section of the spec does not list which weapon codes may carry the indicator beyond "a firearm identified in Data Element 13".

## Section 3.3.4: Property Segment

The Property Segment is used to describe the type, value, and (for drugs and narcotics seized in drug cases) quantity of property involved in the incident and is only submitted for Kidnapping/Abduction, Crimes against Property, Drug/Narcotic Offenses, and Gambling Offenses. A separate Property Segment must be submitted for each type of property loss, recovery, seizure, etc., that occurred in the incident.

In addition to the data elements below, the Property Segment also contains the Header Data Elements (Section 3.3.1), DE 1 (ORI) and DE 2 (Incident Number).

## DE 14: Type Property Loss/Etc.
Describes the type of property loss, recovery, seizure, etc., which occurred in the incident.

- **Group:** A
- **Format:** 1-Character Numeric
- **Position:** 38 (Property Segment)
- **Occurrence:** Once per Property Segment
- **Mandatory:** Conditional. Mandatory when DE 6 (UCR Offense Code) contains Kidnapping/Abduction, Crimes against Property, Drug/Narcotic Offenses, Liquor and Tobacco Violations*, Violation of National Firearm Act of 1934*, Weapons of Mass Destruction*, Explosives Violation*, Money Laundering*, Commerce Violations*, Gambling Offenses, or Wildlife Trafficking*.

`*` Denotes offenses for federal and tribal LEA reporting only.

**Edits**

| Error | Rule |
|---|---|
| 072 | Segment Level 3 (Property Segment) must be submitted with DE 14 (Type Property Loss/Etc.) as 7 = Stolen/Etc. before it can be submitted as 5 = Recovered for the same property in DE 15 (Property Description). Any property being reported as recovered must first be reported as stolen. Exceptions: (1) DE 6 (UCR Offense Code) contains an offense that allows property to be recovered without first being stolen in that same incident (i.e., 250 = Counterfeiting/Forgery and 280 = Stolen Property Offenses, 58B = Export Violations*); (2) a vehicle was stolen and the recovered property in DE 15 (Property Description) is 38 = Vehicle Parts/Accessories. |
| 077 | (Type Property Loss/Etc.) Must be 1 = None or 8 = Unknown when DE 6 (UCR Offense Code) contains an offense of Crimes Against Property or an offense of 100 = Kidnapping/Abduction, Drug/Narcotic Offenses, 521 = Violation of National Firearms Act of 1934*, 522 = Weapons of Mass Destruction*, 526 = Explosives*, 26H = Money Laundering*, Commerce Violations*, or Gambling Offenses and DE 7 (Offense Attempted/Completed/Unfounded) is A = Attempted. |
| 078 | (Type Property Loss/Etc.) Must be 1 = None or 5 = Recovered when DE 6 (UCR Offense Code) is 280 = Stolen Property Offenses and DE 7 (Offense Attempted/Completed/Unfounded) is C = Completed. |
| 078 | (Type Property Loss/Etc.) Must be 1 = None, 5 = Recovered, 7 = Stolen/Etc., or 8 = Unknown when DE 6 (UCR Offense Code) is 100 = Kidnapping/Abduction, 220 = Burglary/Breaking & Entering, or 510 = Bribery and DE 7 (Offense Attempted/Completed/Unfounded) is C = Completed. |
| 078 | (Type Property Loss/Etc.) Must be 1 = None or 6 = Seized when DE 6 (UCR Offense Code) is 35A = Drug/Narcotic Offenses or 35B = Drug Equipment Violations, 521 = Violation of National Firearm Act of 1934*, 522 = Weapons of Mass Destruction*, 526 = Explosives*, 58A = Import Violations*, 61A = Federal Liquor Offenses*, 61B = Tobacco Offenses*, 620 = Wildlife Trafficking*, and DE 7 (Offense Attempted/Completed/Unfounded) is Completed. |
| 078 | (Type Property Loss/Etc.) Must be 2 = Burned when DE 6 (UCR Offense Code) is 200 = Arson and DE 7 (Offense Attempted/Completed/Unfounded) is C = Completed. |
| 078 | (Type Property Loss/Etc.) Must be 3 = Counterfeited/Forged, 5 = Recovered, or 6 = Seized when DE 6 (UCR Offense Code) is 250 = Counterfeiting/Forgery, 58B = Export Violations*, and DE 7 (Offense Attempted/Completed/Unfounded) is C = Completed. |
| 078 | (Type Property Loss/Etc.) Must be 4 = Destroyed/Damaged/Vandalized when DE 6 (UCR Offense Code) is 290 = Destruction/Damage/Vandalism of Property and DE 7 (Offense Attempted/Completed/Unfounded) is C = Completed. |
| 078 | (Type Property Loss/Etc.) Must be 5 = Recovered or 7 = Stolen/Etc. when DE 6 (UCR Offense Code) is any of the following and DE 7 (Offense Attempted/Completed/Unfounded) is C = Completed: 120 = Robbery; 210 = Extortion/Blackmail; 23A = Pocket-picking; 23B = Purse-snatching; 23C = Shoplifting; 23D = Theft from Building; 23E = Theft from Coin-Operated Machine or Device; 23F = Theft from Motor Vehicle; 23G = Theft of Motor Vehicle Parts or Accessories; 23H = All Other Larceny; 240 = Motor Vehicle Theft; 26A = False Pretenses/Swindle/Confidence Game; 26B = Credit Card/Automated Teller Machine Fraud; 26C = Impersonation; 26D = Welfare Fraud; 26E = Wire Fraud; 26F = Identity Theft; 26G = Hacking/Computer Invasion; 26H = Money Laundering*; 270 = Embezzlement. |
| 078 | DE 14 (Type Property Loss/Etc.) must be 6 = Seized when DE 6 (UCR Offense Code) is any of the following and DE 7 (Offense Attempted/Completed/Unfounded) is C = Completed: 39A = Betting/Wagering; 39B = Operating/Promoting/Assisting Gambling; 39C = Gambling Equipment Violation; 39D = Sports Tampering. |
| 081 | If Type Property Loss is 1 = None, then an Offense Segment must be submitted in which DE 6 (UCR Offense Code) contains a valid offense for Type Loss 1 = None and an applicable DE 7 (Offense Attempted/Completed/Unfounded) must exist for that offense. The valid offense/attempted-completed combinations are in the "Type Loss 1 = None" column of the first table under "Error 081" below. |
| 081 | If Type Property Loss is 2 = Burned, then an Offense Segment must be submitted in which DE 6 (UCR Offense Code) contains an offense of 200 = Arson, and DE 7 (Offense Attempted/Completed/Unfounded) must be C = Completed. |
| 081 | If Type Property Loss is 3 = Counterfeiting/Forgery (wording of this edit), then an Offense Segment must be submitted in which DE 6 (UCR Offense Code) contains an offense of 250 = Counterfeiting/Forgery, 58B = Export Violations*, and DE 7 (Offense Attempted/Completed/Unfounded) must be C = Completed. |
| 081 | If Type Property Loss is 4 = Damaged/Destroyed (wording of this edit), then an Offense Segment must be submitted in which DE 6 (UCR Offense Code) contains an offense of 290 = Destruction/Damage/Vandalism of Property, and DE 7 (Offense Attempted/Completed/Unfounded) must be C = Completed. |
| 081 | If Type Property Loss is 5 = Recovered, then an Offense Segment must be submitted in which DE 6 (UCR Offense Code) contains a valid offense for Type Loss 5 = Recovered and DE 7 (Offense Attempted/Completed/Unfounded) must be C = Completed. The valid completed offenses are in the second table under "Error 081" below. |
| 081 | If Type Property Loss is 6 = Seized, then an Offense Segment must be submitted in which DE 6 (UCR Offense Code) contains a valid offense for Type Loss 6 = Seized and DE 7 (Offense Attempted/Completed/Unfounded) must be C = Completed. The valid completed offenses are in the second table under "Error 081" below. |
| 081 | If Type Property Loss is 7 = Stolen/Etc., then an Offense Segment must be submitted in which DE 6 (UCR Offense Code) contains a valid offense for Type Loss 7 = Stolen/Etc. and DE 7 (Offense Attempted/Completed/Unfounded) must be C = Completed. The valid completed offenses are in the second table under "Error 081" below. |
| 081 | If Type Property Loss is 8 = Unknown, then an Offense Segment must be submitted in which DE 6 (UCR Offense Code) contains a valid offense for Type Loss 8 = Unknown and an applicable DE 7 (Offense Attempted/Completed/Unfounded) must exist for that offense. The valid offense/attempted-completed combinations are in the "Type Loss 8 = Unknown" column of the first table under "Error 081" below. |
| 301 | Must contain data when the data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 304 | (Type Property Loss/Etc.) Must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 352 | (Type Property Loss/Etc.) Referenced data elements must be blank when one of the following criteria is met: (1) If DE 14 (Type Property Loss/Etc.) is 8 = Unknown, then DE 15 through 22 must be blank. (2) If DE 14 (Type Property Loss/Etc.) is 1 = None and DE 6 (UCR Offense Code) is 35A = Drug/Narcotic Violations, then DE 15 through 19 and 21 through 22 must be blank, and DE 20 (Suspected Drug Type) must be entered. DE 20 exception: the incident consists of multiple offense segments where at least one offense code is not 35A = Drug/Narcotic Violations and requires property to be entered. (3) If DE 14 (Type Property Loss/Etc.) is 1 = None and the incident has no Offense Segments with a DE 6 (UCR Offense Code) of 35A = Drug/Narcotic Violations, then DE 15 through 22 must be blank. |
| 372 | (Type Property Loss/Etc.) When DE 14 is 2 = Burned, 3 = Counterfeited/Forged, 4 = Destroyed/Damaged/Vandalized, 5 = Recovered, 6 = Seized, or 7 = Stolen/Etc., DE 15 through 22 must have applicable entries in the segment. |

`*` Denotes offenses for federal and tribal LEA reporting only.

**Data values**

| Code | Meaning |
|---|---|
| 1 | None |
| 2 | Burned (includes damage caused in fighting the fire) |
| 3 | Counterfeited/Forged |
| 4 | Destroyed/Damaged/Vandalized |
| 5 | Recovered (to impound property that was previously stolen) |
| 6 | Seized (to impound property that was not previously stolen) |
| 7 | Stolen/Etc. (includes bribed, defrauded, embezzled, extorted, ransomed, robbed, etc.) |
| 8 | Unknown |

### Error 081: valid offenses by Type Property Loss

Valid offense/attempted-completed combinations for Type Loss 1 = None and Type Loss 8 = Unknown (the two source lists name the same offenses in the same order; A = Attempted, A/C = Attempted/Completed):

| Offense code | Offense | Type Loss 1 = None | Type Loss 8 = Unknown |
|---|---|---|---|
| 200 | Arson | A | A |
| 510 | Bribery | A/C | A/C |
| 220 | Burglary/Breaking & Entering | A/C | A/C |
| 250 | Counterfeiting/Forgery | A | A |
| 290 | Destruction/Damage/Vandalism of Property | A | A |
| 35A | Drug/Narcotic Violations | A/C | A |
| 35B | Drug Equipment Violations | A/C | A |
| 270 | Embezzlement | A | A |
| 210 | Extortion/Blackmail | A | A |
| 26A | False Pretenses/Swindle/Confidence Game | A | A |
| 26B | Credit Card/Automated Teller Machine Fraud | A | A |
| 26C | Impersonation | A | A |
| 26D | Welfare Fraud | A | A |
| 26E | Wire Fraud | A | A |
| 26F | Identity Theft | A | A |
| 26G | Hacking/Computer Invasion | A | A |
| 39A | Betting/Wagering | A | A |
| 39B | Operating/Promoting/Assisting Gambling | A | A |
| 39C | Gambling Equipment Violations | A | A |
| 39D | Sports Tampering | A | A |
| 100 | Kidnapping/Abduction | A/C | A/C |
| 23A | Pocket-picking | A | A |
| 23B | Purse-snatching | A | A |
| 23C | Shoplifting | A | A |
| 23D | Theft From Building | A | A |
| 23E | Theft From Coin-Operated Machine or Device | A | A |
| 23F | Theft From Motor Vehicle | A | A |
| 23G | Theft of Motor Vehicle Parts or Accessories | A | A |
| 23H | All Other Larceny | A | A |
| 240 | Motor Vehicle Theft | A | A |
| 120 | Robbery | A | A |
| 280 | Stolen Property Offenses | A/C | A |
| 26H | Money Laundering* | A | A |
| 521 | Violation of National Firearms Act of 1934* | A/C | A |
| 522 | Weapons of Mass Destruction* | A/C | A |
| 526 | Explosives* | A/C | A |
| 58A | Import Violations* | A/C | A |
| 58B | Export Violations* | A | A |
| 61A | Federal Liquor Offenses* | A/C | A |
| 61B | Federal Tobacco Offenses* | A/C | A |
| 620 | Wildlife Trafficking* | A/C | A |

Valid offenses for Type Loss 2 through 7 (DE 7 must be C = Completed in every case):

| Type Property Loss | Valid completed offenses |
|---|---|
| 2 = Burned | 200 = Arson |
| 3 = Counterfeiting/Forgery | 250 = Counterfeiting/Forgery; 58B = Export Violations* |
| 4 = Damaged/Destroyed | 290 = Destruction/Damage/Vandalism of Property |
| 5 = Recovered | 510 = Bribery; 220 = Burglary/Breaking & Entering; 250 = Counterfeiting/Forgery; 270 = Embezzlement; 210 = Extortion/Blackmail; 26A = False Pretenses/Swindle/Confidence Game; 26B = Credit Card/Automated Teller Machine Fraud; 26C = Impersonation; 26D = Welfare Fraud; 26E = Wire Fraud; 26F = Identity Theft; 26G = Hacking/Computer Invasion; 26H = Money Laundering*; 100 = Kidnapping/Abduction; 23A = Pocket-picking; 23B = Purse-snatching; 23C = Shoplifting; 23D = Theft From Building; 23E = Theft From Coin Operated Machine; 23F = Theft From Motor Vehicle; 23G = Theft of Motor Vehicle Parts or Accessories; 23H = All Other Larceny; 58B = Export Violations*; 240 = Motor Vehicle Theft; 120 = Robbery; 280 = Stolen Property Offenses |
| 6 = Seized | 250 = Counterfeiting/Forgery; 35A = Drug/Narcotics Violations; 35B = Drug Equipment Violations; 39A = Betting/Wagering; 39B = Operating/Promoting/Assisting Gambling; 39C = Gambling Equipment; 39D = Sports Tampering; 521 = Violation of National Firearms Act of 1934*; 522 = Weapons of Mass Destruction*; 526 = Explosives*; 58A = Import Violations*; 58B = Export Violations*; 61A = Federal Liquor Offenses*; 61B = Federal Tobacco Offenses*; 620 = Wildlife Trafficking* |
| 7 = Stolen/Etc. | 510 = Bribery; 220 = Burglary/Breaking & Entering; 270 = Embezzlement; 210 = Extortion/Blackmail; 26A = False Pretenses/Swindle/Confidence Game; 26B = Credit Card/Automated Teller Machine Fraud; 26C = Impersonation; 26D = Welfare Fraud; 26E = Wire Fraud; 26F = Identity Theft; 26G = Hacking/Computer Invasion; 26H = Money Laundering*; 100 = Kidnapping/Abduction; 23A = Pocket-picking; 23B = Purse-snatching; 23C = Shoplifting; 23D = Theft From Building; 23E = Theft From Coin Operated Machine; 23F = Theft From Motor Vehicle; 23G = Theft of Motor Vehicle Parts or Accessories; 23H = All Other Larceny; 240 = Motor Vehicle Theft; 120 = Robbery |

`*` Denotes offenses for federal and tribal LEA reporting only.

## DE 15: Property Description
Describes the property that was burned, counterfeited, destroyed/damaged/vandalized, etc., as a result of the incident. When more than 10 types of property are involved, enter the data values and values of property for the 9 most valuable in DE 15 (Property Description) and DE 16 (Value of Property), respectively, and enter 77 = Other in Description 10 (DE 15) along with the remaining property's total value in Value 10 (DE 16). Multiple values of the same Property Description are not allowed, i.e., only enter aircraft or automobile one time as property description; do not enter multiples of a single property description.

- **Group:** A
- **Format:** 2-Character Numeric
- **Position:** 39-40 (Description 1), 58-59 (Description 2), 77-78 (Description 3), 96-97 (Description 4), 115-116 (Description 5), 134-135 (Description 6), 153-154 (Description 7), 172-173 (Description 8), 191-192 (Description 9), 210-211 (Description 10) (Property Segment)
- **Occurrence:** 10 times per Property Segment
- **Mandatory:** Conditional. Mandatory when DE 14 (Type Property Loss/Etc.) is 2 = Burned, 3 = Counterfeited/Forged, 4 = Destroyed/Damaged/Vandalized, 5 = Recovered, 6 = Seized, or 7 = Stolen/Etc.

**Edits**

| Error | Rule |
|---|---|
| 072 | Segment Level 3 (Property Segment) must be submitted with DE 14 (Type Property Loss/Etc.) as 7 = Stolen/Etc. before it can be submitted as 5 = Recovered for the same property in DE 15 (Property Description). Any property being reported as recovered must first be reported as stolen. Exceptions: (1) DE 6 (UCR Offense Code) contains an offense that allows property to be recovered without first being stolen in that same incident (i.e., 250 = Counterfeiting/Forgery and 280 = Stolen Property Offenses, 58B = Export Violations*); (2) a vehicle was stolen and the recovered property in DE 15 (Property Description) is 38 = Vehicle Parts/Accessories. |
| 304 | (Property Description) Must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 306 | (Property Description) The data element contains multiple data values. When more than one code is entered, none can be duplicate codes. Refer to individual data elements for exceptions. |
| 353 | DE 15 (Property Description) is 88 = Pending Inventory, but DE 16 (Value of Property) is not $1. |
| 359 | (Property Description) Must be one of 03 = Automobiles, 05 = Buses, 24 = Other Motor Vehicles, 28 = Recreational Vehicles, 37 = Trucks when DE 6 (UCR Offense Code) is 240 = Motor Vehicle Theft, and DE 18 (Number of Stolen Motor Vehicles) or DE 19 (Number of Recovered Motor Vehicles) contains a data value of 01-99. |
| 375 | (Property Description) At least one DE 15 (Property Description) code must be entered when DE 14 (Type Property Loss/Etc.) contains Property Segment(s) for: 2 = Burned; 3 = Counterfeited/Forged; 4 = Destroyed/Damaged/Vandalized; 5 = Recovered; 6 = Seized; 7 = Stolen/Etc. |
| 387 | (Property Description) (1) If 35A = Drug/Narcotic Violation Offense exists without a 35B = Drug Equipment Violation Offense and a Property Type of 6 = Seized and Property Description of 11 = Drug/Narcotic Equipment and no other crimes requiring a Property Segment exist. (2) If 35B = Drug Equipment Violation Offense exists without 35A = Drug/Narcotic Violation Offense and a Property Type of 6 = Seized and Property Description of 10 = Drugs/Narcotics and no other crimes requiring a Property Segment exist. <!-- VERIFY: the source gives only these two "If ..." conditions and no consequence clause; read as the two conditions that raise error 387, source lines 3497-3507 --> |
| 390 | (Property Description) Must contain a data value that is logical for one or more of the Crime Against Property offenses entered in DE 6 (UCR Offense Code); see Table 3-28 below. Illogical combinations include: (1) property descriptions for structures are illogical with 220 = Burglary/Breaking & Entering or 240 = Motor Vehicle Theft; (2) property descriptions for items that would not fit in a purse or pocket (aircraft, vehicles, structures, a person's identity, watercraft, etc.) are illogical with 23A = Pocket-picking or 23B = Purse-snatching; (3) property descriptions that cannot be shoplifted due to other UCR definitions (aircraft, vehicles, structures, a person's identity, watercraft, etc.) are illogical with 23C = Shoplifting; (4) property descriptions for vehicles and structures are illogical with 23D = Theft from Building, 23E = Theft from Coin-Operated Machine or Device, 23F = Theft from Motor Vehicle, and 23G = Theft of Motor Vehicle Parts or Accessories; (5) property descriptions for vehicles are illogical with 23H = All Other Larceny. |

`*` Denotes offenses for federal and tribal LEA reporting only.

**Data values**

| Code | Meaning |
|---|---|
| 01 | Aircraft |
| 02 | Alcohol |
| 03 | Automobiles |
| 04 | Bicycles |
| 05 | Buses |
| 06 | Clothes/Furs |
| 07 | Computer Hardware/Software |
| 08 | Consumable Goods |
| 09 | Credit/Debit Cards |
| 10 | Drugs/Narcotics |
| 11 | Drug/Narcotic Equipment |
| 12 | Farm Equipment |
| 13 | Firearms |
| 14 | Gambling Equipment |
| 15 | Heavy Construction/Industrial Equipment |
| 16 | Household Goods |
| 17 | Jewelry/Precious Metals/Gems |
| 18 | Livestock |
| 19 | Merchandise |
| 20 | Money |
| 21 | Negotiable Instruments |
| 22 | Nonnegotiable Instruments |
| 23 | Office-type Equipment |
| 24 | Other Motor Vehicles |
| 25 | Purses/Handbags/Wallets |
| 26 | Radios/TVs/VCRs/DVD Players |
| 27 | Recordings–Audio/Visual |
| 28 | Recreational Vehicles |
| 29 | Structures–Single Occupancy Dwellings |
| 30 | Structures–Other Dwellings |
| 31 | Structures–Other Commercial/Business |
| 32 | Structures–Industrial/Manufacturing |
| 33 | Structures–Public/Community |
| 34 | Structures–Storage |
| 35 | Structures–Other |
| 36 | Tools |
| 37 | Trucks |
| 38 | Vehicle Parts/Accessories |
| 39 | Watercraft |
| 41 | Aircraft Parts/Accessories |
| 42 | Artistic Supplies/Accessories |
| 43 | Building Materials |
| 44 | Camping/Hunting/Fishing Equipment/Supplies |
| 45 | Chemicals |
| 46 | Collections/Collectibles |
| 47 | Crops |
| 48 | Documents/Personal or Business |
| 49 | Explosives |
| 59 | Firearm Accessories |
| 64 | Fuel |
| 65 | Identity Documents |
| 66 | Identity–Intangible |
| 67 | Law Enforcement Equipment |
| 68 | Lawn/Yard/Garden Equipment |
| 69 | Logging Equipment |
| 70 | Medical/Medical Lab Equipment |
| 71 | Metals, Non-Precious |
| 72 | Musical Instruments |
| 73 | Pets |
| 74 | Photographic/Optical Equipment |
| 75 | Portable Electronic Communications |
| 76 | Recreational/Sports Equipment |
| 77 | Other |
| 78 | Trailers |
| 79 | Watercraft Equipment/Parts/Accessories |
| 80 | Weapons–Other |
| 88 | Pending Inventory |

The source list has no entries for 40, 50-58, 60-63 or 81-87.

### Table 3-28: illogical property descriptions by offense (error 390)

Section 3.3.4.2.1, "Illogical Property Description for the Offense(s) Submitted": the property offenses below cannot have illogical property descriptions for stolen and/or recovered property. This includes Window submissions of recovered property. When the offense has fewer allowable values than not allowed, the allowable values are shown instead; these are indicated by YES or NO under the Allowed column. If multiple property offenses are submitted in an incident and one or more property offenses not listed below are present (e.g., embezzlement), then this edit is bypassed.

Every row of the source table is marked NO. <!-- VERIFY: the offense labels sit beside a run of rows in the PDF layout; the row-to-offense grouping below is inferred from where the property code sequence restarts, source lines 3623-3706 -->

| Offense(s) | Allowed | Property description code | Property description (as printed in the table) |
|---|---|---|---|
| 220 BURGLARY; 240 MOTOR VEHICLE THEFT | NO | 29 | Structures-Single Occupancy Dwellings |
| 220 BURGLARY; 240 MOTOR VEHICLE THEFT | NO | 30 | Structures-Other Dwellings |
| 220 BURGLARY; 240 MOTOR VEHICLE THEFT | NO | 31 | Structures-Commercial/Business |
| 220 BURGLARY; 240 MOTOR VEHICLE THEFT | NO | 32 | Structures-Industrial/Manufacturing |
| 220 BURGLARY; 240 MOTOR VEHICLE THEFT | NO | 33 | Structures-Public/Community |
| 220 BURGLARY; 240 MOTOR VEHICLE THEFT | NO | 34 | Structures- Storage |
| 220 BURGLARY; 240 MOTOR VEHICLE THEFT | NO | 35 | Structures-Other |
| 23A LARCENY/POCKET-PICKING; 23B LARCENY/PURSE-SNATCHING | NO | 01 | Aircraft |
| 23A LARCENY/POCKET-PICKING; 23B LARCENY/PURSE-SNATCHING | NO | 03 | Automobiles |
| 23A LARCENY/POCKET-PICKING; 23B LARCENY/PURSE-SNATCHING | NO | 04 | Bicycles |
| 23A LARCENY/POCKET-PICKING; 23B LARCENY/PURSE-SNATCHING | NO | 05 | Buses |
| 23A LARCENY/POCKET-PICKING; 23B LARCENY/PURSE-SNATCHING | NO | 12 | Farm Equipment |
| 23A LARCENY/POCKET-PICKING; 23B LARCENY/PURSE-SNATCHING | NO | 15 | Heavy Construction/Industrial Equipment |
| 23A LARCENY/POCKET-PICKING; 23B LARCENY/PURSE-SNATCHING | NO | 18 | Livestock |
| 23A LARCENY/POCKET-PICKING; 23B LARCENY/PURSE-SNATCHING | NO | 24 | Other Motor Vehicles |
| 23A LARCENY/POCKET-PICKING; 23B LARCENY/PURSE-SNATCHING | NO | 28 | Recreational Vehicles |
| 23A LARCENY/POCKET-PICKING; 23B LARCENY/PURSE-SNATCHING | NO | 29 | Structures-Single Occupancy Dwellings |
| 23A LARCENY/POCKET-PICKING; 23B LARCENY/PURSE-SNATCHING | NO | 30 | Structures-Other Dwellings |
| 23A LARCENY/POCKET-PICKING; 23B LARCENY/PURSE-SNATCHING | NO | 31 | Structures-Commercial/Business |
| 23A LARCENY/POCKET-PICKING; 23B LARCENY/PURSE-SNATCHING | NO | 32 | Structures-Industrial/Manufacturing |
| 23A LARCENY/POCKET-PICKING; 23B LARCENY/PURSE-SNATCHING | NO | 33 | Structures-Public/Community |
| 23A LARCENY/POCKET-PICKING; 23B LARCENY/PURSE-SNATCHING | NO | 34 | Structures-Storage |
| 23A LARCENY/POCKET-PICKING; 23B LARCENY/PURSE-SNATCHING | NO | 35 | Structures-Other |
| 23A LARCENY/POCKET-PICKING; 23B LARCENY/PURSE-SNATCHING | NO | 37 | Trucks |
| 23A LARCENY/POCKET-PICKING; 23B LARCENY/PURSE-SNATCHING | NO | 39 | Watercraft |
| 23A LARCENY/POCKET-PICKING; 23B LARCENY/PURSE-SNATCHING | NO | 66 | Identity–Intangible |
| 23A LARCENY/POCKET-PICKING; 23B LARCENY/PURSE-SNATCHING | NO | 78 | Trailers |
| 23C LARCENY/SHOPLIFTING | NO | 01 | Aircraft |
| 23C LARCENY/SHOPLIFTING | NO | 03 | Automobiles |
| 23C LARCENY/SHOPLIFTING | NO | 05 | Buses |
| 23C LARCENY/SHOPLIFTING | NO | 12 | Farm Equipment |
| 23C LARCENY/SHOPLIFTING | NO | 15 | Heavy Construction/Industrial Equipment |
| 23C LARCENY/SHOPLIFTING | NO | 18 | Livestock |
| 23C LARCENY/SHOPLIFTING | NO | 24 | Other Motor Vehicles |
| 23C LARCENY/SHOPLIFTING | NO | 28 | Recreational Vehicles |
| 23C LARCENY/SHOPLIFTING | NO | 29 | Structures-Single Occupancy Dwellings |
| 23C LARCENY/SHOPLIFTING | NO | 30 | Structures-Other Dwellings |
| 23C LARCENY/SHOPLIFTING | NO | 31 | Structures-Commercial/Business |
| 23C LARCENY/SHOPLIFTING | NO | 32 | Structures-Industrial/Manufacturing |
| 23C LARCENY/SHOPLIFTING | NO | 33 | Structures-Public/Community |
| 23C LARCENY/SHOPLIFTING | NO | 34 | Structures-Storage |
| 23C LARCENY/SHOPLIFTING | NO | 35 | Structures-Other |
| 23C LARCENY/SHOPLIFTING | NO | 37 | Trucks |
| 23C LARCENY/SHOPLIFTING | NO | 39 | Watercraft |
| 23D LARCENY/THEFT FROM BUILDING; 23E LARCENY/THEFT FROM COIN-OPERATED MACHINE OR DEVICE; 23F LARCENY/THEFT FROM MOTOR VEHICLE; 23G LARCENY/THEFT OF MOTOR VEHICLE PARTS/ACCESSORIES | NO | 03 | Automobiles |
| 23D LARCENY/THEFT FROM BUILDING; 23E LARCENY/THEFT FROM COIN-OPERATED MACHINE OR DEVICE; 23F LARCENY/THEFT FROM MOTOR VEHICLE; 23G LARCENY/THEFT OF MOTOR VEHICLE PARTS/ACCESSORIES | NO | 05 | Buses |
| 23D LARCENY/THEFT FROM BUILDING; 23E LARCENY/THEFT FROM COIN-OPERATED MACHINE OR DEVICE; 23F LARCENY/THEFT FROM MOTOR VEHICLE; 23G LARCENY/THEFT OF MOTOR VEHICLE PARTS/ACCESSORIES | NO | 24 | Other Motor Vehicles |
| 23D LARCENY/THEFT FROM BUILDING; 23E LARCENY/THEFT FROM COIN-OPERATED MACHINE OR DEVICE; 23F LARCENY/THEFT FROM MOTOR VEHICLE; 23G LARCENY/THEFT OF MOTOR VEHICLE PARTS/ACCESSORIES | NO | 28 | Recreational Vehicles |
| 23D LARCENY/THEFT FROM BUILDING; 23E LARCENY/THEFT FROM COIN-OPERATED MACHINE OR DEVICE; 23F LARCENY/THEFT FROM MOTOR VEHICLE; 23G LARCENY/THEFT OF MOTOR VEHICLE PARTS/ACCESSORIES | NO | 29 | Structures-Single Occupancy Dwellings |
| 23D LARCENY/THEFT FROM BUILDING; 23E LARCENY/THEFT FROM COIN-OPERATED MACHINE OR DEVICE; 23F LARCENY/THEFT FROM MOTOR VEHICLE; 23G LARCENY/THEFT OF MOTOR VEHICLE PARTS/ACCESSORIES | NO | 30 | Structures-Other Dwellings |
| 23D LARCENY/THEFT FROM BUILDING; 23E LARCENY/THEFT FROM COIN-OPERATED MACHINE OR DEVICE; 23F LARCENY/THEFT FROM MOTOR VEHICLE; 23G LARCENY/THEFT OF MOTOR VEHICLE PARTS/ACCESSORIES | NO | 31 | Structures-Commercial/Business |
| 23D LARCENY/THEFT FROM BUILDING; 23E LARCENY/THEFT FROM COIN-OPERATED MACHINE OR DEVICE; 23F LARCENY/THEFT FROM MOTOR VEHICLE; 23G LARCENY/THEFT OF MOTOR VEHICLE PARTS/ACCESSORIES | NO | 32 | Structures-Industrial/Manufacturing |
| 23D LARCENY/THEFT FROM BUILDING; 23E LARCENY/THEFT FROM COIN-OPERATED MACHINE OR DEVICE; 23F LARCENY/THEFT FROM MOTOR VEHICLE; 23G LARCENY/THEFT OF MOTOR VEHICLE PARTS/ACCESSORIES | NO | 33 | Structures-Public/Community |
| 23D LARCENY/THEFT FROM BUILDING; 23E LARCENY/THEFT FROM COIN-OPERATED MACHINE OR DEVICE; 23F LARCENY/THEFT FROM MOTOR VEHICLE; 23G LARCENY/THEFT OF MOTOR VEHICLE PARTS/ACCESSORIES | NO | 34 | Structures-Storage |
| 23D LARCENY/THEFT FROM BUILDING; 23E LARCENY/THEFT FROM COIN-OPERATED MACHINE OR DEVICE; 23F LARCENY/THEFT FROM MOTOR VEHICLE; 23G LARCENY/THEFT OF MOTOR VEHICLE PARTS/ACCESSORIES | NO | 35 | Structures-Other |
| 23D LARCENY/THEFT FROM BUILDING; 23E LARCENY/THEFT FROM COIN-OPERATED MACHINE OR DEVICE; 23F LARCENY/THEFT FROM MOTOR VEHICLE; 23G LARCENY/THEFT OF MOTOR VEHICLE PARTS/ACCESSORIES | NO | 37 | Trucks |
| 23H LARCENY/ALL OTHER LARCENY | NO | 03 | Automobiles |
| 23H LARCENY/ALL OTHER LARCENY | NO | 05 | Buses |
| 23H LARCENY/ALL OTHER LARCENY | NO | 24 | Other Motor Vehicles |
| 23H LARCENY/ALL OTHER LARCENY | NO | 28 | Recreational Vehicles |
| 23H LARCENY/ALL OTHER LARCENY | NO | 37 | Trucks |

## DE 16: Value of Property
The total dollar value (in whole dollars) of the property that was burned (includes damage caused in fighting the fire), counterfeited, destroyed/damaged/vandalized, recovered, seized, stolen, etc., as a result of the incident. When more than 10 types of property are involved, enter the data values and values of property for the 9 most valuable in DE 15 (Property Description) and DE 16 (Value of Property), respectively, and enter 77 = Other in Description 10 (DE 15) along with the remaining property's total value in Value 10 (DE 16).

- **Group:** A
- **Format:** 9-Character Numeric
- **Position:** 41-49 (Value 1), 60-68 (Value 2), 79-87 (Value 3), 98-106 (Value 4), 117-125 (Value 5), 136-144 (Value 6), 155-163 (Value 7), 174-182 (Value 8), 193-201 (Value 9), 212-220 (Value 10) (Property Segment)
- **Occurrence:** 10 times per Property Segment
- **Mandatory:** Conditional. Mandatory when DE 14 (Type Property Loss/Etc.) is 2 = Burned, 3 = Counterfeited/Forged, 4 = Destroyed/Damaged/Vandalized, 5 = Recovered, 6 = Seized, or 7 = Stolen/Etc.

**Edits**

| Error | Rule |
|---|---|
| 084 | (Value of Property) When DE 14 (Type Property Loss/Etc.) entries are made for both 7 = Stolen/Etc. and 5 = Recovered, the recovered property cannot have property value(s) greater than corresponding property value(s) reported stolen. Exception: DE 6 (UCR Offense Code) contains an offense that allows property to be recovered without first being stolen in that same incident (i.e., 250 = Counterfeiting/Forgery and 280 = Stolen Property Offenses). This edit also applies when a vehicle was stolen and the recovered property in DE 15 (Property Description) is 38 = Vehicle Parts/Accessories: the value of recovered parts cannot exceed the value of stolen vehicles. |
| 301 | Must contain data when the data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 302 | (Value of Property) Must be numeric entry with zero left-fill. Refer to individual data element for specific formatting instructions. |
| 351 | (Value of Property) Cannot be zero unless DE 15 (Property Description) is one of the following. Mandatory zero: 09 = Credit/Debit Cards; 22 = Nonnegotiable Instruments; 48 = Documents–Personal or Business; 65 = Identity Documents; 66 = Identity–Intangible. Optional zero: 77 = Other. |
| 353 | DE 15 (Property Description) is 88 = Pending Inventory, but DE 16 (Value of Property) is not $1. |
| 354 | (Property Description) DE 16 (Value of Property) contains a value, but DE 15 (Property Description) was not entered. |
| 391 | DE 15 (Property Description) has a code that requires a zero value in DE 16 (Value of Property). Either the wrong property description code was entered or the property value was not entered. (This error was formerly error number 340, a warning message.) DE 16 (Value of Property) must be zero when DE 15 (Property Description) is: 09 = Credit/Debit Cards; 22 = Nonnegotiable Instruments; 48 = Documents–Personal or Business; 65 = Identity Documents; 66 = Identity–Intangible. |

**Data values**

| Code | Meaning |
|---|---|
| $0–$999,999,999 | Value in whole dollars |
| 000000001 | Unknown. When the value is unknown, one dollar ($1.00) which means unknown, i.e., 000000001 = Unknown, should be entered. |

Zero-value rules by Property Description (blanks are acceptable in both cases):

| DE 15 code | Property Description | Zero value |
|---|---|---|
| 09 | Credit/Debit Cards | Mandatory |
| 22 | Nonnegotiable Instruments | Mandatory |
| 48 | Documents–Personal or Business | Mandatory |
| 65 | Identity Documents | Mandatory |
| 66 | Identity–Intangible | Mandatory |
| 77 | Other | Optional |

## DE 17: Date Recovered
The date property was recovered when it was previously stolen within the LEA's jurisdiction. When the recovery date is unknown, enter the date the recovery was reported. When there is more than one date of recovery for the same property description, enter the earliest date.

- **Group:** A
- **Format:** 8-Character Numeric (YYYYMMDD)
- **Position:** 50-57 (Date 1), 69-76 (Date 2), 88-95 (Date 3), 107-114 (Date 4), 126-133 (Date 5), 145-152 (Date 6), 164-171 (Date 7), 183-190 (Date 8), 202-209 (Date 9), 221-228 (Date 10) (Property Segment)
- **Occurrence:** 10 times per Property Segment
- **Mandatory:** Conditional. Mandatory when DE 14 (Type Property Loss/Etc.) is 5 = Recovered.

**Edits**

| Error | Rule |
|---|---|
| 305 | (Date Recovered) Each component of the date must be valid: months must be 01 through 12, days must be 01 through 31, and year must include the century (i.e., 19xx, 20xx). Days cannot exceed the maximum for the month (e.g., June cannot have 31 days). The date cannot be later than that entered within the Month of Electronic submission and Year of Electronic submission fields on the data record. Example: if Month of Electronic submission and Year of Electronic submission are 06/1999, the recovered date cannot contain any date 07/01/1999 or later. Cannot be earlier than DE 3 (Incident Date/Hour). |
| 355 | DE 14 (Type Property Loss/Etc.) must be 5 = Recovered for DE 17 (Date Recovered) to be entered. |
| 356 | DE 17 (Date Recovered) was entered, but DE 15 (Property Description) and/or DE 16 (Value of Property) were not entered. |

**Data values**

| Code | Meaning |
|---|---|
| YYYY | Year: 1991–Current |
| MM | Month: 01 = January, 02 = February, 03 = March, 04 = April, 05 = May, 06 = June, 07 = July, 08 = August, 09 = September, 10 = October, 11 = November, 12 = December |
| DD | Day of the Month: 01–31 (depending on the month) |

## DE 18: Number of Stolen Motor Vehicles
Indicates how many motor vehicles were stolen when DE 6 (UCR Offense Code) is 240 = Motor Vehicle Theft.

- **Group:** A
- **Format:** 2-Character Numeric
- **Position:** 229-230 (Property Segment)
- **Occurrence:** Once per Property Segment
- **Mandatory:** Conditional. Mandatory when DE 6 (UCR Offense Code) is 240 = Motor Vehicle Theft, DE 14 (Type Property Loss/Etc.) is 7 = Stolen/Etc., and DE 7 (Offense Attempted/Completed/Unfounded) is C = Completed. DE 15 (Property Description) must = 03, 05, 24, 28, or 37.

**Edits**

| Error | Rule |
|---|---|
| 302 | (Number of Stolen Motor Vehicles) Must be numeric entry with zero left-fill. Refer to individual data element for specific formatting instructions. |
| 357 | (Number of Stolen Motor Vehicles) was entered. However, DE 14 (Type Property Loss/Etc.) 7 = Stolen/Etc. was not entered, and/or DE 6 (UCR Offense Code) of 240 = Motor Vehicle Theft was not entered, and/or DE 7 (Offense Attempted/Completed/Unfounded) was A = Attempted. |
| 358 | (Number of Stolen Motor Vehicles) Entry must be made for DE 18 (Number of Stolen Motor Vehicles) when DE 6 (UCR Offense Code) is 240 = Motor Vehicle Theft, DE 7 (Offense Attempted/Completed/Unfounded) is C = Completed, and DE 14 (Type Property Loss/Etc.) is 7 = Stolen/Etc. |
| 388 | (Number of Stolen Motor Vehicles) More than one vehicle code was entered in DE 15 (Property Description), but the number stolen in DE 18 (Number of Stolen Motor Vehicles) is less than this number. Example: if vehicle codes of 03 = Automobiles and 05 = Buses were entered as being stolen, then the number stolen must be at least 2, unless the number stolen was 00 = Unknown. The exception to this rule is when 00 = Unknown is entered in DE 18. |

**Data values**

| Code | Meaning |
|---|---|
| 01 - 99 | Number of stolen motor vehicles |
| 00 | Unknown |

## DE 19: Number of Recovered Motor Vehicles
Indicates how many of the motor vehicles reported stolen in DE 18 (Number of Stolen Motor Vehicles) were recovered. Motor vehicles recovered that are not first reported stolen by submitting offense 240 = Motor Vehicle Theft in DE 6 (UCR Offense Code) should not be entered.

- **Group:** A
- **Format:** 2-Character Numeric
- **Position:** 231-232 (Property Segment)
- **Occurrence:** Once per Property Segment
- **Mandatory:** Conditional. Mandatory when DE 6 (UCR Offense Code) is 240 = Motor Vehicle Theft, DE 14 (Type Property Loss/Etc.) is 5 = Recovered, and DE 7 (Offense Attempted/Completed/Unfounded) is C = Completed. DE 15 (Property Description) must = 03, 05, 24, 28, or 37.

**Edits**

| Error | Rule |
|---|---|
| 073 | Segment Level 3 (Property Segment) with Segment Action Type I = Incident Report must contain a data value in DE 18 (Number of Stolen Motor Vehicles) greater than or equal to the data value entered in DE 19 (Number of Recovered Motor Vehicles) within the same incident. |
| 302 | (Number of Recovered Motor Vehicles) Must be numeric entry with zero left-fill. Refer to individual data element for specific formatting instructions. |
| 360 | (Number of Recovered Motor Vehicles) was entered. However, DE 14 (Type Property Loss/Etc.) 5 = Recovered was not entered, and/or DE 6 (UCR Offense Code) of 240 = Motor Vehicle Theft was not entered, and/or DE 7 (Offense Attempted/Completed/Unfounded) was A = Attempted. The exception to this rule is when recovered property is reported for a pre-NIBRS incident. In this case, Segment Level 3 (Property Segment) will contain I = Incident Report, but the data value in DE 2 (Incident Number) will not match an incident already on file in the national UCR database. The segment will be processed but used only for SRS purposes and will not be included in the agency's NIBRS figures. |
| 361 | (Number of Recovered Motor Vehicles) Must be entered when DE 6 (UCR Offense Code) is 240 = Motor Vehicle Theft, DE 7 (Offense Attempted/Completed/Unfounded) is C = Completed, DE 14 (Type Property Loss/Etc.) is 5 = Recovered, and vehicle codes were recovered. |
| 389 | (Number of Recovered Motor Vehicles) More than one vehicle code was entered in DE 15 (Property Description), but the number recovered in DE 19 (Number of Recovered Motor Vehicles) was less than this number. Example: if vehicle codes of 03 = Automobiles and 05 = Buses were entered as being recovered, then the number recovered must be at least 2, unless the number recovered was 00 = Unknown. The exception to this rule is when 00 = Unknown is entered in DE 19. |

**Data values**

| Code | Meaning |
|---|---|
| 01-99 | Number of recovered motor vehicles |
| 00 | Unknown |

## DE 20: Suspected Drug Type
Identifies the types of drugs or narcotics that were seized in a drug case. It should not be used when drugs or narcotics were burned, stolen, etc., in connection with offenses other than 35A = Drug/Narcotic Violations such as 200 = Arson, 220 = Burglary/Breaking & Entering, or 23 (A-H) = Larceny/Theft Offenses. When a substance is sent to a laboratory for analysis and a response has not yet been received, data value U = Unknown Drug Type must be entered; the drug type would then be updated when the laboratory results are received. When more than three types of drugs are involved, the two most important drugs (as determined by the reporting agency based on the quantity, value, and deadliness of the drugs/narcotics) should be reported in Drug Type 1 and Drug Type 2, and X = Over 3 Drug Types should be entered in Drug Type 3.

- **Group:** A
- **Format:** 1-Character Alphabetic
- **Position:** 233 (Drug Type 1), 248 (Drug Type 2), 263 (Drug Type 3) (Property Segment)
- **Occurrence:** 3 times per Property Segment
- **Mandatory:** Conditional. Mandatory when one of the following conditions exists: (1) one of the offenses entered in DE 6 (UCR Offense Code) is 35A = Drug/Narcotic Violations, DE 14 (Type Property Loss/Etc.) is 6 = Seized, and DE 15 (Property Description) is 10 = Drugs/Narcotics; (2) one of the offenses entered in DE 6 (UCR Offense Code) is 35A = Drug/Narcotic Violations and DE 14 (Type Property Loss/Etc.) is 1 = None. Exception: the incident consists of multiple offense segments where at least one offense code is not 35A.

**Edits**

| Error | Rule |
|---|---|
| 301 | Must contain data when the data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 304 | (Suspected Drug Type) Must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 306 | (Suspected Drug Type) The data element contains multiple data values. When more than one code is entered, none can be duplicate codes. Two exceptions: (1) when a data value is entered in both Drug Type 1 and Drug Type 2, but different measurement categories are entered in DE 22 (Type Drug Measurement), this is allowed (see DE 22, Data values, for the measurement categories); (2) when the data value is U = Unknown; it can be entered only once. |
| 362 | (Suspected Drug Type) Since X = Over 3 Drug Types was entered in DE 20 (Suspected Drug Type), two other codes must also be entered. Less than three codes are present. |
| 363 | (Estimated Drug Quantity) Since DE 20 (Suspected Drug Type) contains X = Over 3 Drug Types, DE 21 (Estimated Quantity) and DE 22 (Type Measurement) must be blank. |
| 364 | (Estimated Drug Quantity) When DE 6 (UCR Offense Code) is 35A = Drug/Narcotic Violations, DE 14 (Type Property Loss/Etc.) is 6 = Seized, DE 15 (Property Description) is 10 = Drugs, and DE 20 (Suspected Drug Type) is entered, both DE 21 (Estimated Drug Quantity) and DE 22 (Type Drug Measurement) must also be entered, unless DE 20 (Suspected Drug Type) contains X = Over 3 Drug Types. |
| 365 | DE 20 (Suspected Drug Type) was entered, but one or more required data elements were not entered. DE 6 (UCR Offense Code) must be 35A = Drug/Narcotic Violations, DE 14 (Type Property Loss/Etc.) must be 6 = Seized, or 1 = None, and if seized DE 15 (Property Description) must be 10 = Drugs/Narcotics. |
| 392 | (Suspected Drug Type) An offense of 35A = Drug/Narcotic Violations and DE 14 (Type Property Loss/Etc.) with 1 = None were entered but DE 20 (Suspected Drug Type) was not submitted. Since a drug seizure did not occur, the suspected drug type must also be entered. Exception: the incident consists of multiple offense segments where at least one offense code is not 35A = Drug/Narcotic Violations. |

**Data values**

| Code | Meaning |
|---|---|
| A | Crack Cocaine |
| B | Cocaine (all forms except Crack) |
| C | Hashish |
| D | Heroin |
| E | Marijuana |
| F | Morphine |
| G | Opium |
| H | Other Narcotics: Codeine; Demerol; Dihydromorphinone or Dilaudid; Hydrocodone or Percodan; Methadone; Pentazocine; Propoxyphene or Darvon; etc. |
| I | LSD |
| J | PCP |
| K | Other Hallucinogens: BMDA or White Acid; DMT; MDA; MDMA; Mescaline or Peyote; Psilocybin; STP; Spice; Dronabinol or Marinol; etc. |
| L | Amphetamines/Methamphetamines (includes Methcathinone) |
| M | Other Stimulants: Adipex, Fastine, and Ionamin (Derivatives of Phentermine); Benzedrine; Didrex; Khat; Bath Salts; Methylphenidate or Ritalin; Phenmetrazine or Preludin; Tenuate; etc. |
| N | Barbiturates |
| O | Other Depressants: Glutethimide or Doriden, Methaqualone or Quaalude, or Talwin; etc. |
| P | Other Drugs: Antidepressants (Elavil, Triavil, Tofranil, etc.); Aromatic Hydrocarbons; Tranquilizers (Chlordiazepoxide or Librium, Diazepam or Valium, etc.); Steroids; etc. |
| U | Unknown Type Drug |
| X | Over 3 Drug Types |

## DE 21: Estimated Drug Quantity
Indicates the quantity of drugs or narcotics seized in a drug case. It should not be used when drugs or narcotics were burned, stolen, etc., in connection with offenses other than 35A = Drug/Narcotic Violations such as 200 = Arson, 220 = Burglary/Breaking & Entering, or 23 (A-H) = Larceny/Theft Offenses. When a substance is sent to a laboratory for analysis and a response has not yet been received, data value 1 = None, i.e., 000000001000, must be entered; this quantity would then be updated with the true quantity when the laboratory results are received. When more than three types of drugs are involved, the quantity of the two most important drugs (as determined by the reporting agency based on the quantity, value, and deadliness of the drugs/narcotics) should be reported in Quantity 1 and Quantity 2, and Quantity 3 should be left blank.

- **Group:** A
- **Format:** 12-Character Numeric
- **Position:** 234-245 (Quantity 1), 249-260 (Quantity 2), 264-275 (Quantity 3) (Property Segment)
- **Occurrence:** Once per Property Segment <!-- VERIFY: printed as "Once per Property Segment" although three positions (Quantity 1-3) are listed, source lines 4117-4120 -->
- **Mandatory:** Conditional. Mandatory when DE 6 (UCR Offense Code) is 35A = Drug/Narcotic Violations, DE 14 (Type Property Loss/Etc.) is 6 = Seized, and DE 15 (Property Description) is 10 = Drugs/Narcotics.

**Edits**

| Error | Rule |
|---|---|
| 302 | (Estimated Drug Quantity) Must be numeric entry with zero left-fill. Refer to individual data element for specific formatting instructions. |
| 363 | (Estimated Drug Quantity) Since DE 20 (Suspected Drug Type) contains X = Over 3 Drug Types, DE 21 (Estimated Quantity) and DE 22 (Type Measurement) must be blank. |
| 364 | (Estimated Drug Quantity) When DE 6 (UCR Offense Code) is 35A = Drug/Narcotic Violations, DE 14 (Type Property Loss/Etc.) is 6 = Seized, DE 15 (Property Description) is 10 = Drugs, and DE 20 (Suspected Drug Type) is entered, both DE 21 (Estimated Drug Quantity) and DE 22 (Type Drug Measurement) must also be entered, unless DE 20 (Suspected Drug Type) contains X = Over 3 Drug Types. |
| 366 | DE 21 (Estimated Quantity) was entered, but DE 20 (Suspected Drug Type) and/or DE 22 (Type Measurement) were not entered; both must be entered. |
| 384 | (Estimated Drug Quantity) DE 21 must be 000000001000 = None (i.e., 1) when DE 22 (Type Drug Measurement) is XX = Not Reported, indicating the drugs were sent to a laboratory for analysis. When the LEA receives the drug analysis, it should update DE 21 and DE 22 with the correct data. |

**Data values**

| Code | Meaning |
|---|---|
| 000000000000-999999999999 | Estimated quantity |
| 000000001000 | None |

Format note: the first nine characters of the data value represent the quantity in whole units and the remaining three characters designate the fractional unit expressed in thousandths with no decimals, i.e., 1/2 ounce would be entered as 000000000500 and 1/4 gram would be entered as 000000000250. When the quantity is in whole units (no fractional unit in the last three characters), the last three characters must be 000 (blanks are acceptable). When the quantity is a fraction (no whole units in the first nine characters), the first nine characters must be 000000000 (blanks are acceptable).

## DE 22: Type Drug Measurement
Indicates the type of measurement used in quantifying drugs or narcotics seized in a drug case. It should not be used when drugs or narcotics were burned, stolen, etc., in connection with offenses other than 35A = Drug/Narcotic Violations such as 200 = Arson, 220 = Burglary/Breaking & Entering, or 23 (A-H) = Larceny/Theft Offenses. When a substance is sent to a laboratory for analysis and a response has not yet been received, data value XX = Not Reported must be entered; the measurement type would then be updated when the laboratory results are received. When more than three types of drugs are involved, the type of measurement for the two most important drugs (as determined by the reporting agency based on the quantity, value, and deadliness of the drugs/narcotics) should be reported in Measurement Type 1 and Measurement Type 2, and Measurement Type 3 should be left blank.

- **Group:** A
- **Format:** 2-Character Alphabetic
- **Position:** 246-247 (Measurement Type 1), 261-262 (Measurement Type 2), 276-277 (Measurement Type 3) (Property Segment)
- **Occurrence:** Once per Property Segment <!-- VERIFY: printed as "Once per Property Segment" although three positions (Measurement Type 1-3) are listed, source lines 4187-4190 -->
- **Mandatory:** Conditional. Mandatory when DE 6 (UCR Offense Code) is 35A = Drug/Narcotic Violations, DE 14 (Type Property Loss/Etc.) is 6 = Seized, and DE 15 (Property Description) is 10 = Drugs/Narcotics.

**Edits**

| Error | Rule |
|---|---|
| 304 | (Type Drug Measurement) Must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 363 | (Type Drug Measurement) Since DE 20 (Suspected Drug Type) contains X = Over 3 Drug Types, DE 21 (Estimated Quantity) and DE 22 (Type Measurement) must be blank. |
| 364 | (Type Drug Measurement) When DE 6 (UCR Offense Code) is 35A = Drug/Narcotic Violations, DE 14 (Type Property Loss/Etc.) is 6 = Seized, DE 15 (Property Description) is 10 = Drugs, and DE 20 (Suspected Drug Type) is entered, both DE 21 (Estimated Drug Quantity) and DE 22 (Type Drug Measurement) must also be entered, unless DE 20 (Suspected Drug Type) contains X = Over 3 Drug Types. |
| 367 | (Type Measurement) DE 22 was entered with NP = Number of Plants in combination with an illogical drug type. Based upon the various ways a drug can be measured, very few edits can be done to check for illogical combinations of drug type and measurement. The only restriction is to limit NP = Number of Plants to the following drugs: E = Marijuana; G = Opium; K = Other Hallucinogens. All other DE 22 (Type Measurement) codes are applicable to any DE 20 (Suspected Drug Type) code. |
| 368 | DE 22 (Type Drug Measurement) was entered, but DE 20 (Suspected Drug Type) and/or DE 21 (Estimated Quantity) were not entered; both must be entered. |
| 384 | (Estimated Drug Quantity) DE 21 (Estimated Drug Quantity) must be 000000001000 = None (i.e., 1) when DE 22 (Type Drug Measurement) is XX = Not Reported, indicating the drugs were sent to a laboratory for analysis. When the LEA receives the drug analysis it should update DE 21 and DE 22 with the correct data values. |

**Data values**

Weights:

| Code | Meaning |
|---|---|
| GM | Gram |
| KG | Kilogram |
| LB | Pound |
| OZ | Ounce |

Capacity:

| Code | Meaning |
|---|---|
| FO | Fluid Ounce |
| GL | Gallon |
| LT | Liter |
| ML | Milliliter |

Units:

| Code | Meaning |
|---|---|
| DU | Dosage Units/Items |
| NP | Number of Plants |

Not Reported:

| Code | Meaning |
|---|---|
| XX | Not Reported |

Drug types that may be measured in NP = Number of Plants (error 367):

| DE 20 drug type | DE 22 measurement |
|---|---|
| E = Marijuana | NP |
| G = Opium | NP |
| K = Other Hallucinogens | NP |
