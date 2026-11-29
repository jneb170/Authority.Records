# Arrest, booking, citation, field contact and warrant entry

## Contents

- [Arrest report](#arrest-report)
- [Charges on an arrest](#charges-on-an-arrest)
- [Juvenile arrests and contacts](#juvenile-arrests-and-contacts)
- [Booking](#booking)
- [Citations and warnings](#citations-and-warnings)
- [Field interviews and contacts](#field-interviews-and-contacts)
- [Warrants](#warrants)
- [Protection orders](#protection-orders)

## Arrest report

An arrest is one person taken into custody (or cited or summoned in lieu of custody) at
one time. Two people arrested together are two arrest records linked to the same
incident. One person arrested once on charges from three incidents is one arrest linked
to three incidents.

| Field | Notes |
|---|---|
| Arrest number | Agency sequence. NIBRS calls its equivalent the Arrest Transaction Number, up to 12 characters |
| Arrestee | Link to the name index plus a snapshot of name, date of birth, address and description at the time. This project has `ArrestNameSnapshot` |
| Arrest date and time | Cannot precede the incident date. For reporting, the arrest date is when the person was taken into custody, cited or summoned |
| Arrest location | Link to the location index, with area assignments |
| Arresting and assisting officers | |
| Arrest type | Agency list such as on-view, warrant, summons, probable cause. NIBRS has three values: on-view arrest, summoned or cited, taken into custody. Keep a mapping from the agency list to those three |
| Linked incidents | One marked primary |
| Armed with | Up to two weapon types with an automatic-firearm indicator. "Unarmed" is a value |
| Age, sex, race, ethnicity, resident status at arrest | Reporting fields, taken from the snapshot |
| Warrant references | Warrant numbers and issuing courts when the arrest serves a warrant |
| Rights and notifications | Miranda given (time, by whom), consular notification for foreign nationals, guardian notified for juveniles |
| Force used, injuries | A flag that points to the use-of-force report, not the detail itself |
| Searches and seizures | Search basis (consent, incident to arrest, warrant, probable cause, inventory), items seized linking to property |
| Vehicle | Disposition of the arrestee's vehicle: towed, released to another person, left legally parked |
| DUI-specific | Field sobriety tests, breath or blood test offered, refused or result, implied consent warnings, test operator and instrument. Often a separate DUI form attached to the arrest |
| Disposition | Booked into jail, released on citation, released to guardian, transported to hospital, released without charges |

One arrest counts once for reporting even when it clears several incidents. NIBRS has a
Multiple Arrestee Segments Indicator for the case where the same arrest is attached to
more than one incident, so that the person is counted once.

## Charges on an arrest

Each charge: statute link, description, level and class, counts, offense date, the
incident it arises from, warrant number if any, and later the court case number and
disposition when the court interface returns it.

Reporting picks one arrest offense code per arrestee (the most serious as the agency
determines). The record keeps all charges. If any charge is a Group A offense the arrest
is reported as part of the Group A incident; if every charge is Group B it is a Group B
Arrest Report.

Charges change. The booking charge, the charge the prosecutor files and the charge at
conviction are often different. Keep the arrest charges as recorded at arrest and add
later stages instead of overwriting.

## Juvenile arrests and contacts

- Whether someone is a juvenile depends on state law and age at the time of the offense.
  Compute it; do not ask the officer to tick a box.
- Required extras: parent or guardian identity and time notified, school, where the
  juvenile was taken, who they were released to and when, and the disposition.
- NIBRS records the disposition of an arrestee under 18 as handled within the department
  or referred to other authorities.
- Custody time limits and sight-and-sound separation from adults are legal requirements;
  timestamps for taken into custody, arrived at facility and released matter.
- Juvenile records are restricted and usually must be kept apart from adult records. See
  "Sensitive and restricted reports" in `incident-report-entry.md`.
- Status offenses (runaway, truancy, curfew) are conduct that is only unlawful for a
  minor. Agencies track them, but check what is reportable: the FBI no longer accepts
  runaway arrests.

## Booking

Booking is intake into a detention facility. Smaller agencies book into a county jail
and receive data back; agencies that run a jail need the whole function or an interface
to a jail management system.

| Group | Fields |
|---|---|
| Identity | Name index link, booking number, booking date and time, booking officer, arresting agency, the arrest record |
| Biometrics | Fingerprints taken (transaction control number), palm prints, DNA sample where required, identifiers returned from the state and FBI (SID, FBI number) |
| Photographs | Front and profile mugshots plus scars, marks and tattoos, each tagged with the pose or body location. This project has `Mugshot` and `MugshotLink` |
| Charges | From the arrest, with bond amount and type per charge, court and next appearance |
| Personal property | Itemised inventory, cash counted, where stored, arrestee signature, release signature |
| Screening | Medical, mental health and suicide-risk questionnaire with answers, medications, injuries on arrival, intoxication. Protected health information: restrict access |
| Classification and holds | Housing classification, holds for other agencies, immigration detainers, keep-separate orders |
| Release | Date, time, type (bond, own recognizance, time served, transferred, charges dropped), released to, property returned |

Identity verification at booking is the point where a name index entry can be confirmed
by fingerprints. When the state returns a SID that belongs to a different name record,
that is a merge candidate with definitive evidence.

## Citations and warnings

A citation is a charging instrument the person receives in the field. It has legal form
requirements set by the state and often by the court, so layouts and required fields are
jurisdiction-specific. This project implements the Texas uniform citation; see
`Documents/TexasCitation/` and `Documents/texas-citation-fidelity-review.md` for the
field-by-field source.

| Group | Fields |
|---|---|
| Citation | Citation number (pre-printed book number or system-issued, never reused), issue date and time, type (traffic, non-traffic or penal, parking, municipal ordinance, warning) |
| Violator | Name index link and snapshot, licence number, state, class and endorsements, commercial licence flag, date of birth, address, phone, employer where required. This project has `CitationNameSnapshot` |
| Vehicle | Plate, state, year, make, model, colour, VIN, commercial vehicle and hazardous materials flags, owner if not the driver. This project has `CitationVehicle` |
| Violations | One or more: statute or ordinance, description, and for speeding the alleged speed, posted speed and how measured. Flags that change the fine or the court: school zone, construction zone with workers present, crash involved, commercial vehicle |
| Location and conditions | Street and cross street or block, direction of travel, city, county, plus the road, weather and traffic conditions the form asks for |
| Court | Which court, address, appearance date or the deadline to respond, whether appearance is mandatory |
| Officer | Name, ID number, agency, unit or beat |
| Acknowledgement | Violator signature (a promise to appear, not an admission) or "refused", and whether a copy was served |
| Disposition | Issued, voided (with reason and approver), sent to court, court disposition returned |

Rules worth enforcing:

- Citation numbers are accountable. Voids need a reason and supervisor approval, and gaps
  in a book are reported.
- A citation is locked once issued. Corrections after issue go through the court or a
  formal amendment process, not an edit.
- A written warning uses the same capture with a different type and no court data. Do
  not make it a separate module.
- Citations that are arrests for reporting purposes (a person cited for a Group A or
  Group B offense instead of being taken into custody) must be able to feed arrest
  reporting. Ordinary traffic infractions are not reported to the UCR program.
- Stop data: many states require race, ethnicity, search and outcome data on every
  traffic stop, whether or not a citation is written. Capture it on the citation or
  warning where one exists and on a stop record where none does. See the
  `modern-policing-practices` skill.
- Electronic citations arrive from handheld or in-car devices. Treat device-issued
  citations as already issued and immutable on arrival. See the `rms-interfaces` skill.

## Field interviews and contacts

A field interview (FI) card documents a contact that is not an arrest or an offense
report: a suspicious person, a consensual encounter, a pedestrian or vehicle stop.

| Field | Notes |
|---|---|
| Date, time, location | |
| Person or persons | Name index links with description and clothing at the time |
| Vehicle | Vehicle index link |
| Reason for contact | Coded: suspicious activity, call for service, traffic, consensual, investigative detention |
| Legal basis | For detentions: the articulable reasonable suspicion, in text |
| Actions | Pat-down, search and its basis, items found, handcuffed, released, warned, arrested |
| Associates present | Links between the persons contacted |
| Narrative | Short |

FI data is where privacy and bias concerns concentrate. Give contact types a retention
period, do not let an FI on its own create a gang or associate flag without review, and
make the reason and legal basis mandatory.

## Warrants

| Field | Notes |
|---|---|
| Warrant number, court, judge, issue date | |
| Type | Arrest, bench, capias, search, juvenile directive to apprehend |
| Subject | Name index link with the identifiers and description the court supplied |
| Charges | Statute, level, original case or citation number |
| Bond | Amount and type, or "no bond" |
| Extradition limits | How far the agency will go to pick the person up. Required for NCIC entry |
| Status | Active, served, recalled or quashed, returned unserved, expired |
| Entry in state and national files | Date entered, by whom, record number returned, validation dates |
| Service attempts | Date, officer, address tried, result |
| Service | Arrest link, date, serving officer, how confirmed with the court |

In Authority.Records the local warrant file is roadmap 1.16 (`Documents/specs/1.16-warrants.md`): the `Warrant`
record with these fields, its status changed only by recorded entries, and the active warrants shown on the name
record and in name lists, cautions first.

An active warrant drives a caution flag on the name record. Warrant status has to be
right in real time: an arrest on a recalled warrant is a false arrest. That means a
single authoritative status, immediate recall processing, and confirmation with the
originating agency before arrest. The NCIC rules for entry, hit confirmation and
validation are in the `ncic-cjis` skill.

## Protection orders

Court orders restraining one person from contacting or approaching another. Fields:
court, case number, order type (emergency, temporary, final), issue and expiry dates,
service date and who served it, protected persons, restrained person, protected
addresses, conditions (no contact, stay-away distance, firearms prohibition, child
custody terms). Officers need to see an active order on both the protected and the
restrained person's name record, with the conditions, at the moment they run the name.
