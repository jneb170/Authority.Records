# NIBRS incident and offense classification rules

Condensed from the FBI 2023.0 NIBRS User Manual (06/30/2023), sections 1, 2.1-2.3, 3, 4.1-4.3 and 5.
The 2025.0 Technical Specification later renamed "Fondling" to "Criminal Sexual Contact" and removed nothing else from this material unless noted there.

Abbreviations as the manual uses them: LEA (law enforcement agency), LE (law enforcement), RMS (records management system), SRS (Summary Reporting System), IBR (incident-based reporting), ORI (Originating Agency Identifier), QAR (Quality Assurance Review), CLESU (Crime and Law Enforcement Statistics Unit), CAU (CJIS Audit Unit), APB (Advisory Policy Board). A "UCR Program" without "the FBI's" is a state, federal, territorial or tribal program that gathers crime data from the LEAs in its domain and forwards it to the FBI's UCR Program.

## Program background and UCR Program standards (sections 1.1 to 1.3)

What NIBRS collects (1.1):

- The UCR Program was originally "a summary system to collect only the most serious offense within an incident." It "began using incident-based reporting (i.e., NIBRS) in 1989 to capture all offenses within an incident—up to ten crime occurrences."
- "Through NIBRS, LEAs report data on each offense and arrest within 28 offense categories made up of 71 specific crimes called Group A offenses." For each Group A offense coming to its attention, LE collects administrative, offense, property, victim, offender, and arrestee information.
- "LEAs report only arrest data for an additional 10 Group B offense categories."
- NIBRS data is a by-product of the RMS: "an LEA builds its system to suit its own individual needs, including all of the information required for administration and operation, then forwards only the data required by NIBRS to the FBI's UCR Program."

Advisory groups (1.2): the International Association of Chiefs of Police (IACP) and the National Sheriffs' Association (NSA), through their Criminal Justice Information Systems (CJIS) Committees; the CJIS Advisory Policy Board (APB), whose UCR Subcommittee "reviews issues concerning NIBRS, the Law Enforcement Officers Killed and Assaulted (LEOKA), and the Hate Crime Statistics"; and the Association of State UCR Programs (ASUCRP).

UCR Program standards (1.3). States have a state UCR Program that collects data for the state's LEAs and reports it to the FBI's UCR Program; federal, territorial, and tribal agencies may also institute UCR Programs. "The following are the standards under which a UCR Program must operate":

1. "A UCR Program must conform to the FBI's UCR Program submission standards, definitions, specifications, and required deadlines."
2. "A UCR Program must establish data integrity procedures and have personnel assigned to assist contributing agencies in quality assurance practices and crime reporting procedures."
3. "A UCR Program's submissions must cover more than 50 percent of the LEAs within its established reporting domain and be willing to cover any and all UCR-contributing agencies that wish to use the UCR Program from within its domain. (An agency that wants to become a UCR Program must be willing to report for all the agencies within the state.)"
4. "A UCR Program must furnish the FBI's UCR Program with all of the UCR data collected by the LEAs within its domain."

Related statements:

- "These standards do not prohibit a state from gathering other statistical data beyond the national collection. Data integrity procedures should include crime trend assessments, offense classification verification, and technical specification validation."
- The FBI, for its part, edits and reviews submissions for completeness and quality; contacts contributors when necessary; requests individual agency information from the contributing UCR Program when necessary; assesses the validity of reported data by providing a Quality Assurance Review (QAR); coordinates training with the contributing UCR Program; and sends UCR Program Quarterly documents that clarify policies and procedures.
- Direct contributors are LEAs that submit data directly to the FBI without submitting it first to a state UCR Program. The FBI allows this "on a case-by-case basis and, where applicable, with the state UCR Program's permission."
- If a state or other UCR Program does not comply with the standards, "the FBI may reinstitute a direct collection of data submissions from LEAs within the FBI's UCR Program domain."

## Jurisdiction: which agency reports an incident (sections 1.4 and 1.5)

Purpose: "to depict the nature and amount of crime in a particular community." To ensure LEAs with overlapping jurisdictions "are not reporting duplicate data (offense or arrest)", the manual gives four guidelines:

1. "Federal, state, county, city, university and college, and tribal, LEAs should report offenses that occur within their jurisdictions."
2. "When two or more federal, state, county, city, university and college, or tribal LEAs are involved in the investigation of the same offense, the agency with investigative jurisdiction based on federal, state, local, and tribal law and/or applicable interagency agreements or memorandums of understanding should report the offense. If there is uncertainty as to the lead or primary agency, the agencies must agree on which agency should report the offense. If an incident involves a federal or tribal only offense and a city, university or college, county, or state LEA is involved, the federal or tribal agency will report the federal/tribal only offense (denoted with *); and the local agency will report as previously directed."
3. "LEAs will report only those arrests made for offenses committed within their own jurisdictions."
4. "The recovery of property should be reported only by the LEA that first reported it missing and/or stolen, regardless of which agency recovered it."

Situations the manual works through:

- Own department: "As a rule, cities with their own police departments report their own crime data."
- Combined reporting: "smaller locales may combine their crime data with larger agencies (e.g., sheriffs' offices and state police) for reporting purposes. This practice most often occurs in rural or unincorporated areas employing constables, town marshals, or other officers who infrequently report offenses."
- Contract policing: "In cases where the county sheriff or state police has a contract to provide LE services for an incorporated city, the sheriff or state police will continue to report incidents occurring within the boundaries of these cities. These reports should reflect the geographic location of where the incident occurred by use of the city's Originating Agency Identifier (ORI)."
- Assisting agencies: where a federal LEA, the sheriff, or the state police assists a local police department in investigating crimes committed within the city limits, "the city police department should report the offenses unless there is a written or oral agreement specifying otherwise." <!-- VERIFY: the source sentence is garbled ("a federal LEA, the sheriff, or state police, or will assist a local police department"); read as the three agency types assisting the local department. nibrs_usermanual_2023_0.txt lines 630-634 -->

Referrals from other agencies (1.5), in full: "If a reporting agency refers the investigation of an incident to another federal, state, local, or tribal agency after submitting the data to the FBI's UCR Program, the original reporting agency must delete its report. The agency receiving the referral would then report the incident as if it were an original submission."

## Definition of an incident (section 2.1)

Context (section 2): "Participation in NIBRS requires LEAs to report certain facts about each criminal incident coming to their attention within their jurisdictions. In most cases, officers capture the data through an incident report when a complainant first reports the crime."

Definition: "For NIBRS, the FBI's UCR Program defines an incident as one or more offenses committed by the same offender, or group of offenders acting in concert, at the same time and place."

### Acting in Concert

- Rule: "Acting in Concert requires all the offenders to actually commit or assist in the commission of all of the crimes in an incident. The offenders must be aware of, and consent to, the commission of all the offenses; or even if nonconsenting, their actions assist in the commission of all the offenses."
- Why it matters: "NIBRS considers all of the offenders in an incident to have committed all of the offenses in an incident. The arrest of any offender will clear all of the offenses in the incident."
- When to split: "If one or more of the offenders did not act in concert, then the LEA should report more than one incident."

### Same Time and Place

- Rule: "The fundamental concept of Same Time and Place presupposes that if the same person or group of persons committed more than one crime and the time and space intervals separating them were insignificant, all the crimes make up a single incident. Normally, the offenses must have occurred during an unbroken time period and at the same or adjoining locations."
- Continuing activity: "However, incidents can also be comprised of offenses which, by their nature, involve continuing criminal activity by the same offenders at different times and places if, LE deems the activity to constitute a single criminal transaction."
- Effect: "the application of the concept determines whether LEAs should report the crimes as individual incidents or as a single incident comprised of multiple offenses."

### Hierarchy Rule

"In Summary Reporting System (SRS), LEAs used the concept of Same Time and Place to determine whether they should apply the Hierarchy Rule to a group of crimes. The agency reported only the crime highest in the hierarchy. Though NIBRS does not follow the Hierarchy Rule, LEAs must still apply the concept of Same Time and Place to determine whether a group of crimes constitutes a single incident."

### The manual's examples

"It is impossible to provide instructions to cover all situations."

| Example | Facts | NIBRS result | Reason given |
|---|---|---|---|
| 1, Acting in Concert | During a robbery in a bar, one offender began to rape a victim. The other offender told the rapist to stop and only rob the victim. | One incident with two offenses (Robbery and Rape). Both offenders are connected to the victim through the offense of Robbery and Rape. | "Although the other robber did not consent to the Rape, by displaying a gun he prevented someone from coming to the victim's assistance and thereby assisted in the commission of the crime." |
| 2, Acting in Concert | A domestic argument escalated to an aggravated assault during which the husband began beating his wife. The wife, in her own defense, shot and killed her husband. The responding officer submitted one incident report. | Two separate incidents: one involving the aggravated assault perpetrated by the husband and a second involving the killing. | "the husband could not have been acting in concert with the wife in his own killing." The manual adds: "This would allow the maintenance of the original incident number for record keeping purposes at the local level and simultaneously satisfy reporting requirements for NIBRS." |
| 3, Acting in Concert | Two offenders robbed a bar, forcing the bartender to surrender money from the cash register at gunpoint, and took money and jewelry from three customers. One robber, searching for more customers to rob, found a female customer in the rest room and raped her there without the knowledge of the other offender. When the rapist returned, both robbers left. | Two incidents, each with one offense: one involving Robbery and the other involving Rape. | "the offenders were not acting in concert in both offenses." |
| 4, Same Time and Place | Over a period of 18 months, a computer programmer working for a bank manipulated the bank's computer and systematically embezzled $70,000. | A single incident involving the crime of Embezzlement. | "The continuing criminal activity against the same victim constituted a single incident". |

## Classifying offenses (section 2.2)

### Report every distinct Group A offense, up to ten

- "For NIBRS, LEAs must report all Group A offenses, up to ten, within a particular incident. For example, an incident can include the crimes of Rape, Motor Vehicle Theft, and Kidnapping/Abduction."
- "LEAs must ensure that each offense is reported as a separate, distinct crime and not just a part of another offense."
- Example: "every Robbery includes some type of assault, but because the assault is an element integral to the crime of Robbery, the LEA should report only Robbery. However, if during a Robbery, the offender forces the victim to engage in sexual relations, then the LEA should report both Robbery and Rape, since forced sexual intercourse is not an element of the crime of Robbery."

### Lesser included and mutually exclusive offenses

- "Lesser included offenses are offenses where one offense is an element of another offense and cannot be reported as having happened to the victim along with the other offense." The Robbery/assault example above is the manual's illustration.
- "Mutually exclusive offenses are offenses that cannot occur to the same victim according to UCR Definitions." Example: "a Murder and an Aggravated Assault cannot occur to the same victim."
- For the detailed combinations the manual refers to the list of Offense Definitions in its section 2.4 and to the NIBRS Technical Specification, Data Element 24 (Victim Connected to UCR Offense Code).

### When to classify, and on whose findings

"LE should classify and report offenses after they complete the preliminary investigation of a call for service or a complaint." Agencies "should report only offenses known to LE, not the findings of a court, coroner, jury, or prosecutor."

### State statute versus UCR definition

Sections 2.1 to 2.3 do not state this rule. It is in the opening of section 2.4, "Offense Definitions" (outside the sections this file condenses; source lines 1099-1125):

- "the Program did not intend for LEAs to use NIBRS offense definitions for charging persons with crimes. Instead, LEAs should use the definitions to translate crime into the common UCR language used throughout the United States."
- "If a state statute for an offense includes additional offenses not fitting the NIBRS offense definition, the LEA should report the nonconforming offenses according to its NIBRS offense classifications. For example, some states worded their larceny statutes so broadly as to include the crime of Embezzlement. If an offender perpetrates Embezzlement within such a state, LE should report the offense via NIBRS as Embezzlement, not Larceny/Theft."

### Group A versus Group B

- "LEAs must also classify the offenses within an incident as Group A offenses or Group B offenses. Though some state and local RMSs require the same level of reporting for all offenses, NIBRS requires differing levels of detail in reporting Group A and Group B offenses."
- "LEAs must report both incidents and arrests for Group A offenses, and they must report only arrests for Group B offenses."
- "The Group A offenses are the more serious crimes such as Murder, Rape, Robbery, etc. Group B offenses tend to be minor in nature, such as Curfew/Loitering/Vagrancy Violations, Disorderly Conduct, Driving Under the Influence, etc." The assignment of each offense to a group is in the section 2.3 listing.
- "NIBRS contributors should use the following criteria to determine if a crime should be designated as a Group A offense":
  - "The seriousness or significance of the offense."
  - "The frequency or volume of its occurrence."
  - "The prevalence of the offense nationwide."
  - "The probability LE becomes aware of the offense."
  - "The likelihood LE is the best channel for collecting data regarding the offense."
  - "The burden placed on LE in collecting data on the offense."
  - "The national statistical validity and usefulness of the data collected."
  - "The FBI's UCR Program responsibility to make crime data available not only to LE but to others having a legitimate interest in it."

### Traffic offenses

"The UCR Program does not collect information on traffic offenses (e.g., parking and moving violations) except for Driving Under the Influence, Hit and Run (of a person), and Vehicular Manslaughter."

### Offenses of General Applicability (conspiracy, aiding/abetting, solicitation and the like)

- The list: "The Offenses of General Applicability are Accessory Before/After the Fact, Aiding/Abetting, Conspiracy to Commit, Enticement, Facilitation of, Solicitation to Commit, Threat to Commit." Attempt is not in this list; attempts follow the separate rule in the next subsection.
- Rule when the substantive offense is Group A: "Unless it is a component of a Group A offense (e.g., Human Trafficking) when an offense includes one of the Offenses of General Applicability (i.e., words, phrases, or a similar variation thereof), LEAs should report the offense as the Group B offense 90Z—All Other Offenses if the substantive offense is a Group A offense."
- Rule when the substantive offense is Group B: "If it involves a Group B offense, LEAs should report the offense in the appropriate Group B category."
- Example 1: "An LEA arrested three members of a motorcycle gang for conspiracy to commit Murder. The LEA should submit three Group B Arrest Reports with the UCR Arrest Offense Code entered as 90Z = All Other Offenses."
- Example 2: "An LEA arrested five liquor store owners for conspiring to avoid paying local liquor taxes. The LEA should submit five Group B Arrest Reports with the UCR Arrest Offense Code entered as 90G = Liquor Law Violations."

### Attempted crimes

- "LEAs should report attempted crimes the same as the substantive offense, with the data value A = Attempted in Data Element 7 (Offense Attempted/Completed)."
- "Agencies should report attempted murders as Aggravated Assaults, and all assaults should be reported as C = Completed."
- Example 3: "A witness observed and scared away two unknown teenagers who were trying to set fire to an abandoned building. The LEA should submit a Group A Incident Report that indicated the UCR Offense Code as 200 = Arson and the offense was Attempted."

### Crimes Against Persons, Property, and Society, and what is counted

"Each NIBRS offense belongs in one of three categories: Crimes Against Persons, Crimes Against Property, and Crimes Against Society."

| Category | Manual's description | Manual's examples | What is counted |
|---|---|---|---|
| Crimes Against Persons | "those offenses whose victims are always individuals" | Murder, Rape, Assault | "one offense for each victim of a Crime Against Person" |
| Crimes Against Property | "The object of Crimes Against Property ... is to obtain money, property, or some other benefit." | Robbery, Bribery, Burglary | "one offense for each distinct operation of a Crime Against Property (except for Motor Vehicle Theft, where one offense is counted for each stolen vehicle)" |
| Crimes Against Society | They "represent society's prohibition against engaging in certain types of activity." | Animal Cruelty, Drug Violations, Gambling, Prostitution | "one offense for each Crime Against Society" |

The listings of Group A and Group B offenses indicate the category of each offense.

### Hotel Rule and multiple premises

Sections 2.1 to 2.3 do not state a hotel or multi-premises rule. The manual's Hotel Rule is in section 2.4 under 220 = Burglary/Breaking and Entering and in section 4.4 under Data Element 10 (outside the sections this file condenses; source lines 1290-1316 and 4498-4527). Its core, because it decides one incident versus several:

- "The Hotel Rule applies to burglaries of hotels, motels, lodging houses, or other places where lodging of transients is the main purpose."
- Single incident: "If a number of units under a single manager are the object of a Burglary and the manager, rather than the individual tenants/renters, will most likely report the offenses to the police, the agency should report the Burglary to the FBI's UCR Program as a single incident. Examples are burglaries of multiple rental hotel rooms, rooms in "flop" houses, rooms in a youth hostel, and units in a motel."
- Separate incidents: "If multiple occupants rent or lease individual living or working areas in a building for a period of time, which would preclude the tenancy from being classified as transient, and the occupants would most likely report the individual burglaries separately, the reporting agency should submit the burglaries as separate incidents." Examples: multiple apartments in an apartment house, offices of a number of commercial firms in a business building, offices of separate professionals within one building, and rooms in a college dormitory.
- "In NIBRS, the Hotel Rule includes rental storage facilities such as mini-storage and self-storage buildings." Data Element 10 (Number of Premises Entered) is used if the offense is 220 = Burglary/Breaking and Entering and either 14 = Hotel/Motel/Etc. or 19 = Rental Storage Facility is entered into Data Element 9 (Location Type); the total number (up to 99) of rooms, units, suites, storage compartments, etc. entered is reported (01-99). Otherwise the element is left blank.
- Example: "A burglar forcibly entered 11 rented storage compartments in a self-storage building. The owner/manager of the building reported the incident to the police." Enter 220 in Data Element 6, 19 = Rental Storage Facility in Data Element 9, and 11 in Data Element 10.

### Offense codes

- "In NIBRS, there are 81 three-digit UCR offense codes; one for each of the 71 Group A and 10 Group B offenses."
- Group A codes "were generally derived from the four-digit NCIC Uniform Offense Classification Codes". The first two characters of the NCIC code of certain offenses are the first two characters of the UCR Offense Code; the third character "is designated as either a zero (0) or an alphabetic character (A, B, C, etc.) to reference a subcategory of the crime category." Example: "the NCIC code for Simple Assault is 1313, and the NIBRS Offense Code is 13B".
- Exceptions to the Group A coding convention, as the manual lists them:
  1. "The NCIC Offense Code for Statutory Rape is 1116, but the NIBRS Offense Code is 36B = Statutory Rape."
  2. "The NCIC Offense Code for Fondling (of child) is 3601, but the NIBRS Offense Code is 11D = Fondling."
  3. "The NCIC Offense Code and NIBRS Offense Code for Espionage* is 103, Treason* is 101."
  4. "The NIBRS Offense Code for Violation of National Firearm Act of 1934* is 521; there is no NCIC Offense Code."
  5. "The NIBRS Offense Code for Weapons of Mass Destruction* is 522; there is no NCIC Offense Code."
  6. "The NCIC Offense Code for Explosives* is 5204-5206; 5211, but the NIBRS Offense Code is 526 Explosives*."
- Group B codes: "NIBRS assigned a separate numbering series to the 10 Group B crime categories consisting of 10 Group B offenses. The numbering series used 90 for the first two characters of each Group B offense and designated an alpha character for the third position."

## Group A and Group B offense listing (section 2.3)

The current authoritative code list is Appendix A of the 2025.0 Technical Specification, in `offense-codes.md` in this folder. The manual's table is not reproduced here; only its counts and explanatory text are.

Group A:

- "There are 28 Group A offense categories made up of 71 Group A offenses."
- The categories are listed in alphabetical order. For each offense the listing gives the NIBRS Offense Code, "an indication of whether it is a Crime Against Person, Crime Against Property, or Crime Against Society", and the NCIC Offense Code it is based on (when applicable).
- Table footnote: "*Denotes offenses for federal and tribal LEA reporting only".
- 09C Justifiable Homicide is listed under Homicide Offenses with "Not a Crime" in the Crime Against column.
- 11B Sodomy and 11C Sexual Assault With An Object each carry the annotation "*Converts to 11A" in the code column. <!-- VERIFY: "Sodomy*" and "Sexual Assault With An Object*" are printed with asterisks; the asterisk is read here as pointing to the "*Converts to 11A" annotation in the code cell, not to the table footnote about federal and tribal reporting. nibrs_usermanual_2023_0.txt lines 1034-1039 and 1054 -->
- 11D is named "Fondling" in the manual (see the note at the top of this file).

Group B:

- "There are 10 Group B offense categories. They encompass all the crimes for which the FBI's UCR Program collects data that are not considered Group A offenses."
- The categories are listed in alphabetical order with the NIBRS Offense Code and the NCIC Offense Code (when applicable). The Group B listing has no Crime Against column.
- The same footnote applies: "*Denotes offenses for federal and tribal LEA reporting only".

## Report types and segments (sections 3 and 3.1 to 3.3)

"In NIBRS, LEAs use three types of electronic submissions to forward data to the FBI":

- "The Group A Incident Report provides all the information about Group A offenses using up to six data segments Administrative, Offense, Property, Victim, Offender, and Arrestee."
- "The Group B Arrest Report supplies data concerning each arrestee for a Group B offense via the arrestee segment."
- "The Zero Report, which indicates no criminal activity occurred within an agency's jurisdiction during a given month."

Across the segments there are "58 established data elements (i.e., data fields within each segment)".

### Group A Incident Report (3.1)

- Initial report: "An initial Group A Incident Report contains an Administrative Segment, Offense Segment(s), Property Segment(s) (if applicable), Victim Segment(s), and Offender Segment(s)."
- Arrest known at first submission: "If the reporting agency arrests an offender by the time it submits the initial report, it may also include one or more Arrestee Segments."
- Arrest after first submission: "the agency should submit the Arrestee Segment(s) as an update to the initial report."
- Arrest with no prior incident report: "If LE arrests an offender for a Group A offense for which it did not previously submit an initial incident report (e.g., an on-view arrest), the agency must create and submit a Group A Incident Report that provides not only the Arrestee Segment but also the Administrative, Offense, Property (if applicable), Victim, and Offender Segments. In other words, an agency cannot submit an Arrestee Segment for a Group A offense without the other segment information."
- Warrants: "Sometimes courts apply for warrants without notifying LEAs of the details of the crime (e.g., bench warrant and warrant of arrest situations). As often as possible, LEAs should obtain the information regarding such crimes and report it in Group A Incident Reports or Group B Arrest Reports, depending on whether the crimes are Group A or Group B offenses."

| Segment | Purpose | How many | Other rules stated |
|---|---|---|---|
| Administrative | "administrative data that applies to the entire incident report (e.g., the identifying number assigned to the incident and the date and hour the incident occurred)" | "a single Administrative Segment for each reported incident" | "NIBRS Data Element 1 (ORI Number) and Data Element 2 (Incident Number) link the Administrative Segment to the Offense, Property, Victim, Offender, and Arrestee Segments in each incident." |
| Offense | "identifies and describes the types of offenses involved in the incident (e.g., 200 = Arson, 40A = Prostitution)" | One "for each of the (up to) ten most serious (as determined by the agency) Group A offenses in the incident". "Each Group A Incident Report must contain at least one Offense Segment." | "Even though there may have been more than one victim of a particular crime, the reporting agency should submit only one Offense Segment for each reported UCR Offense Code." |
| Property | "describes the type, value, and, in cases of drug seizures, quantity of property involved in the incident" | "a separate Property Segment for each type of property loss/etc." (burned; counterfeited/forged; destroyed/damaged/vandalized; recovered; seized; and/or stolen/etc.). "the agency may report up to ten types of property (e.g., aircraft, alcohol, and automobiles) for each type of property loss/etc." | "Agencies should report Property Segment(s) only when an incident involves a Crime Against Property offense, a Kidnapping/Abduction offense, Drug Narcotic Offenses, or Gambling Offenses." |
| Victim | "information about each of the victims involved in the incident (e.g., his/her age, sex, race, and ethnicity)" | "a separate Victim Segment for each of the (up to 999) victims involved in the incident. At least one Victim Segment must be in each Incident Report." | Data Element 24 (Victim Connected to UCR Offense Code) links each victim to the Offense Segment(s). |
| Offender | "captures data about each of the offenders in the incident (e.g., his/her age, sex, race, and ethnicity)" | "a separate Offender Segment for each of the (up to 99) offenders involved in the incident." "There must be at least one Offender Segment in each incident report." | "If the reporting agency knows nothing about the offenders—i.e., no one saw the offenders, there were no suspects, and the number of offenders is unknown—then the agency should enter 00 = Unknown as the data value for Data Element 36 (Offender Sequence Number), and leave Data Elements 37 through 39A blank." |
| Arrestee | "used to report the apprehension of the person(s) arrested for committing the crime(s) reported in the Group A Incident Report, the offense for which he or she was arrested, and the arrestee data (e.g., his/her age, sex, race, and ethnicity)" | "an Arrestee Segment for each of the (up to 99) arrestees who were involved in the incident." | "if there were no arrestees, the agency should not submit this segment." |

Offense Segment example: "in the same incident, an offender assaulted two people by threatening them with a handgun. The reporting agency should submit only one Offense Segment with 13A = Aggravated Assault entered into Data Element 6 (UCR Offense Code). In addition, the agency should submit two Victim Segments and enter 13A = Aggravated Assault into Data Element 24 (Victim Connected to UCR Offense Code), to link the two victims to this Offense Segment."

Limits stated in these sections, in one place:

| Item | Limit |
|---|---|
| Group A offenses reported per incident | up to 10 (the ten most serious, as determined by the agency) |
| Offense Segments | at least 1; one per reported UCR Offense Code |
| Administrative Segments | exactly 1 per incident |
| Property Segments | one per type of property loss/etc.; up to 10 types of property for each type of property loss/etc. |
| Victim Segments | at least 1; up to 999 |
| Offender Segments | at least 1; up to 99 |
| Arrestee Segments | none if no arrestees; up to 99 |
| Data Element 12 (Type Criminal Activity/Gang Information) | up to three types of activity for each offense |
| Established data elements | 58 |

### Group B Arrest Report (3.2)

- "The Group B Arrest Report describes only the circumstances of the arrest, the Group B arrest offense, and the arrestee data (e.g., his/her age, sex, race, and ethnicity). This report does not include incident data since agencies report only arrests for Group B offenses."
- "Reporting agencies should submit a separate Group B Arrest Report for each arrestee."
- Group B arrest that clears a Group A incident: "If an arrest for a Group B offense results in the clearance of a previously submitted Group A Incident Report, the reporting agency should submit an Arrestee Segment as an update to the previously submitted Group A Incident Report. The agency should enter the appropriate Group B offense code as the data value for Data Element 45 (UCR Arrest Offense Code) of the Arrestee Segment of the Group A Incident Report."
- Example: "on August 1, 2018, an LEA arrested a man for DUI, a Group B offense. The arresting agency determined he was also wanted for a previously reported robbery, a Group A offense, which occurred on March 23, 2018. Instead of submitting a Group B Arrest Report, the reporting agency should submit an Arrestee Segment as an update to the previous Group A Incident Report with 90D = Driving Under the Influence as the data value for Data Element 45."

### Zero Report (3.3)

- "On occasion, a small reporting agency may have no crime, arrests, or recovered property to report for a given month. In such instances, reporting agencies should use the Zero Report."
- Why: "it establishes no crime occurred in the jurisdiction rather than the LEA reported no crime information."
- Override: "If an agency submits a Zero Report for a given month and subsequently enters a Group A Incident Report, a Group B Arrest Report, or an Arrestee Segment for the month, the submission will override the Zero Report."

## Report modifications: clearances and updates (section 3.4)

### Clearing incidents

- "In NIBRS, LEAs clear incidents rather than individual offenses. This means a clearance by arrest or exceptional means of one offense in a multiple-offense incident clears the entire incident."
- "Therefore, the first Arrestee Segment reported in connection with an incident automatically clears the incident."
- "However, an agency cannot clear an incident by exceptional means if it was already cleared by arrest (i.e., the agency previously submitted an Arrestee Segment)."
- From section 2.1: "The arrest of any offender will clear all of the offenses in the incident."

### Updating incidents

- Mechanism: "The flexibility of NIBRS provides for updating reports by adding, modifying, and deleting data."
- Policy: "an agency should update a report only if the change would substantially alter the report's statistical significance. More specifically, if a subsequent event materially affects the report, or if the LEA made a serious error when it submitted the original report, the LEA will need to update the report."
- Consistency: "Anytime an agency updates a report, the agency should resubmit the report so the data are the same at all levels—federal, state, county, city, university and college, and tribal."
- Requires an update: "the discovery of an additional unreported offense, victim, and/or offender; a subsequent arrest or exceptional clearance; discovery of a significant amount of unreported property loss; the recovery of stolen property; or the incorrect entry of important data, such as the offense code, the victim's or arrestee's sex or race, etc."
- Does not require an update: "the agency learning the exact age of the offender (e.g., 22) after reporting an age range (e.g., 20-25); the agency learning the true value of stolen property (e.g., $958) after reporting the approximate cost (e.g., $1,000); or the agency learning, besides suffering a severe laceration previously reported, the victim also suffered internal injury."
- Updating more than required: "An agency participating in NIBRS may, of course, update more data than is required by the FBI's UCR Program policy. If a reporting state UCR Program (or a direct agency participant) updates a record in its RMS, it should also submit the updated record for the national file."
- Where the mechanics are: the NIBRS Technical Specification, the NIBRS Extensible Markup Language (XML) Developer's Guide, or the NIBRS Information Exchange Package Documentation (IEPD). The manual calls these "companion documents to the NIBRS User Manual" that "define the requirements sets (data elements) used to submit data for NIBRS."

### Modifications stated elsewhere in these sections

- Arrest after the initial report: submit the Arrestee Segment(s) as an update to the initial report (3.1).
- Group B arrest that clears a Group A incident: Arrestee Segment update with the Group B code in Data Element 45 (3.2).
- Recovered property: reported "only by the LEA that first reported it missing and/or stolen, regardless of which agency recovered it" (1.4).
- Referral to another agency after submission: "the original reporting agency must delete its report" and the receiving agency reports "as if it were an original submission" (1.5).
- A later Group A Incident Report, Group B Arrest Report or Arrestee Segment for a month overrides that month's Zero Report (3.3).
- Data reported under SRS before an agency's NIBRS start date: see "Implementation procedures" below.

## Data elements and data values (sections 4 and 4.1 to 4.3)

- Data element (4.1): "A data element is the smallest named item of data that conveys meaningful information or condenses a lengthy description into a short code." There are 58 established data elements (data fields) within the segments of the Group A Incident Report and in the Group B Arrest Report.
- Mandatory, conditional, optional (4.2): "LEAs must report some data elements that are required in order to have a complete/valid data submission, i.e., they are mandatory. Other data elements are conditional based on the data values submitted for the other data elements. Other data elements are optional and can be reported to the FBI at the discretion of the agency." The per-offense lists are in `mandatories.md`.
- Data value (4.3): "A data value is a characteristic of an object (such as the sex of a person) or a parameter of a data element (such as 2015 – Current Year)." Section 2.2 puts it as "a specific characteristic or type of field being reported that has an assigned code, e.g., M = Male or F = Female".
- Format: "Although some data values require a specific format, most are codes from an approved list, each followed by an equal sign (=) and the actual value." Example: "for Data Element 3 (Incident Date), the specific format for the data value is YYYYMMDDHH."
- Allowed values differ by element: "For Data Element 27 (Sex of Victim), agencies may enter one of the codes M = Male, F = Female, or U = Unknown to describe the gender of the victim; but for Data Element 48 (Sex of Arrestee), agencies may enter only M = Male or F = Female to describe the sex of the arrestee."
- Most specific value wins: "If more than one of the data values associated with a data element could apply to the situation, agencies should use the most specific one." Example: "in Data Element 9 (Location Type), a 7-Eleven store could be described as 05 = Commercial/Office Building, 07 = Convenience Store, or 12 = Grocery/Supermarket. Because 07 = Convenience Store is the most specific description, reporting agencies should use this code."
- Multiple values: "In some instances, data elements allow for the entry of more than one data value." Example: "Data Element 12 (Type Criminal Activity/Gang Information) allows LEAs to report up to three types of activity for each offense. If, in a drug case, the offenders grew marijuana and distributed it by having children sell it at school, the data values of C = Cultivating/Manufacturing/Publishing, D = Distributing/Selling, and E = Exploiting Children should be entered."
- Further requirements and specifications are in the NIBRS Technical Specification and the NIBRS XML Developer's Guide.

## Processes and procedures (section 5)

### Implementation procedures (5.1)

- Scope: "current management considerations at the agency (both UCR Program and local LEA) and national levels for implementing conversion from the SRS to an incident-based reporting (IBR) system."
- SRS alongside NIBRS: "In the interim, submitting the SRS along with NIBRS data is required until an agency is fully certified for NIBRS reporting. Following transition of the UCR Program to a NIBRS-only data collection (that is, January 1, 2021), LEAs will no longer be required to submit SRS data during the certification process." <!-- VERIFY: other paragraphs of section 5 still say to keep sending SRS data until certified ("the agency should continue to send SRS data until the FBI certifies that the agency is a NIBRS data contributor"; "it is essential that they continue to submit SRS data along with their NIBRS data submitted for certification"). The manual does not reconcile these with the January 1, 2021 statement. nibrs_usermanual_2023_0.txt lines 6875-6878, 6898-6903 and 6966-6967 -->
- First submissions are test data: when an agency has implemented an IBR system that meets the criteria in the UCR NIBRS IEPD or NIBRS Technical Specification, it begins submitting data, and CLESU evaluates the data against the standards in 5.2. "The FBI considers all data from these NIBRS submissions as "test data" as the data are not included in the official FBI UCR Program database until all processing problems are resolved."
- Automation before testing: "The agency must ensure that it has automated procedures (e.g., error handling, identifying incidents it will submit) in place before testing with the FBI's UCR Program."
- Converting from SRS: "To resolve data processing issues, the agency may need to make several submissions to complete the testing phase. During this time, the agency should continue to send SRS data until the FBI certifies that the agency is a NIBRS data contributor. If this is not feasible, the agency must make specific arrangements with the FBI to avoid data loss in SRS. Once the agency has met each criterion of the NIBRS certification process, the FBI will provide a date when the agency will begin to officially initiate NIBRS submissions. After that date, the agency will no longer need to submit data via SRS."
- No duplicate submission of pre-conversion crime: agencies "must ensure they do not submit NIBRS data for crime data collected prior to converting to NIBRS (previously reported via SRS). For example, if an agency begins NIBRS reporting in June, the agency must ensure they do not report data for months before June via NIBRS."
- Updates to pre-conversion data: "The only updates to SRS data prior to an agency's NIBRS conversion are exceptional clearances, arrests, and recovered property. The FBI established guidelines regarding how to report exceptional clearances, arrests, and recovered property in those instances when the agency does not maintain the original incident report. With the official start of NIBRS reporting for an agency, supplemental reporting will occur for previously submitted crime data in SRS."
- Start date: "The UCR Program should ensure an agency begins NIBRS submissions only on the first day of a given month; LEAs must not begin NIBRS submissions on any other day. This is the NIBRS reporting start date." The stated reason is to avoid agency and FBI systems processing both SRS and NIBRS data for one month "(e.g., May 1-18 for the SRS and May 19-31 for NIBRS)".
- Monitoring: the NIBRS coordinator administers the certification policy, tells an agency under review when it has attained certification or needs to take additional steps, and tracks the status of states and agencies in the process. "Following certification, states and agencies must maintain the data quality standards." The FBI's UCR Program maintains the state and agency NIBRS certification records.

### NIBRS certification process (5.2)

- Meaning: "The FBI's UCR Program deems a UCR Program or the LEA NIBRS Certified when the incident-based data they submitted for NIBRS certification has passed the NIBRS certification criteria. "NIBRS Certified" simply means the data submitted during the NIBRS certification process was consistent with FBI's UCR Program standards, and the FBI will accept NIBRS data submissions from the state UCR Program or the LEA and will be included in the national database."
- In addition to the criteria, "LEAs must also demonstrate their ability to comply with the four standards for state UCR Programs identified in Section 1.3". "The UCR Program considers these standards essential for NIBRS certification."
- "Until a UCR Program or LEA agency attains NIBRS-certified status, it is essential that they continue to submit SRS data along with their NIBRS data submitted for certification." (See the VERIFY note under 5.1.)

"The FBI uses the following criteria to grant a UCR program or LEA NIBRS certification":

| # | Criterion | Requirement | Numbers |
|---|---|---|---|
| 1 | System Appropriateness | "A UCR Program or LEA must provide evidence its NIBRS-reporting system is compatible with FBI's UCR Program system and follows NIBRS technical specifications." The applicant "must submit its incident-based system's description including submission structure, crime categories, segment relationships, number of offenses collected per incident, and data values allowed per data element. The FBI will review this document for program design and concept." | none |
| 2 | Update Capability and Responsiveness | "A UCR Program or LEA must demonstrate its ability to update submissions, meet deadlines, respond to FBI queries and requests, and correct errors received from the FBI's UCR Program in a timely manner." | "must, at a minimum, maintain a 2-year database of NIBRS submissions (retention period) and have the capability to update incidents from the previous calendar year." |
| 3 | Error Rate | "Data submissions must be logical and consistent. The FBI measures logic by the percentage of Group A Incident Report submissions containing an error. The FBI defines the error rate as the number of rejected reports over the number of reports submitted." The error definitions are in the NIBRS Technical Specification. | "The FBI requires a sustained error rate of 4 percent or less for three separate data submissions." |
| 4 | Statistical Reasonableness | "Data submissions must be statistically reasonable as a whole (in comparison to national trends). While the error rate assesses the existence of logical mechanical flaws in the data, it does not address data in the aggregate." | Evaluated "in terms of percent distribution, data trend, volume, and monthly fluctuations." No numeric threshold is given. |

### Quality Assurance Review (5.3)

- What it is: "The UCR QAR is an assessment of a federal/state UCR Program and its compliance to the FBI's UCR Program standards of reporting. This review is conducted to further ensure the accuracy of reported statistics to the FBI's UCR Program."
- Who and how often: "QARs are administered by the CJIS Audit Unit (CAU) of the FBI CJIS Division, on a triennial cycle of federal/state UCR Programs with law enforcement agencies (LEAs) reporting data according to NIBRS specifications."
- Where: "The QAR occurs remotely, requiring reviews to be conducted from the CJIS Division rather than on-site at the federal/state UCR Program and/or local LEA."
- Three phases:
  - Administrative Interview: "The CAU staff learns how the federal/state UCR Program and/or local LEA submits incidents and whether data submitted adhere to the FBI's UCR Program standards."
  - Data Quality Review: "Local LEAs incidents reported to the FBI's UCR Program are randomly selected for review by a computer-generated query. The CAU staff reviews LEA case file documentation to include the officer's narrative and any information deemed supplemental to determine compliance with the FBI's UCR Program standards."
  - Exit Briefing: the CAU staff summarizes the QAR findings from the administrative interview and the data quality review for the federal/state UCR Program and/or local LEA.
- Reporting: after these phases the CAU staff prepares the draft report, "known as the Review Findings letter", and emails it to the federal/state UCR Program manager and the CSO (the abbreviation is not expanded in section 5).
- Response window: "The federal/state UCR Program manager will be requested to respond within 60 days to any recommendations identified within the Review Findings letter. At that time, the draft Review Findings letter will be reissued as final by the CAU, to include the response received".
- "The CAU staff presents all final findings of federal/state UCR Programs to the UCR Subcommittee which meets twice a year."

### Training and education

- The FBI has trainers who provide instruction for LEAs participating in the FBI's UCR Program. They "are available via e-mail (ucrtrainers@leo.gov) to provide LEAs with answers to specific questions regarding classification, as well as other questions about the FBI's UCR Program."
- "The NIBRS coordinator assists agencies seeking NIBRS certification, works to increase NIBRS participation, and is available to answer questions or address issues. For assistance with NIBRS, email UCR-NIBRS@fbi.gov."
