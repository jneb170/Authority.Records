# Core files digest

Four files that reviewers and builders read again and again (the context audit of December 2026
counted 64 reads of `AppDbContext.cs` by 25 readers, 42 of `AgencyScopeExtensions.cs` by 16). They are
large (34 to 78 KB). Read the range you need from this page, not the file from the top.

**Line numbers are as of `96fa5eb` (9 December 2026; `scripts/check-area-maps.py` checks every range and member named here and in `Documents/area-maps/`) and drift.** The member names do not. To find a
member now: `grep -n 'MemberName' <file>`, then read about 60 lines from there (Read with `offset` and
`limit`, or `sed -n 'A,Bp'`). If you change one of these files in a way that moves a member by more than
a screen, update the ranges here in the same PR.

## `Shared.Infrastructure/Persistence/AppDbContext.cs` (1,578 lines)

The one EF Core context for records. **Transient**: every MediatR handler gets its own (do not make it scoped).
A `partial` class; the visibility filters are in `AppDbContext.Visibility.cs` (276 lines).

| Lines | Member | What it is |
|---|---|---|
| 31-60 | fields, `CurrentTenantId`, `IsAgencyScoped`, `CurrentAgencyId` | Tenant and agency the context works for. `IsAgencyScoped` is false for background work (seeding, lock cleanup, the outbox processor): jurisdiction-wide. |
| 210-242 | `Detach`, `CopyValues`, `DetachAllTracked`, `SetCommandTimeout`, `AddedRowIsInDatabaseAsync`, `TouchConcurrencyToken` | Small helpers the application layer reaches through `IApplicationDbContext`. |
| 244-286 | constructors, `_recordAccess`, `_custodyKeys` | The public constructor takes options, tenant provider, domain event dispatcher, and optional logger, user lookup, record access context, organization, maintenance options, identifier tokenizer and custody key ring (1.11, D21: without it the context saves no custody event). |
| 289-320 | `StampOwningUnits` | Gives a new unit-owned row its owning unit. |
| 325-370 | `IsRestrictionRace`, `IsCustodySequenceRace`, `OnRestrictionTable`, `IsUniqueViolation` | Turns a race on the restriction tables, or two custody events taking one sequence number of an evidence item (1.11, D9), into a concurrency conflict ("read it again and retry"). |
| 435-511 | `ReadScope`, `VisibilityAccess`, `SavingUsersAccess`, `SafeAgencyId` | The `RecordAccess` snapshot the filters and the stamper read. |
| 538-580 | `SaveStampsAsync`, `WriteAsync`, `SaveChanges`, `ExemptNextSaveFromReviewFreeze` | The stamps' save and EF Core's own write (`WriteAsync`: the base class's `acceptAllChangesOnSuccess` overload, called directly); the sync save; EF Core's `acceptAllChangesOnSuccess` overloads refused, since they would skip the pipeline (owner, 11 December); a one-shot exemption from the review freeze. |
| **601-800** | **`SaveChangesAsync`** | **The write pipeline, in order:** the evidence append-only guard (1.11, D6) -> review freeze (incident, arrest) -> `UpdateContentVersions` -> `UpdateRowVersions` -> `AssignSqliteRecordNumbers` -> `StampOwningUnits` -> `UnitDefaultRestrictions.ApplyAsync` -> audit and outbox rows for the domain events (a custody event's row with its keyed digest, 1.11 D21: `StampCustodyDigestAsync`; a custody event the guard saw added with no such row refuses the save) -> `StampChangeRows` -> `RecordRestrictionStamper.Collect`, then (own transaction when it touched restrictions) `WriteAsync` + `RecordRestrictionStamper.ApplyAsync` + commit -> clear events -> `DispatchCommittedEventsAsync` + `MarkDeliveredAsync`. |
| 808-960 | `CompleteNotedChangesAsync`, `ImmediateDispatchTimeoutOrDefault`, `DispatchCommittedEventsAsync`, `MarkDeliveredAsync` | In-process dispatch after the commit; the outbox processor delivers only what this could not. Read-model handlers must be idempotent. |
| 962-1001 | `StampCustodyDigestAsync`, `CustodyEntries` | Roadmap 1.11, D21: adds the custody event's digest, key id and format version to its change row (`CustodyDigest`), the save's events and items read from the tracker once; refuses the save with no custody key. |
| 1003-1137 | `StampChangeRows`, `ResolveAuditAgencyId`, `TryGetActorAgencyId`, `ResolveAgencyScope`, `TryGetCurrentTenantId`, `TryGetCurrentUserId`, `ResolveActorDisplayNamesAsync` | Who is acting, in which agency; the audit row names the user executing the save, never the aggregate's `CreatedBy`/`ModifiedBy`. |
| 1146-1182 | `AssignSqliteRecordNumbers` | Record numbers on SQLite (tests); PostgreSQL uses identity columns. |
| 1205-1266 | `UpdateContentVersions`, `ContentChangedNotice`, `UpdateRowVersions` | Content version and row version stamps. |
| 1269-1347 | `OnModelCreating`, `ApplySqliteOverrides`, `UseApplicationRowVersions` | Model build; SQLite-only overrides. |
| **1355-1406** | **`ApplyGlobalFilters`**, `ApplyReportFactFilters` | **The global query filters on every `AggregateRoot`:** `SoftDelete` (`IsDeleted`), `Jurisdiction` (tenant), `Agency` (`IAgencyOwned`, skipped when not agency-scoped). Named in `QueryFilterNames`. |
| 1408-1578 | `ApplyJurisdictionConfiguration`, `AppendFilterExpression` | `JurisdictionConfiguration` mapping; filter expression helper. |

`AppDbContext.Visibility.cs`: `ApplyVisibilityFilters` (24; a case's restrictions through `CaseRestrictionsAllow`, its
incident's unit or its assigned unit), `ApplyNameVisibilityFilter` (61), the placeholder methods `InReadScope`,
`RestrictionsAllow`, `CaseRestrictionsAllow`, `Lacks`, `WithinUnits` (220-227: they throw, and the `InlineVisibility`
visitor at 234 swaps them for the real expression before translation).

## `Modules.Records.Application/Common/Extensions/AgencyScopeExtensions.cs` (785 lines)

`internal static class`. Limits a query to what the current user may see (`RecordAccess`): the active agency,
the record types the user can read, deleted records only for those who may see them (D30), restrictions
(`WhereRestrictionsAllow`) and read scope (`WhereInReadScope`). Take the access once per query: `var access = db.Access;`.

| Lines | Member | What it is |
|---|---|---|
| 28-125 | `WhereVisibleTo` for the read models (incident 28, arrest 40, citation 46, case 56, involvement 72, name 110, location 124) and `ReadAsNamedOnOrder` (120) | The read-model overloads: type not readable or agency empty -> `Where(_ => false)`. |
| 128-286 | `WhereVisibleTo` for aggregates (protection order 128, warrant 137, incident 144, arrest 157, citation 170, name 187, location 197, narrative 208, NIBRS report state 222) and `WhereReadableDeletedOrNot` (incident 258, arrest 268, citation 278) | Aggregate overloads; `WhereReadableDeletedOrNot` is for queries that switch the SoftDelete filter off. |
| 288-391 | `WhereVisibleTo` for `ReleaseRequest` (290), `VictimPseudonym` (299), `CourtOrder` (308), `EvidenceItem` (324, roadmap 1.11 D23/D24: `evidence.read`'s scope through `EvidenceInScope` (348), and a restricted report's item only for a holder of `evidence.custody` or one who qualifies for the report), `WhereEvidenceReportAllows` (384: that report test, a sealed report never qualified for by a role; also for another user an act names) | Later modules. |
| 401-573 | `WhereRestrictionsAllow<T>` (401, 415), `WhereCaseRestrictionsAllow<T>` (427: a case by its incident's unit or its assigned unit), `RecordAllows` (444, 471; `sealedByNoRole` skips `SeesEveryRestriction`'s short-cut for evidence), `UnitOf` (450), `Lacks` (500), `InlineLacks` visitor (507) | Restriction check; `Lacks` is a placeholder the visitor replaces before EF translates. |
| 576-663 | `WhereNameAllows` (576), `HiddenNamesAsync` (586), `NameAllows` (606), `RecordSeen` (623), `RecordInScope` (629), `InlineRecordSeen` (635), `ReplaceParameter` (660) | Names hidden because of the records they appear on. |
| 676-785 | `ReadToDecide` overloads (incident 676, arrest 682, citation 688, case 697, name 707, release copy 715, pseudonym 727, name involvement 737, location 746, arrest and citation name snapshots 750, 756, warrant 766, protection order 775), `WhereVisibleTo` for `ReleaseCopy` (781) | `ReadToDecide`: reads what a protective check needs (withholding a juvenile's row, marking a print JUVENILE, a restriction decided from a linked record) whatever the caller's permissions, restrictions or module switches, deleted rows included, but never outside the jurisdiction or the caller's active agency. Its values decide and are never shown (never select them into a DTO, page, CSV or PDF). Prefer it to a bare `IgnoreQueryFilters` so every such read is greppable. Comment at 665-674. |

## `Modules.Records.Application/Abstractions/RecordAccess.cs` (613 lines)

`public sealed class RecordAccess` (50): an immutable snapshot of what the signed-in user may see, built once per
query from the user's permissions and scopes. Read the class comment (7-48) first.

| Lines | Member | What it is |
|---|---|---|
| 50-110 | class, private constructor, `HeldAgencyWide` | Constructor takes the agency, the user, one bool per record type (incidents, arrests, citations, cases, names, locations, protection orders, release, property, warrants, sealed warrants, court orders, vehicles), the deleted-types flags and the restriction sources. |
| 112-200 | `ScopeFor` (117), `Effective` (120), `ReadScopeOf` (138), `ReadScopes` use, unit and division subtrees | Permission scope (own / unit / division / agency); unit and division are agency until the agency organises access by unit (D8). |
| 196-274 | restricted-access qualification, `UnqualifiedOn` (219), `UnqualifiedOnCase` (238), restriction sources | Which restriction categories the user qualifies for, per unit subtree; a case also at its assigned unit. |
| 309-318 | `WithRestrictionSources` | The context supplies the tables the check reads. |
| 320-374 | `AgencyId`, `UserId`, `CanRead*` and `CanSeeDeleted*` flags | One flag per record type (module on and permission held); the deleted flags need the type's delete permission as well (D30). |
| **387-493** | **`For`** | **Builds the snapshot from `hasPermission`** (the only place the permission names map to the flags). |
| 495-552 | `AllOf` (500), `CanReadOwner` (512), `CanSeeDeletedOwner` (528), owner-type lists, `DeletedRecordTypes` (553) | System-mode snapshot (everything allowed); owner-type checks for notes, narratives and the like. |
| 567-613 | `ReadScopes`, `RestrictedQualification`, `ScopeUnits`, `RecordUnitSources` | Records the snapshot holds. |

## `Shared.Infrastructure/Persistence/RecordRestrictionStamper.cs` (1,232 lines)

`internal static class`. Keeps record restrictions (Juvenile flag and the rest) and access grants current inside the
save that changes them, in that save's transaction: if it fails the save fails, so no record is committed visible
when it should be restricted. Called from `AppDbContext.SaveChangesAsync` (`Collect` before the save, `ApplyAsync` after
it). It reads past every query filter (it decides, it never shows).

| Lines | Member | What it is |
|---|---|---|
| 29-119 | class comment, `Touched` (32) | What a save touched: incidents, arrests, citations, names, narratives, and which parts a user took. |
| **135-245** | **`Collect`** | **Before the save:** walks the change tracker and notes every record touched directly or through a subject (person on the report, arrestee, offender, link, a name's birth date, merge or relink). |
| **255-293** | **`ApplyAsync`** | **After the save:** expand to linked records (`ExpandAsync` 510, `AddLinkedAsync` 549), recompute the flags (`StampAsync` 633), audit each flag change (`AuditRow` 971), write grants (`GrantWriter` 998). |
| 302-404 | `AuditGrants`, `GrantRow`, `GrantPart`, `WithOrigin` | Audit rows for grants. |
| 407-503 | `EverythingAsync` (407), `SyncAccessListGrantsAsync` (440), `BackfillContributorsAsync` (471) | Recompute for every record (a juvenile-age or role change); access-list sync; backfill. |
| 580-677 | `RulesAsync` (580), `AroundUtc`, `OccurrenceDates`, `StampAsync` (633) | The agency's juvenile age and restricting roles; flag recompute. |
| 684-795 | `RecordFacts`, `FactsCache` (690), `EndOrphanedListsAsync` (725), `LockRecordsAsync` (781) | Per-record facts the rules read; ending access lists a record no longer needs. |
| 800-969 | `JuvenileIncidentsAsync` (800), `JuvenileArrestsAsync` (874), `JuvenileCitationsAsync` (913), `BirthsAsync` (944), `NibrsAgeHigh` (955), `NarrativeOwnersAsync` (958) | The Juvenile rule per record type. |
| 998-1231 | `GrantWriter` (998): `EnsureAsync` 1016, `SeenBeforeAsync` 1034, `AddAuthorsAsync` 1103, `SyncCaseGrantsAsync` 1141 | Author, contributor, and case investigator or task-assignee grants. |

## Also read before changing one of these

`ARCHITECTURE.md` section "Cross-Cutting Patterns" (tenancy, locks, soft delete), `Documents/architecture/record-restrictions.md` and
`Documents/architecture/infrastructure.md` (Persistence); the `agency-structure-and-permissions` skill for who may see what; the
1.3 specification (`Documents/specs/1.3-permissions-remaining.md`) by heading, not whole (see its `## ` lines).
