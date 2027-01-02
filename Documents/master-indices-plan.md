# Master indices plan: meeting LEITSC section 2

Status: phase 1 (shared foundation) built 2026-11-22. Phase 2 (name index) is split into
four pull requests: 2a (name record data), 2b (matching), 2c (merge, unmerge and relink) and
2d (persons on incidents) built 2026-11-22. Phases 3 to 7 not started. Written
2026-11-22. The "State of the code" table below describes the code before phase 1; the phase
sections say what was added and where.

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

Status: built. No new index and no screen changes, apart from the new picklist types and
groups on the admin picklist page. One additive migration pair,
`AddMasterIndexInvolvementsAndMatchKeys` (SQLite `20261122172029`, SQL Server
`20261122172052`), adds four tables and their indexes; nothing existing changes, so rolling
back the image is safe. No data migration: involvements start empty, and match keys fill on
the automatic read-model rebuild after deploy.

Original scope: involvement links (owner type, owner id, index entry id, role, date,
sequence number) following the `NarrativeLink`/`MugshotLink` owner-type pattern with one
link entity per index; a matching service returning ranked candidates with evidence and
never merging; a dated-history pattern (previous value, effective date, who changed it,
source report); and the picklist types later phases need, with NCIC or NIBRS codes as
`Value` and their text as `Label`.

**Involvement links**

- Domain: `Modules.Records.Domain/Common/Primitives/InvolvementLink.cs` is the abstract base
  (an agency-owned aggregate: `JurisdictionId`, `AgencyId` copied from the report,
  `OwnerType`, `OwnerId`, `RoleId`, `InvolvedOn`, `SequenceNumber`, linked and unlinked
  who and when; `MoveToRole`, `ChangeInvolvedOn`, `Unlink`). Subclasses
  `Entities/NameInvolvement.cs` and `Entities/LocationInvolvement.cs` each have their own
  table (`NameInvolvements`, `LocationInvolvements`) with a foreign key to their index.
  `Common/InvolvementOwnerTypes.cs` (Incident, Arrest, Citation) and
  `Common/MasterIndexTypes.cs` (Name, Location, plus the role picklist for each).
  Events: `InvolvementLinked/Updated/UnlinkedDomainEvent`, ids, role and dates only.
- Rules: one row per (report, entry, role); linking the same again returns the existing
  id. Sequence numbers count per report, index and role, start at 1 and are never reused;
  a role change unlinks the involvement and links the entry again in the new role, so the
  old number stays with the old role. Unique indexes back both rules, so a double-click or
  two users on one report cannot write a duplicate. Unlink is a soft delete that keeps who and when (`Restore` is refused: link again
  instead). Linking needs no lock, like the other report links. The report must be visible
  through the agency filter, and a voided incident refuses changes. The role must be an
  active item of the index's role picklist in the report's agency. An entry's list of
  reports leaves out reports that are deleted, and a report's list leaves out deleted names
  and locations, until they are restored.
- Application: `Modules.Records.Application/Involvements`. Commands
  `LinkNameInvolvement`, `LinkLocationInvolvement`, and the index-generic
  `UpdateInvolvement` and `UnlinkInvolvement` (`records.write`). Queries
  `GetInvolvementsByIndexEntry` and `GetInvolvementsByOwner` (`records.read`)
  return `DTOs/InvolvementDto.cs` with the report number and role label resolved at query
  time. Shared checks are in `Involvements/InvolvementRules.cs`.
- Read model: one `ReadModels/InvolvementReadModel.cs` table for every index, keyed by
  `IndexType`, ids only, filtered by the reader's agency (`WhereAgencyScoped`). The
  projector `Involvements/DomainEventHandlers/InvolvementProjectionHandler.cs` refreshes
  the row from the aggregate on every event, so a replayed link cannot resurrect an
  unlink. `RebuildReadModelsHandler` rebuilds it for every agency.
- Infrastructure: `Persistence/Configurations/InvolvementLinkConfigurationExtensions.cs`
  maps the shared columns and indexes; `NameInvolvementConfiguration`,
  `LocationInvolvementConfiguration`, `InvolvementReadModelConfiguration`.
- To add an index later (vehicle, property, organization): add its constant to
  `MasterIndexTypes` (and its role picklist), subclass `InvolvementLink` with its own
  columns (plate at the time, loss type, value), add a configuration calling
  `ConfigureInvolvementLink`, a link command, and a case in `InvolvementRules`,
  `InvolvementProjectionHandler` and the rebuild. The read model, queries, update and
  unlink need no change.
- Not done, by decision: no backfill from `Arrest.NameId`, `Citation.DefendantNameId` or the
  reports' `LocationId`. Phases 2 and 3 move those once the report screens write
  involvements, so there is never a second source of truth. No UI. (Phase 2d settled the names:
  arrests and citations keep their own person, and an incident reads them live; see 2d.)

**Matching ("search before create")**

- Domain, pure and deterministic: `Modules.Records.Domain/Matching`. `NameMatcher` compares
  two `NameMatchProfile`s and returns a `NameMatchResult` (score 0 to 100, strength, evidence).
  `NameMatchEvidence` is the fixed catalogue of evidence with codes, strengths and points from
  the signal table in `master-indices.md`: FBI number definitive; licence number and state very
  strong; SSN strong, never more; same name and date of birth strong; sound-alike name with the
  same date of birth, and same name with the date of birth one digit off, transposed or with
  day and month swapped, moderate; same name with no date of birth to compare, swapped first and
  last names, and same name with the same phone or address, supporting; businesses on
  normalised (moderate) or sound-alike (supporting) name. Different FBI numbers, dates of birth
  or sex are conflicts that lower the score. Descriptions never contain the compared values,
  and a catalogue test checks they hold no digits. Helpers: `MatchNormalizer` (upper case,
  accents and punctuation removed, suffixes dropped, compound surnames in joined and split
  forms, identifier and phone forms), `Soundex` (American), `DateOfBirthComparer`.
- Candidate keys: `ReadModels/NameMatchKeyReadModel.cs` (table `NameMatchKeyReadModels`), one row
  per surname form, with normalised and Soundex last and first name, date of birth, licence
  number and state, and FBI number. No SSN is stored there. `KeySource` is `Primary` today;
  phase 2 adds alias and additional-date-of-birth rows to the same table. Projector:
  `Names/DomainEventHandlers/NameMatchKeyProjectionHandler.cs` rebuilds a name's keys from the
  current `Name` on create, update, delete and restore, and writes nothing when they already
  match. The rebuild covers it.
- Query: `Names/Queries/FindNameMatches` (`name.read`, with a validator using the
  existing SSN rule). It narrows the index with indexed lookups, most specific first
  (identifiers, then exact name or swapped name, then sound-alike with the same date of birth,
  then any sound-alike, at most 500 candidates), scores them and returns
  `DTOs/NameMatchCandidateDto.cs` ranked, with evidence and no SSN or licence number. The
  query's `ToString` hides the SSN, licence and FBI number. It writes nothing.
- Left for phase 2: the create-screen UI; the nickname table (it needs a sourced list); alias,
  additional date of birth and SID keys; the background duplicate job; an unidentified-person
  flag so John Doe entries don't all match each other; and a stronger phonetic algorithm
  (Double Metaphone or Jaro-Winkler) if Soundex proves too coarse in use.

**Dated history**

- `Modules.Records.Domain/Common/History`: `DatedHistoryEntry` (abstract: `JurisdictionId`,
  `SubjectId`, `EffectiveDate` as a date, `RecordedAtUtc`, `RecordedByUserId`, source report
  type and id, and `HasSameValueAs`), `SourceReport`, and `DatedHistory<TEntry>` with
  `Current`, `AsOf(date)`, `PreviousOf(entry)` and `Record(entry)`. Entries are append-only; a
  correction is a new entry. `Record` skips an unchanged value, rejects a future effective
  date, places a backdated entry in order without displacing a later current value, and
  reports the previous value. The previous value is derived from the ordered list rather than
  stored, so it stays right when backdated entries arrive. A same-day correction recorded later
  wins.
- Infrastructure: `Persistence/Configurations/DatedHistoryEntryConfigurationExtensions.cs`
  (`ConfigureDatedHistoryEntry`) maps the shared columns and the (jurisdiction, subject,
  effective date) index. Entries are child rows without global filters; load them through
  their subject.
- Not applied to any `Name` or `Location` field yet, and no production table. Phase 2 uses it
  for descriptors and address history, phase 4 for plates and vehicle status, phase 6 for
  organization name and location changes.

**Picklist types**

- `Modules.Records.Domain/Common/PicklistTypes.cs` lists every new type, grouped by phase;
  defaults are in `Common/PicklistDefaults.MasterIndices.cs`. Admin grouping and
  descriptions are in `Modules.Records.Application/Picklists/PicklistAdminMetadata.cs`, which gains the
  groups Report Involvements, Master Vehicle Index, Master Property Index and Master
  Organization Index.
- Coded from the standards (`Value` is the code): `Ethnicity` (NCIC ETN, the same as NIBRS:
  H, N, U), `SkinTone` (NCIC SKN), `NameIdentifierType` (NCIC OLN, SOC, SID, FBI and the MNU
  prefixes the skill lists), `PremiseType` (NIBRS DE 9), `VehicleColor` (NCIC VCO; MUL for
  multicolored, which the skill says to confirm against COL in the Code Manual),
  `PropertyDescription` (DE 15), `PropertyLossType` (DE 14), `DrugType` (DE 20),
  `DrugMeasurement` (DE 22).
- Local lists from the rms-data-entry skill: `NameInvolvementRole`, `LocationInvolvementRole`,
  `VehicleInvolvementRole`, `OrganizationInvolvementRole`, `AliasType`, `NameAddressType`,
  `CoordinateSource`, `VehicleType`, `VehicleStatus`, `VehiclePersonRole`, `OrganizationType`
  (gang, club, school, government body, other agency; open decision 1 still decides where
  organizations live). Roadmap 1.13 PR 2 retired `OrganizationType` and `OrganizationInvolvementRole`: an
  organization's type is a fixed code (`OrganizationTypes`), and both lists' items are switched off.
- Types with no defaults, because the skills only sample these NCIC tables: `VehicleMake`,
  `VehicleStyle`, `PlateType`, `ScarMarkTattooType`, `ScarMarkTattooLocation`, `GunType`,
  `GunMake`, `ArticleType`. Load them from the NCIC Code Manual.
- Not added, because no sourced list exists in the skills: phone type, name relationship type
  and organization member role. Add them in the phase that needs them.
- For phase 2: the existing `Race`, `Sex`, `HairColor`, `EyeColor`, `Suffix` and `State` types
  had no system defaults, and the demo data seeded values that are not NCIC codes. Phase 2a
  added NCIC defaults for `Race`, `Sex`, `HairColor` and `EyeColor` and corrected the demo data;
  `Suffix` and `State` are unchanged.

**Tests**

- Domain: `Modules.Records.Domain.Tests/Entities/InvolvementLinkTests.cs`, `Matching/*`
  (Soundex reference values, normaliser, date-of-birth comparer, every matcher signal and
  conflict, evidence text holds no values), `Common/History/DatedHistoryTests.cs`,
  `Common/PicklistDefaultsTests.cs` (column lengths, unique values, code counts and spot checks).
- Application: `Involvements/InvolvementCommandValidatorTests.cs`,
  `Names/FindNameMatchesQueryValidatorTests.cs`; the role-coverage tests pick up the new
  requests automatically. Application: `Picklists/PicklistAdminMetadataTests.cs`.
- Integration (SQLite, real pipeline): `Infrastructure.IntegrationTests/MasterIndices`, covering
  involvement flows, sequence numbers, unlink history, agency isolation, voided incidents,
  replay idempotency, rebuild for every agency, no personal data in outbox or audit payloads,
  the matching flow (ranking, identifiers, SSN never returned or stored in keys, compound and
  swapped names, businesses, key upkeep on update, delete and restore, rebuild), and the
  history mapping round trip.

### Phase 2: Name index upgrade

Decided with the project owner on 2026-11-22: phase 2 ships as four pull requests in the order
2a, 2b, 2c, 2d; the nickname table is loaded from an openly licensed public list (licence
checked and the source cited) into an admin-editable table; Race, Sex, Hair and Eye get NCIC
system defaults while existing agencies' saved picklist rows are left alone; and merge,
unmerge and relink are allowed for Admin, Supervisor and Records. Associates and relatives
moved to phase 7 (person-to-person links): the skills have no relationship-type list, and the
data is criminal intelligence with its own retention rules.

Original scope: child collections on `Name` (aliases, additional dates of birth, identifiers,
dated descriptors, scars/marks/tattoos, address history, phones and email, employers,
associates); ethnicity, modus operandi, NCIC fingerprint classification and an unidentified
flag; matching on create and as a background job (normalised name, phonetic comparison,
nicknames, date-of-birth transposition, aliases and additional dates of birth); merge, unmerge
and relink as role-restricted domain operations that keep the retired record number
resolvable and leave report snapshots unchanged; persons on incidents with a role and a
snapshot; SSNs kept out of events, logs and exports.

#### 2a: name record data

Status: built. One additive migration pair, `AddNameIndexDetail` (SQLite `20261122194421`,
SQL Server `20261122194439`): five new columns on `Names` and on `NameReadModels`
(nullable, or `IsUnidentified` with default false) and eight new tables. Nothing existing is
altered, so rolling back the image is safe. No data migration: existing names gain history
rows only when their description next changes.

- **New fields on `Name`** (`Modules.Records.Domain/Entities/Name.cs`): `EthnicityId` (NCIC ETN),
  `SkinToneId` (NCIC SKN, a dated descriptor), `IsUnidentified` (person only), `FingerprintClassification`
  (upper case, letters and digits, up to 20) and `ModusOperandi` (up to 2000). Create and update
  commands, validators, `NameReadModel`, `NameDto`, the projector and the rebuild carry them.
  `NameDetailsUpdatedDomainEvent` carries the coded fields but only a `ModusOperandiChanged` flag
  for the free text, which the projector reads from the name, as for the SSN.
- **Repeating detail**: `Entities/NameProfile/` holds `NameProfileItem` (base: name, jurisdiction,
  recorded by and when, optional source report, removed by and when) and `NameAlias`,
  `NameAdditionalDateOfBirth`, `NameIdentifier`, `NameScarMarkTattoo`, `NameAddress` (links to a
  `Location`), `NameEmail` and `NameEmployer` (optionally links to a business name). They are EF
  navigation collections of `Name` (tables `NameAliases`, `NameAdditionalDatesOfBirth`,
  `NameIdentifiers`, `NameScarsMarksTattoos`, `NameAddresses`, `NameEmails`, `NameEmployers`) and
  change only through `Name` methods (`AddAlias`/`UpdateAlias` and so on, `RemoveProfileItem`),
  which honour the lock. Kinds are listed in `Common/NameProfileItemKinds.cs`.
- **Rules**: adding a value already on the name returns the existing row; removal keeps the
  row with who removed it (for 2c's unmerge); additional dates of birth, SMT and employers are
  person only; an additional date of birth cannot be the primary one or in the future; address
  and employer dates must be in order and not in the future; a name cannot employ itself. An
  identifier of type `SOC` is refused: SSNs stay in the protected field.
- **Dated descriptors**: `NameDescriptorEntry` (table `NameDescriptorHistory`) uses the phase 1
  `DatedHistoryEntry`. `Name.UpdateDetails` records a changed height, weight, hair, eyes or skin
  tone as of today; `Name.RecordDescriptors` records one as of a date with an optional source
  report, filling values not given from the description in effect then, and only replaces the
  name's fields when it becomes the newest. The first change to a name entered before this
  writes the old description as a baseline dated the day the record was created, attributed to
  its creator. Since roadmap 1.29 PR 2b-1 each value is a dated fact of its own instead, and nothing
  writes this table (`Documents/specs/1.29-index-history.md`, "As built: PR 2b-1").
- **Events**: `NameProfileItemAdded/Changed/RemovedDomainEvent` and
  `NameDescriptorsRecordedDomainEvent` carry ids, the kind and dates only, so identifier
  numbers, emails and other values never reach the outbox or audit payload.
  `Shared.Infrastructure/Audit/AuditLogEntryFactory.cs` words them ("Name identifier added.").
- **Application**: commands `SaveNameAlias`, `SaveNameAdditionalDateOfBirth`,
  `SaveNameIdentifier`, `SaveNameScarMarkTattoo`, `SaveNameAddress`, `SaveNameEmail`,
  `SaveNameEmployer` (add without an item id, correct with one), `RemoveNameProfileItem` and
  `RecordNameDescriptors` (`name.write`); query `GetNameProfile`
  (`name.read`) returns `DTOs/NameProfileDto.cs` with labels, addresses, employer and
  report numbers resolved. Shared checks are in `Names/Profile/NameProfileRules.cs`: picklist
  values must be active items of the right type in the user's agency (an unchanged value may be
  inactive); a source report must be visible to the user's agency, and another agency's report
  shows its type only. Any agency in the jurisdiction may add detail, as names are a shared index.
- **Read side**: no new read model. The profile query reads the child rows through the name
  (one query per kind), which carries the jurisdiction and soft-delete filters. The name read
  model's descriptor fields are refreshed by `NameProjectionHandler` on
  `NameDescriptorsRecordedDomainEvent`, idempotently.
- **NCIC picklists**: `PicklistDefaults.MasterIndices.cs` now has defaults for `Sex` (M, F, U),
  `Race` (A, B, I, P, W, U; no Hispanic race), `HairColor` (13 NCIC HAI codes) and `EyeColor` (10
  NCIC EYE codes) from the ncic-cjis skill. Defaults only seed into an agency with no rows of
  that type, so existing agencies keep their lists. The demo dataset and Test Data page use
  these defaults: the demo people now have NCIC codes (`BRO`, `BLN`, `WHI`) and ethnicity, with
  race `W` and ethnicity `H` where they had race `H`. Databases already seeded with the Test
  Data page's codes are converted on demo startup by `ConvertLegacyDescriptorCodesCommand`
  (Admin): names, the name read model and descriptor history move to the NCIC code
  (`LegacyDescriptorCodes` lists each one; legacy race `H` becomes race `U` with ethnicity `H`),
  the old items are deactivated, and shared codes take the NCIC label. Arrest and citation
  name snapshots keep what they recorded.
- **Review fixes**: a business gets no descriptor history; a person holding other dates of
  birth, scars, marks and tattoos or employers cannot become a business until they are
  removed; correcting a row into a copy of another is refused, as is a primary date of birth
  that repeats an additional one; identifier types coded `SSN` or labelled Social Security,
  and any value written as `123-45-6789`, are refused as identifiers (a bare nine-digit number
  is not, since passport numbers look the same).
- **UI**: `Modules.Records.UI/Components/NameProfilePanel.razor` on the name page lists every kind
  with who recorded it, when and from which report, and while the user holds the lock offers
  add, correct and remove (saved at once) and "Record a description" for a dated one. The name
  page and create page gain ethnicity, skin tone and the unidentified flag; the name page also
  fingerprint class and modus operandi. Service: `Services/NameProfileService.cs`.
- **Changed behaviour**: `Name.UpdateDetails` now checks the lock like `Location` does, so it is
  refused while another user holds the name's lock (names are drafts, so an unlocked name can
  still be edited directly).
- **Tests**: domain `Entities/NameProfileTests.cs` and the new NCIC cases in
  `Common/PicklistDefaultsTests.cs`; application `Names/NameProfileCommandValidatorTests.cs`;
  integration `MasterIndices/NameProfileFlowTests.cs` (every kind with labels, correction and
  de-duplication, removal kept, SSN refused, picklist agency and type, cross-agency detail,
  employer must be a business, deleted names, lock, source report visibility, descriptor history
  with backdating, new fields through the read model and rebuild, replay, and no values in the
  outbox or audit log).
- **Not done here**: phone types (no sourced list; the three typed phones stay); a print view of
  the new detail; matching on aliases and the rest (2b).

#### 2b: matching

Status: built. One migration pair, `AddNameMatchingReview` (SQLite `20261122200933`, SQL Server
`20261122200948`): three new tables (`NameNicknames`, `NameDuplicateCandidates`,
`NameDuplicateScanStates`), four new columns on `NameMatchKeyReadModels` (`SourceItemId`,
`IsUnidentified`, `StateIdKey`, `StateIdIssuerKey`), and that table's unique index widened from
(name, source, surname form) to (name, source, detail row, surname form). Nothing existing is
altered or dropped apart from that read-model index, so rolling back the image is safe. The new
keys fill on the automatic read-model rebuild after deploy.

Original scope: match keys for aliases, additional dates of birth and SID numbers in
`NameMatchKeyReadModel`; names flagged unidentified do not match each other; the nickname table
from a licensed public list; a "possible matches" panel on name create; a background duplicate
job feeding a review queue.

- **Matcher** (`Modules.Records.Domain/Matching`): `NameMatchProfile` gains aliases, additional
  dates of birth, SIDs and the unidentified flag. `NameMatcher` compares every name and alias on
  one side with every one on the other, and every date of birth with every date of birth, and
  keeps the best combination, so aliases weigh the same as the name (skill rule). Zero-point notes
  say when an alias (`ALIAS`) or another date of birth (`OTHER_DOB`) made the match. New evidence:
  `SID` (same number and state, definitive), `SID_NUMBER` (issuer missing on one side, very
  strong), `SID_CONFLICT` (two numbers from one state), `NICKNAME_DOB` (moderate, only with the
  same date of birth, per the skill's table). An unidentified name on either side is matched on
  identifiers only: two John Does never match, and a John Doe never matches a real person named
  Doe, but a fingerprint-backed number still finds it.
- **Nicknames**: `NicknameTable` (domain) holds the pairs; two first names are equivalent when one
  is a nickname of the other or both are nicknames of one given name, not chained further.
  The standard list is `names.csv` from <https://github.com/carltonnorthern/nicknames> (Old
  Dominion University WS-DL, Apache License 2.0, commit `ed160b3`, 2,827 pairs), embedded with its contents unchanged
  as `Modules.Records.Application/Names/Nicknames/StandardNicknames.csv` with its licence beside it
  and the attribution in `THIRD-PARTY-NOTICES.md`. Its README says it came from a genealogy page
  and leans towards traditionally African American names, so names from other traditions may be
  missing, and a few rows are run together in the source ("wilma, billiewilhelm"); administrators
  add or switch off pairs. `NameNickname` is a jurisdiction-wide table (names are a shared
  index), loaded into a jurisdiction by the first person search there or by "Add missing standard
  pairs"; the load raises one event for the batch. Admin commands `AddNickname`,
  `SetNicknameActive`, `LoadStandardNicknames` and query `GetNicknames`; page
  `Pages/Admin/Nicknames.razor` (Admin). A search loads only the pairs it needs
  (`Names/Nicknames/NicknameLookup.cs`).
- **Match keys**: `NameMatchKeyReadModel.KeysFor` builds primary, alias, other-date-of-birth and
  SID rows (identifier types coded `SID` in any agency's picklist), each tied to its detail row,
  and for an organization (roadmap 1.13 PR 3b) its identifier (`OrgId`) and premises (`Premises`) rows.
  The projector refreshes all of a name's keys on alias, date-of-birth, identifier and address events too;
  the rebuild uses the same builder (`Names/Matching/NameMatchKeyLoader.cs`).
- **Search**: `Names/Matching/NameMatchFinder.cs` holds the narrowing and scoring that
  `FindNameMatches` used to, now looking up every alias and date of birth of the probe, nickname
  equivalents with a matching date of birth, and SIDs, and skipping unidentified names in name
  lookups. Candidates' aliases, dates and SIDs come from their key rows. `FindNameMatchesQuery`
  gains `IsUnidentified`.
- **Create panel**: `Components/NameMatchPanel.razor` on `Pages/Names/NameCreate.razor` searches
  as the identity fields are filled (300 ms after the last change; an SSN only once it has nine
  digits) and lists up to ten candidates with their evidence and links that open in a new tab.
  It only reads.
- **Duplicate check on create** (issue #128): the panel only advises, so `CreateNameHandler` runs
  `NameMatchFinder` again on save and `NameCreateDuplicateCheck` decides per candidate. The same
  FBI number, SID, or licence number and state, with the name agreeing and no conflict, blocks
  (agency setting `NameDuplicateIdentifierMatch`: `Block` default, or `RequireReason`). The same
  identifier with a conflict or another name, or the same SSN, needs a reason. Any other strong
  match (same name and date of birth) needs confirmation (`NameDuplicateStrongMatch`: `Confirm`
  default, or `RequireReason`). A stopped create throws `PossibleDuplicateNameException` with the
  candidates; the caller sends it again with `ReviewedMatchNameIds` (a confirmation covers only
  the candidates shown) and `NotDuplicateReason`, and the create is audited as
  `NameCreatedDespiteMatches` with evidence codes and the reason. `Components/NameDuplicateReview.razor`
  shows the candidates on `NameCreate.razor` and in the quick create of `NameSearchModal.razor`
  (arrests, citations, incident persons), with "use this record" and "create anyway". No unique
  index on licence number and state: the override, merged-away records and existing data would
  all break it.
- **Duplicate job and queue**: `NameDuplicateCandidate` (one row per pair, smaller id first) with
  Open, Dismissed ("not the same") and Closed (no longer matches, or a name was deleted). The scan
  (`Names/Duplicates/Commands/ScanNameDuplicates`) runs `NameMatchFinder` for each name created or
  changed since the previous scan started (a one-minute overlap covers late commits; adding
  detail moves `Name.ModifiedAt`), queues pairs scoring at least 40 with moderate or stronger
  evidence, refreshes known ones, reopens closed ones that match again, leaves dismissed ones
  alone, and closes open ones that no longer match. Writes from the scan raise no events; dismiss
  and reopen do, so they are audited. Evidence is stored as catalogue codes, never values.
  `Shared.Infrastructure/Names/NameDuplicateScanService.cs` runs it for every jurisdiction every
  hour (settings `NameDuplicateScan:Enabled`, `InitialDelay`, `Interval`), registered only in the
  UI host. Queue page `Pages/Names/NameDuplicates.razor` (the React `/app/names/duplicates` since classic retirement B9) and "Scan now" for
  `name.merge` (held by Admin, Supervisor and Records; group 2c's merge uses it too).
- **Tests**: domain `Matching/NameMatcherDetailTests.cs`, `Matching/NicknameTableTests.cs`,
  `Entities/NameNicknameTests.cs`, `Entities/NameDuplicateCandidateTests.cs`; application
  `Names/NameIndexReviewValidatorTests.cs`, `Names/StandardNicknameListTests.cs`; integration
  `MasterIndices/NameMatchingDetailFlowTests.cs`, `NicknameTableFlowTests.cs`,
  `NameDuplicateScanFlowTests.cs`. The master index test harness now registers the audit
  interceptor, as production does, so `CreatedAt` and `ModifiedAt` are stamped.
  Adding, switching or loading nickname pairs makes the next scan a full one, since it can change
  matches between names that did not change.
- **Not done here**: Double Metaphone or Jaro-Winkler (Soundex still); matching on descriptors
  such as tattoos. Merging from the queue came in 2c.

#### 2c: merge, unmerge and relink

Status: built. One additive migration pair, `AddNameMerge` (SQLite `20261122220638`, SQL Server
`20261122220651`): two nullable columns on `Names` and on `NameReadModels` (`MergedIntoNameId`,
`MergedAtUtc`), indexes, and two new tables (`NameMerges`, `NameMergeEntries`). Nothing existing
is altered and `Names` gets no new foreign key (on SQLite that would rebuild the table), so rolling
back the image is safe while no merge has been made; after one, an older image would show the
retired record as an ordinary name.

- **Merge** (`Name.Merge`, `Modules.Records.Domain/Entities/Name.cs`): the survivor takes the
  fields the reviewer chose from the retired record (`Common/NameMergeFields.cs` lists them, with
  labels and kinds) and keeps its own for the rest; a changed description is written as dated
  history. A name or date of birth that is no longer primary on either side becomes an alias or an
  additional date of birth. The retired record's current detail rows move to the survivor unless
  it already has the same one (those stay behind); removed rows stay. The retired name is kept
  with all its own values, read only (`IsRetired`; every change, lock and delete is refused), with
  `MergedIntoNameId` pointing at the survivor. Both names must be the same type, in the same
  jurisdiction, not deleted, not already retired, and not locked by someone else.
- **Merge record** (`Entities/NameMerge.cs`): survivor, retired name, reason, evidence codes (the
  queue pair's, or the pair scored as the scan would), who and when, and one `NameMergeEntry` per
  thing changed: each field (values before and after, kept here only so an unmerge can put them
  back; the SSN included, never in events, logs or screens), each detail row moved, each alias or
  date of birth added or removed, and each report link, photo and employer row moved.
- **Links** (`Names/Merging/Commands/MergeNames`): arrests (`Arrest.MoveNameLink`), citation and
  filing defendants (`MoveDefendantLink`), current report involvements (`NameInvolvement.MoveToName`,
  keeping role and sequence number), photos (`MugshotLink.MoveToOwner`) and other names' employer
  rows naming a merged business (`Name.MoveEmployerLink`) move in every agency of the jurisdiction,
  deleted reports and deleted employees included, in one save. An involvement whose report already
  lists the survivor in the same role stays on the retired name and is counted. A report someone
  else has open for editing stops the merge; a lock past its agency's timeout counts as free, and
  another agency's report is not named in the message (issue #118). Snapshots on reports (`ArrestNameSnapshot`, `CitationNameSnapshot`,
  stored filing packets) are not touched. Each move raises `NameLinkMovedDomainEvent` from the
  record that moved, so it is audited against that report; `NameLinkProjectionHandler` copies the
  record's current link into the arrest, citation and involvement read models, so an event replayed
  out of order cannot move one back.
- **Unmerge** (`Name.Unmerge`, `Commands/UnmergeName`): fields go back unless changed since the
  merge, rows and links go back if they are still on the survivor, aliases and dates of birth the
  merge added are removed, and the queue pair returns to Open. Anything added to the survivor since
  stays. Refused while the survivor has itself been merged into a third record.
- **Relink** (`Commands/RelinkNameRecord`): one arrest, citation, filing, involvement, or NIBRS
  victim or offender of the reviewer's own agency moves to another name with a reason; an
  involvement is refused when the report already lists the target in that role. A NIBRS victim or
  offender moves only to a person, and is refused when the incident already has the target in that
  segment (following merges, so a segment left on a retired number of the target counts), is
  voided, or is locked by another user. Its age, sex, race and ethnicity that are blank or equal to
  the previous person's record are replaced by the new person's where the new record has a value;
  what an officer entered stays. A move that changes them is an edit of the report: refused on an
  archived incident, and on a non-draft unless the reviewer holds its lock. The previous person's
  values are read from their record as it is now, so one corrected since the prefill is kept.
  A draft is edited without a lock, so the victim and offender forms send the name they were
  opened with, and a save is refused when a reviewer has moved the link since (a merge does not
  count: the retired name resolves to the survivor).
- **Retired numbers resolve**: `GetNameByRecordNumber`/`GetNameById` return a retired name with
  the survivor's number; commands that link a report to a name, prosecutor filings included, follow
  a retired id to its survivor (`Names/Merging/ActiveNames.cs`), so a form opened before the merge
  saves cleanly. Retired names
  are left out of name lists, search, matching and match keys; the scan closes their open pairs
  (closed reason `NameMerged`); the queue has a Merged status. The rebuild keeps the merge state.
- **Queries**: `GetNameMergePreview` (two record numbers; fields that differ, the SSN masked;
  counts of the reviewer's agency's links; evidence; what blocks the merge), `GetNameMerges` (a
  name's merge history, for agency staff) and `GetNameLinks` (the reviewer's agency's records on a
  name). Merge, unmerge, relink, preview and links are `name.merge`.
- **Audit**: `NameMergedDomainEvent` and `NameUnmergedDomainEvent` carry ids, the reason, evidence
  codes and a count, never values; `AuditLogEntryFactory` words all three events.
- **UI**: `Pages/Names/NameMerge.razor` (`/names/merge?first=&second=`; the React `/app/names/merge` since classic retirement B9): choose the survivor
  (the older record by default), pick a value per differing field (the survivor's, or the other's
  where the survivor has none), give a reason, confirm. "Compare and merge" on the queue and
  "Merge with another name" on a name open it. On a name page, a retired record shows a banner
  leading to the survivor and no Modify; `Components/NameMergeHistory.razor` lists merges with
  "Undo merge"; `Components/NameLinksPanel.razor` lists the reviewer's agency's records with
  "Move to another name".
- **Tests**: domain `Entities/NameMergeTests.cs`; application `Names/NameMergeValidatorTests.cs`;
  integration `MasterIndices/NameMergeFlowTests.cs` (links in every agency, read models, snapshots
  unchanged, retired number resolving, search and matching, unmerge, the queue pair, a link made to
  a retired name, relink limited to the agency, rebuild, no SSN in outbox or audit).
- **Not done here**: automatic merging on a definitive identifier; moving descriptor history (the
  retired record keeps its own); a count of other agencies' links on the preview (deliberately
  not shown, issue #118); a "merged" badge in search results.

#### 2d: persons on incidents

Status: built. One additive migration pair, `AddReportPersons` (SQLite `20261122230633`, SQL
Server `20261122230657`): 25 nullable columns on `NameInvolvements` and nothing else, so rolling
back the image is safe. No data migration: involvements linked before this have no copy of the
person until refreshed (there were no screens writing them).

Original scope: a persons section on incidents using name involvements with a role and an
as-of-report snapshot (like `ArrestNameSnapshot`), and a backfill of involvements from
`Arrest.NameId` and `Citation.DefendantNameId`.

Decided with the project owner on 2026-11-22: **no backfill**. The name pages already list a
person's arrests and citations from `Arrest.NameId` and `Citation.DefendantNameId`, and each of
those records keeps its own snapshot, so copying them onto incidents would make a second source
of truth to keep in sync. The incident's persons section reads them live instead. Per person the
report records the age at the time, whether a statement was taken and the description at the
time; injuries wait for the NIBRS victim work, where they are tied to offenses.

- **Domain**: `Entities/ReportPersonSnapshot.cs` is the report's copy of the person, an owned
  value in the involvement's own row (`Snapshot_*` columns): name, suffix, sex, race, ethnicity,
  date of birth, height, weight, hair, eyes, skin tone, the unidentified flag, the primary address
  written out, the primary phone, the source record number and who copied it when. It has no SSN,
  licence, FBI or local number: those stay on the name record. `NameInvolvement` gains
  `Snapshot`, `StatementTaken` (yes, no or not recorded), `EstimatedAgeLow/High` (one number is
  an exact estimate; 0 to 120; refused for a business and when the copy has a date of birth,
  and cleared when a refresh brings one), `DescriptionAtTime` (up to 2000) and `AgeOn(reportDate)`
  (from the copy's date of birth, on the involved date when one was given, otherwise on the
  report's own date; `Common/PersonAge.cs`; a leap-day birthday falls on 28 February, as in the
  filing packet). `UpdatePersonDetails` and
  `RefreshSnapshot` (the name must be the one linked and not retired) raise
  `ReportPersonDetailsUpdated` and `ReportPersonSnapshotRefreshed`, which carry ids, flags and
  ages only: the description is never in an event. A role change takes the copy and the details
  to the new involvement; a merge or relink moves the name link and leaves the copy as it was.
- **Application**: `LinkNameInvolvement` now copies the person when linking. No date is copied
  onto the involvement: the age is worked out when queried from the report's own date on the
  agency's calendar (the incident's UTC occurred time converted with the agency time zone; arrest
  and issue times as entered), so a draft's later occurred date and a corrected one are followed.
  `UpdateReportPerson` saves the role and the details in one go (a role change and refused details
  never leave half a save) and `RefreshReportPerson` replaces the copy (`records.write`,
  no lock, like the other report links); both are refused on a voided or archived incident, and
  refreshing also on a closed one, which keeps what it was closed with
  (`Involvements/ReportPersons/ReportPersonRules.cs`).
  `GetReportPersons` (`records.read`) returns the report's people by role and number
  with labels resolved, the age, and `NameRecordDiffers` when the name record no longer matches
  the copy. A person whose name record was deleted stays on the report from its copy, marked
  `NameRecordDeleted` (its number is never reused, so dropping it would leave a gap); and, for an incident, the arrestees and cited people of its linked arrests and
  citations from those records' own snapshots (a citation counts as an arrest by summons, NIBRS
  type of arrest S). Another agency's report returns nothing (issue #118). The location address
  formatting the arrest and citation snapshots used is shared as `Common/LocationAddressText.cs`.
- **Read side**: no read model change. The involvement read model holds ids only; the persons
  query reads the involvements, which carry the agency and soft-delete filters. Unlike the
  generic involvement lists, it keeps people whose name record was deleted (see above).
- **Audit**: `AuditLogEntryFactory` words both events without values.
- **UI**: `Components/ReportPersonsSection.razor` on the incident page lists the persons ("Victim
  1"), with the copy's date of birth and age (or the estimate), sex and race, statement, and
  "Unidentified", "Record changed" and "Name record deleted" badges; "Details" shows the description, address,
  phone, description at the time and where the copy came from. In modify mode a writer adds a
  person (find or create a name, then a role), edits role, statement, estimated age and
  description, refreshes the copy (not on a closed incident) and removes a person. Below, the
  linked arrests' and citations' people are listed read only with links to those records. An
  unknown person is entered as a name marked unidentified, with an estimated age on the report.
  Service: `Services/ReportPersonService.cs`.
- **Tests**: domain `Entities/ReportPersonTests.cs`; application
  `Involvements/ReportPersonValidatorTests.cs`; integration `MasterIndices/ReportPersonFlowTests.cs`
  (copy and age, the age following a draft's and a corrected occurred date on the agency's
  calendar, later changes and refresh, closed incident, role and details saved together, a
  refused detail leaving the role as it was, a deleted name record, validation and business age,
  nothing personal in the outbox or audit, live arrestees from arrests and citations, another
  agency, merge).
- **Not done here**: injuries and the victim-to-offense and victim-to-offender links (NIBRS
  work); a persons section on arrests and citations (they have their own person); relationships
  between persons on a report (phase 7); a print view.

### Phase 3: Location index upgrade

Status: specified 2026-12-07 as roadmap 1.12 in `Documents/specs/1.12-location-index.md`, which refines the
list below (codes rather than picklist ids for the kind and coordinate source, areas held per agency, hazard notes
owned by the writing agency, no PostGIS).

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

Status: specified 2026-11-26 as roadmap 1.9 in `Documents/specs/1.9-vehicle-index.md`. The
spec refines the list below (codes rather than picklist ids on the shared vehicle,
unidentified vehicles kept to their agency, status entries owned by the recording agency,
commercial and hazardous-material flags as event facts, and a background indexer that
links existing and new citations without changing their printed vehicle block).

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

Status: specified 2026-11-26 as roadmap 1.10 in `Documents/specs/1.10-property-index.md`; the
item index is built (PR 2), property on reports and the API follow. The spec
refines the list below (owner and drug fields on the involvement, codes rather than
picklist ids on the shared item, a local role picklist mapped to NIBRS loss types).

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

Status: specified 2026-12-07 as roadmap 1.13 in `Documents/specs/1.13-organization-index.md`, which refines the
list below: organizations stay in the name index (open decision 1), with a fixed organization type and no gang type,
contacts in place of member links, and no gang data, which is left to its own item under the legal process.

- Organization type (gang, school, shopping centre, government body, other agency,
  business), aliases and trade names, tracked history of name and location changes,
  contacts, and dated member links to persons with a role and source.
- Gang and associate data is criminal intelligence in many jurisdictions. Keep it
  separable from the plain record and check the `modern-policing-practices` skill for
  retention and review rules.

### Phase 7: cross-index query

- One search across all five indices that returns every related record. Built as roadmap 1.14
  (`Documents/specs/1.14-search-across-indices.md`): one box over the name (persons and organizations, the latter
  since 1.14 PR 6 by 1.13's organization name, type and closed date), location, vehicle and property indices and the
  reports. Its rows carry no related record (its D9, the owner's decision of 7 December 2026, question 7): each
  record's own page lists its links under the pseudonym, juvenile and restriction rules.
- A relationships page for each new index, matching the existing ones.
- Index-to-index links: person to person, person to place, person to vehicle, person to
  organization. Associates and relatives (moved here from phase 2) are person-to-person links
  with a relationship type; source a relationship-type list first, and keep the data separable
  for intelligence retention rules (see the `modern-policing-practices` skill).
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

1. **Organizations (phase 6).** Taken by `Documents/specs/1.13-organization-index.md` (D1) as recommended, subject
   to its owner question 1. Recommended: extend the name index with an organization
   type instead of adding a new aggregate. The standard permits it, existing `Business`
   names and snapshots stay valid, and one search box finds both. A separate aggregate is
   the better choice only if gang intelligence needs its own retention rules.
2. **Geofile source (phase 3).** Recommended: start with a manually maintained area table
   and add an optional geocoder later, unless agency GIS files are available.
3. **Order after phase 1.** Answered 2026-11-22: names (phase 2) next. Names come first
   because matching and merge protect data quality for every other index. If NIBRS export
   is the nearer goal, move property (phase 5) ahead of locations (phase 3).
