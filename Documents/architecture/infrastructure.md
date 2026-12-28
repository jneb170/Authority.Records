# Infrastructure project (`Shared.Infrastructure`)

Detail moved from `ARCHITECTURE.md` on 12 December 2026, its text unchanged except that a "see … above/below" now names the file it points to: the infrastructure project: persistence, the outbox, domain event dispatching, jurisdiction services and dependency injection. `ARCHITECTURE.md` is the map; it keeps every heading below with a pointer to it here. A feature's own detail goes in its specification's "As built" section and the area map (`Documents/area-maps/`); this file records the parts below as they stand.

## Project: `Shared.Infrastructure`

Cross-cutting infrastructure. Depends on both domain and application layers.

### Persistence (`Persistence/`)


#### `AppDbContext`

Central EF Core `DbContext` for all domain entities and read models. Key design decisions:

- **Registered as `Transient`** — each MediatR handler receives its own `DbContext` instance, preventing interactive server circuit concurrency conflicts between simultaneous user actions. This intentionally differs from the usual ASP.NET Core scoped `DbContext` default.
- **A service that lives as long as a circuit takes a context per call** from `IApplicationDbContextFactory` (`await using var lease = factory.Create()`) rather than holding an injected one: an injected context lives as long as the service, and two calls the circuit makes at once would share it. SQLite hid this, because its async calls finish synchronously; on PostgreSQL the second call throws (roadmap 1.6D). `JurisdictionConfigurationRepository`, `EfArrestRepository`, `EfCitationRepository` and `JurisdictionRulesService` work this way. The accounts context (`AuthDbContext`, scoped too) the same way: the services the handlers read users and agencies through (`UserLookupService`, `UserDirectory`, `AgencyNameLookup`, `CaseAssigneeDirectory`, `DemoAccountDirectory`) take one per call from `AccountsContextLease`, never the scope's `UserManager`, whose store holds the scope's context. So do the administration services (`UserManagementService`, `AgencyManagementService`, `JurisdictionManagementService`): each call takes one lease, whose `Users` is a user manager on the lease's context, so a user's stamp, roles and agencies are written on one context, in the method's order (separate saves, as before). `Users` is raw Identity with none of the administration rules: another user's account changes only through `IUserManagementService`. A validator that reads the database takes a context per validation from `IApplicationDbContextFactory`, since validators are scoped. `ScopedContextHolderTests` fails the build when a registered service holds the scope's accounts context or `UserManager` (any lifetime), when a scoped one holds a records context (directly or through a transient it keeps), or when a component injects either; its allow-list names the sign-in pieces that run one request at a time, with the reason.
- **A closing circuit waits for its requests before Blazor disposes its scope** (roadmap 1.6D). The scope owns every transient context it handed to a handler, and Blazor disposes it when a tab closes without waiting for the work the page started: on PostgreSQL that closed a connection under a running reader (a disposed context, or Npgsql stream and message errors, with the connection back in the pool while the reader was still on it). The UI host's `ISender` is `CircuitTrackingSender`, which counts each request in the scope's `CircuitRequests`; `CircuitCloseHandler` (which Blazor awaits before it disposes the scope) closes it, so the circuit's new requests are refused as cancelled (Blazor ignores a cancelled component task) while requests sent from inside a running one still run, and waits for the running ones, up to `CircuitRequests.DrainTimeout` (30 s, the command timeout). They are not cancelled: a save started before the tab closed finishes. A refused request never reaches the pipeline, so it has no audit row, as one sent after the scope's disposal had none before. Pages and services send through `ISender`, never `IMediator` or `IPublisher`, which would not be counted (`CircuitRequestsTests`).
- **An HTTP request's scope waits for its requests too** (roadmap 1.6D). A prerendered page does not always wait for its components: the not-found page re-executed for a 404 (`UseStatusCodePagesWithReExecute`, in a scope of its own) returned while the layout's maintenance notice was still reading the agency's settings, and ASP.NET Core disposed the scope under it. The connection went back to the pool mid-read and poisoned the next requests ("another read operation is pending" on an `AgencyConfiguration` read, an index out of range inside Npgsql): the intermittent start-up failure of the PostgreSQL smoke and the crawl, worst right after a fresh start, when every first query is slow. `RequestScopeDrainMiddleware`, right after the status pages so that it runs in the re-executed page's scope as well as the request's, closes the scope's `CircuitRequests` when the pipeline completes or throws and waits for the running requests, up to the same timeout. Closed, not only waited on: a component sends its requests one after another, and the next could start between the wait and the disposal. So the exception handler re-executes the error page in a scope of its own (`CreateScopeForErrors`), which the middleware drains in turn. `RequestScopeDrainTests` covers it in a pipeline of the same order and through the host's own, with the real not-found page.
- **`SaveChangesAsync` override** implements the outbox pattern:
  1. `UpdateRowVersions()` — stamps `RowVersion` on all modified entities with that property
  2. `AssignSqliteRecordNumbers()` — assigns record numbers under SQLite
  3. Collects `DomainEvents` from all tracked `AggregateRoot` entities in `Added/Modified/Deleted` state
  4. Writes each event as an `OutboxMessage` row and as an audit row (`AuditLogReadModel`, see Audit Trail)
     - Also writes one `OutboxMessage` row, with no audit row, for each name, incident, arrest, citation, location or narrative the save gives a new content version: a `RecordContentChangedDomainEvent<T>` notice for the record's read model, not an event of the aggregate (see "Record versions")
  5. Calls EF Core's own save (`WriteAsync`: the base class's `SaveChangesAsync(bool, CancellationToken)`, called directly) — commits entity changes, outbox messages and audit rows atomically
  6. Clears domain events from entities
  7. Calls `_domainEventDispatcher.DispatchAsync` — synchronous in-process dispatch for immediate projection consistency, one event at a time, with a token of its own, cancelled after `ApplicationMaintenanceOptions.ImmediateDispatchTimeout` (30 s per event), and never the caller's: the transaction has committed, so a caller that gives up now (a browser aborting its fetch, a proxy timeout) must not leave the read models behind the write. The dispatch still awaits its handlers: a handler ends early only where it observes that token (between database commands; on SQLite a command waiting on a locked database ends at the provider's command timeout), and a handler's own save starts a dispatch with a timeout of its own. When an event fails (a handler error, or its timeout), the failure is logged and that event and the ones after it are left to the outbox rather than dispatched out of order, since a later event's handler may read what the failed one should have written (see "Outbox + Synchronous Dual Dispatch")
  8. Marks the outbox rows of the events it delivered as processed (`MarkDeliveredAsync`): one statement, on rows the outbox processor has not claimed, and never a failure of the save. The event the dispatch failed on and those after it, and an event one of whose handlers called `DomainEventDelivery.LeaveToOutbox()`, keep their rows unprocessed for the processor, and so does an event delivered in another jurisdiction's scope than its row names, and every event of a save made inside a transaction its caller opened (not committed yet, so its handlers could not see it), unless it is a shared save (`ISharedSaveScope`, 4.13 PR 9a), which keeps its events and delivers them once after its commit (see "Outbox + Synchronous Dual Dispatch")

  `SaveChanges()` runs the same steps. EF Core's overloads that take `acceptAllChangesOnSuccess` would skip all of them, and the evidence guard, review freeze, custody digests and restriction stamping besides, so `AppDbContext` refuses them with an `InvalidOperationException` before anything is written (owner, 11 December 2026, `Documents/rulings/1.11.md`; `SaveOverloadTests`). `AuthDbContext` has no save steps of its own: its account audit is an EF interceptor, which runs on every overload.

- **Every `DateTime` property has a kind, decided by its name** (`DateTimeKindConvention`, called from `OnModelCreating` of both contexts on every provider). A name ending in `Utc`, or one of `CreatedAt`, `ModifiedAt`, `OccurredOn` and `IncidentOccurredOn`, is a UTC instant and is read back as `DateTimeKind.Utc`. A name in the convention's `LocalNames` (agency wall-clock times such as `ArrestedAt`, and calendar dates such as `DateOfBirth`) is read back as `Unspecified`. Any other name stops the model from building, so a new timestamp has to be put in one group. PostgreSQL stores the two in different column types and refuses the wrong kind.
- **The entity configurations are written for PostgreSQL** (since 1.6D PR 7): `RecordNumber` is an identity column with its start value (`UseIdentityByDefaultColumn`, `HasIdentityOptions`), index filters are PostgreSQL SQL (which SQLite reads too), and `RowVersion` is a concurrency token the application fills on every provider (`UseApplicationRowVersions`, `UpdateRowVersions`). `ApplySqliteOverrides`, for the tests only, restates what SQLite cannot follow: application-assigned record numbers (`AssignSqliteRecordNumbers`) and no filtered `IncidentNum` index. `PostgresModelTests` fails for a SQL Server form (a bracketed or numeric-boolean filter, a SQL Server column type, an identity column that would start at 1). PostgreSQL (`DefaultDatabaseProvider=Postgres`) is what the image runs since the cutover (1.6D PR 6) and is tested in CI on a real server: `PostgresDatabaseStartup`, called from `Program.cs`, waits for the server, then migrates both databases with the PostgreSQL migration sets (the only sets). SQLite, for the tests, builds its schema from the model (`EnsureCreated`); see `Documents/specs/1.6D-postgresql.md`.

- **Global query filters** applied automatically to all `AggregateRoot`-derived entities:
  - Soft delete: `WHERE IsDeleted = false`
  - Multi-tenancy: `WHERE JurisdictionId = @CurrentTenantId` (agency-owned aggregates, `IAgencyOwned`, are also filtered by agency)

#### `AuthDbContext`

Separate EF Core context for ASP.NET Core Identity tables (`ApplicationUser`, roles, claims), the audit trail's keys and chain heads (1.4 PR 5), and the server-side sessions (`UserSessions`, roadmap 1.5). Registered as the default Scoped lifetime.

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

Background service that deletes processed outbox messages older than a configurable retention period, and dead letters queued again longer ago than it (`OutboxCleanupOptions`: 7 days, a pass at the start and every 6 hours), in batches that each commit. A message that was not delivered, and a dead letter not queued again, is never deleted by age.

### Domain Event Dispatching (`DomainEvents/`)

`MediatRDomainEventDispatcher` wraps `IMediator.Publish`. Called by `AppDbContext.SaveChangesAsync` after a successful save to dispatch events synchronously, and by `OutboxProcessor` for background delivery.

### Jurisdiction Services (`Jurisdiction/`)

`JurisdictionRulesService` — the two close rules, asked with a record's own jurisdiction and agency and read through the settings' layers (`AgencySettings.ReadOf`, roadmap 3.11 PR 4a), whoever is signed in:
- `MustCloseAllArrests` — an arrest closes only when it is final, and an incident only when its arrests are closed
- `MustCloseAllCitations` — as it stands, refuses to close any citation; nothing can switch it on (`Documents/specs/3.11-customization-layers.md`, "The citation close rule waits for closing citations")

`JurisdictionConfigurationRepository` — EF Core repository for `JurisdictionConfiguration`, for the Google Maps key alone: seven of the table's other columns moved to `JurisdictionSettings` rows (roadmap 3.11 PR 4a), and all eight are dropped (PR 4b-2).

### Dependency Injection (`DependencyInjection.cs`)

`AddInfrastructure(IConfiguration)` registers all infrastructure services. Notable registrations:

| Service | Lifetime | Notes |
|---|---|---|
| `AuditInterceptor` | Scoped | Stamps created and modified fields; added to `AppDbContext` |
| `AuditRowMacInterceptor` | Singleton | MACs every audit row as it is saved (1.4 PR 5a); added to `AppDbContext` |
| `AuditKeyRing`, `AuditEpochService`, `AuditChainSealer`, `AuditChainVerifier` | Singleton | The audit key ring and the chains; the sealer and the verifier also run as hosted services |
| `AuditIdentifierKeyRing`, `AuditUserNameKeyRing`, `AuditCustodyKeyRing`, `IAuditIdentifierTokenizer`, `IAuditIdentifierTokenLookup` | Singleton | Identifier tokens (1.4 PR 5b, `AddAuditIdentifierTokens`): the identifier key, the user-name key, the keyed tokenizer in place of the keyless one, and the investigator's lookup; and the custody key of evidence custody digests (1.11, D21), which `AppDbContext` takes |
| `AppDbContext` | Transient | Each MediatR handler gets its own |
| `AuthDbContext` | Scoped | ASP.NET Identity |
| `ISessionStore`, `ISessionLimits` | Singleton | Server-side sessions (roadmap 1.5): `SessionStore`, and `AgencySessionLimits` in place of `AddRecordsIdentity`'s `DefaultSessionLimits` |
| `SessionValidator` | Scoped | Whether a principal's session is refused, open or locked; used by `SessionStateMiddleware`, the circuit's revalidation and the session gate |
| `ISessionGate`, `SessionReauthenticator` | Scoped | The idle lock (roadmap 1.5 PR 3a): `SessionGate` in place of the application's `NoSessionGate`, and the unlock and re-authentication rule |
| `IApplicationDbContext` | Transient | Delegate to `AppDbContext` |
| `ITenantProvider` | Scoped | `HttpTenantProvider` (in the UI host: `BlazorTenantProvider` for pages and circuits, `HttpTenantProvider` for `/api` requests, `SystemsTenantProvider` for those under `/api/v1/systems`) |
| `IDomainEventDispatcher` | Scoped | `MediatRDomainEventDispatcher` |
| `OutboxProcessor`, `OutboxCleanupService` | Hosted Service | Background loops |
| `ILifecyclePolicy<T>` | Scoped | One per aggregate type, wraps `IClosePolicy<T>` |
| `IClosePolicy<T>` | Scoped | `CompositeClosePolicy` wrapping aggregate-specific policies |
| `IModificationContext` | Scoped | `UserModificationContext` (userId from `ITenantProvider`) |
| `DomainEventTypeRegistry` | Singleton | Scans domain assembly once |
