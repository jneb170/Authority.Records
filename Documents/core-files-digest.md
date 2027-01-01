# Core files digest

Four files that reviewers and builders read again and again (the context audit of December 2026
counted 64 reads of `AppDbContext.cs` by 25 readers, 42 of `AgencyScopeExtensions.cs` by 16). They are
large (34 to 78 KB). Read the range you need from this page, not the file from the top.

**Line numbers are as of 1.20 PR 4b (22 December 2026; `scripts/check-area-maps.py` checks every range and member named here and in `Documents/area-maps/`) and drift.** The member names do not. To find a
member now: `grep -n 'MemberName' <file>`, then read about 60 lines from there (Read with `offset` and
`limit`, or `sed -n 'A,Bp'`). If you change one of these files in a way that moves a member by more than
a screen, update the ranges here in the same PR.

## `Shared.Infrastructure/Persistence/AppDbContext.cs` (2,200 lines)

The one EF Core context for records. **Transient**: every MediatR handler gets its own (do not make it scoped).
A `partial` class; the visibility filters are in `AppDbContext.Visibility.cs` (348 lines).

| Lines | Member | What it is |
|---|---|---|
| 34-64 | fields, `CurrentTenantId`, `IsAgencyScoped`, `CurrentAgencyId` | Tenant and agency the context works for. `IsAgencyScoped` is false for background work (seeding, lock cleanup, the outbox processor): jurisdiction-wide. True for an outside system's call even before its key is accepted (`ITenantProvider.WorksForOneAgency`, 1G.0 PR 3): nothing can be read until then. |
| 291-364 | `Detach`, `CopyValues`, `DetachAllTracked`, `SetCommandTimeout`, `AddedRowIsInDatabaseAsync`, `InOneTransactionAsync`, `TouchConcurrencyToken` | Small helpers the application layer reaches through `IApplicationDbContext`. `InOneTransactionAsync` (roadmap 1G.0 PR 22) runs reads and saves in one transaction and dispatches the saves' events only after its commit. |
| 365-407 | constructors, `_recordAccess`, `_custodyKeys` | The public constructor takes options, tenant provider, domain event dispatcher, and optional logger, user lookup, record access context, organization, maintenance options, identifier tokenizer and custody key ring (1.11, D21: without it the context saves no custody event). |
| 410-441 | `StampOwningUnits` | Gives a new unit-owned row its owning unit. |
| 447-610 | `IsRestrictionRace`, `IsCustodySequenceRace`, `IsInventorySequenceRace`, `IsHoldLiftRace`, `IsDispositionRace`, `IsArrestTrackingRace`, `IsFamilyViolenceRace`, `IsInterfaceHistoryRace`, `IsAcceptanceRuleRace`, `OnRestrictionTable`, `IsUniqueViolation` | Turns a race on the restriction tables, two custody events taking one sequence number of an evidence item (1.11, D9), two saves adding a line to one evidence count (1.11, D19), two people lifting one hold (1.11, D11), two people on the disposition of one item (1.11, D14), two changes to one interface connection taking one history version (1G.0, D2), or two first acceptance rules of one kind on a connection (1G.0 PR 22), into a concurrency conflict ("read it again and retry"). |
| 674-785 | `ReadScope`, `VisibilityAccess`, `SavingUsersAccess`, `SafeAgencyId`, the `NameVisibility...` values of the name filter (713-747) | The `RecordAccess` snapshot the filters and the stamper read. |
| 813-869 | `SaveStampsAsync`, `WriteAsync`, `SaveChanges`, `ExemptNextSaveFromReviewFreeze` | The stamps' save and EF Core's own write (`WriteAsync`: the base class's `acceptAllChangesOnSuccess` overload, called directly); the sync save; EF Core's `acceptAllChangesOnSuccess` overloads refused, since they would skip the pipeline (owner, 11 December); a one-shot exemption from the review freeze. |
| **894-1170** | **`SaveChangesAsync`** | **The write pipeline, in order:** the evidence append-only guard (1.11, D6) -> the interface engine's record guard (1G.0, D24: `InterfaceEngineSaveGuard`) -> the history's guard (1.29, D2: `IndexFactGuard`, a fact is never changed but for its marks) -> review freeze (incident, arrest) -> `UpdateContentVersions` -> roadmap 1.11's hold tokens (a change that starts a hold on evidence moves its items' tokens: `EvidenceHoldTokens`; the open disposition request each is on is told: `EvidenceDispositionMarks`) -> `UpdateRowVersions` -> `AssignSqliteRecordNumbers` -> `StampOwningUnits` -> `RecordNumberList.ApplyAsync` (roadmap 3.10: the list of numbers in use) -> `KeepIndexHistoryAsync` (roadmap 1.29, in `AppDbContext.IndexHistory.cs`: what a name or a detail of it said before, `IndexFactCapture`) -> `UnitDefaultRestrictions.ApplyAsync` -> `ReportAreaStamping.CollectAsync` (roadmap 1.12: the reports added, or moved in place or day) -> audit and outbox rows for the domain events (a custody event's row with its keyed digest, 1.11 D21: `StampCustodyDigestAsync`; a custody event the guard saw added with no such row refuses the save) -> `StampChangeRows` -> `RecordRestrictionStamper.Collect`, then (own transaction when it touched restrictions or such a report) `WriteAsync` + `RecordRestrictionStamper.ApplyAsync` + `ReportAreaStamping.ApplyAsync` + commit -> clear events -> `DispatchCommittedEventsAsync` + `MarkDeliveredAsync`. |
| 1176-1361 | `_heldForCommit`, `DispatchAndMarkAsync`, `CompleteNotedChangesAsync`, `ImmediateDispatchTimeoutOrDefault`, `DispatchCommittedEventsAsync`, `MarkDeliveredAsync` | In-process dispatch after the commit (after `InOneTransactionAsync`'s own commit for a save made inside it); the outbox processor delivers only what this could not. Read-model handlers must be idempotent. |
| 1193-1204 | `KeptDeliveries`, `DeliverKeptAsync` | A shared save's context (4.13 PR 9a, `SharedSaveScope`) keeps the events of its saves and dispatches none; an ordinary context delivers them once, after the commit. Null on every other context. |
| 1367-1405 | `StampCustodyDigestAsync`, `CustodyEntries` | Roadmap 1.11, D21: adds the custody event's digest, key id and format version to its change row (`CustodyDigest`), the save's events and items read from the tracker once; refuses the save with no custody key. |
| 1407-1549 | `StampChangeRows`, `ResolveAuditAgencyId`, `IsAnotherAgencysOrder`, `TryGetActorAgencyId`, `ResolveAgencyScope`, `TryGetCurrentTenantId`, `TryGetCurrentUserId`, `ResolveActorDisplayNamesAsync` | Who is acting, in which agency; the audit row names the user executing the save, never the aggregate's `CreatedBy`/`ModifiedBy`; nobody, where a lift in one agency changes another agency's court order (1.20 PR 7b-2). |
| 1558-1596 | `AssignSqliteRecordNumbers` | Record numbers on SQLite (tests); PostgreSQL uses identity columns. |
| 1620-1684 | `UpdateContentVersions`, `ContentChangedNotice`, `UpdateRowVersions` | Content version and row version stamps. |
| 1687-1771 | `OnModelCreating`, `ApplySqliteOverrides`, `UseApplicationRowVersions` | Model build; SQLite-only overrides. |
| **1784-1835** | **`ApplyGlobalFilters`**, `ApplyReportFactFilters` | **The global query filters on every `AggregateRoot`:** `SoftDelete` (`IsDeleted`), `Jurisdiction` (tenant), `Agency` (`IAgencyOwned`, skipped when not agency-scoped). Named in `QueryFilterNames`. |
| 1841-2192 | `ApplyJurisdictionConfiguration`, `AppendFilterExpression` | `JurisdictionConfiguration` mapping; filter expression helper. |

`AppDbContext.Visibility.cs`: `ApplyVisibilityFilters` (24; a case's restrictions through `CaseRestrictionsAllow`, its
incident's unit or its assigned unit), `ApplyNameVisibilityFilter` (70), the placeholder methods `InReadScope`,
`RestrictionsAllow`, `CaseRestrictionsAllow`, `Held`, `HeldItself`, `Unexpired`, `Lacks`, `WithinUnits` (285-296: they throw, and the `InlineVisibility`
visitor at 302 swaps them for the real expression before translation).

## `Modules.Records.Application/Common/Extensions/AgencyScopeExtensions.cs` (1,268 lines)

`internal static class`. Limits a query to what the current user may see (`RecordAccess`): the active agency,
the record types the user can read, deleted records only for those who may see them (D30), restrictions
(`WhereRestrictionsAllow`) and read scope (`WhereInReadScope`). Take the access once per query: `var access = db.Access;`.

| Lines | Member | What it is |
|---|---|---|
| 30-161 | `WhereVisibleTo` for the read models (incident 30, arrest 42, citation 48, field contact 59, case 77, involvement 94, name 132, location 146, vehicle 153, property item 160) and `ReadAsNamedOnOrder` (142) | The read-model overloads: type not readable or agency empty -> `Where(_ => false)`. The vehicle and property item ones test only the type: the read model's Agency filter keeps another agency's unidentified vehicle or item that cannot be told apart. |
| 164-475 | `WhereVisibleTo` for aggregates (protection order 164, warrant 173, incident 180, arrest 193, citation 206, field contact 220, name 366, location 376, narrative 387, NIBRS report state 401) and `WhereReadableDeletedOrNot` (incident 437, arrest 447, citation 457, field contact 467) | Aggregate overloads; `WhereReadableDeletedOrNot` is for queries that switch the SoftDelete filter off. Between them, a field contact's expiry (1.17, D19): `WhereNotExpired` (316), which both of its `WhereVisibleTo` end with, `FieldContactKept` (344: what keeps one), `ReadExpired` (241, 254), the only read of expired ones, and `ReadHeld` (270, 284), those on hold for the same queue. |
| 477-657 | `WhereVisibleTo` for `ReleaseRequest` (477), `VictimPseudonym` (486), `DigitalEvidenceReference` (495: with the incident), `CourtOrder` (506: an order to seal, once carried out, only for a custodian of records), `EvidenceItem` (528, roadmap 1.11 D23/D24: `evidence.read`'s scope through `EvidenceInScope` (605), and a restricted report's item only for a holder of `evidence.custody` or one who qualifies for the report; a sealed report's only for the custodian of records), `WhereTagOnlyTo` (537: the sealed reports' items `evidence.custody` is told of by tag and shelf), `WhereVisibleOrTagOnlyTo` (544), `WhereReportSealedTo` (556: told of them or not), `WhereEvidenceReportAllows` (639: that report test, a sealed report never qualified for by a role; also for another user an act names) | Later modules. |
| 665-928 | `WhereRestrictionsAllow<T>` (665, 679), `WhereCaseRestrictionsAllow<T>` (691: a case by its incident's unit or its assigned unit), `WhereSourceAllows<T>` (713) and `WhereSourceCloses<T>` (720: a row by the record it was learned from, 3.3 D18), `ClosedSourcesAsync` (733: the same for rows already read), `ClosedRecords` (755), `RecordAllows` (794, 819), `UnitOf` (800), `Lacks` (850), `InlineLacks` visitor (857) | Restriction check; `Lacks` is a placeholder the visitor replaces before EF translates. |
| 933-1102 | `WhereNameAllows` (933), `HiddenNamesAsync` (962), `NameAllows` (1007), `RecordSeen` (1031), `RecordInScope` (1037), `RecordUnexpired` (1043), `Unexpired` (1049: not an expired field contact, 1.17 D17), `InlineRecordSeen` (1064), `ReplaceParameter` (1099) | Names hidden because of the records they appear on (1.3 D15), or held for a court order (1.20 D29; `HeldNamesAsync`, 974, for whom they are held). |
| 1116-1268 | `ReadToDecide` overloads (incident 1116, arrest 1122, citation 1128, field contact 1134, case 1143, court order 1153, name 1163, release copy 1171, pseudonym 1183, name involvement 1193, vehicle involvement 1203, property involvement 1213, vehicle 1222, location 1229, arrest and citation name snapshots 1233, 1239, warrant 1249, protection order 1258), `WhereVisibleTo` for `ReleaseCopy` (1264) | `ReadToDecide`: reads what a protective check needs (withholding a juvenile's row, marking a print JUVENILE, a restriction decided from a linked record) whatever the caller's permissions, restrictions or module switches, deleted rows included, but never outside the jurisdiction or the caller's active agency. Its values decide and are never shown (never select them into a DTO, page, CSV or PDF). Prefer it to a bare `IgnoreQueryFilters` so every such read is greppable. Comment at 1102-1112. |

## `Modules.Records.Application/Abstractions/RecordAccess.cs` (785 lines)

`public sealed class RecordAccess` (58): an immutable snapshot of what the signed-in user may see, built once per
query from the user's permissions and scopes. Read the class comment (7-55) first.

| Lines | Member | What it is |
|---|---|---|
| 64-141 | class, private constructor, `HeldAgencyWide` | Constructor takes the agency, the user, one bool per record type (incidents, arrests, citations, cases, names, locations, protection orders, release, property, warrants, sealed warrants, court orders, vehicles, calls for service, field contacts), the deleted-types flags and the restriction sources. |
| 143-240 | `ScopeFor` (148), `Effective` (151), `ReadScopeOf` (169), `ReadScopes` use, unit and division subtrees | Permission scope (own / unit / division / agency); unit and division are agency until the agency organises access by unit (D8). |
| 217-342 | restricted-access qualification, `UnqualifiedOn` (256), `UnqualifiedOnCase` (275), `HiddenWhateverTheirPart` (317), restriction sources | Which restriction categories the user qualifies for, per unit subtree; a case also at its assigned unit. `HiddenWhateverTheirPart`: the marks that hide a record even from who wrote it or is on its access list. |
| 368-379 | `WithRestrictionSources` | The context supplies the tables the check reads. |
| 392-469 | `AgencyId`, `UserId`, `CanRead*`, `QualifiesForUnownedJuvenile` (433) and `CanSeeDeleted*` flags | One flag per record type (module on and permission held); a call about a child, which no unit owns, needs `restricted.juvenile` at any scope; the deleted flags need the type's delete permission as well (D30). |
| **509-632** | **`For`** | **Builds the snapshot from `hasPermission`** (the only place the permission names map to the flags). |
| 634-729 | `AllOf` (638), `CanReadOwner` (647), `CanSeeDeletedOwner` (666), owner-type lists, `NameOpeningTypes` (712), `DeletedRecordTypes` (715) | System-mode snapshot (everything allowed); owner-type checks for notes, narratives and the like. |
| 731-785 | `ReadScopes`, `RestrictedQualification`, `ScopeUnits`, `RecordUnitSources` | Records the snapshot holds. |

## `Shared.Infrastructure/Persistence/RecordRestrictionStamper.cs` (1,494 lines)

`internal static class`. Keeps record restrictions (Juvenile flag and the rest) and access grants current inside the
save that changes them, in that save's transaction: if it fails the save fails, so no record is committed visible
when it should be restricted. Called from `AppDbContext.SaveChangesAsync` (`Collect` before the save, `ApplyAsync` after
it). It reads past every query filter (it decides, it never shows).

| Lines | Member | What it is |
|---|---|---|
| 32-145 | class comment, `Touched` (35) | What a save touched: incidents, arrests, citations, field contacts, names, narratives, and which parts a user took. |
| **171-331** | **`Collect`** | **Before the save:** walks the change tracker and notes every record touched directly or through a subject (person on the report or the contact, arrestee, offender, link, a name's birth date, merge or relink). |
| **352-402** | **`ApplyAsync`** | **After the save:** expand to linked records (`ExpandAsync` 646, `AddLinkedAsync` 691), recompute the flags (`StampAsync` 777), audit each flag change (`AuditRow` 1177; a court order's are counted, `AuditCounts` 1167), write grants (`GrantWriter` 1207). |
| 411-516 | `AuditGrants`, `GrantRow`, `GrantPart`, `WithOrigin` | Audit rows for grants. |
| 519-639 | `EverythingAsync` (519), `SyncAccessListGrantsAsync` (559), `BackfillContributorsAsync` (594) | Recompute for every record (a juvenile-age or role change); access-list sync; backfill. |
| 722-821 | `RulesAsync` (722), `AroundUtc`, `OccurrenceDates`, `StampAsync` (777) | The agency's juvenile age and restricting roles; flag recompute. |
| 828-941 | `RecordFacts`, `FactsCache` (834), `EndOrphanedListsAsync` (871), `LockRecordsAsync` (927) | Per-record facts the rules read; ending access lists a record no longer needs. |
| 946-1160 | `JuvenileIncidentsAsync` (946), `JuvenileArrestsAsync` (1020), `JuvenileCitationsAsync` (1065), `JuvenileFieldContactsAsync` (1100), `BirthsAsync` (1135), `NibrsAgeHigh` (1146), `NarrativeOwnersAsync` (1149) | The Juvenile rule per record type. |
| 1207-1493 | `GrantWriter` (1207): `EnsureAsync` 1225, `SeenBeforeAsync` 1243, `AddAuthorsAsync` 1315, `SyncCaseGrantsAsync` 1356, `SyncOfficerGrantsAsync` 1437 | Author, contributor, case investigator or task-assignee, and reporting- or arresting-officer (post-MVP item 1) grants. |

## Also read before changing one of these

`ARCHITECTURE.md` section "Cross-Cutting Patterns" (tenancy, locks, soft delete), `Documents/architecture/record-restrictions.md` and
`Documents/architecture/infrastructure.md` (Persistence); the `agency-structure-and-permissions` skill for who may see what; the
1.3 specification (`Documents/specs/1.3-permissions-remaining.md`) by heading, not whole (see its `## ` lines).
