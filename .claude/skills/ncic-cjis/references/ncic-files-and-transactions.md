# NCIC files, transactions and record-keeping rules

Sourcing: the list of files is from the FBI's public NCIC description. The procedural
rules (hit confirmation, validation, timeliness, second-party checks) are as described in
public state CJIS training material and agency policies. The NCIC Operating Manual, which
agencies receive through their CJIS Systems Agency (CSA), is the authority; where this
file says "confirm", confirm there before building a rule into software.

## Contents

- [What NCIC is](#what-ncic-is)
- [The files](#the-files)
- [Transaction types and message keys](#transaction-types-and-message-keys)
- [Inquiries and how matching works](#inquiries-and-how-matching-works)
- [Entry requirements](#entry-requirements)
- [Protection Order File](#protection-order-file)
- [Hit confirmation](#hit-confirmation)
- [Locate, clear and cancel](#locate-clear-and-cancel)
- [Validation](#validation)
- [Retention](#retention)
- [Criminal history: III](#criminal-history-iii)
- [Nlets](#nlets)
- [State systems and Texas](#state-systems-and-texas)
- [What an RMS should do](#what-an-rms-should-do)

## What NCIC is

A computerised index run by the FBI CJIS Division, available around the clock to
criminal justice agencies. It is an index of records entered by agencies, not an
investigative file: each record points back to the agency that holds the underlying
document. Agencies are responsible for the accuracy, completeness and timeliness of what
they enter, and are audited on it by their CSA and the FBI.

## The files

Twenty-two files: seven property files and fifteen person files.

| Property files | Holds |
|---|---|
| Article | Stolen articles and lost public safety, homeland security and critical infrastructure items |
| Boat | Stolen boats |
| Gun | Stolen, lost and recovered weapons, and weapons used in a felony |
| License Plate | Stolen licence plates |
| Securities | Serially numbered stolen, embezzled, counterfeit or missing securities |
| Vehicle | Stolen vehicles, vehicles involved in a felony, and vehicles that may be seized under a federal court order |
| Vehicle and Boat Parts | Serially numbered stolen parts |

| Person files | Holds |
|---|---|
| Wanted Person | Persons with an outstanding warrant (federal warrants, felonies and misdemeanors) |
| Missing Person | Missing persons, including juveniles, endangered, disabled, involuntary and catastrophe victims |
| Unidentified Person | Unidentified deceased persons, living persons who cannot identify themselves, and body parts. Cross-searched against Missing Person |
| Foreign Fugitive | Persons wanted by another country |
| Identity Theft | Victims of identity theft, with a password, so officers can tell victim from impostor |
| Immigration Violator | Certain criminal aliens and persons with outstanding administrative warrants of removal |
| Protection Order | Persons subject to protection orders |
| Extreme Risk Protection Order | Court orders temporarily restricting a person from buying or possessing firearms |
| Supervised Release | Persons on probation, parole or other supervised release |
| National Sex Offender Registry | Persons required to register |
| Gang | Violent gangs and their members |
| Known or Suspected Terrorist | Known or appropriately suspected terrorists |
| Protective Interest | Persons who may pose a threat to protectees |
| Violent Person | Persons with a violent history toward law enforcement |
| NICS Denied Transaction | Persons denied a firearm transfer by the background check system |

There is also an ORI file (agency contact data), image capability (mugshots, photos of
property and identifying marks attached to records), and access through NCIC to the
Interstate Identification Index.

A local agency typically enters into Wanted Person, Missing Person, Unidentified Person,
Protection Order, Vehicle, License Plate, Gun, Article, Boat and Securities. Several
other files are populated by federal agencies or by designated state bodies.

## Transaction types and message keys

Each transaction is identified by a message key (MKE). The scheme is a verb letter plus a
file letter, sometimes with a suffix that carries a condition such as a caution
indicator.

| Verb | Prefix | Meaning | Who |
|---|---|---|---|
| Inquiry | Q | Search a file | Any authorised user |
| Entry | E | Create a record | The agency holding the supporting document |
| Modify | M | Change fields on a record | Entering agency |
| Locate | L | Report that the person or property on another agency's record has been found | The agency that found it |
| Clear | C | Remove a record because the person was apprehended or the property recovered | Entering agency |
| Cancel | X | Remove a record that is invalid or should not have been entered | Entering agency |
| Supplemental | EN, XN | Add or remove additional identifiers (aliases, extra dates of birth, extra SSNs, scars and marks) on a base record | Entering agency |

Common keys, to make the scheme concrete (confirm the full list and suffix variants in
the Operating Manual):

| Key | Transaction |
|---|---|
| QW | Wanted person inquiry. Also searches the other person files and, when vehicle data is supplied, the vehicle-related files |
| QV | Vehicle, licence plate and part inquiry |
| QG | Gun inquiry |
| QA | Article inquiry |
| QB | Boat inquiry |
| QS | Securities inquiry |
| QM | Missing person inquiry (non-unique) |
| QH, QR | III inquiry for an identity, and request for the record |
| EW, MW, LW, CW, XW | Enter, modify, locate, clear, cancel a wanted person |
| EM plus a category letter | Enter a missing person in a category (disability, endangered, involuntary, juvenile, catastrophe victim, other) |
| EV, EL, EG, EA, EB, ES | Enter a stolen vehicle, plate, gun, article, boat, security |

An RMS user rarely sees these. The state interface wraps them in its own transaction
names and screens, and those are what an integration is written against.

## Inquiries and how matching works

- Person inquiries need a name and at least one numeric identifier (date of birth is the
  usual one), or a unique identifier alone (SSN, FBI number, licence number, a
  miscellaneous number, or the NIC).
- Name matching is phonetic, and date of birth matching tolerates some variation, so an
  inquiry returns candidates. The user compares all descriptors before treating a
  response as a hit on their subject.
- Vehicle inquiries are by plate (with state when known) or VIN; guns by serial number,
  usually with make or caliber; articles by serial number and type.
- A single inquiry can produce responses from several files, plus state file responses
  from the state switch.
- Every inquiry is logged by the FBI and the state with the ORI, operator and time. III
  inquiries additionally carry a purpose code and the name of the requester.

## Entry requirements

Common to all entries:

- **Supporting documentation exists and is on file**: the warrant, the signed theft
  report, the missing person report. The entry must match it.
- **The record is "packed"**: every available identifier and descriptor is entered, not
  only the mandatory fields. More identifiers mean more chances an inquiry finds it.
- **Second-party check**: someone other than the person who made the entry compares the
  entry with the source documents and signs off. Software should record who checked and
  when, and should keep entries visibly "unverified" until then.
- **Timeliness**: entry is made promptly once the conditions are met. Commonly cited
  standards, to confirm: a wanted person is entered as soon as the decision to arrest and
  the extradition limits are settled, with three days as the outer limit; a missing
  person under 21 is entered within two hours of the agency receiving the minimum data,
  a federal requirement.
- **The OCA** (the agency's case number) is on every record so the entry can be tied to
  the report.

Wanted person specifics: the warrant must be valid and the agency must state extradition
limits (full, limited to named states or distances, or none). Caution indicators and
medical conditions are entered when known. A warrant that the agency will not extradite
on is flagged as such, and a hit on it tells other states not to detain.

Missing person specifics: category, date of last contact, physical description, dental
and medical data when available, and for juveniles the federal two-hour rule. The record
is updated with dental and other details within a set period if still missing (confirm).

Stolen vehicle and property specifics: a theft report on file, unique identifiers (VIN
or plate; serial number or owner-applied number for articles and guns), and the date of
theft. Items with no unique number cannot be entered.

## Protection Order File

Read on 2026-11-26. Sources, each named in the row: the PCO and SVC code lists in NIEM 6.0's
public `xsd/codes/ncic.xsd` (the same file `scripts/ncic-codes/extract_niem_ncic.py` reads),
and Texas DPS's published legacy message formats for protection order transactions (EPO, MPO,
XPO, CPO, ENPO; dated 31 Mar 2021) and for Texas-only temporary protection orders (ETT, XTO;
dated 05-Mar-07).
The agency's current NCIC Code Manual and the DPS interface specification are the authority.

| Field | Meaning and rule | Source |
|---|---|---|
| NAM, SEX, RAC, DOB, HGT, WGT, EYE, HAI | The person the order restrains. Required on a TCIC entry (HGT 400 to 711, WGT 050 to 499), with the usual person formats | DPS EPO format |
| PPN | Protected person's name, `LAST,FIRST MIDDLE`, required; PSX, PPR and PPB (sex, race, date of birth) or PSN (SSN) as a set | DPS EPO format |
| ISD | Issue date, `YYYYMMDD`, required | DPS EPO format |
| EXP | Expiry date, `YYYYMMDD`, later than ISD, or `NONEXP` for an order that does not expire (EPO; the ETT format allows only a date) | DPS EPO and ETT formats |
| PCO | Protection order conditions, two digits, one or more of 01 to 09, required. Conditions an order imposes that no code covers go under 08 with the text in MIS | NIEM 6.0 `PCOCodeSimpleType`; DPS EPO format |
| BRD | Brady indicator: whether the subject is disqualified from firearms under federal law. Y, N or U. DPS's formats: always Y on EPO for orders other than a magistrate's, always N on ETT for magistrate's orders. Whether the order meets the federal test is the court's and the agency's determination | DPS EPO and ETT formats (V); the Y/N/U meaning and "only a final order may carry Y or U" are SC (state manuals quoting the NCIC Operating Manual) |
| OCA or PNO | At least one: the agency's case number, or the protection order number the court assigned (3 to 15 letters, digits and hyphens) | DPS EPO format |
| CTI, CTD | The issuing court's ORI (9 characters, optional) and its name (3 to 30 characters, required in Texas) | DPS EPO format |
| SVC, SVD | Service: 1 served, 2 not served, 3 unknown; and the date of service `YYYYMMDD` | NIEM 6.0 `SVCCodeSimpleType`; DPS EPO format |
| RPP | Texas: "Relationship to Protected Person", the restrained person's relationship to the protected person, a two-digit code 01 to 19, required. The code table was not obtained | DPS EPO format; the table is in the TCIC manual |
| ADR, ADC, ADS, ADZ, ACC | Texas: the restrained person's address, city, state, ZIP and Texas county code (001 to 254), required | DPS EPO format |
| PPA, PPC, PST, PPZ, PCC | Texas: the protected person's address as a set, and county code (required); PEN to PEZ the protected person's employer as a set | DPS EPO format |
| LIC set, VIN set | The restrained person's vehicle, optional | DPS EPO format |
| MIS | Free text, up to 500 characters: terms behind PCO 08, the weapons behind PCO 07. An RMS that holds more text must abbreviate it or use a supplemental record at entry | DPS EPO format; NIEM PCO 07 and 08 text |
| CPO with DCL; XPO | Clear (date of clear) and cancel. A supplemental record (ENPO) adds aliases, dates of birth, SMT, numbers | DPS formats |

PCO codes, as NIEM 6.0 words them:

| Code | Condition |
|---|---|
| 01 | The subject is restrained from assaulting, threatening, abusing, harassing, following, interfering, or stalking the protected person and/or the child of the protected person |
| 02 | The subject may not threaten a member of the protected person's family or household |
| 03 | Protected person is granted exclusive possession of the residence or household |
| 04 | The subject is required to stay away from the residence, property, school, or place of employment of the protected person or other family or household member |
| 05 | The subject is restrained from making any communication with the protected person including but not limited to, personal, written, or telephone contact, or their employers, employees or fellow workers, or others with whom the communication would be likely to cause annoyance or alarm the victim |
| 06 | The subject has visitation or custody rights of the child(ren) named |
| 07 | The subject is prohibited from possessing and/or purchasing a firearm or other weapons as identified in the miscellaneous field |
| 08 | See the miscellaneous field for comments regarding the terms and conditions of the order |
| 09 | The protected person is awarded temporary exclusive custody of the child(ren) named |

For an RMS: store the order's conditions as codes that map to PCO (an agency's own condition
goes as 08 with its text), the issue and expiry dates as dates with a non-expiring state,
service as dated events from which SVC and SVD are derived, the court's name, ORI and order
number, and each protected person's relationship to the restrained person. The entry, its
NIC, the second-party check, validation, clear and cancel belong to the interface.

## Hit confirmation

A hit tells the officer a record exists. Before acting on it, the inquiring agency
confirms with the entering agency that the record is still valid, that the person or
property is the one in the record, and what the entering agency wants done (extradite,
hold, return property).

| Priority | Entering agency must respond within | Used when |
|---|---|---|
| Urgent | 10 minutes | The hit is the only basis for detaining the person or holding the property |
| Routine | 1 hour | The person is held on local charges, or the property is already secured |

- Requests and responses travel over Nlets as YQ (request) and YR (response) messages,
  so there is a written record. A phone confirmation is still followed by the messages.
- If there is no answer, the inquiring agency sends a second request, which also goes to
  the entering agency's state control terminal, and then a third, which also goes to the
  FBI. The request number is carried in the message.
- A response can be: confirmed, not confirmed (the record is no longer valid), or more
  time needed with a stated time.
- The entering agency must be able to answer at any hour, itself or through an agency
  that holds its records under agreement.

## Locate, clear and cancel

- After a confirmed hit and an apprehension or recovery, the finding agency places a
  **locate** on the record. For a wanted person the locate states whether the subject
  will be extradited or is being detained.
- The entering agency then **clears** the record. A record with a locate that is not
  cleared is purged after a short period (confirm the interval).
- **Cancel** removes a record that should no longer exist for a reason other than
  apprehension or recovery: a recalled warrant, a report found to be false, an entry
  made in error.
- Recall and cancellation must be immediate. A stale warrant in NCIC leads to wrongful
  arrests, and timeliness of removal is as much an audit item as timeliness of entry.

## Validation

Validation means the entering agency confirms each record is still accurate, complete
and active.

- Schedule: 60 to 90 days after entry, then every year. Vehicle, boat, gun, licence
  plate, securities and some article records are validated only at the initial 60 to 90
  day point (confirm which files your state includes in annual cycles).
- The state CSA sends each agency a list of records due. The agency checks each against
  the source document and, where possible, contacts the complainant, victim, prosecutor
  or court to confirm it is still wanted or still missing.
- The agency certifies completion by the due date. Records not validated are purged.
- Document every check: who, when, who was contacted, the outcome.

## Retention

Retention differs by file. Wanted person records stay until cleared or cancelled.
Missing person records stay until the person is located or the record is cancelled.
Stolen property records expire after a period that depends on the file and on whether a
unique identifier was entered, measured as the remainder of the entry year plus a number
of years. Take the periods from the Operating Manual; do not hard-code them from memory.
When NCIC purges a record on retention, the agency is notified, and the RMS's local copy
of the entry status should change with it.

## Criminal history: III

The Interstate Identification Index points to criminal history held by the FBI and by
participating states. It is reached through NCIC with its own inquiry transactions.

- Use is restricted to authorised purposes, identified by a purpose code on each
  request. Criminal justice investigation and criminal justice employment are different
  purposes with different codes; others cover firearms-related checks, domestic violence
  and stalking cases in court, public housing and exigent child placement (confirm the
  current list).
- Each request names the person who asked for it, not only the terminal operator.
- Criminal history is the most restricted kind of CJI. Secondary dissemination, meaning
  giving the response to anyone outside the requesting agency, is logged with recipient,
  date and reason.
- A name-based check is not a positive identification. Only fingerprints are.

Design consequence: an RMS should store the fact that a check was run and by whom, and
any identifiers returned that the agency is entitled to keep (an FBI or state ID number
confirmed by fingerprints). It should not store the rap sheet unless the CSA has approved
the design, and should never show it to users or tenants who did not request it.

## Nlets

Nlets connects the state switches, federal agencies and some international partners. It
carries messages NCIC does not:

| Message pair | Purpose |
|---|---|
| RQ / RR | Vehicle registration query and response from another state |
| DQ / DR | Driver licence query and response |
| KQ / KR | Driver history |
| IQ / IR, FQ / FR, AQ / AR | Criminal history from a state: identity query, full record, additional information |
| YQ / YR | Hit confirmation request and response |
| AM | Administrative free-text message between agencies |

Many more exist (for example for boats, snowmobiles, hazardous materials, commercial
vehicles, wildlife violations, and sex offender registrations). Responses are
increasingly XML structured to a national standard, but many states still return
formatted text, so a parser has to cope with both.

## State systems and Texas

Each state runs a message switch and one or more state files that mirror and extend
NCIC: state warrants, state stolen files, driver and vehicle records, the state criminal
history repository, protective orders, concealed-carry licences and others.

Texas:

- The Department of Public Safety is the CSA.
- **TLETS** is the telecommunications system that links Texas agencies to TCIC, NCIC,
  Nlets, driver licence and vehicle registration files.
- **TCIC** is the state counterpart to NCIC. A Texas agency's entry normally goes to
  TCIC and is forwarded to NCIC when it meets the national criteria.
- DPS publishes transaction formats for TCIC and NCIC entries and inquiries, certifies
  operators, and audits agencies. An RMS or CAD interface to TLETS needs DPS approval and
  a connection through an approved message-switch interface product or the state's
  specification.
- The computerized criminal history file is the state repository that III points to for
  Texas records.

## What an RMS should do

Even with no live interface, the RMS can remove most of the manual work and most of the
audit findings.

| Capability | Why |
|---|---|
| Hold every field NCIC needs on warrants, missing persons, stolen vehicles and property, using NCIC codes | The entry can be keyed once in the RMS and either sent through the interface or re-keyed by the terminal operator from a pick-sheet without interpretation |
| Track entry status per record: not entered, entered (NIC, date, operator), second-party checked (who, when), located, cleared, cancelled | The RMS becomes the tickler for upkeep |
| Validation worklist | Shows records due, the source document, contact details for the complainant or court, and captures the outcome |
| Recall handling | When a warrant is recalled or property recovered in the RMS, prompt or trigger the NCIC cancel or clear immediately and record that it was done |
| Hit confirmation log | Requests received and sent, priority, time received, time answered, by whom. Response time against the 10 minute and 1 hour standards is auditable |
| Inquiry result handling | Present responses clearly as unconfirmed until confirmed; attach the fact of the inquiry to the incident or stop; apply CJI rules to anything stored |
| Operator certification | Record which users are certified for which access level and when certification expires, and block interface functions for the rest |
| Purpose and requester capture | For criminal history requests, require purpose code and requester before sending |
| Audit trail | Every entry, modification, clear, cancel and inquiry made through the RMS, kept for the period the CJIS Security Policy requires |

A sensible build order for this project: warrant and stolen-property capture with NCIC
fields and codes; entry status tracking and validation worklist; then an interface
adapter to the state switch as a separate, certifiable component (see the
`rms-interfaces` skill).
