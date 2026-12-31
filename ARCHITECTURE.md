# Authority.Records — Architecture & Component Reference

**This file is a map** (about 30 KB): the overview, the solution structure, the runtime diagram, the
cross-cutting patterns and one write traced end to end. The detail of each project and area lives in the
files below; every heading that used to hold it is kept here with a one-line pointer, so a citation by
section name still lands. A feature's detail goes in its specification's "As built" section and the
relevant area map (`Documents/area-maps/`), not here. Read files by range: `grep -n '^#' <file>` first.

| Working on | Read |
|---|---|
| Where a project or folder fits | Overview, Solution Structure, Runtime Architecture (below) |
| Aggregates in general, domain events, policies, factories, value objects, `Name`, `Location`, `Narrative`, `Charge` | `Documents/architecture/domain.md` |
| `Incident` (and supervisor report review), `Arrest`, `Citation` | `Documents/architecture/incidents-arrests-citations.md` |
| `PropertyItem` and evidence custody | `Documents/architecture/property-and-evidence.md` (and `Documents/area-maps/evidence-property-custody.md`) |
| `Vehicle` | `Documents/architecture/vehicles.md` |
| `ProtectionOrder`, `Warrant` | `Documents/architecture/protection-orders-and-warrants.md` |
| Records release, victim pseudonyms, `CourtOrder` | `Documents/architecture/records-release-and-court-orders.md` |
| Records retention: the agency's schedule, a record's standing on it (`Retention/`, roadmap 1.20R) | `Documents/specs/1.20R-records-retention.md`, its "As built" section |
| `NibrsSubmission` | `Documents/architecture/nibrs-submission.md` (and `Documents/area-maps/nibrs-reporting.md`) |
| `Case`, its activity, tasks, screening, approvals | `Documents/architecture/cases.md` |
| A command, query, validator, read model, projection or pipeline behavior | `Documents/architecture/application.md` |
| An agency setting | `Documents/architecture/agency-settings.md` |
| Search across indices (`Modules.Records.Application/Search/`, roadmap 1.14) | `Documents/specs/1.14-search-across-indices.md`, its "As built" sections |
| The interface engine: connections to outside systems, connectors (`Interfaces/`, roadmap 1G.0) | `Documents/specs/1G.0-interface-engine.md`, its "As built" section (and `Documents/area-maps/interfaces.md`) |
| Lookups in state and national files: the ask, its log, the answer in memory (`Lookups/`, roadmap 1G.1) | `Documents/specs/1G.1-state-and-national-lookups.md`, its "As built" section (and `Documents/area-maps/state-lookups.md`) |
| EF Core, migrations, the outbox, domain event dispatching, jurisdiction services, dependency injection | `Documents/architecture/infrastructure.md` |
| Audit of requests, access audit, the output log | `Documents/architecture/audit.md` (and `Documents/area-maps/audit-access.md`) |
| Sign-in, sessions, roles, accounts, authorization | `Documents/architecture/identity-and-access.md` (and `Documents/area-maps/roles-assignments.md`) |
| A Blazor page, a UI service, the Blazor tenant provider, removed pages, components | `Documents/architecture/ui-host.md` |
| An `/api/v1` endpoint | `.claude/skills/http-api-conventions/references/as-built.md` (and that skill) |
| A React screen | `.claude/skills/frontend-conventions/references/as-built.md` (and that skill) |
| Tenancy, locks, the outbox's dual dispatch, soft delete, concurrency | Cross-Cutting Patterns (below) |
| Record restrictions | `Documents/architecture/record-restrictions.md` |
| How one write travels end to end | Data Flow: Creating an Arrest (below) |
| What is known to be missing | `Documents/architecture/known-issues.md` |

---

## Overview

Authority.Records is a law-enforcement records management system built with **.NET 10**, **EF Core** (PostgreSQL in production since roadmap 1.6D's cutover; SQLite for the tests; SQL Server was retired by 1.6D, which deleted its code in PR 7), and a server-hosted **Blazor UI implemented with Razor Components using Interactive Server render mode**. It follows a **Domain-Driven Design (DDD)** architecture with clean-layer separation, **CQRS** (Command/Query Responsibility Segregation) via MediatR, and an **Outbox pattern** for reliable domain event delivery.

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
- The authenticated HTTP API (`/api/v1`, roadmap 1.25) is in the same host and sends the same MediatR requests, for the React front end (decision D0), a field client, CAD and outside systems. See `.claude/skills/http-api-conventions/references/as-built.md`.
- The React front end (`web/`, served at `/app/` by the same host) calls only the HTTP API. Blazor pages and React screens run side by side until each module moves (`Documents/frontend-stack-decision.md`). See `.claude/skills/frontend-conventions/references/as-built.md`.
- `AppDbContext.SaveChangesAsync` writes aggregate changes and outbox messages atomically, then dispatches domain events in-process so projections update immediately.
- Hosted infrastructure services provide retry/replay and maintenance paths independent of the interactive request/circuit path.

---

## Project: `Modules.Records.Domain`

Moved to `Documents/architecture/domain.md#project-modulesrecordsdomain`.

### Aggregate Roots

Moved to `Documents/architecture/domain.md#aggregate-roots`.

#### `Incident`

Moved to `Documents/architecture/incidents-arrests-citations.md#incident`.

#### Supervisor report review (roadmap 1.1, `Documents/specs/1.1-report-approval.md`)

Moved to `Documents/architecture/incidents-arrests-citations.md#supervisor-report-review-roadmap-11-documentsspecs11-report-approvalmd`.

#### `Arrest`

Moved to `Documents/architecture/incidents-arrests-citations.md#arrest`.

#### `Citation`

Moved to `Documents/architecture/incidents-arrests-citations.md#citation`.

#### `Name`, `Location` and `Narrative`

Moved to `Documents/architecture/domain.md#name-location-and-narrative`.

#### `PropertyItem` (Master Property Index, roadmap 1.10)

Moved to `Documents/architecture/property-and-evidence.md#propertyitem-master-property-index-roadmap-110`.

#### Evidence custody (roadmap 1.11, `Documents/specs/1.11-evidence-custody.md`)

Moved to `Documents/architecture/property-and-evidence.md#evidence-custody-roadmap-111-documentsspecs111-evidence-custodymd`.

#### `Vehicle` (Master Vehicle Index, roadmap 1.9)

Moved to `Documents/architecture/vehicles.md#vehicle-master-vehicle-index-roadmap-19`.

#### `ProtectionOrder` (roadmap 1.18)

Moved to `Documents/architecture/protection-orders-and-warrants.md#protectionorder-roadmap-118`.

#### `Warrant` (roadmap 1.16)

Moved to `Documents/architecture/protection-orders-and-warrants.md#warrant-roadmap-116`.

#### `ReleaseRequest` and `VictimPseudonym` (roadmap 1.19)

Moved to `Documents/architecture/records-release-and-court-orders.md#releaserequest-and-victimpseudonym-roadmap-119`.

#### `CourtOrder` (roadmap 1.20 and 3.3)

Moved to `Documents/architecture/records-release-and-court-orders.md#courtorder-roadmap-120-and-33`.

#### `ReleaseCopy` (roadmap 1.19)

Moved to `Documents/architecture/records-release-and-court-orders.md#releasecopy-roadmap-119`.

#### `NibrsSubmission` (roadmap 1.15)

Moved to `Documents/architecture/nibrs-submission.md#nibrssubmission-roadmap-115`.

#### `Charge`

Moved to `Documents/architecture/domain.md#charge`.

#### `Case`

Moved to `Documents/architecture/cases.md#case`.

#### `CaseActivity`

Moved to `Documents/architecture/cases.md#caseactivity`.

#### `CaseTask`

Moved to `Documents/architecture/cases.md#casetask`.

#### `CaseSolvabilityAssessment` and screening

Moved to `Documents/architecture/cases.md#casesolvabilityassessment-and-screening`.

#### Suspension and closure approval

Moved to `Documents/architecture/cases.md#suspension-and-closure-approval`.

### Association Aggregates

Moved to `Documents/architecture/domain.md#association-aggregates`.

### Primitive Base Classes (`Common/Primitives/`)

Moved to `Documents/architecture/domain.md#primitive-base-classes-commonprimitives`.

### Domain Events (`DomainEvents/`)

Moved to `Documents/architecture/domain.md#domain-events-domainevents`.

### Policies (`Common/Policies/`)

Moved to `Documents/architecture/domain.md#policies-commonpolicies`.

### Specifications (`Common/Specifications/`)

Moved to `Documents/architecture/domain.md#specifications-commonspecifications`.

### Domain Invariants (`DomainInvariants/`)

Moved to `Documents/architecture/domain.md#domain-invariants-domaininvariants`.

### Domain Services (`Services/`)

Moved to `Documents/architecture/domain.md#domain-services-services`.

### Factories (`Factories/`)

Moved to `Documents/architecture/domain.md#factories-factories`.

### Value Objects (`ValueObjects/`)

Moved to `Documents/architecture/domain.md#value-objects-valueobjects`.

---

## Project: `Modules.Records.Application`

Moved to `Documents/architecture/application.md#project-modulesrecordsapplication`.

### Commands and Queries

Moved to `Documents/architecture/application.md#commands-and-queries`.

### Projection Handlers (Domain Event → Read Model)

Moved to `Documents/architecture/application.md#projection-handlers-domain-event--read-model`.

### Read Models (`ReadModels/`)

Moved to `Documents/architecture/application.md#read-models-readmodels`.

### DTOs (`DTOs/`)

Moved to `Documents/architecture/application.md#dtos-dtos`.

### Agency settings (`Configurations/Settings/`, roadmap 1.26)

Moved to `Documents/architecture/agency-settings.md#agency-settings-configurationssettings-roadmap-126`.

### Pipeline Behaviors (`Common/Behaviors/`)

Moved to `Documents/architecture/application.md#pipeline-behaviors-commonbehaviors`.

### Assembly Registration (`AssemblyReference.cs`)

Moved to `Documents/architecture/application.md#assembly-registration-assemblyreferencecs`.

---

## Project: `Shared.Infrastructure`

Moved to `Documents/architecture/infrastructure.md#project-sharedinfrastructure`.

### Persistence (`Persistence/`)

Moved to `Documents/architecture/infrastructure.md#persistence-persistence`.

#### `AppDbContext`

Moved to `Documents/architecture/infrastructure.md#appdbcontext`.

#### `AuthDbContext`

Moved to `Documents/architecture/infrastructure.md#authdbcontext`.

#### EF Core Configurations (`Persistence/Configurations/`)

Moved to `Documents/architecture/infrastructure.md#ef-core-configurations-persistenceconfigurations`.

### Outbox Pattern (`Outbox/`)

Moved to `Documents/architecture/infrastructure.md#outbox-pattern-outbox`.

#### `OutboxMessage`

Moved to `Documents/architecture/infrastructure.md#outboxmessage`.

#### `OutboxProcessor` (Background Service)

Moved to `Documents/architecture/infrastructure.md#outboxprocessor-background-service`.

#### `DomainEventTypeRegistry`

Moved to `Documents/architecture/infrastructure.md#domaineventtyperegistry`.

#### `DeadLetterQueueWriter` / `DeadLetterMessage`

Moved to `Documents/architecture/infrastructure.md#deadletterqueuewriter--deadlettermessage`.

#### `OutboxCleanupProcessor` / `OutboxCleanupService`

Moved to `Documents/architecture/infrastructure.md#outboxcleanupprocessor--outboxcleanupservice`.

### Audit Trail (`Audit/`)

Moved to `Documents/architecture/audit.md#audit-trail-audit`.

#### Access audit (roadmap 1.4)

Moved to `Documents/architecture/audit.md#access-audit-roadmap-14`.

#### Output log (prints and exports, roadmap 1.7)

Moved to `Documents/architecture/audit.md#output-log-prints-and-exports-roadmap-17`.

#### `AuditInterceptor`

Moved to `Documents/architecture/audit.md#auditinterceptor`.

#### Table name

Moved to `Documents/architecture/audit.md#table-name`.

### Identity (`Identity/`)

Moved to `Documents/architecture/identity-and-access.md#identity-identity`.

#### `ApplicationUser`

Moved to `Documents/architecture/identity-and-access.md#applicationuser`.

#### `RecordsUserClaimsPrincipalFactory`

Moved to `Documents/architecture/identity-and-access.md#recordsuserclaimsprincipalfactory`.

#### `HttpTenantProvider`

Moved to `Documents/architecture/identity-and-access.md#httptenantprovider`.

#### Server-side sessions (roadmap 1.5, `Documents/specs/1.5-session-and-password-hardening.md`)

Moved to `Documents/architecture/identity-and-access.md#server-side-sessions-roadmap-15-documentsspecs15-session-and-password-hardeningmd`.

### Domain Event Dispatching (`DomainEvents/`)

Moved to `Documents/architecture/infrastructure.md#domain-event-dispatching-domainevents`.

### Jurisdiction Services (`Jurisdiction/`)

Moved to `Documents/architecture/infrastructure.md#jurisdiction-services-jurisdiction`.

### Dependency Injection (`DependencyInjection.cs`)

Moved to `Documents/architecture/infrastructure.md#dependency-injection-dependencyinjectioncs`.

---

## Project: `Modules.Records.UI`

Moved to `Documents/architecture/ui-host.md#project-modulesrecordsui`.

### Service Layer (`Services/`)

Moved to `Documents/architecture/ui-host.md#service-layer-services`.

### Tenant Provider (`BlazorTenantProvider`)

Moved to `Documents/architecture/ui-host.md#tenant-provider-blazortenantprovider`.

### Pages

Moved to `Documents/architecture/ui-host.md#pages`.

#### Removed pages and their addresses (`Endpoints/ClassicRedirects.cs`)

Moved to `Documents/architecture/ui-host.md#removed-pages-and-their-addresses-endpointsclassicredirectscs`.

#### `IncidentDetails.razor`

Moved to `Documents/architecture/ui-host.md#incidentdetailsrazor`.

#### Cases

Moved to `Documents/architecture/ui-host.md#cases`.

#### `ArrestDetails.razor` / `CitationDetails.razor`

Moved to `Documents/architecture/ui-host.md#arrestdetailsrazor--citationdetailsrazor`.

### Components (`Components/`)

Moved to `Documents/architecture/ui-host.md#components-components`.

### HTTP API (`Api/`, roadmap 1.25)

Moved to `.claude/skills/http-api-conventions/references/as-built.md#http-api-api-roadmap-125`.

### React front end (`web/`, `Endpoints/WebAppEndpoints.cs`)

Moved to `.claude/skills/frontend-conventions/references/as-built.md#react-front-end-web-endpointswebappendpointscs`.

### Authentication Pages

Moved to `Documents/architecture/identity-and-access.md#authentication-pages`.

### Authorization (`Authorization/`)

Moved to `Documents/architecture/identity-and-access.md#authorization-authorization`.

---

## Cross-Cutting Patterns

### Multi-Tenancy

Every `AggregateRoot` that implements `IMultiTenant` has a `JurisdictionId` property. EF Core global query filters automatically scope all queries to `WHERE JurisdictionId = @CurrentTenantId`. The current tenant is resolved from the `jurisdiction` cookie claim: by `BlazorTenantProvider` for pages and circuits, by `HttpTenantProvider` for `/api` requests; an outside system's request (`/api/v1/systems`, roadmap 1G.0) has its key's, by `SystemsTenantProvider`. The agency filters ask `ITenantProvider.GetAgencyId()`: for `/api` the session's active agency (classic B0), for pages and circuits the classic header's choice.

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
- **An event the immediate dispatch delivered is marked processed, and the outbox processor delivers only the rest** (`AppDbContext.MarkDeliveredAsync`, after the dispatch): the event the dispatch failed on and every event after it in that save, an event a handler left to the outbox, an event delivered in another jurisdiction's scope than its outbox row names (a notice for a record saved by work that reaches across tenants, or from a scope with no tenant: its handlers cannot see the record and leave its row alone without failing), and every event of a save whose process stopped before the mark. Until 2026-11-29 the processor delivered every event a second time, minutes late under write load; the read models no longer need that, since each writes its row from the record as it stands and looks again after writing. The mark is one statement on the rows nobody has claimed (`ProcessedOnUtc` and `ProcessingStartedOnUtc` both null), with a new `RowVersion`: a row the processor took in the meantime stays the processor's, and a claim the processor makes with a row as it read it before the mark is refused. If the mark cannot be written the save still succeeds, and the processor delivers those events again. **A handler whose work reaches outside the saving user's scope says so.** The immediate dispatch runs in the scope of whoever saved (in a request, the query filters are that user's agency), while the processor runs with no user and sees the whole jurisdiction. Every projection reads the record it is given past the agency filter, so it does the same work either way. The NIBRS report tracker does not: it works one agency at a time through that agency's own filters, so when an event names a record it cannot place in the request's agency (a merge that moves the person of another agency's arrest), it calls `DomainEventDelivery.LeaveToOutbox()`; the event's row stays unprocessed and the processor's delivery does the other agency's share. A new handler that reads through the agency filter must do the same, or read past the filter as the projections do: `DomainEventHandlerScopeTests` lists every handler of a domain event as one or the other, and fails for a handler that is not listed. The processor delivers what is left in `OccurredOnUtc` order. So a projection whose immediate dispatch failed (a handler error, or a handler cut short when its token is cancelled at `ImmediateDispatchTimeout`) is current again after the processor's next pass, if that delivery succeeds: within `OutboxPollingInterval` (5 s) while there has been authenticated activity in the last `InactivityThreshold` (5 minutes), once any older undelivered messages are through (normally none; a few minutes' worth just after a fresh demo seed). A delivery that fails in the outbox too is retried with backoff (2, 4, 8, 16 s) while the pass goes on to later messages, so those can then run before it; after the last attempt it is dead-lettered and its projection stays stale until a requeue or a read-model rebuild. Cancelling the caller's token after the commit cannot cause any of this, because the dispatch does not take that token. Two cases still skip the immediate dispatch and leave the event to the outbox: a caller whose services are disposed mid-dispatch (a request still running when its closing Blazor circuit stops waiting for it, see `CircuitRequests`), and, on an async provider (PostgreSQL), a token cancelled while the commit itself is in flight, which can make EF Core's save (`AppDbContext.WriteAsync`) throw although the server committed. Work a handler does after its own save with the caller's token (a second save, a follow-up read) is not covered: it can still be cut short by the caller

### Soft Delete

All aggregates support `SoftDelete(userId)` / `Restore(userId)`, except that an attachment is taken off its record only with a reason (`Attachment.Remove`, roadmap 1.8). The EF Core global filter `WHERE IsDeleted = false` hides soft-deleted records from all queries automatically.

Who may see a deleted record (roadmap 1.3, D30): only a holder of its type's delete permission (which also restores it), beside its read; for anyone else it is not found, like an id that does not exist. `RecordAccess.CanSeeDeleted…` says so per type, `WhereVisibleTo` applies it to the incident read model (the one read model that keeps deleted rows) and to aggregate queries that switch the SoftDelete filter off, and `AgencyRecordAccess` to deleted owners, so what hangs off a deleted record (its narratives, people, photos and attachments) goes with it; a case follows its incident (`CaseVisibility`). Every soft-deletable entity is in `DeletedRecordCatalog` (`DeletedRecordCatalogTests`). A live record that points to a deleted one keeps its own read without the deleted record's number (report persons, an arrest's primary incident). Only a draft incident, arrest or citation can be deleted (D31); an issued citation is past draft. Two rulings apply the rule (2026-11-29): a NIBRS report state is not part of its source, so it stays in the NIBRS queue after its source is deleted and its deletion at the state is recorded by whoever could read the source were it not deleted (`WhereReadableDeletedOrNot`, D42); and a deleted record's actions are answered only to who may see it, and are not found for anyone else (D43).

### Record restrictions (roadmap 1.3, PR 4b and 4c)

Moved to `Documents/architecture/record-restrictions.md#record-restrictions-roadmap-13-pr-4b-and-4c`.

### Field protection (roadmap 1.6 D13; built by 1G.0 PR 2)

A value that must not be readable in the database is encrypted through `IFieldProtector` (`Shared.Infrastructure/Security/`): AES-256-GCM under the current field key, the key id and a fresh nonce stored with the value, bound to its place by a context string, so a value copied to another row does not open. Keys are generated, kept in the accounts database (`FieldKeys`) wrapped by Data Protection, kept by id after rotation, and never configured by the host; a read that cannot be done fails closed and names the key only. Keyed digests (`DigestAsync`) come from a separate key that does not rotate. Used by the interface engine's message content (`Documents/specs/1G.0-interface-engine.md`, "As built: PR 2"); 1.6 PR 3a uses the same ring for Social Security numbers.

### Optimistic Concurrency (`RowVersion`)

`AggregateRoot.RowVersion` is a `byte[]` updated to `Guid.NewGuid().ToByteArray()` on every `SaveChangesAsync` call (via `UpdateRowVersions`). EF Core uses this as a concurrency token. `OutboxMessage` also carries a `RowVersion` token used by `OutboxProcessor` to claim messages without duplicate processing.

---

## Data Flow: Creating an Arrest

```
User clicks "Create arrest" on /app/arrests/new (from an incident's "Add arrest": ?incident=<id>)
  └─ POST /api/v1/arrests (ArrestApiEndpoints.CreateAsync)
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
                      ├─ WriteAsync() (EF Core's own save) — commits changes atomically per save call
                      ├─ _domainEventDispatcher.DispatchAsync(...)
                      │   └─ Projection handlers update arrest and incident read models
                      └─ MarkDeliveredAsync(...) — marks the outbox rows of the delivered events processed
  └─ The screen opens the new arrest (/app/arrests/{id}), with a way back to the incident it came from
  [within 5 seconds] OutboxProcessor's next pass finds nothing of this save to deliver
      └─ Only an event the save did not finish (its dispatch failed, a handler left it to the outbox, or the process
         stopped before the mark) is still unprocessed; ArrestProjectionHandler then rewrites the row from the arrest
         as it stands
```

---

## Known Issues / Limitations

Moved to `Documents/architecture/known-issues.md#known-issues--limitations`.
