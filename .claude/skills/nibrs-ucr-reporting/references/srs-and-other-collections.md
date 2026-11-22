# Summary reporting and the other UCR collections

NIBRS is the national crime collection. This file covers what sits around it: the
retired Summary Reporting System that older statistics, statutes and users still speak
in, the collections that ride on NIBRS data elements (hate crime, LEOKA, cargo theft),
the collections that are separate from NIBRS (use of force, officer suicide, police
employees), and the XML submission format.

Sources: the FBI *NIBRS User Manual* 2023.0 (Appendix B and section 6 for the history
and the SRS comparison) and the *NIBRS Technical Specification* 2025.0 for the data
elements. The SRS scoring rules and form names come from the FBI's *Summary Reporting
System User Manual* (2013), which is not in this skill's source set; treat the SRS
detail here as orientation and check that manual before building an SRS output.

## Contents

- [Why SRS still matters](#why-srs-still-matters)
- [SRS in brief](#srs-in-brief)
- [How NIBRS differs](#how-nibrs-differs)
- [Deriving summary counts from NIBRS data](#deriving-summary-counts-from-nibrs-data)
- [Collections carried inside NIBRS](#collections-carried-inside-nibrs)
- [Collections outside NIBRS](#collections-outside-nibrs)
- [NIBRS XML](#nibrs-xml)
- [How the data flows and where it is published](#how-the-data-flows-and-where-it-is-published)
- [What an RMS should do about all this](#what-an-rms-should-do-about-all-this)

## Why SRS still matters

The FBI's UCR Program "successfully transitioned to a NIBRS-only collection at the
national level on January 1, 2021, and retired the traditional SRS" (User Manual,
Appendix B). Even so:

- Decades of published crime statistics, grant formulas, city council reports and news
  coverage use SRS terms: "Part I crimes", "index crimes", "violent crime rate",
  "clearance rate". Chiefs and analysts will ask for them.
- Agencies compare this year with years reported under SRS. NIBRS counts are higher for
  the same events, because nothing is hidden by the hierarchy rule.
- Some state statutes and local policies still cite Part I and Part II.
- Field names inherited from older systems say "UCR code" when they hold a NIBRS code.
  This codebase's `Charge.UcrCode` is an example.

An RMS should therefore store NIBRS and be able to derive SRS-style counts as a report,
never the other way round.

## SRS in brief

SRS collected monthly aggregate counts, not incidents.

**Part I offenses** (offenses known to law enforcement were counted, with or without an
arrest). The User Manual describes these as "the 10 Part I offenses in SRS":

| Order in the hierarchy | Part I offense |
|---|---|
| 1 | Criminal homicide: murder and nonnegligent manslaughter; manslaughter by negligence |
| 2 | Rape |
| 3 | Robbery |
| 4 | Aggravated assault |
| 5 | Burglary |
| 6 | Larceny-theft |
| 7 | Motor vehicle theft |
| 8 | Arson |
| Added in 2013, outside the hierarchy | Human trafficking, commercial sex acts; human trafficking, involuntary servitude |

"Violent crime" in FBI publications means murder and nonnegligent manslaughter, rape,
robbery and aggravated assault. "Property crime" means burglary, larceny-theft, motor
vehicle theft and arson (arson is often left out of totals because of uneven
reporting). The old "Crime Index" was the sum of the two.

**Part II offenses** were counted only as arrests. The User Manual says SRS "collected
arrest data for 20 Part II crimes": other (simple) assaults, forgery and counterfeiting,
fraud, embezzlement, stolen property, vandalism, weapons, prostitution and
commercialized vice, sex offenses (other than rape and prostitution), drug abuse
violations, gambling, offenses against the family and children, driving under the
influence, liquor laws, drunkenness, disorderly conduct, vagrancy, all other offenses,
suspicion, and curfew and loitering violations. Runaway was removed after a 2008
decision.

**Scoring rules that shaped the numbers:**

- **Hierarchy rule.** "In the SRS, the Hierarchy Rule requires LEAs to report only the
  most serious offense per incident; therefore, they do not report lower-listed offenses
  in multiple-offense incidents" (User Manual, Appendix B). A robbery in which the
  victim is murdered was one murder and no robbery. Exceptions in the SRS manual: arson
  is always counted alongside the other offense, motor vehicle theft has a special rule
  with larceny, and justifiable homicide and human trafficking are counted separately.
- **Separation of time and place** decided whether events were one incident (and so
  subject to the hierarchy rule) or several.
- **Counting unit.** One offense per victim for crimes against persons; one per
  "distinct operation" for robbery, burglary and larceny; one per vehicle for motor
  vehicle theft.
- **Hotel rule.** Several rooms burgled in a hotel and reported by the manager counted
  as one burglary. NIBRS keeps the idea and extends it to self-storage units; DE 10
  Number of Premises Entered records how many.
- **Attempts** counted as the offense, and only rape and burglary distinguished
  attempted from completed.
- **Unfounded** complaints were subtracted from the offense count.
- **Clearances** were counted per offense: cleared by arrest or by exceptional means,
  with a separate count for clearances involving only persons under 18.

**Forms** an older system may still name: Return A (offenses known and clearances), the
Supplement to Return A (property stolen and recovered by type and value), the Age, Sex,
Race and Ethnicity of Persons Arrested return, the Supplementary Homicide Report, the
arson return, the LEOKA return, the hate crime incident report, the human trafficking
return and the annual police employee count.

## How NIBRS differs

From Appendix B of the User Manual:

| Topic | SRS | NIBRS |
|---|---|---|
| Unit | Monthly tallies | One record per incident, with offenses, property, victims, offenders and arrestees |
| Multiple offenses | Hierarchy rule: most serious only | Every separate and distinct offense, up to ten per incident |
| Offenses | 10 Part I offenses with offense counts; 20 Part II with arrests only | "28 Group A offense categories (including 71 specific crimes)" as incidents; "10 Group B offense categories" as arrests |
| Attempted or completed | Only for rape and burglary | For Group A offenses generally |
| Crime-against categories | Persons, Property | Persons, Property and Society |
| Victim-to-offender relationship | Homicides only | Every crime against a person, and robbery |
| Circumstances | Homicide | Homicide and aggravated assault, up to two codes each |
| Drugs | Sale or manufacture, and possession | Type of activity, suspected drug type, quantity and measurement, plus drug equipment violations |
| Weapons, location, time of day, property values | Limited or grouped | Per offense and per item |
| Computer involvement | None | Offender suspected of using computer equipment; computer property types; Cyberspace as a location |
| Updates | New tallies with no link to the original | Additions, changes and deletions tied to the original incident |
| Definitions | Original | Several revised: assault includes Intimidation, burglary covers self-storage under the hotel rule, sex offenses are split into specific crimes |

## Deriving summary counts from NIBRS data

When an agency wants "Part I" numbers, build them as a report over NIBRS-coded
incidents. State on the report that the figures are derived from incident data.

| SRS line | NIBRS offense codes | Count |
|---|---|---|
| Murder and nonnegligent manslaughter | 09A | Victims |
| Manslaughter by negligence | 09B | Victims |
| Justifiable homicide (reported, never in crime totals) | 09C | Victims |
| Rape (2013 definition) | 11A, 11B, 11C | Victims |
| Robbery | 120 | Incidents (distinct operations) |
| Aggravated assault | 13A | Victims |
| Burglary | 220 | Incidents; DE 10 gives premises for hotel-rule cases |
| Larceny-theft | 23A to 23H | Incidents |
| Motor vehicle theft | 240 | Vehicles stolen (DE 18) |
| Arson | 200 | Incidents |
| Human trafficking | 64A, 64B | Victims |
| Other assaults (Part II) | 13B, 13C | Victims |

Decide and document two things before publishing a derived figure:

1. **Whether the hierarchy rule is applied.** For a like-for-like comparison with SRS
   years, count each incident once under its highest-ranking Part I offense (arson in
   addition). For current analysis, do not apply it. Label the choice.
2. **Whether attempts and unfounded offenses are included.** SRS counted attempts and
   removed unfounded reports. With the 2025.0 specification an offense can be reported
   with DE 7 = U (Unfounded); exclude those from crime counts.

The remaining Group A codes (fraud, drug, weapon, vandalism and so on) correspond
loosely to Part II categories, but SRS counted those only as arrests, so there is no
"offenses known" series to compare them with.

## Collections carried inside NIBRS

These are not separate submissions for a NIBRS agency. They are data elements, and
getting them right in the incident is the whole job.

### Hate crime statistics

- Carried by **DE 8A Bias Motivation** on the offense segment. See
  `data-elements-1-22.md` for the code list and `data-value-guidance.md` for how to
  decide.
- History in the User Manual: created after the Hate Crime Statistics Act of 1990 for
  bias against race, religion, ethnicity or national origin and sexual orientation;
  disability added by 1994 legislation; gender and gender identity added under the
  Matthew Shepard and James Byrd, Jr. Hate Crime Prevention Act; "the FBI's UCR Program
  now collects up to five bias motivations per offense type"; additional religion
  categories and an anti-Arab category collected from 1 January 2015.
- Bias is a finding, not a default. The offense is reported as bias-motivated only when
  investigation shows the offender's actions were motivated, in whole or in part, by
  bias. "None" and "Unknown" are different values with different meanings, and an
  incident can be updated when the investigation concludes.
- Entry design: ask about bias indicators on the offense, let the officer record
  "unknown, under investigation", and route flagged reports to a second-level reviewer
  before the value is finalized.

### LEOKA (Law Enforcement Officers Killed and Assaulted)

- Carried by victim type **L = Law Enforcement Officer** plus **DE 25A Type of Officer
  Activity/Circumstance**, **DE 25B Officer Assignment Type** and **DE 25C Officer-ORI
  Other Jurisdiction**. Collected through NIBRS since January 2003.
- Errors 454 and 483 tie the three elements to victim type L: 25A and 25B (with age,
  sex and race) are required for an officer victim, and none of the three may appear
  for any other victim type.
- The FBI follows up officer deaths and serious assaults with its own detailed
  questionnaires. That is correspondence between the FBI and the agency, not an RMS
  export, but the incident should hold enough to answer it (assignment, body armour,
  weapon, circumstances).

### Cargo theft

- Carried by **DE 2A Cargo Theft** (Y or N) on the administrative segment, which makes
  the segment 88 characters long instead of 87. Mandated by the USA Patriot Improvement
  and Reauthorization Act of 2005.
- Errors 119 and 122: the indicator must be Y or N when the incident includes at least
  one cargo-theft-related offense, and blank otherwise. The related offenses are 120,
  210, 220, 23D, 23F, 23H, 240, 26A, 26B, 26C, 26E, 26F, 26G, 270 and 510.
- Entry design: show the question only when one of those offenses is on the report.

### Other indicators with a statutory origin

- **Gang information** in DE 12 Type Criminal Activity/Gang Information (added after a
  1997 mandate).
- **Human trafficking** offenses 64A and 64B, and the split of prostitution into 40A,
  40B and 40C (accepted from 1 January 2013).
- **Animal cruelty** (720) with its own activity values in DE 12.
- **Identity theft (26F)** and **hacking/computer invasion (26G)**, and Cyberspace as a
  location type.

## Collections outside NIBRS

These have their own submission paths and their own definitions. They share people,
incidents and dates with RMS records, so an RMS is the natural place to capture the
data even where the submission is typed into an FBI or state portal.

| Collection | What is reported | Notes for RMS design |
|---|---|---|
| National Use-of-Force Data Collection | Incidents in which use of force by an officer results in a death or serious bodily injury, or in which an officer discharges a firearm at or in the direction of a person. Incident, subject and officer information. Monthly, including a zero report when there is nothing to report. Participation is voluntary at the federal level | Capture use of force as its own record linked to the incident and the persons, not as narrative text. Many states and agencies collect a wider range of force than the FBI does. See the `modern-policing-practices` skill |
| Law Enforcement Suicide Data Collection | Suicides and attempted suicides of current and former officers and certain other personnel, under a 2020 federal act | Personnel-sensitive. It does not belong in the general incident index without strict access control |
| Police employee counts | Annual count of sworn officers and civilian employees | Usually answered from HR data, not the RMS |
| State-specific collections | Varies. Texas examples include racial profiling stop data, custodial death reports, officer-involved shooting reports, family violence, drug seizure and sexual assault detail | The Texas UCR additions are in `texas-reporting.md`. The others are in the `modern-policing-practices` skill |

The FBI adds and changes collections from time to time. Check the UCR Program's current
list before telling an agency what it is required to send.

## NIBRS XML

The FBI accepts NIBRS in two formats: the fixed-width flat file described in
`record-layouts.md`, and XML defined by the NIBRS Information Exchange Package
Documentation (IEPD) with a companion *NIBRS XML Developer's Guide*. The User Manual
names the Technical Specification, the XML Developer's Guide and the IEPD as companion
documents that "define the requirements sets (data elements) used to submit data for
NIBRS".

- The business rules and error numbers are the same. Only the carrier differs.
- The XML is built on NIEM, so element names are long and namespaced, and one incident
  is one document with the segments as related objects.
- **The state program decides which format an agency sends.** Texas publishes
  Texas-specific XML specifications and has an XML schema error among its T- errors
  (see `texas-reporting.md`).
- Design consequence: build one in-memory submission model (incident with segments),
  validate that, and treat the flat file and XML as two serializers over it.

## How the data flows and where it is published

1. Officers and records staff complete the incident in the RMS.
2. The RMS validates and produces a monthly submission for the state UCR program.
3. The state program validates against FBI rules and its own, returns errors, and
   forwards accepted data to the FBI. A few agencies (federal, tribal, and agencies in
   states without a program) submit to the FBI directly.
4. The FBI validates again and returns errors and warnings through the state.
5. The FBI publishes agency-level and national data on its Crime Data Explorer, and
   with the Bureau of Justice Statistics produces national estimates from NIBRS.

The FBI's Quality Assurance Review audits state programs on a three-year cycle by
comparing sampled submitted incidents with the agency's case files, narrative included
(User Manual section 5.3; see `classification-rules.md`). A narrative that contradicts
the coded offense is the usual finding.

## What an RMS should do about all this

- Treat NIBRS-coded incident data as the single source for every crime statistic.
- Offer SRS-style summaries only as derived reports, labelled as such, with the
  hierarchy choice stated.
- Capture hate crime, LEOKA and cargo theft data inside normal incident entry, shown
  only when relevant.
- Model use of force, pursuits and similar events as their own linked records so they
  can feed the collections that need them.
- Keep the submission model independent of the file format.
- Keep rule and code tables versioned by specification year, because the FBI revises
  the specification and states adopt revisions on their own schedules.
