# Texas duties an RMS has to support

What a Texas law enforcement agency must capture, keep confidential or report, who
receives it and when, with the statute to check. Crime reporting to DPS (NIBRS and the
Texas family violence, drug seizure and sexual assault segments) is in the
`nibrs-ucr-reporting` skill and is only cross-referenced here.

## How far to trust this file

Texas reorganized the front of the Code of Criminal Procedure in a non-substantive
recodification (H.B. 4504, 88th Legislature) effective 1 January 2025. Chapter 2 was
replaced by Chapters 2A (officers' powers and duties) and 2B (law enforcement
interactions with the public), Chapter 45 by 45A, and Chapter 55 by 55A. Older
documents, forms, training material and vendor specifications still cite the former
article numbers, so both are given where known.

The "Basis" column says how each row was established when this file was written
(November 2026):

- **Checked**: the article number and the stated duty were confirmed against a current
  published copy of the statute or the receiving agency's own guidance.
- **Recalled**: stated from general knowledge of Texas practice and not re-read. Treat
  the citation as a pointer for a search, not as authority.

The Legislature meets in odd-numbered years and changes these provisions often. Before
building to a deadline or a field list, read the current text at
statutes.capitol.texas.gov and the receiving agency's current instructions. Do not
quote an article number to a customer from this file alone.

## Contents

- [Reports and submissions](#reports-and-submissions)
- [Traffic stop data in detail](#traffic-stop-data-in-detail)
- [Confidentiality and release](#confidentiality-and-release)
- [Removal and retention](#removal-and-retention)
- [Texas definitions that differ from federal ones](#texas-definitions-that-differ-from-federal-ones)
- [Who is who](#who-is-who)

## Reports and submissions

| Duty | Recipient and channel | When | Statute | Basis |
|---|---|---|---|---|
| Crime reporting (NIBRS), plus Texas family violence, drug seizure and sexual assault data | DPS UCR program | Monthly | Gov't Code 411.042; Health and Safety Code 481.185 for drug seizures. See `nibrs-ucr-reporting/references/texas-reporting.md` | Checked |
| Arrest reporting for the state criminal history file | DPS Computerized Criminal History, by fingerprint submission. Each arrest gets an incident tracking number (TRN) with a suffix (TRS) per charge, which the prosecutor and court use to report what happened to it | Not later than the seventh day after the arrest, for Class B misdemeanors and above | Code Crim. Proc. ch. 66, art. 66.252 | Checked |
| Racial profiling report: motor vehicle stop data compiled for the previous calendar year, with a comparative analysis | Texas Commission on Law Enforcement (TCOLE), online through TCLEDDS; also the agency's governing body | By 1 March each year. TCOLE opens the window on 1 January | Code Crim. Proc. ch. 2B, arts. 2B.0053 (policy), 2B.0054 (officer's stop report), 2B.0055 (compilation and analysis). Formerly arts. 2.132 to 2.134 | Checked |
| Officer-involved injury or death (a peace officer discharges a firearm causing injury or death to another) | Office of the Attorney General, on the AG's form. The AG publishes each report | Not later than the 30th day after the incident | Code Crim. Proc. art. 2A.206. Formerly art. 2.139 | Checked |
| Injury or death of a peace officer (a person who is not an officer discharges a firearm and injures or kills an officer) | Office of the Attorney General, on the AG's form | Not later than the 30th day after the incident | Code Crim. Proc. art. 2A.207. Formerly art. 2.1395 | Checked |
| Custodial death (a person dies in custody, during arrest, or as a result of an officer's use of force) | Office of the Attorney General. Reports are available to the public apart from privileged portions | Not later than the 30th day after the death | Code Crim. Proc. art. 49.18 | Checked |
| Crash report (form CR-3) for crashes meeting the reporting threshold | Texas Department of Transportation, through the CRASH application or an approved electronic submission into the Crash Records Information System | Not later than the 10th day after the crash | Transportation Code 550.062; 43 Tex. Admin. Code 25.977 | Checked |
| Family violence written report whenever an officer investigates a family violence allegation or responds to a disturbance that may involve it | Kept by the agency; data also feeds the UCR family violence segment | At the time | Code Crim. Proc. art. 5.05. The report includes the names of the suspect and complainant, the date, time and location, visible or reported injuries, a description of the incident and its disposition, and the suspect's military status | Recalled |
| Missing child or missing person report | Entry into the state clearinghouse and NCIC | Immediately for a child or a person at risk; no waiting period | Code Crim. Proc. ch. 63 | Recalled |
| Sexual assault evidence kits | Crime laboratory, with each transfer recorded in the statewide tracking system | Statutory deadlines for taking possession and for submission to the lab | Gov't Code ch. 420 | Recalled |
| Asset forfeiture audit | Office of the Attorney General | Annual | Code Crim. Proc. ch. 59 | Recalled |
| Emergency detention of a person in mental health crisis | Notification of detention filed with the receiving facility | At the time | Health and Safety Code ch. 573 | Recalled |
| Sex offender registration (where the agency is the local registration authority) | DPS sex offender registry | On each registration event | Code Crim. Proc. ch. 62 | Recalled |

The Attorney General's office runs one online reporting system for custodial deaths,
officer-involved shootings and asset forfeiture.

## Traffic stop data in detail

A "motor vehicle stop" is an occasion on which a peace officer stops a motor vehicle
for an alleged violation of a law or ordinance. Chapter 2B has the officer report each
stop to the agency, and the agency compile, analyze and submit the data.

Elements carried over from former article 2.133 (the recodification was
non-substantive, but confirm against article 2B.0054 before finalizing a schema):

1. A physical description of any person operating the vehicle who is detained: gender,
   and race or ethnicity as stated by the person or, if the person does not state it,
   as determined by the officer to the best of the officer's ability.
2. The initial reason for the stop.
3. Whether the officer conducted a search, and whether the person consented.
4. Whether contraband or other evidence was discovered, and a description of it.
5. The reason for the search: contraband in plain view, probable cause or reasonable
   suspicion, or an inventory after towing or arrest.
6. Whether the officer made an arrest, and whether it was based on a Penal Code
   violation, a traffic law or ordinance violation, or an outstanding warrant, with the
   offense charged.
7. The street address or approximate location of the stop.
8. Whether the officer issued a verbal or written warning or a ticket or citation.
9. Whether the officer used physical force that resulted in bodily injury (as defined
   in Penal Code 1.07) during the stop.

Also required by the agency policy article: whether the officer knew the race or
ethnicity of the person before detaining them.

**Race or ethnicity categories for this report are the statute's own list:** Alaska
native or American Indian; Asian or Pacific Islander; black; white; Hispanic or Latino.
It is one combined list, which differs from the NIBRS and NCIC pattern of a race code
plus a separate ethnicity code. Keep a dedicated picklist for it.

Other points from the same chapter and the Sandra Bland Act (S.B. 1849, 2017):

- The annual report may not include identifying information about the officer or the
  person stopped.
- The agency's analysis compares stops and outcomes across racial and ethnic groups,
  examines searches and contraband found, and reports on racial profiling complaints.
- The agency must educate the public about its compliment and complaint process, and
  each ticket, citation or warning is to carry the telephone number, mailing address
  and e-mail address for making a compliment or complaint. This affects the printed
  citation and warning templates (Recalled; confirm in article 2B.0053).
- TCOLE publishes the exact tabulation it collects. Build the annual output to match
  TCOLE's current form, field for field.

Design: capture the nine elements on every stop record, whether the stop ends in a
citation, a written warning, an arrest or nothing. In this codebase the natural home is
a stop-data component shared by `Citation` and a future stand-alone stop or warning
record, with the annual tabulation as a query over both.

## Confidentiality and release

| Topic | Rule in brief | Statute | Basis |
|---|---|---|---|
| Public Information Act | Governmental records are public unless an exception applies. An agency that wants to withhold must generally ask the Attorney General for a decision within ten business days of the request | Gov't Code ch. 552; 552.301 | Recalled |
| Law enforcement exception and basic information | Information whose release would interfere with detection, investigation or prosecution, and information about cases that did not end in conviction or deferred adjudication, may be withheld. The exception is discretionary. Basic information about an arrested person, an arrest or a crime must still be released: the kind of information on the front page of an offense or arrest report, including a detailed description of the offense and the identity of the complainant, wherever in the report it sits | Gov't Code 552.108, 552.108(c); *Houston Chronicle Publishing Co. v. City of Houston* | Checked |
| Motor vehicle record information | Driver licence numbers, plate numbers and similar information are confidential | Gov't Code 552.130 | Recalled |
| Social security numbers | May be redacted without asking for a ruling | Gov't Code 552.147 | Recalled |
| Victim pseudonyms | A victim of a sexual offense, stalking, family violence or trafficking may choose a pseudonym to be used instead of their name in all public files and records about the offense, including police reports, press releases and court records. The victim completes the Attorney General's pseudonym form and returns it to the investigating agency, which substitutes the pseudonym in its records and keeps the form confidential | Code Crim. Proc. ch. 58 (for example arts. 58.102, 58.103, 58.152, 58.202) | Checked |
| Address confidentiality program | Participants use a substitute address issued through the Attorney General | Code Crim. Proc. ch. 58, subch. B | Checked |
| Juvenile law enforcement records | Confidential; not open to the public; kept separate from adult records, and if electronic, accessible only under controls separate and distinct from those for adult records. Listed exceptions include the child and parent and other juvenile justice agencies | Family Code 58.008 | Checked |
| Body-worn camera recordings | The agency must have a policy covering activation, retention (at least 90 days), storage, access and release. A requester must give the date and approximate time, the location and the name of a person recorded. Recordings documenting deadly force or related to an investigation of an officer are generally not releasable until the matter is concluded, and recordings in private spaces have further limits | Code Crim. Proc. ch. 2B, subch. C (arts. 2B.0101 and following; policy in 2B.0106; release in 2B.0112). Formerly Occupations Code ch. 1701, subch. N | Checked for location, policy and the 90-day minimum; release details Recalled |
| Crash reports | Releasable only to people and entities listed in the statute, such as those involved, their insurers and legal representatives | Transportation Code 550.065 | Recalled |
| Complaints against officers | A complaint must be in writing and signed by the complainant, and a copy given to the officer, before disciplinary action can be based on it | Gov't Code 614.022, 614.023 | Recalled |
| Discovery | The state must produce offense reports, statements and other material to the defence as soon as practicable after a request, with a continuing duty. Agencies must give the prosecutor everything | Code Crim. Proc. art. 39.14 (Michael Morton Act) | Recalled |
| Criminal history record information | Use and dissemination limited to authorized purposes | Gov't Code ch. 411, subch. F | Recalled |

## Removal and retention

| Topic | Rule in brief | Statute | Basis |
|---|---|---|---|
| Expunction | On a final order, each agency named returns or destroys the records and files of the arrest and deletes index references. Release, maintenance, dissemination or use of expunged records is prohibited, and the person may deny the arrest | Code Crim. Proc. ch. 55A (formerly ch. 55) | Checked for location; details Recalled |
| Orders of nondisclosure | Criminal justice agencies may not disclose the criminal history record to the public, but may share it with other criminal justice agencies and listed entities | Gov't Code ch. 411, subch. E-1 | Recalled |
| Juvenile sealing | Records sealed automatically or on application when conditions are met | Family Code ch. 58, subch. C-1 | Recalled |
| Retention | Local governments keep records for at least the periods in the State Library and Archives Commission schedules. Public safety records are in Local Schedule PS, adopted by rule (13 Tex. Admin. Code ch. 7; the rule numbering changed in rules adopted in December 2025). Look up each record series; do not assume one period for all reports | Local Government Code ch. 203; Local Schedule PS | Checked for the schedule and rule. The Local Government Code chapter number is Recalled. No periods are quoted here on purpose |
| Body-camera video destruction | The 90-day statutory minimum does not by itself authorize deletion. The video must also be classified in a record series on the agency's approved schedule and that period must have run | State Library guidance | Checked |

## Texas definitions that differ from federal ones

| Concept | Texas | Federal reporting | Consequence |
|---|---|---|---|
| Adult for criminal responsibility | 17 | NIBRS treats arrestees under 18 as juveniles for DE 52 | Compute "juvenile" twice: by Texas law for handling and confidentiality, by the NIBRS rule for reporting. A 17-year-old is an adult defendant in Texas and still needs a juvenile disposition code in NIBRS |
| Juvenile court jurisdiction | Conduct at ages 10 through 16 | n/a | Children under 10 are not handled as offenders |
| Race and ethnicity lists | The stop-data statute uses one combined five-category list | NIBRS and NCIC use race codes with separate ethnicity | Separate picklists, no automatic conversion |
| Family violence | Defined by Family Code 71.004, with dating violence (71.0021) and household members (71.005) | NIBRS has no family violence offense; it is derived from victim-to-offender relationship | A Texas family violence flag is its own data element and drives the Texas UCR segment |
| Offense classes | Felonies (capital, first, second and third degree, state jail) and misdemeanors (Class A, B, C) | Group A and Group B | The statute's class does not determine the NIBRS code. See `nibrs-ucr-reporting` |
| Class C misdemeanors | Fine-only, usually handled by citation in municipal or justice court | Reported only if the conduct is a NIBRS offense | Most Class C traffic citations are not UCR-reportable |

## Who is who

| Body | Role for records |
|---|---|
| Texas Department of Public Safety (DPS), Crime Records Division | State UCR program, state criminal history file, TCIC and TLETS, the CJIS Systems Agency for Texas, sex offender registry, missing persons clearinghouse |
| Texas Commission on Law Enforcement (TCOLE) | Officer licensing and training; receives racial profiling reports; publishes model policies |
| Office of the Attorney General (OAG) | Open records rulings; custodial death, officer-involved shooting and forfeiture reports; pseudonym forms and the address confidentiality program |
| Texas Department of Transportation (TxDOT) | Crash records (CRIS and the CRASH application) |
| Texas State Library and Archives Commission (TSLAC) | Records retention schedules and destruction rules for local governments |
| Office of Court Administration (OCA) | Court reporting standards; municipal and justice court systems that receive citations |
| Texas Juvenile Justice Department (TJJD) | Juvenile justice information |
| Municipal and justice courts | Receive citations; return dispositions |
| County and district attorneys | Receive case filings and discovery; report dispositions with the TRN |
