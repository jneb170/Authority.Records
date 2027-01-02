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

Elements of article 2B.0054(a) (Checked 2026-12-20 on tcss.legis.texas.gov, CR.2B,
through a tool that returns paraphrase and short quotations; no amendment since the
recodification took effect on 1 January 2025). The list keeps former article 2.133's
nine numbers; article 2B.0054 groups them as (a)(1) to (7), and (b) is the chief
administrator's audit that race or ethnicity is being reported:

1. A physical description of any person operating the vehicle who is detained: gender,
   and race or ethnicity as stated by the person or, if the person does not state it,
   as determined by the officer to the best of the officer's ability.
2. The initial reason for the stop.
3. Whether the officer conducted a search, and whether the person consented.
4. Whether contraband or other evidence was discovered, and a description of it.
5. The reason for the search: contraband in plain view, probable cause or reasonable
   suspicion, or a search made because the vehicle was towed or a person in it arrested.
6. Whether the officer made an arrest, and whether it was based on a Penal Code
   violation, a traffic law or ordinance violation, or an outstanding warrant, with the
   offense charged.
7. The street address or approximate location of the stop.
8. Whether the officer issued a verbal or written warning or a ticket or citation.
9. Whether the officer used physical force that resulted in bodily injury (as defined
   in Penal Code 1.07) during the stop.

Also required by the agency policy article (2B.0053(b)(6)(C), which covers stops in
which a ticket, citation or warning is issued and the arrests made from them): whether
the officer knew the race or ethnicity of the person before detaining them.

**Race or ethnicity categories for this report are the statute's own list:** Alaska
native or American Indian; Asian or Pacific Islander; black; white; Hispanic or Latino
(article 2B.0051). It is one combined list, which differs from the NIBRS and NCIC pattern
of a race code plus a separate ethnicity code. Keep a dedicated list for it.

**What TCOLE tabulates** (its question set for the full report, tcole.texas.gov/media/543,
read 2026-12-20) is narrower and in places asks more than the statute: the kind of place
(city street, US highway, state highway, county road, private property or other); race or
ethnicity known before the stop; gender (female, male); the reason for the stop (violation
of law, pre-existing knowledge, moving traffic violation, vehicle traffic violation);
search yes or no and its reason (consent, contraband, probable cause, inventory, incident
to arrest); contraband yes or no, whether the find resulted in an arrest, and its kind
(drugs, weapons, currency, alcohol, stolen property, other); one result of six (verbal
warning, written warning, citation, written warning and arrest, citation and arrest,
arrest); the arrest's basis (Penal Code, traffic law, city ordinance, outstanding warrant);
force resulting in bodily injury yes or no, and to the suspect, the officer or both; and
the year's racial profiling complaints with their outcomes. Every breakdown is by race or
ethnicity and adds up to the number of stops.

**The citation has a duty of its own.** Transportation Code 543.202 puts in the record of
a traffic case the charged person's "physical description, including race or ethnicity"
in the same five categories, and whether the vehicle was searched and consent obtained
(Checked 2026-12-20, current to 1 January 2026).

Other points from the same chapter and the Sandra Bland Act (S.B. 1849, 2017):

- The annual report may not include identifying information about the officer or the
  person stopped.
- The agency's analysis compares stops and outcomes across racial and ethnic groups,
  examines searches and contraband found, and reports on racial profiling complaints.
- The agency must educate the public about its compliment and complaint process, and
  each ticket, citation or warning is to carry the telephone number, mailing address
  and e-mail address for making a compliment or complaint. This affects the printed
  citation and warning templates (Checked 2026-12-20, article 2B.0053(b)(4); that the
  three are printed on the citation is practice, not the statute's words).
- TCOLE publishes the exact tabulation it collects. Build the annual output to match
  TCOLE's current form, field for field.

Design: capture the nine elements on every stop record, whether the stop ends in a
citation, a written warning, an arrest or nothing. In this codebase the natural home is
a stop-data component shared by `Citation` and a future stand-alone stop or warning
record, with the annual tabulation as a query over both. Roadmap 1.17 decided otherwise
(its D14, ruled 7 December 2026): the stop is a field contact of its own that the
citation or arrest links to, so a stop is counted once whatever it ended in. Built in
1.17 PR 5 (`StopDataCodes`, `FieldContactStopData`); the tabulation is roadmap 3.7's. See
`Documents/specs/1.17-field-interviews.md`, "PR 5: stop data".

## Confidentiality and release

| Topic | Rule in brief | Statute | Basis |
|---|---|---|---|
| Public Information Act | Governmental records are public unless an exception applies. An agency that wishes to withhold must ask the Attorney General for a decision, stating the exceptions, not later than the 10th business day after receiving the written request, and tell the requester in writing by the same day; it submits its comments, the request, the receipt date and the labelled information by the 15th business day and copies its comments to the requester. A mailed request whose receipt date cannot be established is received on the third business day after the postmark. Missing these makes the information presumed public | Gov't Code ch. 552; 552.301(a-1), (b), (d), (e), (e-1); 552.302 | Checked 2026-11-27 (tcss.legis.texas.gov, GV.552) |
| Business days | Not a Saturday or Sunday, a national holiday under 662.003(a) or a state holiday under 662.003(b). An optional holiday (662.003(c): Rosh Hashanah, Yom Kippur, Good Friday) is not a business day if the officer for public information observes it; nor is the Friday before or Monday after a weekend holiday the body observes then. A body may designate at most 10 nonbusiness days a calendar year when its offices are closed or at minimum staffing | Gov't Code 552.0031 (added 2023, H.B. 3033); 662.003 | Checked 2026-11-27 (GV.552, GV.662) |
| Producing information | Produce promptly. If it cannot be produced within 10 business days, certify that in writing and set a date and hour; if there is no responsive information, say so in writing by the 10th business day | Gov't Code 552.221(a), (d), (f) | Checked 2026-11-27 |
| Clarification | The body may ask the requester to clarify or narrow a request, but not why it is wanted. The request is withdrawn if no written answer arrives by the 61st day after a written clarification request, which must state that consequence. That a clarification restarts the 10-day clock comes from case law, not this text | Gov't Code 552.222(a), (b), (d), (e) | Checked 2026-11-27 for the statute; the clock restart is not verified |
| Special right of access | The person a record is about, or their representative, has a right of access to information protected by laws meant to protect that person's privacy | Gov't Code 552.023 | Checked 2026-11-27 |
| Law enforcement exception and basic information | Information whose release would interfere with detection, investigation or prosecution, and information about cases that did not end in conviction or deferred adjudication, may be withheld. The exception is discretionary. Basic information about an arrested person, an arrest or a crime must still be released, promptly, even while an Attorney General decision is sought about the rest: the kind of information on the front page of an offense or arrest report, including a detailed description of the offense and the identity of the complainant, wherever in the report it sits | Gov't Code 552.108(a), (b), (c); *Houston Chronicle Publishing Co. v. City of Houston* | Checked; 552.108 text re-read 2026-11-27. What counts as basic information beyond 552.108(c)'s words comes from the case and Attorney General decisions, not re-read |
| Motor vehicle record information | Information relating to a driver's licence or permit, a vehicle title or registration, or a personal identification document issued by any state, country or local agency is excepted, and may be released only as Transportation Code ch. 730 allows. It may be redacted without an Attorney General decision; the requester then gets, on the Attorney General's form, a description of what was withheld, a citation to 552.130 and instructions for asking the Attorney General. A plate captured in a video recording is not confidential under this section | Gov't Code 552.130(a) to (f) | Checked 2026-11-27 |
| Social security numbers | A living person's number is excepted (not confidential) and may be redacted without asking for a ruling | Gov't Code 552.147(a), (b) | Checked 2026-11-27 |
| Victim pseudonyms | A victim of a sex offense (subch. C), stalking, invasive visual recording or indecent assault (D), family violence (E) or trafficking (F) may choose a pseudonym (initials or a fictitious name) to designate them in all public files and records concerning the offense, including police summary reports, press releases and court records. The victim returns the Attorney General's form to the investigating agency. The completed form is confidential. The agency must remove the victim's name and substitute the pseudonym **on all reports, files and records in its possession**, not only public copies, and keep the form confidential. **In Authority.Records: met on release copies, the internal prints and exports (1.19 PR 3 and PR 6), and the internal screens (roadmap 1.27: a per-agency setting, on and not removable in Texas; users without `records.pseudonym` see the pseudonym, holders the true name, audited), the incident's description and lists, vehicles on reports and the release workbench included, with a correction that puts the pseudonym into text naming the victim; the citation, the prosecutor's filing packet, an arrest's and a protection order's own screens and a name's own page keep the true name by the owner's rulings, a vehicle's and a location's own pages keep it on their person links, and, the search box and the Names search and list leave the victim out for users without the permission (roadmap 1.14 PR 3b); the audit log withholds the text of every row tied to the incident from a reader without the permission and does not search it (roadmap 1.27 PR 3)** | Code Crim. Proc. arts. 58.001(2), 58.102, 58.103(c), (d); 58.152, 58.153; 58.202, 58.203; 58.252, 58.253 | Checked 2026-11-27 (CR.58) |
| Child victims | The name, address, phone or other identifying information of a victim younger than 17 (subchs. C, D, E) or younger than **18** (subch. F, trafficking) may not be released to anyone not assisting in the investigation, prosecution or defence. Disclosure by a public servant is a Class C offense | Code Crim. Proc. arts. 58.105, 58.107, 58.155, 58.205, 58.255 | Checked 2026-11-27 |
| Pseudonym duties | On receiving the form the agency also notifies the prosecutor (subchs. D, E, F) or sends a copy of the form to each other agency or office investigating or prosecuting (C), and in subch. D gives the victim a copy. Subch. E (family violence) does not require a political subdivision to use the pseudonym in a record not meant for the public and not the subject of a records request | Code Crim. Proc. arts. 58.103(b), 58.153(c), 58.203(c), 58.208, 58.253(c) | Checked 2026-11-27 |
| Other confidential numbers | Credit, debit, charge card and access device numbers are confidential and may be redacted without a decision (552.136); a member of the public's e-mail address given to communicate with the body is confidential (552.137); the location or layout of a family violence or trafficking shelter is confidential and may be redacted without a decision (552.138(b-1), (c)) | Gov't Code 552.136, 552.137, 552.138 | Checked 2026-11-27 |
| Address confidentiality program | Participants use a substitute address issued through the Attorney General | Code Crim. Proc. ch. 58, subch. B | Checked |
| Juvenile law enforcement records | Confidential; not open to the public; kept separate from adult records, and if electronic, accessible only under controls separate and distinct from those for adult records. May be inspected or copied by juvenile and criminal justice agencies, the child, the child's parent or guardian, and a school's chief executive for a threat assessment. Does not apply to motor vehicle records or records a municipal or justice court keeps | Family Code 58.008(a), (b), (d) | Checked; re-read 2026-11-27 (FA.58) |
| Body-worn camera recordings | The agency must have a policy covering activation, retention (at least 90 days), storage, access and release. A requester must give the date and approximate time, the location and the name of a person recorded. Recordings documenting deadly force or related to an investigation of an officer are generally not releasable until the matter is concluded, and recordings in private spaces have further limits | Code Crim. Proc. ch. 2B, subch. C (arts. 2B.0101 and following; policy in 2B.0106; release in 2B.0112). Formerly Occupations Code ch. 1701, subch. N | Checked for location, policy and the 90-day minimum; release details Recalled |
| Crash reports | Releasable only to people and entities listed in the statute, such as those involved, their insurers and legal representatives | Transportation Code 550.065 | Recalled |
| Complaints against officers | A complaint must be in writing and signed by the complainant, and a copy given to the officer, before disciplinary action can be based on it | Gov't Code 614.022, 614.023 | Recalled |
| Discovery | The state must produce offense reports, statements and other material to the defence as soon as practicable after a request, with a continuing duty. Agencies must give the prosecutor everything | Code Crim. Proc. art. 39.14 (Michael Morton Act) | Recalled |
| Criminal history record information | Use and dissemination limited to authorized purposes | Gov't Code ch. 411, subch. F | Recalled |

## Removal and retention

| Topic | Rule in brief | Statute | Basis |
|---|---|---|---|
| Expunction | Covers a custodial or noncustodial arrest. When the order is final the clerk sends it to each agency listed; **on receipt** (the article gives no number of days) the agency returns all records and files subject to the order to the court or, if removal is impracticable, obliterates every portion that identifies the person and notifies the court, and deletes all index references from its public records. Obliteration is not open for orders under 55A.202 and 55A.203. The order may, and where the entitlement rests on a waiting period without the prosecutor's certification must, let the agency retain records (55A.302). A mistaken-identity order (55A.006) is the reverse: obliterate the wrongly named person, substitute the person arrested, and do not return the record or delete its index references. Once final, release, maintenance, dissemination or use of the expunged records is prohibited, the person may deny the arrest and the order, and knowing release or use, or knowing failure to return or obliterate, is a Class B misdemeanor. The clerk of the court keeps the order confidential and gives a copy only to the person, subject to any further order of the court. **In Authority.Records: not built; specified in `Documents/specs/3.3-sealing-and-expunction.md`** | Code Crim. Proc. ch. 55A (formerly ch. 55): arts. 55A.001, 55A.006, 55A.301, 55A.302, 55A.351, 55A.353, 55A.354, 55A.356(c-1), 55A.401, 55A.402 | Checked 2026-11-29 (tcss.legis.texas.gov, CR.55A). Who is entitled (subchs. A to D) was not read |
| Orders of nondisclosure | The agency receives the order from DPS and must seal the criminal history record information it maintains that is the subject of the order **not later than 30 business days after receipt**. It may then disclose that information only to other criminal justice agencies, for criminal justice or regulatory licensing purposes, to the entities listed in 411.0765(b), to the person, or as federal law requires. The information is excepted from the Public Information Act and the person may deny the proceeding. The record is kept | Gov't Code 411.075(d), 411.0765, 411.0775, 411.082(2); 552.142 | Checked 2026-11-29 (GV.411, GV.552). Who is entitled (411.072 to 411.074) was not read; whether "business day" follows 552.0031 is not settled by the text |
| Juvenile sealing | A law enforcement entity that receives a sealing order seals all records relating to the person and sends written verification to the issuing court **not later than the 61st day after receiving it**; sealed means stored so that only the entity's custodian of records has access; a later inquiry must be answered that no records exist. If the order does not let the records be identified, or the entity has none, it tells the court by the 30th day. Gang records (CCP ch. 67) and sex offender registration records (ch. 62) are exempt. Inspection only by order of a juvenile court. Juvenile records are not subject to expunction | Family Code 58.252, 58.258, 58.259, 58.260, 58.261, 58.265 | Checked 2026-11-29 (FA.58). The conditions for sealing without application (58.253, 58.255) were not read |
| Retention | Local governments keep records for at least the periods in the State Library and Archives Commission schedules. Public safety records are in Local Schedule PS, adopted by rule (13 Tex. Admin. Code ch. 7; the rule numbering changed in rules adopted in December 2025). Look up each record series; do not assume one period for all reports: an offense report goes by the class of the offense and how it was cleared (PS4125-05), an arrest report above Class C is kept 75 years whatever the offense report's period (PS4125-02), and a missing person's counts from the day they are found (PS4150-08). **In Authority.Records: the schedule's periods are the least an agency's rules can say (1.20R PR 3); nothing is destroyed by them yet** | Local Government Code ch. 203; Local Schedule PS, Revised Fourth Edition, effective 25 March 2019 | Checked 2027-01-01 (tsl.texas.gov; the series are quoted in `Documents/retention/texas/1.20R-pr3-source.md`) |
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
