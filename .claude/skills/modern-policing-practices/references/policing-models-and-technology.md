# Policing models, standards and technology governance

What agencies mean when they describe how they police, what each model asks of a
records system, and the governance questions that come with newer technology.

## Contents

- [Policing models and what they need from an RMS](#policing-models-and-what-they-need-from-an-rms)
- [The 21st Century Policing framework](#the-21st-century-policing-framework)
- [Accreditation and standards](#accreditation-and-standards)
- [Victim-centred practice](#victim-centred-practice)
- [Investigations and case management](#investigations-and-case-management)
- [Technology governance](#technology-governance)
- [AI in report writing and records](#ai-in-report-writing-and-records)
- [Officer experience and wellness](#officer-experience-and-wellness)

## Policing models and what they need from an RMS

| Model | Idea | What it asks of the records system |
|---|---|---|
| Community policing | Officers and residents work as partners on neighbourhood problems; officers have stable geographic assignments | Stable beats and neighbourhood geography on every record; a place to record community contacts, meetings and concerns that are not crimes; follow-up tracking back to the person who raised an issue |
| Problem-oriented policing | Treat recurring incidents as symptoms of an underlying problem and fix the problem. The working method is SARA: Scanning, Analysis, Response, Assessment | A "problem" or project record that groups related incidents, calls, locations and people, records the analysis and the responses tried, and measures before and after |
| Hot-spot policing | Crime concentrates in a small share of places; put attention there | Accurate geocoding to address or street segment; time-of-day data; a record of directed patrols and what was done, so that dosage can be measured |
| Intelligence-led policing | Decisions about priorities and deployment are driven by analysis of offenders, groups and patterns | Linkable entities (people, vehicles, phones, addresses, organizations), association data, and an intelligence store kept under 28 CFR Part 23 principles apart from incident reports |
| CompStat | Regular management meetings where commanders answer for crime and response in their areas. Its four principles: accurate and timely intelligence, effective tactics, rapid deployment, relentless follow-up and assessment | Current counts by area and period with comparisons, drill-down to incidents, and data that is complete within days, not months |
| Evidence-based policing | Use the best available research and test what the agency does | Consistent definitions over time, the ability to mark treatment and comparison areas or periods, and exportable data |
| Procedural justice | People judge police by how they are treated: given a voice, treated with respect, dealt with neutrally, and by officers whose motives they trust | Outcome and contact-quality data beyond arrests; complaint and compliment intake; explanations printed on what people receive (why stopped, how to complain, what happens next) |
| Focused deterrence and offender-focused work | Concentrate on the few people and groups driving serious violence, with clear consequences and offers of help | Reliable person identity across records, group association data with review rules, and tracking of notifications and services offered |
| Alternative and co-response | Send clinicians or civilian responders, alone or with officers, to behavioural health and social-service calls | Records for non-enforcement outcomes, referrals and follow-up; ability for non-sworn staff to enter and see limited data |
| Harm-focused policing | Weigh crimes by the harm they cause, not by count alone | Offense-level detail (NIBRS provides it) and a harm weight table used by analytics |

Two implications run through all of these: geography and identity must be dependable
(see the master indices in `rms-data-entry`), and the system must be able to record
work that does not end in a report, an arrest or a citation.

## The 21st Century Policing framework

The President's Task Force on 21st Century Policing (final report, May 2015) organized
its recommendations under six pillars that agencies and city councils still use as a
checklist:

1. Building trust and legitimacy
2. Policy and oversight
3. Technology and social media
4. Community policing and crime reduction
5. Training and education
6. Officer wellness and safety

For records systems the recurring asks were: collect and publish demographic data on
stops, searches, arrests and uses of force; make policies and aggregate data public;
adopt technology with clear policy, community input and evaluation; and track
officer-involved deaths and serious force.

## Accreditation and standards

- **CALEA** (Commission on Accreditation for Law Enforcement Agencies) publishes the
  *Standards for Law Enforcement Agencies*. Accreditation is voluntary. Assessors look
  for written directives and proof of compliance, much of which comes out of the RMS:
  report review and approval, records security and access control, juvenile record
  separation, retention, field-reporting requirements (when a report must be written
  and what it contains), case numbering, status and clearance tracking, warrant and
  wanted-person file maintenance, property and evidence control with audits and
  inventories, use-of-force reporting and annual analysis, pursuit analysis, complaint
  processing, and bias-based policing review.
- **State programs** exist in many states. In Texas, the Texas Police Chiefs
  Association runs a Best Practices recognition program with a similar shape.
- **LEITSC functional standards** for RMS and CAD describe what the software should do.
  See `rms-data-entry/references/leitsc-functional-standard.md`.
- **Federal consent decrees and settlement agreements** impose detailed data
  requirements on the agencies under them: stop, search and force data with supervisory
  review, early intervention, and public reporting. They are a good preview of where
  general expectations are heading.

When a customer says "we are accredited", expect to be asked for reports that prove
recurring activities happened: quarterly evidence audits, annual force analysis,
documented supervisory review, records-access audits.

## Victim-centred practice

- **Trauma-informed interviewing** affects entry: allow partial and non-chronological
  accounts, support follow-up interviews as supplements, and never force an officer to
  record that a victim "refused to cooperate" as the only available outcome.
- **Sexual assault kits** are tracked from collection through the lab, with statutory
  deadlines for pick-up and submission and a tracking system the survivor can check.
  The RMS needs the kit number, the dates of each transfer and the lab result link.
- **Lethality or danger assessment** in domestic violence: a short scored questionnaire
  at the scene that triggers a referral. Store the answers, the score and the referral
  made.
- **Victim notification and rights**: record notices given, compensation information
  provided, protective order status and the victim's preferred safe contact method.
- **Protective orders and stalking**: link repeated low-level incidents between the
  same people so that a pattern is visible to the next officer.
- **Human trafficking**: people first encountered as offenders (for prostitution, for
  example) may be victims. The data model must allow a person's role to change without
  rewriting history.
- **Missing persons**: no waiting period for children; rapid entry into state and
  national files; dental and DNA records for long-term cases. See `ncic-cjis`.

## Investigations and case management

Modern expectations for the investigative side of an RMS:

- Case assignment driven by **solvability factors** (a named suspect, a witness,
  identifiable property, physical evidence, a vehicle description, video) so that
  supervisors can screen cases consistently.
- A case activity log with dated entries, tasks and due dates, separate from the
  official supplements.
- Case status distinct from incident clearance: active, inactive pending leads,
  referred to prosecutor, closed, with NIBRS clearance derived from it.
- Evidence and forensic links: lab requests and results, ballistic imaging and firearm
  trace references for recovered guns, DNA and latent print hits.
- A complete prosecutor package and a record of what was disclosed (see
  `records-law-and-release.md`).
- Cold-case review dates for unsolved homicides and long-term missing persons.

## Technology governance

For each technology, agencies are increasingly expected to have a written policy, a
defined purpose, access controls, audit, a retention period and public reporting. The
RMS is usually where the result of using the technology is recorded, so it should carry
the governance fields.

| Technology | Governance points that reach the RMS |
|---|---|
| Automated licence plate readers | Hot lists come from NCIC and state files, so a hit needs confirmation before action, like any NCIC hit. Read data on vehicles of no interest has a retention limit in many states. Searches of historical reads should require a case number and a reason, and be audited. Store the confirmed hit and the search justification on the incident, not the raw reads |
| Facial recognition | Treated as an investigative lead only, never as identification or probable cause on its own. Record who ran the search, on what image, with what tool, what the examiner concluded and what independent corroboration followed. Several jurisdictions restrict or ban use |
| Body-worn and in-car video | See `accountability-data.md` |
| Drones and aerial video | Flight purpose, authorization, location, what was recorded, retention. Warrant requirements vary |
| Gunshot detection | Alerts become calls for service. Record the alert identifier and what officers found, so that the system's accuracy can be evaluated |
| Cell-site simulators, phone extraction, geofence and keyword warrants | The legal process used (warrant, court, judge), scope, and minimization of data about uninvolved people |
| Rapid DNA and familial searching | Statutory authority, consent, and sample handling |
| Predictive or risk-scoring tools | Transparency about inputs, testing for disparate impact, and a human decision recorded. Place-based forecasting carries feedback risk: patrols generate records, which generate forecasts. See `police-analytics` |
| Social media and open-source monitoring | First Amendment limits, purpose restriction, and no cataloguing of lawful political or religious activity (the 28 CFR Part 23 principle) |
| Data sharing networks | Know what is shared, with whom, and what the receiving system does with corrections, sealings and expunctions |

A useful rule for design reviews: if a technology produces a lead, the incident record
should show the lead, its source, who evaluated it and what independent evidence was
then obtained.

## AI in report writing and records

Agencies are adopting tools that draft narratives from body-camera audio, summarize
case files, transcribe interviews, translate, and suggest classifications. The points
that keep coming up in policy and in court:

- **The officer is the author and is accountable.** A draft must be reviewed, edited
  and affirmed by the officer who was there. Record that affirmation.
- **Disclosure.** Many prosecutors, and a growing number of state laws, require the
  report to state that AI was used to draft it, and some require the first draft to be
  retained. Build both in from the start: an "AI-assisted" attribute on the narrative,
  the tool and version, and retention of the generated draft alongside the final text.
- **The source recording is the evidence.** A narrative drafted from audio should link
  to the recording it came from.
- **Errors are confident and plausible.** Drafts can invent details, drop a "not", or
  misattribute speech. Tools that insert deliberate check-points for the officer to
  resolve exist for this reason.
- **Do not let a model decide.** Classification suggestions (NIBRS code, charge,
  solvability) are suggestions with the rule shown. Charging, probable cause and
  bias-motivation findings are human decisions.
- **CJIS applies.** Sending report text, audio or criminal justice information to a
  model is a transmission to a service provider. It needs the same agreements,
  encryption, personnel screening and audit as any other vendor, and the data must not
  be used to train models outside the agency's control. See `ncic-cjis`.
- **Bias and language.** Summaries can change tone or emphasis. Keep original
  statements, especially those of victims, witnesses and non-English speakers.

## Officer experience and wellness

- Report-writing time is the largest single complaint officers have about an RMS. Every
  required field should trace to a reporting duty or a real downstream use.
- Exposure to traumatic material is a wellness issue for records staff and analysts as
  well as officers. Do not display graphic images or child-exploitation material by
  default; require a deliberate action, and log it.
- Officer personal information (home address, family, photographs) is protected by
  statute in many states and is a safety issue everywhere. Keep it out of public output
  and out of general user search.
