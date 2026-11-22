# Master indices

A master index holds one record per real-world thing and links it to every report it
appears in. The LEITSC standard names five: Name (MNI), Vehicle (MVI), Property (MPI),
Location (MLI) and Organization (MOI). This file describes what each normally holds, how
entries are matched and merged, and the traps.

## Contents

- [Shared rules](#shared-rules)
- [Master Name Index](#master-name-index)
- [Matching and duplicate detection](#matching-and-duplicate-detection)
- [Merging and unmerging](#merging-and-unmerging)
- [Master Vehicle Index](#master-vehicle-index)
- [Master Property Index](#master-property-index)
- [Master Location Index](#master-location-index)
- [Master Organization Index](#master-organization-index)
- [Involvements](#involvements)

## Shared rules

- One row per real thing. Everything else is a link with a role, a date and a source
  report.
- Identity fields (date of birth, VIN, serial number) change only by correction.
  Descriptive fields (address, phone, hair colour, plate, vehicle colour) change over
  time, so keep the previous values with the date and the report that supplied them.
- Every change records who, when and from which report. Investigators ask "where did we
  get this address" years later.
- An index entry is visible wherever the tenant rules allow, but the reports linked to it
  are filtered by the viewer's agency and permissions. Showing that a person has a linked
  record the viewer cannot open is itself a disclosure, so decide per deployment whether
  to show a count, a locked row or nothing.
- Deleting an index entry that has links is almost never right. Merge it or mark it
  inactive.

## Master Name Index

Holds persons and, in most systems, businesses and other non-person names.

### Person: identity

| Field | Notes |
|---|---|
| Last, first, middle, suffix | Separate fields. Suffix is a picklist (JR, SR, II, III, IV). No titles or ranks in name fields. Keep hyphens and apostrophes as entered; build a normalised search form separately |
| Aliases and prior names | Unlimited. Each has a type: alias (AKA), maiden or prior name, nickname or moniker, misspelling seen on a document. Aliases are searched with the same weight as the primary name |
| Date of birth | One primary. Additional dates of birth are common (people give false ones) and are stored like aliases |
| Sex, race, ethnicity | Coded. Use NCIC and NIBRS values (see the `ncic-cjis` and `nibrs-ucr-reporting` skills). Race and ethnicity are separate fields in both standards |
| Place of birth, citizenship | State or country code |
| Deceased date | Suppresses warrant and contact workflows; the record stays searchable |
| Juvenile status | Derived from date of birth and the event date, never stored as a flag on the person. A person is a juvenile for one report and an adult for the next |

### Person: identifiers

Each identifier is a (type, value, issuing authority) triple, many per person.

| Type | Notes |
|---|---|
| Driver licence or state ID | Number, state, class, expiry. The most reliable everyday identifier |
| Social Security Number | Sensitive. Mask on screen, restrict by role, audit every view, keep out of logs, exports and event payloads |
| State identification number (SID) | Assigned by the state repository after fingerprinting |
| FBI number (UCN) | Assigned by the FBI after fingerprinting |
| Local or agency number | The agency's own person number, often printed on jackets and older paper files |
| Other | Passport, military ID, alien registration, tribal ID, student ID, inmate number |

A fingerprint-backed number (SID, FBI) is the only strong proof two records are the same
person. Everything else is evidence, not proof.

### Person: description

Height, weight, hair colour, eye colour, complexion or skin tone, build, facial hair,
glasses, handedness, and scars, marks and tattoos (SMT). SMT entries have a coded body
location and type plus a free-text description, and ideally a photo. Descriptions are
dated: a person index should show the latest and let the user see the history.

### Person: contact and associations

- Addresses with type (home, mailing, work, temporary, homeless or transient) and dates.
  Link to the Master Location Index instead of storing text.
- Phones with type, and email addresses. Normalise for search, display as entered.
- Employer, school, occupation.
- Associates, relatives and gang affiliation. Gang and associate data is criminal
  intelligence in many jurisdictions and carries its own retention and review rules (see
  the `modern-policing-practices` skill). Keep it separable from the plain name record.
- Vehicles associated with the person (owner, driver, known to use).

### Person: caution and alert flags

Officer-safety and handling flags shown prominently wherever the name appears: armed and
dangerous, violent tendencies, escape risk, known to resist, medical or mental health
condition, suicidal, communication needs, sex offender registrant, protection order
party, active warrant. Each flag needs a source, an entry date, a reviewer and an expiry
or review date. An unreviewed flag from ten years ago is a liability, and flags are
frequently challenged in court and in public records requests.

### Business and other names

Legal name, trade name (DBA), type, identifiers (tax ID, licence numbers), address,
phones, responsible party and emergency contacts (key holders). A business can be a
victim, a location owner or a complainant. Keep it in the same index with a name type so
one search box finds both.

## Matching and duplicate detection

Run a match whenever a name is about to be created, and again as a background job.

| Signal | Strength | Notes |
|---|---|---|
| Same SID or FBI number | Definitive | Fingerprint-backed |
| Same driver licence number and state | Very strong | Watch for keying errors and reissued numbers |
| Same SSN | Strong | Shared and stolen SSNs exist; never auto-merge on SSN alone |
| Same last name, first name and date of birth | Strong | Twins and common names produce false positives |
| Phonetic or fuzzy name match and same date of birth | Moderate | Soundex, Double Metaphone or Jaro-Winkler on a normalised name |
| Name match with date of birth off by transposition, or one digit, or day and month swapped | Moderate | Very common keying errors |
| Nickname equivalence (William, Bill, Billy) and same date of birth | Moderate | Needs a nickname table |
| Name match and same address or phone | Supporting | |
| First and last name swapped | Supporting | Common with unfamiliar naming conventions |

Design rules:

- Normalise before comparing: upper-case, strip punctuation and spacing, collapse hyphens
  and compound surnames into both joined and split forms, remove suffixes.
- Search aliases, prior names and additional dates of birth, not only the primary values.
- Present candidates ranked with the evidence shown ("same licence number", "date of birth
  differs by one digit"). The user decides. Automatic merging is reserved for definitive
  identifiers and even then is logged and reversible.
- Allow partial searches: last name plus year of birth, age range, first initial, a
  descriptor such as a tattoo. Officers search with whatever a witness gave them.
- "John Doe" and unidentified persons are legitimate entries. Give them an explicit
  unidentified flag so they do not all match each other.

## Merging and unmerging

- A merge chooses a survivor, moves every link, alias, identifier, address and photo to
  it, and keeps the loser's number as a retired alias so old paperwork still resolves.
- Field conflicts are resolved by the user per field, with the losing value preserved as
  history or as an alias.
- Record the merge as an event with both ids, the user, the reason and the evidence.
- Unmerge must be possible. That means the merge event has to store which links and
  values came from which side.
- Merging is a privileged action. Many agencies restrict it to records staff.
- In this codebase a merge is a domain operation on the `Name` aggregate that raises
  events so read models and the audit trail follow. Reports that hold snapshots keep
  their snapshot unchanged; only the link moves.

## Master Vehicle Index

One row per vehicle, identified by VIN when known.

| Field | Notes |
|---|---|
| VIN | 17 characters for 1981 and later, never containing I, O or Q. Validate the check digit (see `validation-and-ux.md`). Older or foreign vehicles have shorter VINs: accept them with a warning |
| Plate number, state, year of expiry, plate type | A vehicle has many plates over time and a plate can move between vehicles. Model plates as dated children of the vehicle. Store the plate without spaces or punctuation |
| Year, make, model, style, colour (primary and secondary) | Use NCIC vehicle codes so the record can be sent to NCIC and the state without translation |
| Vehicle type | Automobile, truck, motorcycle, trailer, recreational vehicle, bus, construction or farm equipment, aircraft, boat. Boats have their own identifiers (hull number, registration) |
| Owner and other involved persons | Links to the name index with a role and dates: registered owner, lienholder, driver, passenger |
| Features | Damage, decals, aftermarket parts, window tint. Free text is acceptable here |
| Status history | Stolen, recovered, towed, impounded, evidence, released, with dates and the report number |

Search by partial plate (wildcards for unknown characters), by plate ignoring state, by
VIN suffix (last six or eight) and by description (colour plus make plus partial plate).

## Master Property Index

One row per identifiable item. Items that cannot be told apart (cash, loose drugs, a box
of tools with no serials) are recorded per report with quantity and value and are not
candidates for cross-report matching.

| Field | Notes |
|---|---|
| Category and description code | Use the NIBRS Property Description code as the category so reporting needs no mapping |
| Make or brand, model, colour, size, caliber | |
| Serial number | Upper-case, no spaces or punctuation, exactly as NCIC expects. "None" and "unknown" are distinct coded states, not text in the serial field |
| Owner-applied number (OAN) | A number the owner engraved, often a licence number |
| Quantity and unit | Quantity 1 for serialised items |
| Value | Whole dollars. Record whose estimate it is |
| Firearm-specific | Make, model, caliber or gauge, type (pistol, revolver, rifle, shotgun), action, barrel length, finish, importer. Use NCIC gun codes |
| Drug-specific | Type, quantity and unit using NIBRS codes |
| Involvement | Per report: stolen, recovered, seized, found, lost, damaged, burned, counterfeited, evidence, safekeeping, with date and value. These line up with NIBRS Type Property Loss codes |

Evidence handling (tag or barcode number, storage location, chain of custody, lab
submissions, disposition) is a separate module that references property items. Do not put
custody fields on the index row.

## Master Location Index

| Field | Notes |
|---|---|
| Structured address | Number, pre-direction, street name, street type, post-direction, unit type and number, city, state, postal code, county, country. This project already stores these parts |
| Intersection | Two street references with no number. Model it as a location type, not as text in the street field |
| Common place name | "Walmart", "Central High School", "Mile marker 214". Searchable aliases of an address |
| Coordinates | Latitude and longitude with the source (geocoder, GPS, manual pin) and accuracy |
| Geographic assignments | Beat, district or zone, reporting area or grid, city council district, census tract. Derived from a geofile: a maintained table mapping address ranges or polygons to areas. Store the values on the report at the time of the event, because boundaries change |
| Location type | Residence, business, school and so on. For reporting, the NIBRS Location Type is recorded per offense, so a location-level type is only a default |
| Premise hazards and notes | Gate codes, dogs, prior weapons calls. Dated, sourced and reviewed like person caution flags |

Address validation should standardise (ST versus STREET), verify against the geofile or a
geocoder when available, and still accept an unverified address with a flag. Officers
must be able to record "behind the grain elevator" when that is all there is.

## Master Organization Index

Organizations that are not ordinary businesses or that matter as groups: gangs, clubs,
schools, government bodies, other agencies. Fields: name, aliases, type, address,
contacts, members (links to the name index with a role and dates), identifying symbols.
Some systems fold this into the name index with a name type. Either works; what matters
is that a person's membership is a dated link with a source.

## Involvements

The link between an index entry and a report is where most of the useful data lives.

| Link | Minimum fields |
|---|---|
| Person to report | Role (see `incident-report-entry.md`), sequence number, age at the time, snapshot of description, injuries, statement taken, relationship to other persons on the report |
| Vehicle to report | Role (suspect vehicle, victim vehicle, stolen, recovered, towed, involved in crash), plate at the time, driver and owner links, damage |
| Property to report | Loss type, date, value, quantity, recovered date and value, owner link |
| Location to report | Role (occurred at, arrest location, recovery location, residence of), area assignments at the time |
| Organization to report | Role (victim business, suspect group, employer) |

An "involvements" or "relationships" view on each index entry lists every report it
appears in with role and date. This project has that view for names, locations and the
record types; any new index should get one too.
