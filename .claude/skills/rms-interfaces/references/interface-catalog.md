# Interface catalog

One section per outside system: what it is, what flows in each direction, what
triggers the exchange, how identity is matched, and the problems that recur. Formats
are described in `standards-and-formats.md`; build patterns in
`integration-patterns.md`.

## Contents

- [Computer-aided dispatch](#computer-aided-dispatch)
- [State message switch, NCIC and Nlets](#state-message-switch-ncic-and-nlets)
- [Crime reporting to the state and FBI](#crime-reporting-to-the-state-and-fbi)
- [Fingerprints, Livescan and criminal history](#fingerprints-livescan-and-criminal-history)
- [Jail management](#jail-management)
- [Courts](#courts)
- [Prosecutors](#prosecutors)
- [Electronic citations](#electronic-citations)
- [Crash reporting](#crash-reporting)
- [Property, evidence and the crime lab](#property-evidence-and-the-crime-lab)
- [Digital evidence and body-worn cameras](#digital-evidence-and-body-worn-cameras)
- [Licence plate readers](#licence-plate-readers)
- [N-DEx and regional data sharing](#n-dex-and-regional-data-sharing)
- [GIS, geocoding and address validation](#gis-geocoding-and-address-validation)
- [Pawn and secondhand dealer reporting](#pawn-and-secondhand-dealer-reporting)
- [Registries and specialist files](#registries-and-specialist-files)
- [Notification and victim services](#notification-and-victim-services)
- [Other feeds](#other-feeds)
- [Legacy data migration](#legacy-data-migration)

## Computer-aided dispatch

CAD records calls for service and unit activity in real time. It is the most valuable
interface an RMS has, because it removes the first screen of every report.

| Direction | Content |
|---|---|
| CAD to RMS | Call or event number; report number if CAD issues it; call type as received and as closed; priority; times (call received, entered, dispatched, en route, arrived, cleared); location (address as entered, validated address, coordinates, common place name, beat, district, zone); caller name and phone; units and officers assigned with their times; disposition codes; dispatcher remarks; persons and vehicles run during the call |
| RMS to CAD | Premise history and hazards for an address; prior incidents; caution flags on persons and vehicles; active warrants and protective orders; in some designs, report number assignment |

- **Trigger.** Either when a unit requests a report number (CAD or RMS issues it and
  an incident shell is created at once) or when the call closes with a disposition that
  requires a report. Updates follow until the call is closed.
- **Identity.** The CAD event number and the RMS incident number are different things.
  Carry both on the incident. One call can produce several reports and one report can
  relate to several calls.
- **Ownership.** CAD owns times and unit history; do not let them be edited in the RMS.
  The RMS owns classification: the offense reported is often not the call type
  dispatched.
- **Recurring problems.** CAD addresses that fail RMS validation or geocode
  differently. Call types mapped one-to-one onto offenses. Officer identifiers that
  differ between systems. Remarks containing query results (criminal justice
  information) flowing into an RMS narrative. Duplicate shells when a call is reopened.
  Time zones and clock drift between systems.
- **Design.** Treat the transfer as creating a draft the officer completes. Show the
  CAD data as a read-only panel on the incident. Keep the full CAD event history
  retrievable for records requests.

## State message switch, NCIC and Nlets

Every query of a person, vehicle, gun or article, and every entry of a warrant, missing
person or stolen item, travels through the state's message switch (in Texas, TLETS,
operated by DPS). See the `ncic-cjis` skill for the files, transactions and rules.

| Function | What the RMS does |
|---|---|
| Query from a record | Build the inquiry from the name, vehicle or property record (name and date of birth, licence number and state, plate and state, VIN, serial number), send it, show the responses. One user action usually fans out to state files, NCIC and Nlets |
| Entry support | Assemble an entry from the warrant, missing-person or stolen-property record using NCIC field formats and codes, submit it, and store the returned NCIC number (NIC) and state record number on the RMS record |
| Maintenance | Modify, locate, clear and cancel from the RMS record when its status changes, so the two never disagree |
| Hit confirmation | Receive and answer confirmation requests against agency records within the time limits, with a log |
| Validation | Produce the periodic validation list from the state and record that each record was checked against its source documents |

- **Access.** The connection needs the state's approval, an interface agreement,
  certified interface software or the state's own client, operator certification, and
  fingerprint-based background checks for everyone with access. Many agencies run
  queries in a separate state-provided terminal and never integrate. Plan for both.
- **Responses.** They arrive asynchronously, as several messages, as formatted text and
  increasingly as XML. They are criminal justice information. The safe default is to
  display and not store. If the agency wants a response attached to a case, that is a
  deliberate, logged action by a user with a stated purpose.
- **Every transaction is logged** with operator, terminal or device, time, purpose and
  the subject. The state audits these logs.
- **Recurring problems.** Local picklist values that are not NCIC codes. Entries made
  in the state terminal and never recorded in the RMS, so a cleared warrant stays
  active nationally or a recovered vehicle stays stolen. Automatic queries with no
  requesting officer or purpose.

## Crime reporting to the state and FBI

Content is covered in `nibrs-ucr-reporting`. As an interface:

- Monthly batch, flat file or XML, uploaded to a state portal or sent by web service.
- The state returns an error file and a warning file, sometimes immediately and
  sometimes days later, and may return more after the FBI processes the data.
- The interface is a loop: generate, submit, load the response, attach each error to
  its incident, correct, resubmit.
- Keep per-incident submission state and every file sent and received.
- The state certifies a vendor or an agency before accepting production data, and
  certification is repeated for a new specification version.

## Fingerprints, Livescan and criminal history

A Livescan station captures fingerprints, palm prints and photographs at booking and
submits them to the state identification bureau, which searches its AFIS and forwards
to the FBI's Next Generation Identification system.

| Direction | Content |
|---|---|
| RMS or jail system to Livescan | Demographics, descriptors, arrest details and charges, so the operator does not retype them. The state's arrest tracking number is assigned here or by the device |
| Livescan to state and FBI | An EBTS transaction with text records and images |
| Back to the agency | Transaction control number, state identification number (SID), FBI number (UCN), the identification decision and a rap sheet response |

- Store the transaction control number and the returned identifiers on the arrest and
  on the person. A SID or FBI number that comes back attached to a different name
  record than expected is strong evidence for a merge or evidence of an alias.
- The charge list sent to Livescan must use the state's offense code table (state
  statute codes), not NIBRS codes. Both mappings hang off the same charge record.
- In Texas the arrest is reported to DPS for the Computerized Criminal History file
  with an incident tracking number (TRN) and a suffix per charge. Prosecutor and court
  dispositions are later reported against that number, so the RMS and the jail system
  must keep it and pass it on.
- Mobile fingerprint readers in the field perform identification-only searches and
  return a hit or no hit.

## Jail management

When the agency runs a jail, booking may live in the RMS or in a separate jail system.
When the county runs it, the city agency sends arrest data and wants status back.

| Direction | Content |
|---|---|
| RMS to jail | Arrestee identity and descriptors, arrest details, charges with statute and level, arresting officer, warrant references, property taken, medical or safety alerts noted by the officer |
| Jail to RMS | Booking number, booking photo, identifiers confirmed by fingerprints, bond set, charges as booked, custody status changes, release date and reason |

- Charges change between arrest and booking. Keep the arrest charges as written and
  record the booked charges as a separate stage.
- Photographs taken at booking are the best identity images the agency will get. Bring
  them back into the name record with date and source.
- Medical screening data stays in the jail system.

## Courts

| Direction | Content |
|---|---|
| RMS to court | Citations (violator, vehicle, violations, court date, officer); complaints and probable cause affidavits; warrant requests; officer availability |
| Court to RMS | Case number assigned; hearing dates and subpoenas; dispositions; warrants issued, recalled and served; protective orders; failure-to-appear notices |

- Municipal and justice courts take citations in volume, usually as a nightly file or
  an API call per citation, in the court vendor's format.
- The court's case number, the citation number and any arrest tracking number are the
  joining keys.
- Warrant recall is the highest-risk flow: an arrest on a recalled warrant is a false
  arrest. Process recalls immediately and reconcile the full active list regularly.
- Corrections after transmission go through the court's amendment process. The
  interface needs an "amended" message or the court will hold a different citation
  from the agency.
- Subpoena and court-date feeds matter to officers. Showing them in the RMS is a
  frequent request.

## Prosecutors

- Case filing: the complete package for a charging decision (reports, supplements,
  statements, evidence list, video links, criminal history, lab results), increasingly
  through a prosecutor portal or an e-filing standard.
- Discovery: everything, with a record of what was provided and when, and later
  additions. See `modern-policing-practices/references/records-law-and-release.md`.
- Returns: charging decision, charges filed, declinations with reasons, requests for
  further investigation, final dispositions.
- Declined and dismissed cases matter to the RMS for exceptional clearances and for
  expunction eligibility.

## Electronic citations

Handheld or in-car software issues citations, prints a copy for the violator and
transmits the data.

- The device needs reference data pushed to it: statutes and fine amounts, courts and
  appearance dates, officers, streets, and numbering blocks.
- It reads the driver licence barcode and often the registration barcode (see
  `devices-and-field-hardware.md`), and may run a state query.
- A citation is legally issued when the violator receives it. On arrival in the RMS it
  is already immutable. Import it as issued, never as a draft.
- Numbers must be unique across devices working offline: allocate ranges per device or
  compose the number from a device identifier and a sequence.
- Offline is normal. Devices queue and sync; the import must tolerate late and
  out-of-order arrivals and exact duplicates.
- The same citation goes to the court. Decide whether the device vendor, the RMS or
  both send it, and make sure only one does.
- Warnings and stop-data-only records come through the same path.

## Crash reporting

Crash reports follow a state form built on the MMUCC guideline and go to the state
transportation or public safety agency. In Texas the form is the CR-3, submitted to
TxDOT's Crash Records Information System through the CRASH application or an approved
electronic submission, within ten days.

- Many agencies write crashes in the state's own application and want only a summary
  and a link in the RMS: report number, date, location, people and vehicles for the
  master indices.
- If the RMS captures the crash, it must pass the state's validation rules, which are
  as extensive as NIBRS edits, and usually a certification.
- A crash can also be a crime (intoxication assault, hit and run). The crash report and
  the offense report are separate records about one event, linked.
- Crash report release is restricted to parties named in statute. Many agencies sell
  copies through a state or vendor portal.
- Diagrams, commercial vehicle and hazardous-materials sections are the hard parts.

## Property, evidence and the crime lab

- Evidence systems manage items, barcoded labels, storage locations, chain of custody,
  audits, dispositions and destruction. The RMS sends the incident, the item
  descriptions and the people involved; the evidence system returns item numbers,
  status and current location.
- Each custody transfer is a record: item, from, to, date and time, purpose, signature.
- Lab requests send the item list and the examinations requested. Results come back as
  a report document and sometimes structured data (drug identification and weight,
  blood alcohol, DNA and latent print hits).
- Firearms: recovered crime guns are traced through ATF and test-fired for ballistic
  imaging. Store the trace and imaging reference numbers on the property record.
- Serial-numbered property is queried against, and entered into, state and NCIC files.
- Final disposition (return to owner, auction, destruction, forfeiture) needs authority
  and often a court order, recorded on the item.

## Digital evidence and body-worn cameras

- Video, audio and photographs live in a digital evidence system. The RMS holds
  references.
- RMS or CAD to the evidence system: incident number, call type or category, officer,
  time window and location, so recordings are tagged and given a retention category
  automatically.
- Evidence system to RMS: the list of media for an incident with identifiers, deep
  links, who recorded them and when.
- Sharing with the prosecutor usually happens from the evidence system, but the RMS
  case package should list what exists.
- Removal rules apply to the media as well as the report. An expunction or retention
  action in the RMS should produce a task or a message for the evidence system.

## Licence plate readers

- Fixed and vehicle-mounted cameras read plates and compare them with hot lists built
  from NCIC and state stolen-vehicle, wanted-person and alert files, plus local lists.
- A hit is a lead to be confirmed against the live file before any stop.
- The RMS stores confirmed hits that led to action and, for investigations, the fact
  that a historical search was run, with case number, user and reason.
- Bulk read data stays in the reader system under its own retention limit.
- Outbound: local hot-list entries (for example a vehicle linked to an open case) with
  an expiry.

## N-DEx and regional data sharing

The FBI's National Data Exchange (N-DEx) lets agencies search each other's incident,
arrest, booking, incarceration and supervision records. Regional and state systems do
the same on a smaller scale, and many states run a hub that collects local RMS data
and forwards it to N-DEx.

- Outbound, on a schedule or on change: incidents with persons, vehicles, property,
  locations, narratives and their relationships, as NIEM-based XML.
- The agency chooses what to share. Common exclusions: juvenile records where the law
  requires, sealed and restricted records, internal investigations, open sensitive
  cases, narratives.
- Corrections, deletions, sealings and expunctions must propagate. A sharing interface
  with no delete message is a compliance problem.
- Shared data stays the property of the contributing agency. Anyone who finds a record
  must verify it with that agency before acting on it.
- Access is controlled by the CJIS rules, and searches are logged with a purpose.

## GIS, geocoding and address validation

- Every location should resolve to coordinates and to the agency's reporting areas
  (beat, district, zone, council district, census geography).
- Sources, in order of preference: the agency's own address points and street
  centrelines (the same data the 911 system uses), then a commercial geocoder.
- Keep the address as entered, the standardized address, the coordinates, the match
  method and quality, and the areas assigned. Reporting areas change, so store the
  area on the event at the time and keep the ability to re-derive it.
- Intersections, mile markers, block ranges, common place names and "rear of" locations
  all need to be enterable. A geocoder that only accepts postal addresses will lose a
  large share of police locations.
- Outbound to mapping and analysis tools: point data as a feature service or file. See
  `police-analytics` for location masking before anything is public.
- A commercial geocoding service receives the address of every incident. Check the
  service terms and the agency's policy before sending victim and juvenile locations
  to a third party.

## Pawn and secondhand dealer reporting

Dealers report transactions (item description, serial number, seller identity) under
state or local law, often through a commercial service. Matching serial numbers and
descriptions against stolen property records generates leads. The inbound volume is
large and almost none of it relates to a crime, so keep it out of the master name index
until a match is made.

## Registries and specialist files

- **Sex offender registry**: the local agency registers and verifies offenders and
  reports to the state registry. Registration events, addresses, vehicles, employment
  and photographs with verification dates.
- **Missing persons clearinghouse** and **protective order registry**: state files fed
  through the message switch or a portal.
- **Gang and intelligence databases**: separate systems with their own entry criteria
  and review cycles.
- **Firearms**: licence-to-carry status and firearm trace results arrive as query
  responses.
- **Alarm permits, business licences, trespass notices**: local files that officers
  want at the address level.

## Notification and victim services

- Automated victim notification services tell registered victims about custody status
  changes. They are fed mainly from jail systems.
- Case-status portals and text updates for crime victims draw on RMS data: report
  number, assigned investigator, status changes.
- Online reporting portals let the public file minor reports. Treat these as inbound,
  untrusted drafts that a records clerk reviews before they become incidents.

## Other feeds

- **Suspicious activity reports** to a fusion center, under the national SAR standard
  and its behaviour-based criteria.
- **Alarm companies to dispatch**, gunshot detection, camera networks and real-time
  crime centers: these land in CAD first.
- **Records requests portals**: receive requests and deliver release copies.
- **Finance and HR**: citations and fees to finance; officer roster, assignments and
  status from HR. The officer roster is reference data nearly every other interface
  depends on.
- **Identity provider**: single sign-on from the city or county directory. Advanced
  authentication requirements still apply.

## Legacy data migration

Replacing an RMS means importing the old one. It is an interface that runs once and is
the hardest of all.

- Migrate master indices first, then events, then links.
- Decide whether to de-duplicate names during migration or load as they are and merge
  afterwards. Loading as they are and flagging candidates is safer.
- Keep the legacy identifier on every migrated record and mark it as migrated.
- Old code values need mapping tables, and many will have no clean target. Keep the
  original value.
- Migrated records were validated under old rules. Do not run current validation on
  them unless they are edited.
- Sealed, expunged and juvenile status must come across, or the migration re-exposes
  protected records.
- Reconcile counts by year and type between old and new, and have records staff
  spot-check real cases.
