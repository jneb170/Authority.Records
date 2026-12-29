# Domain project (`Modules.Records.Domain`)

Detail moved from `ARCHITECTURE.md` on 12 December 2026, its text unchanged except that a "see … above/below" now names the file it points to: the domain project: aggregate roots in general, `Name`, `Location`, `Narrative`, `Charge`, association aggregates, primitives, domain events, policies, specifications, invariants, services, factories and value objects. `ARCHITECTURE.md` is the map; it keeps every heading below with a pointer to it here. A feature's own detail goes in its specification's "As built" section and the area map (`Documents/area-maps/`); this file records the parts below as they stand.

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

#### `Name`, `Location` and `Narrative`

- Master-index aggregates shared across an agency's reports. Each inherits `LockableAggregateRoot<T>`, so each is edited under the same pessimistic lock as an incident. `Narrative` is attached to a record through `NarrativeLink`.
- `Location` has a kind (street address, intersection, named place, described place, coordinates only), which decides the fields it needs (`LocationRules`). It is created by `LocationFactory` only and holds its other names as child rows (`LocationPlaceName`). Its point is two numbers with a source; where a point is written as text, `GeoCoordinates` makes it from them. `LegacyCoordinatesText` holds text from before the numbers that nothing could read as a point. Roadmap 1.12's specification, "As built".
- `NarrativeTemplate` (roadmap 2.4) is not one of them: it is agency-owned (`IAgencyOwned`, so the agency query filter applies), with a name, an optional list of NIBRS offense codes and plain text, switched off rather than deleted. Requests are in `Narratives/Templates/NarrativeTemplateRequests.cs` (managed with `admin.picklists`; the writer's `for-report` read needs `picklist.read`), the routes under `/api/v1/narrative-templates`. Its text never reaches an audit row (`AuditMask.Omit`; the event carries the name only, scrubbed as typed text). The React picker (`NarrativeTemplatePicker`) inserts a template into a new narrative at the cursor and never replaces text; the incident passes its NIBRS offense codes. The region's, roles' and people's own templates: 3.11's specification, "As built: PR 13a".

#### `Charge`

- Reference-data aggregate used by incidents, arrests, and citations through explicit link records.
- Tracks charge catalog fields such as `OffenseName`, `UcrCode`, `ChargeLevel`, `IsCitationEligible`, and activation state.
- Charges are intentionally queried directly from the write model today; there is no dedicated `ChargeReadModel`.
- This is a deliberate trade-off because charges currently behave more like shared catalog/master data than workflow-heavy record aggregates.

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

**Citation events** (among others): `CitationCreatedDomainEvent`, `CitationDetailsUpdatedDomainEvent`, `CitationIssuedDomainEvent`, `CitationCorrectedDomainEvent` (a change saved after issue, with its reason), `CitationSoftDeletedDomainEvent`, `CitationRestoredDomainEvent`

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
- `IncidentClosePolicy` — asks `IJurisdictionRulesService`, for the incident's own jurisdiction and agency, whether its arrests must be closed first
- `ArrestClosePolicy` — checks `IsFinalized` if that rule is on
- `CitationClosePolicy` — refuses every close if the citation rule is on; nothing can switch it on (roadmap 3.11, "The citation close rule waits for closing citations")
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
