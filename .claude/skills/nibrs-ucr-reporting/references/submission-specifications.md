# NIBRS flat-file submission specifications

Transcribed from section 4 (Submission Specifications) of the FBI 2025.0 NIBRS Technical Specification (06/16/2025).

## Contents

- [4 Submission method](#4-submission-method)
- [4.1 Segment Length](#41-segment-length)
- [4.2 Data Records Must Be Initialized to Blanks](#42-data-records-must-be-initialized-to-blanks)
- [4.3 Codes Must Be Right-Justified With Zero Left-Fill](#43-codes-must-be-right-justified-with-zero-left-fill)
- [4.4 Victim/Offender/Arrestee Sequence Numbers Can Have Gaps](#44-victimoffenderarrestee-sequence-numbers-can-have-gaps)
- [4.5 Segment Levels](#45-segment-levels)
- [4.6 Segment Action Types](#46-segment-action-types)
- [4.7 Zero Reporting](#47-zero-reporting)

## 4 Submission method

- Data may be submitted monthly via e-mail. Section 4 describes the data submission format.
- NIBRS submissions should be e-mailed to: Test submissions & Production submissions: ucrstat@leo.gov
- When submitting test data, the subject line of the email should state that the data being sent is test data.

## 4.1 Segment Length

- Each segment in a Group A Incident Report has its own fixed length, defined in the Header Data Element "Segment Length."
- Example: an Administrative Segment (Level 1) with Cargo Theft must include 88 characters of data and the data value for Segment Length must be "0088".

## 4.2 Data Records Must Be Initialized to Blanks

- Each record written to a submission must first be initialized to "BLANKS" before data are moved into the applicable fields.
- This provides filler for those varying Data Elements that do not have data because of the circumstances of the report or that are no longer used in the NIBRS.

## 4.3 Codes Must Be Right-Justified With Zero Left-Fill

- Fields containing numeric data codes should be right justified with zero left-fill when there is data to be reported.
- Example: when DE 15 (Property Description) code is 05 = Buses, data value "05" would be entered, not "5b/" or "bb5" (bb = blank). <!-- VERIFY: the blank-character notation is garbled in the source; best reading is that neither "5" followed by a blank nor a blank followed by "5" is acceptable, source line 6303 -->
- The field should be filled with blanks when no data are to be reported.
- Refer to the individual data element for specific formatting instructions.

## 4.4 Victim/Offender/Arrestee Sequence Numbers Can Have Gaps

- Multiple Victim, Offender, and Arrestee Segments can have gaps in values entered into DE 23 (Victim Sequence Number), DE 36 (Offender Sequence Number), and DE 40 (Arrestee Sequence Number).
- Example: when four Offender Segments are submitted, the sequence numbers would normally be 01, 02, 03, and 04; but could be 02, 03, 05, and 07.
- The gaps could occur, for instance, where all offenders are initially entered into the LEA's database with consecutive sequence numbers and one of the offenders is subsequently deleted, thus possibly leaving a gap in the sequence numbers.
- Forcing a renumbering of these numbers would be a complicated process, especially when multiple victims would have to be adjusted to reflect the renumbered offender numbers in DE 34 (Offender Number to be Related).

## 4.5 Segment Levels

- The 58 numbered data elements and 11 structural data elements comprising a NIBRS data submission are grouped into eight distinct Segment Levels identified as Levels 0-7.
- Each segment must be identified by specifying the Segment Level data value. These values are identified in Section 3.3.1: Header Data Elements, and Section 3.3.1.2: Segment Level.
- UCR programs are responsible for ensuring that all Group A Incident Report data for the LEAs that report to them are grouped in a submission by ORI (DE 1) and that the individual segments making up each Incident Number (DE 2) within the ORI are in sequence by Segment Level.
- It is acceptable that the different ORIs themselves are not in sequence and that the different Incident Numbers are not in sequence within the submitted ORI.
- It is not acceptable to intersperse Zero Report Segments (Level 0) and Group B Arrest Report Segments (Level 7) between Group A Incident Report segments (Levels 1-6).

**Segment levels (level names as listed in section 4.6)**

| Level | Segment | Report | Segment Action Types that apply (section 4.6) |
|---|---|---|---|
| 0 | Zero Report Segment | Zero Report Segment | A = Add; D = Delete |
| 1 | Administrative Segment | Group A Incident Report | I = Incident Report; D = Delete |
| 2 | Offense Segment | Group A Incident Report | I = Incident Report |
| 3 | Property Segment | Group A Incident Report | I = Incident Report |
| 4 | Victim Segment | Group A Incident Report | I = Incident Report |
| 5 | Offender Segment | Group A Incident Report | I = Incident Report |
| 6 | Arrestee Segment | Group A Incident Report | I = Incident Report |
| 7 | Group B Arrest Report Segment | Group B Arrest Report | A = Add; D = Delete |

**Ordering rules**

| Rule | Allowed |
|---|---|
| Group A Incident Report data grouped in a submission by ORI (DE 1) | Required |
| Segments of each Incident Number (DE 2) within the ORI in sequence by Segment Level | Required |
| Different ORIs not in sequence | Acceptable |
| Different Incident Numbers not in sequence within the submitted ORI | Acceptable |
| Zero Report Segments (Level 0) or Group B Arrest Report Segments (Level 7) interspersed between Group A Incident Report segments (Levels 1-6) | Not acceptable |

## 4.6 Segment Action Types

- Segment Action Type is a one-character alphabetic field.
- It identifies the processing to be performed by the system in relation to the specified segment and is located at the beginning of each segment in the Header Data Elements.
- These values are introduced in Section 3.3.1, Header Data Elements, and Segment Action Type.

**Segment Action Type values**

| Value | Applies to | Segment levels | Meaning |
|---|---|---|---|
| I = Incident Report | Group A Incident Report | Level 1-Administrative Segment; Level 2-Offense Segment; Level 3-Property Segment; Level 4-Victim Segment; Level 5-Offender Segment; Level 6-Arrestee Segment | Submit all known data at the time a Group A Incident Report is initially submitted. Also used to resubmit an entire Group A Incident Report previously reported to the FBI, but which is deleted because one or more segments needed to be added, modified, or deleted. |
| A = Add | Group B Arrest Report | Level 7-Group B Arrest Report Segment | Submit all known data at the time a Group B Arrest Report is initially submitted. |
| A = Add | Zero Report Segment | Level 0-Zero Report Segment | Submit a Zero Report, meaning no incidents or arrests occurred during the reporting period. |
| D = Delete | Group A Incident Report | Level 1-Administrative Segment | Delete all data from the database that is associated with a Group A Incident Report. |
| D = Delete | Group B Arrest Report | Level 7-Group B Arrest Report Segment | Delete the referenced Group B Arrest Report. |
| D = Delete | Zero Report Segment | Level 0-Zero Report Segment | Delete the Zero Report Segment in the system for the specified ORI (DE 1), Zero Report Month, and Zero Report Year. |

### 4.6.1 I = Incident Report

Applies to: Group A Incident Report

- Level 1-Administrative Segment
- Level 2-Offense Segment
- Level 3-Property Segment
- Level 4-Victim Segment
- Level 5-Offender Segment
- Level 6-Arrestee Segment

Rules:

- This value is used to submit all known data at the time a Group A Incident Report is initially submitted.
- This Segment Action Type is also used to resubmit an entire Group A Incident Report previously reported to the FBI, but which is deleted because one or more segments needed to be added, modified, or deleted.
- The LEA's system must be designed so that the first I = Incident Report submission is never preceded by a D = Delete action for that incident.

### 4.6.2 A = Add

Applies to: Group B Arrest Report

- Level 7-Group B Arrest Report Segment
- This value is used to submit all known data at the time a Group B Arrest Report is initially submitted.

Applies to: Zero Report Segment

- Level 0-Zero Report Segment
- This value is used to submit a Zero Report, meaning no incidents or arrests occurred during the reporting period.

### 4.6.3 D = Delete

Header requirement: all segment level header data elements are required in addition to the specific data elements listed below. Failure to submit valid segment level header data elements will result in the generation of an error and the failure to delete the request incident. The required segment header data elements are:

- Segment Length
- Segment Level
- Segment Action Type
- Month of Submission
- Year of Submission
- City Indicator (Applicable only to direct reports)

**Applies to: Group A Incident Report (Level 1-Administrative Segment)**

- This value is used to delete all data from the database that is associated with a Group A Incident Report.
- When the Incident Number is on file, Segment Action Type D = Delete deletes all data from the database that is associated with a Group A Incident Report.
- Segment Action Type D = Delete is not allowed for pre-NIBRS submissions (i.e., when there is no Group A Incident Report on file).
- For Group A Incident data the following data elements are mandatory with Segment Action Type D = Delete:
  - DE 1 = ORI
  - DE 2 = Incident Number
  - DE 3 = Incident Date
- All other data elements are ignored.

**Applies to: Group B Arrest Report (Level 7-Group B Arrest Report Segment)**

- This value is used to delete the referenced Group B Arrest Report.
- For Group B Incident data the following data elements are mandatory with Segment Action Type D = Delete:
  - DE 1 = ORI
  - DE 41 = Arrest Transaction Number
  - DE 42 = Arrest Date
- DE 40 = Arrestee Sequence Number is an optional addition to the Delete. If DE 40 = Arrest Sequence number exists, then only the specific arrestee is deleted. If DE 40 = Arrest Sequence number is not entered, all arrestees associated with the arrest Transaction Number will be deleted.
- All other data elements are ignored.

**Applies to: Zero Report Segment (Level 0-Zero Report Segment)**

- This value is used to delete the Zero Report Segment in the system for the specified ORI (DE 1), Zero Report Month, and Zero Report Year.
- For Zero Report Segment data the following data elements are mandatory with Segment Action Type D = Delete:
  - DE 1 = ORI
  - DE 2 = Incident Number = 000000000000
  - Zero Report Month
  - Zero Report Year

**Data elements mandatory with D = Delete (in addition to the required header data elements)**

| Report being deleted | Segment level | Mandatory data elements | Optional | Everything else |
|---|---|---|---|---|
| Group A Incident Report | Level 1-Administrative Segment | DE 1 = ORI; DE 2 = Incident Number; DE 3 = Incident Date | (none listed) | All other data elements are ignored |
| Group B Arrest Report | Level 7-Group B Arrest Report Segment | DE 1 = ORI; DE 41 = Arrest Transaction Number; DE 42 = Arrest Date | DE 40 = Arrestee Sequence Number: when present only the specific arrestee is deleted; when not entered all arrestees associated with the arrest Transaction Number are deleted | All other data elements are ignored |
| Zero Report Segment | Level 0-Zero Report Segment | DE 1 = ORI; DE 2 = Incident Number = 000000000000; Zero Report Month; Zero Report Year | (none listed) | (not stated) |

## 4.7 Zero Reporting

- When a Zero Report Segment is submitted by (or on behalf of) an agency for a specific month/year, and a Group A Incident or Group B Arrest Report is already on file, UCR will generate a "Cannot Add Zero Report" error (Zero Report Error 028 or 029, respectively).
- When a delete Zero Report Segment is submitted by (or on behalf of) an agency for a specific month/year, and a Group A Incident or Group B Arrest Report is already on file, UCR will generate a "Cannot Delete Zero Report" error (Zero Report Error 030 or 031, respectively).
- When a Group A Incident or Group B Arrest Report is submitted by an agency for a specific month/year, and a Zero Report indicator is already on file for that agency's month/year, UCR will process the submission and automatically remove the Zero Report indicator.

**Zero Report outcomes**

| Submitted for a month/year | Already on file for that month/year | Result |
|---|---|---|
| Zero Report Segment | Group A Incident | "Cannot Add Zero Report" error: Zero Report Error 028 |
| Zero Report Segment | Group B Arrest Report | "Cannot Add Zero Report" error: Zero Report Error 029 |
| Delete Zero Report Segment | Group A Incident | "Cannot Delete Zero Report" error: Zero Report Error 030 |
| Delete Zero Report Segment | Group B Arrest Report | "Cannot Delete Zero Report" error: Zero Report Error 031 |
| Group A Incident or Group B Arrest Report | Zero Report indicator | UCR processes the submission and automatically removes the Zero Report indicator |
