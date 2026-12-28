---
name: rms-data-entry
description: 'Domain knowledge for police records data entry in a law enforcement RMS: what officers and records clerks capture on incident and offense reports, supplements, arrests, bookings, citations, field interviews and warrants; how the master name, vehicle, property, location and organization indices work; field formats, validation rules, duplicate matching and merging; report review and approval workflow; and keyboard-first entry conventions. Use this whenever you design, add or change a record entry screen, form field, picklist, validation rule, master index or records module in Authority.Records, when someone asks what fields or statuses a police record should have, or when you are about to invent a field list, code table or workflow for incidents, persons, vehicles, property, evidence, warrants, bookings or field contacts. Read it before writing validators or Blazor forms for records, even if the request does not mention "data entry".'
---

# Police records data entry

Police records are entered under time pressure by officers at the end of a call and by
records clerks working a queue. The same person, car and address show up in hundreds of
reports over years. Two things follow, and most design decisions in this skill come from
them:

1. **Enter a fact once, in coded form, and reuse it.** People, vehicles, property,
   locations and organizations live in master indices. Reports link to index entries and
   say what role the entry played. Free text is for the narrative.
2. **A report is a legal record of what was known at the time.** It is reviewed, approved,
   then changed only through supplements. The master index keeps moving (a person changes
   address, gains an alias), so each report keeps a snapshot of the descriptors that were
   true when it was written.

## Which reference to read

| You are working on | Read |
|---|---|
| Deciding what a module must capture, or scoping a new module (vehicles, property and evidence, warrants, booking, field contacts, case management, juvenile, crash, civil process) | `references/leitsc-functional-standard.md`, the national functional standard digest. The full PDF is in the repo at `Documents/leitsc_law_enforcement_rms_systems.pdf` |
| Name, vehicle, property, location or organization records; searching, duplicate detection, merging | `references/master-indices.md` |
| Incident or offense report content, persons and roles, property, supplements, review and approval, case status | `references/incident-report-entry.md` |
| Arrest, booking, citation, warning, field interview or warrant content | `references/arrest-booking-citation-entry.md` |
| Field formats, validators, cross-field edits, when to warn and when to block, entry ergonomics | `references/validation-and-ux.md` |

Related skills: `nibrs-ucr-reporting` owns the offense, victim, offender and property
code values that incident entry must be able to produce; `ncic-cjis` owns person and
vehicle descriptor codes and security rules; `rms-interfaces` covers data that arrives
from CAD, licence scanners and other systems instead of being typed.

## Working method

When asked to add or change something a user types into:

1. **Find the standard first.** Look the function up in the LEITSC digest to see what the
   module is expected to capture and exchange. Then check whether NIBRS or NCIC defines the
   values. If a national code table exists, the picklist values are those codes. Do not
   invent a parallel list: an invented list has to be mapped later, and the mapping is
   where reporting errors come from.
2. **Decide where the fact lives.** Ask whether it describes the entity forever (date of
   birth, VIN), the entity now (address, hair colour, plate), or the entity's part in this
   event (victim, injury, value stolen). Forever and now belong on the master record, with
   history kept for "now" facts. The part in the event belongs on the link between the
   report and the master record. Descriptors that matter legally at the time of an event
   are copied onto the event as a snapshot.
3. **Decide when it is required.** Almost nothing is required to save a draft. Requirements
   apply at the transition where someone else relies on the record: submit for approval,
   approve, issue, finalize, close. See "Warn, then block" in
   `references/validation-and-ux.md`.
4. **Write the rule once.** Validation goes in a FluentValidation validator beside the
   command, or in the aggregate when it is an invariant. The Blazor form mirrors it for
   immediate feedback but is never the only check.
5. **Check the reporting consequence.** A new or changed field on incidents, arrests,
   property or persons usually feeds NIBRS. Confirm the field can produce a valid NIBRS
   value, including an explicit "unknown" where NIBRS has one.
6. **Test the edges police data has.** Unknown offender, business victim, juvenile,
   deceased person, person with no fixed address, date range instead of a date, John Doe,
   plate with no state, property with no serial number.

## How this maps onto Authority.Records

Check the current state before assuming; the project is growing. At the time of writing:

| Concept | Where it lives |
|---|---|
| Master Name Index | `Name` aggregate (`Modules.Records.Domain/Entities/Name.cs`), `NameTypes` (person or business), UI under `Modules.Records.UI/Pages/Names` |
| Master Location Index | `Location` aggregate, shared across agencies in a jurisdiction; location settings and display formats in admin pages |
| Master Property Index | `PropertyItem` aggregate (roadmap 1.10, `Documents/specs/1.10-property-index.md`): NIBRS description and NCIC codes stored as codes, serial and owner-applied numbers normalised with a coded serial state, matching and cross-reference on entry (`PropertyMatcher`), items that cannot be told apart kept to their agency. Property on reports is `PropertyInvolvement`: the role is the type of loss (local `PropertyInvolvementRole` picklist mapped to NIBRS DE 14), one item number per report, the report's copy of the item, value or unknown, drug lines, and the owner the report records as a name link that merges move (the item holds no owner). A vehicle-coded item names its `Vehicle` record (`PropertyItem.VehicleId`, 1.9 D24) and then holds no VIN, owner-applied number, make or model of its own; a new vehicle-coded item that names no vehicle takes no serial. The HTTP API is `/api/v1/property` and `/api/v1/incidents/{id}/property`. React screens only (`/app/property`: list and search by part of a serial, the item with its cross-references and reports, new with search before create; the incident editor's Property card); no Blazor page |
| Property and evidence custody | Roadmap 1.11 (`Documents/specs/1.11-evidence-custody.md`), built. PR 2: the seven `evidence.*` permissions and the switchable `evidence` module; the settings `EvidenceTagSource`, `EvidenceTagFormat`, `EvidenceIntakeWitness` and `EvidenceCategoryClasses` with the fixed retention classes (`Modules.Records.Domain/Evidence/EvidenceValues.cs`); picklists `EvidenceCategory`, `EvidencePackaging`, `EvidenceExternalParty`, `EvidenceCheckoutPurpose`; and the agency's storage location tree (`EvidenceStorageLocation`: code, name, kind, drop lockers marked temporary, six levels at most, deactivated not deleted; `/api/v1/evidence-locations`). PR 3a's first part adds the evidence item (`EvidenceItem`: tag, report entry, intake copy, values fixed at acceptance, classification, current state) and its append-only chain of custody (`EvidenceCustodyEvent`, every act and confirmation one event naming its people as recorded; `EvidenceChainReplay`), and PR 3b the requests and `/api/v1/evidence` (intake from an incident, arrest or citation entry, the batch of custody acts, confirmations by the person named, corrections, reclassification with its values, notes and the reads), and PR 3c what each user sees (`evidence.read`'s scope; an item from a restricted report for custodians without the report and for those who qualify with it), refuses unlinking or deleting a report that holds an active item, and seeds the demo's evidence. PR 9 adds the React screens (`web/src/features/evidence/`): the list, an item with its chain and acts, My evidence, the scan station (keyboard-wedge tags, `LOC:` location labels) and "Take into evidence" on the incident's Property card. PR 6 adds inventories and audits, PR 8 the digital evidence an incident names, PR 7a item and location barcode labels and the hand-off receipt, and PR 4a holds (placed on an item or a report with a reason, or given by an open or voided report, an open case, a prosecution or a court order; `EvidenceHoldRules` says what each blocks), and PR 4b how long each item is kept: `EvidenceRetentionRules` by class and custody reason, Texas's two legal minimums (`StateProfile.EvidenceRetentionFloors`), `ClosedAtUtc` on incidents, arrests and citations, and the items whose day has come (`/evidence/eligible`), all over the API. PR 5 adds the disposition request with its sign-offs, approval and carrying out, and PR 7b the court print and the other papers. PR 10a adds the property room's screens (storage locations, counts, prints, corrections and reclassification on an item's page, the incident's digital evidence card); PR 10b adds the screens for holds, how long an item is kept, and disposition requests (`/app/evidence/dispositions`) |
| Incident report | `Incident` aggregate, lifecycle Draft, Open, Closed, Archived; page-level saves via `SaveIncidentPage` |
| Persons on reports | `NameInvolvement` (role, sequence number, `ReportPersonSnapshot` copy of the person, statement taken, estimated age, description at the time); persons section on the incident page, which also lists linked arrests' and citations' people live |
| Arrest | `Arrest` aggregate with `ArrestNameSnapshot` (the as-of-arrest copy of the person) and `ArrestChargeLink` |
| Master Vehicle Index | `Vehicle` aggregate (roadmap 1.9, `Documents/specs/1.9-vehicle-index.md`): VIN normalised with check-digit and length warnings the user overrides with a reason, NCIC make, style and colour codes (NIEM table when the agency has loaded none), fixed vehicle types, plates as dated children with state or "unknown", vehicles with no VIN, plate or owner-applied number kept to their agency. `VehicleMatcher` (same conforming VIN definitive, current plate and state strong, past plate moderate, dealer plates supporting; make and year only count against) with search before create under `VehicleDuplicateMatch` and `VehicleDuplicateVinMatch`, cross-references, plate pattern search (`?`, `*`) and VIN search (whole or last 6 to 8). People on the vehicle (`VehiclePersonLink`: registered owner, lienholder, lessee, known user, a basis such as registration, dated, moved by name merge) and status history (`VehicleStatusEntry`, agency-owned: stolen, recovered, towed, impounded, evidence, released, with the supervised-status and neighbour-notice settings). Vehicles on incidents and arrests are `VehicleInvolvement`: a local `VehicleInvolvementRole` (no Stolen or Recovered: a stolen or recovered vehicle is property naming the vehicle, D24), one vehicle number per report, the report's copy of the vehicle with the plate seen, and the driver and owner as recorded (name links that merges move), damage, commercial and hazardous-material flags. The HTTP API is `/api/v1/vehicles` and `/api/v1/incidents/{id}/vehicles` (1.9 PR 5), and the React screens (PR 6, `web/src/features/vehicles/`): the list with the plate and VIN search, the vehicle page (details under the lock with the VIN warnings and their reason, plates, owners, status, reports, cross-references), the new-vehicle form with search before create, and the incident's Vehicles card. An issued citation's vehicle is linked to a vehicle record by `CitationVehicleLink` (PR 7), which the citation vehicle indexer makes in the background (exactly one vehicle carrying the plate on the day links; none makes one; anything else is left for a person) and a user can relink or hand back; the citation itself never changes |
| Citation | `Citation` aggregate with `CitationNameSnapshot`, `CitationVehicle`, `CitationOffenseDetails`, `CitationTexasDetails`, `CitationViolationFlag` |
| Charges and offense codes | `Charge` reference aggregate, seeded from `Documents/charges.tx.json` |
| Code tables | Agency-scoped picklists: `PicklistTypes` and `PicklistDefaults` in `Modules.Records.Domain/Common`, `PicklistItem` (value, label, sort order, active, system default) |
| Narratives and supplements | `Narrative` and `NarrativeLink`, owner types in `NarrativeOwnerTypes`; agency narrative templates (roadmap 2.4: `NarrativeTemplate`, offered by NIBRS offense code on a new incident narrative, inserted as headings and prompts, never facts; a region's, a role's and a person's own beside them, 3.11 PR 13a: `LayerNarrativeTemplate`); what kind a narrative is (post-MVP 12: `Narrative.KindId`, an item of the agency's `NarrativeKind` picklist, never required or guessed; `Documents/specs/narrative-kinds.md`) |
| Photos | `Mugshot` and `MugshotLink` |
| Record numbering | `RecordNumber` value object (the system's own number); the agency's numbers, automatic and typed, one use each: `RecordNumbers` (`Documents/specs/3.10-record-numbers.md`) |
| Keyboard shortcuts | Admin hotkey settings page |

Things the national standard expects that you should look for before building on them,
because they may not exist yet: victim-specific data on incidents (injuries, offenses
suffered); victim-to-offender relationships; evidence custody beyond its intake and custody acts (the property index exists, 1.10; 1.11 is being built); the
report approval by a supervisor; case
assignment and clearance; warrants; booking; field interviews. When a task depends on one
of these, say so and propose it as its own module using
`Documents/records-module-blueprint.md` and `Documents/feature-template.md`, instead of
hiding it inside another aggregate.

Project conventions that data-entry work must respect (details in `CLAUDE.md`):

- Picklist values are stored as references to `PicklistItem` rows. When a national code
  exists, the `Value` is the code and the `Label` is the human text, so exports never need
  a lookup table of labels.
- Snapshots already exist for arrests and citations. Follow that pattern for any new event
  that must preserve how a person or vehicle was described on the day.
- Records are locked pessimistically while being edited. An entry screen acquires the lock
  on edit, renews it while the user works and releases it on save or cancel.
- Soft delete, tenant isolation and the audit trail are automatic if you go through the
  existing aggregates and `AppDbContext`. Sensitive identifiers such as SSNs must stay out
  of domain event payloads (there is a migration that scrubbed them once already).

## Principles to hold on to

- **Codes over text, text over nothing.** A coded "unknown" is data. A blank is a
  question nobody can answer later.
- **Never overwrite history that a report relied on.** Corrections after approval are
  supplements or audited amendments, not edits in place.
- **Search before create.** Every screen that can create a person, vehicle, location or
  organization searches the index first and shows likely matches. Duplicate master records
  are the most expensive data quality problem an RMS has.
- **Capture in the user's units, store in one unit.** Officers think in feet and inches,
  local time and street addresses. Storage is inches, UTC and structured address parts.
- **Make the fast path the correct path.** If the correct code takes ten keystrokes and
  "Other" takes one, the data will say "Other".
