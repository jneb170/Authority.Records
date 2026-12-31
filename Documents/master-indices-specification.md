# Master Indices Specification

This document defines the five master indices an RMS needs, the data each must hold, and
the rules they share, so that each index can be built as its own module without rework.
It follows the LEITSC *Standard Functional Specifications for Law Enforcement RMS*
(section 2, PDF at `Documents/leitsc_law_enforcement_rms_systems.pdf`) and uses NCIC and
NIBRS code tables wherever they exist.

Build each index as a separate module using `Documents/records-module-blueprint.md` and
`Documents/feature-template.md`.

## 1. What a master index is

A master index holds **one record per real-world thing** and links that record to every
report the thing appears in. The report says what part the thing played; the index says
what the thing is. Querying one index entry returns every involvement it has ever had.

| Index | One record per | Status in Authority.Records |
|---|---|---|
| Master Name Index (MNI) | Person or business | Built (`Name` aggregate). Core identity only; see gaps in 4.7 |
| Master Location Index (MLI) | Address, intersection or named place | Built (`Location` aggregate). Address parts only; see gaps in 7.4 |
| Master Vehicle Index (MVI) | Vehicle or other conveyance | Not built. Vehicles exist only as free text inside `CitationVehicle` |
| Master Property Index (MPI) | Identifiable item of property | Not built |
| Master Organization Index (MOI) | Gang, school, government body, club, other group | Not built |

## 2. Where a fact lives

Every field in this document is one of three kinds. Deciding the kind first is what keeps
the indices correct.

| Kind | Meaning | Examples | Stored |
|---|---|---|---|
| **Identity** | True of the thing for its whole life. Changes only by correction | Date of birth, VIN, serial number | On the index record. Corrections are audited |
| **Current** | True of the thing now, and different later | Address, phone, hair colour, plate, vehicle colour | On the index record as dated child rows. Earlier values are kept and viewable |
| **Event** | True of the thing's part in one report | Role, injury, value stolen, age at the time | On the link between the report and the index record, never on the index record |

Descriptors that matter legally on the day (how the arrestee was described, which plate
was on the car) are also copied to the report as a **snapshot**. `ArrestNameSnapshot` and
`CitationNameSnapshot` already do this; every new event type follows the same pattern.

## 3. Rules every index follows

These apply to all five indices. Build them once as shared behaviour where possible.

1. **One row per real thing.** Everything else is a link with a role, a date and a source
   report.
2. **Search before create.** Any screen that can create an index record searches first
   and shows ranked candidates with the evidence for each match. The user decides whether
   to link or create.
3. **History is kept.** Current-kind fields are dated rows. Each row records the value,
   the effective date, the user and the source report that supplied it.
4. **Provenance on every change.** Who, when, and from which report.
5. **Coded values use the national code.** A picklist `Value` is the NCIC or NIBRS code
   and the `Label` is the human text. A coded "unknown" is a valid value; a blank is not
   the same thing.
6. **Merge, never delete.** A record with links is merged into a survivor or marked
   inactive. The loser's record number stays resolvable as a retired alias.
7. **Merge is reversible.** The merge event stores which links and values came from which
   side, the user, the reason and the evidence. Merging is a privileged action, limited to
   administrators, supervisors and records staff (section 11).
8. **Relink is possible.** A report linked to the wrong index record can be unlinked and
   linked to the right one, with an audit entry.
9. **Snapshots do not move.** A merge or a later edit to the index record never changes a
   snapshot held by an approved report.
10. **An involvements view on every record.** Each index record lists every report it
    appears in, with role and date. `GetRecordRelationships` does this today for names
    and locations.
11. **Visibility is filtered at the link.** The index record is visible wherever tenant
    rules allow; the linked reports are filtered by the viewer's agency and permissions.
    Whether a hidden linked report shows as a count, a locked row or nothing is a
    per-deployment decision.
12. **Sensitive values stay out of events and logs.** SSNs and similar identifiers are
    masked on screen, role-restricted, audited on view and excluded from domain event
    payloads.
13. **Standard record plumbing.** Each index record has a GUID identity, a display record
    number, tenant keys, soft delete, optimistic concurrency and pessimistic locking, as
    `Name` and `Location` already do.

## 4. Master Name Index

Holds persons and businesses in one index with a name type, so one search finds both.

### 4.1 Person identity

| Field | Kind | Coding | Notes |
|---|---|---|---|
| Last, first, middle name | Identity | Text | Separate fields. Keep hyphens and apostrophes as entered; store a normalised search form alongside |
| Suffix | Identity | Picklist | JR, SR, II, III, IV. No titles or ranks |
| Date of birth | Identity | Date | One primary |
| Additional dates of birth | Current | Date list | False or conflicting dates given. Searched like the primary |
| Aliases and prior names | Current | Typed list | Type: alias (AKA), maiden or prior name, nickname or moniker, misspelling seen on a document. Unlimited. Searched with the same weight as the primary name |
| Sex | Identity | NCIC SEX | |
| Race | Identity | NCIC RAC (same letters as NIBRS) | |
| Ethnicity | Identity | NCIC ETN / NIBRS | A separate field from race in both standards |
| Place of birth | Identity | NCIC state or country code | |
| Citizenship | Current | NCIC country code | A country, not a yes/no flag |
| Deceased date | Identity | Date | Suppresses warrant and contact workflows; record stays searchable |
| Unidentified flag | Identity | Boolean | For John Doe and unknown persons, so they do not all match each other |

Juvenile status is **not stored**. It is derived from date of birth and the event date,
because the same person is a juvenile on one report and an adult on the next.

### 4.2 Person identifiers

Many per person. Each is a row of type, value, issuing authority, and optional expiry.

| Type | Notes |
|---|---|
| Driver licence or state ID | Number, state, class, expiry. The most reliable everyday identifier |
| Social Security Number | Sensitive; see rule 12 |
| State identification number (SID) | Assigned by the state repository after fingerprinting |
| FBI number (UCN) | Assigned by the FBI after fingerprinting |
| Local agency number | The agency's own person number |
| Other | Passport, military ID, alien registration, tribal ID, student ID, inmate number. NCIC MNU type prefixes apply |

Only fingerprint-backed numbers (SID, FBI) prove two records are the same person.

### 4.3 Person description

All Current kind, dated, with the latest shown and history available.

| Field | Coding | Notes |
|---|---|---|
| Height | Stored as total inches | Entered as feet and inches, in one box (510, 5-10, 5'10" or 70; `HeightField` in the React app); converted to NCIC HGT only at an interface |
| Weight | Stored as pounds | |
| Hair colour, eye colour | NCIC HAI, EYE | |
| Skin tone | NCIC SKN | |
| Build, facial hair, glasses, handedness | Picklists | |
| Scars, marks and tattoos | NCIC SMT code plus free-text description | Many per person. Coded body location and type; link to a photo when one exists |
| Photos | `Mugshot` / `MugshotLink` | Dated; one marked as current |

### 4.4 Person contact and associations

| Field | Kind | Notes |
|---|---|---|
| Addresses | Current | Many. Each is a link to the Master Location Index with a type (home, mailing, work, temporary, transient or homeless) and from and to dates |
| Phones | Current | Many. Type, number, extension. Normalised for search, displayed as entered |
| Email addresses | Current | Many |
| Employer, school, occupation | Current | Employer and school link to the name or organization index when known |
| Associates and relatives | Current | Person-to-person link with a relationship type, dates and source |
| Organization membership | Current | Link to the organization index with role, dates and source (see section 8) |
| Associated vehicles | Current | Link to the vehicle index with role: owner, driver, known to use |

Gang and associate data is criminal intelligence in many jurisdictions and carries its
own review and retention rules. Keep it separable from the plain name record.

### 4.5 Caution and alert flags

Shown prominently wherever the name appears. Examples: armed and dangerous, violent
tendencies, escape risk, known to resist, medical or mental health condition, suicidal,
communication needs, sex offender registrant, protection order party, active warrant.

Each flag is a row holding: flag type (NCIC CMC code where one exists), source report,
entered by and date, reviewed by and date, and an expiry or next-review date. A flag with
no review date is not allowed.

### 4.6 Business names

| Field | Notes |
|---|---|
| Legal name | Primary search field |
| Trade name (DBA) | Searched like an alias |
| Business type | Picklist |
| Identifiers | Tax ID, licence and permit numbers, as typed rows |
| Address, phones, email | Same structures as a person |
| Responsible party and key holders | Links to person records with a role and contact priority |

### 4.7 Matching signals

| Signal | Strength | Action |
|---|---|---|
| Same SID or FBI number | Definitive | May auto-link when a region administrator switches automatic linking on (section 11); logged |
| Same driver licence number and state | Very strong | Present as top candidate |
| Same SSN | Strong | Never auto-merge on SSN alone |
| Same last name, first name and date of birth | Strong | Twins and common names give false positives |
| Phonetic or fuzzy name match with same date of birth | Moderate | Soundex, Double Metaphone or Jaro-Winkler on the normalised name |
| Name match with date of birth off by one digit, transposed, or day and month swapped | Moderate | |
| Nickname equivalence (William, Bill, Billy) with same date of birth | Moderate | Needs a nickname table |
| Name match with same address or phone | Supporting | |
| First and last name swapped | Supporting | |

Search must also accept partial input: last name plus year of birth, an age range, a
first initial, or a descriptor such as a tattoo.

### 4.8 Gaps in the current `Name` aggregate

| Area | Today | Needed |
|---|---|---|
| Aliases, additional dates of birth | None | Typed child rows, included in search |
| Identifiers | One licence number and state, FBI, local, SSN as single columns | Identifier child rows; add SID, licence class and expiry |
| Ethnicity | None | Coded field |
| Citizenship, place of birth | `IsCitizen` boolean; free-text place | Country and state codes |
| Description | Height, weight, hair, eye | Skin tone, build, SMT rows; history of changes |
| Addresses | Two fixed location references, no type or dates | Typed, dated address rows |
| Phones, email | Three fixed phone slots; no email | Typed child rows |
| Caution flags | None | Reviewed, expiring flag rows |
| Unidentified persons | None | Flag |
| Business fields | Name only | DBA, type, identifiers, key holders |
| Duplicate detection | `SearchNames` only | Ranked match on create, plus a background duplicate job |
| Merge, unmerge, relink | None | Domain operations on `Name` that raise events |
| Scope | Agency-scoped | Decide agency or jurisdiction scope (section 11) |

## 5. Master Vehicle Index

One record per vehicle or other conveyance, identified by VIN when known.

### 5.1 Data

| Field | Kind | Coding | Notes |
|---|---|---|---|
| VIN | Identity | NCIC VIN | 17 characters for 1981 and later, never containing I, O or Q; validate the check digit. Accept shorter VINs for older or foreign vehicles with a warning. "Unknown" is a coded state, not text |
| Vehicle type | Identity | Picklist | Automobile, truck, motorcycle, trailer, recreational vehicle, bus, construction or farm equipment, boat, aircraft |
| Model year | Identity | NCIC VYR | Four digits |
| Make | Identity | NCIC VMA | Coded |
| Model | Identity | NCIC VMO | Coded per make |
| Style | Identity | NCIC VST | Coded |
| Colour, primary and secondary | Current | NCIC VCO | Vehicles get repainted; keep history |
| Plates | Current | NCIC LIC, LIS, LIY, LIT | Dated child rows: number, state, expiry year, plate type. A vehicle has many plates over time and a plate can move between vehicles. Store without spaces or punctuation |
| Owner-applied number | Identity | NCIC OAN | |
| Features | Current | Free text | Damage, decals, aftermarket parts, window tint |
| Commercial and hazardous-material indicators | Current | Boolean | Already captured on `CitationVehicle` |
| Boat identifiers | Identity | NCIC boat fields | Hull number and registration, when the type is boat |
| Persons | Current | Link to MNI | Role and dates: registered owner, lienholder, driver, known user |
| Status history | Current | Picklist | Stolen, recovered, towed, impounded, evidence, released; each with date and report number |

### 5.2 Search and matching

- Search by full or partial plate with wildcards for unknown characters, by plate
  ignoring state, by VIN suffix (last six or eight), and by description (colour plus make
  plus partial plate).
- Same full VIN is definitive. Same plate number and state is strong but time-bound,
  since plates move. Year, make, model and colour alone are supporting only.
- Vehicles with no VIN and no plate are legitimate (a witness saw "a red pickup"). They
  are recorded on the report and are not candidates for cross-report matching.

### 5.3 As specified for roadmap 1.9

`Documents/specs/1.9-vehicle-index.md` refines 5.1 and 5.2:

- Colour and features are plain columns on the vehicle, not dated rows: each report's copy
  of the vehicle keeps what that report saw. (The audit log names the field that changed, never
  the old value. From roadmap 1.29 a changed value is kept as a dated fact, which is what
  section 3 asks of current-kind fields: `Documents/specs/1.29-index-history.md`.)
- Commercial and hazardous-material indicators are event facts (the report's involvement and
  the citation), not fields of the vehicle.
- Persons are fixed roles (registered owner, lienholder, lessee, known user) with the basis
  of each link (a registration record, a report, the owner's statement); a driver or
  passenger on one report stays on that report.
- A stolen, recovered or damaged vehicle is one property row on the report whose item names
  the vehicle; the NIBRS loss facts live there, the identity on the vehicle.
- Boat identifiers (hull number, registration) are a follow-up.
- A vehicle with no VIN, plate or owner-applied number is kept to the agency that entered it.

### 5.4 State before 1.9

`CitationVehicle` holds plate, plate state and year, model year, and free-text make,
style and colour. It has no VIN and no model. When the MVI is built, it becomes the
citation's snapshot of an MVI record, with make, style and colour converted to coded
values.

## 6. Master Property Index

One record per **identifiable** item. Items that cannot be told apart (cash, loose
drugs, a box of unserialised tools) are recorded on the report with quantity and value
and do not enter the index. (As built in 1.10 they are item rows marked not identifiable,
visible only to the agency that entered them and never matched.)

### 6.1 Data

| Field | Kind | Coding | Notes |
|---|---|---|---|
| Category | Identity | NIBRS Property Description (data element 15) | Using the NIBRS code as the category means reporting needs no mapping |
| Article type | Identity | NCIC article codes | For items that may be entered as stolen |
| Make or brand, model | Identity | Text or NCIC code | |
| Serial number | Identity | NCIC SER | Upper-case, no spaces or punctuation. "None" and "unknown" are distinct coded states |
| Owner-applied number | Identity | NCIC OAN | |
| Colour, size, description | Current | Text | |
| Firearm fields | Identity | NCIC gun codes | Make, model, caliber or gauge, type, action, barrel length, finish, importer |
| Owner | Event | Link to MNI | On the property-to-report link, not the item (roadmap 1.10, decision D11 in `Documents/specs/1.10-property-index.md`): the owner a report records is that report's fact |
| Photos and documents | Current | Attachments | |

Quantity, unit, value, loss type and drug type and quantity are **event** facts. They
belong on the property-to-report link (section 9), using NIBRS Type Property Loss (data
element 14) and the NIBRS drug codes.

### 6.2 Search and matching

- Every property entry anywhere in the system checks the index by serial number and
  owner-applied number.
- Same serial number with same make is very strong. Serial number alone is strong, since
  manufacturers reuse numbers across product lines. Description alone never matches.
- Search by serial fragment, by category plus make, and by owner.

### 6.3 Boundary with evidence

Tag or barcode number, storage location, chain of custody, lab submissions and
disposition belong to a separate property and evidence module that references index
records. No custody fields go on the index row.

## 7. Master Location Index

One record per address, intersection or named place. Shared across the agencies of a
jurisdiction, as `Location` is today.

### 7.1 Data

| Field | Kind | Coding | Notes |
|---|---|---|---|
| Location kind | Identity | Picklist | Street address, intersection, named place, mile marker, coordinates only, described place |
| Street number, pre-direction, street name, street type, post-direction | Identity | `Direction`, `StreetType` picklists | Standardised (ST versus STREET) |
| Unit type and number | Identity | Picklist plus text | APT, STE, LOT, BLDG |
| City, state, postal code, county, country | Identity | NCIC state and country codes | County is needed for court venue and reporting |
| Intersection | Identity | Two street references | Modelled as its own kind, not as text in the street field |
| Common place names | Current | Text list | "Walmart", "Central High School". Many per location; searchable aliases |
| Description | Identity | Free text | "Behind the grain elevator", when that is all there is |
| Latitude and longitude | Identity | Decimal numbers | Two numeric fields, plus source (geocoder, GPS, manual pin) and accuracy |
| Verified flag | Current | Boolean plus source | Unverified addresses are accepted and flagged for review |
| Geographic areas | Current | Geofile lookup | Beat, district or zone, reporting area or grid, council district, census tract |
| Default location type | Current | NIBRS Location Type | A default only; NIBRS records location type per offense |
| Premise hazards and notes | Current | Flag rows | Gate codes, dogs, prior weapons calls. Sourced, reviewed and expiring like person caution flags |
| Related names | Current | Link to MNI | Resident, owner, business at this address, key holder |

Area assignments are also copied onto each report at the time of the event, because
boundaries change.

### 7.2 Geofile

A maintained table that maps address ranges or polygons to areas. It is used to validate
and standardise an address and to derive the area assignments. An address that is not in
the geofile is still accepted, with the verified flag off.

### 7.3 Search and matching

- Search by address, address range, street, common place name, intersection, area and
  radius from a point.
- Match on standardised address parts including unit. Same coordinates within a small
  tolerance is supporting. Two units in one building are different locations.

### 7.4 Gaps in the current `Location` aggregate

| Area | Today | Needed |
|---|---|---|
| Location kind | Street name and city are required | Kinds for intersection, named place, described place; relaxed requirements per kind |
| Coordinates | One free-text string | Numeric latitude and longitude with source and accuracy |
| Unit | One `AptSuite` text field | Unit type plus number |
| County | None | Field |
| Common place names | One | Many |
| Verification | None | Verified flag and source |
| Geographic areas | None | Geofile and derived area fields |
| Premise hazards | Free-text `Comments` | Reviewed, expiring flag rows |
| Duplicate detection, merge | Match keys stored on every location (1.12 PR 4a), not yet compared on create | Standardised match on create; merge and unmerge |

## 8. Master Organization Index

One record per group that matters as a group: gangs, schools, government bodies, other
agencies, clubs, shopping centres.

| Field | Kind | Notes |
|---|---|---|
| Name | Identity | |
| Aliases and abbreviations | Current | Searched like the name |
| Organization type | Identity | Picklist |
| Addresses, phones, email | Current | Same structures as a person; addresses link to the MLI |
| Contacts | Current | Links to the MNI with a role |
| Members | Current | Links to the MNI with role, from and to dates, and source report |
| Identifying symbols | Current | Colours, signs, tattoos, graffiti tags; text plus photos |
| Territory | Current | Links to the MLI or to geofile areas |

**Design choice.** LEITSC lists businesses under the organization index. This project
already holds businesses in the name index with a name type, which is a common and
acceptable arrangement. The recommendation is to keep businesses in the MNI and use the
MOI for groups with members. Whichever is chosen, a person's membership is always a
dated link with a source, and gang membership follows criminal intelligence rules.

## 9. Involvements

The link between a report and an index record carries the event facts. Each link type is
its own table, holding the report reference, the index record reference, and:

| Link | Fields |
|---|---|
| Person to report | Role (victim, suspect, offender, arrestee, witness, complainant, reporting party, driver, owner, other), sequence number, age or age range at the time, description snapshot, injuries, statement taken, relationship to other persons on the report |
| Vehicle to report | Role (suspect vehicle, victim vehicle, stolen, recovered, towed, involved in crash), plate at the time, driver and owner links, damage |
| Property to report | Loss type, date, quantity and unit, value and whose estimate, recovered date and value, owner link, drug type and quantity |
| Location to report | Role (occurred at, arrest location, recovery location, residence of), area assignments at the time |
| Organization to report | Role (victim, suspect group, employer, school) |

Index-to-index links (person to person, person to vehicle, person to location, person to
organization) are dated, sourced rows as described in the sections above.

Today the only links are single foreign keys: `Incident.LocationId`, `Arrest.NameId`,
`Arrest.LocationId`, `Citation.DefendantNameId` and `Citation.LocationId`. An incident
cannot yet carry persons at all. Person-to-incident involvement with roles is the
highest-value missing link, and NIBRS victim and offender reporting depends on it.

## 10. Build order

1. **Shared index behaviour**: dated child rows with provenance, the match-on-create
   flow, and the merge, unmerge and relink pattern. Building these once prevents five
   different versions.
2. **MNI completion**: identifiers, aliases, ethnicity, typed addresses and phones,
   duplicate matching, merge.
3. **Person-to-incident involvements** with roles.
4. **MVI**, then convert `CitationVehicle` into a snapshot of it and add vehicle-to-report
   links.
5. **MLI completion**: location kinds, numeric coordinates, verification, geofile areas,
   premise hazards.
6. **MPI** with property-to-incident links. Evidence custody follows as its own module.
7. **MOI**, with caution flags and SMT on the MNI alongside it.

## 11. Decisions needed before building

| Decision | Options | Recommendation |
|---|---|---|
| Scope of the name index | Per agency (today) or per jurisdiction (as locations are) | Per jurisdiction, with linked reports filtered by agency. A person known to two agencies in one jurisdiction is otherwise two records |
| Businesses | In the MNI (today) or in the MOI | Keep in the MNI |
| Hidden linked reports | Count, locked row or nothing | Decide per deployment; default to nothing |
| Who may merge | Any editor or records staff only | **Decided:** holders of the `name.merge` permission (`Permissions.NameMerge`; by default administrators, supervisors and records staff), the same permission that opens the duplicate review queue |
| Duplicate on create | Advise only, confirm, or block | **Decided (issue #128), per agency with defaults:** a new name whose FBI number, SID, or driver licence number and state belongs to an existing name with the same name and nothing contradicting it is refused, and the existing record offered (`NameDuplicateIdentifierMatch`, default `Block`; `RequireReason` allows creating anyway with a reason). The same identifier with a conflict or a different name, or the same SSN, may be created with a reason: keying errors and shared or stolen numbers exist. Any other strong match, such as the same name and date of birth, needs the user to confirm a different person (`NameDuplicateStrongMatch`, default `Confirm`; `RequireReason` asks for a reason). Moderate matches only show in the panel. Creating past a match is audited with the evidence codes and reason, never the identifier values |
| Automatic linking | Never, or on definitive identifiers only | **Decided:** never by default, with a setting of the whole region that a region administrator can switch on (Admin, Name Index Settings; `jurisdiction.settings`, roadmap 3.11). When on, a new identified person whose FBI number exactly matches one existing identified person is not created; the existing record opens instead and an audit entry records the link. A match whose surname, date of birth or sex contradicts the entry creates a record instead, so a mistyped FBI number cannot swallow an entry. Entered details the existing record does not hold are not written to it: they wait on it as a proposed update, which a record writer copies into the edit form and saves (the proposal is then marked applied, under the record's lock) or dismisses. Proposals and their outcome are audited by field name, never by value. A proposal on a record later merged away shows, and is applied, on the record it was merged into. No match, or more than one, creates the record. Switching the setting is audited. SID joins the rule when an intake path supplies one on entry (imports, interfaces) |
| Code table source | Hand-built or loaded from the NCIC Code Manual | **Decided:** load the public copy NIEM publishes (NIEM 6.0 `ncic.xsd`, CC BY 4.0), embedded in the application, and have the agency check it against its current manual, which stays the authority. An administrator loads a table from the picklist's page; loading adds missing codes only, never removes or relabels, lists the agency's codes the table lacks, and is audited once per load. Thirteen tables: sex, race, ethnicity, hair, eye, skin, vehicle colour, make, style and plate type, gun type and make, article type. Not loaded: state and country (NCIC writes Nebraska NB and Canada CD where the picklists hold postal and ISO codes, so they need a code conversion first), SMT (NCIC codes combine type and body location, which the picklists split) and vehicle model (NIEM gives model codes without their make). The make tables run to thousands of codes, so the entry screens that use them need a type-ahead, not a dropdown |
