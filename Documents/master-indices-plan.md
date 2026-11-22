# Master indices plan: meeting LEITSC section 2

Status: planned, nothing built yet. Written 2026-11-22.

This plan brings the application's master indices up to section 2 ("Master Indices") of
the LEITSC national RMS functional standard. The standard names five indices: Name (MNI),
Vehicle (MVI), Property (MPI), Location (MLI) and Organization (MOI). The application has
two of them, partly complete, and lacks the other three.

## Read before starting any phase

- `.claude/skills/rms-data-entry/SKILL.md` and its `references/master-indices.md` (field
  lists, matching signals, merge rules) and `references/leitsc-functional-standard.md`
  (the "Master Indices" section is the requirement text). The full standard is
  `Documents/leitsc_law_enforcement_rms_systems.pdf`.
- `Documents/records-module-blueprint.md` and `Documents/feature-template.md` for the
  shape every new module follows.
- `CLAUDE.md` and `ARCHITECTURE.md` for project conventions.
- The `ncic-cjis` skill before choosing descriptor, vehicle, gun or article code values,
  and the `nibrs-ucr-reporting` skill before choosing property codes.

## State of the code when this plan was written

Verify these before building; the project is growing.

| Index | What exists | Where |
|---|---|---|
| Name | `Name` aggregate with `NameTypes.Person` and `NameTypes.Business`. Fields: last or business name, first, middle, suffix, sex, race, date of birth, one driver licence (number and state), height, weight, hair, eyes, place of birth, FBI number, local number, SSN, citizen flag, deceased date, three phones with extensions, primary and secondary location ids, record number. Mugshots link through `MugshotLink` | `Modules.Records.Domain/Entities/Name.cs`, `Modules.Records.Application/Names`, `Modules.Records.UI/Pages/Names` |
| Location | `Location` aggregate, jurisdiction-scoped. Fields: street number, pre and post direction, street name, street type, apartment or suite, city, state, zip, country, a free-text `Coordinates` string, one `CommonPlaceName`, comments, formatted address, record number | `Modules.Records.Domain/Entities/Location.cs`, `Modules.Records.Application/Locations`, `Modules.Records.UI/Pages/Locations` |
| Vehicle | No index. `CitationVehicle` is a child row of one citation: plate number, plate state, plate year, model year, make, style, colour, commercial flag, hazardous material flag. No VIN, no model, no owner | `Modules.Records.Domain/Entities/CitationVehicle.cs` |
| Property | Nothing. No property entity and no evidence module | |
| Organization | Only the `Business` name type | `Modules.Records.Domain/Common/NameTypes.cs` |

Use cases that exist for names and locations: create, update details, soft delete,
restore, lock acquire, renew and release, get by id, get by record number, list by
jurisdiction, search. There is no duplicate matching, no merge, no alias and no history
of changed values anywhere in the application or domain code.

How records reach the indices today:

- `Incident` holds `LocationId` only. It has no link to any person, vehicle or property.
- `Arrest` holds `NameId` and `LocationId`, with `ArrestNameSnapshot` as the as-of-arrest
  copy of the person.
- `Citation` holds `DefendantNameId` and `LocationId`, with `CitationNameSnapshot` and
  `CitationVehicle`.
- Relationship pages exist for names, locations, incidents, arrests and citations
  (`Modules.Records.Application/Relationships`).

## Gaps against the standard

| Index | Missing |
|---|---|
| Name | Aliases and monikers; additional dates of birth; current and past descriptors (history); ethnicity; scars, marks and tattoos; location history; employer; known associates and relationship data; modus operandi; NCIC fingerprint classification; state identification number and other identifier types; a match step before create (sound-alike, phonetic, diminutive first names, age, sex, race); merge of two or more records; unlink and relink of a report from one name to another |
| Location | Street intersections as a location type; more than one common place name; numeric X/Y/Z coordinates; geofile validation with agency reporting areas; an unverified-address flag with review; premise information (occupancy, floor, premise type); queries by address range and by area |
| Vehicle | The whole index: VIN, plate history, model, registered owner, attributes, search on those items, and a list of all events for a vehicle |
| Property | The whole index: make, model, brand, description, distinguishing characteristics, serial number, NCIC property codes, and automatic cross-reference for matches on entry |
| Organization | Organization types beyond business (gang, school, shopping centre, government); aliases and trade names; tracked changes of name and location; a list of all associated records; member links |
| All five | Involvement links from incidents to persons, vehicles, property and organizations; one query across the indices that shows all related records; index-to-index links (person to place, person to person, person to vehicle) |

## Phases

Phase 1 comes first. Phases 2 to 6 each depend on phase 1 and are otherwise independent,
so each ships as its own pull request. Phase 7 comes last.

Every phase follows `Documents/records-module-blueprint.md`: aggregate and factory with
domain events, commands with FluentValidation validators, read model with an idempotent
projector and a rebuild path, EF Core configuration with migrations for both the SQLite
and SQL Server providers, Blazor pages with a thin UI service over MediatR, and domain,
application and integration tests.

### Phase 1: shared foundation

- Involvement links between a report and an index entry: owner type, owner id, index
  entry id, role, date and sequence number. Follow the existing `NarrativeLink` and
  `MugshotLink` owner-type pattern, with one link entity per index.
- A matching service used by every "search before create" screen. It returns ranked
  candidates with the evidence for each ("same licence number", "date of birth differs by
  one digit"). The user decides; nothing merges automatically.
- A dated-history pattern for values that change over time: previous value, effective
  date, who changed it and the source report.
- New picklist types in `PicklistTypes` and `PicklistDefaults`. Where NCIC or NIBRS
  defines the values, the picklist `Value` is the code and the `Label` is the text.

### Phase 2: Name index upgrade

- Child collections on `Name`: aliases with a type (alias, prior name, moniker,
  misspelling) and additional dates of birth; identifiers as (type, value, issuing
  authority) covering driver licence, state ID, SSN, state identification number, FBI
  number, local number and other; dated physical descriptors; scars, marks and tattoos
  with coded body location and type plus description; address history linked to
  `Location` with type and dates; phones and email with type; employers; associates and
  relatives with a relationship type.
- New fields: ethnicity (separate from race), modus operandi, NCIC fingerprint
  classification, and an explicit unidentified flag for John Doe entries.
- Matching on create and as a background job: normalised name form, phonetic comparison,
  a nickname table for diminutives, date-of-birth transposition, and search across
  aliases and additional dates of birth.
- Merge, unmerge and relink as domain operations on `Name` that raise events, are
  restricted by role, record both ids with the user and reason, and keep the retired
  record number resolvable. Snapshots on arrests and citations stay unchanged; only the
  link moves.
- Persons on incidents with a role (victim, suspect, witness, reporting party and the
  rest of the list in the skill's `incident-report-entry.md`) and a snapshot, following
  `ArrestNameSnapshot`.
- Keep SSNs out of domain event payloads, logs and exports, as the existing code does.

### Phase 3: Location index upgrade

- An intersection location type (two street references, no number) and multiple common
  place names stored as searchable aliases.
- Replace the `Coordinates` string with latitude, longitude, elevation, source and
  accuracy, with a data migration for existing values.
- A verified flag. An address that fails validation is still accepted, flagged, and
  listed in a review queue.
- A geofile table mapping address ranges or areas to beat, district and reporting area.
  The values are copied onto each report at event time because boundaries change.
- Premise information: premise type, occupancy, floor, and dated, sourced hazard notes
  with a review date.
- Search by address range and by area, and duplicate detection on create.

### Phase 4: Vehicle index (new module)

- `Vehicle` aggregate: VIN (17 characters for 1981 and later, no I, O or Q, check digit
  validated; shorter VINs accepted with a warning), year, make, model, style, primary and
  secondary colour in NCIC vehicle codes, vehicle type, features as text.
- Plates as dated children: number stored without spaces or punctuation, state, expiry
  year, plate type.
- Links to the name index with a role and dates: registered owner, lienholder, driver.
- Status history: stolen, recovered, towed, impounded, released, with date and report.
- Turn `CitationVehicle` into a snapshot that carries a source vehicle id, and backfill
  index rows from existing citations.
- Vehicle involvements on incidents and arrests, with the plate at the time.
- Search by partial plate, plate without state, VIN suffix and description.

### Phase 5: Property index (new module)

- `PropertyItem` aggregate, one row per identifiable item: NIBRS property description
  code as the category, NCIC article and gun codes, make or brand, model, colour, size,
  serial number (upper case, no punctuation, with "none" and "unknown" as coded states),
  owner-applied number, distinguishing characteristics, firearm fields and drug fields.
- Items that cannot be told apart (cash, loose drugs) are recorded per report with
  quantity and value and are not matched across reports.
- The involvement carries loss type (aligned with NIBRS Type Property Loss), date, value,
  quantity, recovered date and value, and an owner link.
- Automatic cross-reference on serial number and owner-applied number whenever a
  property record is entered.
- Evidence custody (tag number, storage location, chain of custody, disposition) is a
  separate later module that references property items. Do not put custody fields on the
  index row.

### Phase 6: Organization index

- Organization type (gang, school, shopping centre, government body, other agency,
  business), aliases and trade names, tracked history of name and location changes,
  contacts, and dated member links to persons with a role and source.
- Gang and associate data is criminal intelligence in many jurisdictions. Keep it
  separable from the plain record and check the `modern-policing-practices` skill for
  retention and review rules.

### Phase 7: cross-index query

- One search across all five indices that returns every related record.
- A relationships page for each new index, matching the existing ones.
- Index-to-index links: person to person, person to place, person to vehicle, person to
  organization.
- Read-model rebuild coverage for every new projection, and a check that linked reports
  are filtered by the viewer's agency and permissions.

## Not in this plan

- The NCIC, state database and mobile computing interfaces that the standard lists as
  exchanges on the indices. See the `rms-interfaces` skill.
- Links to event types that do not exist yet: field interviews, crash reports, booking,
  warrants, licences and permits. Each new module adds its own involvements when built.
- The evidence module.

## Open decisions

These were proposed to the project owner and not yet answered. Confirm before the phase
that depends on each.

1. **Organizations (phase 6).** Recommended: extend the name index with an organization
   type instead of adding a new aggregate. The standard permits it, existing `Business`
   names and snapshots stay valid, and one search box finds both. A separate aggregate is
   the better choice only if gang intelligence needs its own retention rules.
2. **Geofile source (phase 3).** Recommended: start with a manually maintained area table
   and add an optional geocoder later, unless agency GIS files are available.
3. **Order after phase 1.** Names come first here because matching and merge protect data
   quality for every other index. If NIBRS export is the nearer goal, move property
   (phase 5) ahead of locations (phase 3).
