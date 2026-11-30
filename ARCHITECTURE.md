# Authority.Records — Architecture & Component Reference

**Read only the sections the work needs.** This file is about 140 KB; most tasks need two or
three sections. Find their lines with `grep -n '^##' ARCHITECTURE.md` and read from one heading
to the next (the Read tool's `offset` and `limit`), rather than the whole file.

| Working on | Read |
|---|---|
| Where a project or folder fits | Overview, Solution Structure, Runtime Architecture |
| An aggregate, its lifecycle, events or factories | `Modules.Records.Domain` (Aggregate Roots and the subsections after it) |
| A command, query, validator, read model or projection | `Modules.Records.Application` (Commands and Queries, Projection Handlers, Read Models) |
| An agency setting | Agency settings (`Configurations/Settings/`) |
| The MediatR pipeline, permissions on requests, audit of requests | Pipeline Behaviors, Audit Trail, Authorization |
| EF Core, migrations, the outbox, dependency injection | `Shared.Infrastructure` (Persistence, Outbox Pattern, Dependency Injection) |
| Sign-in, roles, accounts | Identity, Authentication Pages, Authorization |
| A Blazor page, a UI service or a component | `Modules.Records.UI` (Service Layer, Pages, Components) |
| An `/api/v1` endpoint | HTTP API (and the `http-api-conventions` skill) |
| A React screen | React front end (and the `frontend-conventions` skill) |
| Tenancy, locks, soft delete, record restrictions, concurrency | Cross-Cutting Patterns |
| How one write travels end to end | Data Flow: Creating an Arrest |
| What is known to be missing | Known Issues / Limitations |

## Overview

Authority.Records is a law-enforcement records management system built with **.NET 10**, **EF Core** (PostgreSQL in production since roadmap 1.6D's cutover; SQLite for the tests; SQL Server is refused since the cutover, and 1.6D PR 7 deletes its code), and a server-hosted **Blazor UI implemented with Razor Components using Interactive Server render mode**. It follows a **Domain-Driven Design (DDD)** architecture with clean-layer separation, **CQRS** (Command/Query Responsibility Segregation) via MediatR, and an **Outbox pattern** for reliable domain event delivery.

The system manages **Incidents**, **Arrests**, **Citations** and the **Cases** investigated from incidents, on top of shared master-index records (**Names**, **Locations**, **Narratives**) and **Charge** reference data. They support a multi-jurisdiction tenancy model, soft deletes and optimistic concurrency. Incidents, Arrests and Citations also have a lifecycle state machine, and those three plus Names, Locations and Narratives use pessimistic record locking. `Case` has its own status lifecycle and no lock.

---

## Solution Structure

```
Authority.Records.sln
├── Modules.Records.Domain           # Core domain model (entities, events, policies)
├── Modules.Records.Application      # Use cases (commands, queries, handlers, DTOs)
├── Shared.Infrastructure            # Cross-cutting concerns (EF Core, outbox, identity)
├── Modules.Records.UI               # Razor Components UI host (Interactive Server)
├── Api                              # Skeleton web host: tenant and exception middleware, no endpoints, not deployed; the HTTP API lives in Modules.Records.UI
├── Modules.Records.Domain.Tests     # Domain unit tests
├── Modules.Records.Application.Tests# Application layer unit tests
├── Modules.Records.UI.Tests         # UI host tests (services, authorization, accessibility, middleware)
├── Infrastructure.IntegrationTests  # Outbox + EF Core integration tests (in-memory SQLite)
└── Api.Tests                        # Placeholder test project for Api (one empty test)
```

---

## Runtime Architecture (ASCII)

```text
                                      Authority.Records Runtime

+---------------------------+        HTTPS + auth cookie + interactive circuit
|         Browser           | -----------------------------------------------+
|  Razor Components client  |                                               |
+---------------------------+                                               v
                                                              +-------------------------------+
                                                              |      Modules.Records.UI       |
                                                              |  Razor Components + Pages     |
                                                              |  Interactive Server host      |
                                                              |  Scoped UI service wrappers   |
                                                              +---------------+---------------+
                                                                              |
                                                                              | in-process calls
                                                                              v
                                                              +-------------------------------+
                                                              | Modules.Records.Application   |
                                                              |  MediatR commands / queries   |
                                                              |  FluentValidation pipeline    |
                                                              |  Handlers + DTOs + read path  |
                                                              +---------------+---------------+
                                                                              |
                                                                              | domain operations via
                                                                              | IApplicationDbContext
                                                                              v
                   +------------------------------------------+---------------+------------------------------------------+
                   |                                          |                                                          |
                   v                                          v                                                          v
      +-------------------------------+         +-------------------------------+                         +-------------------------------+
      |   Modules.Records.Domain      |         |    Shared.Infrastructure      |                         | ASP.NET Core Identity/Auth    |
      |  Aggregates, factories,       | <-----> |  AppDbContext, tenant         | <---------------------> | AuthDbContext, cookies,       |
      |  lifecycle, locking, events   |         |  resolution, audit, outbox    |                         | claims, user/role management  |
      +-------------------------------+         +---------------+---------------+                         +-------------------------------+
                                                              |
                                                              | SQL persistence
                                                              v
                                             +-----------------------------------------------+
                                             |   PostgreSQL (production), SQLite (tests)    |
                                             |  Aggregate tables, read models, outbox, audit |
                                             |  and Identity tables                          |
                                             +-------------------+---------------------------+
                                                                 |
                                                                 | durable events / retries
                                                                 v
                                             +-----------------------------------------------+
                                             |          Hosted background services           |
                                             |  OutboxProcessor, LockCleanupService,         |
                                             |  Read-model rebuild / maintenance workflows   |
                                             +-----------------------------------------------+
```

Key runtime characteristics:

- The Blazor UI does **not** call the HTTP API. Razor components call scoped UI services, which send MediatR commands and queries in-process.
- The authenticated HTTP API (`/api/v1`, roadmap 1.25) is in the same host and sends the same MediatR requests, for the React front end (decision D0), a field client, CAD and outside systems. See "HTTP API" under `Modules.Records.UI`.
- The React front end (`web/`, served at `/app/` by the same host) calls only the HTTP API. Blazor pages and React screens run side by side until each module moves (`Documents/frontend-stack-decision.md`). See "React front end" below.
- `AppDbContext.SaveChangesAsync` writes aggregate changes and outbox messages atomically, then dispatches domain events in-process so projections update immediately.
- Hosted infrastructure services provide retry/replay and maintenance paths independent of the interactive request/circuit path.

---

## Project: `Modules.Records.Domain`

The innermost layer. Has **zero dependencies** on frameworks or infrastructure. Contains everything that belongs to the domain model.

### Aggregate Roots

All aggregate roots inherit from a layered primitive hierarchy:

```
Entity
 └─ AggregateRoot                  (domain events, soft delete, RowVersion)
     └─ StatefulAggregateRoot<T>   (RecordStatus state machine, ChangeStatus)
         └─ LockableAggregateRoot<T> (pessimistic locking: AcquireLock / ReleaseLock)
```

#### `Incident`
- Core case aggregate for incident-specific workflow and lifecycle.
- Lifecycle: `Draft → Open → Closed → Archived`, plus `Closed → Open` by a supervisor with a reason (`Incident.Reopen`; the latest reason, who and when are kept on the incident). Archived is final.
- Leaving Draft and closing both require the agency's `IncidentRequiredFields` (default occurred time, location and a narrative; `IncidentReportRequirements` in the domain, loaded by `IncidentReportReadiness` in the Open and Close handlers, and shown to the page by `GetIncidentReadinessQuery`).

#### Supervisor report review (roadmap 1.1, `Documents/specs/1.1-report-approval.md`)
- A review state beside `Status`: `Incident.ReviewStatus` (`ReviewStatuses`: NotSubmitted, Pending, Returned, Approved, Reopened, Amended, NotRequired), the last approval (`ApprovedAtUtc`, `ApprovedByUserId`, `ApprovalWasSelf`) and the history of submissions, `IncidentReview` rows owned by the incident (`IncidentReviews` table: submitter, outcome, decider, comments, NIBRS counts at submission). The lifecycle policy's transition table is unchanged.
- Where the agency's `ReportApprovalRequired` names `Incident` (default `Incident,Supplement`), a draft leaves Draft only through `Incident.ApproveReport`: `OpenIncidentHandler` refuses with `incident.review.required`. The author submits (`SubmitForReview`, which releases their lock), withdraws (creator or submitter only), and a holder of `incident.approve` approves (opening the draft and running case intake through `IncidentOpening`, the case going to the report's creator in `ReportingOfficer` mode) or returns it with required comments. Decisions carry the `ReviewId`, so a stale page cannot approve a resubmission it never read.
- Authors are the creator, the pending submitter and everyone in `IncidentContributors` since the last approval (`Incident.AuthorsOf`); none of them decides the review unless `ReportApprovalMode` is `SelfApproval`, and then only one who wrote it (creator or contributor) may approve, recorded as a self-approval at Warning: someone who only submitted another officer's report doesn't approve it, though a supervisor who changes it becomes a writer and may, which the audit trail shows. `ReportApprovalNibrsErrors` = `Block` refuses an approval while the NIBRS check finds errors. `IReportReviewerScope` (agency-wide today) is the seam where 1.3 adds "a supervisor of the author's unit".
- A pending report is frozen: `IncidentAuthorizationPolicy` refuses `EnsureCanModify` and `EnsureCanAcquireLock` (so every lock, lock override and aggregate edit), `Delete` refuses, `Void` withdraws the submission, and `IncidentReviewFreeze` refuses at save time any change to the incident's children (charges, arrest and citation links, the arrest's primary incident, involvements, report narratives) whatever command makes it. The same hook records the acting user as a contributor. It does not move the incident's concurrency token, so a child write committing in the same instant as a submit can still land (a known gap in the spec). Name merges, unmerges and relinks are exempt (`ReviewFreezeExemptions`) unless a relink changes the report's NIBRS age, sex, race or ethnicity, as are saves with no signed-in user. While a report waits, `IncidentNarrativeRules`' "anything while Draft or Open" does not hold for its report narratives: the freeze refuses them.
- `Close` refuses a pending review always, and an unapproved one (reopened, returned) while approval is required, `force` or not. `Reopen` sets `Reopened` (approve again before closing) when approval is required, else `NotRequired`. Reports opened before 1.1 are `NotRequired` and behave as before.
- Screens (Blazor): the incident page's `IncidentReviewPanel` shows the review state, a pending or returned banner (with the return comments for those who may read them), the actions the review read allows (Submit, Approve my report, Approve, Return to author, Withdraw) and the history; in modify mode the action bar offers Submit instead of Open or Close wherever `actions.openNeedsApproval` or `actions.closeNeedsApproval` says so. The dashboard's `ReviewQueuesSection` lists "Awaiting my review" and "Returned to me", and the incidents list marks reports waiting for review or returned. All of it goes through `IIncidentReviewService`, thin over the same MediatR requests as the API.
- Narratives follow the status (`IncidentNarrativeRules`, applied by `IncidentNarrativeGuard` in every narrative command): anything while Draft or Open; once Closed only supplements (`NarrativeLink.IsSupplement`, written from the case page); nothing once Archived or Voided.
- Participates in relationships with `Arrest` and `Citation` through explicit association records rather than in-memory child collections on the aggregate itself.
- Carries its NIBRS report (#181, roadmap 1.2; `Incident.Nibrs.cs`, `Incident.NibrsAdministrative.cs`): offense, victim and offender segments as owned tables, and the Administrative Segment's cargo theft (DE 2A) and exceptional clearance (DE 4, DE 5). Segment edits follow the incident's lock and lifecycle. The exceptional clearance is a deliberate exception: it takes no lock, is allowed on a draft, open or closed incident, is refused while another user holds the lock, and needs `incident.clear`. Separation of duties applies to a direct change (`CaseClearance.EnsureDirectChangeAllowedAsync`): while the incident's case is open it is cleared by closing the case (removing is still allowed), and the case's own investigator does not change it unless the agency allows self-approval, which the audit trail marks. `NibrsIncidentCheck` reports findings by FBI, DPS or RMS rule number against a `NibrsCheckContext` (the agency's state, ORI, cargo theft setting and agency-local dates, with DE 3's hour and report date indicator); it never blocks a save. From the same inputs `NibrsIncidentReport.Build` (and `NibrsGroupBArrestReport.Build` for an apprehension) projects the reportable segments as NIBRS codes, and `NibrsReportFingerprint` hashes them (SHA-256, prefixed with `NibrsReportProjection.ProjectionVersion`, without the ORI or a submission month). A report the state accepted is a `NibrsReportState` row (agency-owned, one per source and report type: `RecordNibrsAcceptanceCommand` against the fingerprint the clerk saw, a 409 when it changed since, and `RecordNibrsDeletionCommand`, both needing `nibrs.report`); `NibrsReportTracker` handles the incident, arrest, citation and link events, rebuilds each affected accepted report and sets `ChangedSinceAcceptance`, `DeletionNeeded` or `Accepted` again, idempotently; the NIBRS views recompute the status live and `GetNibrsWorkQueueQuery` lists the stored ones whose source the caller may read. For a state profile with the Texas DPS addendum (`StateProfile.HasTexasNibrsAddendum`) the incident also carries the family violence override (`TexasFamilyViolenceOverride`, Segment 8, otherwise derived by `TexasFamilyViolence`) and Texas sexual assault lines (`IncidentTexasSexOffense`, Segment 9, owned table), and the check runs the DPS rules; the commands refuse other states on the server (`TexasNibrsAvailability`), and Texas data stored before a change of state is kept but neither shown nor checked.
- Cross-aggregate rules such as incident closure across linked arrests/citations are enforced through repositories, invariants, and domain/application services rather than `Incident` directly owning child entities.
- Overrides `AcquireLock` for future extensibility.
- Private EF Core constructor `private Incident() {}` prevents materialization from raising domain events.

#### `Arrest`
- Independent lockable aggregate that can be associated to one or more incidents through `IncidentArrestLink`.
- Tracks: `NameId` (the arrested person, from the master name index), `ArrestedAt`, `IsFinalized`.
- Lifecycle: `Draft → Open → Closed → Archived`
- May also carry an optional `PrimaryIncidentId` reference for workflow convenience, but the main relationship model is still association-based.
- Has a finalization step (`IsFinalized = true`) required before the incident can close (if jurisdiction rules require it).
- Carries its NIBRS arrestee fields (roadmap 1.2; DE 43, DE 45 to DE 52, `NibrsArresteeDetails`), edited under the arrest's own lock rules (`EnsureCanChangeNibrs`) and refilled from the person, arrest type (`NibrsArrestTypeMap` setting) and charges on save. `NibrsApprehensions` groups an agency's reportable arrests and citations of one person on one day into one apprehension and classifies it: an Arrestee Segment on each linked Group A incident whose link has `ReportAsArrestee`, a Group B Arrest Report, waiting for its incident, or not reported. `NibrsArresteeLoader` (application) reads them through the agency filters for the incident's and the arrest's NIBRS views. On the classic pages the incident's NIBRS section (`IncidentNibrsSection`) shows every segment, the arrestees, the Texas panels for a Texas agency and the report status, and the arrest and citation pages show the record's arrestee data, its linked incidents with the "report as arrestee" switch and its Group B report status (`ArrestNibrsSection`, roadmap 1.2 PRs 7 and 8).
- Private EF Core constructor `private Arrest() {}` — **critical**: prevents spurious `ArrestCreatedDomainEvent` when EF Core materializes the entity from the database.

#### `Citation`
- Independent aggregate that can be associated to incidents through `IncidentCitationLink`.
- Tracks: `Description`, `IssueDate`, `DefendantNameId`, `IsIssued`, and the same NIBRS arrestee fields as an arrest (DE 45 to DE 52; DE 43 is always S), reportable once issued.
- Lifecycle: `Draft → Open → Closed → Archived`
- Uses the same `LockableAggregateRoot<T>` locking and lifecycle primitives as `Incident` and `Arrest`.
- Corrections after issue (the owner's decision of 30 November 2026): each save that changes an issued citation adds a `CitationCorrection` (who, when and the reason; table `CitationCorrections`, owned) through `Citation.RecordCorrection`, raising `CitationCorrectedDomainEvent`, whose change row carries the reason masked as typed text. The reason is required unless the agency's `CitationCorrectionReason` setting is `Optional`; `CitationCorrectionReasonRule` holds the rule in the validators of both saves (`SaveCitationPageCommand`, `UpdateCitationDetailsCommand`). `GetCitationCorrectionsQuery` (`GET /citations/{id}/corrections`) lists them for both screens.
- Private EF Core constructor `private Citation() {}`.

#### `Name`, `Location` and `Narrative`
- Master-index aggregates shared across an agency's reports. Each inherits `LockableAggregateRoot<T>`, so each is edited under the same pessimistic lock as an incident. `Narrative` is attached to a record through `NarrativeLink`.

#### `PropertyItem` (Master Property Index, roadmap 1.10)
- One row per identifiable item of property, shared by the agencies of a jurisdiction like `Name` and `Location` (`IMultiTenant`, not agency-owned); `AgencyId` is the entering agency. Specification: `Documents/specs/1.10-property-index.md`.
- Holds codes, not picklist ids, because each agency has its own picklists: the NIBRS property description (DE 15, checked against `NibrsCodes.PropertyDescription`) and the NCIC article type, gun type and gun make (checked, when entered or changed, against the acting user's agency's loaded NCIC table). Serial and owner-applied numbers are kept as marked and normalised (`PropertyNumbers`: upper case, letters and digits), with the serial's state `Known`, `None` or `Unknown`. Firearm fields only on description 13.
- An item that cannot be told apart (`IsIdentifiable = false`: cash, loose drugs) is the entering agency's only: a query filter named `Agency` on `PropertyItem` and `PropertyItemReadModel` hides it from other agencies, and its audit entries carry its agency.
- Matching (`Matching/PropertyMatcher.cs`) is by serial (with or without the same make, a gun make code conflict, characters often misread) and owner-applied number; numbers under four characters never match. Creating an item returns its cross-references; under the agency's `PropertyDuplicateMatch` setting (`Advise`, `Confirm` default, `RequireReason`) a strong candidate stops the create until reviewed, and the override is audited by evidence code. Cross-references are computed on read, never stored.
- What another agency sees: the item's own fields, not who entered or changed it (`PropertyItemDto.EnteredByYourAgency`). Events carry ids and changed field names only.
- Draft-only and lockable like a location (`LockedByAgencyId`, take-over, lock cleanup). Read model `PropertyItemReadModel` is copied whole from the aggregate on every event and rebuilt by `RebuildReadModelsHandler` for every agency. 
- Property on a report is a `PropertyInvolvement` (an `InvolvementLink`, table `PropertyInvolvements`): its role, from the agency's `PropertyInvolvementRole` picklist, is its type of loss. A role whose value is a NIBRS DE 14 code from 2 to 7 is that loss (the six such items cannot be switched off, `PicklistItem.CannotBeSwitchedOff`); other values are local (found, lost, safekeeping, evidence), and None and Unknown are refused as item roles. A stolen item later recovered is two involvements with one `ItemNumber` per report; the recovery carries its date and the value recovered. It holds the report's copy of the item (`ReportPropertySnapshot`), quantity, total value or unknown, whose estimate, where, remarks, and drug lines (`PropertyInvolvementDrugs`, NIBRS drug types and measures with the category rules). Report status rules are in `Involvements/ReportProperty/PropertyReportRules.cs`: an archived incident takes only a recovery, a closed one keeps its copy. A move from Stolen to Recovered is refused. Guards on the shared item that need its reports (making it not identifiable, leaving drugs, becoming a vehicle, delete) look across agencies but answer yes or no only.
- The owner is a report fact, not the item's: `PropertyInvolvement.OwnerNameId` is a name link (`NameLinkRecordTypes.PropertyOwner`) that name merge, unmerge and relink move, as they move person involvements. Search by owner (`GetPropertyItemsPageQuery.OwnerNameId`) reads only the caller's agency's involvements.
- What another agency learns about a theft is the reporting agency's choice (`PropertyStolenNotice`, default `None`): with `AgencyName`, its name shows on the item and its cross-references (`ReportedStolenBy`) while it holds a Stolen involvement no recovery of its own answers, on a report that is not voided or deleted (`PropertyItems/PropertyStolenNotices.cs`). Nothing else about the report is shown.
- A stolen, recovered or damaged vehicle is recorded once (1.9 D24): a vehicle-coded item (DE 15 03, 05, 24, 28, 37) names its vehicle record (`PropertyItem.VehicleId`, foreign key to `Vehicles`, Restrict) and then carries no VIN, owner-applied number, make or model of its own, its serial state is None or Unknown, and its description cannot leave the vehicle codes. A new vehicle-coded item that names no vehicle takes no serial at all (a hull or trailer number is a VIN in the vehicle index); an item entered before keeps the serial it has. Naming a vehicle needs `vehicle.read` and a vehicle the caller can see through the query filters (else "Vehicle record not found."). A link the caller cannot see (no `vehicle.read`, another agency's vehicle with no identifier, or a deleted vehicle) is never cleared by a save, and such a caller may change every field but the vehicle, description code, make, model and numbers, which get one fixed 422 that names no vehicle (`PropertyItemRules.ResolveVehicleAsync`). A shared item, or another agency's, never names a vehicle with no identifier: create, save and restore check it, and the vehicle cannot lose its last identifier while a live shared item, or another agency's, names it (`VehicleRules.EnsureMayLoseIdentityAsync`); a write that names the vehicle or changes the item's sharing also moves the vehicle's concurrency token (`IApplicationDbContext.TouchConcurrencyToken`: one UPDATE of the event counter guarded by `RowVersion`, which holds on SQLite and PostgreSQL, where every `RowVersion` is an application-filled token; "modified by" and the content version stay) so a removal of that identifier at the same moment is a 409. A refusal to a caller who cannot see the vehicle is the fixed withheld message. `PropertyItemDto` and the list rows carry `VehicleId` and a summary (`PropertyVehicleSummaryDto`: record number, year, make, model) only for a reader with `vehicle.read` who can see the vehicle, otherwise null with `VehicleWithheld` true. The report's copy takes the vehicle's VIN, owner-applied number, make, model and colour (codes) at link and refresh, as the report's agency sees it, and records that it did (`TakenFromVehicle`); a reader without `vehicle.read` gets those numbers and names blanked, the serial as unknown and `vehicleWithheld` (`GetReportPropertyQuery`). A vehicle the copier cannot see leaves the copy as the item's own fields. The matcher skips such items as candidates and as probes; the vehicle index does their duplicate check. `PropertyItemReadModel.VehicleId` is copied from the aggregate like the rest of the row.

#### `Vehicle` (Master Vehicle Index, roadmap 1.9)
- One row per vehicle, shared by the agencies of a jurisdiction like `Name`, `Location` and `PropertyItem` (`IMultiTenant`, not agency-owned); `AgencyId` is the entering agency, and `CreatedFromOwnerType`/`CreatedFromOwnerId` the report it was made from, if any. Specification: `Documents/specs/1.9-vehicle-index.md`.
- Holds codes, not picklist ids: NCIC make, style and colours, checked against the acting user's agency's loaded NCIC table, or against the embedded NIEM table (`NcicCodeTables`) when the agency has loaded none of that table; vehicle type from the fixed `VehicleTypes` list. The VIN is normalised (`VehicleNumbers`) with a state `Known` or `Unknown`; a 17-character VIN with I, O or Q or a failing check digit, or a VIN of another length, is a warning the user overrides with a reason (`VinWarningsException`, stored as `VinWarnings`, the override audited by code), never a refusal.
- Plates are dated children (`VehiclePlate`, table `VehiclePlates`): normalised number, state or "unknown" (the agency's `State` list, or a US postal code from `UsStates` when it has loaded none), expiry, NCIC plate type, from and to dates, source report. A wrong plate is removed, never deleted, and an end date is never rewritten. A removed plate, who recorded a plate and its source report (type included) are shown only to the recording agency.
- A vehicle with no VIN, owner-applied number or plate (`IsIdentified = false`) is the entering agency's only: a query filter named `Agency` on `Vehicle` and `VehicleReadModel` hides it from other agencies, and its audit entries carry its agency. Only the entering agency may remove a vehicle's last identifier, and not once another agency has recorded on it.
- The agency's `VehicleRequiredFields` setting applies on create and, on a save or on ending or removing a plate, only to what that change would clear. A VIN override reason may not repeat the VIN, since the reason is kept in clear in the audit trail.
- Matching (`VehicleMatcher`, `VehicleMatchFinder`, D11): the same conforming VIN is definitive, the same plate, state and type current on the candidate strong, on a past plate moderate, a dealer plate or a plate with no state supporting, and make and model year only count against. The finder narrows by indexed lookups on the read model and reads plates only for the vehicles the read model returned, so its filters decide what is visible. Create, and a save that sets or changes the VIN, apply `VehicleDuplicateMatch` (Advise, Confirm, RequireReason) and `VehicleDuplicateVinMatch` (Block refuses a second vehicle with an indexed VIN unless its make or year contradicts it; RequireReason) through `PossibleDuplicateVehicleException`, and saving past a match is audited by evidence code. Plate pattern search (`?`, `*`, at least four known characters) and VIN search (whole or last 6 to 8) go through the read model, never a removed plate, and cap at `ListPaging.MaxPageSize`.
- People on the vehicle (`VehiclePersonLink`, table `VehiclePersonLinks`, D5): a name in the index as registered owner, lienholder, lessee or known user (fixed `VehiclePersonRoles`, labelled by the agency's `VehiclePersonRole` picklist), on a basis (registration or title, report, owner's statement, other), dated, with a source report, removed never deleted. Every agency sees them, with `name.read` (withheld, null, without it); who recorded one and its source only the recording agency. Making, ending or removing one needs `vehicle.write` and `name.read`, under the vehicle's lock rules. A merged-away name is refused with the survivor named; name merge and unmerge move the links on every vehicle of the jurisdiction (`NameMergeEntryKinds.VehiclePerson`, counted nowhere a user sees) without a vehicle lock or permission. A name's vehicles are `GetVehiclesPageQuery(PersonNameId)`. A driver or passenger is a report's fact, never a link.
- Status history (`VehicleStatusEntry`, table `VehicleStatusEntries`, D6): its own agency-owned aggregate pointing at the shared vehicle, so recording a theft never waits on another agency's lock, and the agency filter keeps each agency's entries to it. The agency's `VehicleStatus` picklist item, an effective date (never after today in the agency's zone), source report, remarks; removed with a reason (kept readable in the agency's audit trail, as a void's is), never deleted. `VehicleStatusSupervised` (default Released) lists statuses whose recording needs `vehicle.supervise`; removing any entry always does. `VehicleStatusNotice` (default None) lists the statuses other agencies are told of, as the status and the agency's name while that agency's latest entry on the vehicle is listed (`VehicleStatusNotices`, on the vehicle, its history and every list of matches: searches, cross-references, a save's or a plate record's result and a duplicate refusal). A vehicle with a status entry of any agency that has not been removed is not deleted, and every entry (removed ones too) counts as another agency's record for the last-identifier rule.
- Draft-only and lockable like a property item (`LockedByAgencyId`, take-over, lock cleanup). Read model `VehicleReadModel` (with the newest current plate) is copied whole from the aggregate on every event and rebuilt by `RebuildReadModelsHandler` for every agency. Events carry ids and changed field names only, never a VIN, plate or number. Permissions `vehicle.read`, `vehicle.write`, `vehicle.delete`, `vehicle.supervise` (module `vehicles`).
#### `ProtectionOrder` (roadmap 1.18)
- A protective, restraining or emergency protection order the agency received: a court's legal document, kept as the agency's record of it, never as the court's record. Agency-owned (`IAgencyOwned`, deliberately not `IUnitOwned`: Family Code 86.001 has every officer given the order, whatever their unit) and lockable like a name (a save without the lock is allowed while nobody holds it; take-over and lock cleanup). Specification: `Documents/specs/1.18-protection-orders.md`.
- The order's facts (type from the agency's `ProtectionOrderType` picklist, court, dates as `DateOnly`, expiry kind `Date`, `NonExpiring` or `NotStated`), one restrained and one to ten protected parties (`ProtectionOrderParties`, links to shared names), its conditions (`ProtectionOrderConditionLines`, from the `ProtectionOrderCondition` picklist, whose nine NCIC PCO values cannot be switched off) and stay-away places (`ProtectionOrderPlaces`, kind and distance). Creation goes through `ProtectionOrderFactory`; an edit replaces facts, parties, conditions and places but keeps the expiry and every confidential detail.
- **Status is derived, never stored**: `ProtectionOrderStatusRules.Evaluate` gives Terminated, PastStatedExpiry, Expired, NotYetInEffect, ExpiresToday, ExpiryNotRecorded or InEffect from the facts and the agency's date, and every sentence says "per this agency's records". The list filters (`ProtectionOrderStatusFilters`) are the same rule as SQL, tested against one shared table of cases. A state's law (`StateProfile.ProtectionOrderTypeRule`, Texas only for now, values marked `TX:`) gives advisories and wording only, never a refusal, and a type or condition marked for another state is refused for the agency (D8).
- **Confidential details are apart**: the protected people's addresses, phones, workplaces and schools (`ProtectionOrderProtectedContacts`) and the places' descriptions are read and written only by their own requests, which need `protection-order.confidential` (Records by default). Other readers learn only that they exist. No event, exception message or log line carries one.
- Permissions `protection-order.read`, `.serve`, `.write`, `.confidential` and `.delete`, module `protection-orders` (switchable). A name merge moves order parties in every agency; an order that already names the survivor is left for its own agency to correct (advisory `parties-are-one-person`), since a refusal would reveal the order to the reviewer. The entries are kept for unmerge but left out of the counts users see. A party never becomes another person, and the restrained person's address is withheld from the order's view when it is a protected person's. Content `version` as every record (#278); a confidential-details save does not move it.
- **History** (PR 3, `ProtectionOrder.History.cs`): service entries and attempts (`ServiceState`: served, a modification not served, not served, nothing recorded), court modifications, expiry changes (the only way the expiry moves), custody notices, terminations (one standing; the status is `Terminated` from its effective date, in the domain and the list filters) and related orders, each in its own table. An entry recorded in error is withdrawn with who, when and why, and stays visible. The order also links the incident and the arrest it arose from, each shown and changed only with that type's read permission. One event, `ProtectionOrderHistoryRecorded`, names the entry kind and action, never its text. `DemoProtectionOrders` seeds six orders, one of each status.

#### `Warrant` (roadmap 1.16)
- A warrant the agency holds for service (arrest warrant, capias, capias pro fine, directive to apprehend, parole and community supervision warrants): the court's order, kept as the agency's record of it. Agency-owned (`IAgencyOwned`, deliberately not `IUnitOwned`: any officer may meet the person), lockable like a protection order, record numbers from 60000. Specification: `Documents/specs/1.16-warrants.md`.
- Its facts: type from the agency's `WarrantType` picklist (Texas types marked `TX:`, refused for an agency in another state), the warrant's and the court's numbers, court and ORI, dates as `DateOnly`, felony or misdemeanor level, the subject (a link to a shared person name, with the name and date of birth as written), charge lines (`WarrantCharges`: the agency's charge or the offense as written, count, NCIC OFF code), bond, cautions (`WarrantCautionLines`, from `WarrantCaution`, whose eighteen NCIC CMC codes cannot be switched off), the extradition meaning (the EXL code is derived with the level), who keeps the state file entry (`StateFileOwner`), where the paper is, and the incident, citation or case it came from (each shown and linked only with that type's read permission). Creation goes through `WarrantFactory`; descriptors stay on the name record, and the warrant shows which NCIC fields the name lacks (the pack check).
- **Status is stored and changed only by recorded entries** (`Active` on entry; served, recalled, quashed, expired, returned unserved, superseded, cancelled with PR 3). A stated expiry is shown, never applied. Delete is allowed only while nothing has been recorded on it (`warrant.delete.not-allowed` otherwise).
- **Sealed warrants** (`IsSealed`) are seen only with `warrant.confidential` (Records by default, in `RolePermissions.RestrictedAccess`): `WhereVisibleTo` drops them for everyone else. The `SealedWarrantNotice` setting (`RestrictedNotice` default, or `Hidden`) decides whether officers see "restricted warrant on file: do not release" on the name section and markers, read to decide and carrying no fact of the warrant.
- **History** (PR 3, `Warrant.History.cs`), each kind in its own table, none waiting on the edit lock: confirmations with the court, service attempts, a locate (another agency holds the person; still active until pickup), service (by a finalized arrest of the subject, or in custody, surrendered, other), closing entries (recalled, quashed, expired, returned unserved, superseded, cancelled) and late recalls (dated before the service: no status change, the arrest flagged), the second-party check (not the person who entered or edited the warrant, nor the operator or recorder of its state file entry; cleared by an edit of the facts, a relink of the subject or a new state file entry), validations, and the hand-kept state file entries (entered, modified, located, cleared, cancelled, purged; nothing is sent). An entry recorded in error is withdrawn, never deleted; withdrawing a service or closing reactivates the warrant, unless its subject's name has since been deleted. The next validation counts from `ValidationBaseOn` (the last still-valid validation, else the latest state file entry, else the date received), and the list's worklist filters invert the same rule (`WarrantValidationDue`) so SQL and C# agree. One event, `WarrantHistoryRecorded`, names the kind and action with the entry's coded facts (enum names, and the ids of the arrest and superseding warrant except on a sealed warrant), never its text. A sealed warrant supersedes only a sealed one. `DemoWarrants` seeds nine warrants, one of each case; the module stays switched off for the demo agency until its screens merge.
- Permissions `warrant.read`, `.serve`, `.recall`, `.write`, `.validate`, `.confidential`, `.delete`, module `warrants` (switchable). A name merge moves the subject in every agency (entries kept for unmerge, left out of user counts), a warrant open for editing stops the merge without being named, and a name with an active warrant in any agency of the jurisdiction cannot be deleted. Events carry ids and changed field names only. The name section (`GetWarrantsForNameQuery`) and the name-list marker (`GetActiveWarrantsForNamesQuery`) follow merges.

#### `ReleaseRequest` and `VictimPseudonym` (roadmap 1.19)
- A public information request (`ReleaseRequest`, agency-owned, numbered `R-yyyy-nnnnnn` per agency and year through the shared `AgencyNumbers` sequence): the requester (personal information, omitted from the audit criteria and never in an event), when it arrived (`ReceivedAtUtc`, and `ReceivedOn`: that instant's date in the agency's zone, or for a mailed request whose receipt date is unknown the date deemed from its postmark), what was asked for, the incidents it names, its status (`Open`, `AwaitingClarification`, `RulingRequested`, `Closed` with a disposition), and dated entries for each statutory step the clerk took. Specification: `Documents/specs/1.19-records-release.md`.
- **Dates are stored, and only ever move earlier.** `ReleaseDeadlinePolicy` works them out from `StateProfile` (Texas: the 10th business day, Gov't Code 552.301(b); the production date, 552.221(d), from the earliest possible receipt; the 15th once a ruling is requested; the mail and clarification rules) on the agency's `PublicRecordsCalendar` (weekends, the state's statutory holidays, and the settings for observed optional holidays, weekend holidays observed on a weekday and designated nonbusiness days, at most 10 a year in Texas). A read takes the earlier of the stored date and today's recomputation, so a later calendar change never moves a deadline later. Outside Texas no law is on file: no statutory date, only the agency's target or a date the clerk sets.
- `VictimPseudonym` (agency-owned) records the pseudonym a victim chose for a person on an incident (CCP ch. 58), with the duties its basis brings (notifying the prosecutor, copies of the form); it holds nothing of the true identity. Release copies (PR 3), prints and exports (PR 6) substitute it; internal screens show it beside the true name and hide nothing (spec D26, whose follow-up is the internal substitution).
- Permissions `release.read`, `.write`, `.prepare`, `.issue` in the switchable module `release`, and `records.pseudonym` (core). Preparing and issuing are restricted access (`RolePermissions.RestrictedAccess`) and held by Records by default. Requests and pseudonyms carry the content `version` (#278); the queue (`GetReleaseRequestsQuery`) and every read filter with `WhereVisibleTo` (`RecordAccess.CanReadRelease`).

#### `CourtOrder` (roadmap 1.20 and 3.3)
- A court order the agency received about its records (`CourtOrder`, agency-owned, numbered `CO-yyyy-nnnnnn` per agency and year through `AgencyNumbers`): an expunction, an order of nondisclosure, a sealing order, or a petition notice that came before one. It holds the order as received (the court, the cause number, the subject's name and date of birth as the order states them; never the driver licence or social security number), the matters the order lists, the records a person matched to it (scope lines, each with a disposition) and where the work stands. Specification: `Documents/specs/3.3-sealing-and-expunction.md`. **Built so far: the register only. No request changes a record yet**; carrying an order out is a later slice.
- **Kinds come from `StateProfile`** (`CourtOrderKinds`): each has an effect (`Remove`, `ReIdentify`, `Restrict` or `Seal`; a fifth, `Inspect`, comes with sealing in a later slice), the law it rests on and its date rule. Texas has its statutes' kinds (CCP ch. 55A; Gov't Code ch. 411 subch. E-1; Family Code ch. 58 subch. C-1); every state has generic kinds that cite no statute, and an agency outside Texas is offered only those. The date is the law's where the law gives a count (30 business days counted Monday to Friday for a Texas nondisclosure, the 61st day for a Texas juvenile sealing) and otherwise the agency's target (`CourtOrderTargetDays`), labelled "Agency target", never a deadline. A statutory date can be brought forward on one order, never moved back.
- **Two people.** The clerk declares the scope complete and a second person confirms the version they read (`CourtOrderConfirmation`, default `AnotherUser`; changing that setting, by set, reset, delete or import, takes `court-order.confirm` as well as `admin.config`, which no default role holds together); a change to the scope opens it again and voids the confirmation, and so does a correction to what the order says (the person, the court and cause, a matter), so nobody confirms alone a scope that was judged against another order; the day the order became final does not. The second person must be able to open every record in the scope. Closing an order without an effect (`NoRecords`, `CannotIdentify`, `Withdrawn`) is proposed by one person and confirmed by another, who names the outcome and the version of the order they read, because "no records" is the one answer that makes an order vanish with nothing done. A hold (an appeal, a litigation hold, the adviser's review) stops the scope's confirmation; it does not stop a close, which ends the hold.
- **The register is closed.** `court-order.read`, `.write`, `.confirm` and `.carry-out` are a core module (`court-orders`, not switchable) and all four are restricted access: the Records role holds them by default and the administrator does not. Every read filters with `WhereVisibleTo` (`RecordAccess.CanReadCourtOrders`); a scope line may name only a record its writer can read (the type's read, the agency, 1.3's restrictions), soft-deleted records included (`WhereReadableDeletedOrNot`: carrying out a court order is a duty that outlives a deletion), and the register's read does not open those records: the order page shows a scope line only to a reader who could have put its record there, and counts the rest; such a reader cannot change or take out the line, nor confirm the scope or a close. The module's events carry the order's id, number and statuses only (no date: one counted by the kind's rule would say which kind it is), and its requests omit the subject, the court, the cause number, typed notes and the records they name from the audit criteria, so the outbox and the audit trail never learn who an order protects or which record it reaches.
- **`CourtOrderStoreCatalog`** classifies every table of the records database by how a court order reaches it (a subject record, part of one, a link, a read model, a log, a copy that was sent, an index entry, a detail that records the report it was learned from, another record that can name the person) and names the free-text columns a person must review. `CourtOrderStoreCatalogTests` fails when a table of the model is not classified, so **a track that adds a table adds its row there**.

#### `ReleaseCopy` (roadmap 1.19)
- A public copy of one incident under one request (`ReleaseCopy`, agency-owned, numbered within its request), built from an allow-list: `IncidentReleaseBuilder` reads each element through the queries the 1.7 incident print uses, with the preparer's permissions, so a copy never holds more than its preparer can read; a section they cannot read is one `Unreadable` element that blocks issue. Labels are the catalog's ("Person 2", "Narrative 1"), never record text.
- The protections are read to decide (`ReleaseProtections`, `ReadToDecide`), whatever the preparer can read: a juvenile in an offender role, arrested or cited refuses the copy (`release.juvenile`); a child in another role, or a victim with a pseudonym, has their identifying elements withheld (the pseudonym replaces the name); an unknown age or a location on a report with a protected person needs the clerk's confirmation. Free text needs the clerk's review, and `ReleaseSpanFinder` withholds the protected persons' names, phones and addresses and the recorded identifiers whatever the clerk decides.
- Issuing (`IssueReleaseCopyCommand`, `release.issue`) rebuilds the elements with the issuer's permissions and refuses anything undecided, unreadable to them, changed or newly protected; by default the issuer is not a preparer (`ReleaseIssueSeparation`). The PDF is drawn inside the command (`IReleaseCopyRenderer`, the 1.7 report document with a public header that names the agency, not a staff member) and stored as issued (`ReleaseCopyFile`, with its SHA-256), with the output log row (`RecordOutput.Release`) and the request's entry in one save. A withheld value never reaches the renderer.
- Decisions keep a fingerprint of included content only; an element whose content or protection changed since it was decided is decided again. An element the law withholds, or one the preparer cannot read, has no value in a DTO; free text comes back as the preparer can already read it, for review, with the spans the copy will withhold marked. The copy is never the record: preparing it reads the incident and changes nothing.

#### `Charge`
- Reference-data aggregate used by incidents, arrests, and citations through explicit link records.
- Tracks charge catalog fields such as `OffenseName`, `UcrCode`, `ChargeLevel`, `IsCitationEligible`, and activation state.
- Charges are intentionally queried directly from the write model today; there is no dedicated `ChargeReadModel`.
- This is a deliberate trade-off because charges currently behave more like shared catalog/master data than workflow-heavy record aggregates.

#### `Case`
- The investigative file opened on one incident (unique `IncidentId`): primary investigator, unit, status, disposition, and append-only assignment and status history (owned tables `CaseAssignments`, `CaseStatusChanges`).
- Own lifecycle `CaseStatus` (`Unassigned → Active ⇄ Pending lab/warrant/prosecution → Suspended / Closed`, reopen back to Active or Unassigned), deliberately not the report's `RecordStatus`.
- Inherits `AggregateRoot` (not `LockableAggregateRoot`): assignment and status changes are single-step commands guarded by `RowVersion`, so a supervisor never waits on an edit lock.
- Agency-owned (`IAgencyOwned`), so the Agency query filter applies. Created by `CaseFactory.Open`; `OpenIncidentHandler` opens it in the same save as the incident, according to the agency's `CaseIntakeMode` setting (`Queue`, `ReportingOfficer`, `Manual`).
- Disposition is the agency's record, not a NIBRS clearance, except "Cleared by exceptional means": closing with it (directly or by approving the request, which carries the DE 4 reason and DE 5 date) clears the incident exceptionally in the same save, and needs `incident.clear`. See `.claude/skills/investigations-case-management`.

#### `CaseActivity`
- One activity-log entry on a case (type from the `CaseActivityType` picklist, when it was done, who did it, a short summary, an optional link to a supplement narrative on the incident). Created by `Case.LogActivity`, which checks the case's state without changing the case.
- Its own table (`CaseActivities`) and `RowVersion`, not an owned collection: logging never touches the `Cases` row, so two people logging on one case, or a log entry racing a reassignment, never conflict.
- Append-only: a mistaken entry is struck (who, when, why) and stays visible. Events carry ids and the type code, never the summary text.
- "Last activity" on `CaseReadModel` is the latest non-struck entry or supplement written on the incident since the case opened (`CaseActivityClock`, shared by the projection and the rebuild). Cases with nothing logged, written or assigned for the agency's `CaseStalledAfterDays` (default 30) form the "No recent activity" queue.

#### `CaseTask`
- Work still to be done on a case: type (the `CaseActivityType` picklist), short instructions, an assignee (anyone who can hold cases, not only the primary investigator) and a due date (`DateOnly`, the agency's calendar; overdue from the day after). Status Open, Done or Cancelled.
- Created by `Case.AssignTask` (not on a suspended or closed case) and stored like `CaseActivity`: its own table (`CaseTasks`) and `RowVersion`, so it never touches the `Cases` row. `Case.CompleteTask` logs the activity-log entry of the task's type and points the task at it; a task that is no longer needed is cancelled with a reason and stays visible.
- `Case.Suspend` and `Case.Close` take the count of open tasks and refuse while any remain. Reassigning a case moves the previous investigator's open tasks to the new one, keeping their due dates.
- `CaseReadModel` carries `OpenTaskCount`, `NextTaskDueOn` and `LastSupplementAtUtc`. The "Overdue" queue holds open cases with a task past due, or active cases whose progress supplement is past due under the agency's `CaseSupplementIntervalDays` (default 30, 0 for off; pending statuses stop the clock). Dates are compared in the agency's time zone (`CaseClock`).
- Events carry ids, the type code and due dates, never the instructions.

#### `CaseSolvabilityAssessment` and screening
- Solvability factors are a fixed list of ten codes (`SolvabilityFactors`: witness, suspect named, located, described, identifiable, suspect vehicle, traceable property, method of operation, physical evidence, limited opportunity). An assessment records which are present; the rest are "no".
- Created by `Case.AssessSolvability` (not on a closed case) and stored like `CaseActivity`: its own append-only table (`CaseSolvabilityAssessments`), so the latest row is the current answer and earlier rows show who answered what. The reporting officer (the incident's `CreatedBy`), the primary investigator or a supervisor may record it. The event carries the factor codes only.
- Screening is on the `Case` row (`ScreeningDecision`, `ScreeningDeclineReason`, `ScreenedAtUtc`, `ScreenedByUserId`). `Case.AwaitingScreening` is unassigned, never assigned and not screened. `Case.ScreenIn` accepts the case (optionally routing it to a unit; the command can assign an investigator in the same save); `Case.ScreenOut` records a coded reason (`CaseScreening.DeclineReasons`) and closes the case with the disposition "Closed at intake", which `Case.Close` no longer accepts. A screened-out case that is reopened comes back to be screened. Assigning straight from intake skips screening, so small agencies never see the step.
- The "To screen" queue (`CaseQueue.Screening`) sorts felonies first (the incident's most serious linked charge), then the solvability score, then age. The score is a count of factors present, or a weighted sum from the agency's `CaseSolvabilityWeights`; `CaseSolvabilityThreshold` marks cases under it. The score never decides a case.

#### Suspension and closure approval

- `CaseClosureRequest` rows are owned by `Case` (`CaseClosureRequests` table, like assignments and status changes): kind (`Suspend` or `Close`), the disposition and explanation asked for, who asked and when, and the outcome (`Pending`, `Approved`, `Returned`, `Withdrawn`) with who decided, when and their note. At most one is pending.
- The investigator asks (`Case.RequestSuspension`, `Case.RequestClosure`, which apply the same rules as suspending and closing); a supervisor approves (`Case.ApproveClosureRequest`, which re-checks the rules and suspends or closes as the approver) or returns it with a required note (`Case.ReturnClosureRequest`); the requester or investigator can withdraw. Reassigning, returning to the queue or reopening withdraws a pending request.
- `Case.Suspend` and `Case.Close` are the one-step form: whoever runs them is the approver, and the request is recorded already approved. They refuse the case's own primary investigator (`case.approve.own-case`), and an approval refuses whoever asked, unless the agency's `CaseClosureApproval` is `SelfApproval` (small agencies). A supervisor not working the case suspends or closes in one step.
- Events `CaseClosureRequested` and `CaseClosureRequestDecided` carry ids and codes; reasons and notes stay in the table. `CaseReadModel` carries the pending request (kind, disposition, who, when) and when the latest one was returned, for the "Awaiting approval" queue (`CaseQueue.Approvals`) and the "Returned" badge.

### Association Aggregates

- `IncidentArrestLink` models the association between an `Incident` and an `Arrest`.
- `IncidentCitationLink` models the association between an `Incident` and a `Citation`.
- These links represent cross-aggregate relationships, not child ownership inside the `Incident` aggregate boundary.
- Each link's `ReportAsArrestee` (NIBRS, roadmap 1.2; true by default) says whether the arrest or citation is reported as the incident's arrestee, which clears it. Changing it follows the arrest's or citation's edit rules.

### Primitive Base Classes (`Common/Primitives/`)

| Class | Responsibility |
|---|---|
| `Entity` | `Id` (Guid), equality by identity |
| `AggregateRoot` | Domain event list, `ClearDomainEvents`, `Version`, `IsDeleted`, `RowVersion` (optimistic concurrency), soft-delete/restore hooks |
| `StatefulAggregateRoot<T>` | `Status` (RecordStatus enum), `ChangeStatus` which validates via `ILifecyclePolicy` and raises `LifecycleStatusChangedDomainEvent` |
| `LockableAggregateRoot<T>` | `LockedByUserId`, `LockedAtUtc`, `IsLocked`, `AcquireLock` / `ReleaseLock` raising `LockAcquiredDomainEvent` / `LockReleasedDomainEvent`. Uses injected `IAuthorizationPolicy`, `ILockExpirationStrategy`, `IClock` |

### Domain Events (`DomainEvents/`)

Events are plain records that implement `IDomainEvent`. Base class `DomainEvent` carries `EventId`, `OccurredOnUtc`, `AggregateId`, and `AggregateVersion` (set automatically by `AggregateRoot.AddDomainEvent`).

**Incident events** (among others): `IncidentCreatedDomainEvent`, `IncidentDetailsUpdatedDomainEvent`, `IncidentReopenedDomainEvent`, `IncidentVoidedDomainEvent`, `IncidentSoftDeletedDomainEvent`, `IncidentRestoredDomainEvent`

**Arrest events** (among others): `ArrestCreatedDomainEvent`, `ArrestDetailsUpdatedDomainEvent`, `ArrestSoftDeletedDomainEvent`, `ArrestRestoredDomainEvent`

**Citation events** (among others): `CitationCreatedDomainEvent`, `CitationDetailsUpdatedDomainEvent`, `CitationIssuedDomainEvent`, `CitationSoftDeletedDomainEvent`, `CitationRestoredDomainEvent`

**Charge events** (among others): `ChargeCreatedDomainEvent`, `ChargeUpdatedDomainEvent`, `ChargeActivatedDomainEvent`, `ChargeDeactivatedDomainEvent`, `ChargeDeletedDomainEvent`

**Generic events (any aggregate):**
- `LifecycleStatusChangedDomainEvent<T>` — raised on any status transition
- `LockAcquiredDomainEvent<T>` — raised when a lock is acquired
- `LockReleasedDomainEvent<T>` — raised when a lock is released
- `LockOverriddenDomainEvent<T>` — raised when a lock is taken over from another user

Name, location, narrative, case, picklist, involvement, mugshot and agency-setting events live in the same folder.

### Policies (`Common/Policies/`)

Policies are pure domain objects injected into aggregates (no infrastructure dependencies).

| Interface | Responsibility |
|---|---|
| `ILifecyclePolicy<T>` | `ValidateTransition` — enforces valid state transitions and delegates to close policy when needed |
| `IClosePolicy<T>` | Validates whether an aggregate can move to `Closed` status |
| `IAuthorizationPolicy<T>` | `EnsureCanAcquireLock`, `EnsureCanReleaseLock`, `EnsureCanModify` |
| `ILockExpirationStrategy<T>` | `IsLockActive` — determines if a lock is still valid given a timeout |

Concrete close policies:
- `IncidentClosePolicy` — delegates to `IJurisdictionRulesService` to check if arrests/citations must be closed/finalized first
- `ArrestClosePolicy` — checks `IsFinalized` if required by jurisdiction rules
- `CitationClosePolicy` — checks `IsIssued` if required by jurisdiction rules
- `CompositeClosePolicy<T>` — chains multiple policies with AND semantics

### Specifications (`Common/Specifications/`)

A composable Specification pattern for domain invariant expressions.

```csharp
var spec = new AllArrestsFinalizedSpecification()
    .And(new AllCitationsIssuedSpecification());
```

Implementations: `AllArrestsClosedSpecification`, `AllArrestsFinalizedSpecification`, `AllCitationsIssuedSpecification`, `ArrestDateNotFutureSpecification`, `ArrestFinalizedSpecification`, `NameProvidedSpecification`, `CitationIssuedSpecification`, `IssueDateNotFutureSpecification`.

### Domain Invariants (`DomainInvariants/`)

Invariants wrap specifications and provide structured `DomainInvariantResult` objects with error codes. `CompositeDomainInvariant` chains multiple invariants. Used by `IncidentCloseDomainService`.

### Domain Services (`Services/`)

`IncidentCloseDomainService` — coordinates incident closure across linked aggregates: loads related arrests/citations through repositories, runs invariants, delegates to `ILifecyclePolicy`, and handles force-close logic.

### Factories (`Factories/`)

`IncidentFactory`, `ArrestFactory` and `CaseFactory` wrap aggregate constructors. The `internal` constructor access ensures aggregates can only be created through factories or from within the domain assembly.

### Value Objects (`ValueObjects/`)

`RecordNumber` — typed wrapper around a formatted record number string.  
`Address` — street/city/state/zip with equality by value.

---

## Project: `Modules.Records.Application`

The use-case layer. Depends only on `Modules.Records.Domain`. Implements CQRS via **MediatR**.

### Commands and Queries

Each feature folder (Arrests, Citations, Incidents, and others such as Cases, Names, Locations and Narratives) contains:

```
Commands/
  CreateArrest/
    CreateArrestCommand.cs       — IRequest<Guid>
    CreateArrestHandler.cs       — IRequestHandler<CreateArrestCommand, Guid>
    CreateArrestValidator.cs     — AbstractValidator<CreateArrestCommand>
Queries/
  GetArrestById/
    GetArrestByIdQuery.cs        — IRequest<ArrestDto?>
    GetArrestByIdHandler.cs
```

**Arrest commands:** `CreateArrest`, `OpenArrest`, `CloseArrest`, `FinalizeArrest`, `ArchiveArrest`, `UpdateArrestDetails`, `SaveArrestPage`, `LinkArrestToIncident`, `UnlinkArrestFromIncident`, `SoftDeleteArrest`, `RestoreArrest`, and the lock commands `AcquireArrestLock`, `RenewArrestLock`, `ReleaseArrestLock`, `TakeOverArrestLock`

**Incident commands:** `CreateIncident`, `OpenIncident`, `CloseIncident`, `ArchiveIncident`, `ReopenIncident`, `VoidIncident`, `UpdateIncidentDetails`, `SaveIncidentPage`, `SoftDeleteIncident`, `RestoreIncident`, and the lock commands `AcquireIncidentLock`, `RenewIncidentLock`, `ReleaseIncidentLock`, `TakeOverIncidentLock`

**Citation commands:** `CreateCitation`, `IssueCitation`, `UpdateCitationDetails`, `SaveCitationPage`, `LinkCitationToIncident`, `UnlinkCitationFromIncident`, `SoftDeleteCitation`, `RestoreCitation`, and the lock commands `AcquireCitationLock`, `RenewCitationLock`, `ReleaseCitationLock`, `TakeOverCitationLock`

### Projection Handlers (Domain Event → Read Model)

`ArrestProjectionHandler`, `IncidentProjectionHandler`, `CitationProjectionHandler` (and those of names, locations and narratives) implement `INotificationHandler<T>` for their respective domain events and maintain the read model tables.

The record read models (names, incidents, arrests, citations, locations, narratives) **follow the record, not the event**. Every handler of a record type's events (its details, lifecycle, delete and restore, review, lock acquired, released and taken over, owning unit, name link and mugshot preview events, and the incident's arrest and citation link events) calls that type's one `XReadModelSync.SyncAsync(db, recordId)` (`IncidentReadModelSync`, `NameReadModelSync`, …, beside the handlers). It uses the event only to find the record, reads the record as it stands (a soft-deleted one included, the jurisdiction filter kept), and writes the whole row from it through `XReadModel.From`/`Refresh`, the mapping `RebuildReadModelsHandler` uses too for the types it rebuilds (names, arrests, citations and incidents; it does not rebuild locations or narratives): it adds the row if missing, rewrites every column if present, and for a deleted record removes the row (names, arrests, citations, locations, narratives) or flags it `IsDeleted` (incidents). An incident's `ArrestCount` and `CitationCount` are its link rows counted (and counted again in the sync's second look, `IncidentRowRevision`, because a link moves neither of the incident's versions: of two links committed at once, the slower sync would otherwise leave the lower count), and a name's or an arrest's `PrimaryMugshotUrl` comes from its mugshot links (`MugshotPreviews`; read again in the second look for the same reason, `PhotoOwnerRevision`). So a late, repeated or out-of-order delivery by the outbox cannot put older content back, bring back a deleted record or remove a restored one, and a rebuild writes what the projections wrote. The projections keep running during a rebuild, so a projection can add a row again after the rebuild cleared it. The rebuild keeps such a row (or that name's match keys, a set written whole): it was written after the clear, by a sync that looked again after writing, so it is at least as new as what the rebuild read. A name's keys are the one thing two writers can both add without colliding (a renamed name's keys share no surname form with the older ones), so as its last step the rebuild writes again, from the name as it stands, the keys of every name saved since it read them, and runs that again for a name that was saved during every attempt (it has no event the outbox could deliver later). A name still being saved after that fails the rebuild, once the other names are settled; and when any keys were written again the rebuild asks for the full duplicate scan a second time (`NameDuplicateScanRequests.RequestFullScanNowAsync`), since a scan that finished meanwhile read the keys just replaced. And the rebuild doesn't fail on such a row and leave the types after it empty (`RebuildReadModelsHandler.AddRebuiltRowsAsync`). A delete leaves no row to keep, so after adding the names, arrests and citations the rebuild removes the rows of those deleted since it read them, and after adding the link and photo rows (incident–arrest, incident–citation, mugshot links, mugshots), the involvements, the property items and the vehicles, those of links removed, involvements unlinked and photos, items and vehicles deleted since. It reads the mugshots and their links again just before writing them. Cases, property items, vehicles, involvements and a name's match keys are written the same way, each by a sync beside its handler (`CaseReadModelSync`, `PropertyItemReadModelSync`, `VehicleReadModelSync`, `InvolvementReadModelSync`, `NameMatchKeyReadModelSync`) that runs the same loop. A case's row is made from more than the case (its incident, its activity log, tasks and filings, the arrests linked to its incident, the supplements on it), and most of what moves it does not move the case's own event counter, so its second look compares everything the row was made from (`CaseRowRevision`); and the case is read whatever the agency of the user whose save raised the event, so an event raised in another agency's scope projects it at once. A name's match keys are a set replaced whole, and their sync runs the loop for a set. The link rows and the photo rows follow their link or photo in the same way (`IncidentArrestLinkReadModelSync`, `IncidentCitationLinkReadModelSync`, `NarrativeLinkReadModelSync`, `MugshotLinkReadModelSync`, `MugshotReadModelSync`): an event only names the link or the photo, and the row is written from it as it stands. A link is removed from its table when it is unlinked, so its row is there while the link is and gone once it is not (a link this context cannot see but that exists is another jurisdiction's, and its row is left alone: `LinkPresence`); a merge moves a photo to another name under the same link, and the row follows the link's owner. A narrative link's row, which is what lists the narrative on its owner, is also gone while the narrative is deleted. A photo's row is gone while the photo is deleted. All of them run in the same loop (`RecordReadModelSync.RunAsync`): after the save the link or photo is read again, and if it moved (or was removed) meanwhile the sync runs again, so a slower sync cannot leave the row of a link that is gone.

The read model's lock flag is only cleared by a release or the `LockCleanupService` sweep, and it never sees renewals. So `LockExpiryBehavior` (below) re-reads the lock columns of the record for every DTO that reports a lock, and applies the viewer's agency timeout: a lock past its timeout is shown as free before the sweep runs, and pressing Modify over it succeeds (issue #127). `LockableAggregateRoot.IsLockActive(timeout)` and `LockTimeout.IsActive` hold the one expiry rule.

Charges are the intentional exception: application queries read directly from `Charges` rather than through a projected `ChargeReadModel`. Revisit that decision only if denormalized usage metrics, external synchronization hooks, or charge-query performance become a real need.

### Read Models (`ReadModels/`)

Denormalized projections optimized for UI queries. They are **not** aggregate roots — they have no domain events and do not participate in the domain model.

| Model | Notable fields |
|---|---|
| `IncidentReadModel` | Id, RecordNumber, JurisdictionId, AgencyId, Description, Status, OccurredOn, LocationId, ArrestCount, CitationCount, IsLocked, LockedByUserId |
| `ArrestReadModel` | Id, RecordNumber, AgencyId, NameId, ArrestedAt, Status, IsLocked, LockedByUserId |
| `CitationReadModel` | Id, RecordNumber, AgencyId, DefendantNameId, Description, IssueDate, IsLocked, LockedByUserId |

Arrest and citation links to incidents are projected to `IncidentArrestLinkReadModel` and `IncidentCitationLinkReadModel`. Names, locations, narratives, cases, mugshots, involvements and audit rows have read models of their own in the same folder.

### DTOs (`DTOs/`)

`IncidentDto`, `ArrestDto`, `CitationDto` — returned from query handlers to the UI layer. Mapped directly from read models.

### Agency settings (`Configurations/Settings/`, roadmap 1.26)

Each agency setting is declared once in `SettingsCatalog`, as a `SettingDefinition`. The definition holds:

- the key (a `ConfigurationKeys` constant whose value is its name);
- the area, title and description;
- the kind (whole number, choice, list, number format and so on), with its range or allowed values;
- the default, which can depend on the agency's state (`StateProfile`);
- the rules (`Check`, plus `CheckForAgency` for rules that need the state or the agency's roles);
- the canonical stored form;
- `Resolve`, which mirrors exactly what the key's reader does with a stored value;
- whether the setting is required (`AgencyState`, `TimeZoneId`: changed, never unset), a legal basis, the permission needed to change it, and a scope (`Agency`, or `System` for values the application writes).

`SetAgencyConfigurationCommandValidator` refuses keys the catalog does not declare and runs each definition's `Check`. `SetAgencyConfigurationHandler` runs `CheckForAgency`. When the key's row was soft-deleted, the handler restores it (`AgencyConfiguration.RestoreWith`), because the unique index still holds the deleted row.

`ResetAgencySettingCommand` returns an optional setting to its default by soft-deleting the row; a required setting can't be reset. `GetAgencySettingsQuery` lists every setting by area with its default, stored value, effective value and status (`Default`, `Changed`, `SetToDefault` or `Refused`), plus any stored keys the catalog does not know.

New code reads settings through `AgencySettings` (`ReadAsync`, then `Effective(key)`), which throws for an undeclared key. The older read sites still query `AgencyConfigurations` directly. `SettingsCatalogTests` keeps them honest:

- every key is declared;
- no production code names a key by a string literal;
- every default is valid in every state;
- each reader returns what `Resolve` says.

**Export and import** (`Configurations/Transfer/`):

- `ExportAgencyConfigurationQuery` writes an `AgencyConfigurationDocument` (format `authority-records.agency-configuration`, version 1). It holds every stored `Agency`-scope setting the rules accept, and the required ones always, at their effective value. It never holds ids, users, records, `System` or jurisdiction settings, or secrets.
- `PreviewAgencyConfigurationImportQuery` compares a document with the caller's agency, row by row (`Add`, `Change`, `Unchanged`, `ResetToDefault`, `Skipped` or `Refused`), and returns a `BaseFingerprint` of the agency's stored settings. A setting the file leaves out means its default. The file's state and time zone are taken only with `ChangeStateAndTimeZone`, and every value is checked against the state the agency will be in.
- `ImportAgencyConfigurationCommand` recomputes that plan (`ConfigurationImportPlan`, so the preview and the import run the same rules). It refuses with `configuration-changed` when the fingerprint moved, and with the reasons when any row is refused. Otherwise it applies every row in one `SaveChanges`, audited per setting through the usual domain events.
- The document's `source` never chooses the target: it is always the caller's agency.
- **Picklists and roles** (`ConfigurationImportPlan.Sections.cs`): with `admin.picklists`, the file carries every agency picklist with its items (official code tables, `OfficialPicklists`, marked and never imported); with `admin.roles`, the customised roles. Items are matched by value without regard to case; an item the file leaves out is switched off, never deleted. A role follows the Roles page's rules, and an import never grants a permission the importer lacks (a reset to defaults included). Roles are planned first, so `LockTakeoverRoles` is checked against the roles the agency will have. `ConfigurationTarget` reads everything compared and hashes it, with the request, into the fingerprint.

**New-agency setup** (`Configurations/Setup/`, roadmap 1.26 PR 5):

- `jurisdiction.agency-setup` (`Permissions.AgencySetUp`) is a jurisdiction-level permission, like `super.*`: no agency role can hold it. `RolePermissions.IsGrantedInJurisdiction` gives it to the Admin role of a user with no home agency (their `agency` claim is empty: a jurisdiction admin, which only a Super user can make, on `Pages/Super/JurisdictionAdmins.razor`), whatever agency they are working in, and never to a Super user. Only a Super user manages such a user on the Users page (`UserRoleAssignmentRule.ManagedBySuperOnly`, the Permissions track's #300). Every check with a principal goes through `IAgencyRolePermissions.IsGrantedToUser(agency, homeAgency, user, ...)`; an agency's own Admin keeps `admin.agencies` (rename, delete) but cannot set one up.
- `GetAgencySetupDefaultsQuery` lists what setup asks for (state, time zone, clock, the three number formats) with each default from the catalog, the state defaulting to the jurisdiction's.
- `SetUpAgencyCommand` checks every value through the catalog against the chosen state (`AgencyDefaults.Check`) and refuses a code another agency of the jurisdiction uses. It writes the defaults in `app.db` first, under a new id (`AgencyDefaults.ApplyAsync`), then creates the agency, active, with the caller as a member, through `IAgencyDirectory` (`Shared.Infrastructure/Identity/AgencyDirectory`, over `AuthDbContext`). A failure part way leaves no agency, never one without defaults.
- `ApplyAgencyDefaultsCommand(agencyId)` applies the defaults an existing agency of the caller's jurisdiction is missing (another jurisdiction's is not found), and only what it already runs on: a missing state or time zone at its default, never a chosen one, so it never changes how an agency behaves. `AgencyDefaults` writes only missing rows: the required settings and, for a new agency, a chosen value that differs from its default (a soft-deleted setting counts as present), and the default items of every non-official picklist with no items yet. It stores no roles and loads no charges, and raises `AgencySetUpDomainEvent` on the state row, listing what it wrote.
- The settings, picklists and roles (`IAgencyAudited`) file their audit rows under their own agency, not the actor's (`AppDbContext.ResolveAuditAgencyId`), so an agency set up by a jurisdiction admin has its own trail from the first row.
- `DemoSeeder` applies the defaults to each other active agency of the demo jurisdiction with no state stored, so an agency set up on the demo survives the nightly reset of `app.db`.
- The Agencies page (`Pages/Admin/Agencies.razor`) sets agencies up through `IAgencySetupService`; `/api/v1/agencies` serves the same requests.

### Pipeline Behaviors (`Common/Behaviors/`)

`AddApplication()` registers five open behaviors, outermost first: `AuditBehavior` (every request audited, refusals included; see Audit Trail), `AuthorizationBehavior` (the permission check, see Authorization), `DemoRateLimitBehavior` (demo abuse limits), `ValidationBehavior` and `LockExpiryBehavior`.

`ValidationBehavior<TRequest, TResponse>` — MediatR open pipeline behavior. Collects all registered `IValidator<TRequest>` implementations and throws `ValidationException` if any fail. Registered globally via `cfg.AddOpenBehavior(typeof(ValidationBehavior<,>))`.

`LockExpiryBehavior<TRequest, TResponse>` — innermost behavior. For queries returning an incident, arrest, citation, name, location or narrative DTO (or a list of them), reports the lock as it stands now, so an expired lock reads as not held (`Common/Locks/RecordLockStateResolver`).

### Assembly Registration (`AssemblyReference.cs`)

`AddApplication()` extension method registers:
- MediatR with handler scanning from this assembly
- the five open pipeline behaviors above
- FluentValidation validators from this assembly

---

## Project: `Shared.Infrastructure`

Cross-cutting infrastructure. Depends on both domain and application layers.

### Persistence (`Persistence/`)

#### `AppDbContext`

Central EF Core `DbContext` for all domain entities and read models. Key design decisions:

- **Registered as `Transient`** — each MediatR handler receives its own `DbContext` instance, preventing interactive server circuit concurrency conflicts between simultaneous user actions. This intentionally differs from the usual ASP.NET Core scoped `DbContext` default.
- **A service that lives as long as a circuit takes a context per call** from `IApplicationDbContextFactory` (`await using var lease = factory.Create()`) rather than holding an injected one: an injected context lives as long as the service, and two calls the circuit makes at once would share it. SQLite hid this, because its async calls finish synchronously; on PostgreSQL the second call throws (roadmap 1.6D). `JurisdictionConfigurationRepository`, `EfArrestRepository`, `EfCitationRepository` and `JurisdictionRulesService` work this way. The accounts context (`AuthDbContext`, scoped too) the same way: the services the handlers read users and agencies through (`UserLookupService`, `UserDirectory`, `AgencyNameLookup`, `CaseAssigneeDirectory`, `DemoAccountDirectory`) take one per call from `AccountsContextLease`, never the scope's `UserManager`, whose store holds the scope's context. So do the administration services (`UserManagementService`, `AgencyManagementService`, `JurisdictionManagementService`): each call takes one lease, whose `Users` is a user manager on the lease's context, so a user's stamp, roles and agencies are written on one context, in the method's order (separate saves, as before). `Users` is raw Identity with none of the administration rules: another user's account changes only through `IUserManagementService`. A validator that reads the database takes a context per validation from `IApplicationDbContextFactory`, since validators are scoped. `ScopedContextHolderTests` fails the build when a registered service holds the scope's accounts context or `UserManager` (any lifetime), when a scoped one holds a records context (directly or through a transient it keeps), or when a component injects either; its allow-list names the sign-in pieces that run one request at a time, with the reason.
- **`SaveChangesAsync` override** implements the outbox pattern:
  1. `UpdateRowVersions()` — stamps `RowVersion` on all modified entities with that property
  2. `AssignSqliteRecordNumbers()` — assigns record numbers under SQLite
  3. Collects `DomainEvents` from all tracked `AggregateRoot` entities in `Added/Modified/Deleted` state
  4. Writes each event as an `OutboxMessage` row and as an audit row (`AuditLogReadModel`, see Audit Trail)
     - Also writes one `OutboxMessage` row, with no audit row, for each name, incident, arrest, citation, location or narrative the save gives a new content version: a `RecordContentChangedDomainEvent<T>` notice for the record's read model, not an event of the aggregate (see "Record versions")
  5. Calls `base.SaveChangesAsync` — commits entity changes, outbox messages and audit rows atomically
  6. Clears domain events from entities
  7. Calls `_domainEventDispatcher.DispatchAsync` — synchronous in-process dispatch for immediate projection consistency, one event at a time, with a token of its own, cancelled after `ApplicationMaintenanceOptions.ImmediateDispatchTimeout` (30 s per event), and never the caller's: the transaction has committed, so a caller that gives up now (a browser aborting its fetch, a proxy timeout) must not leave the read models behind the write. The dispatch still awaits its handlers: a handler ends early only where it observes that token (between database commands; on SQLite a command waiting on a locked database ends at the provider's command timeout), and a handler's own save starts a dispatch with a timeout of its own. When an event fails (a handler error, or its timeout), the failure is logged and that event and the ones after it are left to the outbox rather than dispatched out of order, since a later event's handler may read what the failed one should have written (see "Outbox + Synchronous Dual Dispatch")
  8. Marks the outbox rows of the events it delivered as processed (`MarkDeliveredAsync`): one statement, on rows the outbox processor has not claimed, and never a failure of the save. The event the dispatch failed on and those after it, and an event one of whose handlers called `DomainEventDelivery.LeaveToOutbox()`, keep their rows unprocessed for the processor, and so does an event delivered in another jurisdiction's scope than its row names, and every event of a save made inside a transaction its caller opened (not committed yet, so its handlers could not see it) (see "Outbox + Synchronous Dual Dispatch")

- **Every `DateTime` property has a kind, decided by its name** (`DateTimeKindConvention`, called from `OnModelCreating` of both contexts on every provider). A name ending in `Utc`, or one of `CreatedAt`, `ModifiedAt`, `OccurredOn` and `IncidentOccurredOn`, is a UTC instant and is read back as `DateTimeKind.Utc`. A name in the convention's `LocalNames` (agency wall-clock times such as `ArrestedAt`, and calendar dates such as `DateOfBirth`) is read back as `Unspecified`. Any other name stops the model from building, so a new timestamp has to be put in one group. PostgreSQL stores the two in different column types and refuses the wrong kind.
- **Provider differences live in two methods.** The entity configurations are written for SQL Server. `ApplySqliteOverrides` restates what SQLite needs (application-assigned record numbers, no filtered `IncidentNum` index, `RowVersion` as a plain concurrency token), and `ApplyPostgresOverrides` what PostgreSQL needs (identity start values copied from the SQL Server seeds, index filters in PostgreSQL syntax from `PostgresIndexFilters`, the same `RowVersion` treatment as SQLite). PostgreSQL (`DefaultDatabaseProvider=Postgres`) is what the image runs since the cutover (1.6D PR 6) and is tested in CI on a real server: `PostgresDatabaseStartup`, called from `Program.cs`, waits for the server, then migrates both databases with the PostgreSQL migration sets (the only sets). SQLite, for the tests, builds its schema from the model (`EnsureCreated`); see `Documents/specs/1.6D-postgresql.md`.

- **Global query filters** applied automatically to all `AggregateRoot`-derived entities:
  - Soft delete: `WHERE IsDeleted = false`
  - Multi-tenancy: `WHERE JurisdictionId = @CurrentTenantId` (agency-owned aggregates, `IAgencyOwned`, are also filtered by agency)

#### `AuthDbContext`

Separate EF Core context for ASP.NET Core Identity tables (`ApplicationUser`, roles, claims). Registered as the default Scoped lifetime.

#### EF Core Configurations (`Persistence/Configurations/`)

Fluent API configurations for all entities. Notable:
- `OutboxMessageConfiguration` — maps `RowVersion` as a concurrency token
- `ArrestReadModelConfiguration` / `IncidentReadModelConfiguration` / `CitationReadModelConfiguration` — map read models to their dedicated tables

### Outbox Pattern (`Outbox/`)

Provides **at-least-once delivery** of domain events across process restarts.

#### `OutboxMessage`
Stored record of a pending domain event. Fields: `Id`, `JurisdictionId`, `AggregateId`, `AggregateVersion`, `OccurredOnUtc`, `Type` (assembly-qualified name), `Content` (JSON), `ProcessingStartedOnUtc`, `ProcessedOnUtc`, `RetryCount`, `NextRetryOnUtc` (exponential backoff), `IsFailedPermanently`, `RowVersion`.

#### `OutboxProcessor` (Background Service)
Polls every 5 seconds by default (`OutboxPollingInterval` in `ApplicationMaintenanceOptions`). Per iteration:
1. Queries unprocessed messages ordered by `OccurredOnUtc`
2. **Claims** each message atomically by setting `ProcessingStartedOnUtc` and saving with optimistic concurrency (`RowVersion`) — concurrent processors will get a `DbUpdateConcurrencyException` and skip the message
3. Deserializes the event using `DomainEventTypeRegistry`
4. Dispatches via `IDomainEventDispatcher`
5. Marks message as processed or failed (retries back off exponentially, `2^RetryCount` seconds, until the maximum retry count)
6. Permanently failed messages are moved to `DeadLetterMessages`

#### `DomainEventTypeRegistry`
Singleton. Scans the domain assembly at startup for all `IDomainEvent` implementations and builds a dictionary keyed by assembly-qualified type name. Used by `OutboxProcessor` to deserialize messages.

#### `DeadLetterQueueWriter` / `DeadLetterMessage`
Permanently failed outbox messages are moved to `DeadLetterMessages` for inspection and manual replay.

#### `OutboxCleanupProcessor` / `OutboxCleanupService`
Background service that periodically deletes processed outbox messages older than a configurable retention period (`OutboxCleanupOptions`).

### Audit Trail (`Audit/`)

Audit rows are `AuditLogReadModel` (`Modules.Records.Application/ReadModels`), mapped to the **`AuditTrailEntries`** table by `AuditLogReadModelConfiguration`. Each row carries the event id and type, severity, record type, action type, a message, the JSON payload, the jurisdiction and agency, the acting user's id and display name, and the aggregate id and version. It is both the audit log and a read model: the admin audit queries (`GetAuditLogs`) read it directly.

Rows are written in two places, both through `AuditLogEntryFactory`:

- **`AppDbContext.SaveChangesAsync`** builds one row per domain event, in the same save and transaction as the `OutboxMessage` for that event. The row names the user executing the save (or the event's own actor), never the aggregate's `CreatedBy`/`ModifiedBy`, which are stamped later in the same save. A MediatR `INotificationHandler<IDomainEvent>` could not do this job, because MediatR dispatches by the event's concrete type (see the comment beside the audit registrations in `DependencyInjection.cs`).
- **`LockCleanupService`** writes a system row for each lock it releases on expiry (`CreateSystemLockExpired`), since that sweep raises no domain events.

Every change row added in a save, whoever built it, is stamped there with the current request's `CorrelationId`, `Source`, `ClientAddress` and `SessionId` (`AuditScope.Current`); background saves stay `Source = System`.

#### Access audit (roadmap 1.4)
Every MediatR request, from a page or from `/api/v1`, is also audited by **`AuditBehavior`**, the outermost pipeline behavior, so a request cannot opt out and a refused one is still recorded (CJIS AU-2 c). Each request declares what it is with **`[Audited(AuditKind.X)]`** (`Modules.Records.Application/Abstractions/Audit`): `View`, `Search`, `List`, `Print`, `Export`, `Change`, `Admin`, `AuditRead` or `Reference`. A view or print names its record (`Subject` and `SubjectKey`, or `IAuditSubjectSource` when the record type is in the request); a search's, list's or export's response names the records it returned (`IAuditSubjects`, or items implementing `IAuditSubject`): every record for a search or an export, up to the largest export an agency may allow, and for a list what it showed: a page, or an unpaged list (the dashboard map, a case queue) up to 5,000 records, with the row's count saying how many it showed. A refusal that shows records (a duplicate check's matches) and a change whose response shows other records (a property save's cross-references) name them too. `RequestAuditCoverageTests` fails for a request without the attribute, a view without a record, a search, list or export that cannot say what it returned, a property that looks like an identifier or a secret without `[AuditRedact]`, or a text property of a search or list with neither `[AuditRedact]` nor `[AuditKeep]`.

The behavior writes one **access row** to the same `AuditTrailEntries` table (`Category` is the kind; change rows are `Change`) with the outcome (`Succeeded`, `Denied`, `Rejected`, `NotFound`, `Conflict`, `Cancelled`, `Failed`, from `RequestExceptionClassifier`, which `ApiProblems` shares), the source, client address and session (`IAuditOrigin`, which the UI host implements as `UiAuditOrigin`), the duration, the records (the first on the row, all of them in **`AuditEntrySubjects`** when there are several) and, for searches, lists and audit reads, the request's criteria as JSON with redacted properties replaced (`AuditCriteria`). Rules:

- a successful command whose save wrote change rows writes no access row, unless its response showed other records; a failed, refused or eventless one does. Prints and exports always write theirs;
- `Reference` requests (picklists, settings, lock state and renewals, counts) are recorded only when they fail or are refused;
- a request sent from inside a handler is covered by the outer request's row;
- an identical successful view or list within 10 seconds is coalesced (`AuditReadCoalescer`), because a Blazor page load runs its queries in prerender and again in the circuit: same session or user, source and address, request, records and criteria, each redacted value compared by an in-memory keyed digest. Searches, exports, administrative reads and audit reads are never coalesced;
- the listed records are inserted set-based (`AppDbContextAuditWriter`), and on SQLite every wait of a write is bounded per attempt, because the provider ignores a token once a command has started;
- the row is written through `IAuditWriter` with a context of its own (`AppDbContextAuditWriter` over `OwnedAppDbContextFactory`; `ScopedAuditWriter` in hosts without `Shared.Infrastructure`), never the request's, built in a DI scope of the writer's own from the root, never the caller's: a Blazor circuit disposes its scope when its tab closes, possibly while a page's request still runs, and that request's row must still be written; when it cannot be written a read is refused with `AuditUnavailableException` (`/api/v1`: 503, `audit-unavailable`) and a write still returns, and either way the loss is logged as a critical (CJIS AU-5);
- a MediatR request whose caller left while it ran is `Cancelled`, not `Failed`, with `"CallerLeft": true` and the exception's type in its payload (and `ChangesCommitted` when its save had already written change rows): its Blazor circuit closed (`IAuditOrigin.CallerLeft`, which `CircuitCloseHandler` sets before Blazor disposes the circuit's scope and the contexts the request reads through, so it fails with a disposed object or a connection closed under its reader). A refusal keeps its outcome, so closing the tab never hides a `Denied`. The rule looks at whether the circuit closed, not at what was thrown, so a failure with another cause in that window (a save the database refused) is `Cancelled` too, its `Error` still naming it. A cancelled token alone changes nothing: what it cancels throws `OperationCanceledException`, which is `Cancelled` anyway;
- an agency user's row carries their active agency; a caller with no agency (Super, background work) gets neither agency nor jurisdiction, so the row is never shown to agency administrators as jurisdiction-wide.

Sign-ins are `Authentication` rows, written outside MediatR by `AuditingSignInManager` (the registered `SignInManager<ApplicationUser>`, `Shared.Infrastructure/Identity/`) through `SignInAuditRecorder` (CJIS AU-2 c (1)):
- each Identity path (the sign-in, second-factor and demo pages, `/api/v1/auth`) reaches the same overridden methods, so each outcome is recorded once: a refused password, lockout or deactivated account (`CheckPasswordSignInAsync`), a user name no account has (`PasswordSignInAsync(string)`, and the API endpoint itself; the name is kept to 64 characters, with no agency), a password that needs a second factor, a refused second factor, each session issued (`SignInWithClaimsAsync`), each sign-out, and a sign-out forced by the security-stamp check (`SessionRevoked`, marked by `ActiveUserSecurityStampValidator`). The API's refusal of an account with no second factor where one is required is recorded by the endpoint;
- each new session gets a random 128-bit `sid` claim (`AuditClaims.SessionId`). The same user's cookie issued again (a second factor enrolled or reset) keeps it, and so does a security-stamp re-check (`OnRefreshingPrincipal`), so every row of a session, its sign-in and sign-out included, carries the same `SessionId`;
- a session is issued only after its row is written: if it cannot be, the sign-in is refused with `AuditUnavailableException`. Any other sign-in row that cannot be written is logged, and the attempt goes on as it would have;
- a row takes the account's agency and jurisdiction; a Super account and an unknown user name get neither. A name no account has is kept only as a keyed token and its e-mail domain, since it is often a password typed in the wrong box. A revoked session is recorded once, not on every request its stale cookie makes.

Criteria are safe by construction (`AuditCriteria`): a nested value of a type defined outside the Application assembly is written as "not recorded", never walked, and a value whose name looks like an identifier, a phone number, an e-mail address, a street address or a date of birth (`AuditIdentifierNames`) is masked even without `[AuditRedact]`. `RequestAuditCoverageTests` still requires the attribute on each such property, and fills every string of every request at any depth with a marker to prove none of those comes out. Text fails closed: every text property without `[AuditRedact]` is scrubbed as typed search text (`AuditMask.FreeText`), so an SSN- or phone-shaped run in it is written as a token. That includes `[AuditKeep]` text (a code, a sort field, a choice from a fixed list), because the caller sets it and criteria are kept before validation. A whole hyphenated GUID is kept as given.

A reason a user typed into a change (a void, reopen or amendment reason, a citation correction, a lock take-over, an exceptional clearance, a name merge, a location's comments) is record content: the record keeps it as typed, and its change row keeps it readable, but `AuditLogEntryFactory` scrubs each SSN- or phone-shaped run in it from the row's message and payload by the same rule. The fields that count are every text property of a domain event whose name ends in `Reason`, `Comments`, `Notes`, `Remarks` or the like (`TypedTextProperties`), so a new event's reason is covered by its name. See "Typed reasons on change rows" in `Documents/specs/1.4-complete-audit.md`.

The user, agency and jurisdiction management services work on `AuthDbContext` without MediatR, so the UI host registers each behind a recording proxy (`AdminServiceAuditProxy<T>`, `AddAuditedAdminService`): every call, reads and refusals included, is an `Admin` row written by `AdminCallAuditRecorder` (the audit log viewer's own lookups are `AuditRead` rows, hidden like its other rows, D20), with its arguments masked by `AuditCriteria.SerializeArguments` and its outcome read from the `IdentityResult` or flag it returns. A read whose row cannot be written is refused, as a MediatR read is.

Whatever service or page saves to `AuthDbContext`, the change is an `Account` row (D14): `AccountAuditInterceptor` describes each save before it runs (`AccountChangeReader`: accounts, passwords, second factors, roles, claims, tokens, agency memberships, agencies and jurisdictions; column names always, values only when they are not secret, and an account's identifiers as tokens) and writes the rows once it succeeds, one for each agency the account belongs to before or after the change. What a sign-in writes to the account itself (the failed-attempt count, a lockout, the stamps, a password re-hash, a redeemed recovery code) is left to its sign-in rows. `AuditingUserManager`, the registered `UserManager<ApplicationUser>`, records the password changes, resets and additions Identity refuses, which never reach a save. A user's own password change is therefore one `Account` row, not an `Admin` one: the administration proxy writes its row only when the change was refused before it reached Identity (`AccountChangeWatch`).

A print or export (1.7's output log) is handed over only with its audit row. Inside a request, `RecordOutputLog` writes the `RecordOutput` as `Prepared` and registers it with `AuditScope.ConfirmOutput`. The audit writer sets it to `Completed` in the same transaction as the access row, and only when that row says the request succeeded. A request that prepared an output is refused when its row cannot be written, whatever its kind, so an output still `Prepared` was not handed over. `Completed` proves less than delivery: the access row was written and the request returned its content. A PDF the UI draws afterwards, or a download that fails in the browser, is not seen. The record of a hand-over is that Succeeded access row, which shares the output's change-row `CorrelationId` and which PR 5 seals; the `Outcome` column is a convenience, not tamper-evident. Records release (1.19) stores its copy's file in the same save as its output, so a copy it cannot produce is never `Completed`.

The Logs page shows changes by default and access rows on request (`AuditLogSearchRequest.Category`). Until `audit.manage` exists (1.4 PR 5) it shows no `AuditRead` rows to anyone, and it links an access row's record only within the actor's jurisdiction and agency. Design and the slices still to come (account changes, integrity, retention, alerting, the search API) are in `Documents/specs/1.4-complete-audit.md`.

#### Output log (prints and exports, roadmap 1.7)
Every print and export of records is one `RecordOutput` row (`RecordOutputs` table; the CSV exports write to it from 1.7 PR 3; the record prints, the name print and the citation form from PR 4), added through `Modules.Records.Application/Printing/RecordOutputLog.cs` in the same save as the command that hands the output out. The row is numbered per agency and year in the agency's time zone (`P-2026-000045`, from `AgencySequenceCounter` key `RecordOutput`), and that number is printed on the paper. Its `RecordOutputRecordedDomainEvent` becomes the audit row like any other event (actions `Printed`, `Exported`, `ExportRefused`); there is no handler. It generalises the filing packet's `CaseFilingExport`, which keeps its own table. CSV exports (`Printing/Export/`) send the list's own page query page by page through MediatR, so the list's permission and visibility rules apply unchanged; they write only the columns the list shows, withhold juvenile rows and refuse, logged, a filter over the agency's `ExportMaxRows`. Record prints (`Printing/Reports/`: the incident, arrest and case reports) read the record and each section through the queries the record's page uses, leave out and name any section the viewer lacks the permission for, log the print, then return one model, `RecordReport`, with every word formatted; `Modules.Records.UI/Printing/RecordReportPdfDocument.cs` draws it. The name print page (browser print) and the Texas citation form log their print through `RecordNamePrintCommand` and `RecordCitationFormPrintCommand` before showing anything. Over `/api/v1` the same commands are served as files by `OutputApiEndpoints`, the case filing packet included (`POST /filings/{filingId}/packet/pdf`, `ExportFilingPacketCommand` drawn by `FilingPacketPdfDocument`, as the classic packet page draws it). On the Blazor pages, `PrintReportButton` and `ExportCsvButton` send the same commands through `IRecordOutputService`, which saves the file in the browser over the circuit (`wwwroot/js/fileDownload.js`), so no filter or record number reaches a URL; printing a record page from the browser prints only a pointer to Print report (`PrintUseReportNotice`). `AgencyPrintLogo` holds the image an agency prints at the top of its reports, stored in the mugshot storage under a key only the server chooses. See `Documents/specs/1.7-prints-and-export.md`.

#### `AuditInterceptor`
EF Core `SaveChangesInterceptor`, registered scoped and added to `AppDbContext`. It does **not** write audit rows: it stamps `CreatedBy`/`CreatedAt` (and the modified pair) on added `AggregateRoot` entities and `ModifiedBy`/`ModifiedAt` on modified ones, except for a save that only takes, renews, releases or takes over a lock (opening a record for editing is not an edit).

#### Table name
The table is called `AuditTrailEntries` for historical reasons. An earlier `AuditTrailEntry` class in `Audit/` mapped nothing and was removed.

### Identity (`Identity/`)

#### `ApplicationUser`
Extends `IdentityUser` with `JurisdictionId` (Guid) and `AgencyId` (Guid) — the two custom claims written into the auth cookie.

#### `RecordsUserClaimsPrincipalFactory`
Overrides `UserClaimsPrincipalFactory<ApplicationUser>` to add `jurisdiction` and `agency` claims to the identity cookie when a user signs in.

#### `HttpTenantProvider`
Implements `ITenantProvider` by reading `jurisdiction`, `agency`, and `NameIdentifier` claims from `IHttpContextAccessor.HttpContext.User`. Also supports `SetJurisdictionId` for use by the `OutboxProcessor` when processing background messages (no HTTP context available).

### Domain Event Dispatching (`DomainEvents/`)

`MediatRDomainEventDispatcher` wraps `IMediator.Publish`. Called by `AppDbContext.SaveChangesAsync` after a successful save to dispatch events synchronously, and by `OutboxProcessor` for background delivery.

### Jurisdiction Services (`Jurisdiction/`)

`JurisdictionRulesService` — loads `JurisdictionConfiguration` from the database and provides typed rule checks:
- `MustCloseAllArrests` — whether all arrests must be closed before an incident can close
- `MustCloseAllCitations` — whether all citations must be closed before an incident can close

`JurisdictionConfigurationRepository` — EF Core repository for `JurisdictionConfiguration` entities.

### Dependency Injection (`DependencyInjection.cs`)

`AddInfrastructure(IConfiguration)` registers all infrastructure services. Notable registrations:

| Service | Lifetime | Notes |
|---|---|---|
| `AuditInterceptor` | Scoped | Stamps created and modified fields; added to `AppDbContext` |
| `AppDbContext` | Transient | Each MediatR handler gets its own |
| `AuthDbContext` | Scoped | ASP.NET Identity |
| `IApplicationDbContext` | Transient | Delegate to `AppDbContext` |
| `ITenantProvider` | Scoped | `HttpTenantProvider` (in the UI host: `BlazorTenantProvider` for pages and circuits, `HttpTenantProvider` for `/api` requests) |
| `IDomainEventDispatcher` | Scoped | `MediatRDomainEventDispatcher` |
| `OutboxProcessor` | Hosted Service | Background loop |
| `ILifecyclePolicy<T>` | Scoped | One per aggregate type, wraps `IClosePolicy<T>` |
| `IClosePolicy<T>` | Scoped | `CompositeClosePolicy` wrapping aggregate-specific policies |
| `IModificationContext` | Scoped | `UserModificationContext` (userId from `ITenantProvider`) |
| `DomainEventTypeRegistry` | Singleton | Scans domain assembly once |

---

## Project: `Modules.Records.UI`

Server-hosted Blazor UI. `Program.cs` uses `AddRazorComponents().AddInteractiveServerComponents()` and maps the app with `MapRazorComponents<App>().AddInteractiveServerRenderMode()`.

### Service Layer (`Services/`)

Thin wrappers around MediatR `ISender`. Blazor components never reference MediatR or command/query types directly — they call through service interfaces.

| Service | Key operations |
|---|---|
| `IncidentService` | GetById, GetByRecordNumber, GetPage, Create, Open, Close, Archive, Reopen, Void, UpdateDetails, SavePage, AcquireLock, RenewLock, ReleaseLock, SoftDelete, Restore |
| `ArrestService` | GetById, GetByIncident, GetPage, Create, LinkToIncident, UnlinkFromIncident, Open, Close, Finalize, Archive, UpdateDetails, SavePage, AcquireLock, RenewLock, ReleaseLock, SoftDelete, Restore |
| `CitationService` | GetById, GetByIncident, GetPage, Create, LinkToIncident, UnlinkFromIncident, Issue, UpdateDetails, SavePage, AcquireLock, RenewLock, ReleaseLock, SoftDelete, Restore |

There is a service for each other area too (cases, names, locations, narratives, charges, mugshots, picklists, agency configuration, administration), under `Services/`.

### Tenant Provider (`BlazorTenantProvider`)

Overrides `HttpTenantProvider` for pages and interactive server circuits (requests under `/api` keep `HttpTenantProvider`; see "HTTP API" below). During SignalR-driven component interactions, `IHttpContextAccessor.HttpContext` can be `null`. `BlazorTenantProvider` falls back to `AuthenticationStateProvider` to read claims when the HTTP context is unavailable.

### Pages

#### `IncidentList.razor`
Lists incidents (`Pages/Incidents/`) a page at a time. Reads from `IncidentReadModel` via `GetIncidentsPageQuery`.

#### `IncidentDetails.razor`
Shows incident fields, status badge, lock badge, and linked arrest/citation lists. Supports:
- **Modify mode** — clicking "Modify" calls `AcquireIncidentLock`, starts a countdown timer (the agency's `LockTimeoutSeconds` setting, default 600 seconds = 10 minutes), and enables editing actions
- **Release** — calls `ReleaseIncidentLock`, stops the timer, exits modify mode
- **Lock timer** — a `System.Threading.Timer` ticks every second; when it reaches zero it auto-releases the lock and navigates appropriately
- `DisposeAsync` stops the timer only — does **not** release the lock (intentional: navigating away does not release the lock)

#### `Cases/CaseList.razor` (`/cases`) and `Cases/CaseDetails.razor` (`/incidents/{n}/case`)
Case queues (My cases, To screen, Awaiting approval, Unassigned, All open, Overdue, No recent activity, Suspended, Closed) from `CaseReadModel`, a "My tasks" list of the signed-in user's open tasks on any case, and an open-caseload table for supervisors; the case file shows the case, role-dependent actions (approve or return a request, withdraw it, screen in, don't assign, log activity, assign task, assign, change status, return to queue, suspend or close, or ask to, reopen), the solvability checklist, the tasks with done, change and cancel, the activity log with strike, the report and supplements (`NarrativesSection`, where the investigator writes supplements without the incident lock) and the history timeline. `CasePanel` shows the case on the incident page.

#### `IncidentCreate.razor`
Simple form. Uses a `_submitting` guard to prevent double-submit. On success, navigates to the new incident's detail page.

#### `ArrestDetails.razor` / `CitationDetails.razor`
Same modify-mode pattern as `IncidentDetails`. Includes lifecycle action buttons (Open, Finalize, Close, Archive) visible only in modify mode.

#### `ArrestCreate.razor` / `CitationCreate.razor`
Forms for creating independent aggregates. Each is reachable standalone (`/arrests/create`) or from an incident (`/incidents/{n}/arrests/create`), and can link the new record to one or more incidents at creation.

### Components (`Components/`)

| Component | Responsibility |
|---|---|
| `StatusBadge` | Renders a Bootstrap badge colored by `RecordStatus` value |
| `LockBadge` | Shows 🔒 with locked-by user info, or nothing when unlocked |
| `ConfirmDialog` | Modal confirmation dialog with `OnConfirm` / `OnCancel` callbacks |
| `NavMenu` (in `Shared/`) | Sidebar navigation in collapsible sections; each section and link is shown only if the user holds the permission it needs |
| `RedirectToLogin` | Renders nothing; navigates to `/account/login` when the user is not authenticated |

The folder holds many more components (record action bar, search modals, narratives, mugshots, name matching, audit viewer and others).

### HTTP API (`Api/`, roadmap 1.25)

A versioned route group, `/api/v1`, in this host rather than the `Api` project: the front-end decision (`Documents/frontend-stack-decision.md`) wants the app and its API on one origin with same-site cookies, and this host becomes the API and static-file host if Blazor is replaced. `RecordsApi` wires it: `AddRecordsApi` (services), `UseRecordsApiErrors` (pipeline), `MapRecordsApi` (routes).

- **Thin endpoints over MediatR.** The endpoint classes (one per line, so two PRs adding different areas merge cleanly):
  - `IncidentApiEndpoints`
  - `NarrativeApiEndpoints`
  - `ArrestApiEndpoints`
  - `CitationApiEndpoints`
  - `CaseApiEndpoints`
  - `NameApiEndpoints`
  - `NameProfileApiEndpoints`
  - `MugshotApiEndpoints`
  - `NameIndexApiEndpoints`
  - `LocationApiEndpoints`
  - `PropertyApiEndpoints`
  - `ReportPersonApiEndpoints`
  - `ProtectionOrderApiEndpoints`
  - `LookupApiEndpoints`
  - `ModuleApiEndpoints`
  - `NibrsApiEndpoints`
  - `AuthApiEndpoints`

  They send the requests the pages send (`IncidentService`, `NarrativeService`, `CaseService`, `NameService`, `LocationService`, `RecordLockService`), so `AuthorizationBehavior`, the validators, `LockExpiryBehavior`, `DemoRateLimitBehavior` and the aggregates decide. Endpoints never touch a database context. Responses are the application DTOs; request bodies get small records (`ApiContracts.cs`) only where a MediatR type does not bind cleanly (`IncidentDetails` has `required` members; a date of birth is read as a calendar date), where the record's id comes from the route (the saves), or where it would let a client widen a query (charge search never includes other states or inactive rows). `ApiRecordWrites` holds what the write endpoints share: `SendAsync` (a command answered 204, or 200 with what it returns), `ChangeAsync` (a save or transition, then the record read back) and the lock-refusal 409 (`lockedBy`, `canTakeOver`, `takenOver`). Where a page limits an action with its controls (edit mode, the case page's investigator rule), the command now checks it too, so the API cannot widen it: an incident is not opened or closed, nor a name or location deleted, under another user's live lock; changing an incident's narratives needs `incident.write`, while adding a supplement, or changing one's own narrative without `incident.write`, needs working the case; a closed report's supplements are changed only by their author on the case, never deleted; an arrest's or citation's narratives freeze with the record (`IncidentNarrativeGuard`, `RecordLockRules`).
- **Typed search text stays out of URLs** (1.25 PR 15). The incident search and the arrest, name and location lists each have a POST form (`POST /api/v1/incidents/search`, `/arrests/search`, `/names/search`, `/locations/search`) that takes the GET's parameters record as its JSON body (the names one also the licence number and state, which no URL carries, 1.25 PR 12a), sends the same query and answers the same, under the antiforgery rule of every POST. A client sends what a person typed there, since a URL ends up in proxy logs, browser history and Referer headers; the GETs stay for links and filters that carry no typed text. The incident search's `excludeVoidedAndArchived` leaves out the incidents no arrest or citation is linked to, for pickers. In the audit row, typed text is kept with each SSN-shaped and phone-shaped run replaced (`AuditMask.FreeText`, the Audit track's #295, on these queries' free-text properties).
- **Prints and exports** (roadmap 1.7, `OutputApiEndpoints`): `POST /{incidents|arrests}/{id}/report` (and `/by-number/{n}/report`), `POST /cases/{caseId}/report` (and `/incidents/by-number/{n}/case/report`) return the record's report as a PDF, drawn by `RecordReportPdfDocument`; `POST /{incidents|arrests|citations|names|locations|cases}/export` take the list's filters in the body and return CSV. All are `POST` with the antiforgery token, because each writes an output-log row and a filter stays out of the URL; files come back as attachments, `no-store`. They send the print and export commands the pages send, so `records.print` or `records.export` and every read rule are the commands'.
- **Names and locations.** `/api/v1/names` and `/api/v1/locations`: list (the list pages' `GetNamesPageQuery` and `GetLocationsPageQuery`), read, create, save under the lock, and the lock steps, plus `POST /api/v1/names/matches` (search before create, a POST so an SSN never travels in a URL). Both indices are shared by the jurisdiction's agencies, so another agency's record in the same jurisdiction is readable and another jurisdiction's is a 404. A name create or edit that the duplicate check stops (issue #128) is a 409, `name.possible-duplicate` or `name.duplicate-blocked`, with the candidates; the client sends again with `reviewedMatchNameIds` (and `notDuplicateReason` when asked). A create that automatic linking ends on an existing record is a 200 rather than a 201. Names leave the server with the SSN masked, as the pages show it, and a save that sends the mask back keeps the stored number. The name validators (`NameDetailsRules`) and `UpdateNameDetailsHandler` check what the pages' controls limit: the name type, no person-only details on a business, column lengths, and that a newly chosen address is a location in the jurisdiction. A name's profile has its own routes (1.25 PR 12a, `NameProfileApiEndpoints`): `GET /names/{id}/profile`, add, correct and remove each kind of detail (`/names/{id}/{aliases|dates-of-birth|identifiers|scars-marks-tattoos|addresses|emails|employers}[/{itemId}]`), the dated description (`PUT /names/{id}/descriptors`) and the proposed updates (listed with the SSN masked, resolved by id; the save copies a proposal's SSN by `socialSecurityNumberProposalId`). A name's and an arrest's photos (1.25 PR 12b, `MugshotApiEndpoints`) are listed, uploaded (multipart; the bytes must be a JPEG, PNG or WebP image, stored as the type they are), made primary and removed under the record's write permission and edit rules (`MugshotOwnerRules`: `name.write` or `arrest.write`, then the lock and lifecycle), and `POST /names/licence-scan` and `/names/{id}/licence-address` read a licence barcode and add its address (which may add a location, so `location.read` and `location.write` too). The name index's tools (1.25 PR 12c, `NameIndexApiEndpoints`, `name.merge`): the merge preview, a merge and its undoing (`/name-merges/{mergeId}/unmerge`), a name's merges and its links (both read the name first; the merges count nothing of other agencies'), moving one record to another name (`/names/relink`, which also needs `name.read` and moves nothing from a retired name), and the possible-duplicate queue with its dismiss, reopen and scan now (never a full scan), each audited under the names or the pair.
- **Property** (roadmap 1.10, `PropertyApiEndpoints`). `/api/v1/property`: the paged list (`GetPropertyItemsPageQuery`: description and article codes, make, model, description text, owner, identifiable only; no number filter), read, cross-references, the caller's agency's reports the item is on, create (201 with the id, record number and cross-references; 409 `property.possible-duplicate` with the strong candidates, `reasonRequired` and `reasonMissing` under `PropertyDuplicateMatch`), save under the lock (200 with the changed fields and cross-references; `expectedVersion` against the item's `version`, which `PropertyItemDto` carries and the list rows do not), delete and restore (restore answers the cross-references), and the lock steps and takeover, plus `POST /property/matches` and `POST /property/serial-search`, POSTs so a serial or owner-applied number never travels in a URL. An identifiable item is shared by the jurisdiction's agencies; another agency's item that cannot be told apart, and another jurisdiction's item, are 404s. The property on an incident is `/api/v1/incidents/{id}/property`: the report's property (`GetReportPropertyQuery`), link in a role (201 with the entry's id), the report's facts (`PUT .../{involvementId}`), the role and date (`PUT .../{involvementId}/role`, 200 with the id of the entry that now holds it), refresh of the report's copy and unlink. The involvement commands are keyed by the entry alone, so each of those routes first reads the incident's property and answers 404 for an entry that is not on the incident the route names. There is no read by record number yet (no query), and the arrest's and citation's property routes come with those areas.
- **Persons on an incident** (1.25 slice F, `ReportPersonApiEndpoints`). `/api/v1/incidents/{id}/persons`: the people on the report by role (`GetReportPersonsQuery`, with the report's copy of each and the people of its linked arrests and citations), adding a name in a role, saving a row (role, statement, estimated age, description at the time; a role change moves it to a new entry), refreshing the report's copy, and removing one, as the incident page's persons section does; the commands take no lock (the page offers them only in edit mode), and a voided or archived incident takes no change. The routes name the incident: a deleted one, or an entry not a person on it, is a 404. Linking a name and refreshing a copy need `name.read`, since both copy the name record into the report, and without it the list gives no record number of the name index and no person described from it.
- **Protection orders** (roadmap 1.18, `ProtectionOrderApiEndpoints`). `/api/v1/protection-orders`: the paged list (`GetProtectionOrdersPageQuery`: status, repeatable, on the agency's today; type, source, a name id, issue and receipt dates, and a search on the record or court case number; nothing about a person but a name id), the form's options, reads by id and record number, create (201 with the id, record number and advisories), the correction under the lock (`{ details, expectedVersion }`, 200 with the order read back), delete with `{ reason }` in the DELETE's body and restore, the lock steps and takeover, the confidential details apart (`GET`/`PUT /{id}/confidential`, `protection-order.confidential`), and the history as routes of their own (`/service`, `/modifications`, `/custody-notices`, `/terminations`, `/related` with their withdrawals, `/expiry`, `/links`). `GET /api/v1/names/{id}/protection-orders` is the name section. An order is its agency's only: another agency's is a 404 on every route. Its enumerations are strings over HTTP (`AddJsonConverters`), the first to be. A history entry not on the order is a 404 (`protection-order.entry.not-found`); another order, incident or arrest named in the body that the caller cannot see, a 422.
- **NIBRS** (roadmap 1.2 PRs 6a and 6b, `NibrsApiEndpoints`). `GET /api/v1/incidents/{id}/nibrs` answers `GetIncidentNibrsQuery`'s view as it gates it: an arrestee's details only for a reader who may open its arrests and citations, the report status recomputed, and its `currentFingerprint` only for a holder of `nibrs.report` who may open every arrestee. Under it, `PUT cargo-theft`, `PUT clearance` and `POST clearance/removal`, `PUT texas/family-violence` and `POST`, `PUT`, `DELETE texas/sexual-assault[/{lineId}]` send the incident NIBRS commands, with the incident's lock conflict (the segment answers need the caller's lock past Draft; the clearance takes none but is refused while another user holds it); `POST acceptance` (`expectedFingerprint`, 409 `concurrency` when the report changed) and `POST deletion` record the state's answer for the incident's report, take no lock and answer 204, so the confirmation number is never echoed (the audit trail scrubs it as typed text, #369). `GET /api/v1/nibrs/queue` (`status`, `page`, `pageSize`) is the work queue, filtered in the query by the reader's read permission on each source. `POST`, `PUT`, `DELETE` under `offenses`, `victims` and `offenders` (with `POST offenses/from-charges` and `POST offenders/unknown`) write #181's segments under the same lock rules; linking a victim or offender to a name needs name.read (`IncidentNibrsSupport.EnsureMayLinkAsync`, the handlers' rule). `GET`, `PUT /api/v1/arrests/{id}/nibrs` and `/citations/{id}/nibrs` read and replace the arrestee details under the record's own edit rules, `PUT .../links/{incidentId}` sets the "report as arrestee" flag (refused for a voided or archived incident, as its links are), and `POST .../acceptance` and `.../deletion` record the state's answer for a Group B report kept under the record. The Texas routes are a 404 `nibrs.texas.unavailable` outside Texas (`ApiProblems`), an offense, victim, offender or Segment 9 line not on the incident a 404, as is an incident not linked to the arrest or citation (the domain's `nibrs.link.not-found`), and the NIBRS enumerations are strings over HTTP (`AddJsonConverters`).
- **Lifecycle, deletes and takeover.** Incidents have their transitions as `POST /{id}/open`, `/close`, `/archive`, `/void`, `/reopen` (the last two with a reason), soft delete as `DELETE /{id}` with `POST /{id}/restore` and a paged `GET /incidents/deleted`, the readiness check, the possible-duplicate check (`POST /incidents/possible-duplicates`, roadmap 2.7) and reads by record number (`/by-number/{n}`, also for names and locations). A parameter the page always fixes is fixed in the endpoint (the close's `Force` is always false). Narratives have their own routes (`/api/v1/narratives/{id}`: read, save under the narrative's lock, delete, restore). Every lockable record in the API can have its lock taken over (`POST /{id}/lock/take-over`, issue #127); the lock-refusal 409 says whether the caller may take this lock over now (`canTakeOver`, `CanTakeOverRecordLockQuery`: the take-over handlers' own checks, `LockTakeover.EnsureAllowedAsync`, so the advice and the takeover agree; the pages' takeover button asks it too) and, for the user whose lock was taken, who took it and why (`takenOver`). `GET /{id}/lock` reads the same answers without taking the lock, and a takeover may name the holder it was offered (`expectedHolderUserId`), refused as a conflict when someone else holds the lock by then. `GET /{id}/actions` (incidents and arrests, 1.25 PR 10) says which lifecycle actions the caller may take now, each asked of its own command's handler without saving (`ITransitionCheck`, `TransitionChecks`), the incident's review commands included, so a screen offers only what the server accepts (but for the reason, note or comments the user is still to type) and shows the refusal the command would give for the rest.
- **Report review** (roadmap 1.1). `GET /api/v1/incidents/{id}/review` answers the review as `GetIncidentReviewQuery` builds it for the caller: its state, history (return comments and approval notes only for the report's authors, its submitters and holders of `incident.approve`) and what the caller may do now. Its `actions.openNeedsApproval` and `actions.closeNeedsApproval` say, per report, whether only an approval opens it (offer Submit, not Open) or must come before it closes; they are the aggregate's own `OpenNeedsApproval` and `CloseNeedsApproval`, which the open and close commands refuse by, so a client never re-derives the rule from the agency's setting. `POST /{id}/review/submit` (`approveNow` where the agency allows self-approval), `/withdraw`, `/approve` (with a `note`) and `/return` (with `comments`) send the review commands and answer the review read back; a decision or withdrawal names the `reviewId` the client read, so one on a resubmission it never saw is `incident.review.stale`. `GET /api/v1/incidents/reviews/awaiting` (`incident.approve`) and `/reviews/returned` are the two queues, paged. Submitting a report another user is editing is the lock-refusal 409; every other refusal is the domain's 422 (`incident.review.*`), including any change, lock or child write to a report waiting for review (`incident.review.pending`, from the save-time freeze).
- **Arrests.** `/api/v1/arrests`: the paged list, reads by id and record number, create, save under the lock (the arrestee snapshot, and the incident and charge links as lists to add and remove, as the arrest page links incidents), the transitions (`open`, `finalize`, `close`, `archive`), delete and restore, the lock steps and takeover, and the arrest's charges, incidents and narratives, plus `GET /api/v1/incidents/{id}/arrests`. Times are the time on the clock with its IANA zone (`WallClockDateTimeJsonConverter`; an offset is a 400), as the commands take them. The snapshot's SSN is masked (`ApiSnapshots`), and a mask sent back keeps the stored number. A deleted arrest leaves the read model, so every route but restore is a 404 (and `actions`, which answers a caller who may restore it). Arrests answer `isFinalized` (read from the arrest; closing an incident needs its arrests final), the instant and IANA zone of the arrest time (`arrestedAtUtc`, `arrestedAtTimeZoneId`) and when a live lock lapses (`lockExpiresAtUtc`, worked out with the holder at read time). A create takes the arrest type and charges, so it is one save; a save keeps a date-only arrest date-only when told (`arrestedAtTimeUnknown`) and copies the arrestee afresh from the same name on request (`refreshAtTimeOfName`). The commands now check what the arrest page limits: the agency's required arrest type and the arrestee snapshot under the name's rules (the validator), an active arrest type of the agency, a location in the jurisdiction and the snapshot's picklist values and address locations (the save handler), Finalize only on an open or closed arrest, Archive only once final, and no transition or delete under another user's live lock. An arrest is not linked to or unlinked from a voided or archived incident (`IncidentLinkRules`, `incident.link.voided` and `incident.link.archived`, with the incident named in the 422's `incidentId` and `incidentRecordNumber`), and only a draft arrest is deleted (`Arrest.Delete`, `arrest.delete.not-draft`, as for incidents). Every text an arrest or citation create or save takes has a length rule at its column's width (`NameSnapshotInputValidator`, the `Citation*InputValidator`s).
- **Record versions.** Every record answer carries `version`, the record's content version (`LockableAggregateRoot.ContentVersion`) as of the content the answer carries, and every record save takes an optional `expectedVersion`: a save over a newer version is the 409 `concurrency` (`RecordVersionConflictException`). `AppDbContext` moves the version when a column of the record's own row changes, other than the lock, audit and concurrency columns and the columns the record saves separately (`IContentVersioned.IsSavedSeparately`: an incident's NIBRS administrative segment); save handlers move it when what they keep in other tables changed (an incident's charges, an arrest's links, charges and snapshot). Lock steps, read-model rebuilds and event replays never move it. **The version travels with its content:** each record read model row (names, incidents, arrests, citations, locations, narratives) stores the `ContentVersion` its content was copied with (the sync copies both together, and so does the read-model rebuild for the types it rebuilds: names, incidents, arrests, citations), and the row's `ToDto()` carries it. `RecordVersionBehavior` then settles it against the record's own version, read as the answer is made, so that **a version in an answer is one at which the record and the content shown agreed**: where the row's version is the record's, it stands; where a projection has left the row behind, the item is given a version that matches nothing, so a save made from its older content is refused rather than written over the newer save, and a client that compares versions never takes the record for unchanged; an item with no version (a row written before rows stored it, and the types whose read model does not: property items, vehicles) is given the record's own. A sync's re-check compares the content version with the event counter (`RecordRevision`), so a save that moves only the version is not written over by an older sync either. The row's `ContentVersion` is a concurrency token: a sync saves only the columns that differ from the row as it read it, and written onto a row another sync wrote in between that would leave the newer version beside older content, so such a save matches no row and the sync runs again on the row as it is now. So that a row is never behind for longer than its projection takes, every save that gives one of those records a new version, whatever changed and whichever events it raised, also writes a `RecordContentChangedDomainEvent<T>` to the outbox (`AppDbContext.UpdateContentVersions`); the record's projection writes the row again on it, at commit and on the outbox's delivery. It is a notice from the persistence layer, not an event of the aggregate: it is not in `DomainEvents`, writes no audit row, and no rule looks at it. A bulk `ExecuteUpdate` that sets a record's `ContentVersion` changes its row itself, since no projection runs for it, and gives the row the new version only where the row is current, that is, where it carried the record's version before (`ConvertLegacyDescriptorCodesHandler`): a row that is behind is left as it is, because the new version would pass its older content off as current. The Blazor pages send the version the edit began with, so a second Save after a 409 is refused again.
- **Citations.** `/api/v1/citations`: the paged list (with the date, issued and needs-correction filters; the typed description search is `POST /citations/search`, so the text stays out of the URL), reads by id and record number, create, save under the lock (the defendant snapshot, the officer, vehicle, offense and Texas blocks, the violation flags by name, and the incident and charge links as lists to add and remove, as the citation page links incidents), `issue`, `issue-check` (what blocks issuing, and an issued citation's warnings), `charge-statute`, `print-notices` (null outside Texas), delete and restore, the lock steps and takeover, and the citation's charges, incidents and narratives, plus `GET /api/v1/incidents/{id}/citations`. Issuing a citation that lacks an element is the 422 `citation.issue.incomplete` with its `problems`. Times are the time on the clock with its IANA zone, the court appearance's too. The snapshot's SSN is masked and a mask sent back keeps the stored number. A deleted citation is a 404 on every route but restore. Texas details are ignored outside Texas. The commands now check what the citation page limits: the agency's required court, the citation number's width and the defendant snapshot under the name's rules (the validator), an active court, violation source, group, speed band and plate state of the agency, locations in the jurisdiction (the place, the court's, the snapshot's addresses), an officer name record in the jurisdiction and the snapshot's picklist values (the save handler), each newly linked name or location needing its read permission and each new charge from the agency's own catalogue, no delete under another user's live lock, and issuing, or saving an issued citation, only under the caller's own lock. List and search answers name the citations they returned in the audit trail (`CitationDto` is an `IAuditSubject`). The stand-alone link commands are not exposed. Page parity (1.25 PR 11a): the create takes the defendant, place, court and charges, each checked as the save checks it before a number is taken; the save takes `refreshAtTimeOfName` and `issueTimeUnknown`; a new charge must be in effect on the citation's date; `needsCorrection` marks an issued citation that fails the legal minimum, in which an unknown issue time counts as a missing date and time of the offense; `POST /citations/search` also finds by citation number, the exact number first; `GET /citations/violation-flags` and `GET /citations/{id}/lock` are read; the take-over takes the expected holder; and `ClientSettingsDto` carries the state's citation profile (`hasStateCitationForm`, `citationMinimumWaivedOnEarlierHearingDemand`).
- **Beside the records.** `GET /api/v1/users/display-names` names the users a record names (the caller's jurisdiction only, names only), and `GET /api/v1/locations/map-settings` gives the map's key and start point to users who may read locations.
- **Modules.** `GET /api/v1/modules` lists the module catalogue with the agency's choice and its effect; `PUT /api/v1/modules/{key}` switches one on or off (`GetAgencyModulesQuery`, `SetAgencyModuleCommand`, `admin.roles`). See "Authorization".
- **Agency structure.** `/api/v1/units`, `/shifts`, `/personnel` and `/assignments` (`OrganizationApiEndpoints`) send the `Organization` commands and queries (`admin.org`; reading units and shifts needs `config.read`). `PUT /api/v1/modules/{key}/units` limits a module to units (`admin.roles`), and `PUT /api/v1/records/{type}/{id}/owning-unit` moves an incident, arrest or citation to another unit (`records.write` and the record type's write permission). See "Authorization".
- **Lists are pages.** `GET /api/v1/incidents` and `GET /api/v1/incidents/search` (`q`, `page`, `pageSize`) both answer an `IncidentsPage`, read by `GetIncidentsPageQuery` and `SearchIncidentsQuery`. Their validators cap `pageSize` at `ListPaging.MaxPageSize` (a larger one is a 400), and the incident search modal sends the same `SearchIncidentsQuery`, so neither the page nor a client can read an agency's incidents in one response. An empty `q` lists the newest incidents.
- **Tenant from the principal.** For a request under `/api`, `ITenantProvider` and `ICurrentUserContext` resolve to the claims-only `HttpTenantProvider` and `HttpCurrentUserContext` (the agency and jurisdiction claims). Pages and circuits keep `BlazorTenantProvider` and `BlazorCurrentUserContext`. A multi-agency user acts in their primary agency through the API.
- **Sign-in.** `POST /api/v1/auth/sign-in`, then `/sign-in/mfa` for an account with an authenticator: the same accounts, lockout and second factor as the sign-in page, rate-limited per client address (`ApiOptions.SignIn`). An account that must enrol a second factor is refused without a session. The session is the web app's Identity cookie (HttpOnly, SameSite=Lax, Secure over HTTPS); an API request is answered 401 or 403, never redirected. `MfaEnforcementMiddleware` answers any other API request from a session without a second factor with 403.
- **Demo sign-in.** `GET /api/v1/auth/options` (anonymous) says only whether the demo sign-in is offered; the Razor demo handler refuses when `Demo:Enabled` is off. The demo buttons, on the classic sign-in page and in the app, land the visitor on `/app/`, or on the page a local, percent-encoded `returnUrl` names (a classic page or an app route; the site root counts as none) (`LoginModel.DemoLandingUrl`). A password sign-in keeps its own landing.
- **CSRF.** `ApiAntiforgeryFilter` requires the antiforgery request token (`GET /api/v1/auth/antiforgery`) in the `RequestVerificationToken` header on every unsafe method, sign-in included.
- **Errors.** `ApiErrorMiddleware` and `ApiProblems` turn every error into problem details with a `code`: validation 400 (errors keyed as FluentValidation names them), unauthenticated 401, `UnauthorizedAccessException` 403, missing or another agency's record 404, lock refusals 409 (naming the holder), concurrency 409, the name and property duplicate checks 409, other domain refusals 422, the demo quota and the sign-in limit 429, anything else 500 with no exception detail. The app's HTML status pages are switched off for `/api`.
- **For clients.** `GET /api/v1/agency/settings` (`GetClientSettingsQuery`, `config.read`) answers the settings a screen needs to behave as the caller's agency is configured: time zone and clock, clock-change handling, record and narrative lock timeouts, required incident fields, the jurisdiction's hotkeys. Each is resolved through the settings catalog (`AgencySettings`).
- **Agency settings (1.26).** `GET /api/v1/configuration/settings` (`GetAgencySettingsQuery`, `config.read`) lists every setting by area with its default, the agency's value and its status; `PUT /api/v1/configuration/settings/{key}` (`SetAgencyConfigurationCommand`) and `DELETE` (reset, `ResetAgencySettingCommand`) need `admin.config`. `GET /configuration/export`, `POST /configuration/import/preview` and `POST /configuration/import` move the whole configuration between agencies (`admin.config`; at most 1 MB; 409 `configuration-changed` when the agency changed after the preview). `GET /api/v1/agencies/setup-defaults`, `POST /api/v1/agencies` (201) and `POST /api/v1/agencies/{id}/apply-defaults` set up an agency from the defaults (`jurisdiction.agency-setup`, a jurisdiction admin's; another jurisdiction's agency is a 404). `kind`, `status` and an import row's `kind` are strings. The same requests as the Agency Settings page (`Pages/Admin/Configurations.razor`).
- **OpenAPI.** `GET /api/v1/openapi.json` (Microsoft.AspNetCore.OpenApi). Signed-in users only, unless `Api:OpenApiAnonymous` is set (the committed Development defaults set it). Numbers are described as numbers only, and routes that return `IResult` declare their response type with `.Produces<T>()`, so generated client types are exact. A committed, normalised snapshot (`web/openapi/v1.json`) is checked by `OpenApiSnapshotTests`; the React build generates its TypeScript types from it.
- **Tests.** `Modules.Records.UI.Tests/Api` starts the real `Program` with `WebApplicationFactory` over in-memory SQLite.
- **Conventions.** `.claude/skills/http-api-conventions/SKILL.md` records how an endpoint is added, with the file behind each rule.

### React front end (`web/`, `Endpoints/WebAppEndpoints.cs`)

A React and TypeScript single-page app (decision D0, `Documents/specs/frontend-shell.md`), built by Vite into `wwwroot/app/` and served at `/app/`: its hashed files as static web assets, every other path under `/app/` as `index.html` (`MapFallbackToFile`, `no-store`). The page is anonymous and holds no data; everything comes from `/api/v1` with the same Identity cookie, so sign-in, second factor, permissions, tenancy, validation and locks are the server's. The `Dockerfile` builds it in a Node stage; `scripts/run-local-demo.sh` builds it before publishing; the `Front end` CI job lints, typechecks, tests and builds it; the `Accessibility` workflow crawls `/app/` with axe and runs its Playwright tests. The Blazor navigation links to it ("New interface (preview)"). How a screen is built: `.claude/skills/frontend-conventions/SKILL.md`.

Screens so far (one per line, so two PRs adding different screens merge cleanly):

- Home (`/app/`: for `records.read`, the classic home's welcome, a tile per readable area and the report review queues; the counts, recent activity and the activity map link to the classic page until they have routes, as a count read from a record list would be audited as listing its records, `Documents/specs/web-home.md`).
- Incidents (`/app/incidents`, the reference list and editor).
- The Master Location Index (`/app/locations`: list, record, edit under the lock, delete with undo, users' names for the lock holder and the record's authors, other agencies' picklist labels, the Google map where the jurisdiction has a key, and new with a search for the address first, `Documents/specs/web-locations.md`).
- The Master Name Index (`/app/names`: search, the profile, edit and delete under the lock with the record version, and `/app/names/new` with live possible matches and the server's duplicate check; other areas add a section to the profile through `web/src/features/names/profileSections.tsx`; profile items, mugshots, merging and the licence scan are still on the classic page, `Documents/specs/web-names.md`).
- Arrests (`/app/arrests`: list and record, editing the arrest's own fields, the arrestee, the linked incidents, the location and the charges under the lock with the record version; `/app/arrests/new`, from an incident too, with a new name searched for first; the lifecycle actions with Undo after a delete; and the narratives on the shared card; re-copying the arrestee's details and mugshots are still on the classic page, `Documents/specs/web-arrests.md`).
- Cases (`/app/cases`: the queues as tabs with their counts, My tasks, the supervisor's caseload and the queue's export; the case page read only, with the report and supplements, the incident's arrests, the filings and the history, and opening a case on an incident; the case's steps, the work log and filings are still on the classic page, `Documents/specs/web-cases.md`).
- Protection orders (`/app/protection-orders`: the list with status, service and source filters; the order with its status sentence first, corrected on its page under the lock with the version the edit began from, `/app/protection-orders/new` to enter one from the court's document, the confidential details shown on request to their holders and saved apart under the lock, and the history's actions by permission; the orders on a person are a section of the name profile, and the classic name page shows one read-only line with the count and the most urgent order, `NameProtectionOrders.razor`, linking to that profile; `Documents/specs/1.18-protection-orders.md`). React only: no Blazor page.
- New-agency setup (`/app/agencies/setup`: a three-step wizard for jurisdiction admins over `POST /api/v1/agencies`, roadmap 1.26).
- The property index (roadmap 1.10) is a new module and has React screens only (`web/src/features/property/`): the list at `/app/property` with its filters in the URL and, beside it, the search by part of a serial or owner-applied number, which is a `POST` whose number stays in the screen's state (never the URL, the history entry or the query cache); the item at `/app/property/{id}`, edited under its lock with take-over, deleted and restored by `property.delete`, with its cross-references and the user's agency's reports it is on; `/app/property/new`, with the possible matches while the number is typed (`POST /property/matches`) and the review of the 409 `property.possible-duplicate`; and the incident editor's Property card (`IncidentPropertySection.tsx`), shown only with `property.read`, which links an item in a role with the report's facts, edits the facts, changes the role or date, refreshes the report's copy and takes an entry off, without the incident's lock (the involvement commands take none), offering only what the report's status allows (`incidentRules.ts`).
- The NIBRS work queue (`/app/nibrs/queue`, roadmap 1.2 PR 9, `web/src/features/nibrs/`: the accepted reports changed since, to resubmit, and those needing deletion at the state, newest change first, with All, To resubmit and To delete tabs in the URL, for `nibrs.report` only; each row opens its record's classic page, whose NIBRS section records the state's acceptance or deletion, until the React incident, arrest and citation pages have one). React only: no Blazor page.

The Blazor pages for all four record areas, and the classic Agencies page, remain until removal is planned.

Typed search text never travels in a URL on the React screens either. The arrest, name and location lists and the name, incident and location pickers send what is typed in the `POST /…/search` bodies above, and a list keeps it in its history entry's state rather than its search parameters, so Back and Forward restore it while the address bar holds only codes, sort and page (`web/src/components/typedSearch.ts`; the citation list's description works the same way). The arrest's incident picker asks the search to leave out voided and archived incidents (`excludeVoidedAndArchived`). An old address that still carries typed text is replaced by the list without it (`dropTypedFromAddress`). The incident list's incident number stays a URL parameter: it is a record's number, and its list has no POST form. The property list's description, make and model are still GET parameters in its URL until its API has a POST form (its serial search is one).

Incidents (`web/src/features/incidents/`, `Documents/specs/web-incidents.md`) are moving to parity with the Blazor incident pages in slices. So far: the list; `/app/incidents/new`, which creates the draft (`POST`) and saves its time, place and charges with a `PUT` (a Draft needs no lock), then opens the editor, which takes the lock (`?edit=1`); and the editor with the location picker (search before create) and the offenses as staged charge links sent with the save. The editor's lifecycle bar (`lifecycle.ts`, `LifecycleBar.tsx`) offers what the classic page offers (open, close, archive, reopen, void, delete, restore), with the readiness list (`GET /readiness`) linking each missing item to its field and "Save and open" in one step; who may change what is one structure (`editability.ts`), and report approval (1.1) has its own slot (`review/ReviewSlot.tsx`). The list has the deleted view, the create screen and a draft show possible duplicates, and `/app/incidents/by-number/{n}` opens a report by its record number. The editor's Narratives card (`NarrativesSection.tsx`) lists the report's narratives and supplements, adds one at once, edits one under the narrative's own lock (`useRecordLock` on the narrative's lock routes, with Save and keep editing and a question before leaving unsaved text) and deletes one; supplements are read only here, as the case page writes them. The People card (`PeopleSection.tsx`, `people.ts`) lists the people on the report by role with the report's copy of each and the people of its linked arrests and citations, and adds (name search or new name, then a role), saves a person's row, refreshes a copy and removes one at once over `/incidents/{id}/persons`, under no lock on the report, where the server takes the change (an approved report only in the user's amendment); the Arrests and Citations cards list the linked records (`LinkedRecordsSections.tsx`). NIBRS still links to the classic page.

Citations (`web/src/features/citations/`, `Documents/specs/web-citations.md`) follow in slices. So far: the list (the description search in the history entry's state and a `POST /citations/search`, "Needs correction" from `needsCorrection`); the record with every section the classic page shows and the issue checklist in the server's words; `/app/citations/new`, one `POST` that carries the defendant, place, court, incidents and charges; and the citation's own details (number, issue date and time, description, court, place) edited under the lock (`CitationEditing.tsx`). An issued citation is edited only through "Correct issued citation…", which warns that the defendant's copy does not change and asks for the correction's reason (required while the agency's `CitationCorrectionReason` setting says so); the record lists its corrections after issue. The save replaces every part it carries and deletes one left out, so `citationForm.ts` sends each part it does not edit back exactly as the newest read has it. The defendant, vehicle, violation, court appearance, officer, charges, incidents, issuing, delete and print are still on the classic page.

### Authentication Pages

Razor Pages (not Blazor components) because they require full HTTP request/response lifecycle:

- `Login.cshtml` — Email/password form, calls `SignInManager.PasswordSignInAsync`, sets the cookie, and redirects
- `Logout.cshtml` — Calls `SignOutAsync` and redirects to `/`

### Authorization (`Authorization/`)

Permissions (roadmap 1.3) decide access. `Modules.Records.Application/Abstractions/Permissions.cs` is the fixed catalogue of `area.action` names, and `RolePermissions` is the default role set. Each agency can change which permissions its roles hold (Administration > Roles); a changed role is an `AgencyRole` row, and `IAgencyRolePermissions` answers every check for the user's active agency, falling back to the default for a role the agency never changed.

- **Requests:** every command and query carries `[RequiresPermission(...)]`, enforced by `AuthorizationBehavior` first in the MediatR pipeline through `ICurrentUserContext.HasPermission`. `CommandAuthorizationCoverageTests` fails when a request has none, and `RequestPermissionBaselineTests` compares the roles each request admits with `RequestRolesBaseline.tsv`.
- **Modules:** `ModuleCatalog` groups the permissions into modules by area (`arrest.*` is the arrests module). An agency can switch a switchable module off (`AgencyModule` rows, `SetAgencyModuleCommand`, `GET`/`PUT /api/v1/modules`); `IAgencyModules` answers per agency from a cache the command clears, and `IAgencyRolePermissions.IsGranted` asks it, so a switched-off module's permissions, and those of the modules that depend on it (cases on incidents), are held by nobody: its pages, nav links, requests and routes go with them. Its pages answer "{Module} is switched off for this agency" (`Authorization/PageRefusal`, `Components/PageNotAuthorized`, and `PageRefusalResultHandler` for a full page load), and a page of a record type the role cannot read is not found. A count, section, list or link of a record type the reader cannot read is withheld, never shown as zero or none: null in the API (`IncidentDto.ArrestCount`), not rendered on a screen or a print. Core modules (names, locations, records, reference data, administration, audit) cannot be switched off. `Demo:DisabledModules` switches modules off for the demo agency on each start, and `DemoModules.WithoutScreens` (modules built on the server whose screens have not merged) are off whatever it says. `ModuleCatalogTests` fails for a permission in no module, and `RequestRolesBaseline.tsv` records each request's module. A module can be limited to units: then only members of a listed unit or a unit beneath one hold its permissions, so `IsGranted` takes the user.
- **Agency structure:** `OrgUnit` (a tree per agency with a materialised `Path`; divisions and units), `Shift` and `Personnel` with dated `UnitAssignment`s live in `Modules.Records.Domain/Entities/Organization`. `IUserOrganization` (cached per agency and user, cleared by the structure commands) gives a user's units, supervised units, subtrees and primary unit on a date. `AppDbContext` stamps each new `IUnitOwned` record (incident, arrest, citation) with its author's primary unit on the agency-local creation date; the projections and the rebuild copy it to the read models. The `OrganizationScope` setting decides, from 1.3 PR 5, whether unit scopes cover records with no owning unit.
- **What a user may see:** `IApplicationDbContext.Access` is a `RecordAccess` snapshot (the active agency, the user, and which record types the user can read), built by `IRecordAccessContext` from `HasPermission`. Every query over incidents, arrests, citations, cases and involvements applies it with `WhereVisibleTo` (`Common/Extensions/AgencyScopeExtensions.cs`), and names and locations shown on another record's page are limited by their read permission the same way, so a record type whose module is off, or that the user's roles cannot read, is absent from lists, counts, relationships, the name profile, the dashboard, map and activity feed, not only from its own pages. `AgencyRecordAccess` also asks the owner's read permission for narratives, mugshots, involvements and charge links. Writes go through the same filter: a write that links or touches another record needs that record's read permission too, so it cannot reach a record the user cannot see. A query by a parent id checks the parent first (`AgencyRecordAccess.CanAccessOwnerAsync`); `ParentIdQueryGuardTests` sends every such query, found by reflection, with another agency's ids. Deleted records are seen only by holders of their type's delete permission (see Soft Delete). A record links only charges of its own agency's catalog (D32, `ChargeAvailability`). A name merge's counts of links on agency records count only the caller's (D35, `NameMergeLinkView`), and each other agency whose links moved gets its own audit row (`NameMergeLinksMovedDomainEvent`, audited in that agency through `IAgencyAuditedDomainEvent`).
- **Pages and markup:** `RecordsAuthorizationPolicies.RegisterPolicies` installs `PermissionPolicyProvider`, which makes every permission name a policy (`[Authorize(Policy = Permissions.X)]`, `<AuthorizeView Policy="@Permissions.X">`). Names joined with `|` (`PermissionPolicyProvider.AnyOf`) are met by any of them. Other policy names fall through to the default provider. `PermissionAuthorizationHandler` decides each policy against the active agency's roles, like the request guard. `PagePermissionBaselineTests` and `NavMenuAuthorizationTests` pin what pages and nav links admit with the default roles.

---

## Cross-Cutting Patterns

### Multi-Tenancy

Every `AggregateRoot` that implements `IMultiTenant` has a `JurisdictionId` property. EF Core global query filters automatically scope all queries to `WHERE JurisdictionId = @CurrentTenantId`. The current tenant is resolved from the `jurisdiction` cookie claim: by `BlazorTenantProvider` for pages and circuits, by `HttpTenantProvider` for `/api` requests.

### Pessimistic Record Locking

Before modifying any record, the user must enter **Modify Mode** by acquiring a lock:
1. UI calls `AcquireLock` command → handler calls `aggregate.AcquireLock(context, timeout)` → saves → dispatches `LockAcquiredDomainEvent`
2. Projection handler updates `ArrestReadModel.IsLocked = true` and `LockedByUserId`
3. UI starts a countdown timer. When it expires or when the user clicks Release, `ReleaseLock` is called
4. A second user attempting to acquire the lock while it is active gets a `DomainException`
5. A lock past the agency's timeout counts as free: Modify takes it with no reason (#127)
6. A live lock held by someone else can be taken over with "Take over lock" on the record page: the `TakeOver*Lock` command checks the agency's `LockTakeoverRoles` setting in the handler (default Supervisor and Admin), requires a reason, and calls `TakeOverLock`, which raises `LockOverriddenDomainEvent` naming the previous holder; the audit trail records who took the lock from whom and why. The ambient `IModificationContext` never carries `CanOverrideLocks`; the handler grants it for that one operation. The former holder's next save, renew or release is refused by the ordinary ownership checks, and the page then says who took the lock and why (`GetLockTakeoverNoticeQuery`)

### Outbox + Synchronous Dual Dispatch

`AppDbContext.SaveChangesAsync` **both** persists events to the outbox (durable) and dispatches them synchronously in-process (fast). This means:
- The UI sees projections updated immediately after a command
- If the process crashes before the outbox is processed, events will still be delivered on restart
- Projection handlers must be **idempotent** and **order-safe**: an event can arrive twice (the immediate dispatch, then the outbox, when the process stopped between the dispatch and marking the event delivered, when the processor had claimed its row meanwhile, or when a handler left it to the outbox), and can arrive late or out of order (an outbox retry, a rebuild running meanwhile). A record's projections therefore write its row from the record as it stands (`XReadModelSync.SyncAsync`, through the read model's `From`/`Refresh`, the mapping the rebuild uses for the types it rebuilds), never from the event's payload, which only says which record changed
- **An event the immediate dispatch delivered is marked processed, and the outbox processor delivers only the rest** (`AppDbContext.MarkDeliveredAsync`, after the dispatch): the event the dispatch failed on and every event after it in that save, an event a handler left to the outbox, an event delivered in another jurisdiction's scope than its outbox row names (a notice for a record saved by work that reaches across tenants, or from a scope with no tenant: its handlers cannot see the record and leave its row alone without failing), and every event of a save whose process stopped before the mark. Until 2026-11-29 the processor delivered every event a second time, minutes late under write load; the read models no longer need that, since each writes its row from the record as it stands and looks again after writing. The mark is one statement on the rows nobody has claimed (`ProcessedOnUtc` and `ProcessingStartedOnUtc` both null), with a new `RowVersion`: a row the processor took in the meantime stays the processor's, and a claim the processor makes with a row as it read it before the mark is refused. If the mark cannot be written the save still succeeds, and the processor delivers those events again. **A handler whose work reaches outside the saving user's scope says so.** The immediate dispatch runs in the scope of whoever saved (in a request, the query filters are that user's agency), while the processor runs with no user and sees the whole jurisdiction. Every projection reads the record it is given past the agency filter, so it does the same work either way. The NIBRS report tracker does not: it works one agency at a time through that agency's own filters, so when an event names a record it cannot place in the request's agency (a merge that moves the person of another agency's arrest), it calls `DomainEventDelivery.LeaveToOutbox()`; the event's row stays unprocessed and the processor's delivery does the other agency's share. A new handler that reads through the agency filter must do the same, or read past the filter as the projections do: `DomainEventHandlerScopeTests` lists every handler of a domain event as one or the other, and fails for a handler that is not listed. The processor delivers what is left in `OccurredOnUtc` order. So a projection whose immediate dispatch failed (a handler error, or a handler cut short when its token is cancelled at `ImmediateDispatchTimeout`) is current again after the processor's next pass, if that delivery succeeds: within `OutboxPollingInterval` (5 s) while there has been authenticated activity in the last `InactivityThreshold` (5 minutes), once any older undelivered messages are through (normally none; a few minutes' worth just after a fresh demo seed). A delivery that fails in the outbox too is retried with backoff (2, 4, 8, 16 s) while the pass goes on to later messages, so those can then run before it; after the last attempt it is dead-lettered and its projection stays stale until a requeue or a read-model rebuild. Cancelling the caller's token after the commit cannot cause any of this, because the dispatch does not take that token. Two cases still skip the immediate dispatch and leave the event to the outbox: a caller whose services are disposed mid-dispatch (a Blazor circuit torn down when its tab closes), and, on an async provider (SQL Server, PostgreSQL), a token cancelled while the commit itself is in flight, which can make `base.SaveChangesAsync` throw although the server committed. Work a handler does after its own save with the caller's token (a second save, a follow-up read) is not covered: it can still be cut short by the caller

### Soft Delete

All aggregates support `SoftDelete(userId)` / `Restore(userId)`. The EF Core global filter `WHERE IsDeleted = false` hides soft-deleted records from all queries automatically.

Who may see a deleted record (roadmap 1.3, D30): only a holder of its type's delete permission (which also restores it), beside its read; for anyone else it is not found, like an id that does not exist. `RecordAccess.CanSeeDeleted…` says so per type, `WhereVisibleTo` applies it to the incident read model (the one read model that keeps deleted rows) and to aggregate queries that switch the SoftDelete filter off, and `AgencyRecordAccess` to deleted owners, so what hangs off a deleted record goes with it; a case follows its incident (`CaseVisibility`). Every soft-deletable entity is in `DeletedRecordCatalog` (`DeletedRecordCatalogTests`). A live record that points to a deleted one keeps its own read without the deleted record's number (report persons, an arrest's primary incident). Only a draft incident, arrest or citation can be deleted (D31); an issued citation is past draft. Two rulings apply the rule (2026-11-29): a NIBRS report state is not part of its source, so it stays in the NIBRS queue after its source is deleted and its deletion at the state is recorded by whoever could read the source were it not deleted (`WhereReadableDeletedOrNot`, D42); and a deleted record's actions are answered only to who may see it, and are not found for anyone else (D43).

### Record restrictions (roadmap 1.3, PR 4b)

An incident, arrest or citation can carry restrictions (`RecordRestrictions`: Juvenile now; Sensitive and Internal come with 4c, Sealed with 1.20). A restricted record is visible only to a user who holds the permission for each of its categories (`restricted.juvenile`, `restricted.sensitive`), or who took part in it; for anyone else it is not found, wherever it could surface. A case, and everything reached through a record, follows it.

- **Storage:** `RestrictedRecords` (a row per restricted record, with its flags) and `RecordAccessGrants` (a row per record, user and reason: author, contributor, investigator, task assignee). Neither is an aggregate and neither has query filters; only the persistence layer writes them.
- **The rule, in two places with one test:** the named global filter `QueryFilterNames.Visibility` on `Incident`, `Arrest`, `Citation` and `Case` (two correlated `EXISTS`, by record id), and `WhereRestrictionsAllow` inside `WhereVisibleTo` for the read models, involvements and NIBRS report states, which have no filters. A handler that switches filters off by name keeps `Visibility` on; a protective check reads past it with `ReadToDecide`, and a duty that must reach every record (a name merge) names it explicitly.
- **Juvenile is computed in the save.** `RecordRestrictionStamper` runs from `AppDbContext.SaveChangesAsync`, inside the save's transaction: it recomputes the flag of every record the save touched directly or through a subject, audits each change, and writes the grants. A failure fails the save, so no record is committed visible when it should be restricted. A contributor grant is given only for a record its user could see when the save began (D44).
- **System mode:** `SystemAccess.Begin()` (an `AsyncLocal` scope) switches the rule off for work done for the system: domain-event dispatch and its projections, the outbox processor, the rebuild, the restriction backfill at start-up and the demo seeder. Never begin it around anything that shows records to a user. Outside it, a context with no user sees no restricted record.
- **Repair:** the read-model rebuild recomputes every restriction and grant; a one-time start-up backfill does so for records from before restrictions.

What is built and what is left is in "As built (PR 4b, first part)" of `Documents/specs/1.3-permissions-remaining.md`.

### Optimistic Concurrency (`RowVersion`)

`AggregateRoot.RowVersion` is a `byte[]` updated to `Guid.NewGuid().ToByteArray()` on every `SaveChangesAsync` call (via `UpdateRowVersions`). EF Core uses this as a concurrency token. `OutboxMessage` also carries a `RowVersion` token used by `OutboxProcessor` to claim messages without duplicate processing.

---

## Data Flow: Creating an Arrest

```
User clicks "Add Arrest"
  └─ ArrestCreate.razor.SubmitAsync
      └─ ArrestService.CreateAsync(...)
          └─ ISender.Send(CreateArrestCommand)
              └─ [ValidationBehavior] validates command
              └─ CreateArrestHandler.Handle
                  ├─ ArrestFactory.Create(...) — new Arrest(), raises ArrestCreatedDomainEvent
                  ├─ _dbContext.Arrests.Add(arrest)
                  ├─ _dbContext.SaveChangesAsync() — persists Arrest + outbox message
                  ├─ Resolve requested incident associations
                  ├─ Create `IncidentArrestLink` records
                  └─ _dbContext.SaveChangesAsync()
                      ├─ Writes OutboxMessage(ArrestCreatedDomainEvent / link events) to DB
                      ├─ base.SaveChangesAsync() — commits changes atomically per save call
                      ├─ _domainEventDispatcher.DispatchAsync(...)
                      │   └─ Projection handlers update arrest and incident read models
                      └─ MarkDeliveredAsync(...) — marks the outbox rows of the delivered events processed
  └─ Nav.NavigateTo("/incidents/{record number}") — shows updated incident with new arrest
  [within 5 seconds] OutboxProcessor's next pass finds nothing of this save to deliver
      └─ Only an event the save did not finish (its dispatch failed, a handler left it to the outbox, or the process
         stopped before the mark) is still unprocessed; ArrestProjectionHandler then rewrites the row from the arrest
         as it stands
```

---

## Known Issues / Limitations

| Issue | Description |
|---|---|
| HTTP API is partial | `/api/v1` covers sign-in, incidents (list, search, read, create, save under the lock, lifecycle, delete and restore, readiness and duplicate checks, narratives), narratives, arrests (list, read, create, save under the lock, lifecycle, delete and restore, charges, incidents and narratives), citations (the same, with issuing and its checks, the charge statute, the printed notices and the description search), cases (the queues paged and searched, a case by its id or its incident, opening, assignment, status, suspension and closure with their approvals, screening, solvability, the activity log, tasks, and filings with the prosecutor and the packet), the allowed actions on an incident or arrest, names and locations (list, read, create, save under the lock, delete and restore; name matching; a name's profile and proposed updates; a name's and an arrest's photos and the licence scan), the property index and the property on an incident, lock takeover, the picklist and charge lookups (with whether given charges were in effect on an offense date, 1.2), agency settings, the print logo and new-agency setup (1.26), the client settings and user display names, the agency's modules (1.3), the record prints and list exports (1.7), and NIBRS (1.2: an incident's NIBRS view and its offense, victim and offender segments, cargo theft, the exceptional clearance, the Texas segments, an arrest's and a citation's arrestee report and link flag, recording the state's acceptance and deletion, and the work queue). The rest is planned in `Documents/specs/1.25-http-api-remaining.md`: merging, report persons and the home page. Per-agency client credentials for outside systems and full audit (1.4) are later work; the React screens' TypeScript types are generated from the committed OpenAPI snapshot (`web/openapi/v1.json`). The `Api` project is a skeleton host (middleware only, no endpoints) that is not deployed; the API is in `Modules.Records.UI`. |
| Dev seed users | `SeedDevelopmentUsersAsync` seeds hard-coded users only when the environment is Development. The public demo (`Demo:Enabled`, default on) is seeded in every environment by `DemoSeeder` from `Modules.Records.UI/Program.cs`, with its own demo accounts. A production deployment should provision real users explicitly (the optional first-Super bootstrap is `SuperUserBootstrapper`). |
