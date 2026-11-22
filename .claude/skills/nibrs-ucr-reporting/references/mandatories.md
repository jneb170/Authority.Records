# NIBRS mandatory data elements by offense

Transcribed from Appendix E, "Mandatories", of the FBI 2025.0 NIBRS Technical Specification (Document Date 06/16/2025).
The appendix "sets forth the requirements for reporting data elements to the FBI"; lists, conditions and values below are the appendix's own unless a line says otherwise.

## How to read this

The appendix sets out two sets of reporting requirements:

1. **Group A Incident Report data elements**, in two subsets:
   - **Common data elements**: "data elements which are applicable to all Group A offenses."
   - **Additional data elements**: "data elements that are also applicable to individual Group A offenses. They are in addition to the common data elements and complete the reporting requirements for Group A offenses."
2. **Group B Arrest Report data elements**: "applicable to arrests for Group B offenses. They are a subset of the data elements used for Group A offenses."

### Mandatory, conditional and optional

- **Mandatory.** "Data elements designated as mandatory must have data values entered for them in data records submitted to the FBI, or the reports to which they relate will be rejected as containing errors." The appendix's examples are ORI, Incident Number, and Incident Date/Hour: an incident report that lacks an entry for any of them "will be rejected".
- **Conditional.** "Some mandatory data elements require a condition to arise before they must have data entered. They have an If statement associated with them stating the condition to be fulfilled which will require their presence."
  - Example: "If Cleared Exceptionally does not = Not Applicable" then "Exceptional Clearance Date = Date of the clearance". The appendix explains: if any code but N = Not Applicable was entered into Data Element 4 (Cleared Exceptionally), the date of the clearance must be entered into Data Element 5 (Exceptional Clearance Date).
- **Optional.** "Data elements designated as optional may or may not have data values entered into them, at the option of the agency submitting the data records to the FBI. The lack of a data value will not cause the report to be rejected as an error." The five optional data elements are:
  1. Data Element 29 (Ethnicity of Victim)
  2. Data Element 30 (Resident Status of Victim)
  3. Data Element 50 (Ethnicity of Arrestee)
  4. Data Element 51 (Resident Status of Arrestee)
  5. Data Element 39A (Ethnicity of Offender)
  - Example: it is at the submitting agency's discretion whether Victim Ethnicity (Data Element 29) and Victim Resident Status (Data Element 30) are reported, "but the age, race, and sex of the victim must be reported. However, in order to be reported, the victim must be an Individual or Law Enforcement Officer."
    - If Type of Victim = Individual: Age of Victim; Sex of Victim; Race of Victim; Ethnicity of Victim (Optional); Resident Status of Victim (Optional)

### Required data values

"In some instances, one or more data values appear within parentheses immediately following a data element assigned to an offense. This means that those data values are required in the sections (i.e., Property, Victim, etc.) submitted to the FBI for that offense, and if other data values are entered, the FBI's computer will reject the report as containing an error."

"Note: When more than one offense is involved in an incident, there can be different data value requirements for the segments relating to them."

In the offense lists of this edition the required values are printed after `=` (or after `cannot =`) rather than in parentheses. They are reproduced that way below.

The appendix's examples, condensed:

1. For all Crimes Against Persons (Assault Offenses, Homicide Offenses, etc.), "Type of Victim (I) or (L)" means the agency must enter I = Individual or L = Law Enforcement Officer into Data Element 25 (Type of Victim) of the Victims relating to those offenses. Any other type of victim code (B = Business or S = Society/Public) is rejected as an error.
2. For all Crimes Against Society (Drug/Narcotic Offenses, Gambling Offenses, etc.), "Type of Victim (S)" means the agency must enter S = Society/Public into Data Element 25 (Type of Victim) of the Victims relating to those offenses. Any other type of victim code (I = Individual or B = Business) is rejected as an error.
3. If both a Crime Against Person and a Crime Against Society were involved in the same incident, I = Individual should be entered into the victim for the Crime Against Person, and S = Society/Public into the victim for the Crime Against Society.
4. If the offense (e.g., arson) was only attempted (no fire resulted), the type of property loss must be either None or Unknown.
   - If Offense Attempted/Completed = Attempted: Type Property Loss = None or Unknown
5. If the offense (e.g., arson) is completed, a Property must be submitted with Burned entered into Data Element 14 (Type of Property Loss), together with Data Element 15 (Property Description) and Data Element 16 (Value of Property). Any other type of property loss (e.g., None, Counterfeited, Destroyed/Damaged/Vandalized, Stolen, etc.) is rejected as an error.
   - If Offense Attempted/Completed = Completed: Type Property Loss = Burned; Property Description; Value of Property
   - "Note: In a multiple-offense incident, other Crimes Against Property may be involved which could call for the other types of property loss/etc. For example, if a single incident involved both arson and burglary, then a Property containing burned and another property containing stolen could be submitted for the incident."
6. If an Offender Sequence Number was assigned (data were entered describing a subject), then victim-to-offender association data must be entered in Data Element 34 (Offender Numbers to be Related) and subject-to-victim relationship data must also be present in Data Element 35 (Relationships of Victim to Offenders). <!-- VERIFY: sentence is printed with an unmatched closing parenthesis ("was assigned data were entered describing a subject), then"); read here as a parenthetical. nibrs_techspec_2025_0.txt lines 10934-10938 -->
   - If Offender Sequence Number does not = Unknown: Offender Number to be Related; Relationship of Victim to Offender

### Notation in this file

- Item numbering inside each offense (1, a, i) is the appendix's own.
- `*` is the appendix's mark. Under Weapon Law Violations it prints "*Denotes offenses for federal and tribal LEA reporting only".
- Appendix E names data elements without numbers, except Data Elements 4, 5, 14, 15, 16, 25, 29, 30, 34, 35, 39A, 44, 50 and 51, which it cites in the passages above and in the Group B section. The `[DE n]` tags and the segment labels in this file are not printed in the appendix. They come from the segment data element lists in sections 2.2 and 2.3 of the same specification:
  - Administrative Segment (Level 1): 1 ORI; 1A Judicial District*; 2 Incident Number; 2A Cargo Theft; 3 Incident Date, Report Date Indicator, Incident Hour; 4 Cleared Exceptionally; 5 Exceptional Clearance Date
  - Offense Segment (Level 2): 6 UCR Offense Code; 7 Offense Attempted/Completed/Unfounded; 8 Offender Suspected of Using; 8A Bias Motivation; 9 Location Type; 10 Number of Premises Entered; 11 Method of Entry; 12 Type Criminal Activity/Gang Information; 13 Type Weapon/Force Involved and Automatic Weapon Indicator
  - Property Segment (Level 3): 14 Type Property Loss/Etc.; 15 Property Description; 16 Value of Property; 17 Date Recovered; 18 Number of Stolen Motor Vehicles; 19 Number of Recovered Motor Vehicles; 20 Suspected Drug Type; 21 Estimated Drug Quantity; 22 Type Drug Measurement
  - Victim Segment (Level 4): 23 Victim Sequence Number; 24 Victim Connected to UCR Offense Code; 25 Type of Victim; 25A Type of Officer Activity/Circumstance; 25B Officer Assignment Type; 25C Officer-ORI Other Jurisdiction; 26 Age of Victim; 27 Sex of Victim; 28 Race of Victim; 29 Ethnicity of Victim; 30 Resident Status of Victim; 31 Aggravated Assault/Homicide Circumstances; 32 Additional Justifiable Homicide Circumstances; 33 Type Injury; 34 Offender Number to be Related; 35 Relationship of Victim to Offender
  - Offender Segment (Level 5): 36 Offender Sequence Number; 37 Age of Offender; 38 Sex of Offender; 39 Race of Offender; 39A Ethnicity of Offender
  - Arrestee Segment (Level 6): 40 Arrestee Sequence Number; 41 Arrest Transaction Number; 42 Arrest Date; 43 Type of Arrest; 44 Multiple Arrestee Segments Indicator; 45 UCR Arrest Offense Code; 46 Arrestee Was Armed With and Automatic Weapon Indicator; 47 Age of Arrestee; 48 Sex of Arrestee; 49 Race of Arrestee; 50 Ethnicity of Arrestee; 51 Resident Status of Arrestee; 52 Disposition of Arrestee Under 18
  - Group B Arrest Report Segment (Level 7): 1, 1A, 41, 40, 42, 43, 45, 46, 47, 48, 49, 50, 51, 52 (section 2.3 notes that Data Elements 40 and 41 "are purposely reversed in the Group B Arrest Report Segment")
- Data values are given by name, as the appendix prints them. The appendix does not print value codes in its lists.

## Common data elements for all Group A offenses

"Common data elements are applicable to all Group A offenses, i.e., offenses for which Group A Incident Reports are submitted."

"Common data elements are provided below for all initial Group A Incident Reports and deletes to previously submitted Group A Incident Reports. Supplemental Common Data Elements are provided below for initial Group A Incident Reports containing arrestees and updates containing arrestees."

The appendix prints each list flat under the word "Mandatory:". The segment labels below are added (see Notation). The lists contain no Property Segment elements; property requirements appear only under the individual offenses.

### Common data elements for all initial Group A Incident Reports

Mandatory.

Administrative Segment:

- ORI Number [DE 1]
- Incident Number [DE 2]
- Judicial District* [DE 1A] (For federal reporting only)
- Incident Date/Hour [DE 3]
- Cleared Exceptionally [DE 4]
  - If any code but N = Not Applicable in Cleared Exceptionally:
    - Exceptional Clearance Date [DE 5]

Offense Segment:

- UCR Offense Code [DE 6]
- Offense Attempted/Completed [DE 7]
- Offender(s) Suspected of Using [DE 8]
- Bias Motivation [DE 8A]
- Location Type [DE 9]

Victim Segment:

- Victim (Sequence) Number [DE 23]
- Victim Connected to UCR Offense Code(s) [DE 24]
- Type of Victim [DE 25]
  - If Individual in Type of Victim:
    - Age of Victim [DE 26]
    - Sex of Victim [DE 27]
    - Race of Victim [DE 28]
    - Ethnicity of Victim [DE 29] (Optional)
    - Resident Status of Victim [DE 30] (Optional)
  - If Law Enforcement in Type of Victim:
    - Age of Victim [DE 26] >= 17 and <= 98

Offender Segment:

- Offender Sequence Number [DE 36]
  - If any code but 00 = Unknown in Offender Sequence Number:
    - Age of Offender [DE 37]
    - Sex of Offender [DE 38]
    - Race of Offender [DE 39]
    - Ethnicity of Offender [DE 39A] (Optional)

<!-- VERIFY: in the source, "Offender Sequence Number" and the "If any code but 00 = Unknown" block are printed without a bullet, indented under "If Law Enforcement in Type of Victim" after "Age of Victim >= 17 and <=98". Read here as a separate top-level mandatory element (Offender Sequence Number) with its own conditional. The source lists only the age range under the Law Enforcement condition; it does not repeat sex and race there. nibrs_techspec_2025_0.txt lines 10978-10985 -->

### Supplemental common data elements for initial Group A Incident Reports containing arrestees

Mandatory. Arrestee Segment:

- Arrestee Sequence Number [DE 40]
- Arrest Transaction Number [DE 41]
- Arrest Date [DE 42]
- Type of Arrest [DE 43]
- Multiple Arrestee Segments Indicator [DE 44]
- UCR Arrest Offense Code [DE 45]
- Arrestee Was Armed With [DE 46]
- Age of Arrestee [DE 47]
- If Age of Arrestee is less than 18:
  - Disposition of Arrestee Under 18 [DE 52]
- Sex of Arrestee [DE 48]
- Race of Arrestee [DE 49]
- Ethnicity of Arrestee [DE 50] (Optional)
- Resident Status of Arrestee [DE 51] (Optional)

### Common data elements for deletes to previously submitted Group A Incident Reports

Mandatory:

- ORI Number [DE 1]
- Judicial District* [DE 1A] (For federal reporting only)
- Incident Number [DE 2]

### Supplemental common data elements for updates containing arrestee

Mandatory. Arrestee Segment:

- Arrestee (Sequence) Number [DE 40]
- Arrest (Transaction) Number [DE 41]
- Arrest Date [DE 42]
- Type of Arrest [DE 43]
- Multiple Arrestee Segments Indicator [DE 44] <!-- VERIFY: the source prints "Type of Arrest Multiple Arrestee Segments Indicator" as one bullet; read here as two elements, matching the list for initial reports containing arrestees. nibrs_techspec_2025_0.txt line 11020 -->
- UCR Arrest Offense Code [DE 45]
- Arrestee Was Armed With [DE 46]
- Age of Arrestee [DE 47]
- If Age of Arrestee is less than 18: Disposition of Arrestee Under 18 [DE 52]
- Sex of Arrestee [DE 48]
- Race of Arrestee [DE 49]
- Ethnicity of Arrestee [DE 50] (Optional)
- Resident Status of Arrestee [DE 51] (Optional)

## Additional data elements by offense

"Additional data elements are applicable to certain Group A offenses and are in addition to the Group A Incident Report. They complete the data element reporting requirements for the individual offenses. These must be entered for the specified offense."

Each offense below is printed in the appendix with its offense code line, its crime-against category and the label "Mandatory Elements/Values:".

### 1. Animal Cruelty (720)

Offense Code 720. Crime Against Society.

1. Type Criminal Activity/Gang Information [DE 12] = Simple/Gross Neglect, Intentional Abuse/Torture, Organized Abuse, or Animal Sexual Abuse
2. Location Type [DE 9] cannot = Cyberspace

### 2. Arson (200)

Offense Code 200. Crime Against Property.

1. If Offense Attempted/Completed [DE 7] = Attempted
   - a. Type Property Loss [DE 14] = None or Unknown
2. If Offense Attempted/Completed [DE 7] = Completed
   - a. Type Property Loss [DE 14] = Burned
   - b. Property Description [DE 15]
   - c. Value of Property [DE 16]
3. Location Type [DE 9] cannot = Cyberspace

### 3. Assault Offenses (Aggravated Assault, Simple Assault, Intimidation)

"Offense Code Aggravated Assault, Simple Assault, and Intimidation". Crime Against Persons. The appendix prints no code numbers in this heading; Appendix A of the same specification lists Assault Offenses as 13A Aggravated Assault, 13B Simple Assault, 13C Intimidation.

1. Offense Attempted/Completed [DE 7] = Completed
2. Type of Victim [DE 25] = Individual or Law Enforcement Officer
3. If Offender Sequence Number [DE 36] does not = Unknown
   - a. Offender Number to be Related [DE 34]
   - b. Relationship of Victim to Offender [DE 35]
4. If Offense Code [DE 6] = Aggravated Assault or Simple Assault
   - a. Type Weapon/Force Involved [DE 13]
   - b. If Offense Code [DE 6] = Simple Assault
     - c. Type Weapon/Force Involved [DE 13] = Personal Weapons, Other, Unknown, None
   - d. Type Injury [DE 33]
   <!-- VERIFY: the source prints a, b, c and d as four sibling items; c is read here as the requirement that follows from the "If" in b, and d as applying to both Aggravated Assault and Simple Assault. nibrs_techspec_2025_0.txt lines 11062-11066 -->
5. Location Type [DE 9] cannot = Cyberspace (except Intimidation)
6. If Offense Code [DE 6] = Aggravated Assault
   - a. Aggravated Assault/Homicide Circumstances [DE 31] = Argument, Assault on LEO, Drug Dealing, Gangland, Juvenile Gang, Domestic Violence, Other Felony Involved, Other Circumstances, or Unknown Circumstances
7. If Type of Victim [DE 25] = Law Enforcement Officer
   - a. Type of Activity (Officer)/Circumstance [DE 25A]
   - b. Assignment Type (Officer) [DE 25B]
   - c. ORI-Other Jurisdiction (Officer) [DE 25C] only if Reporting Agency ORI Number differs from officer's regular jurisdiction
8. If Type Criminal Activity/Gang Information [DE 12] provided
   - a. Type Criminal Activity/Gang Information [DE 12] = Juvenile Gang, Other Gang, or None/Unknown
9. If Type of Weapon/Force Involved [DE 13] = Firearm, Firearm Automatic, Handgun, Handgun Automatic, Rifle, Rifle Automatic, Shotgun, Shotgun Automatic, Other Firearm, or Other Firearm Automatic
   - a. Offense Code [DE 6] = Aggravated Assault

### 4. Bribery (510)

Offense Code 510. Crime Against Property.

1. Cargo Theft [DE 2A] = True or False
2. If Offense Attempted/Completed [DE 7] = Attempted
   - a. Type Property Loss [DE 14] = None or Unknown
3. If Offense Attempted/Completed [DE 7] = Completed
   - a. Type Property Loss [DE 14] = None, Recovered, Stolen, or Unknown
4. If Type Property Loss [DE 14] = Recovered or Stolen
   - a. Property Description [DE 15]
   - b. Value of Property [DE 16]
   - c. If Type Property Loss [DE 14] = Recovered
     - i. Date Recovered [DE 17]

### 5. Burglary/Breaking and Entering (220)

Offense Code 220. Crime Against Property.

1. Cargo Theft [DE 2A] = True or False
2. Location Type [DE 9] cannot = Cyberspace
3. If Location Type [DE 9] = Hotel/Motel/Etc. or Rental Storage Facility
   - a. Number of Premises Entered [DE 10] = 1 to 99
4. Method of Entry [DE 11] = Force or No Force
5. If Offense Attempted/Completed [DE 7] = Attempted
   - a. Type Property Loss [DE 14] = None or Unknown
6. If Offense Attempted/Completed [DE 7] = Completed
   - a. Type Property Loss [DE 14] = None, Recovered, Stolen, or Unknown
7. If Type Property Loss [DE 14] = Recovered or Stolen
   - a. Property Description [DE 15]
   - b. Value of Property [DE 16]
   - c. If Type Property Loss [DE 14] = Recovered
     - i. Date Recovered [DE 17]

### 6. Commerce Violations* and Import and Export Violations* (58A, 58B)

For federal and tribal reporting only. Offense Code Import Violations (58A) and Export Violations (58B). Crime Against Society.

1. Type Criminal Activity/Gang Involvement [DE 12] = Buying/Receiving, Cultivating/Manufacturing/Publishing, Distributing/Selling, Exploiting Children, Operating/Promoting/Assisting, Possessing/Concealing, Transporting/Transmitting/Importing, or Using/Consuming (the appendix prints "Gang Involvement" here and "Gang Information" everywhere else)
2. Type of Victim [DE 25] = Government
3. If Offense Attempted/Completed [DE 7] = Attempted
   - a. Type Property Loss [DE 14] = None or Unknown
4. For Import Violations - If Offense Attempted/Completed [DE 7] = Completed
   - a. Type Property Loss [DE 14] = Seized or None
   - b. Property Description [DE 15]
   - c. Value of Property [DE 16]
5. For Export Violations - If Offense Attempted/Completed [DE 7] = Completed
   - a. Type Property Loss [DE 14] = Counterfeited/Forged, Recovered, or Seized
   - b. Property Description [DE 15]
   - c. Value of Property [DE 16]
   - d. If Type Property Loss [DE 14] = Recovered
     - i. Date Recovered [DE 17]
6. Location Type [DE 9] cannot = Cyberspace

### 7. Liquor and Tobacco Violations* (61A, 61B)

For federal and tribal reporting only. Offense Code Liquor Offenses (61A) and Tobacco Offenses (61B). Crime Against Society.

1. Type Criminal Activity/Gang Information [DE 12] = Buying/Receiving, Cultivating, Distributing, Exploiting, Operating, Promoting, Transporting, or Using
2. Type of Victim [DE 25] = Government
3. If Offense Attempted/Completed [DE 7] = Attempted
   - a. Type Property Loss [DE 14] = None or Unknown
4. If Offense Attempted/Completed [DE 7] = Completed
   - a. Type Property Loss [DE 14] = Seized or None
   - b. If Type Property Loss [DE 14] = Seized
     - i. Property Description [DE 15]
     - ii. Value of Property [DE 16]
5. Location Type [DE 9] cannot = Cyberspace

### 8. Wildlife Trafficking* (620)

For federal and tribal reporting only. Offense Code 620. Crime Against Society.

1. Type of Victim [DE 25] = Society
2. Type Criminal Activity/Gang Information [DE 12] = Buying/Receiving, Cultivating, Distributing, Exploiting, Operating, Promoting, Transporting, or Using
3. If Offense Attempted/Completed [DE 7] = Attempted
   - a. Type Property Loss [DE 14] = None or Unknown
4. If Offense Attempted/Completed [DE 7] = Completed
   - a. Type Property Loss [DE 14] = Seized or None
   - If Type Property Loss [DE 14] = Seized (printed without a letter in the appendix)
     - i. Property Description [DE 15]
     - ii. Value of Property [DE 16]
5. Location Type [DE 9] cannot = Cyberspace

### 9. Counterfeiting/Forgery (250)

Offense Code 250. Crime Against Property.

1. Type Criminal Activity/Gang Information [DE 12] = Buying/Receiving, Cultivating, Distributing, Exploiting, Operating, Promoting, Transporting, or Using
2. If Offense Attempted/Completed [DE 7] = Attempted
   - a. Type Property Loss [DE 14] = None or Unknown
3. If Offense Attempted/Completed [DE 7] = Completed
   - a. Type Property Loss [DE 14] = Counterfeited/Forged, Recovered, or Seized
   - b. Property Description [DE 15]
   - c. Value of Property [DE 16]
   - d. If Type Property Loss [DE 14] = Recovered
     - i. Date Recovered [DE 17]

### 10. Destruction/Damage/Vandalism of Property (290)

Offense Code 290. Crime Against Property.

1. If Offense Attempted/Completed [DE 7] = Attempted
   - a. Type Property Loss [DE 14] = None or Unknown
2. If Offense Attempted/Completed [DE 7] = Completed
   - a. Type Property Loss [DE 14] = Destroyed/Damaged/Vandalized
   - b. Property Description [DE 15]
   - c. Value of Property [DE 16]

### 11. Drug/Narcotic Offenses (35A, 35B)

Offense Code Drugs/Narcotic Violations 35A and Drug Equipment Violations 35B. Crime Against Society.

1. Type Criminal Activity/Gang Information [DE 12] = Buying/Receiving, Cultivating, Distributing, Exploiting, Operating, Promoting, Transporting, or Using
2. Type of Victim [DE 25] = Society
3. If Offense Attempted/Completed [DE 7] = Attempted
   - a. Type Property Loss [DE 14] = None or Unknown
4. If Offense Attempted/Completed [DE 7] = Completed
   - a. Type Property Loss [DE 14] = None or Seized
5. If Property Description [DE 15] does not equal Drugs/Narcotic Violations
   - Value of Property [DE 16] (printed without a letter in the appendix) <!-- VERIFY: the condition is printed as "If Property Description does not equal Drugs/Narcotic Violations", which is the offense name; item 6c and item 7 of the same list name the property description "Drugs/Narcotic". nibrs_techspec_2025_0.txt lines 11207-11208 -->
6. If Offense Code [DE 6] is Drug/Narcotic Violations
   - a. If Type Property Loss [DE 14] = Seized
     - i. Property Description [DE 15] cannot = Drug Equipment
   - b. If Type Property Loss [DE 14] = None
     - i. Suspected Drug Type [DE 20]
   - c. If Type Property Loss [DE 14] = Seized and If Property Description [DE 15] = Drugs/Narcotic
     - i. Suspected Drug Type [DE 20]
     - ii. Estimated Drug Quantity [DE 21]
     - iii. Type Drug Measurement [DE 22]
7. If Offense Code [DE 6] = Drug Equipment Violations
   - a. If Type Property Loss [DE 14] = Seized
     - i. Property Description [DE 15] cannot = Drugs/Narcotic

### 12. Embezzlement (270)

Offense Code 270. Crime Against Property.

1. Cargo Theft [DE 2A] = True or False
2. If Offense Attempted/Completed [DE 7] = Attempted
   - a. Type Property Loss [DE 14] = None or Unknown
3. If Offense Attempted/Completed [DE 7] = Completed
   - a. Type Property Loss [DE 14] = Recovered or Stolen
   - b. Property Description [DE 15]
   - c. Value of Property [DE 16]
   - d. If Type Property Loss [DE 14] = Recovered
     - i. Date Recovered [DE 17]

### 13. Espionage* (103)

For federal and tribal reporting only. Offense Code 103. Crime Against Society.

1. Type of Victim [DE 25] = Society

### 14. Extortion/Blackmail (210)

Offense Code 210. Crime Against Property.

1. Cargo Theft [DE 2A] = True or False
2. Type Weapon/Force Involved [DE 13]
3. If Offense Attempted/Completed [DE 7] = Attempted
   - a. Type Property Loss [DE 14] = None or Unknown
4. If Offense Attempted/Completed [DE 7] = Completed (printed "= Complete" in the appendix)
   - a. Type Property Loss [DE 14] = Recovered or Stolen
   - b. Property Description [DE 15]
   - c. Value of Property [DE 16]
   - d. If Type Property Loss [DE 14] = Recovered
     - i. Date Recovered [DE 17]
5. If Type of Victim [DE 25] = Individual
   - a. Type Injury [DE 33]

### 15. Fraud Offenses (26A to 26H)

Offense Codes False Pretenses (26A), Credit Card/ATM (26B), Impersonation (26C), Welfare Fraud (26D), Wire Fraud (26E), Identity Theft (26F), Hacking (26G), Money Laundering* (26H) (For federal and tribal reporting only). Crime Against Property. <!-- VERIFY: the appendix heading labels the whole group, including 26H, "Crime Against Property"; Appendix A of the same specification lists 26H Money Laundering* as Society (line 10571). nibrs_techspec_2025_0.txt lines 11261-11263 -->

1. If offense is not = Welfare Fraud
   - a. Cargo Theft [DE 2A] = True or False
2. If Offense Attempted/Completed [DE 7] = Attempted
   - a. Type Property Loss [DE 14] = None or Unknown
3. If Offense Attempted/Completed [DE 7] = Completed
   - a. Type Property Loss [DE 14] = Recovered or Stolen
   - b. Property Description [DE 15]
   - c. Value of Property [DE 16]
   - d. If Type Property Loss [DE 14] = Recovered
     - i. Date Recovered [DE 17]
4. If Offense Code [DE 6] = Money Laundering
   - a. Type of Victim [DE 25] = Government

### 16. Fugitive Offenses* (49A, 49B, 49C)

For federal and tribal reporting only. Offense Code Harboring Escapee (49A), Flight to Avoid Prosecution (49B), Flight to Avoid Deportation (49C). Crime Against Society.

1. Type of Victim [DE 25] = Society
2. If Offense Code [DE 6] = Harboring Escapee/Concealing from Arrest
   - a. Type Criminal Activity/Gang Information [DE 12] = Buying/Receiving, Cultivating, Distributing, Exploiting, Operating, Promoting, Transporting, or Using
3. Location Type [DE 9] cannot = Cyberspace

### 17. Gambling Offenses (39A to 39D)

Offense Code Betting/Wagering (39A), Operating/Promoting Gambling (39B), Gambling Equipment Violation (39C), Sports Tampering (39D). Crime Against Society.

1. If Offense Attempted/Completed [DE 7] = Attempted
   - a. Type Property Loss [DE 14] = None or Unknown
2. If Offense Attempted/Completed [DE 7] = Completed
   - a. Type Property Loss [DE 14] = Seized
   - b. Property Description [DE 15]
   - c. Value of Property [DE 16]
3. Type of Victim [DE 25] = Society
4. If Offense Code [DE 6] = Gambling Equipment Violations
   - a. Type Criminal Activity/Gang Information [DE 12] = Buying/Receiving, Cultivating, Distributing, Exploiting, Operating, Promoting, Transporting, or Using

### 18. Homicide Offenses (09A, 09B, 09C)

Offense Codes Murder and Nonnegligent (09A), Negligent Manslaughter (09B), Justifiable Homicide (09C). Crime Against Persons.

"Note: Attempted murder is to be classified as aggravated assault."

1. Offense Attempted/Completed [DE 7] = Completed
2. Type Weapon/Force Involved/Automatic Indicator [DE 13] cannot = None
3. Type of Victim [DE 25] = Individual or Law Enforcement Officer
   - a. Law Enforcement Officer can only be reported for Murder and Nonnegligent Manslaughter
4. If Type of Victim [DE 25] = Law Enforcement Officer
   - a. Type of Activity (Officer)/Circumstance [DE 25A]
   - b. Assignment Type (Officer) [DE 25B]
   - c. If Reporting Agency ORI Number differs from the ORI of the Officer's regular jurisdiction:
     - i. ORI-Other Jurisdiction (Officer) [DE 25C]
5. If Offense Code [DE 6] = Murder and Nonnegligent Manslaughter
   - a. Aggravated Assault/Homicide Circumstances [DE 31] = Argument, Assault on LEO, Drug Dealing, Gangland, Juvenile Gang, Domestic Violence, Mercy Killing, Other Felony Involved, Other Circumstances, or Unknown Circumstances
6. If Offense Code [DE 6] = Negligent Manslaughter
   - a. Aggravated Assault/Homicide Circumstances [DE 31] = Child Playing with Weapon, Gun-Cleaning Accident, Hunting Accident, Other Negligent Weapon Handling, or Other Negligent Killing
7. If Offense Code [DE 6] = Justifiable Homicide
   - a. Aggravated Assault/Homicide Circumstances [DE 31] = Criminal Killed by Private Citizen or Criminal Killed by Police
   - b. Additional Justifiable Homicide Circumstances [DE 32] = Criminal Attacked Police Officer and That Officer Killed Criminal, Criminal Attacked Police Officer and Criminal Killed by Another Police Officer, Criminal Attacked a Civilian, Criminal Attempted Flight from a Crime, Criminal Killed in Commission of a Crime, Criminal Resisted Arrest, or Unable to Determine/Not Enough Information
8. If Offender Sequence Number [DE 36] does not = Unknown
   - a. Offender Number to be Related [DE 34]
   - b. Relationship of Victim to Offender [DE 35]
9. If Offense Code [DE 6] = Murder Nonnegligent or Negligent Manslaughter and Type Criminal Activity/Gang Information [DE 12] is provided
   - a. Type Criminal Activity/Gang Information [DE 12] = Juvenile, Other Gang, or None/Unknown <!-- VERIFY: printed "Juvenile" here; the same value list under Assault Offenses, Kidnapping/Abduction, Robbery and Sex Offenses reads "Juvenile Gang". nibrs_techspec_2025_0.txt line 11346 -->
10. Location Type [DE 9] cannot = Cyberspace

### 19. Human Trafficking Offenses (64A, 64B)

Offense Codes Commercial Sex Acts (64A) and Involuntary Servitude (64B). Crime Against Persons.

1. Offense Attempted/Completed [DE 7] = Attempted or Completed
2. Type Weapon/Force Involved/Automatic Indicator [DE 13]
3. Type of Victim [DE 25] = Individual
4. Type Injury [DE 33]
5. If Offender Sequence Number [DE 36] does not = Unknown
   - a. Offender Number to be Related [DE 34]
   - b. Relationship of Victim to Offender [DE 35]

### 20. Immigration Violations* (30A to 30D)

For federal and tribal reporting only. Offense Codes Illegal Entry (30A), False Citizenship (30B), Smuggling Aliens (30C), Re-entry after Deportation (30D). The appendix prints no crime-against category in this heading; Appendix A of the same specification lists 30A to 30D as Society.

1. Type of Victim [DE 25] = Society
2. If Offense Code [DE 6] = Smuggling Aliens
   - a. Type Criminal Activity/Gang Information [DE 12] = Buying/Receiving, Cultivating, Distributing, Exploiting, Operating, Promoting, Transporting, or Using
3. Location Type [DE 9] cannot = Cyberspace

### 21. Kidnapping/Abduction (100)

Offense Code 100. Crime Against Person.

1. Type Weapon/Force Involved/Automatic Indicator [DE 13]
2. If Offense Attempted/Completed [DE 7] = Attempted
   - a. Type Property Loss [DE 14] = None or Unknown
3. If Offense Attempted/Completed [DE 7] = Completed
   - a. Type Property Loss [DE 14] = None, Recovered, Stolen, or Unknown
4. If Type Property Loss [DE 14] = Recovered or Stolen
   - a. Property Description [DE 15]
   - b. Value of Property [DE 16]
   - c. If Type Property Loss [DE 14] = Recovered
     - i. Date Recovered [DE 17]
5. Type of Victim [DE 25] = Individual
6. Type Injury [DE 33]
7. If Offender Sequence Number [DE 36] does not = Unknown
   - a. Offender Number to be Related [DE 34]
   - b. Relationship of Victim to Offender [DE 35]
8. Location Type [DE 9] cannot = Cyberspace
9. If Type Criminal Activity/Gang Information [DE 12] is provided:
   - a. Type Criminal Activity/Gang Information [DE 12] = Juvenile Gang, Other Gang, or None/Unknown

### 22. Larceny/Theft Offenses (23A to 23H)

Offense Codes Pocket-picking (23A), Purse-snatching (23B), Shoplifting (23C), Theft from Building (23D), Theft from Coin-Operated Machine (23E), Theft from Motor Vehicle (23F), Theft of Motor Vehicle Parts/Accessories (23G), All Other Larceny (23H). Crime Against Property.

1. If Offense Code [DE 6] = Theft From Building, Theft from Motor Vehicle, or All Other Larceny
   - a. Cargo Theft [DE 2A] = True or False
2. If Offense Attempted/Completed [DE 7] = Attempted
   - a. Type Property Loss [DE 14] = None or Unknown
3. If Offense Attempted/Completed [DE 7] = Completed
   - a. Type Property Loss [DE 14] = Recovered or Stolen
   - b. Property Description [DE 15]
   - c. Value of Property [DE 16]
4. If Type Property Loss [DE 14] = Recovered
   - a. Date Recovered [DE 17]
5. Location Type [DE 9] cannot = Cyberspace

### 23. Motor Vehicle Theft (240)

Offense Code 240. Crime Against Property.

1. Cargo Theft [DE 2A] = True or False
2. If Offense Attempted/Completed [DE 7] = Attempted
   - a. Type Property Loss [DE 14] = None or Unknown
3. If Offense Attempted/Completed [DE 7] = Completed
   - a. Type Property Loss [DE 14] = Recovered or Stolen
   - b. Value of Property [DE 16]
   - c. Property Description [DE 15] = Automobiles, Buses, Other Motor Vehicles, Recreational Vehicles, or Trucks
   - d. If Type Property Loss [DE 14] = Recovered
     - i. Date Recovered [DE 17]
4. If Property Description [DE 15] = Automobiles, Buses, Other Motor Vehicles, Recreational Vehicles, or Trucks
   - a. Number of Recovered Motor Vehicles [DE 19] = 00 – 99 <!-- VERIFY: item 4 is printed with only a Property Description condition (no Type Property Loss = Recovered condition), while the parallel item 5 for Number of Stolen Motor Vehicles is conditioned on Type Property Loss = Stolen. Transcribed as printed. nibrs_techspec_2025_0.txt lines 11429-11435 -->
5. If Type Property Loss [DE 14] = Stolen
   - a. Property Description [DE 15] = any valid codes, but one must be Automobiles, Buses, Other Motor Vehicles, Recreational Vehicles, or Trucks
   - b. Number of Stolen Motor Vehicles [DE 18] = 00 – 99
6. Location Type [DE 9] cannot = Cyberspace

### 24. Pornography/Obscene Material (370)

Offense Code 370. Crime Against Society.

1. Type Criminal Activity/Gang Information [DE 12] = Buying/Receiving, Cultivating, Distributing, Exploiting, Operating, Promoting, Transporting, or Using
2. Type of Victim [DE 25] = Society

### 25. Prostitution Offenses (40A, 40B, 40C)

Offense Codes Prostitution (40A), Assisting or Promoting Prostitution (40B), Purchasing Prostitution (40C). Crime Against Society.

1. Type of Victim [DE 25] = Society

### 26. Robbery (120)

Offense Code 120. Crime Against Property. (The appendix prints the second-level items of this list as unlettered bullets.)

1. Cargo Theft [DE 2A] = True or False
2. Type Weapon/Force Involved/Automatic Indicator [DE 13]
3. If Type of Victim [DE 25] = Individual
   - Type Injury [DE 33]
4. Location Type [DE 9] cannot = Cyberspace
5. If Offense Attempted/Completed [DE 7] = Attempted
   - Type Property Loss [DE 14] = None or Unknown
6. If Offense Attempted/Completed [DE 7] = Completed
   - Type Property Loss [DE 14] = Recovered or Stolen
   - Property Description [DE 15]
   - Value of Property [DE 16]
   - If Type Property Loss [DE 14] = Recovered
     - i. Date Recovered [DE 17]
7. If Type of Victim [DE 25] = Individual and Offender Sequence Number [DE 36] does not = Unknown
   - Offender Number to be Related [DE 34]
   - Relationship of Victim to Offender [DE 35]
8. If Type Criminal Activity/Gang Information [DE 12] is present:
   - Type Criminal Activity/Gang Information [DE 12] = Juvenile Gang, Other Gang, or None/Unknown

### 27. Sex Offenses (11A, 11B, 11C, 11D)

Offense Codes Rape (11A), Sodomy (11B), Sex Assault With An Object (11C), Criminal Sexual Contact (11D). Crime Against Persons.

1. Location Type [DE 9] cannot = Cyberspace
2. Type Weapon/Force Involved/Automatic Indicator [DE 13]
3. If Type Criminal Activity/Gang Information [DE 12] is present:
   - a. Type Criminal Activity/Gang Information [DE 12] = Juvenile Gang, Other Gang, or None/Unknown
4. Type of Victim [DE 25] = Individual
5. Type Injury [DE 33]
6. If Offender Sequence Number [DE 36] does not = 00 (Unknown)
   - a. Offender Number to be Related [DE 34]
   - b. Relationship of Victim to Offender [DE 35]

### 28. Sex Offenses (36A, 36B)

Offense Codes Incest (36A), Statutory Rape (36B). Crime Against Persons.

1. Location Type [DE 9] cannot = Cyberspace
2. Type of Victim [DE 25] = Individual
3. If Offender Sequence Number [DE 36] does not = 00 (Unknown)
   - a. Offender Number to be Related [DE 34]
   - b. Relationship of Victim to Offender [DE 35]

### 29. Sex Offenses, Failure to Register as a Sex Offender* (360)

For federal and tribal reporting only. Offense Code 360. Crime Against Society.

1. Offense Attempted/Completed [DE 7] = Attempted <!-- VERIFY: Appendix E prints "= Attempted", but the Data Element 7 edit in the body of the same specification (Error 256) says the code "must be C = Completed if Data Element 6 (UCR Offense Code) is an Assault, Homicide, or 360 = Failure to Register as a Sex Offender*". Transcribed as printed. nibrs_techspec_2025_0.txt line 11502; compare lines 2231-2234 and 7865-7868 -->
2. Type of Victim [DE 25] = Society
3. Offender Number to be Related [DE 34] cannot be Unknown
4. Location Type [DE 9] cannot = Cyberspace

### 30. Stolen Property Offenses (280)

Offense Code 280. Crime Against Property.

1. Type Criminal Activity/Gang Information [DE 12] = Buying/Receiving, Cultivating, Distributing, Exploiting, Operating, Promoting, Transporting, or Using
2. If Offense Attempted/Completed [DE 7] = Attempted
   - a. Type Property Loss [DE 14] = None or Unknown
3. If Offense Attempted/Completed [DE 7] = Completed
   - a. Type Property Loss [DE 14] = None or Recovered
   - b. If Type Property Loss [DE 14] = Recovered
     - i. Property Description [DE 15]
     - ii. Value of Property [DE 16]
     - iii. Date Recovered [DE 17]

### 31. Treason* (101)

For federal and tribal reporting only. Offense Code 101. Crime Against Society.

1. Type of Victim [DE 25] = Society

### 32. Weapon Law Violations (520, 521, 522, 526)

Offense Codes Weapon Law Violations (520), Violation of National Firearms Act of 1934* (521), Weapons of Mass Destruction* (522), Explosives* (526). Crime Against Society.

"*Denotes offenses for federal and tribal LEA reporting only"

1. Type Criminal Activity/Gang Information [DE 12] = Buying/Receiving, Cultivating, Distributing, Exploiting, Operating, Promoting, Transporting, or Using
2. Type Weapon/Force Involved [DE 13]
3. Type of Victim [DE 25] = Government (For Federal Offenses)
   - a. If Offense Attempted/Completed [DE 7] = Attempted
     - i. Type Property Loss [DE 14] = None or Unknown
   - b. If Offense Attempted/Completed [DE 7] = Completed
     - i. Type Property Loss [DE 14] = Seized or None
       - 1. If Seized
         - a. Property Description [DE 15]
         - b. Value of Property [DE 16]
   <!-- VERIFY: the Attempted/Completed property-loss conditions are printed as sub-items a and b of item 3 ("Type of Victim = Government (For Federal Offenses)"), so the nesting does not show whether they apply to all four offense codes or only to the federal offenses. Transcribed with the printed nesting. nibrs_techspec_2025_0.txt lines 11531-11541 -->
4. If Offense Code [DE 6] = Weapon Law Violations (520):
   - a. Type of Victim [DE 25] = Society

## Group B Arrest Report data elements

"These data elements are applicable to all Group B offenses, i.e., those offenses for which only Group B Arrest Reports are submitted."

"The data elements used in the Group B Arrest Report are the same as those used in the Arrestee Section of the Group A Incident Report, except for the Data Element 44 (Multiple Arrestee Segments Indicator) which is not applicable."

Group B Arrest Report mandatory elements:

- ORI Number [DE 1]
- Judicial District* [DE 1A] (For federal reporting only)
- Arrest Transaction Number [DE 41]
- Arrestee Sequence Number [DE 40]
- Arrest Date [DE 42]
- Type of Arrest [DE 43]
- UCR Arrest Offense Code [DE 45]
- Arrestee Was Armed With [DE 46]
- Age of Arrestee [DE 47]
- Sex of Arrestee [DE 48]
- Race of Arrestee [DE 49]
- If Age of Arrestee is less than 18
  - Disposition of Arrestee Under 18 [DE 52]
- Ethnicity of Arrestee [DE 50] (Optional)
- Resident Status of Arrestee [DE 51] (Optional)

## Other statements, notes and exceptions in the appendix

- Different offenses in one incident can carry different value requirements: "When more than one offense is involved in an incident, there can be different data value requirements for the segments relating to them." The appendix's illustrations are a Crime Against Person and a Crime Against Society in the same incident (victim I for one, victim S for the other), and arson with burglary in the same incident (one Property containing Burned and another containing Stolen).
- "Attempted murder is to be classified as aggravated assault." (Homicide Offenses)
- Assault Offenses must be Completed (item 1 of Assault Offenses); Homicide Offenses must be Completed (item 1 of Homicide Offenses).
- A Law Enforcement Officer victim "can only be reported for Murder and Nonnegligent Manslaughter" among the Homicide Offenses.
- ORI-Other Jurisdiction (Officer) is required only if the Reporting Agency ORI Number differs from the officer's regular jurisdiction (Assault Offenses item 7c, Homicide Offenses item 4c).
- Intimidation is the stated exception to "Location Type cannot = Cyberspace" within Assault Offenses.
- Welfare Fraud is the stated exception to the Cargo Theft requirement within Fraud Offenses ("If offense is not = Welfare Fraud"). Within Larceny/Theft Offenses, the Cargo Theft requirement is listed under "If Offense Code = Theft From Building, Theft from Motor Vehicle, or All Other Larceny".
- A firearm value in Type of Weapon/Force Involved requires the offense code to be Aggravated Assault (Assault Offenses item 9); for Simple Assault the weapon values are limited to Personal Weapons, Other, Unknown, None (item 4).
- Federal and tribal only: headings 6, 7, 8, 13, 16, 20, 29 and 31 are marked "* (For federal and tribal reporting only)"; Money Laundering* (26H) is marked the same way inside Fraud Offenses; 521, 522 and 526 are marked `*` inside Weapon Law Violations. Judicial District* is marked "(For federal reporting only)".
- The Group B Arrest Report does not use Data Element 44 (Multiple Arrestee Segments Indicator).
- Wording printed inconsistently in the appendix and kept above where it could matter: "Gang Involvement" (heading 6, item 1); "Complete" (heading 14, item 4); "Juvenile" for "Juvenile Gang" (heading 18, item 9); "Harboring Escapee (49A)" in the heading and "Harboring Escapee/Concealing from Arrest" in the item (heading 16); "Gambling Equipment Violation (39C)" in the heading and "Gambling Equipment Violations" in the item (heading 17); "Murder and Nonnegligent (09A)" in the heading and "Murder and Nonnegligent Manslaughter" in the items (heading 18).

<!-- VERIFY: every page footer inside Appendix E of the source text reads "6/30/2023 2023.0 NIBRS Technical Specification" (pages E-1 to E-17), although the title page and the earlier page footers of the same file read 2025.0 and 6/16/2025. The appendix text does use the 2025.0 name "Criminal Sexual Contact (11D)". nibrs_techspec_2025_0.txt lines 10875 to 11537 -->
