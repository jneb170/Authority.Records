# Standards and message formats

What each standard is for, what it looks like, and what to watch for. Version numbers
are those known when this file was written (November 2026). Always work from the
version the receiving party names in its interface document.

## Contents

- [NIEM](#niem)
- [N-DEx submissions](#n-dex-submissions)
- [NIBRS flat file and XML](#nibrs-flat-file-and-xml)
- [NCIC and Nlets messages](#ncic-and-nlets-messages)
- [EBTS and ANSI/NIST-ITL biometric transactions](#ebts-and-ansinist-itl-biometric-transactions)
- [AAMVA driver licence and ID barcode](#aamva-driver-licence-and-id-barcode)
- [Vehicle registration and VIN barcodes](#vehicle-registration-and-vin-barcodes)
- [MMUCC and state crash schemas](#mmucc-and-state-crash-schemas)
- [CAD exchanges and EIDO](#cad-exchanges-and-eido)
- [Court filing: ECF](#court-filing-ecf)
- [Geospatial formats](#geospatial-formats)
- [Images, documents and video](#images-documents-and-video)
- [General-purpose transport and security](#general-purpose-transport-and-security)
- [Quick chooser](#quick-chooser)

## NIEM

The National Information Exchange Model is a shared XML vocabulary (with JSON
guidance) for government data exchange. It grew out of the Global Justice XML Data
Model, and its Justice domain covers people, incidents, arrests, charges, vehicles,
property, courts and corrections. NIEM 5.2 is a current 5-series release, and
maintenance has moved to the NIEMOpen project under OASIS.

- NIEM is a dictionary and a set of naming and design rules. It does not define a
  message. A specific exchange is defined by an **Information Exchange Package
  Documentation (IEPD)**, also called a message specification: a subset schema of NIEM
  elements, extension schemas for anything NIEM lacks, constraints, sample instances
  and business rules.
- Two systems "using NIEM" cannot talk to each other unless they implement the same
  IEPD.
- Characteristics to expect: long element names, many namespaces (`nc:` core, `j:`
  justice, `structures:`), objects defined once and connected by separate association
  elements that reference them by ID (`structures:id` and `structures:ref`), code
  lists as enumerated types, and extensive optionality.
- Build approach: generate or hand-write serialization for the specific IEPD, validate
  outgoing instances against its schemas in tests, and keep sample instances from the
  IEPD as fixtures. Do not model the domain on NIEM's structure; map to it at the
  boundary.

## N-DEx submissions

N-DEx accepts incident and arrest data, and booking, incarceration, probation and
parole data, through NIEM-based IEPDs published by the FBI (the incident and arrest
IEPD is at version 4.0). Earlier submissions used the Logical Entity eXchange
Specification (LEXS).

- A submission describes an event with its entities (persons, organizations, vehicles,
  property, locations, phone numbers) and the associations between them, plus narrative
  and attachments.
- Each record needs a stable agency-assigned identifier so that later submissions can
  update or delete it.
- Agencies usually submit through a state or regional hub with its own onboarding
  rules. Access to search is through the FBI's Law Enforcement Enterprise Portal or a
  connected regional system.
- Data-sharing rules (which records, whether narratives, juvenile handling) are set by
  the agency and enforced in the extract.

## NIBRS flat file and XML

Covered in the `nibrs-ucr-reporting` skill: fixed-width segments in
`nibrs-ucr-reporting/references/record-layouts.md`, and the NIEM-based NIBRS XML IEPD as the alternative carrier. The
state program dictates the format and adds its own segments or elements.

## NCIC and Nlets messages

- **NCIC** transactions are identified by a message key (MKE) and carry fields
  identified by message field codes (MFC) such as NAM, DOB, SEX, RAC, LIC, LIS, VIN,
  VMA, SER, OCA, in a defined order with a period as the field separator in the legacy
  format. The NCIC Operating Manual defines every transaction and the NCIC Code Manual
  every code. See `ncic-cjis`.
- **Nlets** carries state-to-state traffic. Common message types: driver licence query
  and response (DQ, DR), vehicle registration query and response (RQ, RR), criminal
  history (IQ identity query, FQ full record, AQ additional query, with their
  responses), hit confirmation request and response (YQ, YR) and free-form
  administrative messages (AM). Nlets supports both legacy text and NIEM-based XML, and
  responses from different states differ in content and layout.
- **Rap sheets** returned through III and Nlets may follow the Joint Task Force
  standardized rap sheet specification in XML or arrive as formatted text.
- **In practice** the RMS talks to the state switch's interface (a socket or web
  service with the state's envelope, authentication and device identifiers), not to
  NCIC or Nlets directly. The state's interface control document defines the envelope
  and often its own message variants.
- Text responses are meant for people to read. Parsing them into fields is fragile.
  Prefer XML responses where the state offers them, and treat any parsed value as
  unverified until an operator confirms it.

## EBTS and ANSI/NIST-ITL biometric transactions

The ANSI/NIST-ITL standard defines a file format for exchanging fingerprint, palm,
face and other biometric data. The FBI's **Electronic Biometric Transmission
Specification (EBTS)** profiles it for submissions to Next Generation Identification;
version 11.2 is dated 20 September 2023. States publish their own profiles on top
(Texas DPS has one).

A transaction file is a sequence of typed logical records:

| Record type | Content |
|---|---|
| Type-1 | Transaction information: type of transaction, date, originating and destination agency identifiers, transaction control number, and the list of records that follow |
| Type-2 | Descriptive text: name, aliases, date of birth, sex, race, height, weight, eye and hair colour, place of birth, identifiers, arrest date, charges, and other fields required by the transaction type |
| Type-4 | Fingerprint images, 500 pixels per inch, WSQ-compressed (legacy) |
| Type-14 | Variable-resolution fingerprint images, including 1000 pixels per inch |
| Type-15 | Palm print images |
| Type-10 | Face, and scar, mark and tattoo images |
| Type-7, 9, 13, 17 and others | Miscellaneous images, minutiae, latent prints, iris |

Transaction types an RMS will hear about:

| Code | Meaning |
|---|---|
| CAR | Criminal Tenprint Submission (Answer Required) |
| CNA | Criminal Tenprint Submission (No Answer Necessary) |
| SRE | Submission Results, Electronic: the identification response |
| ERRT | Tenprint transaction error |

What matters for the RMS: it almost never builds these files. The Livescan device
does. The RMS supplies the Type-2 demographic and charge data to the device in the
device vendor's import format, so the codes it sends (sex, race, eye, hair, state
offense codes) must be the ones the state's profile accepts, and it stores what comes
back: the transaction control number (TCN), the state identification number and the
FBI number.

Facial images for identification follow capture guidance in the ANSI/NIST-ITL face
profile (frontal pose, neutral expression, plain background, even lighting, defined
head size in the frame). A booking photo taken to that guidance is usable for
automated comparison; a casual photo is not.

## AAMVA driver licence and ID barcode

US and Canadian driver licences and ID cards carry a PDF417 two-dimensional barcode on
the back, encoded to the AAMVA DL/ID Card Design Standard. The 2025 edition is current;
cards in circulation were issued under many earlier editions (the 2020 edition is
AAMVA version 10), so a parser must accept old versions.

**File structure**

| Part | Content |
|---|---|
| Compliance indicator | `@` |
| Separators | Data element separator: line feed (0x0A). Record separator: 0x1E. Segment terminator: carriage return (0x0D) |
| File type | `ANSI ` (with a trailing space) |
| Issuer identification number | Six digits identifying the issuing jurisdiction |
| AAMVA version number | Two digits |
| Jurisdiction version number | Two digits |
| Number of entries | Two digits: how many subfiles follow |
| Subfile directory | For each subfile: a two-character type (`DL` or `ID`, or `Z` plus a letter for jurisdiction-specific data), a four-digit offset and a four-digit length |
| Subfiles | The type code, then data elements. Each element is a three-character identifier followed immediately by its value and a line feed. The subfile ends with a carriage return |

**Data elements most used by an RMS** (identifiers from the 2009 and later editions)

| ID | Element | Notes |
|---|---|---|
| DAQ | Customer ID number | The licence or ID number |
| DCS | Family name | |
| DAC | First name | |
| DAD | Middle name or names | |
| DCU | Name suffix | Optional |
| DDE, DDF, DDG | Truncation indicators for family, first and middle names | T truncated, N not truncated, U unknown. A truncated name must not overwrite a full name on file |
| DBB | Date of birth | MMDDCCYY on US cards, CCYYMMDD on Canadian cards |
| DBC | Sex | 1 male, 2 female, 9 not specified. Map to NCIC and NIBRS letters |
| DAY | Eye colour | Three-letter ANSI D-20 codes (BLK, BLU, BRO, GRY, GRN, HAZ, MAR, PNK, DIC, UNK) |
| DAZ | Hair colour | Optional. D-20 codes (BAL, BLK, BLN, BRO, GRY, RED, SDY, WHI, UNK). These are close to, but not the same as, NCIC codes |
| DAU | Height | Three digits and a unit: `070 in` or `178 cm` |
| DAW, DAX | Weight in pounds, weight in kilograms | Optional |
| DCE | Weight range | Optional single digit band |
| DAG, DAH | Address street line 1 and line 2 | |
| DAI | City | |
| DAJ | Jurisdiction (state or province) code | |
| DAK | Postal code | Eleven characters: ZIP+4 without the hyphen, padded |
| DCG | Country | USA or CAN |
| DBD | Document issue date | |
| DBA | Document expiration date | |
| DCA, DCB, DCD | Vehicle class, restrictions, endorsements | Jurisdiction-specific codes |
| DCF | Document discriminator | Identifies the specific issued document |
| DDA | Compliance type | F for REAL ID compliant, N for non-compliant |
| DDB | Card revision date | |
| DDD | Limited duration document indicator | |
| DDK, DDL | Organ donor, veteran indicators | Do not store unless there is a reason |
| DCL | Race or ethnicity | Optional and rarely present. Do not rely on it |

Parsing rules learned the hard way:

- Find elements by identifier, not by position. Order is not guaranteed.
- Read the AAMVA version from the header before interpreting. Version 1 cards used
  different elements, including a single full-name field (DAA).
- Some jurisdictions have deviated from the standard at times: wrong offsets in the
  directory, missing separators, names in a combined field. Be tolerant, and if the
  directory offsets look wrong, fall back to scanning for element identifiers.
- Trim padding, and treat `NONE`, `UNK` and all-space values as absent.
- The date format depends on the country, not on the version alone.
- A scan fills the form. It does not prove the document is genuine, and it does not
  replace a query of the issuing state's driver file.
- Match the scanned person to the master name index with the normal search-before-
  create rules. A scan must not silently create a new name record or overwrite one.
- The barcode holds personal data covered by driver privacy law. Keep only the fields
  the record needs; do not store the raw barcode string.
- Record that the data came from a scan, which is better evidence than typed entry.

Commercial driver licences, military IDs and passports are different. Passports and
many foreign IDs carry a machine-readable zone read by optical character recognition
under ICAO Document 9303, not a PDF417 barcode.

## Vehicle registration and VIN barcodes

- Many states print a barcode on registration documents or windshield stickers. There
  is an AAMVA specification for them, but adoption and content vary by state. Test with
  real samples from the states the agency meets most before promising this feature.
- The VIN is printed as a linear barcode (Code 39 or Code 128) or a 2D code on the
  door-jamb label and often the dashboard plate. Some VIN barcodes carry a leading `I`
  prefix character, giving 18 characters; strip it before validation. Validate with
  the check digit algorithm in `rms-data-entry/references/validation-and-ux.md`.
- A VIN decodes to manufacturer, attributes and model year. NHTSA offers a public
  decoding service; a local table of manufacturer identifiers and year codes is enough
  to prefill make and year offline.

## MMUCC and state crash schemas

The Model Minimum Uniform Crash Criteria is NHTSA's voluntary guideline for the data
elements a crash report should collect (crash, vehicle, driver, occupant, non-motorist,
roadway, and dynamic elements for commercial vehicles, fatalities and automation). The
6th edition was published in January 2024 and revised in February 2025. Each state
defines its own report form and electronic schema with reference to it, and the state
schema is what an RMS must implement. In Texas that is the CR-3 and the TxDOT
submission specification.

## CAD exchanges and EIDO

- There is no single dominant CAD-to-RMS wire standard. Most links use the CAD
  vendor's API, database views or message queue, sometimes shaped by NIEM-based
  exchange specifications developed by IJIS, APCO and the LEITSC project.
- NENA's **Emergency Incident Data Object (EIDO)** is the Next Generation 911 standard,
  in JSON, for passing incident information between emergency communications centers
  and to other systems. Expect it to become the usual carrier for CAD-to-CAD and
  increasingly CAD-to-RMS exchange in NG911 regions.
- APCO standards cover adjacent exchanges, such as alarm company to dispatch (the ASAP
  to PSAP service).
- Whatever the carrier, the content is the list under "Computer-aided dispatch" in
  `interface-catalog.md`.

## Court filing: ECF

OASIS LegalXML **Electronic Court Filing** (ECF, versions 4.x and 5) defines filing
assembly, filing review and court record operations as NIEM-based messages, and is
used by many state e-filing systems, mostly for prosecutor and attorney filings.
Citation transfer to limited-jurisdiction courts is far more often a vendor-specific
file or API. Ask the court which it uses.

## Geospatial formats

| Format or service | Use |
|---|---|
| WGS 84 latitude and longitude (EPSG:4326) | Store coordinates in this. Seven decimal places is far more precision than the data has |
| State plane or other projected systems | Agency GIS layers are often in these. Convert at the boundary |
| GeoJSON | Simple exchange of points and polygons with web maps and analysis tools. Coordinate order is longitude, latitude |
| Shapefile, file geodatabase, GeoPackage | How agencies hand over beat and district boundaries |
| Esri feature and map services, OGC WMS and WFS | Live layers from the city or county GIS |
| NG911 GIS data model | Address points, road centrelines and service boundaries maintained for 911. The best local source for address validation |

Assign reporting areas by point-in-polygon against the boundary layer in force on the
event date, and store the result with the event.

## Images, documents and video

- Mugshots and scene photographs: JPEG, keeping the original file and its metadata.
  Hash on intake.
- Documents: PDF, preferably PDF/A for records that must be readable for decades.
- Signatures: an image plus the capture metadata (who, when, on what device, what was
  displayed). A picture alone is weak evidence.
- Video: left in the evidence system in its native format with a hash. Proprietary
  player formats from business camera systems are a known problem; record what was
  collected and how it can be played.

## General-purpose transport and security

- REST over HTTPS with JSON for modern vendor APIs; SOAP with WS-Security for many
  state systems; SFTP file drops for courts and batch reporting; message queues inside
  a vendor suite; HL7 and FHIR only at the edges with EMS and hospitals.
- Authentication by mutual TLS, API keys or OAuth client credentials. Per-agency
  credentials, rotated, never in source control.
- Encryption in transit meeting the CJIS Security Policy whenever criminal justice
  information is involved (see `ncic-cjis`).
- Idempotency keys or natural keys on every write, and correlation identifiers on
  every exchange.

## Quick chooser

| Task | Standard to look at first |
|---|---|
| Send incidents to another agency or a state hub | The hub's NIEM IEPD; N-DEx IEPD |
| Send crime statistics | NIBRS flat file or NIBRS XML, as the state requires |
| Query or enter wanted, stolen and missing records | State switch interface document; NCIC Operating and Code Manuals |
| Prefill a person from an ID card | AAMVA DL/ID barcode |
| Send arrest data to a fingerprint station | State EBTS profile and the Livescan vendor's import format |
| Send a crash report | The state crash schema (MMUCC-based) |
| Receive dispatch data | CAD vendor API; EIDO where NG911 is deployed |
| File a case or citation with a court | The court vendor's format; ECF for e-filing |
| Exchange map data | GeoJSON or the agency's GIS services |
