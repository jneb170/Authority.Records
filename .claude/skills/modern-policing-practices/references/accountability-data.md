# Accountability data: stops, force, pursuits, complaints, custody and video

These are the records that let an agency, its oversight bodies and the public review
how police powers are used. Most are now required by statute somewhere, and all are
expected by accreditation bodies and consent decrees. Each section gives what to
capture, who receives it and the design points that matter. Texas citations and
deadlines are in `texas-duties.md`.

## Contents

- [Common design rules](#common-design-rules)
- [Stop data](#stop-data)
- [Use of force](#use-of-force)
- [Vehicle pursuits](#vehicle-pursuits)
- [Complaints and internal affairs](#complaints-and-internal-affairs)
- [Early intervention](#early-intervention)
- [Deaths and serious injuries in custody](#deaths-and-serious-injuries-in-custody)
- [Body-worn and in-car video](#body-worn-and-in-car-video)
- [Crisis, mental health and welfare contacts](#crisis-mental-health-and-welfare-contacts)
- [Searches, seizures and forfeiture](#searches-seizures-and-forfeiture)

## Common design rules

- **One record per event per subject.** A stop of a car with three occupants who are
  each searched, or force used on two people in one incident, needs per-person rows
  under one event. Reporting formats count both ways.
- **Link, do not duplicate.** The accountability record links to the incident, arrest
  or citation, the people, the officers and any video. It does not retype them.
- **The officer completes it; a supervisor reviews it.** Review is a recorded step with
  a named reviewer, a finding and a date. Force and pursuit reviews often climb more
  than one level.
- **Required even when nothing else is written.** A stop that ends in a verbal warning
  still produces a stop record. The design cannot hang stop data off the citation
  alone.
- **Tighter access than the incident.** Force reviews and complaints are personnel
  matters in most states. The fact of the event may be public while the review is not.
- **Coded values with "other, specify"**, and a narrative for the justification.
  Coded reasons make the statistics; the narrative makes the review.
- **Officer-level reporting is sensitive.** Per-officer statistics are needed for
  supervision and early intervention and are frequently restricted from public release.
- **Zero is data.** Monthly and annual submissions usually require an explicit "none to
  report".

## Stop data

Collected to test for racial and other bias in who is stopped, searched and arrested.
State laws differ in scope (traffic stops only, or all detentions) and in whether race
is recorded as perceived by the officer or as stated by the person.

Core elements found across state laws, including Texas:

| Element | Notes |
|---|---|
| Date, time, location | Street address or approximate location. Location feeds the benchmark analysis |
| Reason for the stop | Coded: moving traffic violation, vehicle or equipment violation, pre-existing knowledge such as a warrant, violation of penal law, and so on |
| Person's race or ethnicity | By the statute's own category list, which may differ from NIBRS and NCIC lists. Recorded as stated by the person or, failing that, as the officer determines |
| Whether the officer knew the person's race or ethnicity before the stop | A separate yes or no in Texas |
| Gender, and in some states age and other perceived characteristics | |
| Whether a search was conducted | And whether the person consented |
| Basis for the search | Consent, contraband in plain view, probable cause, inventory, incident to arrest |
| Whether contraband or other evidence was found, and what | Drugs, weapons, currency, alcohol, stolen property, other |
| Result of the stop | Verbal warning, written warning, citation, arrest; for an arrest, whether it was for a penal violation, a traffic violation, an ordinance violation or an outstanding warrant |
| Whether physical force resulting in bodily injury was used | |

Design points:

- The race and ethnicity list for stop data is defined by the stop-data statute. Keep it
  as its own picklist and do not overwrite the person's master-index race with it.
- Capture on the citation or warning when one is written and on a stand-alone stop
  record when none is. Report from the union, de-duplicated by stop.
- Passengers are usually out of scope unless detained or searched, at which point they
  become subjects of the record.
- Annual reports need totals and cross-tabulations (race by reason, by search, by
  contraband found, by result) plus, in Texas, a comparative analysis and a statement
  about complaints of profiling. Build the tabulation as a saved report that can be
  rerun for any period.
- Analysis of disparity is a statistics problem with known traps. See the
  `police-analytics` skill before presenting stop data as evidence of anything.

## Use of force

**What counts** is set by agency policy and state law, and is nearly always wider than
the federal collection. Typical reportable levels: physical control beyond compliant
handcuffing, strikes, chemical agents, conducted energy devices, impact weapons, canine
bites, pointing a firearm (in many policies), firearm discharge, vehicle used as force.

**FBI National Use-of-Force Data Collection** (voluntary, monthly) takes incidents in
which force by an officer results in a person's death or serious bodily injury, or in
which an officer discharges a firearm at or in the direction of a person. It collects
three groups of data:

| Group | Examples of elements |
|---|---|
| Incident | Date and time, location and location type, reason for initial contact (criminal or suspicious activity, traffic stop, warrant service, medical or welfare check, follow-up investigation and so on), whether the officer approached or was ambushed, whether a supervisor or senior officer was consulted, number of officers and subjects, related NIBRS incident number |
| Subject | Age, sex, race and ethnicity, height and weight, injuries or death, types of force applied to the subject, the subject's resistance or threat, whether the subject appeared impaired (alcohol, drugs, mental health), whether the subject was armed and with what |
| Officer | Age, sex, race and ethnicity, height and weight, years of service, full-time status, on duty and readily identifiable, whether the officer discharged a firearm, the officer's injuries |

Agencies with nothing to report submit a zero report for the month.

**A local use-of-force record** normally adds: each force application in sequence (type,
by which officer, on which subject, effective or not), de-escalation attempted, warnings
given, the subject's actions that prompted each application, medical aid rendered and
by whom, witnesses, video references, photographs of injuries, the supervisor's
on-scene findings, and the chain-of-command review with a policy finding (within
policy, outside policy, training referral).

Design points:

- Model officer-to-subject applications. "Force type: multiple" destroys the data.
- The legal standard is objective reasonableness from the perspective of a reasonable
  officer at the scene (*Graham v. Connor*). Fields about the threat perceived and the
  resistance met are there to document that judgement.
- A firearm discharge or death triggers separate statutory reports in many states. Do
  not make the officer enter the same facts twice; generate those reports from the
  record.
- Show-of-force events (pointing a firearm or a conducted energy device without
  discharge) are tracked by many agencies as their own category.

## Vehicle pursuits

Fields: initiating reason (the offense known at initiation), start and end time and
location, distance, top speeds, road, traffic and weather conditions, units and
agencies involved, supervisor who monitored and any order to terminate, tactics used
(tire deflation, PIT, roadblock), how it ended (stopped voluntarily, crash, lost,
terminated by policy), crashes, injuries and deaths to officers, suspects and third
parties, property damage, charges, and the review finding.

Pursuit policy has tightened toward pursuing only for violent felonies in many
agencies. The reason-for-initiation field and the supervisor's decision are the ones
reviewers look at first.

## Complaints and internal affairs

| Element | Notes |
|---|---|
| Intake | Source (public, internal, anonymous, third party), channel, date received, received by. Compliments use the same intake |
| Complainant | Contact details, kept confidential. Anonymous intake allowed where the law permits |
| Allegations | One row per allegation per officer, coded (excessive force, discourtesy, biased policing, unlawful search, neglect of duty and so on) |
| Linked events | Incident, arrest, citation, stop, force record, video |
| Classification and assignment | Supervisor-level inquiry or formal internal investigation; investigator; due dates set by policy, statute or labour agreement |
| Finding per allegation | Sustained, not sustained, exonerated, unfounded; policy or training failure where used |
| Outcome | Discipline or corrective action, appeal, final result |
| Notice | That the complainant and officer were told the outcome, as far as the law allows |

Design points: this module needs its own permission boundary, invisible to ordinary RMS
users, including the existence of a case. Sustained findings on truthfulness or bias
feed the prosecutor's disclosure obligations. Some states require a signed written
complaint before discipline can follow (Texas does), so record the form in which the
complaint arrived.

## Early intervention

An early intervention system watches per-officer indicators and flags patterns for a
supervisor to review, with the aim of support before discipline: uses of force,
complaints, pursuits, vehicle crashes, firearm discharges, injuries, arrests for
resisting or assaulting an officer, sick leave, missed court, civil claims.

Design points: thresholds are set per indicator over a rolling period and should be
compared with peers on the same assignment and shift, since a night-shift officer in a
busy district will always out-count a school resource officer. A flag opens a review
record with an outcome. It is not a finding.

## Deaths and serious injuries in custody

- Federal: the Death in Custody Reporting Act has states report deaths of people who
  are detained, under arrest, being arrested, in transit or incarcerated.
- States add their own reports with short deadlines, typically to the attorney general
  (see `texas-duties.md`).
- Data: the decedent's identity and demographics, date, time and place, the custody
  status and facility, the charges, manner and cause of death as determined by the
  medical examiner, the circumstances, and whether force was used.

These reports are generated from several records at once (incident, arrest or booking,
use of force) and are filed under time pressure, so prefill matters.

## Body-worn and in-car video

Video normally lives in a digital evidence management system, not in the RMS. The RMS
holds the link and the metadata that makes the video findable and governable.

| Topic | What policy and law usually require |
|---|---|
| Activation | When recording must start and may stop; documenting the reason whenever a required recording was not made or was interrupted |
| Categorization | Each recording tagged with an event type and the incident or citation number. The category drives retention |
| Retention | A statutory minimum for non-evidentiary video (90 days in Texas), longer by category, and as long as the case requires when it is evidence |
| Access | Who may view; whether officers may view before writing a report or giving a statement; audit of every view, share and export |
| Release | Special rules for public release, often stricter than for paper records: recordings in private spaces, of minors, of victims, or documenting deadly force or an incident under investigation may be withheld or need consent. Requests may have to identify the date, approximate time, place and a person recorded |
| Redaction | Faces, voices, screens and plates of uninvolved people before release |
| Integrity | Original preserved unaltered, hash recorded, chain of custody for copies |

Design points for the RMS side: store the video system's identifier and a deep link,
not the file. Push incident number, category and involved-person data to the video
system so officers do not tag twice. Show on the incident whether video exists and from
which officers, and flag when a category requiring video has none. The report should
record whether the officer viewed the video before writing, where policy requires that
to be stated.

## Crisis, mental health and welfare contacts

Departments increasingly track contacts with people in behavioural crisis to measure
demand, support diversion programs and review outcomes.

Fields: nature of the contact (welfare check, suicidal person, disturbance), behaviours
observed, whether a crisis-trained officer or co-responder clinician attended,
de-escalation used, weapons present, injuries, force used, the outcome (resolved on
scene, voluntary transport, emergency detention with the legal authority and receiving
facility, referral to a service, arrest), time spent, and repeat-contact linkage.

Cautions: this is health-adjacent information about people who have usually committed
no crime. Keep it out of general name-search results or restrict it; use it to
dispatch the right response, not as a label on the person; give it a retention period.
A caution flag such as "prior crisis contact" needs the same review discipline as any
other flag.

## Searches, seizures and forfeiture

- Search records: authority (warrant with court and judge, consent with the signed
  form, incident to arrest, probable cause, inventory, exigency), what was searched,
  what was found, who was present. Consent searches increasingly require written or
  recorded consent.
- Seized property links to the property and evidence record with chain of custody.
- Asset forfeiture has its own annual reporting in many states, including Texas, and
  needs seizure date, property, value, the case it relates to and the final
  disposition.
