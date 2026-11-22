# NIBRS data elements: Data Elements 23-52 and Zero Report fields

Transcribed from the FBI 2025.0 NIBRS Technical Specification (06/16/2025), sections 3.3.5-3.3.8.

The companion file `data-elements-1-22.md` covers the header fields and elements 1-22.

## Contents

- Victim Segment (3.3.5)
  - [Victim Segment (3.3.5)](#victim-segment-335)
  - [DE 23: Victim Sequence Number](#de-23-victim-sequence-number)
  - [DE 24: Victim Connected to UCR Offense Code](#de-24-victim-connected-to-ucr-offense-code)
  - [DE 25: Type of Victim](#de-25-type-of-victim)
  - [DE 25A: Type of Officer Activity/Circumstance](#de-25a-type-of-officer-activitycircumstance)
  - [DE 25B: Officer Assignment Type](#de-25b-officer-assignment-type)
  - [DE 25C: Officer-ORI Other Jurisdiction](#de-25c-officer-ori-other-jurisdiction)
  - [DE 26: Age of Victim](#de-26-age-of-victim)
  - [DE 27: Sex of Victim](#de-27-sex-of-victim)
  - [DE 28: Race of Victim](#de-28-race-of-victim)
  - [DE 29: Ethnicity of Victim](#de-29-ethnicity-of-victim)
  - [DE 30: Resident Status of Victim](#de-30-resident-status-of-victim)
  - [DE 31: Aggravated Assault/Homicide Circumstances](#de-31-aggravated-assaulthomicide-circumstances)
  - [DE 32: Additional Justifiable Homicide Circumstances](#de-32-additional-justifiable-homicide-circumstances)
  - [DE 33: Type Injury](#de-33-type-injury)
  - [DE 34: Offender Number to be Related](#de-34-offender-number-to-be-related)
  - [DE 35: Relationship of Victim to Offender](#de-35-relationship-of-victim-to-offender)
- Offender Segment (3.3.6)
  - [Offender Segment (3.3.6)](#offender-segment-336)
  - [DE 36: Offender Sequence Number](#de-36-offender-sequence-number)
  - [DE 37: Age of Offender](#de-37-age-of-offender)
  - [DE 38: Sex of Offender](#de-38-sex-of-offender)
  - [DE 39: Race of Offender](#de-39-race-of-offender)
  - [DE 39A: Ethnicity of Offender](#de-39a-ethnicity-of-offender)
- Arrestee Segment and Group B Arrest Report Segment (3.3.7)
  - [Arrestee Segment and Group B Arrest Report Segment (3.3.7)](#arrestee-segment-and-group-b-arrest-report-segment-337)
  - [DE 40: Arrestee Sequence Number](#de-40-arrestee-sequence-number)
  - [DE 41: Arrest Transaction Number](#de-41-arrest-transaction-number)
  - [DE 42: Arrest Date](#de-42-arrest-date)
  - [DE 43: Type of Arrest](#de-43-type-of-arrest)
  - [DE 44: Multiple Arrestee Segments Indicator](#de-44-multiple-arrestee-segments-indicator)
  - [DE 45: UCR Arrest Offense Code](#de-45-ucr-arrest-offense-code)
  - [DE 46: Arrestee Was Armed With](#de-46-arrestee-was-armed-with)
  - [DE 46: Automatic Weapon Indicator](#de-46-automatic-weapon-indicator)
  - [DE 47: Age of Arrestee](#de-47-age-of-arrestee)
  - [DE 48: Sex of Arrestee](#de-48-sex-of-arrestee)
  - [DE 49: Race of Arrestee](#de-49-race-of-arrestee)
  - [DE 50: Ethnicity of Arrestee](#de-50-ethnicity-of-arrestee)
  - [DE 51: Resident Status of Arrestee](#de-51-resident-status-of-arrestee)
  - [DE 52: Disposition of Arrestee Under 18](#de-52-disposition-of-arrestee-under-18)
- Zero Report Segment (3.3.8)
  - [Zero Report Segment (3.3.8)](#zero-report-segment-338)
  - [Zero Report Month (unnumbered)](#zero-report-month-unnumbered)
  - [Zero Report Year (unnumbered)](#zero-report-year-unnumbered)

## Victim Segment (3.3.5)
The Victim Segment describes the victims involved in the incident (e.g., their age, sex, race, and ethnicity).

- A separate Victim Segment should be submitted for each victim (up to 999) involved in the incident.
- There must be at least one Victim Segment submitted for each incident.
- In addition to the data elements below, the Victim Segment also contains the Header Data Elements identified in Section 3.3.1, as well as DE 1 (ORI) and DE 2 (Incident Number) included in the Administrative Segment, Section 3.3.2.

## DE 23: Victim Sequence Number
Assigns a sequence number to each victim in an incident. A separate Victim Segment must be submitted for each numbered victim.

- **Group:** A
- **Format:** 3-Character Numeric
- **Position:** 38-40 (Victim Segment)
- **Occurrence:** Once per Victim Segment
- **Mandatory:** Yes

**Edits**

| Error | Rule |
|---|---|
| 401 | (Victim Sequence Number) The referenced data element in an Incident must contain data when the referenced data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 402 | Must contain numeric entry with zero left-fill. |
| 404 | (Victim Sequence Number) The referenced data element must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 451 | (Victim Segment) When a Group A Incident Report is submitted, the individual segments comprising the incident cannot contain duplicates. In this case, two victim segments were submitted having the same entry in DE 23 (Victim Sequence Number). |

**Data values**

| Code | Meaning |
|---|---|
| 001-999 | Valid range (the source gives the range only) |

## DE 24: Victim Connected to UCR Offense Code
Links each victim to up to ten of the most serious Group A offenses (as determined by the reporting agency) of which they were a victim. When an offense did not affect a specific victim, do not enter the offense in connection with that victim: every offense must have a victim or victims, but not every victim was affected by each offense within an incident.

- **Group:** A
- **Format:** 3-Character Alphanumeric
- **Position:** 41-43 Offense 1; 44-46 Offense 2; 47-49 Offense 3; 50-52 Offense 4; 53-55 Offense 5; 56-58 Offense 6; 59-61 Offense 7; 62-64 Offense 8; 65-67 Offense 9; 68-70 Offense 10 (Victim Segment)
- **Occurrence:** 10 per Victim Segment
- **Mandatory:** Yes

**Edits**

| Error | Rule |
|---|---|
| 401 | (Victim Connected to UCR Offense Code) The referenced data element in an incident must contain data when the referenced data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 404 | (Victim Connected to UCR Offense Code) The referenced data element must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 406 | (Victim Connected to UCR Offense Code) The referenced data element in error is one that contains multiple data values. When more than one code is entered, none can be duplicate codes. |
| 466 | (Victim Connected to UCR Offense Code) Each UCR Offense Code entered into DE 24 (Victim Connected to UCR Offense Code) must have the Offense Segment for the value. In this case, the victim was connected to offenses that were not submitted as Offense Segments. A victim cannot be connected to an offense when the offense itself is not present. |
| 478 | Mutually Exclusive offenses are ones that cannot occur to the same victim by UCR definitions. A Lesser Included offense is one that is an element of another offense and should not be reported as having happened to the victim along with the other offense. Lesser Included and Mutually Exclusive offenses are defined as follows:<br>1) Murder – Aggravated Assault, Simple Assault, and Intimidation are all Lesser Included offenses of Murder. Negligent Manslaughter is Mutually Exclusive.<br>2) Aggravated Assault – Simple Assault and Intimidation are Lesser Included. Note: Aggravated Assault is a Lesser Included offense of Murder, Rape, Sodomy, Sexual Assault With An Object, and Robbery.<br>3) Simple Assault – Intimidation is a Lesser Included offense of Simple Assault. Note: Simple Assault is a Lesser Included offense of Murder, Aggravated Assault, Rape, Sodomy, Sexual Assault With An Object, Criminal Sexual Contact, and Robbery.<br>4) Intimidation – Intimidation is a Lesser Included offense of Murder, Aggravated Assault, Rape, Sodomy, Sexual Assault With An Object, Criminal Sexual Contact, and Robbery.<br>5) Negligent Manslaughter – Murder, Aggravated Assault, Simple Assault, and Intimidation are Mutually Exclusive offenses. Negligent Manslaughter is defined as the killing of another person through negligence, while assault offenses are characterized by unlawful attack(s).<br>6) Rape – Aggravated Assault, Simple Assault, Intimidation, and Criminal Sexual Contact are Lesser Included offenses of Rape. Incest and Statutory Rape are Mutually Exclusive offenses and cannot occur with Rape. The prior two offenses involve consent, while the latter involves action against the victim's will.<br>7) Sodomy – Aggravated Assault, Simple Assault, Intimidation, and Criminal Sexual Contact are Lesser Included offenses of Sodomy. Incest and Statutory Rape are Mutually Exclusive offenses and cannot occur with Sodomy. The prior two offenses involve consent, while the latter involves action against the victim's will.<br>8) Sexual Assault With An Object – Aggravated Assault, Simple Assault, Intimidation, and Criminal Sexual Contact are Lesser Included offenses of Sexual Assault with an Object. Incest and Statutory Rape are Mutually Exclusive offenses and cannot occur with Sexual Assault With An Object. The prior two offenses involve consent, while the latter involves action against the victim's will.<br>9) Criminal Sexual Contact – Simple Assault and Intimidation are Lesser Included offenses of Criminal Sexual Contact. Incest and Statutory Rape are Mutually Exclusive offenses and cannot occur with Criminal Sexual Contact. The prior two offenses involve consent, while the latter involves forced action against the victim's will. Note: Criminal Sexual Contact is a Lesser Included offense of Rape, Sodomy, and Sexual Assault With An Object.<br>10) Incest – Rape, Sodomy, Sexual Assault with an Object, and Criminal Sexual Contact are Mutually Exclusive offenses. Incest involves consent, while the prior offenses involve sexual relations against the victim's will.<br>11) Statutory Rape – Rape, Sodomy, Sexual Assault With An Object, and Criminal Sexual Contact are Mutually Exclusive offenses. Statutory Rape involves consent, while the prior offenses involve sexual relations against the victim's will.<br>12) Robbery – Aggravated Assault, Simple Assault, Intimidation, and all Theft offenses (including Motor Vehicle Theft) are Lesser Included offenses of Robbery. |

**Data values**

Refer to Appendix A: Offense Codes. <!-- VERIFY: cross-reference is garbled in the source as "Refer to 6.10Appendix A: Offense Codes", source line 4439 -->

**Mutually Exclusive and Lesser Included offenses (by offense code)**

| Offense | Mutually Exclusive | Lesser Included | Note |
|---|---|---|---|
| 09A = Murder & Nonnegligent Manslaughter | 09B = Negligent Manslaughter | 13A = Aggravated Assault, 13B = Simple Assault, and 13C = Intimidation | |
| 09B = Negligent Manslaughter | 09A = Murder & Nonnegligent Manslaughter, 13A = Aggravated Assault, 13B = Simple Assault, and 13C = Intimidation | (none listed) | |
| 11A = Rape | 36A = Incest and 36B = Statutory Rape | 13A = Aggravated Assault, 13B = Simple Assault, 13C = Intimidation, and 11D = Criminal Sexual Contact | |
| 11B = Sodomy | 36A = Incest and 36B = Statutory Rape | 13A = Aggravated Assault, 13B = Simple Assault, 13C = Intimidation, and 11D = Criminal Sexual Contact | |
| 11C = Sexual Assault With An Object | 36A = Incest and 36B = Statutory Rape | 13A = Aggravated Assault, 13B = Simple Assault, 13C = Intimidation, and 11D = Criminal Sexual Contact | |
| 11D = Criminal Sexual Contact | 36A = Incest and 36B = Statutory Rape | 13B = Simple Assault and 13C = Intimidation | Criminal Sexual Contact is a lesser included offense of rape, sodomy, and sexual assault with an object. |
| 120 = Robbery | (none listed) | 13A = Aggravated Assault, 13B = Simple Assault, 13C = Intimidation, 23A - 23H = Larceny/Theft Offenses, and 240 = Motor Vehicle Theft | |
| 13A = Aggravated Assault | (none listed) | 13B = Simple Assault and 13C = Intimidation | Aggravated assault is a lesser included offense of murder, rape, sodomy, sexual assault with an object, and robbery. |
| 13B = Simple Assault | (none listed) | 13C = Intimidation | Simple assault is a lesser included offense of murder, aggravated assault, rape, sodomy, sexual assault with an object, Criminal Sexual Contact, and robbery. |
| 36A = Incest | 11A = Rape, 11B = Sodomy, 11C = Sexual Assault With An Object, and 11D = Criminal Sexual Contact | (none listed) | |
| 36B = Statutory Rape | 11A = Rape, 11B = Sodomy, 11C = Sexual Assault With An Object, and 11D = Criminal Sexual Contact | (none listed) | |

## DE 25: Type of Victim
Categorizes the victim associated with the incident.

- **Group:** A
- **Format:** 1-Character Alphabetic
- **Position:** 71 (Victim Segment)
- **Occurrence:** Once per Victim Segment
- **Mandatory:** Yes

**Edits**

| Error | Rule |
|---|---|
| 080 | The Group A Incident Report submission contains only offense(s) that are Crimes Against Society. When this is so, DE 25 (Type of Victim) must be S = Society/Public, and only one victim may be submitted.<br>Exception - Type of Victim must be G = Government for offenses:<br>26H = Money Laundering\*<br>521 = National Firearm Act 1934\*<br>522 = Weapons of Mass Destruction\*<br>526 = Explosives\*<br>58A = Import Violations\*<br>58B = Export Violations\*<br>61A = Federal Liquor Offenses\*<br>61B = Federal Tobacco Offenses\*<br>620 = Wildlife Trafficking\*<br>\*Denotes offenses for federal and tribal LEA reporting only |
| 401 | (Type of Victim) The referenced data element in an incident must contain data when the referenced data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 404 | (Type of Victim) The referenced data element must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 461 | (Type of Victim) Must have a value of G = Government when DE 24 (Victim Connected to UCR Offense Code) contains one of the following:<br>26H = Money Laundering\*<br>521 = National Firearm Act 1934\*<br>522 = Weapons of Mass Destruction\*<br>526 = Explosives\*<br>58A = Import Violations\*<br>58B = Export Violations\*<br>61A = Federal Liquor Offenses\*<br>61B = Federal Tobacco Offenses\*<br>620 = Wildlife Trafficking\*<br>\*Denotes offenses for federal and tribal LEA reporting only |
| 464 | (Type of Victim) Must have a value of I = Individual or L = Law Enforcement Officer when DE 24 (Victim Connected to UCR Offense Code) contains a Crime Against Person. |
| 465 | (Type of Victim) Must have a value of S = Society/Public when DE 24 (Victim Connected to UCR Offense Code) contains a Crime Against Society.<br>Exception - Type of Victim must be G = Government for offenses<br>26H = Money Laundering\*<br>521 = National Firearm Act 1934\*<br>522 = Weapons of Mass Destruction\*<br>526 = Explosives\*<br>58A = Import Violations<br>58B = Export Violations<br>61A = Federal Liquor Offenses<br>61B = Federal Tobacco Offenses<br>620 = Wildlife Trafficking\*<br>\*Denotes offenses for federal and tribal LEA reporting only <!-- VERIFY: in this edit the source omits the asterisk on 58A, 58B, 61A and 61B although edits 080 and 461 mark them, source lines 4554-4557 --> |
| 467 | (Type of Victim) Cannot have a value of S = Society/Public when DE 24 (Victim Connected to UCR Offense Code) contains a Crime Against Property. |
| 482 | (Type of Victim) cannot be L = Law Enforcement Officer unless DE 24 (Victim Connected to UCR Offense Code) is one of the following:<br>09A = Murder & Nonnegligent Manslaughter<br>13A = Aggravated Assault<br>13B = Simple Assault<br>13C = Intimidation |
| 490 | (Type of Victim) when Type of Victim is L = Law Enforcement Officer and DE 24 (Victim Connected to UCR Offense Code) is one of the following:<br>09A = Murder & Nonnegligent Manslaughter<br>13A = Aggravated Assault<br>13B = Simple Assault<br>13C = Intimidation<br>DE 3 (Incident Date/Hour) must be populated with a valid hour (00-23) and cannot be blank. |

**Data values**

| Code | Meaning |
|---|---|
| B | Business |
| F | Financial Institution |
| G | Government |
| I | Individual |
| L | Law Enforcement Officer |
| O | Other |
| R | Religious Organization |
| S | Society/Public |
| U | Unknown |

## DE 25A: Type of Officer Activity/Circumstance
Indicates the type of activity in which the law enforcement officer was engaged at the time the officer was killed or assaulted in the line of duty.

- **Group:** A
- **Format:** 2-Character Numeric
- **Position:** 130-131 (Victim Segment)
- **Occurrence:** Once per Victim Segment
- **Mandatory:** Optional

**Edits**

| Error | Rule |
|---|---|
| 404 | (Type of Officer Activity/Circumstance) The referenced data element must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 454 | DE 25A (Type of Officer Activity/Circumstance), DE 25B (Officer Assignment Type), DE 26 (Age of Victim), DE 27 (Sex of Victim), and DE 28 (Race of Victim) must be entered when DE 25 (Type of Victim) is L = Law Enforcement Officer. |
| 483 | DE 25A (Type of Officer Activity/Circumstance), DE 25B (Officer Assignment Type), DE 25C (Officer–ORI Other Jurisdiction), may only be entered when DE 25 (Type of Victim) is L = Law Enforcement Officer. |

**Data values**

| Code | Meaning |
|---|---|
| 01 | Responding to Disturbance Call (Family Quarrels, Person with Firearm, Etc.) |
| 02 | Burglaries in Progress or Pursuing Burglary Suspects |
| 03 | Robberies in Progress or Pursuing Robbery Suspects |
| 04 | Attempting Other Arrests |
| 05 | Civil Disorder (Riot, Mass Disobedience) |
| 06 | Handling, Transporting, Custody of Prisoners |
| 07 | Investigating Suspicious Persons or Circumstances |
| 08 | Ambush–No Warning |
| 09 | Handling Persons with Mental Illness |
| 10 | Traffic Pursuits and Stops |
| 11 | All Other |

## DE 25B: Officer Assignment Type
Reports the victim officer's type of assignment when the LEOKA offense occurred.

- **Group:** A
- **Format:** 1-Character Alphabetic
- **Position:** 132 (Victim Segment)
- **Occurrence:** Once per Victim Segment
- **Mandatory:** Optional

**Edits**

| Error | Rule |
|---|---|
| 404 | (Officer Assignment Type) The referenced data element must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 454 | DE 25A (Type of Officer Activity/Circumstance), DE 25B (Officer Assignment Type), DE 26 (Age of Victim), DE 27 (Sex of Victim), and DE 28 (Race of Victim) must be entered when DE 25 (Type of Victim) is L = Law Enforcement Officer. |
| 483 | DE 25A (Type of Officer Activity/Circumstance), DE 25B (Officer Assignment Type), DE 25C (Officer–ORI Other Jurisdiction), may only be entered when DE 25 (Type of Victim) is L = Law Enforcement Officer. |

**Data values**

| Code | Meaning | Group |
|---|---|---|
| F | Two-Officer Vehicle | For Uniformed Law Enforcement Officers |
| G | One-Officer Vehicle (Alone) | For Uniformed Law Enforcement Officers |
| H | One-Officer Vehicle (Assisted) | For Uniformed Law Enforcement Officers |
| I | Detective or Special Assignment (Alone) | For Non-Uniformed Officers |
| J | Detective or Special Assignment (Assisted) | For Non-Uniformed Officers |
| K | Other (Alone) | For Law Enforcement Officers Serving in Other Capacities (Foot patrol, Off duty, etc.) |
| L | Other (Assisted) | For Law Enforcement Officers Serving in Other Capacities (Foot patrol, Off duty, etc.) |

Note: The term "assisted" refers only to law enforcement assistance.

## DE 25C: Officer-ORI Other Jurisdiction
Reports the ORI of the law enforcement officer's agency when an officer from another jurisdiction is killed or assaulted in the line of duty in the reporting agency's jurisdiction. No entry is required when an officer is killed or assaulted in his/her own jurisdiction.

- **Group:** A
- **Format:** 9-Character Alphanumeric
- **Position:** 133-141 (Victim Segment)
- **Occurrence:** Once per Victim Segment
- **Mandatory:** Optional

**Edits**

| Error | Rule |
|---|---|
| 952 | (Officer–ORI Other Jurisdiction) Must be a valid nine-character NCIC ORI. |
| 483 | (Officer–ORI Other Jurisdiction) DE 25A (Type of Officer Activity/Circumstance), DE 25B (Officer Assignment Type), DE 25C (Officer–ORI Other Jurisdiction), may only be entered when DE 25 (Type of Victim) is L = Law Enforcement Officer. |

**Data values**

| Code | Meaning |
|---|---|
| A-Z | Capital letters only |
| 0-9 | Digits |

## DE 26: Age of Victim
Indicates the age of an individual victim when the reported crime occurred. The value can be an exact age, a range of years, or unknown.

- **Group:** A
- **Format:** 4-Character Alphanumeric
- **Position:** 72-75 (Victim Segment)
- **Occurrence:** Once per Victim Segment
- **Mandatory:** Conditional. Mandatory when DE 25 (Type of Victim) is I = Individual or L = Law Enforcement Officer.

**Edits**

| Error | Rule |
|---|---|
| 404 | (Age of Victim) The referenced data element must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 408 | (Age of Victim) contains data but is not left-justified. A single two-character age must be in positions 1 and 2 of the field. |
| 409 | (Age of Victim) contains more than two characters indicating a possible age-range was being attempted. If so, the field must contain numeric entry of four digits. |
| 410 | (Age of Victim) was entered as an age-range. Accordingly, the first age component must be less than the second age. |
| 422 | (Age of Victim) was entered as an age-range. Therefore, the first age component cannot be 00 = Unknown. |
| 450 | (Age of Victim) cannot be less than 13 years old when DE 35 (Relationship of Victim to Offender) contains a relationship of SE = Spouse. |
| 452 | (Age of Victim) must be 17 or greater and less than or equal to 98 or 00 = Unknown, when DE 25 (Type of Victim) is L = Law Enforcement Officer. (DE 26 must be >=17 & <=98 or DE 26 = 00) |
| 453 | (Age of Victim) The data element associated with this error must be present when DE 25 (Type of Victim) is I = Individual. |
| 454 | DE 25A (Type of Officer Activity/Circumstance), DE 25B (Officer Assignment Type), DE 26 (Age of Victim), DE 27 (Sex of Victim), and DE 28 (Race of Victim) must be entered when DE 25 (Type of Victim) is L = Law Enforcement Officer. |
| 458 | The Data Element associated with this error cannot be entered when DE 25 (Type of Victim) is not I = Individual or L = Law Enforcement Officer. |
| 481 | DE 26 (Age of Victim) should be under 18 when DE 24 (Victim Connected to UCR Offense Code) is 36B = Statutory Rape. |

**Data values**

| Code | Meaning |
|---|---|
| NN | Under 24 Hours |
| NB | 1-6 Days Old |
| BB | 7-364 Days Old |
| 01-98 | Years Old |
| 99 | Over 98 Years Old |
| 00 | Unknown |

**Age entry formats**

| Entry | Positions used | Rule |
|---|---|---|
| Exact age | 72-73 | Use only record positions 72 and 73 (leave positions 74 and 75 blank). |
| Age range | 72-73 and 74-75 | Enter the beginning age in the range in positions 72 and 73 and the ending age in the range in positions 74 and 75. Any combination of years is valid for an age range. The younger age must be listed first in the range. For example, "2530" is a valid age range. |
| Stored value for an age range | n/a | When populated with an age range (i.e., 16 through 19), the system stores the average age, decimal value truncated. For example, when the age range is 16 through 19, the average is 17.5 years old and is stored as 17 years. |

## DE 27: Sex of Victim
Indicates the sex of an individual victim.

- **Group:** A
- **Format:** 1-Character Alphabetic
- **Position:** 76 (Victim Segment)
- **Occurrence:** Once per Victim Segment
- **Mandatory:** Conditional. Mandatory when DE 25 (Type of Victim) is I = Individual or L = Law Enforcement Officer.

**Edits**

| Error | Rule |
|---|---|
| 404 | (Sex of Victim) The referenced data element must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 453 | (Sex of Victim) The data element associated with this error must be present when DE 25 (Type of Victim) is I = Individual. |
| 454 | (Sex of Victim) DE 25A (Type of Officer Activity/Circumstance), DE 25B (Officer Assignment Type), DE 26 (Age of Victim), DE 27 (Sex of Victim), and DE 28 (Race of Victim) must be entered when DE 25 (Type of Victim) is L = Law Enforcement Officer. |
| 458 | (Sex of Victim) The data element associated with this error cannot be entered when DE 25 (Type of Victim) is not I = Individual or L = Law Enforcement Officer. |
| 469 | (Sex of Victim) DE 27 (Sex of Victim) must be M = Male or F = Female to be connected to offense codes of 11A = Rape and 36B = Statutory Rape. |

**Data values**

| Code | Meaning |
|---|---|
| F | Female |
| M | Male |
| U | Unknown |

## DE 28: Race of Victim
Indicates the race of an individual victim.

- **Group:** A
- **Format:** 1-Character Alphabetic
- **Position:** 77 (Victim Segment)
- **Occurrence:** Once per Victim Segment
- **Mandatory:** Conditional. Mandatory when DE 25 (Type of Victim) is I = Individual or L = Law Enforcement Officer.

**Edits**

| Error | Rule |
|---|---|
| 404 | (Race of Victim) The referenced data element must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 453 | (Race of Victim) The data element associated with this error must be present when DE 25 (Type of Victim) is I = Individual. |
| 454 | DE 25A (Type of Officer Activity/Circumstance), DE 25B (Officer Assignment Type), DE 26 (Age of Victim), DE 27 (Sex of Victim), and DE 28 (Race of Victim) must be entered when DE 25 (Type of Victim) is L = Law Enforcement Officer. |
| 458 | (Race of Victim) The data element associated with this error cannot be entered when DE 25 (Type of Victim) is not I = Individual or L = Law Enforcement Officer. |

**Data values**

| Code | Meaning |
|---|---|
| W | White |
| B | Black or African American |
| I | American Indian or Alaska Native |
| A | Asian |
| P | Native Hawaiian or Other Pacific Islander |
| U | Unknown |

## DE 29: Ethnicity of Victim
Indicates the ethnicity of an individual victim when DE 25 (Type of Victim) is I = Individual or L = Law Enforcement Officer. This is an optional data element; the victim's ethnicity is reported at the discretion of the reporting agency.

- **Group:** A
- **Format:** 1-Character Alphabetic
- **Position:** 78 (Victim Segment)
- **Occurrence:** Once per Victim Segment
- **Mandatory:** Optional

**Edits**

| Error | Rule |
|---|---|
| 404 | (Ethnicity of Victim) The referenced data element must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 458 | (Ethnicity of Victim) The data element associated with this error cannot be entered when DE 25 (Type of Victim) is not I = Individual or L = Law Enforcement Officer |

**Data values**

| Code | Meaning |
|---|---|
| H | Hispanic or Latino |
| N | Not Hispanic or Latino |
| U | Unknown |

## DE 30: Resident Status of Victim
Indicates if the victim was a resident in the reporting agency's jurisdiction at the time of the incident.

- **Group:** A
- **Format:** 1-Character Alphabetic
- **Position:** 79 (Victim Segment)
- **Occurrence:** Once per Victim Segment
- **Mandatory:** Optional

**Edits**

| Error | Rule |
|---|---|
| 404 | (Resident Status of Victim) The referenced data element must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 458 | (Resident Status of Victim) The Data Element associated with this error cannot be entered when DE 25 (Type of Victim) is not I = Individual or L = Law Enforcement Officer. |

**Data values**

| Code | Meaning |
|---|---|
| N | Nonresident |
| R | Resident |
| U | Unknown |

## DE 31: Aggravated Assault/Homicide Circumstances
Describes the circumstances of either an aggravated assault or a homicide.

- **Group:** A
- **Format:** 2-Character Numeric
- **Position:** 80-81 Circumstance 1; 82-83 Circumstance 2 (Victim Segment)
- **Occurrence:** 2 times per Victim Segment
- **Mandatory:** Conditional. Mandatory when DE 24 (Victim Connected to UCR Offense Code) is 09A = Murder and Nonnegligent Manslaughter, 09B = Negligent Manslaughter, 09C = Justifiable Homicide, or 13A = Aggravated Assault.

**Edits**

| Error | Rule |
|---|---|
| 401 | (Aggravated Assault/Homicide Circumstances) The referenced data element in an incident must contain data when the referenced data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 402 | Must contain numeric entry with zero left-fill. |
| 404 | (Aggravated Assault/Homicide Circumstances) The referenced data element must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 406 | (Aggravated Assault/Homicide Circumstances) The referenced data element in error is one that contains multiple data values. When more than one code is entered, none can be duplicate codes. |
| 419 | (Aggravated Assault/Homicide Circumstances) may only be entered when one or more of the offenses in DE 24 (Victim Connected to UCR Offense Code) are:<br>09A = Murder and Nonnegligent Manslaughter<br>09B = Negligent Manslaughter<br>09C = Justifiable Homicide<br>13A = Aggravated Assault |
| 456 | (Aggravated Assault/Homicide Circumstances) was entered with two entries, but was rejected for one of the following reasons:<br>1) 10 = Unknown Circumstances is mutually exclusive with any other value.<br>2) Multiple values from more than one category were entered.<br>3) Values from the category 09B = Negligent Manslaughter are mutually exclusive with any other value.<br>4) Values from the category 09C = Justifiable Homicide are mutually exclusive with any other value. |
| 462 | (Aggravated Assault/Homicide Circumstances) may only have codes of 01 through 06 and 08 through 10 when DE 24 (Victim Connected To UCR Offense) is 13A = Aggravated Assault. All other codes, including 07 = Mercy Killing, are not valid because they do not relate to an Aggravated Assault. |
| 463 | (Aggravated Assault/Homicide Circumstances) When a Justifiable Homicide is reported, DE 31 (Aggravated Assault/Homicide Circumstances) may only have codes of 20 = Criminal Killed by Private Citizen or 21 = Criminal Killed by Police Officer. In this case, a code other than the two mentioned was entered. |
| 477 | (Aggravated Assault/Homicide Circumstances) A victim segment was submitted with DE 24 (Victim Connected to UCR Offense Code) having an offense that does not have a permitted code for DE 31 (Aggravated Assault/Homicide Circumstances). |

**Data values**

| Code | Meaning | Applies to |
|---|---|---|
| 01 | Argument | 13A = Aggravated Assault; 09A = Murder and Nonnegligent Manslaughter (enter up to two) |
| 02 | Assault on Law Enforcement Officer | 13A = Aggravated Assault; 09A = Murder and Nonnegligent Manslaughter (enter up to two) |
| 03 | Drug Dealing | 13A = Aggravated Assault; 09A = Murder and Nonnegligent Manslaughter (enter up to two) |
| 04 | Gangland (Organized Crime Involvement) | 13A = Aggravated Assault; 09A = Murder and Nonnegligent Manslaughter (enter up to two) |
| 05 | Juvenile Gang | 13A = Aggravated Assault; 09A = Murder and Nonnegligent Manslaughter (enter up to two) |
| 06 | Domestic Violence | 13A = Aggravated Assault; 09A = Murder and Nonnegligent Manslaughter (enter up to two) |
| 07 | Mercy Killing (Not applicable to Aggravated Assault) | 13A = Aggravated Assault; 09A = Murder and Nonnegligent Manslaughter (enter up to two) |
| 08 | Other Felony Involved | 13A = Aggravated Assault; 09A = Murder and Nonnegligent Manslaughter (enter up to two) |
| 09 | Other Circumstances | 13A = Aggravated Assault; 09A = Murder and Nonnegligent Manslaughter (enter up to two) |
| 10 | Unknown Circumstances | 13A = Aggravated Assault; 09A = Murder and Nonnegligent Manslaughter (enter up to two) |
| 30 | Child Playing With Weapon | 09B = Negligent Manslaughter (enter only one) |
| 31 | Gun-Cleaning Accident | 09B = Negligent Manslaughter (enter only one) |
| 32 | Hunting Accident | 09B = Negligent Manslaughter (enter only one) |
| 33 | Other Negligent Weapon Handling | 09B = Negligent Manslaughter (enter only one) |
| 34 | Other Negligent Killing | 09B = Negligent Manslaughter (enter only one) |
| 20 | Criminal Killed by Private Citizen | 09C = Justifiable Homicide (enter only one) |
| 21 | Criminal Killed by Police Officer | 09C = Justifiable Homicide (enter only one) |

**Circumstance codes by offense**

| Offense in DE 24 | Permitted DE 31 codes | How many | Source of rule |
|---|---|---|---|
| 13A = Aggravated Assault | 01 through 06 and 08 through 10 (07 = Mercy Killing is not applicable to Aggravated Assault) | Enter up to two | Data values list; edit 462 |
| 09A = Murder and Nonnegligent Manslaughter | 01 through 10 | Enter up to two | Data values list |
| 09B = Negligent Manslaughter | 30 through 34 | Enter only one | Data values list; edit 456 |
| 09C = Justifiable Homicide | 20 or 21 | Enter only one | Data values list; edits 456 and 463 |

## DE 32: Additional Justifiable Homicide Circumstances
Describes the circumstances of a justifiable homicide. When more than one data value applies, enter the one that is most descriptive.

- **Group:** A
- **Format:** 1-Character Alphabetic
- **Position:** 84 (Victim Segment)
- **Occurrence:** Once per Victim Segment
- **Mandatory:** Conditional. Mandatory when DE 24 (Victim Connected to UCR Offense Code) is 09C = Justifiable Homicide.

**Edits**

| Error | Rule |
|---|---|
| 404 | (Additional Justifiable Homicide Circumstances) The referenced data element must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 455 | DE 31 (Aggravated Assault/Homicide Circumstances) contains: 20 = Criminal Killed by Private Citizen or 21 = Criminal Killed by Police Officer, but DE 32 (Additional Justifiable Homicide Circumstances) was not entered. |
| 457 | (Additional Justifiable Homicide Circumstances) was entered, but DE 31 (Aggravated Assault/Homicide Circumstances) does not reflect a justifiable homicide circumstance. |

**Data values**

| Code | Meaning |
|---|---|
| A | Criminal Attacked Police Officer and That Officer Killed Criminal |
| B | Criminal Attacked Police Officer and Criminal Killed by Another Police Officer |
| C | Criminal Attacked a Civilian |
| D | Criminal Attempted Flight from a Crime |
| E | Criminal Killed in Commission of a Crime |
| F | Criminal Resisted Arrest |
| G | Unable to Determine/Not Enough Information |

## DE 33: Type Injury
Describes the type of bodily injury sustained by the victim.

- **Group:** A
- **Format:** 1-Character Alphabetic
- **Position:** 85 Injury 1; 86 Injury 2; 87 Injury 3; 88 Injury 4; 89 Injury 5 (Victim Segment)
- **Occurrence:** 5 times per Victim Segment
- **Mandatory:** Conditional. Mandatory when DE 24 (Victim Connected to UCR Offense Code) is one of the offenses in the "Offenses that require Type Injury" table below. For the offense of Robbery, DE 33 (Type Injury) is only mandatory when DE 25 (Type of Victim) is I = Individual or L = Law Enforcement.

**Edits**

| Error | Rule |
|---|---|
| 401 | (Type Injury) The referenced data element in an Incident must contain data when the referenced data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 404 | (Type Injury) The referenced data element must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 406 | (Type Injury) The referenced data element in error is one that contains multiple data values. When more than one code is entered, none can be duplicate codes. |
| 407 | (Type Injury) Can have multiple data values and was entered with multiple values. However, the entry shown between the brackets in [value] above cannot be entered with any other data value. <!-- VERIFY: the edit text uses the placeholder "[value]" and does not name which Type Injury code cannot be combined with others, source lines 5103-5105 --> |
| 419 | DE 33 (Type Injury) may only be entered when one or more of the offenses in DE 24 (Victim Connected to UCR Offense Code) are:<br>100 = Kidnapping/Abduction<br>09A = Murder and Nonnegligent Manslaughter<br>09B = Negligent Manslaughter<br>09C = Justifiable Homicide<br>11A = Rape<br>11B = Sodomy<br>11C = Sexual Assault With An Object<br>11D = Criminal Sexual Contact<br>120 = Robbery<br>13A = Aggravated Assault<br>13B = Simple Assault<br>210 = Extortion/Blackmail<br>64A = Human Trafficking, Commercial Sex Acts<br>64B = Human Trafficking, Involuntary Servitude |
| 458 | (Type Injury) The data element associated with this error cannot be entered when DE 25 (Type of Victim) is not I = Individual or L = Law Enforcement Officer. |
| 479 | (Type Injury) A Simple Assault (13B) was the only crime against person offense committed against a victim, but the victim had major injuries/trauma entered for DE 33 (Type Injury). Either the offense should have been classified as an 13A = Aggravated Assault or the victim's injury should not have been entered as major. |

**Data values**

| Code | Meaning |
|---|---|
| N | None |
| B | Apparent Broken Bones |
| G | Gunshot Wound |
| I | Possible Internal Injury |
| L | Severe Laceration |
| M | Apparent Minor Injury |
| O | Other Major Injury |
| T | Loss of Teeth |
| U | Unconsciousness |

**Offenses that require Type Injury**

The same 14 offenses appear in the mandatory condition and in edit 419 (the only offenses for which DE 33 may be entered).

| Offense code | Offense |
|---|---|
| 100 | Kidnapping/Abduction |
| 09A | Murder and Nonnegligent Manslaughter |
| 09B | Negligent Manslaughter |
| 09C | Justifiable Homicide |
| 11A | Rape |
| 11B | Sodomy |
| 11C | Sexual Assault With An Object |
| 11D | Criminal Sexual Contact |
| 120 | Robbery (mandatory only when DE 25 is I = Individual or L = Law Enforcement) |
| 13A | Aggravated Assault |
| 13B | Simple Assault |
| 210 | Extortion/Blackmail |
| 64A | Human Trafficking, Commercial Sex Acts |
| 64B | Human Trafficking, Involuntary Servitude |

## DE 34: Offender Number to be Related
Used to enter the Offender Sequence Number (found in DE 36) of each offender to be identified in DE 35 (Relationship of Victim to Offender). Enter 00 = Unknown Offender when DE 36 (Offender Sequence Number) is 00 = Unknown Offender.

- **Group:** A
- **Format:** 2-Character Numeric
- **Position:** 90-91 Offender Number 1; 94-95 Offender Number 2; 98-99 Offender Number 3; 102-103 Offender Number 4; 106-107 Offender Number 5; 110-111 Offender Number 6; 114-115 Offender Number 7; 118-119 Offender Number 8; 122-123 Offender Number 9; 126-127 Offender Number 10 (Victim Segment)
- **Occurrence:** 10 times per Victim Segment
- **Mandatory:** Conditional. Mandatory when one of the offenses entered in DE 24 (Victim Connected to UCR Offense Code) is a Crime Against Person or a Crime Against Property (in case of Robbery), when DE 25 (Type of Victim) is I = Individual or L = Law Enforcement. Reporting the relationship of victim to offender for Crime Against Property offenses is optional for victims of I = Individual, other than 120 = Robbery.

**Edits**

| Error | Rule |
|---|---|
| 070 | DE 34 (Offender Number to be Related) has a value that does not have a corresponding Offender Segment. For example, if the field value shown in DE 34 is 15, an Offender Segment does not exist with a value of 15 in DE 36 (Offender Sequence Number). |
| 401 | (Offender Number to be Related) The referenced data element in an Incident must contain data when the referenced data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 402 | Must contain numeric entry with zero left-fill. |
| 406 | (Offender Number to be Related) The referenced data element in error is one that contains multiple data values. When more than one code is entered, none can be duplicate codes. |
| 458 | (Offender Number to be Related) The data element associated with this error cannot be entered when DE 25 (Type of Victim) is not I = Individual or L = Law Enforcement Officer. |
| 471 | (Offender Number to be Related) has relationships of VO = Victim Was Offender that point to multiple offenders, which is an impossible situation. A single victim cannot be two offenders. |

**Data values**

| Code | Meaning |
|---|---|
| 00 | Unknown Offender |
| 01-99 | Valid range (the source gives the range only) |

## DE 35: Relationship of Victim to Offender
Used, along with DE 34 (Offender Number to be Related), to report the relationship of the victim to the offender(s) who perpetrated a Crime Against Person or a Crime Against Property against the victim. When more than 10 offenders are identified in DE 36 (Offender Sequence Number), enter the relationship of the 10 most closely related to the victim (for example, when one of the offenders is the brother of the victim and the other 15 offenders were acquaintances of the victim, enter the information for the brother and 9 of the offenders who were acquaintances). Leave this data element blank when DE 36 (Offender Sequence Number) is 00 = Unknown Offender.

- **Group:** A
- **Format:** 2-Character Alphabetic
- **Position:** 92-93 Relationship 1; 96-97 Relationship 2; 100-101 Relationship 3; 104-105 Relationship 4; 108-109 Relationship 5; 112-113 Relationship 6; 116-117 Relationship 7; 120-121 Relationship 8; 124-125 Relationship 9; 128-129 Relationship 10 (Victim Segment)
- **Occurrence:** 10 times per Victim Segment
- **Mandatory:** Conditional. This data element must be relaxed to accept all other Crime Against Property offenses, other than robbery, when DE 36 (Offender Sequence Number) is other than 00 = Unknown Offender.

**Edits**

| Error | Rule |
|---|---|
| 404 | (Relationship of Victim to Offender) The referenced data element must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 460 | (Relationship of Victim to Offender) Corresponding DE 35 (Relationship of Victim to Offender) data must be entered when DE 34 (Offender Number to be Related) is entered with a value greater than 00. |
| 468 | (Relationship of Victim to Offender) cannot be entered when DE 34 (Offender Number to be Related) is zero. Zero means that the number of offenders is unknown; therefore, the relationship cannot be entered. |
| 470 | (Relationship of Victim to Offender) has a relationship of VO = Victim Was Offender. When this code is entered, a minimum of two victim and two offender segments must be submitted. In this case, only one victim and/or one offender segment was submitted. The entry of VO on one or more of the victims indicates situations such as brawls and domestic disputes. In most cases, each victim is also the offender; therefore, every victim record would contain a VO code. |
| 471 | (Relationship of Victim to Offender) has relationships of VO = Victim Was Offender that point to multiple offenders, which is an impossible situation. A single victim cannot be two offenders. |
| 472 | (Relationship of Victim to Offender) If DE 37 (Age of Offender) is U = Unknown, DE 38 (Sex of Offender) is U = Unknown, and DE 39 (Race of Offender) is U = Unknown, then DE 35 (Relationship of Victim to Offender) must be RU = Relationship Unknown. <!-- VERIFY: the source writes "Data Element 37 (Age of Offender) is U = Unknown" although the DE 37 data values list the unknown age as 00 = Unknown, source line 5274 --> |
| 474 | (Relationship of Victim to Offender) Segment Level 4 (Victim Segment) cannot be submitted multiple times with VO = Victim Was Offender in DE 35 (Relationship of Victim to Offender) when DE 34 (Offender Number to be Related) contains the same data value (indicating the same offender). |
| 476 | (Relationship of Victim to Offender) An offender can only have one spousal relationship. In this instance, two or more victims have a relationship of SE = Spouse to the same offender. |

**Data values**

| Code | Meaning |
|---|---|
| SE | Victim Was Spouse |
| CS | Victim Was Common-Law Spouse |
| PA | Victim Was Parent |
| SB | Victim Was Sibling |
| CH | Victim Was Child |
| GP | Victim Was Grandparent |
| GC | Victim Was Grandchild |
| IL | Victim Was In-law |
| SP | Victim Was Step-parent |
| SC | Victim Was Step-child |
| SS | Victim Was Step-sibling |
| OF | Victim Was Other Family Member |
| CO | Cohabitant (non-intimate relationship) |
| FP | Victim was Foster Parent |
| FC | Victim was Foster Child |
| AQ | Victim Was Acquaintance |
| FR | Victim Was Friend |
| NE | Victim Was Neighbor |
| BE | Victim Was Babysitter the Baby/Child in the Care of a Babysitter <!-- VERIFY: meaning reads as garbled in the source ("Victim Was Babysitter the Baby/Child in the Care of a Babysitter"); transcribed as printed, source line 5313 --> |
| BG | Victim Was Boyfriend/Girlfriend |
| CF | Victim Was Child of Boyfriend/Girlfriend |
| XR | Victim Was Ex-Relationship (Ex-boyfriend/ex-girlfriend) |
| XS | Victim Was Ex-Spouse |
| EE | Victim Was Employee |
| ER | Victim Was Employer |
| OK | Victim Was Otherwise Known |
| RU | Relationship Unknown |
| ST | Victim Was Stranger |
| VO | Victim Was Offender |

## Offender Segment (3.3.6)
The Offender Segment describes the offenders in the incident (e.g., their age, sex, race, and ethnicity).

- An Offender Segment should be submitted for each of the offenders (up to 99) involved in the incident.
- There must be at least one Offender Segment in each incident report.
- When nothing is known about the offender, 00 = Unknown Offender must be entered in DE 36 (Offender Sequence Number) and DE 37 through 39 should be left blank. For example, when a corpse is found in a ditch and there were no eyewitnesses or other information that would provide data about possible offenders, 00 = Unknown Offender should be entered.
- However, when witnesses report five offenders were running from the scene, and their age, sex, or race are not known, five Offender Segments should be submitted indicating the appropriate data elements are unknown.
- In addition to the data elements below, the Offender Segment also contains the Header Data Elements identified in Section 3.3.1, as well as DE 1 (ORI) and DE 2 (Incident Number) included in the Administrative Segment, Section 3.3.2.

## DE 36: Offender Sequence Number
Assigns a sequence number from 01-99 for each offender in an incident.

- **Group:** A
- **Format:** 2-Character Numeric
- **Position:** 38-39 (Offender Segment)
- **Occurrence:** Once per Offender Segment
- **Mandatory:** Yes

**Edits**

| Error | Rule |
|---|---|
| 501 | (Offender Sequence Number) The referenced data element in an incident must contain data when the referenced data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 502 | DE 36 (Offender Sequence Number) must contain numeric entry (00 through 99) with zero left-fill. |
| 555 | (Offender Sequence Number) When multiple Offender Segments are submitted, none can contain a 00 = Unknown value because the presence of 00 indicates that the number of offenders is unknown. In this case, multiple offenders were submitted, but one of the segments contains the 00 = Unknown value. |
| 557 | (Offender Sequence Number) contains 00 indicating that nothing is known about the offender(s) regarding number and any identifying information. To exceptionally clear the incident, the value cannot be 00. The incident was submitted with DE 4 (Cleared Exceptionally) having a value of A through E. |
| 559 | (Offender Sequence Number) The incident was submitted with DE 6 (UCR Offense Code) value of 09C = Justifiable Homicide or 360 = Failure to Register as a Sex Offender\*, but unknown information was submitted for all the offender(s). At least one of the offenders must have known information for age, sex, and race.<br>\*Denotes offenses for federal and tribal LEA reporting only |

**Data values**

| Code | Meaning |
|---|---|
| 00 | Unknown Offender |
| 01-99 | Valid range (the source gives the range only) |

## DE 37: Age of Offender
Indicates the age of the offender. The value can be an exact age, a range of years, or unknown.

- **Group:** A
- **Format:** 4-Character Numeric
- **Position:** 40-43 (Offender Segment)
- **Occurrence:** Once per Offender Segment
- **Mandatory:** Conditional (no condition is stated in the element description; per the Offender Segment overview, DE 37 through 39 are left blank when DE 36 is 00 = Unknown Offender)

**Edits**

| Error | Rule |
|---|---|
| 501 | (Age of Offender) The referenced data element in an Incident must contain data when the referenced data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 508 | (Age of Offender) contains data but is not left-justified. A single two-character age must be in positions 1 through 2 of the field. |
| 509 | (Age of Offender) contains more than two characters indicating a possible age-range is being attempted. If so, the field must contain a numeric entry of four digits. |
| 510 | (Age of Offender) was entered as an age-range. Accordingly, the first age component must be less than the second age. |
| 522 | (Age of Offender) was entered as an age-range. Therefore, the first age component cannot be 00 = Unknown. |
| 550 | (Age of Offender) cannot be less than 13 years old when DE 35 (Relationship of Victim to Offender) contains a relationship of SE = Spouse. |
| 552 | (Age of Offender) DE 38 (Sex of Offender), and DE 39 (Race of Offender) cannot be entered when DE 36 (Offender Sequence Number) is 00 = Unknown. |
| 554 | (Age of Offender) has a relationship that is inconsistent with the offender's age. The age of the victim, and/or offender, must reflect the implied relationship. For example, if the relationship of the victim to offender is PA = Parent, then the victim's age must be greater than the offender's age. The following relationships must be consistent with the victim's age in relation to the offender's age (Relationship: Victim's Age Is):<br>CH = Victim was Child: Younger<br>PA = Victim was Parent: Older<br>FC = Victim was Foster Child: younger<br>FP = Victim was Foster Parent: Older<br>GP = Victim was Grandparent: Older<br>GC = Victim was Grandchild: Younger |
| 556 | (Age of Offender) must contain numeric entry of 00 through 99. |
| 558 | (Offender Segment) None of the Offender Segments contain all known values for age, sex, and race. When an incident is cleared exceptionally (DE 4 contains an A through E), one offender must have all known values for age, sex and race. |

**Data values**

| Code | Meaning |
|---|---|
| 01-98 | Years Old |
| 99 | Over 98 Years Old |
| 00 | Unknown |

**Age entry formats**

| Entry | Positions used | Rule |
|---|---|---|
| Exact age | 40-41 | Use only record positions 40 and 41 (leave positions 42 and 43 blank). |
| Age range | 40-41 and 42-43 | Enter the beginning age in the range in positions 40 and 41 and the ending age in the range in positions 42 and 43. Any combination of years is valid for an age range. The younger age must be listed first in the range. For example, "2530" is a valid age range. |
| Stored value for an age range | n/a | When populated with an age range (i.e., 16 through 19), the system stores the average age, decimal value truncated. For example, when the age range is 16 through 19, the average is 17.5 years old and is stored as 17 years. |

**Relationship and age consistency (edit 554)**

| Relationship (DE 35) | Victim's age is |
|---|---|
| CH = Victim was Child | Younger |
| PA = Victim was Parent | Older |
| FC = Victim was Foster Child | Younger |
| FP = Victim was Foster Parent | Older |
| GP = Victim was Grandparent | Older |
| GC = Victim was Grandchild | Younger |

## DE 38: Sex of Offender
Identifies the sex of the offender.

- **Group:** A
- **Format:** 1-Character Alphabetic
- **Position:** 44 (Offender Segment)
- **Occurrence:** Once per Offender Segment
- **Mandatory:** Conditional (no condition is stated in the element description; per the Offender Segment overview, DE 37 through 39 are left blank when DE 36 is 00 = Unknown Offender)

**Edits**

| Error | Rule |
|---|---|
| 501 | (Sex of Offender) The referenced data element in an incident must contain data when the referenced data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 504 | (Sex of Offender) The referenced data element must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 552 | (Sex of Offender) DE 38 and DE 39 (Race of Offender) cannot be entered when DE 36 (Offender Sequence Number) is 00 = Unknown. |
| 558 | (Offender Segment) None of the Offender Segments contain all known values for age, sex, and race. When an incident is cleared exceptionally (DE 4 contains an A through E) one offender must have all known values for age, sex and race. |

**Data values**

| Code | Meaning |
|---|---|
| F | Female |
| M | Male |
| U | Unknown |

## DE 39: Race of Offender
Identifies the race of the offender.

- **Group:** A
- **Format:** 1-Character Alphabetic
- **Position:** 45 (Offender Segment)
- **Occurrence:** Once per Offender Segment
- **Mandatory:** Conditional (no condition is stated in the element description; per the Offender Segment overview, DE 37 through 39 are left blank when DE 36 is 00 = Unknown Offender)

**Edits**

| Error | Rule |
|---|---|
| 501 | (Race of Offender) The referenced data element in an incident must contain data when the referenced data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 504 | (Race of Offender) The referenced data element must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 552 | DE 38 (Sex of Offender), and DE 39 (Race of Offender) cannot be entered when DE 36 (Offender Sequence Number) is 00 = Unknown. |
| 558 | (Offender Segment) None of the Offender Segments contain all known values for age, sex, and race. When an Incident is cleared exceptionally (DE 4 contains an A through E) one offender must have all known values for age, sex and race. |

**Data values**

| Code | Meaning |
|---|---|
| W | White |
| B | Black or African American |
| I | American Indian or Alaska Native |
| A | Asian |
| P | Native Hawaiian or Other Pacific Islander |
| U | Unknown |

## DE 39A: Ethnicity of Offender
Identifies the ethnicity of the offender.

- **Group:** A
- **Format:** 1-Character Alphabetic
- **Position:** 46 (Offender Segment)
- **Occurrence:** Once per Offender Segment
- **Mandatory:** Optional

**Edits**

| Error | Rule |
|---|---|
| 504 | (Ethnicity of Offender) The referenced data element must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 552 | (Ethnicity of Offender) DE 38 (Sex of Offender) and DE 39 (Race of Offender) cannot be entered when DE 36 (Offender Sequence Number) is 00 = Unknown. |

**Data values**

| Code | Meaning |
|---|---|
| H | Hispanic or Latino |
| N | Not Hispanic or Latino |
| U | Unknown |

## Arrestee Segment and Group B Arrest Report Segment (3.3.7)
The Arrestee Segment and Group B Arrest Report Segment report the apprehension of the persons who committed crimes (up to 99) reported for Group A and Group B offenses, describe the arrestee (e.g., age, sex, race, and ethnicity), and indicate the circumstances of the arrest.

- One Arrestee Segment is submitted for each person arrested for committing offenses in an incident that involves at least one Group A offense. Therefore, both Group A and Group B offenses can be submitted in DE 45 (UCR Arrest Offense Code).
- One Group B Arrest Report Segment is submitted for each person arrested for committing a Group B offense.
- When the apprehension of an arrestee results in the submission of an Arrestee Segment for more than one incident within the jurisdiction of the LEA, DE 44 (Multiple Arrestee Segments Indicator) must contain C = Count Arrestee for one of the Arrestee Segments and M = Multiple must be entered for the remaining Arrestee Segments submitted for the incidents.
- In addition to the data elements below, both segments also contain the Header Data Elements identified in Section 3.3.1, as well as DE 1 (ORI) and DE 2 (Incident Number) [for only the Arrestee Segment] included in the Administrative Segment, Section 3.3.2.
- Error Codes 600-699 are used for Arrestee Segment edits. Error Codes 700-799 are used for Group B Arrest Report Segment edits.

**Differences between the two segments**

| Topic | Arrestee Segment | Group B Arrest Report Segment |
|---|---|---|
| Unique identification | DE 1 (ORI), DE 2 (Incident Number), and DE 40 (Arrestee Sequence Number) | DE 1 (ORI), DE 41 (Arrest Transaction Number), and DE 40 (Arrestee Sequence Number); DE 2 (Incident Number) is not used |
| Order of DE 40 and DE 41 | DE 40 (Arrestee Sequence Number) then DE 41 (Arrest Transaction Number) | DE 40 (Arrestee Sequence Number) and DE 41 (Arrest Transaction Number) are reversed |
| Record positions | As noted per data element | The record positions of many of the data elements are different; the differences are noted in the data element descriptions |
| DE 44 (Multiple Arrestee Segments Indicator) | Used | Not used |

## DE 40: Arrestee Sequence Number
Assigns a sequence number from 01-99 to the arrestees in an incident.

- **Group:** A, B
- **Format:** 2-Character Numeric
- **Position:** 38-39 (both Arrestee Segment/Group B Arrest Report Segment)
- **Occurrence:** Once per Arrestee Segment/Group B Arrest Report Segment
- **Mandatory:** Yes

**Edits**

Error Codes 600-699 are used for Arrestee Segment edits. Error Codes 700-799 are used for Group B Arrest Report Segment edits.

| Error | Rule |
|---|---|
| 601, 701 | (Arrestee Sequence Number) The referenced data element in an incident must contain data when the referenced data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 602, 702 | DE 40 (Arrestee Sequence Number) must be numeric entry of 01 to 99 with zero left-fill. |

**Data values**

| Code | Meaning |
|---|---|
| 01-99 | Valid range (the source gives the range only) |

## DE 41: Arrest Transaction Number
Assigns a unique identifier to each arrest report submitted. The arrest transaction number may be the incident number of the incident relating to the arrest (for the Arrestee Segment) or a separate transaction number relating to the arrest.

- **Group:** A, B
- **Format:** 12-Character Alphanumeric
- **Position:** 40-51 (Arrestee Segment); 26-37 (Group B Arrest Report Segment)
- **Occurrence:** Once per Arrestee Segment/Group B Arrest Report Segment
- **Mandatory:** Yes

**Edits**

Error Codes 600-699 are used for Arrestee Segment edits. Error Codes 700-799 are used for Group B Arrest Report Segment edits.

| Error | Rule |
|---|---|
| 601, 701 | (Arrest Transaction Number) The referenced data element in an incident must contain data when the referenced data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 615, 715 | (Arrest Transaction Number) Must be blank right-fill if under 12 characters in length. Cannot have embedded blanks between the first and last characters entered. |
| 616, 716 | (Arrest Transaction Number) Must be left-justified with blank right-fill if under 12 characters in length. |
| 617, 717 | (Arrest Transaction Number) Must contain a valid character combination of the following:<br>A-Z (capital letters only)<br>0-9<br>Hyphen<br>Example: 11-123-SC is valid, but 11+123\*SC is not valid. |

**Data values**

12-character alphanumeric value consisting of:

| Code | Meaning |
|---|---|
| A-Z | Letters (edit 617/717: capital letters only) |
| 0-9 | Digits |
| Hyphen | Hyphen character |

## DE 42: Arrest Date
Records the year, month, and day of the arrest.

- **Group:** A, B
- **Format:** 8-Character Numeric (YYYY/MM/DD) <!-- VERIFY: the Format line shows YYYY/MM/DD with slashes, but the field is 8 characters and the Data Values line says "a valid date in YYYYMMDD format", source lines 5676 and 5734 -->
- **Position:** 52-59 (Arrestee Segment); 40-47 (Group B Arrest Report Segment)
- **Occurrence:** Once per Arrestee Segment/Group B Arrest Report Segment
- **Mandatory:** Yes

**Edits**

Error Codes 600-699 are used for Arrestee Segment edits. Error Codes 700-799 are used for Group B Arrest Report Segment edits.

| Error | Rule |
|---|---|
| 601, 701 | (Arrest Date) The referenced data element in an incident must contain data when the referenced data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 605, 705 | (Arrest Date) Each component of the date must be valid; that is, months must be 01 through 12, days must be 01 through 31, and year must include the century (i.e., 19xx, 20xx). In addition, days cannot exceed maximum for the month (e.g., June cannot have 31 days). The date cannot exceed the current date.<br>The date cannot be later than that entered within the Month of Electronic submission and Year of Electronic submission fields on the data record. For example, if Month of Electronic submission and Year of Electronic submission are 06/1999, the arrest date cannot contain any date 07/01/1999 or later. |
| 665 | (Arrest Date) cannot be earlier than DE 3 (Incident Date/Hour). A person cannot be arrested before the incident occurred.<br>The exception to this rule is when an additional arrest is reported for a pre-NIBRS incident. In this case, Segment Level 6 (Arrestee Segment) will contain I = Incident Report, but the data value in DE 2 (Incident Number) will not match an incident already on file in the national UCR database. The segment will be processed but used only for SRS purposes and will not be included in the agency's NIBRS figures. |
| 720 | Group B Arrest Report (Level 7) submitted with a Segment Action Type of A = Add cannot have DE 42 (Arrest Date) earlier than the Base Date. |
| 797 | (Arrest Date) is missing for a Group B Arrest Report with a Segment Action Type of D = Delete; must be populated with a valid data value and cannot be blank. |
| 798 | (Arrest Date) is missing for a Group B Arrest Report with a Segment Action Type of D = Delete; at least one Group B Arrest Report is on file that matches DE 41 (Arrest Transaction Number) with an Arrest Date outside the 2-year window. |
| 799 | (Arrest Date) is missing for a Group B Arrest Report with a Segment Action Type of D = Delete; multiple Group B Arrest Reports are on file that match DE 41 (Arrest Transaction Number). |

**Data values**

DE 42 (Arrest Date) must be a valid date in YYYYMMDD format:

| Code | Meaning | Component |
|---|---|---|
| 1991-Current | Year | Year (YYYY) |
| 01 | January | Month (MM) |
| 02 | February | Month (MM) |
| 03 | March | Month (MM) |
| 04 | April | Month (MM) |
| 05 | May | Month (MM) |
| 06 | June | Month (MM) |
| 07 | July | Month (MM) |
| 08 | August | Month (MM) |
| 09 | September | Month (MM) |
| 10 | October | Month (MM) |
| 11 | November | Month (MM) |
| 12 | December | Month (MM) |
| 01-31 | Day (depending on the month) | Day of the Month (DD) |

## DE 43: Type of Arrest
Indicates how the offender was arrested.

- **Group:** A, B
- **Format:** 1-Character Alphabetic
- **Position:** 60 (Arrestee Segment); 48 (Group B Arrest Report Segment)
- **Occurrence:** Once per Arrestee Segment/Group B Arrest Report Segment
- **Mandatory:** Yes

**Edits**

Error Codes 600-699 are used for Arrestee Segment edits. Error Codes 700-799 are used for Group B Arrest Report Segment edits.

| Error | Rule |
|---|---|
| 601, 701 | (Type of Arrest) The referenced data element in an incident must contain data when the referenced data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 604, 704 | (Type of Arrest) The referenced data element must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |

**Data values**

| Code | Meaning |
|---|---|
| O | On-View Arrest (apprehension without a warrant or previous incident report) |
| S | Summoned/Cited (not taken into custody) |
| T | Taken Into Custody (based on a warrant and/or previously submitted incident report) |

## DE 44: Multiple Arrestee Segments Indicator
Ensures that an arrestee is counted only once when the arrestee's apprehension causes the reporting agency to submit two or more Arrestee Segments concerning separate Group A Incident Reports. When the arrestee was involved in more than one crime and is arrested, enter C = Count Arrestee in one of the Arrestee Segments and enter M = Multiple in all of the remaining Arrestee Segments. When the arrest does not cause the reporting agency to submit multiple Arrestee Segments for the same arrestee, N = Not Applicable should be entered.

- **Group:** A
- **Format:** 1-Character Alphabetic
- **Position:** 61 (Arrestee Segment)
- **Occurrence:** Once per Arrestee Segment
- **Mandatory:** Yes

**Edits**

| Error | Rule |
|---|---|
| 601 | (Multiple Arrestee Segments Indicator) The referenced data element in an Incident must contain data when the referenced data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 604 | (Multiple Arrestee Segments Indicator) The referenced data element must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |

**Data values**

| Code | Meaning |
|---|---|
| C | Count Arrestee |
| M | Multiple |
| N | Not Applicable |

## DE 45: UCR Arrest Offense Code
Records the 3-character UCR Offense Code of the offense for which the arrestee was apprehended. When the arrestee was apprehended for more than one offense, the reporting agency must determine which offense was the most serious and enter it as the arrest offense. The UCR Arrest Offense Code does not have to match the data value entered in DE 6 (UCR Offense Code).

- **Group:** A, B
- **Format:** 3-Character Alphanumeric
- **Position:** 62-64 (Arrestee Segment); 49-51 (Group B Arrest Report Segment)
- **Occurrence:** Once per Arrestee Segment/Group B Arrest Report Segment
- **Mandatory:** Yes

**Edits**

Error Codes 600-699 are used for Arrestee Segment edits. Error Codes 700-799 are used for Group B Arrest Report Segment edits.

| Error | Rule |
|---|---|
| 601, 701 | (UCR Arrest Offense Code) The referenced data element in an Incident must contain data when the referenced data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 604, 704 | (UCR Arrest Offense Code) The referenced data element must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 650, 750 | (UCR Arrest Offense Code) The following values for DE 45 (UCR Arrest Offense Code) are valid only for use by federal and tribal agencies:<br>26H = Money Laundering<br>101 = Treason<br>103 = Espionage<br>30A = Illegal Entry into the United States<br>30B = False Citizenship<br>30C = Smuggling Aliens<br>30D = Re-entry after Deportation<br>360 = Failure to Register as a Sex Offender<br>49A = Harboring Escapee/Concealing from Arrest<br>49B = Flight to Avoid Prosecution<br>49C = Flight to Avoid Deportation<br>521 = Violation of National Firearm Act of 1934<br>522 = Weapons of Mass Destruction<br>526 = Explosives<br>58A = Import Violations<br>58B = Export Violations<br>61A = Federal Liquor Offenses<br>61B = Federal Tobacco Offenses<br>620 = Wildlife Trafficking<br>90K = Failure to Appear<br>90L = Federal Resource Violations<br>90M = Perjury |
| 670 | (UCR Arrest Offense Code) was entered with 09C = Justifiable Homicide. This is not a valid arrest offense. |
| 760 | (UCR Arrest Offense Code) must contain a Group B Offense Code in DE 45 (UCR Arrest Offense). The offense code submitted is not a Group B offense code. |

**Data values**

Refer to Appendix A: Group A Offenses and Group B Offenses. <!-- VERIFY: cross-reference is printed in the source as "Refer to Appendix A:–Group A Offenses and Group B Offenses", source line 5885 -->

**Arrest offense codes valid only for federal and tribal agencies (edit 650/750)**

| Code | Offense |
|---|---|
| 26H | Money Laundering |
| 101 | Treason |
| 103 | Espionage |
| 30A | Illegal Entry into the United States |
| 30B | False Citizenship |
| 30C | Smuggling Aliens |
| 30D | Re-entry after Deportation |
| 360 | Failure to Register as a Sex Offender |
| 49A | Harboring Escapee/Concealing from Arrest |
| 49B | Flight to Avoid Prosecution |
| 49C | Flight to Avoid Deportation |
| 521 | Violation of National Firearm Act of 1934 |
| 522 | Weapons of Mass Destruction |
| 526 | Explosives |
| 58A | Import Violations |
| 58B | Export Violations |
| 61A | Federal Liquor Offenses |
| 61B | Federal Tobacco Offenses |
| 620 | Wildlife Trafficking |
| 90K | Failure to Appear |
| 90L | Federal Resource Violations |
| 90M | Perjury |

## DE 46: Arrestee Was Armed With
Indicates whether the arrestee was armed with a commonly known weapon at the time of apprehension.

- **Group:** A, B
- **Format:** 2-Character Numeric
- **Position:** 65-66 Weapon 1; 68-69 Weapon 2 (Arrestee Segment); 52-53 Weapon 1; 55-56 Weapon 2 (Group B Arrest Report Segment)
- **Occurrence:** 2 times per Arrestee Segment/Group B Arrest Report Segment
- **Mandatory:** Yes

**Edits**

Error Codes 600-699 are used for Arrestee Segment edits. Error Codes 700-799 are used for Group B Arrest Report Segment edits.

| Error | Rule |
|---|---|
| 601, 701 | (Arrestee Was Armed With) The referenced data element in an Incident must contain data when the referenced data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 604, 704 | (Arrestee Was Armed With) The referenced data element must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 606, 706 | (Arrestee Was Armed With) The referenced data element in error is one that contains multiple data values. When more than one code is entered, none can be duplicate codes. |
| 607, 707 | (Arrestee Was Armed With) can have multiple data values and was entered with multiple values. However, 01 = Unarmed cannot be entered with any other data value. |

**Data values**

| Code | Meaning |
|---|---|
| 01 | Unarmed |
| 11 | Firearm (type not stated) |
| 12 | Handgun |
| 13 | Rifle |
| 14 | Shotgun |
| 15 | Other Firearm |
| 16 | Lethal Cutting Instrument |
| 17 | Club/Blackjack/Brass Knuckles |

## DE 46: Automatic Weapon Indicator
Indicates whether a firearm identified in DE 46 (Arrestee Was Armed With) is an automatic firearm (i.e., any firearm that shoots or is designed to shoot more than one shot at a time by a single pull of the trigger without manual reloading). The source numbers this field as Data Element 46 as well.

- **Group:** A, B
- **Format:** 1-Character Alphabetic
- **Position:** 67 Indicator 1; 70 Indicator 2 (Arrestee Segment); 54 Indicator 1; 57 Indicator 2 (Group B Arrest Report Segment)
- **Occurrence:** 2 times per Arrestee Segment/Group B Arrest Report Segment
- **Mandatory:** Conditional. Mandatory when DE 46 (Arrestee Was Armed With) is a firearm (data values 11-15).

**Edits**

Error Codes 600-699 are used for Arrestee Segment edits. Error Codes 700-799 are used for Group B Arrest Report Segment edits.

| Error | Rule |
|---|---|
| 604, 704 | (Automatic Weapon Indicator) The referenced data element must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 654, 754 | (Automatic Weapon Indicator) does not have A = Automatic or a blank in the third position of field. |
| 655, 755 | (Automatic Weapon Indicator) In DE 46 (Arrestee Was Armed With) A = Automatic is the third character of code. It is valid only with codes:<br>11 = Firearm (Type Not Stated)<br>12 = Handgun<br>13 = Rifle<br>14 = Shotgun<br>15 = Other Firearm<br>A weapon code other than those mentioned was entered with the automatic indicator. An automatic weapon is, by definition, a firearm. |

**Data values**

| Code | Meaning |
|---|---|
| A | Automatic |
| (blank) | Not Automatic |

## DE 47: Age of Arrestee
Indicates the age of the arrestee. The value can be an exact age, a range of years, or unknown.

- **Group:** A, B
- **Format:** 2-Character Numeric <!-- VERIFY: the source prints "2-Character Numeric" although the field occupies four positions (71-74 / 58-61) and holds a four-digit age range, source line 5988 -->
- **Position:** 71-74 (Arrestee Segment); 58-61 (Group B Arrest Report Segment)
- **Occurrence:** Once per Arrestee Segment/Group B Arrest Report Segment
- **Mandatory:** Yes

**Edits**

Error Codes 600-699 are used for Arrestee Segment edits. Error Codes 700-799 are used for Group B Arrest Report Segment edits.

| Error | Rule |
|---|---|
| 601, 701 | (Age of Arrestee) The referenced data element in an Incident must contain data when the referenced data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 608, 708 | (Age of Arrestee) contains data but is not left-justified. A single two-character age must be in positions 1 through 2 of the field. |
| 609, 709 | (Age of Arrestee) contains more than two characters indicating a possible age-range is being attempted. If so, the field must contain a numeric entry of four digits. |
| 610, 710 | (Age of Arrestee) was entered as an age-range. Accordingly, the first age component must be less than the second age. |
| 622, 722 | (Age of Arrestee) was entered as an age-range. Therefore, the first age component cannot be 00 = Unknown. |
| 652, 752 | (Disposition of Arrestee Under 18) was not entered, but DE 47 (Age of Arrestee) is under 18. Whenever an arrestee's age indicates a juvenile, the agency must enter the disposition. |
| 664 | DE 47 (Age of Arrestee) does not contain a numeric entry of 00 through 99 for an exact age. |
| 757 | DE 47 (Age of Arrestee) does not contain a numeric entry of 00 through 99 for an exact age. |

**Data values**

| Code | Meaning |
|---|---|
| 01-98 | Years Old |
| 99 | Over 98 Years Old |
| 00 | Unknown |

**Age entry formats**

| Entry | Positions used | Rule |
|---|---|---|
| Exact age | 71-72 (Arrestee Segment); 58-59 (Group B Arrest Report Segment) | Use only the first two record positions (71 and 72 in the Arrestee Segment and 58 and 59 in the Group B Arrest Report Segment) and leave the other two positions blank. |
| Age range | All four positions | Enter the beginning age in the range in the first two record positions and the ending age in the range in the last two positions. Any combination of years is valid for an age range. The younger age must be listed first in the range. For example, "2530" is a valid age range. |
| Stored value for an age range | n/a | When populated with an age range (i.e., 16 through 19), the system stores the average age, decimal value truncated. For example, when the age range is 16 through 19, the average is 17.5 years old and is stored as 17 years. |

## DE 48: Sex of Arrestee
Indicates the sex of the arrestee.

- **Group:** A, B
- **Format:** 1-Character Alphabetic
- **Position:** 75 (Arrestee Segment); 62 (Group B Arrest Report Segment)
- **Occurrence:** Once per Arrestee Segment/Group B Arrest Report Segment
- **Mandatory:** Yes

**Edits**

Error Codes 600-699 are used for Arrestee Segment edits. Error Codes 700-799 are used for Group B Arrest Report Segment edits.

| Error | Rule |
|---|---|
| 601, 701 | (Sex of Arrestee) The referenced data element in an incident must contain data when the referenced data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 667, 758 | (Sex of Arrestee) does not contain a valid code of M = Male, F = Female or U = Unknown. |

**Data values**

| Code | Meaning |
|---|---|
| F | Female |
| M | Male |
| U | Unknown |

## DE 49: Race of Arrestee
Describes the race of the arrestee.

- **Group:** A, B
- **Format:** 1-Character Alphabetic
- **Position:** 76 (Arrestee Segment); 63 (Group B Arrest Report Segment)
- **Occurrence:** Once per Arrestee Segment/Group B Arrest Report Segment
- **Mandatory:** Yes

**Edits**

Error Codes 600-699 are used for Arrestee Segment edits. Error Codes 700-799 are used for Group B Arrest Report Segment edits.

| Error | Rule |
|---|---|
| 601, 701 | (Race of Arrestee) The referenced data element in an incident must contain data when the referenced data element is mandatory or when the conditions are met for data that must be entered into a conditionally mandatory field. |
| 604, 704 | (Race of Arrestee) The referenced data element must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |

**Data values**

| Code | Meaning |
|---|---|
| W | White |
| B | Black or African American |
| I | American Indian or Alaska Native |
| A | Asian |
| P | Native Hawaiian or Other Pacific Islander |
| U | Unknown |

## DE 50: Ethnicity of Arrestee
Describes the ethnicity of the arrestee.

- **Group:** A, B
- **Format:** 1-Character Alphabetic
- **Position:** 77 (Arrestee Segment); 64 (Group B Arrest Report Segment)
- **Occurrence:** Once per Arrestee Segment/Group B Arrest Report Segment
- **Mandatory:** Optional

**Edits**

Error Codes 600-699 are used for Arrestee Segment edits. Error Codes 700-799 are used for Group B Arrest Report Segment edits.

| Error | Rule |
|---|---|
| 604, 704 | (Ethnicity of Arrestee) The referenced data element must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |

**Data values**

| Code | Meaning |
|---|---|
| H | Hispanic or Latino |
| N | Not Hispanic or Latino |
| U | Unknown |

## DE 51: Resident Status of Arrestee
Records the arrestee's resident status (resident, nonresident, unknown) of the reporting agency's jurisdiction.

- **Group:** A, B
- **Format:** 1-Character Alphabetic
- **Position:** 78 (Arrestee Segment); 65 (Group B Arrest Report Segment)
- **Occurrence:** Once per Arrestee Segment/Group B Arrest Report Segment
- **Mandatory:** Optional

**Edits**

Error Codes 600-699 are used for Arrestee Segment edits. Error Codes 700-799 are used for Group B Arrest Report Segment edits.

| Error | Rule |
|---|---|
| 604, 704 | (Resident Status of Arrestee) The referenced data element must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |

**Data values**

| Code | Meaning |
|---|---|
| R | Resident |
| N | Nonresident |
| U | Unknown |

## DE 52: Disposition of Arrestee Under 18
Reports the nature of the arrestee's detention when the arrestee is under 18 years of age or when the arrestee's age was entered as an age range and the average age was under 18 years of age at the time of the arrest.

- **Group:** A, B
- **Format:** 1-Character Alphabetic
- **Position:** 79 (Arrestee Segment); 66 (Group B Arrest Report Segment)
- **Occurrence:** Once per Arrestee Segment/Group B Arrest Report Segment
- **Mandatory:** Conditional. Mandatory when DE 47 (Age of Arrestee) contains an age under 18.

**Edits**

Error Codes 600-699 are used for Arrestee Segment edits. Error Codes 700-799 are used for Group B Arrest Report Segment edits.

| Error | Rule |
|---|---|
| 604, 704 | (Disposition of Arrestee Under 18) The referenced data element must contain a valid data value when it is entered; blank is permissible on nonmandatory fields. |
| 652, 752 | (Disposition of Arrestee Under 18) was not entered, but DE 47 (Age of Arrestee) is under 18. Whenever an arrestee's age indicates a juvenile, the agency must enter the disposition. |
| 653, 753 | (Disposition of Arrestee Under 18) was entered, but DE 47 (Age of Arrestee) is 18 or greater. Whenever an arrestee's age indicates an adult, the agency cannot enter the juvenile disposition because it does not apply. |

**Data values**

| Code | Meaning |
|---|---|
| H | Handled Within Department (released to parents, released with warning, etc.) |
| R | Referred to Other Authorities (turned over to juvenile court, probation department, welfare agency, other police agency, criminal or adult court, etc.) |

## Zero Report Segment (3.3.8)
The Zero Report Segment reports that the LEA has no crime, arrests, or recovered property to report for the given month. To compute valid crime rates and trends, it is necessary that the FBI be able to identify months during which no criminal activity occurred.

- In addition to the data elements below, the Zero Report Segment also contains the Header Data Elements identified in Section 3.3.1, as well as DE 1 (ORI) and DE 2 (Incident Number) included in the Administrative Segment, Section 3.3.2.
- Refer to Section 4.7, Zero Reporting (transcribed in `submission-specifications.md`), for additional information pertaining to the handling of zero reporting information.

## Zero Report Month (unnumbered)
Identifies the month in which the LEA has no crime, arrests, or recovered property to report.

- **Group:** N/A
- **Format:** 2-Character Numeric (MM)
- **Position:** 38-39 (Zero Report Segment)
- **Occurrence:** Once per Zero Report Segment
- **Mandatory:** Yes

**Edits**

| Error | Rule |
|---|---|
| 001 | Mandatory Data Elements (Mandatory = Yes) must be populated with a valid data value and cannot be blank. |
| 090 | Zero Report Month must be a valid month, data values 01 through 12. |
| 094 | A Segment Level 0 was submitted with a month and year entered into positions 38 through 43 that was later than the Month of Electronic submission and Year of Electronic submission entered into positions 7 through 12. |
| 096 | The combined Zero Report Month and Zero Report Year cannot be on or after the date LEA is placed in Covered-by Status. When Zero Report data are received for a LEA in Covered-by Status, the FBI will remove the agency from Covered-by Status, process the submission, and notify the agency. Additionally, adjustments to previously submitted data from an agency now in Covered-by Status will be processed and no error generated. |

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

## Zero Report Year (unnumbered)
Identifies the year in which Zero Report Month occurred.

- **Group:** N/A
- **Format:** 4-Character Numeric (YYYY)
- **Position:** 40-43 (Zero Report Segment)
- **Occurrence:** Once per Zero Report Segment
- **Mandatory:** Yes

**Edits**

| Error | Rule |
|---|---|
| 001 | Mandatory Data Elements (Mandatory = Yes) must be populated with a valid data value and cannot be blank. |
| 094 | A Segment Level 0 was submitted with a month and year entered into positions 38 through 43 that was later than the Month of Electronic submission and Year of Electronic submission entered into positions 7 through 12. |

**Data values**

| Code | Meaning |
|---|---|
| 1991-Current Year | Valid range (the source gives the range only) |
