# Texas NIBRS reporting: Texas-centric segments, rules and error codes

Source: Texas DPS, "Uniform Crime Reporting Texas - Centric Technical Specifications and Error Codes v2023", Revised 07/2026.

- Addendum to the FBI NIBRS specification: "This Technical Specification is intended to be an addendum to the FBI User Manual Technical Specifications, specifically designed for Texas data and Texas law enforcement." The source covers only what is Texas-specific.
- Texas validations take precedence: "For Data Quality purposes, DPS has added Texas Specific validations that supersede the NIBRS guidelines."
- Segment Level 8 and 9 data is not forwarded to the FBI: "The data captured in Segment Levels 8 & 9 is not forwarded to the FBI but is published in the annual Crime in Texas publication."
- DPS contact given by the document for questions: NIBRS@dps.texas.gov
- Positions are character spaces exactly as the source prints them (first character = 001). "Data Element N" numbers are the ones the source uses (FBI data elements 2-37 and Texas elements T2, T4-T9, TX30).
- `<!-- VERIFY: ... -->` marks a place where the source is ambiguous or disagrees with itself. "source line N" is the line number in the `pdftotext -layout` extraction of the PDF.

## Contents

- [Change log](#change-log)
- [Overview and T- code numbering](#overview-and-t--code-numbering)
- [When to submit Segment Level 8 and Segment Level 9](#when-to-submit-segment-level-8-and-segment-level-9)
- [Family violence](#family-violence)
- [Drug seizures](#drug-seizures)
- [Sexual assault](#sexual-assault)
- [Segment Level 8 record layout](#segment-level-8-record-layout)
- [Segment Level 9 record layout](#segment-level-9-record-layout)
- [Warnings](#warnings)
- [Texas-specific errors for NIBRS segments 1-7](#texas-specific-errors-for-nibrs-segments-1-7)
- [Segment 8 and 9 errors](#segment-8-and-9-errors)
- [General errors](#general-errors)
- [XML-specific errors](#xml-specific-errors)
- [Other submission notes](#other-submission-notes)

## Change log

The source introduces its change log with: "DPS will begin tracking changes to this document to assist users understanding any impact. While some minor historical updates may not be listed, this will help us track any changes going forward."

Dates are as printed.

| Change description | Date |
|---|---|
| T-943 Additional offense added – 08 = Indecent Assault – Group B (90C) | 10/20/2023 |
| T-486 Additional relationship codes added - SP, SC and OF | 11/30/2023 |
| T-942 Additional offense added – 08 = Indecent Assault – Group B (90C) | 05/31/2024 |
| Update wording to offense – 01 = Continuous Sexual Abuse of Young Child or Children to now read - Continuous Sexual Abuse of Young Child or Disabled Individual | 09/16/2025 |
| Removal of Error T-914 | 09/16/2025 |
| Addition of Warning T-1924 | 09/16/2025 |
| Updated 01 - Continuous Sexual Abuse of Young Child or Disabled Individual in T Errors/ Warnings: T-935, T-980, T-983, and T-1872 | 09/16/2025 |
| Addition of Warning T-1873 | 3/12/2026 |
| Updated T-928 - Removed 01= Continuous Sexual Abuse of Young Child (under 14 years old) or Disabled Individual | 3/12/2026 |
| Updated T-1872, T-1924, T-935, T-980, T-983 – Wording for young child under 14 | 3/12/2026 |
| Updated T-981 – Added victim types and Sex Offense Codes | 3/12/2026 |
| Updated T-982 – Added Offense Code 01 and wording | 3/12/2026 |
| Addition of Error T-990 – XML Specific | 3/12/2026 |
| Update wording to offense – 01 = Continuous Sexual Abuse of Young Child or Disabled Individual to now read - Continuous Sexual Abuse of Young Child (under 14 years old) or Disabled Individual | 3/12/2026 |
| No new programming needed. Edits to numbers and ordering in the error codes T-822 through T-930, T-939 through T-959 due to previous clerical error | 6/10/2026 |
| Error T-990 description changed | 7/8/2026 |

## Overview and T- code numbering

The source describes itself as "a guide for vendors and law enforcement agencies who electronically submit Uniform Crime Reporting data via NIBRS guidelines." Because "the Department has developed their system to closely match the national program", the document is limited to what is "Texas - Centric".

Texas-specific validations "will be proceeded by T-XXX. (e.g. T-221)". The numbering scheme, verbatim:

| Code Format | These apply to: | Examples: |
|---|---|---|
| T-0XX - 7XX | NIBRS segment levels 1-7 | T-221 |
| T-8XX | Segment 8 Texas-mandated Family Violence and Drug Seized | T-832 |
| T-9XX | Segment 9 Texas-mandated Sexual Assaults | T-937 |
| T-XXXX | Additional Warnings related to Segment 8 and 9 | T-1862 |

The examples T-937 and T-1862 appear only in this table; the source's error and warning lists contain no entry for either code.

## When to submit Segment Level 8 and Segment Level 9

### Segment Level 8

"Segment Level 8 should be submitted as part of a complete incident under the following circumstances:"

1. when the incident involves Crimes Against a Person or Robbery and familial relationship(s).
2. when there are more than three types of drugs involved in a drug seizure case.
3. when marijuana plants were seized from a garden, wild field, cultivated field, or greenhouse.
4. when clandestine labs or precursor chemicals were seized as part of an incident.

The Family Violence section restates trigger 1 as: an incident should be flagged as family violence when it involves Crimes Against a Person or Robbery and at least one victim-to-offender relationship is one of the codes listed under [Family violence](#family-violence).

The Drug Seizures section restates triggers 2-4 as: "Segment Level 8 must be submitted for drug seizure if it meets one of the following criteria:"

1. When more than three types of drugs are involved, the type of measurement for the two most important drugs (as determined by the reporting agency based on the quantity, value, and deadliness of the drugs/narcotics) should be reported in Segment Level 3 Measurement Type 1 and Measurement Type 2; Measurement Type 3 enter X = Over Three Drug Types. Up to an additional fourteen drug types can be captured in Segment Level 8.
2. Any time marijuana plant(s) are seized in a garden, wild or cultivated fields, and/or greenhouse.
3. Any time clandestine lab(s) or precursor chemical(s) were seized as part of an incident.

### Segment Level 9

"Segment Level 9 should be submitted as part of a complete incident under the following circumstances:"

1. when the incident involves a sexual assault (per Texas Penal code definitions).
2. when the offense is related to one of the following nine mandated Texas Penal Codes:

| Code | Texas sex offense |
|---|---|
| 01 | Continuous Sexual Abuse of Young Child or Disabled Individual |
| 02 | Indecency with a Child by Contact |
| 03 | Indecency with a Child by Exposure\* |
| 04 | Sexual Assault |
| 05 | Aggravated Sexual Assault |
| 06 | Sexual Performance by a Child |
| 07 | Indecent Assault – Group A (11D) |
| 08 | Indecent Assault – Group B (90C)\* |
| 09 | Sexual Assault Donor w/o Consent |

"\*Note: Even though NIBRS does not require Group B offenses to be reported without an arrest, the Texas Penal Codes require these sex offenses to be reported to the Department. In some cases, when it is the only offense, these incidents could be reported as a standalone Segment 9 segment line (e.g., 90C = Disorderly Conduct without an arrest, but connected to Indecency with a Child by Exposure or Indecent Assault – Group B)."

The Sexual Assault section adds: "Segment Level 9 must be submitted when the incident involves an offense connected to any of the Penal Codes listed below" (the same nine codes; see [Sexual assault](#sexual-assault)), and ties Segment 9 to FBI NIBRS offense codes:

- "NIBRS codes should be programmed to the appropriate Texas Sex Offense codes."
- "FBI NIBRS codes 11A, 11B, 11C and 11D should always be reported with a segment 9."
- "FBI NIBRS codes 370 and 90C are conditionally reported with a segment 9, if any offense meets the Texas Penal code criteria."
  - a) 370 = Pornography/Obscene Material related to Sexual Performance by a Child.
  - b) 90C = Disorderly Conduct related to Indecency with a Child by Exposure.
  - c) 90C = Disorderly Conduct related to Indecent Assault with victim 17 years of age or older.

### Standalone Segment 9 submissions

- Texas sex offenses 03 (Indecency with a Child by Exposure) and 08 (Indecent Assault – Group B (90C)) map to FBI Group B offense 90C, which NIBRS reports in Segment 7 only when there is an arrest. Texas still requires them to be reported.
- "if the 90C offense relates to Indecency with a Child by Exposure (with victim under 17 years of age) or Indecent Assault (with victim 17 years of age or older), then it needs to be reported in Segment 9; even without an arrest."
- "In some cases (without any other Group A offenses or Group B arrest), this sex offense (Indecency with a Child by Exposure and Indecent Assault – Group B (90C)) could be reported in Segment 9, without any NIBRS segments levels (1-7)."
- "\*Per Texas penal code "Child" means a person younger than 17 years of age."
- T-943: if Segment 9 is the only Segment Level submitted for offenses 03 or 08, the Arrest Transaction Number and Arrest Sequence Number must be blank.
- T-942: when Segment 9 is submitted with Offense Code 90C, the sexual offenses cannot be other than 03 or 08.

## Family violence

### Statutory basis

Texas Government Code, Sec. 411.042. BUREAU OF IDENTIFICATION AND RECORDS:

> (b) The bureau of identification and records shall:
>
> (2) collect information concerning the number and nature of offenses reported or known to have been committed in the state and the legal steps taken in connection with the offenses, and other information useful in the study of crime and the administration of justice, including information that enables the bureau to create a statistical breakdown of:
>
> (A) offenses in which family violence was involved.

"Texas Family Code, sec. 71.004 which defines ‘Family Violence’ also includes ‘Dating Violence’ in this collection."

### Which relationships make an incident family violence

"An incident should be flagged as family violence when the incident involves Crimes Against a Person or Robbery, and at least one of the relationships of the victim to offender is:"

| Code | Relationship |
|---|---|
| SE | Spouse |
| CS | Common-Law Spouse |
| PA | Parent |
| SB | Sibling |
| CH | Child |
| OF | Other Family Member |
| OK\*\* | Otherwise Known\*\* |
| GP | Grandparent |
| GC | Grandchild |
| IL | In-Law |
| SP | Stepparent |
| SC | Stepchild |
| SS | Stepsibling |
| BG\* | Boyfriend/Girlfriend\* |
| XS\* | Ex-Spouse\* |
| XR\* | Ex-Relationship (Ex-Boyfriend/Ex-Girlfriend)\* |

"\*NIBRS does not include these relationships under familial, but based on Texas-mandate these are included in Texas Family Violence reporting which includes Dating Violence relationships."

"\*\*OK = Otherwise Known (e.g., Roommates) can be familial or non-familial. See Family Violence Indicator below for rules."

### Segment Level 8 data elements (family violence)

"Character spaces 001-004 define the Segment Length and 005 define the Segment Level. From character spaces 006-037 of Segment Level 8 correspond to the same character spaces for each of the six levels associated with a Group “A” Incident."

| Field | Position | Length | Values |
|---|---|---|---|
| Segment Length | 001-004 | 4 | Segment length. See T-849 for the accepted values. |
| Segment Level | 005 | 1 | Segment level. |
| Same character spaces as the six levels of a Group “A” Incident | 006-037 | 32 | Named in the Segment Level 8 layout figure: Action Type 006, Submission Month 007-008, Submission Year 009-012, County Indicator 013-016, ORI 017-025, Incident Number 026-037. |
| Incident Date | 038-045 | 8 | "Enter the date of the incident in the proper format (YYYYMMDD)." |
| Family Violence Indicator (Data Element T2) | 046 | 1 | "Enter “Y” to indicate family violence occurred in this incident." Valid codes per T-820: Y = Yes, N = No. |

### Family Violence Indicator rules

- "Note: When using relationship code OK, you must indicate a “Y” or “N” for family violence, as this relationship code can be familial or non-familial."
- T-820: when submitted, the indicator must be Y = Yes or N = No.
- T-850: relationship OK = Victim was Otherwise Known (Roommate) with a blank indicator is an error; indicate Y or N.
- T-1863 (warning): OK together with Y "should be only used together in the case of roommate. Roommate is to be used in case of persons living together in the same dwelling, without regard to whether they are related to each other."
- T-844: the indicator cannot be Y if the relationship is ST, RU or another non-family code (AQ, FR, NE, BE, EE, ER, CF, OK are listed), with the multiple-victim exception described in the error.
- T-845: for a Crime Against Person or Robbery, if the indicator is N or blank, Data Element 35 in Segment Level 4 cannot be SE, CS, PA, SB, CH, OF, BG, XR, IL, SP, SC, SS, XS, GC or GP.
- T-846: with indicator Y, "Only the offenses of Assault, Homicide, Kidnapping/Abduction, Robbery, Forcible Sex Offenses, Non-Forcible Sex Offenses and Human Trafficking are collected for family violence incidents."
- T-585: "All Offenders must be related to each Victim. Relating to All Crimes Against Persons and Robbery."
- Other Segment 8 header edits: T-801, T-810, T-815, T-816, T-817, T-818, T-849 (see [Segment 8 and 9 errors](#segment-8-and-9-errors)).

## Drug seizures

### Statutory basis

Texas Health and Safety Code, Sec. 481.185. ARREST REPORTS:

> (a) Each law enforcement agency in this state shall file monthly with the director a report of all arrests made for drug offenses and quantities of controlled substances seized during the preceding month. The agency shall make the report on a form provided by the director and shall provide the information required by the form.
>
> (b) The director shall publish an annual summary of all drug arrests and controlled substances seized in the state.

### Submission requirements

"The national UCR program collects NIBRS data on up to three different types of drugs seized within a single incident. However, Texas-mandates require ALL drug-related offenses and seizures be reported, so Segment 8 requires additional information."

The three criteria for submitting Segment Level 8 for a drug seizure are quoted under [When to submit Segment Level 8 and Segment Level 9](#when-to-submit-segment-level-8-and-segment-level-9).

### Segment Level 8 data elements (drug seizures)

| Field | Position | Length | Values and rules |
|---|---|---|---|
| Suspected Drug Type (Data Element 20) | 047 | 1 | Identifies the types of drugs or narcotics seized. "This field is used when the types of drugs seized exceeds three (submitted in Segment Level 3)." Codes: see Suspected drug types below. |
| Estimated Drug Quantity (Data Element 21) | 048-059 | 12 | "The left-most 9 characters are for the whole number of pounds, ounces, etc. The right 3 characters are for decimal values." The layout figure splits this into Estimated Drug Quantity 048-056 and Estimated Drug Quantity Fraction 057-059. Example: `000000001000`. |
| Type Drug Measurement (Data Element 22) | 060-061 | 2 | Type of measurement used to quantify the drugs seized. Codes: see Drug measurement types below. |
| (repeat) | 062-256 | 15 per occurrence | The three fields above occupy 15 characters and occur 14 times in total (layout figure: "THIS GROUP CAN OCCUR 14 TIMES", numbered #4 to #17). "Note: Up to fourteen entries are allowed for the type, quantity, and measurement for drugs seized. Entries should be made in the lowest numbered occurrence." |
| Type Marijuana Fields and Gardens (Data Element T4) | 257 | 1 | 1-4, or blank if there was no seizure of marijuana fields and gardens. Codes below. |
| Number of Marijuana Fields and Gardens (Data Element T5) | 258 | 1 | "The valid values are 1-9. If there was no seizure of marijuana fields and gardens, leave blank." |
| Type of Drug Manufactured and Number of Clandestine Labs Seized (Data Elements T7 and T6) | 259-264 | 1 per position (6 positions) | One character space per drug type; enter the number of labs seized, 1-9, in the space for that drug type. "If there were no lab seizures, leave blank." Positions below. <!-- VERIFY: source prints "1 character; spaces 259-264"; read as one character in each of six spaces, source line 328 --> |
| Quantity of Precursor Chemical Seized (Data Element T8) | 265-271 | 7 | "Enter a whole number value only. If fractional values are involved, round to the nearest whole number." T-832: numeric with zero left fill, or blank if none seized. |
| Type Measurement for Precursor Chemical Seized (Data Element T9) | 272-273 | 2 | "If no precursor chemicals seized, leave blank." Codes below. |
| (repeat) | 274-318 | 9 per occurrence | The two precursor fields occupy 9 characters and occur 6 times in total, spaces 265-318 (layout figure: "THIS GROUP CAN OCCUR 6 TIMES"). |

### Suspected Drug Type rules and example

"Example: If one of the offenses in the incident was 35A = Drug/Narcotic Violation, 6 = Seized was entered into Data Element 14 (Type Property Loss/Etc.), and 10 = Drugs/Narcotics was entered into Data Element 15 (Property Description) and over three drug types were involved, enter the two most important (as determined by the reporting agency based on quantity, value, and deadliness of the drugs/narcotics) in Segment Level 3, and enter X = Over Three Drug Types in the third occurrence in Data Element 20 (Suspected Drug Type)."

"No quantity indicator is required for the “Over Three Drug Types” category. Enter the remaining drugs in Segment Level 8."

### Suspected drug types

"Valid data values for types of drugs/narcotics for reporting are:"

| Code | Drug type |
|---|---|
| A | Crack Cocaine |
| B | Cocaine (all forms except Crack) |
| C | Hashish |
| D | Heroin |
| E | Marijuana (including THC) |
| F | Morphine |
| G | Opium |
| H | Other Narcotics – Codeine; Demerol; Dihydromorphinone or Dilaudid; Hydrocodone or Percodan; Methadone, Pentazocine; Propoxyphene or Darvon; etc. |
| I | LSD |
| J | PCP |
| K | Other Hallucinogens – BMDA or White Acid; DMT; MDA; MDMA; Mescaline or Peyote; Psilocybin; STP; Spice; Dronabinol or Marinol; etc. |
| L | Amphetamines/Methamphetamines (includes Methcathinone); P2P |
| M | Other Stimulants – Adipex, Fastine, and Ionamin (Derivatives of Phentermine); Benzedrine; Didrex; Khat; Bath Salts; Methylphenidate or Ritalin; Phenmetrazine or Preludin; Tenuate; etc. |
| N | Barbiturates |
| O | Other Depressants – Glutethimide or Doriden; Methaqualone or Quaalude; or Talwin; etc. |
| P | Other Drugs – Antidepressants (Elavil, Triavil, Tofranil, etc); Aromatic Hydrocarbons; Tranquilizers (Chlordiazepoxide or Librium, Diazepam or Valium, etc.); Steroids; Synthetic Narcotics (e.g., Fentanyl); etc. |
| U | Unknown type |
| X | Over three drug types (can only be used in NIBRS Segment Level 3 in the third occurrence of Data Element 20 (Suspected Drug Type)) |

"Note: This is not a comprehensive list; these are examples."

T-822 limits the Segment 8 value to A-P or U.

### Estimated Drug Quantity rules and example

- 12 characters: 9 for the whole number, 3 for the decimal value.
- "If the substance was sent to a laboratory for analysis and a response has not yet been received, 1 = None should be entered into Data Element 21 (Estimated Drug Quantity). When the agency receives the results of the laboratory analysis, the agency must update Data Elements 21 (Estimated Drug Quantity) and 22 (Type Drug Measurement)."
- "Example: 000000001000"
- T-827: numeric with zero left fill; "Any decimal fractional quantity must be expressed in thousandths as three numeric digits. If no fractional quantity is involved, then all zeros should be entered."
- T-884: quantity must be 1 = None (`000000001000`) when Type Drug Measurement is XX = Not Reported.
- T-848: quantity cannot be 0 when Suspected Drug Type or Type Drug Measurement is present.

### Drug measurement types

Type Drug Measurement "is used only if one of the offenses in an incident was 35A = Drug/Narcotic Violation, 6 = Seized was entered into Data Element 14 (Type Property Loss/Etc.), and 10 = Drugs/Narcotics was entered into Data Element 15 (Property Description) and over three drug types were involved."

"If the substance was sent to a laboratory for analysis and a response has not yet been received, XX = Not Reported should be entered. When the agency receives the results of the laboratory analysis, the agency must update Data Elements 21 (Estimated Drug Quantity) and 22 (Type Drug Measurement)."

| Code | Meaning | Category |
|---|---|---|
| GM | Gram | Weight |
| KG | Kilogram | Weight |
| OZ | Ounce | Weight |
| LB | Pound | Weight |
| ML | Milliliter | Capacity |
| LT | Liter | Capacity |
| FO | Fluid Ounce | Capacity |
| GL | Gallon | Capacity |
| DU | Dosage Units/Items¹ | Units |
| NP | Number of Plants² | Units |
| XX | Not Reported | (printed below the three columns) |

- ¹ Number of capsules, pills, tablets, etc.
- ² e.g., Marijuana plants (bushes)
- T-824: NP = Number of Plants is limited to drug types E = Marijuana, G = Opium and K = Other Hallucinogens. All other measurement codes are applicable to any drug type.
- T-825: the same drug type cannot be entered more than once with the same measurement category. "Example: Cocaine cannot be reported in grams and pounds (same weight category) but could be reported in grams and liters (weight and capacity categories)."
- T-826, T-828, T-829: drug type, quantity and measurement must all be present together.

### Marijuana fields and gardens

Type Marijuana Fields and Gardens (space 257) "is used when marijuana seized was in a garden, wild field, cultivated field, or greenhouse. If there was no seizure of marijuana fields and gardens, leave blank."

| Code | Type |
|---|---|
| 1 | Gardens |
| 2 | Wild Fields |
| 3 | Cultivated Fields |
| 4 | Greenhouses |

"Note: If multiple types of Fields and Gardens are involved in the drug seizure, list the type that the largest amount was seized from and report overall total number of plants."

Number of Marijuana Fields and Gardens (space 258) "is used to indicate the number of Gardens, Wild Fields, Cultivated Fields, or Greenhouses that were seized. The valid values are 1-9."

"Example: if marijuana in two greenhouses were seized, 4 = Greenhouses would be entered in Type Marijuana Fields and Gardens and “2” would be entered to indicate the number of greenhouses."

Related edits: T-830, T-831, T-836, T-837, T-842, T-843.

### Clandestine labs

"This Data Element is used to indicate the type of drug manufactured and number of clandestine labs seized in an incident. The valid values are 1-9 for each lab seized. If there were no lab seizures, leave blank. Enter total lab seized for each drug type in appropriate data field."

| Data field (char space) | Type of Drug Manufactured | Label in layout figure |
|---|---|---|
| 259 | Methamphetamine | Number of Meth Labs |
| 260 | Amphetamines | Number of Amphetamine Labs |
| 261 | P2P – Phenylacetone | Number of P2P Labs |
| 262 | PCP – Phencyclidine | Number of PCP Labs |
| 263 | “Crack” cocaine | Number of Crack Labs |
| 264 | Other (Controlled Substances) | Number of Other Controlled Substance Labs |

"Note: If you have five P2P labs, “5” would be entered in character space 261 and leave the other character spaces blank."

T-838 and T-839 refer to Data Element T6 (Number of Clandestine Labs Seized), values 1-9, and Data Element T7 (Type of Drug Manufactured), "a code of 1-6". <!-- VERIFY: the source prints no table of T7 codes 1-6; the flat-file layout identifies the drug type by character space 259-264 instead, source lines 1125-1131 -->

### Precursor chemicals

Quantity of Precursor Chemical Seized (spaces 265-271, 7 characters): "Enter the quantity of the precursor chemical seized. Enter a whole number value only. If fractional values are involved, round to the nearest whole number."

Type Measurement for Precursor Chemical Seized (spaces 272-273, 2 characters): "If no precursor chemicals seized, leave blank. Valid entries are:"

| Code | Meaning | Category |
|---|---|---|
| GM | Gram | Weight |
| KG | Kilogram | Weight |
| OZ | Ounce | Weight |
| LB | Pound | Weight |
| ML | Milliliter | Capacity |
| LT | Liter | Capacity |
| FO | Fluid Ounce | Capacity |
| GL | Gallon | Capacity |

- "Note: Up to six entries are allowed for the quantity and type measurement for precursor chemicals. Entries should be made in the lowest numbered occurrence."
- "Example: if three precursor chemicals are seized, information on these chemicals should be forwarded in occurrences 1, 2, and 3 of this data element. Occurrences 4, 5 and 6 should be blank."
- "The multiple occurrences of Data Element T8 (Quantity of Precursor Chemical Seized) and Data Element T9 (Type Measurement of Precursor Chemical) character spaces 265-318 are to allow for seized precursor chemicals that are measured in different units."
- "Example: if one chemical is measured in pounds and another one is measured in liters, then two occurrences would be needed to report this information. However, if two chemicals are seized and both are measured in pounds, combine the quantities and report the amount in the first occurrence in character spaces 265-273."
- Related edits: T-832, T-833, T-834, T-835, T-883.

## Sexual assault

### Statutory basis

Texas Government Code, Sec. 411.042. BUREAU OF IDENTIFICATION AND RECORDS:

> (h) Information collected to perform a statistical breakdown of offenses under Sections 22.011 and 22.021, Penal Code, as required by Subsection (b)(2) must include information indicating the specific offense committed and information regarding:
>
> (1) the victim;
> (2) the offender and the offender’s relationship to the victim;
> (3) any weapons used or exhibited in the commission of the offense; and
> (4) any injuries sustained by the victim.
>
> (i) A law enforcement agency shall report offenses under Section 22.011 or 22.021, Penal Code, to the department in the form and manner and at regular intervals as prescribed by rules adopted by the department. The report must include the information described by Subsection (h).

### Submission requirements and Texas sex offense codes

"Segment Level 9 must be submitted when the incident involves an offense connected to any of the Penal Codes listed below. This data collection will collect information on specific Texas Penal Code offenses listed below, and includes data beyond what NIBRS collects."

| TX Sex Offense Code | Sexual Assault Offenses | As defined under Penal Code Section | CJIS Code Table Citation Reference |
|---|---|---|---|
| 01 | Continuous Sexual Abuse of Young Child or Disabled Individual | 21.02 | 21.02(b) |
| 02 | Indecency with a Child by Contact | 21.11(a)(1) | 21.11(d) |
| 03 | Indecency with a Child by Exposure | 21.11(a)(2) | 21.11(d) |
| 04 | Sexual Assault | 22.011 | 22.011(a)(1 and 2) |
| 05 | Aggravated Sexual Assault | 22.021 | 22.021 and 22.021(a)(2)(b) (two lines printed in this cell) |
| 06 | Sexual Performance by a Child | 43.25 | 43.25(c and e) |
| 07 | Indecent Assault - Group A (11D) | 22.012(a)(1) | 22.012(b) |
| 08 | Indecent Assault - Group B (90C) | 22.012(a)(2,3 or 4) | 22.012(b) |
| 09 | Sexual Assault Donor w/o Consent | 22.011(b)(12) | 22.011(f)(2) |

The name of offense 01 is printed in several forms: "Continuous Sexual Abuse of Young Child or Disabled Individual" (the lists on this page and the Segment 9 field values), "Continuous Sexual Abuse of Young Child (under 14 years old) or Disabled Individual" (T-935, T-980, T-983, T-1872, T-1873, T-1924; the change log entry of 3/12/2026 says the offense now reads this way), "Continuous Sexual Abuse of a young Child (under 14 years old) or Disabled Person" (T-981) and "Continuous Sexual Abuse of a Young Child (under 14 years old) or Disabled Person" (T-982).

### Mapping from FBI NIBRS offense codes

- "NIBRS codes should be programmed to the appropriate Texas Sex Offense codes."
- "FBI NIBRS codes 11A, 11B, 11C and 11D should always be reported with a segment 9."
- "FBI NIBRS codes 370 and 90C are conditionally reported with a segment 9, if any offense meets the Texas Penal code criteria."
  - a) 370 = Pornography/Obscene Material related to Sexual Performance by a Child.
  - b) 90C = Disorderly Conduct related to Indecency with a Child by Exposure.
  - c) 90C = Disorderly Conduct related to Indecent Assault with victim 17 years of age or older.

Consistency edits between NIBRS offense codes and Texas Sex Offense Codes (full text in [Segment 8 and 9 errors](#segment-8-and-9-errors)):

| Edit | NIBRS side | Texas Sex Offense Code side |
|---|---|---|
| T-928 | NIBRS Offense Code must be at least one of 11A, 11B, 11C | when the Segment 9 code is 04 or 05 |
| T-929 | NIBRS incident must contain 370 | when Segment 9 lists 06 |
| T-942 | Segment 9 submitted with Offense Code 90C | sexual offenses cannot be other than 03 or 08 |
| T-980 | NIBRS sex offense is 11A, 11B or 11C | at least one code must be 01, 04 or 05 |
| T-981 | NIBRS sex offense is 11D and Victim Age is under 17 years of age | code must be 01, 02 or 07 |
| T-982 | NIBRS sex offense is 11D and Victim Age is 17 years of age or a Disabled Person | code must be one of 01, 07 |
| T-983 | NIBRS sex offense is 11C | at least one code must be 01, 04, 05 or 09 |

### Clarifications

Clarification for Crime Against Society connected to specific Texas sex offense: "370 is a Group A - Crime Against Society offense and does not contain victim/offender demographics or any specific information for crimes against a person per NIBRS guidelines. However, if the 370 offense relates to Sexual Performance by a Child, then it needs to be reported in Segment 9 and requires additional information about the incident per Texas Penal Code."

Clarification for Group B Sex Offenses (without an arrest): "90C is a Group B offense and is only included in the NIBRS Segment 7 (Group B Offenses) when there is an arrest per NIBRS guidelines. However, if the 90C offense relates to Indecency with a Child by Exposure (with victim under 17 years of age) or Indecent Assault (with victim 17 years of age or older), then it needs to be reported in Segment 9; even without an arrest. In some cases (without any other Group A offenses or Group B arrest), this sex offense (Indecency with a Child by Exposure and Indecent Assault – Group B (90C)) could be reported in Segment 9, without any NIBRS segments levels (1-7)."

"\*Per Texas penal code "Child" means a person younger than 17 years of age."

### Segment Level 9 data elements

"Character spaces 001-004 define the Segment Length and 005 define the Segment Level. Character spaces 006-037 of Segment Level 9 match the formatting of a NIBRS segment levels 1-6."

Mandatory fields (T-932: "Positions 001 to 070 are mandatory for all Segment 9 submissions."):

| Field | Position | Length | Values and rules |
|---|---|---|---|
| Segment Length | 001-004 | 4 | Segment length. See T-917 for the accepted values. |
| Segment Level | 005 | 1 | Segment level. |
| Action Type | 006 | 1 | "Action Type determines the kind of database activity that is to be performed." The source lists no values. |
| Submission Month | 007-008 | 2 | "Submission Month is defined as the month the submission is created." T-901: cannot be blank; valid value between 01-12. |
| Submission Year | 009-012 | 4 | "Submission Year is the year in which the Submission Month occurs." T-901: cannot be blank; numeric between 1991-Current Year. |
| City Indicator | 013-016 | 4 | "Leave intentionally blank." <!-- VERIFY: body text names this field "City Indicator" but both layout figures label spaces 013-016 "County Indicator", source lines 450, 1615-1617 and 1670-1672 --> |
| ORI | 017-025 | 9 | No further description printed. |
| Incident Number | 026-037 | 12 | T-901: cannot be blank. T-944: must match Data Element 2 (Incident Number). <!-- VERIFY: source prints "Incident Number – 14 characters; spaces 026-037"; spaces 026-037 are 12 characters, both layout figures show 026-037, and T-816 says "less than 12 characters", source line 452 --> |
| Incident Date | 038-045 | 8 | "Enter the date of the incident in YYYYMMDD format." T-941: must match Data Element 3 (Incident Date). |
| Victim Sequence Number | 046-048 | 3 | "Left zero fill up to 001-999. Cannot be blank." T-904: from Data Element 23; no alpha characters. |
| Offender Sequence Number | 049-050 | 2 | "Left zero fill up to 01-99. 00 = Unknown Offender." T-905: from Data Element 36; no alpha characters. |
| Texas Sex Offense Code | 051-070 | 2 per sex offense (10 occurrences in the layout figure) | "2 character per sex offense left justified". Values 01-09 below. T-932: at least one code must be present; positions 053-070 can be left blank depending on the number of sex offenses reported. |

Texas Sex Offense Code values as printed for this field:

| Code | Offense |
|---|---|
| 01 | Continuous Sexual Abuse of Young Child or Disabled Individual |
| 02 | Indecency with a Child by Contact |
| 03 | Indecency with a Child by Exposure |
| 04 | Sexual Assault |
| 05 | Aggravated Sexual Assault |
| 06 | Sexual Performance by a Child |
| 07 | Indecent Assault – Group A (11D) |
| 08 | Indecent Assault – Group B (90C) |
| 09 | Sexual Assault Donor w/o Consent |

Conditional fields. "Character spaces 071-127 are required if offense is related to any of the following penal codes:" 03 = Indecency with a Child by Exposure; 06 = Sexual Performance by a Child; 08 = Indecent Assault – Group B (90C). T-935: for offenses 01, 02, 04, 05, 07 and 09, positions 071 to 127 must be blank.

| Field | Position | Length | Values and rules |
|---|---|---|---|
| Arrest Transaction Number (ATN) | 071-082 | 12 | "The ATN must follow the NIBRS guidelines when an arrest is reported for these penal codes. If there is no arrest these characters must be blank." |
| Arrest Sequence Number | 083-084 | 2 | "The Sequence Number must follow the NIBRS guidelines when an arrest is reported for these penal codes and when an ATN is present it cannot be blank. If there is no arrest these characters must be blank." Labelled "Arrestee Sequence Number" in the layout figure. |
| Victim Age | 085-086 | 2 | 01-98, NN, NB, BB, 99, 00. Codes below. |
| Victim Sex | 087 | 1 | F, M, U. |
| Victim Race | 088 | 1 | W, B, I, A, P, U. |
| Victim Ethnicity (Optional) | 089 | 1 | H, N, U if reported. |
| Offender Age | 090-091 | 2 | 01-98, 99, 00. Codes below. |
| Offender Sex | 092 | 1 | F, M, U. |
| Offender Race | 093 | 1 | W, B, I, A, P, U. |
| Offender Ethnicity (Optional) | 094 | 1 | H, N, U if reported. |
| Offense Relationship (Victim to Offender) | 095-096 | 2 | Relationship codes below. |
| Offense Weapon | 097-105 | 3 per weapon (up to 3) | 2 characters for Weapon Type plus a 3rd character for the optional Automatic Weapon Indicator. Codes and rules below. |
| Offense Injury | 106-110 | 1 per injury type (up to 5) | Codes and rules below. |
| Incident Hour | 111-112 | 2 | 00-23; blank if unknown. Rules below. |
| Offense Location | 113-114 | 2 | NIBRS Location Codes below. |
| Offender Suspected of Using | 115-117 | 1 per influence type (up to 3) | A, C, D, N. Rules below. |
| Bias Motivation | 118-127 | 2 per bias motivation (up to 5) | Codes and rules below. |

### Victim Age (spaces 085-086)

"Victim Age must be one of the following valid entries:"

| Code | Meaning |
|---|---|
| 01-98 | Years Old |
| NN | Under 24 Hours |
| NB | 1-6 Days Old |
| BB | 7-364 Days Old |
| 99 | Over 98 Years Old |
| 00 | Unknown |

"Note: Data Element 26 (victim age) any combination of years 01-98 is valid for an age range. Age ranges are limited to 5 – 10 year ranges. If the age is not known, then use “00” = Unknown. The youngest age in the range must be listed as the age for that victim in Segment 9. Example: For Data Element 26 (victim age) “2530” is a valid age range. This would be entered as “25” for victim age in Segment 9."

Age edits: T-915 (offenses 02 and 03: victim must be less than 17 years of age), T-916 (offense 06: victim must be less than 18 years of age), T-918.

### Victim Sex (space 087) and Offender Sex (space 092)

| Code | Meaning |
|---|---|
| F | Female |
| M | Male |
| U | Unknown |

### Victim Race (space 088) and Offender Race (space 093)

| Code | Meaning |
|---|---|
| W | White |
| B | Black or African American |
| I | American Indian or Alaska Native |
| A | Asian |
| P | Native Hawaiian or Other Pacific Islander |
| U | Unknown |

### Victim Ethnicity (space 089) and Offender Ethnicity (space 094), both optional

"must be one of the following valid entries if reported:"

| Code | Meaning |
|---|---|
| H | Hispanic or Latino |
| N | Not Hispanic or Latino |
| U | Unknown |

The source's descriptions of Offender Sex, Offender Race and Offender Ethnicity repeat the victim wording ("Victim Sex must be one of the following valid entries" and so on); the value lists are identical to the victim fields.

### Offender Age (spaces 090-091)

"Offender Age must be one of the following valid entries:"

| Code | Meaning |
|---|---|
| 01-98 | Years Old |
| 99 | Over 98 Years Old |
| 00 | Unknown |

"Note: Data Element 37 (offender age) any combination of years 01-98 is valid for an age range. Age ranges are limited to 5 – 10 year ranges. If the age is not known, then use “00” = Unknown. The youngest age in the range must be listed as the age for that offender in Segment 9. Example: For Data Element 37 (offender age) “2530” is a valid age range. This would be entered as “25” for offender age in Segment 9."

### Offense Relationship (Victim to Offender) (spaces 095-096)

"Valid Relationship codes:"

| Code | Relationship |
|---|---|
| SE | Spouse |
| CS | Common-Law Spouse |
| PA | Parent |
| SB | Sibling (Brother or Sister) |
| CH | Child |
| GP | Grandparent |
| GC | Grandchild |
| IL | In-Law |
| SP | Stepparent |
| SC | Stepchild |
| SS | Stepsibling |
| OF | Other Family Member |
| AQ | Acquaintance |
| FR | Friend |
| NE | Neighbor |
| BE | Baby/Child in the care of a Babysitter |
| BG | Boyfriend/Girlfriend |
| CF | Child of Boyfriend/Girlfriend |
| XS | Ex-Spouse |
| XR | Ex-Relationship (Ex-BF/GF) |
| EE | Employee |
| ER | Employer |
| OK | Otherwise Known |
| ST | Stranger |
| RU | Relationship Unknown |

T-958: "All Offenders must be related to each Victim for Segment 9 Sexual Assault."

### Offense Weapon (spaces 097-105)

"3 characters (2 characters for Weapon Type, plus a 3rd character for the optional Automatic Weapon Indicator); spaces 097-105: Entries are left-justified, must start in left-most data field, with blank right fill, and up to 3 unique weapon types can be reported. There should be no gaps between multiple weapon data fields, except for the Automatic Weapon Indicator."

Layout figure: Offense Weapon #1 097-099, Offense Weapon #2 100-102, Offense Weapon #3 103-105.

NIBRS Weapon Codes:

| Code | Weapon |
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
| 90 | Other (BB guns, pellet guns, tasers, pepper spray, stun guns, etc.) |
| 95 | Unknown |
| 99 | None (Mutually Exclusive) |

"Note: Reporting agencies should insert the letter “A” in the third character field for this Data Element to indicate an automatic weapon was involved in an incident. Reporting agencies should leave this data element blank if an automatic weapon was not involved in the incident."

"The optional Automatic Weapon Indicator is valid only with the following Weapon Types:" 11 = Firearm; 12 = Handgun; 13 = Rifle; 14 = Shotgun; 15 = Other Firearm.

"Note: Automatic means the weapon is fully automatic by design or manufacture, not by modification."

Weapon edits: T-908, T-909, T-940, T-949, T-950.

### Offense Injury (spaces 106-110)

"1 character for each injury type; spaces 106-110: Entries are left-justified, must start in left-most data field, with no blanks between multiple values, with blank right fill, and up to 5 unique injury types can be reported."

| Code | Injury |
|---|---|
| N | None (Mutually exclusive) |
| B | Apparent Broken Bones |
| I | Possible Internal Injury |
| L | Severe Laceration |
| M | Apparent Minor Injury |
| O | Other Major Injury |
| T | Loss of Teeth |
| U | Unconsciousness |

Injury edits: T-910, T-945, T-946, T-952.

### Incident Hour (spaces 111-112)

"2 characters; spaces 111-112: Entries are left-justified, must start in left-most data field, with no blanks between multiple values, with left zero fill. Standard military time used to identify the hour of the incident. If the hour is unknown, leave blank. Valid Entries: 00-23"

Edits: T-902, T-933.

### Offense Location (spaces 113-114)

NIBRS Location Codes as printed (45 codes):

| Code | Location |
|---|---|
| 01 | Air/Bus/Train Terminal |
| 02 | Bank/Savings and Loan |
| 03 | Bar/Nightclub |
| 04 | Church/Synagogue/Temple/Mosque |
| 05 | Commercial/Office Building |
| 06 | Construction Site |
| 07 | Convenience Store |
| 08 | Department/Discount Store |
| 09 | Drug Store/Dr Office/Hospital |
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
| 47 | Gambling Facility/Casino/Racetrack |
| 48 | Industrial Site |
| 49 | Military Installation |
| 50 | Park/Playground |
| 51 | Rest Area |
| 52 | School – College/University |
| 53 | School – Elementary/Secondary |
| 54 | Shelter-Mission/Homeless |
| 55 | Shopping Mall |
| 56 | Tribal Lands |
| 57 | Community Center |
| 58 | Cyberspace |

"Note: Further details regarding locations can be found in the 2021.1 NIBRS User Manual found here: https://www.dps.texas.gov/sites/default/files/documents/ucr/documents/nibrs_techspecv2021.1.pdf"

Location edits: T-921, T-953, T-985; for NIBRS segments, T-208.

### Offender Suspected of Using (spaces 115-117)

"1 character for each influence type; spaces 115-117: Entries are left-justified, must start in left-most data field, with no blanks between multiple values, with blank right fill, and up to 3 influences can be reported."

| Code | Influence |
|---|---|
| A | Alcohol |
| C | Computer Equipment (Handheld Devices) |
| D | Drugs/Narcotics |
| N | Not Applicable (Mutually Exclusive) |

Edits: T-911, T-912, T-913, T-954. The layout figure labels these positions Influence #1 (115), Influence #2 (116), Influence #3 (117).

### Bias Motivation (spaces 118-127)

"2 characters per bias motivation; spaces 118-127: Entries are left-justified, must start in left-most data field, with no blanks between multiple values, with blank right fill, and up to 5 bias motivations can be reported."

Valid Bias Motivation Entries:

| Code | Bias motivation | Category |
|---|---|---|
| 11 | Anti-White | Race/Ethnicity/Ancestry |
| 12 | Anti-Black or African American | Race/Ethnicity/Ancestry |
| 13 | Anti-American Indian or Alaska Native | Race/Ethnicity/Ancestry |
| 14 | Anti-Asian | Race/Ethnicity/Ancestry |
| 15 | Anti-Multiple Races, Group | Race/Ethnicity/Ancestry |
| 16 | Anti-Native Hawaiian or Other Pacific Islander | Race/Ethnicity/Ancestry |
| 31 | Anti-Arab | Race/Ethnicity/Ancestry |
| 32 | Anti-Hispanic or Latino | Race/Ethnicity/Ancestry |
| 33 | Anti-Other Race/Ethnicity/Ancestry | Race/Ethnicity/Ancestry |
| 21 | Anti-Jewish | Religion |
| 22 | Anti-Catholic | Religion |
| 23 | Anti-Protestant | Religion |
| 24 | Anti-Islamic (Muslim) | Religion |
| 25 | Anti-Other Religion | Religion |
| 26 | Anti-Multiple Religions, Group | Religion |
| 27 | Anti-Atheism/Agnosticism | Religion |
| 28 | Anti-Mormon | Religion |
| 29 | Anti-Jehovah’s Witness | Religion |
| 81 | Anti-Eastern Orthodox (Greek, Russian, etc.) | Religion |
| 82 | Anti-Other Christian | Religion |
| 83 | Anti-Buddhist | Religion |
| 84 | Anti-Hindu | Religion |
| 85 | Anti-Sikh | Religion |
| 41 | Anti-Gay (Male) | Sexual Orientation |
| 42 | Anti-Lesbian (Female) | Sexual Orientation |
| 43 | Anti-Lesbian, Gay, Bisexual, or Transgender (Mixed Group) | Sexual Orientation |
| 44 | Anti-Heterosexual | Sexual Orientation |
| 45 | Anti-Bisexual | Sexual Orientation |
| 51 | Anti-Physical Disability | Disability |
| 52 | Anti-Mental Disability | Disability |
| 61 | Anti-Male | Gender |
| 62 | Anti-Female | Gender |
| 71 | Anti-Transgender | Gender Identity |
| 72 | Anti-Gender Non-Conforming | Gender Identity |
| 88 | None (no bias)\* | None/Unknown |
| 99 | Unknown (Suspected bias being investigated. Agency must update.)\* | None/Unknown |

"\*(These bias codes are mutually exclusive and cannot be reported with other biases)"

Edits: T-955, T-956, T-957, T-959, T-990; warnings T-1920, T-1921.

### Multiple offenses, victims and offenders in Segment 9

- T-930: if more than one Segment 9 is submitted, each Victim/Offender combination must be unique. "Multiple sex offenses against a Victim by the same Offender should be listed in a single Segment 9."
- T-948: a sex offense cannot be duplicated against the same victim/offender combination.
- T-951: "Indecent Assault (Group A) – Indecent Assault (Group B) is a lesser included offense of Indecent Assault (Group A). Indecent Assault (Group A) is mutually exclusive."
- T-936: ATNs and Arrest Sequence Numbers in Segment 9 must match one in Segment 6 or 7 with a corresponding Offense Code 370 or 90C.
- T-939, T-940, T-952, T-953, T-954, T-955: for offenses 03, 06 and 08, victim and offender demographics, weapon, injury type(s), location, influence and bias motivation(s) are mandatory.

## Segment Level 8 record layout

"Segment Level 8 length: Spaces 001-318". Total segment length: 318 characters. T-849: the Segment Length for Level 8 "must be 212 characters (reverse compatibility) or 318 characters (new reporting length)."

Field names are the labels in the layout figure. The figure prints positions for drug group #4 (047-061) and #17 (242-256) with "Previous Four Fields Repeat" between them, and for the first (265-273) and #6 (310-318) precursor groups with "This Section Repeats" between them. Rows marked "derived" are not printed; their positions follow from the 15-character drug group ("THIS GROUP CAN OCCUR 14 TIMES") and the 9-character precursor group ("THIS GROUP CAN OCCUR 6 TIMES"). Drug groups are numbered #4-#17 because drugs 1-3 are reported in Segment Level 3.

| Field | Position | Length | Values / notes |
|---|---|---|---|
| Segment Length | 001-004 | 4 | T-849: 212 or 318. |
| Segment Level | 005 | 1 | |
| Action Type | 006 | 1 | Same character spaces as Group “A” Incident levels (006-037). |
| Submission Month | 007-008 | 2 | |
| Submission Year | 009-012 | 4 | |
| County Indicator | 013-016 | 4 | |
| ORI | 017-025 | 9 | |
| Incident Number | 026-037 | 12 | Data Element 2. T-815, T-816, T-817. |
| Incident Date (YYYYMMDD) | 038-045 | 8 | T-818. |
| Family Violence Indicator | 046 | 1 | Data Element T2. Y or N. |
| Suspected Drug Type #4 | 047 | 1 | A-P or U (T-822). |
| Estimated Drug Quantity #4 | 048-056 | 9 | Whole number, zero left fill. |
| Estimated Drug Quantity Fraction #4 | 057-059 | 3 | Thousandths. |
| Type Measurement #4 | 060-061 | 2 | GM, KG, OZ, LB, ML, LT, FO, GL, DU, NP, XX. |
| Suspected Drug Type #5 | 062 | 1 | derived |
| Estimated Drug Quantity #5 | 063-071 | 9 | derived |
| Estimated Drug Quantity Fraction #5 | 072-074 | 3 | derived |
| Type Measurement #5 | 075-076 | 2 | derived |
| Suspected Drug Type #6 | 077 | 1 | derived |
| Estimated Drug Quantity #6 | 078-086 | 9 | derived |
| Estimated Drug Quantity Fraction #6 | 087-089 | 3 | derived |
| Type Measurement #6 | 090-091 | 2 | derived |
| Suspected Drug Type #7 | 092 | 1 | derived |
| Estimated Drug Quantity #7 | 093-101 | 9 | derived |
| Estimated Drug Quantity Fraction #7 | 102-104 | 3 | derived |
| Type Measurement #7 | 105-106 | 2 | derived |
| Suspected Drug Type #8 | 107 | 1 | derived |
| Estimated Drug Quantity #8 | 108-116 | 9 | derived |
| Estimated Drug Quantity Fraction #8 | 117-119 | 3 | derived |
| Type Measurement #8 | 120-121 | 2 | derived |
| Suspected Drug Type #9 | 122 | 1 | derived |
| Estimated Drug Quantity #9 | 123-131 | 9 | derived |
| Estimated Drug Quantity Fraction #9 | 132-134 | 3 | derived |
| Type Measurement #9 | 135-136 | 2 | derived |
| Suspected Drug Type #10 | 137 | 1 | derived |
| Estimated Drug Quantity #10 | 138-146 | 9 | derived |
| Estimated Drug Quantity Fraction #10 | 147-149 | 3 | derived |
| Type Measurement #10 | 150-151 | 2 | derived |
| Suspected Drug Type #11 | 152 | 1 | derived |
| Estimated Drug Quantity #11 | 153-161 | 9 | derived |
| Estimated Drug Quantity Fraction #11 | 162-164 | 3 | derived |
| Type Measurement #11 | 165-166 | 2 | derived |
| Suspected Drug Type #12 | 167 | 1 | derived |
| Estimated Drug Quantity #12 | 168-176 | 9 | derived |
| Estimated Drug Quantity Fraction #12 | 177-179 | 3 | derived |
| Type Measurement #12 | 180-181 | 2 | derived |
| Suspected Drug Type #13 | 182 | 1 | derived |
| Estimated Drug Quantity #13 | 183-191 | 9 | derived |
| Estimated Drug Quantity Fraction #13 | 192-194 | 3 | derived |
| Type Measurement #13 | 195-196 | 2 | derived |
| Suspected Drug Type #14 | 197 | 1 | derived |
| Estimated Drug Quantity #14 | 198-206 | 9 | derived |
| Estimated Drug Quantity Fraction #14 | 207-209 | 3 | derived |
| Type Measurement #14 | 210-211 | 2 | derived |
| Suspected Drug Type #15 | 212 | 1 | derived |
| Estimated Drug Quantity #15 | 213-221 | 9 | derived |
| Estimated Drug Quantity Fraction #15 | 222-224 | 3 | derived |
| Type Measurement #15 | 225-226 | 2 | derived |
| Suspected Drug Type #16 | 227 | 1 | derived |
| Estimated Drug Quantity #16 | 228-236 | 9 | derived |
| Estimated Drug Quantity Fraction #16 | 237-239 | 3 | derived |
| Type Measurement #16 | 240-241 | 2 | derived |
| Suspected Drug Type #17 | 242 | 1 | Printed in figure. |
| Estimated Drug Quantity #17 | 243-251 | 9 | Printed in figure. |
| Estimated Drug Quantity Fraction #17 | 252-254 | 3 | Printed in figure. |
| Type Measurement #17 | 255-256 | 2 | Printed in figure. |
| Type of Marijuana Field/Gardens | 257 | 1 | Data Element T4. 1-4 or blank. |
| Number of Marijuana Items | 258 | 1 | Data Element T5. 1-9 or blank. Body text calls this field "Number of Marijuana Fields and Gardens". <!-- VERIFY: layout figure label reads "Number of Marijuana Items" for space 258, source lines 1634-1643 --> |
| Number of Meth Labs | 259 | 1 | Methamphetamine. 1-9 or blank. |
| Number of Amphetamine Labs | 260 | 1 | Amphetamines. 1-9 or blank. |
| Number of P2P Labs | 261 | 1 | P2P – Phenylacetone. 1-9 or blank. |
| Number of PCP Labs | 262 | 1 | PCP – Phencyclidine. 1-9 or blank. |
| Number of Crack Labs | 263 | 1 | “Crack” cocaine. 1-9 or blank. |
| Number of Other Controlled Substance Labs | 264 | 1 | Other (Controlled Substances). 1-9 or blank. |
| Quantity of Precursor Chemicals | 265-271 | 7 | Occurrence 1. Data Element T8. Whole number, zero left fill, or blank. |
| Type Measurement for Precursor Chemicals | 272-273 | 2 | Occurrence 1. Data Element T9. GM, KG, OZ, LB, ML, LT, FO, GL or blank. |
| Quantity of Precursor Chemicals #2 | 274-280 | 7 | derived |
| Type Measurement for Precursor Chemicals #2 | 281-282 | 2 | derived |
| Quantity of Precursor Chemicals #3 | 283-289 | 7 | derived |
| Type Measurement for Precursor Chemicals #3 | 290-291 | 2 | derived |
| Quantity of Precursor Chemicals #4 | 292-298 | 7 | derived |
| Type Measurement for Precursor Chemicals #4 | 299-300 | 2 | derived |
| Quantity of Precursor Chemicals #5 | 301-307 | 7 | derived |
| Type Measurement for Precursor Chemicals #5 | 308-309 | 2 | derived |
| Quantity of Precursor Chemicals #6 | 310-316 | 7 | Printed in figure. |
| Type Measurement for Precursor Chemicals #6 | 317-318 | 2 | Printed in figure. |

## Segment Level 9 record layout

"Segment Level length: Spaces 001-127". Total segment length: 127 characters. T-917: the Segment Length for Level 9 "must be 092 or 127 characters." <!-- VERIFY: T-917 prints 092 as the alternate length, while T-932 makes positions 001 to 070 mandatory and the conditional block is 071-127; the source does not explain the 092-character form, source lines 1307-1308 -->

Field names are the labels in the layout figure; every position in this table is printed in the figure. The figure notes: "Extended fields (chars 071 – 127) are only required for: (03) 90C = Disorderly Conduct when connected to Indecency with a Child by Exposure; (06) 370 = Pornography when connected to Sexual Performance by a Child; (08) 90C = Disorderly Conduct when connected to Indecent Assault – Group B".

| Field | Position | Length | Values / notes |
|---|---|---|---|
| Segment Length | 001-004 | 4 | T-917: 092 or 127. |
| Segment Level | 005 | 1 | |
| Action Type | 006 | 1 | Kind of database activity to be performed. |
| Submission Month | 007-008 | 2 | 01-12. |
| Submission Year | 009-012 | 4 | 1991-Current Year. |
| County Indicator | 013-016 | 4 | Body text: "City Indicator", "Leave intentionally blank." |
| ORI | 017-025 | 9 | |
| Incident Number | 026-037 | 12 | Body text prints "14 characters"; see the VERIFY note under Segment Level 9 data elements. |
| Incident Date (YYYYMMDD) | 038-045 | 8 | |
| NIBRS Victim Sequence Number | 046-048 | 3 | 001-999, left zero fill, cannot be blank. |
| NIBRS Offender Sequence Number | 049-050 | 2 | 01-99, left zero fill; 00 = Unknown Offender. |
| Sex Offense #1 | 051-052 | 2 | Texas Sex Offense Code 01-09. At least one required. |
| Sex Offense #2 | 053-054 | 2 | 01-09 or blank. |
| Sex Offense #3 | 055-056 | 2 | 01-09 or blank. |
| Sex Offense #4 | 057-058 | 2 | 01-09 or blank. |
| Sex Offense #5 | 059-060 | 2 | 01-09 or blank. |
| Sex Offense #6 | 061-062 | 2 | 01-09 or blank. |
| Sex Offense #7 | 063-064 | 2 | 01-09 or blank. |
| Sex Offense #8 | 065-066 | 2 | 01-09 or blank. |
| Sex Offense #9 | 067-068 | 2 | 01-09 or blank. |
| Sex Offense #10 | 069-070 | 2 | 01-09 or blank. |
| Arrest Transaction Number | 071-082 | 12 | Extended field. Blank if no arrest. |
| Arrestee Sequence Number | 083-084 | 2 | Extended field. Body text: "Arrest Sequence Number". Blank if no arrest. |
| Victim Age | 085-086 | 2 | Extended field. 01-98, NN, NB, BB, 99, 00. |
| Victim Sex | 087 | 1 | Extended field. F, M, U. |
| Victim Race | 088 | 1 | Extended field. W, B, I, A, P, U. |
| Victim Ethnicity | 089 | 1 | Extended field. Optional. H, N, U. |
| Offender Age | 090-091 | 2 | Extended field. 01-98, 99, 00. |
| Offender Sex | 092 | 1 | Extended field. F, M, U. |
| Offender Race | 093 | 1 | Extended field. W, B, I, A, P, U. |
| Offender Ethnicity | 094 | 1 | Extended field. Optional. H, N, U. |
| Victim to Offender Relationship | 095-096 | 2 | Extended field. Relationship codes. |
| Offense Weapon #1 | 097-099 | 3 | Extended field. 2-character Weapon Type plus optional Automatic Weapon Indicator (A or blank) as 3rd character. |
| Offense Weapon #2 | 100-102 | 3 | Extended field. Same format; blank if unused. |
| Offense Weapon #3 | 103-105 | 3 | Extended field. Same format; blank if unused. |
| Injury #1 | 106 | 1 | Extended field. N, B, I, L, M, O, T, U. |
| Injury #2 | 107 | 1 | Extended field. Blank if unused. |
| Injury #3 | 108 | 1 | Extended field. Blank if unused. |
| Injury #4 | 109 | 1 | Extended field. Blank if unused. |
| Injury #5 | 110 | 1 | Extended field. Blank if unused. |
| Incident Hour | 111-112 | 2 | Extended field. 00-23 or blank if unknown. |
| Location Type | 113-114 | 2 | Extended field. NIBRS Location Codes. |
| Influence #1 | 115 | 1 | Extended field. Offender Suspected of Using: A, C, D, N. |
| Influence #2 | 116 | 1 | Extended field. Blank if unused. |
| Influence #3 | 117 | 1 | Extended field. Blank if unused. |
| Bias Motivation #1 | 118-119 | 2 | Extended field. Bias motivation codes. |
| Bias Motivation #2 | 120-121 | 2 | Extended field. Blank if unused. |
| Bias Motivation #3 | 122-123 | 2 | Extended field. Blank if unused. |
| Bias Motivation #4 | 124-125 | 2 | Extended field. Blank if unused. |
| Bias Motivation #5 | 126-127 | 2 | Extended field. Blank if unused. |

## Warnings

The source lists all warnings under one heading, "Warnings - General"; every warning is a four-digit T-1xxx code. In this and the following tables, Message is the bold title text of the entry exactly as printed and Condition is the description printed after it. Where an entry is printed entirely in bold, the Condition column restates it.

| Code | Message | Condition |
|---|---|---|
| T-1863 | Family Violence Indicator “Y” with relationship OK = Otherwise Known. | Data Element 35 (Relationship of Victim to Offender) OK = Victim was Otherwise Known and Data Element T2 (Family Violence Indicator) as Y = Yes, should be only used together in the case of roommate. Roommate is to be used in case of persons living together in the same dwelling, without regard to whether they are related to each other. Do not use OK= Victim was Otherwise Known in Data Element 35 (Relationship of Victim to Offender) and Y=Yes in Data Element T2 (Family Violence Indicator) if it does not follow the Family Violence guidelines. |
| T-1864 | SEXUAL ASSAULT-VICTIM is Parent of Offender and less than 15 years older, please verify the ages to relationship. | Victim is Parent of Offender and less than 15 years older. |
| T-1865 | SEXUAL ASSAULT-VICTIM is Child of Offender and less than 15 years younger, please verify the ages to relationship. | Victim is Child of Offender and less than 15 years younger. |
| T-1866 | SEXUAL ASSAULT-VICTIM is Spouse, Common Law Spouse or Ex-Spouse of Offender and less than 14 years old, please verify the ages to relationship. | Victim is Spouse, Common Law Spouse or Ex-Spouse of Offender and less than 14 years old. |
| T-1867 | SEXUAL ASSAULT-VICTIM is Sibling or Stepsibling of Offender and with an age difference of 18 years or more, please verify the ages to relationship. | Victim is Sibling or Stepsibling of Offender with an age difference of 18 years or more. |
| T-1868 | SEXUAL ASSAULT-VICTIM is Grandchild or Stepchild of Offender and older than offender, please verify the ages to relationship. | Victim is Grandchild or Stepchild of Offender and older than the offender. |
| T-1869 | SEXUAL ASSAULT- VICTIM is Grandparent or Stepparent of Offender and younger than Offender, please verify the ages to relationship. | Victim is Grandparent or Stepparent of Offender and younger than the Offender. |
| T-1870 | SEXUAL ASSAULT-OFFENDER age is 10 or younger, please verify age. | Offender age is 10 or younger. |
| T-1871 | SEXUAL ASSAULT- VICTIM and or OFFENDER ETHNICITY is optional but please provide information if available. | Victim and/or offender ethnicity is optional; provide it if available. |
| T-1872 | (Flat File Specific) Missing Sexual Assault Report for Offense(s) 11A, 11B, 11C, and/or 11D. | A Texas-mandated Sexual Assault Report must be submitted by one of the following methods (1) manual entry, (2) separate sexual assault flat file, or (3) Segment 9 with NIBRS submission, if any of the following Texas sex offenses are reported: 01 = Continuous Sexual Abuse of Young Child (under 14 years old) or Disabled Individual; 02 = Indecency with a Child by Contact; 04 = Sexual Assault; 05 = Aggravated Sexual Assault; 07 = Indecent Assault – Group A (11D); 09 = Sexual Assault Donor w/o Consent |
| T-1873 | Human Trafficking with Young Child Victim. | Human Trafficking – Commercial Sex Acts with a young child victim (Minimum Age of under 14 years old) may also meet the criteria for Texas Penal Code 21.02 “Continuous Sexual Abuse of Young Child (under 14 years old) or Disabled Individual” and require a Segment 9 Sexual Assault Report. Please verify if this offense also meets that Texas sex offense criteria and submit updates as needed. |
| T-1920 | Incident Reported with Bias Code 99 or Unknown. | Data Element 8A (Bias Motivation) indicates a Bias code 99 = Unknown which indicates a suspected Hate Crime bias and should be resubmitted after investigation, either as 88 = None (no bias), or the appropriate bias code(s). |
| T-1921 | Incident Reported with multiple Bias Codes. | Data Element 8A (Bias Motivation) was entered with multiple bias codes (up to 5), please verify that the multiple bias codes are correct as reported. |
| T-1923 | Offender Information Missing. | The Offender is listed as 00 = Unknown or has an unknown demographic(s). Please check the gender, age, and relationship requirements related to this sex offense, to ensure it meets the reporting criteria. |
| T-1924 | For Texas sex offense Continuous Sexual Abuse of Young Child (under 14 years old) or Disabled Individual, | (the sentence continues in regular type) please verify the victim is a child younger than 14 years of age OR a disabled individual (physically or mentally). If neither apply, update the incident to be one of the other Texas sex offenses. |

T-1873 is printed with a space, as "T- 1873"; the change log gives it as T-1873.

## Texas-specific errors for NIBRS segments 1-7

Source heading: "Errors - Texas Specific for NIBRS Segments".

| Code | Message | Condition |
|---|---|---|
| T-202 | Must be Left justified – Blank detected in first position or gap between values. | When reporting Data Elements 8, 8A, or 13, Entries are left-justified, must start in left-most data field, with no blanks between multiple values, and with blank right fill. |
| T-203 | Offense code 36B Statutory Rape is not reportable in Texas. | Statutory Rape is the non-forcible sexual intercourse with a person who is under the statutory age of consent. The victim is not capable of giving consent, according to the Texas Penal Code, Chapter 22 definition of “Child”. |
| T-208 | Illogical Data Value (Location). | Data Element 9 (Location Type) entered for each offense must be the same valid data value in an incident when multiple offenses are reported. |
| T-221 | Type Weapon/Force Involved cannot be NONE for specific offenses. | Data Element 13 (Type Weapon/Force Involved) must be populated with a valid data value and cannot be 99 = NONE when Data Element 6 (UCR Offense Code) is: 09A = Murder and Non-negligent Manslaughter; 09B = Negligent Manslaughter; 09C = Justifiable Homicide; 100 = Kidnapping/Abduction; 11A = Rape; 11B = Sodomy; 11C = Sexual Assault with an Object; 11D = Fondling; 120 = Robbery; 13A = Aggravated Assault; 13B = Simple Assault; 520 = Weapon Law Violations |
| T-285 | Type Weapon/Force Involved must be NONE for Extortion/Blackmail. | Data Element 13 (Type Weapon/Force Involved) must be populated with valid data value 99 = NONE when Data Element 6 (UCR Offense Code) is: 210 = Extortion/Blackmail. If Weapon Type is other than 99 = NONE for this offense, this would not meet the criteria for Extortion/Blackmail. |
| T-393 | Estimated Drug Quantity cannot be 0 when Suspected Drug Type or Type Drug Measurement is present. | If reporting an unknown drug quantity, please refer to the most current NIBRS User’s Manual for proper reporting guidelines. |
| T-402 | Must be Left justified. | Blank detected in first space or gap between values. When reporting Data Elements 31 (Agg Assault/Homicide Circumstances) and 33 (Type Injury), entries are left-justified, must start in left-most data field, with no blanks between multiple values, and with blank right fill. |
| T-451 | Illogical INCEST when Victim is under 17 years of age. | When Data Element 6 (UCR Offense Code) is 36A = Incest, the Victim cannot be under 17 years of age, based on Texas Penal Code which defines anyone under 17 is considered a “child” and therefore cannot consent to sexual activity. If either participant is under 17 years of age, this should be reported as a forcible sex offense against a child. |
| T-473 | Illogical Data Value (VO Relationship). | Data Element 35 (Relationship of Victim to Offender) cannot be VO = Victim is Offender when Data Element 6 (UCR Offense Code) is: 11A = Rape; 11B = Sodomy; 11C = Sexual Assault with an Object; 11D = Fondling; 370 = Pornography/Obscene Material – when connected to Sexual Performance by a Child; 90C = Disorderly Conduct – when connected to Indecency with a Child by Exposure |
| T-484 | INJURY cannot be None or Apparent Minor. | Data Element 33 (Type Injury) cannot be N = None or M = Apparent Minor Injury when both: Data Element 6 (UCR Offense Code) is 13A = Aggravated Assault; Data Element 13 (Type Weapon/Force Involved) is 40 = Personal Weapons |
| T-486 | Illogical Victim to Offender Relationship. | When Data Element 6 (UCR Offense Code) is 36A = Incest Relationship cannot be other than the following. Valid entries are: PA = Parent; SP = Stepparent; SB = Sibling (Brother or Sister); CH = Child; SC = Stepchild; GP = Grandparent; GC = Grandchild; OF = Other Family Member |
| T-487 | Robbery Incident with NO Individual Victim. | Agencies are reporting Data Element 25 (Type of Victim) Robberies with only a business as the victim. The victims of a Robbery include not only those persons and other entities (businesses, financial institutions, etc.) from whom property was taken (or was attempted to be taken), but also those persons toward whom the robber(s) directed force or threat of force in perpetrating the offense. |
| T-551 | All Illogical INCEST when Offender is under 17 years of age. | When Data Element 6 (UCR Offense Code) is 36A = Incest, the Offender cannot be under 17 years of age, based on Texas Penal Code which defines anyone under 17 is considered a “child” and therefore cannot consent to sexual activity. If either participant is under 17 years of age, this should be reported as a forcible sex offense against a child. <!-- VERIFY: the message is printed with a leading "All" (compare T-451, which has none); transcribed as printed, source line 971 --> |
| T-585 | All Offenders must be related to each Victim. | Relating to All Crimes Against Persons and Robbery. |

## Segment 8 and 9 errors

The source prints all T-8XX and T-9XX codes under the single heading "Errors - General". Per the numbering scheme, T-8XX applies to Segment 8 (family violence and drug seized) and T-9XX to Segment 9 (sexual assaults).

### Segment 8 errors (T-8XX)

| Code | Message | Condition |
|---|---|---|
| T-801 | Must be Present – Mandatory Field. | The data field must be entered; it is required. |
| T-810 | Duplicate Segment 8 on file. | When Segment level 8 is submitted, the segment cannot be duplicated. |
| T-815 | Cannot have embedded blanks between first and last non-blank characters. | Data Element 2 (Incident Number) contained embedded blanks between the first and last significant characters. |
| T-816 | Must be left justified – Blank detected in first space. | Data Element 2 (Incident Number) must be left justified with blank right fill. Since the number is less than 12 characters, it must begin in space 1; one or more blanks were entered starting in space 1 followed by the data. |
| T-817 | Cannot have characters other than A-Z, 0-9, Hyphen, and/or blank. | Data Element 2 (Incident Number) can only have character combinations of A-Z, 0-9, Hyphen, and/or blanks. For example, `93-123-SC` is valid, but `93+13*SC` is invalid. |
| T-818 | Invalid Segment Level 8 Incident Date. | Data Element 3 (Incident Date) contains a date that is not entered correctly. Each component of the date must be valid; this, months must be 01-12, days must be 01-31, and the year must include the century (i.e., 19xx, 20xx). In addition, days cannot exceed maximum for the month (e.g., June cannot have 31 days). The date cannot exceed the current date. |
| T-820 | Invalid Family Violence Indicator – Must be Y or N. | Data Element T2 (Family Violence Indicator) must be valid code of Y = Yes or N = No when submitted. |
| T-822 | Invalid Suspected Drug Type Code – Must be A-P or U. | Valid entries are: A = Crack Cocaine; B = Cocaine (except Crack); C = Hashish; D = Heroin; E = Marijuana; F = Morphine; G = Opium; H = Other Narcotics; I = LSD; J = PCP; K = Other Hallucinogen; L = Amph/Meth; M = Other Stimulants; N = Barbiturates; O = Other Depressants; P = Other Drugs; U = Unknown Type |
| T-823 | Invalid Type Drug Measurement Code. | Data Element 22 (Type Drug Measurement) contained invalid value. Valid entries are: GM = Gram; KG = Kilogram; OZ = Ounce; LB = Pound; ML = Milliliter; LT = Liter; FO = Fluid Ounce; GL = Gallon; DU = Dosage Unit/Items; NP = Number of Plants; XX = Not Reported |
| T-824 | Invalid Type Drug Measurement for Suspected Drug Type. | Data Element 22 (Type Drug Measurement) was entered with NP = Number of Plants in combination with an illogical drug type. Based upon the various ways a drug can be measured, very few edits can be done to check for illogical combinations of drug type and measurement. Limited to NP = Number of Plants to the following drugs: E = Marijuana, G = Opium and K = Other Hallucinogens. All other Data Element 22 (Type Drug Measurement) codes are applicable to any Data Element 20 (Suspected Drug Type) code. |
| T-825 | Same Drug Types– Measurements must be different. | If more than one Suspected Drug Type is entered in Data Element 20 (Suspected Drug Type), they cannot be entered with the same Type Drug Measurement category. Example: Cocaine cannot be reported in grams and pounds (same weight category) but could be reported in grams and liters (weight and capacity categories). |
| T-826 | If Suspected Drug Type is Entered, Estimated Drug Quantity and Type Drug Measurement must not be blank. | Data Element 20 (Suspected Drug Type) was entered, but Data Element 21 (Estimated Drug Quantity) or Data Element 22 (Type Drug Measurement) was not entered; both must be entered. |
| T-827 | Estimated Drug Quantity must be numeric with zero left fill. | Drug Quantity must be a numeric entry with zero left fill. Any decimal fractional quantity must be expressed in thousandths as three numeric digits. If no fractional quantity is involved, then all zeros should be entered. |
| T-828 | If Estimated Drug Quantity is not blank, Type Drug Measurement and Suspected Drug Type must not be blank. | Data Element 21 (Estimated Drug Quantity) was entered, but Data Element 20 (Suspected Drug Type) or Data Element 22 (Type Drug Measurement) was not entered; both must be entered. |
| T-829 | If Type Drug Measurement is not blank, Suspected Drug type and Estimated Drug Quantity must not be blank. | Data Element 22 (Type Drug Measurement) was entered, but either Data Element 20 (Suspected Drug Type) or Data Element 21 (Estimated Drug Quantity) was not entered; both must be entered. |
| T-830 | Type Marijuana Fields and Gardens must be 1-4 or blank. | Data Element T4 (Type Marijuana Fields and Gardens) contained invalid value. If no marijuana fields are seized, then Data Element should be blank. Valid codes are: 1 = Gardens; 2 = Wild Fields; 3 = Cultivated Fields; 4 = Greenhouse |
| T-831 | Number Marijuana Fields/Gardens must be 1-9 or blank. | Must be a valid numeric entry. Data Element T5 (Number Marijuana Fields/Gardens) must have numeric entry of 1-9. If no marijuana fields are seized, data elements should be blank. |
| T-832 | Quantity of Precursor Chemical Seized must be numeric with zero left fill or blank. | Data Element T8 (Quantity of Precursor Chemical Seized) must be a numeric entry with zero left fill. If no precursor chemicals were seized, leave field blank. |
| T-833 | Invalid Type Measurement for Precursor Chemical code. | Data Element T9 (Type Measurement for Precursor Chemical) must be one of the following valid entries: Weight: GM = Gram; KG = Kilogram; OZ = Ounce; LB = Pound. Capacity: ML = Milliliter; LT = Liter; FO = Fluid Ounce; GL = Gallon |
| T-834 | If Quantity of Precursor Chemical Seized is present, Type Measurement for Precursor Chemical must be present. | If Data Element T8 (Quantity of Precursor Chemical Seized) has a numeric value, then Data Element T9 (Type Measurement for Precursor Chemical) must contain a valid type of measurement. |
| T-835 | Quantity of Precursor Chemical Seized cannot contain blank/missing data. | Data Element T8 (Quantity of Precursor Chemical Seized) cannot contain blank or missing data when Data Element T9 (Type Measurement for Precursor Chemical) contains a valid type of measurement. |
| T-836 | If Type Marijuana Fields and Gardens = 1-4, Number Marijuana Fields/Gardens must = 1-9. | If Data Element T4 (Type Marijuana Fields and Gardens) has entry 1-4, then Data Element T5 (Number Marijuana Fields/Gardens) must have entry of 1-9. |
| T-837 | If Number Marijuana Fields/Gardens = 1-9, Type Marijuana Fields and Gardens must = 1-4. | If Data Element T5 (Number Marijuana Fields/Gardens) has an entry of 1-9, then Data Element T4 (Type Marijuana Fields and Gardens) must have entry of 1-4. |
| T-838 | If Number of Clandestine Labs Seized = 1-9, Type drug Manufactured must = 1-6. | If Data Element T6 (Number of Clandestine Labs Seized) has a numeric entry of 1-9, the Data Element T7 (Type of Drug Manufactured) must contain a code of 1-6. |
| T-839 | If Type of Drug Manufactured = 1-6, the Number of Clandestine Labs Seized must = 1-9. | If Data Element T7 (Type of Drug Manufactured) has a numeric entry of 1-6, then Data Element T6 (Number of Clandestine Labs Seized) must contain a code of 1-9. |
| T-840 | Data Element value X must exist in Level 3 if the drug overflow table is associated with the same incident. | Data Element 20 (Suspected Drug Type) must contain a value of X = Over 3 Drugs Types in Segment Level 3 for values to be placed in the Segment Level 8 drug overflow table. |
| T-841 | Drug Overflow table must have a value if X exists in Level 3. | The Drug overflow table must contain valid entries in Data Elements 20-22 if X = Over 3 Drugs Types is coded in the third occurrence in Segment Level 3. |
| T-842 | If Type Marijuana Fields and Gardens has a value then Suspected Drug Type must be E = Marijuana. | If submission of Segment 8 is associated with an incident and Data Element T4 (Type Marijuana Fields and Gardens) is not blank, Data Element 14 (Type Property Loss) must be 6 = Seized. Data Element 15 (Property Description) must be 10 = Drugs/Narcotics, and Data Element 20 (Suspected Drug Type) must be E = Marijuana. |
| T-843 | If Drug Type E = Marijuana and Type Measurement NP = Number of Plants, Type and Number of Marijuana Fields/Gardens are required. | When Data Element 20 (Suspected Drug Type) contains E = Marijuana and Data Element 22 (Type Drug Measurement) contains NP = Number of Plants, Data Element T4 (Type Marijuana Fields and Gardens) must contain 1-4 and Data Element T5 (Number Marijuana Fields/Gardens) must contain 1-9. |
| T-844 | Family Violence Indicator cannot be Y if Relationship of Victim to Offender = ST, RU and any other NON-family relationship codes listed. | OUTSIDE FAMILY BUT KNOWN TO VICTIM: AQ = Acquaintance; FR = Friend; NE = Neighbor; BE = Baby/Child in the care of a Babysitter; EE = Employee; ER = Employer; RU = Relationship Unknown; ST = Stranger; CF = Child of Boyfriend/Girlfriend; OK = Otherwise Known. This edit will generate if a single victim only and relationship is coded at ST = Stranger or RU = Relationship Unknown. The only exception is when multiple victims are coded in an incident. If at least one victim is related to one offender, other victims can be coded with non-family relationships to allow for others assisting during the incident. The non-family relationships that are coded will not be counted toward the reporting agency’s family violence statistics. |
| T-845 | Indicator inconsistent with Relationship of Victim to Offender. | If Offense is Crime Against Person or Robbery and Family Violence Indicator is coded N or is blank, then Data Element 35 (Relationship of Victim to Offender) in Segment Level 4 cannot be one of the following codes: SE = Spouse; CS = Common-Law Spouse; PA = Parent; SB = Sibling; CH = Child; OF = Other Family; BG = Boyfriend/Girlfriend; XR = Ex-Relationship (Ex-Boyfriend/Ex-Girlfriend); IL = In-Law; SP = Stepparent; SC = Stepchild; SS = Stepsibling; XS = Ex-Spouse; GC = Grandchild; GP = Grandparent |
| T-846 | Indicator inconsistent with Group “A” offense submitted. | Data Element Family Violence Indicator is coded Y and the offense code submitted in Segment Level 2 is coded with an offense that is not consistent with Texas requirements for family violence data collection. Only the offenses of Assault, Homicide, Kidnapping/Abduction, Robbery, Forcible Sex Offenses, Non-Forcible Sex Offenses and Human Trafficking are collected for family violence incidents. All other offenses will not be accepted if they are flagged as family violence incidents. |
| T-847 | Duplicate Suspected Drug Type. | Data Element 20 (Suspected Drug Type) cannot contain duplicate measurement type values. Each entry must be different. <!-- VERIFY: the description speaks of "duplicate measurement type values" under a title about duplicate drug types, and T-825 allows the same drug type with different measurement categories; how the two edits combine is not stated, source lines 1200-1201 --> |
| T-848 | Estimated Drug Quantity cannot be 0 when Suspected Drug Type or Type Drug Measurement is present. | If reporting Unknown drug quantity, please refer to the most current NIBRS User’s Manual for proper reporting guidelines. |
| T-849 | Illogical Texas Specific Segment level length. | Segment Length for the Texas Segment (Level 8) must be 212 characters (reverse compatibility) or 318 characters (new reporting length). |
| T-850 | Family Violence Indicator inconsistent with Relationship code. | Relationship code OK = Victim was Otherwise Known (Roommate) was used, and the Family Violence indicator is blank. Please indicate a Y or N for Family Violence. |
| T-883 | Duplicate Type Measurement for Precursor Chemical. | Data Element T9 (Type Measurement for Precursor Chemical) cannot contain duplicate measurement type values. Each entry must be different. Precursor chemicals of the same measurement type should be totaled together. |
| T-884 | Estimated Drug Quantity must be NONE when Suspected Drug Type is not reported. | Data Element 21 (Estimated Drug Quantity) must be entered as 1 = None (i.e., 000000001000) when Data Element 22 (Type Drug Measurement) is XX = Not Reported in Segment 8 indicating the drugs were sent to a laboratory for analysis. LEAs must update this interim report with the true quantity once they receive the lab results. |

### Segment 9 errors (T-9XX)

| Code | Message | Condition |
|---|---|---|
| T-901 | Must be Present – Mandatory Field. | Submission Month cannot be blank and must be a valid value between 01-12. Submission Year cannot be blank and must be a numeric entry between 1991-Current Year. Incident Number cannot be blank. |
| T-902 | Incident Hour must be blank or numeric 00-23. | 2 characters: Standard military time used to identify the hour of the incident. If the hour is unknown, leave blank. |
| T-904 | Victim Sequence Number must be 001-999. | The Victim Sequence Number for Segment 9 (046-048) and from (Data Element 23) must be between 001-999 and cannot contain alpha characters. |
| T-905 | Offender Sequence Number can be 01-99. | Offender Sequence Number for Segment 9 (049-050) and from (Data Element 36) can between 01-99 and cannot contain alpha characters. If the number of offenders is unknown enter 00 = Unknown Offender. |
| T-908 | Weapon Code must be a valid entry. | Valid entries are: 11 = Firearm; 12 = Handgun; 13 = Rifle; 14 = Shotgun; 15 = Other Firearm; 20 = Knife/Cutting Instrument (knives, razors, hatchets, axes, cleavers, scissors, glass, broken bottles, ice picks, etc.); 30 = Blunt Object (baseball bats, butt of handgun, clubs, bricks, jack handles, tire irons, bottles, etc.); 35 = Motor Vehicle/Vessel; 40 = Personal Weapons (hands, fist, feet, arms, teeth, etc.); 50 = Poison; 60 = Explosives; 65 = Fire/Incendiary Device; 70 = Drugs/Narcotics/Sleeping Pills; 85 = Asphyxiation; 90 = Other (BB guns, pellet guns, tasers, pepper spray, stun guns, etc.); 95 = Unknown <!-- VERIFY: this list stops at 95 and omits 99 = None (Mutually Exclusive), which the Offense Weapon field definition lists as a valid entry, source lines 1248-1267 and 638 --> |
| T-909 | Duplicate Weapon Code. | Data Element 13 (Type Weapon/Force Involved) cannot contain duplicate values. Each entry must be different. |
| T-910 | Injury Code must be a valid entry. | Valid entries are: N = None (Mutually Exclusive); B = Apparent Broken Bones; I = Possible Internal Injury; L = Severe Laceration; M = Apparent Minor Injury; O = Other Major Injury; T = Loss of Teeth; U = Unconsciousness |
| T-911 | Offender Suspected of Using must be a valid entry. | Valid entries are: A = Alcohol; C = Computer Equipment (Handheld Devices); D = Drugs/Narcotics; N = Not Applicable (Mutually Exclusive) |
| T-912 | Duplicate Offender Suspected of Using Code. | Data Element cannot contain duplicate values. Each entry must be different. |
| T-913 | If Offender Suspected of Using Code is N then no other Offender Suspected of Using Codes are allowed. | Data Element is N = Not Applicable, then no other Offender Suspected of Using code may be entered. |
| T-915 | If Offense relating to Texas sex offense Indecency with a Child by Contact or Indecency with a Child by Exposure, then Age of Victim must be less than 17 years of age. | Texas sex offense is Indecency with a Child by Contact or Indecency with a Child by Exposure and the victim is not less than 17 years of age. |
| T-916 | If Offense relating to Texas sex offenses Sexual Performance by a Child, then Age of Victim must be less than 18 years of age. | Texas sex offense is Sexual Performance by a Child and the victim is not less than 18 years of age. |
| T-917 | Illogical Texas-specific Segment level length. | Segment Length for the Texas Segment (Level 9) must be 092 or 127 characters. |
| T-918 | Victim Age must be a valid entry. | Valid entries are: 01-98 = Years Old; NN = Under 24 Hours; NB = 1-6 Days Old; BB = 7-364 Days Old; 99 = Over 98 Years Old; 00 = Unknown |
| T-919 | Victim Sex must be a valid entry. | Valid entries are: F = Female; M = Male; U = Unknown |
| T-920 | Victim Race must be a valid entry. | Valid entries are: W = White; B = Black or African American; I = American Indian or Alaska Native; A = Asian; P = Native Hawaiian or Other Pacific Islander; U = Unknown |
| T-921 | Location Type must be a valid code. | Reference the general incident information in the Texas Centric Specifications v2023, or the current NIBRS User Manual for a valid code for Data Element 9 (Location Type). |
| T-922 | Offender Age must be a valid entry. | Valid entries are: 01-98 = Years Old; 99 = Over 98 Years Old; 00 = Unknown |
| T-923 | Offender Sex must be a valid entry. | Valid entries are: F = Female; M = Male; U = Unknown |
| T-924 | Offender Race must be a valid entry. | Valid entries are: W = White; B = Black or African American; I = American Indian or Alaska Native; A = Asian; P = Native Hawaiian or Other Pacific Islander; U = Unknown |
| T-925 | Victim to Offender Relationship must be a valid entry. | Valid entries are: SE = Spouse; CS = Common-Law Spouse; PA = Parent; SB = Sibling; CH = Child; GP = Grandparent; GC = Grandchild; IL = In-Law; SP = Stepparent; SC = Stepchild; SS = Stepsibling; OF = Other Family Member; AQ = Acquaintance; FR = Friend; NE = Neighbor; BE = Baby/Child in the care of a Babysitter; BG = Boyfriend/Girlfriend; CF = Child of Boyfriend/Girlfriend; XS = Ex-Spouse; XR = Ex-Relationship (Ex-BF/GF); EE = Employee; ER = Employer; OK = Otherwise Known; ST = Stranger; RU = Relationship Unknown |
| T-926 | Victim Ethnicity is optional, but if not blank, it must be a valid entry. | Valid entries are: H = Hispanic or Latino; N = Not Hispanic or Latino; U = Unknown |
| T-927 | Offender Ethnicity is optional, but if not blank, it must be a valid entry. | Valid entries are: H = Hispanic or Latino; N = Not Hispanic or Latino; U = Unknown |
| T-928 | Missing Sexual Assault Offenses 11A, 11B or 11C. | When the Segment 9 Texas Sex Offense Code is 04 or 05, the NIBRS Offense Code must be at least one of the following: 11A = Rape; 11B = Sodomy; 11C = Sex Assault with Object |
| T-929 | Missing Sexual Assault Offense 370. | When Segment 9 lists 06 = Sexual Performance by a Child, the NIBRS incident must contain the following offense code: 370 = Pornography/Obscene Material |
| T-930 | Duplicate Victim/Offender combination. | If more than one Segment 9 is submitted, each Victim/Offender combination must be unique. Multiple sex offenses against a Victim by the same Offender should be listed in a single Segment 9. |
| T-932 | Positions 001 to 070 are mandatory for all Segment 9 submissions. | At least one Texas Sex Offense Code must be present. Positions 053-070 can be optionally left blank based on the number of sex offenses being reported. |
| T-933 | Incident Hour must be consistent. | Segment Level 9 Incident Hour must match (Data Element 3) Incident Hour if present. |
| T-935 | For the following Sexual Assault Offenses, positions 071 to 127 must be blank: | 01 = Continuous Sexual Abuse of Young Child (under 14 years old) or Disabled Individual; 02 = Indecency with a Child by Contact; 04 = Sexual Assault; 05 = Aggravated Sexual Assault; 07 = Indecent Assault – Group A (11D); 09 = Sexual Assault Donor w/o Consent |
| T-936 | Any Arrest Transaction Numbers (ATNs) and Arrest Sequence Numbers submitted in Segment 9 must match one of the (ATNs) and Arrest Sequence Numbers in Segment 6 or 7 with a corresponding Offense Code 370 or 90C. | An ATN and Arrest Sequence Number in Segment 9 does not match one in Segment 6 or 7 with a corresponding Offense Code 370 or 90C. |
| T-939 | Victim and Offender demographics are mandatory for the following sexual offenses: | 03 = Indecency with a Child by Exposure; 06 = Sexual Performance by a Child; 08 = Indecent Assault – Group B (90C) |
| T-940 | Weapon is mandatory for the following sexual offenses: | 03 = Indecency with a Child by Exposure; 06 = Sexual Performance by a Child; 08 = Indecent Assault – Group B (90C) |
| T-941 | Incident Date must be consistent. | Segment Level 9 Incident Date must match (Data Element 3) Incident Date. |
| T-942 | When Segment 9 is submitted with Offense Code 90C, the sexual offenses cannot be other than the following: | 03 = Indecency with a Child by Exposure; 08 = Indecent Assault – Group B (90C) |
| T-943 | If Segment 9 is the only Segment Level submitted for the following sexual offenses, then Arrest Transaction Number and Arrest Sequence Number must be blank. | 03 = Indecency with a Child by Exposure; 08 = Indecent Assault – Group B (90C) |
| T-944 | Incident Number must be consistent. | Segment Level 9 Incident Number must match (Data Element 2) Incident Number. |
| T-945 | Duplicate Injury Code. | Data Element cannot contain duplicate values. Each entry must be different. |
| T-946 | If Injury Code is N = None, then no other Injury Types are allowed. | If Injury Type (Data Element 33) is N = None (Mutually Exclusive), then no other injury types may be entered. |
| T-948 | Duplicate sex offense in Segment 9. | When Segment level 9 is submitted, the sex offense cannot be duplicated against the same victim/offender combination. |
| T-949 | Illogical Automatic Weapon Indicator. | A is the third character listed in Segment 9 (Type of Weapon/Force Involved) for a Weapon Type that cannot be Automatic. Automatic Weapon Indicator A = Automatic is only valid with the following Weapon Types: 11 = Firearm; 12 = Handgun; 13 = Rifle; 14 = Shotgun; 15 = Other Firearm |
| T-950 | Invalid Automatic Weapon Indicator. | The third character listed in Segment 9 (Type of Weapon/Force Involved) for each Weapon Type listed can only be: (blank) = Not automatic; A = Automatic |
| T-951 | Mutually exclusive sex assault offenses in Segment 9. | Mutually exclusive offenses are ones that cannot occur to the same victim by Texas Penal Code definition. A lesser included offense is one that is an element of another offense and should not be reported as having happened to the same victim along with the other offense. Lesser included and mutually exclusive offenses are defined as follows: Indecent Assault (Group A) – Indecent Assault (Group B) is a lesser included offense of Indecent Assault (Group A). Indecent Assault (Group A) is mutually exclusive. |
| T-952 | Injury Type(s) cannot be blank within the extended Segment 9 fields for the following sexual offenses. | 03 = Indecency with a Child by Exposure; 06 = Sexual Performance by a Child; 08 = Indecent Assault – Group B (90C) |
| T-953 | Location cannot be blank within the extended Segment 9 fields for the following sexual offenses. | 03 = Indecency with a Child by Exposure; 06 = Sexual Performance by a Child; 08 = Indecent Assault – Group B (90C) |
| T-954 | Influence (Offender Suspected of Using) cannot be blank within the extended Segment 9 fields for the following sexual offenses. | 03 = Indecency with a Child by Exposure; 06 = Sexual Performance by a Child; 08 = Indecent Assault – Group B (90C) |
| T-955 | Bias Motivation(s) cannot be blank within the extended Segment 9 fields for the following sexual offenses. | 03 = Indecency with a Child by Exposure; 06 = Sexual Performance by a Child; 08 = Indecent Assault – Group B (90C) |
| T-956 | Invalid Bias Motivation Data Value. | The referenced data element must contain a valid data value when it is entered; blank is permissible on non-mandatory fields. |
| T-957 | Duplicate Bias Motivation. | The referenced data element in error is one that contains multiple data values. When more than one code is entered, none can be duplicate codes. |
| T-958 | All Offenders must be related to each Victim for Segment 9 Sexual Assault. | An offender in a Segment 9 Sexual Assault is not related to each victim. |
| T-959 | Mutually Exclusive Bias Motivation. | The data element in error can have multiple data values and was entered with multiple values. The following mutually exclusive values cannot be entered with any other data value. 88 = None (No Bias) (Mutually Exclusive); 99 = Unknown (Offender’s motivation not known) (Mutually Exclusive) |
| T-980 | Missing Texas Sex Offense Code. | When the NIBRS sex offense is 11A, 11B or 11C, at least one of the Texas Sex Offense Code indicator(s) in Segment 9 must be equal to: 01 = Continuous Sexual Abuse of Young Child (under 14 years old) or Disabled Individual; 04 = Sexual Assault; 05 = Aggravated Sexual Assault |
| T-981 | Missing Texas Sex Offense Code. | When the NIBRS sex offense is 11D and the Victim Age is under 17 years of age, the Texas Sex Offense Code indicator in Segment 9 must be equal to: 01 = Continuous Sexual Abuse of a young Child (under 14 years old) or Disabled Person; 02 = Indecency with a Child by Contact; 07 = Indecent Assault |
| T-982 | Missing Texas Sex Offense Code. | When the NIBRS sex offense is 11D and the Victim Age is 17 years of age or a Disabled Person, the Texas Sex Offense Code indicator in Segment 9 must be one of the following: 01 = Continuous Sexual Abuse of a Young Child (under 14 years old) or Disabled Person; 07 = Indecent Assault – Group A (11D) <!-- VERIFY: printed as "Victim Age is 17 years of age or a Disabled Person" with no "or older", although T-981 covers victims under 17 and the Segment 9 text describes Indecent Assault "with victim 17 years of age or older", source lines 1573-1575 --> |
| T-983 | Missing Texas Sex Offense Code. | When the NIBRS sex offense is 11C, the Texas Sex Offense Code indicator in Segment 9 must be at least one of the following: 01 = Continuous Sexual Abuse of Young Child (under 14 years old) or Disabled Individual; 04 = Sexual Assault; 05 = Aggravated Sexual Assault; 09 = Sexual Assault Donor w/o Consent |
| T-985 | Location Types must be consistent. | Data Element 9 (Location Type) must match and cannot be different for all Segment lines within the incident. |
| T-990 | Bias Motivation must match. | When a Group A offense has been reported, Data Element 8A (Bias Motivation) in the NIBRS segments must match Data Element TX30 (Bias Motivation) in the corresponding Texas-mandated sexual assault report. <!-- VERIFY: the change log calls T-990 "XML Specific", but the entry is printed as the last item under "Errors - General", immediately above the "Errors - XML Specific" heading, source lines 58 and 1593-1598 --> |

## General errors

The source's "Errors - General" heading contains exactly the T-801 through T-990 entries transcribed under [Segment 8 and 9 errors](#segment-8-and-9-errors) (38 T-8XX codes and 56 T-9XX codes). It lists no other general errors. Two of those entries are printed with the generic message "Must be Present – Mandatory Field.":

| Code | Message | Condition |
|---|---|---|
| T-801 | Must be Present – Mandatory Field. | The data field must be entered; it is required. |
| T-901 | Must be Present – Mandatory Field. | Submission Month cannot be blank and must be a valid value between 01-12. Submission Year cannot be blank and must be a numeric entry between 1991-Current Year. Incident Number cannot be blank. |

## XML-specific errors

Source heading: "Errors - XML Specific" (a sub-heading of "Errors - General" in the table of contents). It contains one entry, whose code is printed as "XSI" with no T- number:

| Code | Message | Condition |
|---|---|---|
| XSI | XML Schema Error. | The XML schema could not be processed. Please refer to the Texas-specific XML specifications to correct the formatting. |

The change log describes T-990 as "XML Specific" ("Addition of Error T-990 – XML Specific", 3/12/2026; "Error T-990 description changed", 7/8/2026). T-990 is printed directly above this heading and is transcribed in the Segment 9 error table.

## Other submission notes

Everything else the source states about how data is submitted:

- Audience and channel: the specification is for "vendors and law enforcement agencies who electronically submit Uniform Crime Reporting data via NIBRS guidelines."
- Relationship to the FBI specification: it is "an addendum to the FBI User Manual Technical Specifications". The source does not state which FBI specification version DPS accepts. Its only version-specific reference is the location-code note: "Further details regarding locations can be found in the 2021.1 NIBRS User Manual found here: https://www.dps.texas.gov/sites/default/files/documents/ucr/documents/nibrs_techspecv2021.1.pdf". Elsewhere it refers to "the most current NIBRS User’s Manual" (T-393, T-848) and "the current NIBRS User Manual" (T-921).
- Flat file: Segment Levels 8 and 9 are fixed-position records defined by character spaces (Segment Level 8: spaces 001-318; Segment Level 9: spaces 001-127). Accepted segment lengths are 212 or 318 for Level 8 (T-849) and 092 or 127 for Level 9 (T-917). Warning T-1872 is marked "(Flat File Specific)".
- XML: the source mentions XML only in the "Errors - XML Specific" heading, the XSI entry ("Please refer to the Texas-specific XML specifications to correct the formatting."), the change-log label on T-990, and T-990's reference to "Data Element TX30 (Bias Motivation)". The XML format itself is defined in the separate Texas-specific XML specifications, which this source does not reproduce.
- Ways to submit the Texas-mandated Sexual Assault Report (T-1872): "(1) manual entry, (2) separate sexual assault flat file, or (3) Segment 9 with NIBRS submission".
- Complete incident versus standalone: Segment Levels 8 and 9 are "submitted as part of a complete incident"; the exception is a standalone Segment 9 for offenses 03 and 08 (see [Standalone Segment 9 submissions](#standalone-segment-9-submissions)).
- Duplicates: a Segment 8 cannot be duplicated (T-810). More than one Segment 9 may be submitted, one per unique Victim/Offender combination (T-930).
- Frequency: the source gives no DPS submission schedule of its own. It quotes Health and Safety Code Sec. 481.185(a) ("shall file monthly with the director a report of all arrests made for drug offenses and quantities of controlled substances seized during the preceding month") and Government Code Sec. 411.042(i) ("at regular intervals as prescribed by rules adopted by the department").
- Submission Month and Submission Year (spaces 007-012): the month the submission is created and the year in which that month occurs; valid month 01-12, valid year 1991-Current Year (T-901).
- Required resubmissions and updates:
  - Drugs sent to a laboratory: report quantity 1 = None (`000000001000`) with measurement XX = Not Reported, then update Data Elements 21 and 22 when results are received (T-884: "LEAs must update this interim report with the true quantity once they receive the lab results.").
  - Bias code 99 = Unknown "should be resubmitted after investigation, either as 88 = None (no bias), or the appropriate bias code(s)" (T-1920).
  - T-1873 asks agencies to verify and "submit updates as needed" when Human Trafficking – Commercial Sex Acts involves a victim under 14.
- Publication: Segment Level 8 and 9 data "is published in the annual Crime in Texas publication."
- Questions: NIBRS@dps.texas.gov
