# Core files digest

Four files that reviewers and builders read again and again (the context audit of December 2026
counted 64 reads of `AppDbContext.cs` by 25 readers, 42 of `AgencyScopeExtensions.cs` by 16). They are
large (34 to 78 KB). Read the range you need from this page, not the file from the top.

**Line numbers are as of 1.20 PR 4b (22 December 2026; `scripts/check-area-maps.py` checks every range and member named here and in `Documents/area-maps/`) and drift.** The member names do not. To find a
member now: `grep -n 'MemberName' <file>`, then read about 60 lines from there (Read with `offset` and
`limit`, or `sed -n 'A,Bp'`). If you change one of these files in a way that moves a member by more than
a screen, update the ranges here in the same PR.

## `Shared.Infrastructure/Persistence/AppDbContext.cs` (1,854 lines)

The one EF Core context for records. **Transient**: every MediatR handler gets its own (do not make it scoped).
A `partial` class; the visibility filters are in `AppDbContext.Visibility.cs` (311 lines).

| Lines | Member | What it is |
|---|---|---|
| 31-61 | fields, `CurrentTenantId`, `IsAgencyScoped`, `CurrentAgencyId` | Tenant and agency the context works for. `IsAgencyScoped` is false for background work (seeding, lock cleanup, the outbox processor): jurisdiction-wide. True for an outside system's call even before its key is accepted (`ITenantProvider.WorksForOneAgency`, 1G.0 PR 3): nothing can be read until then. |
| 255-287 | `Detach`, `CopyValues`, `DetachAllTracked`, `SetCommandTimeout`, `AddedRowIsInDatabaseAsync`, `TouchConcurrencyToken` | Small helpers the application layer reaches through `IApplicationDbContext`. |
| 289-331 | constructors, `_recordAccess`, `_custodyKeys` | The public constructor takes options, tenant provider, domain event dispatcher, and optional logger, user lookup, record access context, organization, maintenance options, identifier tokenizer and custody key ring (1.11, D21: without it the context saves no custody event). |
| 334-365 | `StampOwningUnits` | Gives a new unit-owned row its owning unit. |
| 370-518 | `IsRestrictionRace`, `IsCustodySequenceRace`, `IsInventorySequenceRace`, `IsHoldLiftRace`, `IsDispositionRace`, `IsArrestTrackingRace`, `IsFamilyViolenceRace`, `IsInterfaceHistoryRace`, `OnRestrictionTable`, `IsUniqueViolation` | Turns a race on the restriction tables, two custody events taking one sequence number of an evidence item (1.11, D9), two saves adding a line to one evidence count (1.11, D19), two people lifting one hold (1.11, D11), two people on the disposition of one item (1.11, D14), two first saves of one incident's family violence section, or two changes to one interface connection taking one history version (1G.0, D2), into a concurrency conflict ("read it again and retry"). |
| 582-667 | `ReadScope`, `VisibilityAccess`, `SavingUsersAccess`, `SafeAgencyId` | The `RecordAccess` snapshot the filters and the stamper read. |
| 694-736 | `SaveStampsAsync`, `WriteAsync`, `SaveChanges`, `ExemptNextSaveFromReviewFreeze` | The stamps' save and EF Core's own write (`WriteAsync`: the base class's `acceptAllChangesOnSuccess` overload, called directly); the sync save; EF Core's `acceptAllChangesOnSuccess` overloads refused, since they would skip the pipeline (owner, 11 December); a one-shot exemption from the review freeze. |
| **757-994** | **`SaveChangesAsync`** | **The write pipeline, in order:** the evidence append-only guard (1.11, D6) -> the interface engine's record guard (1G.0, D24: `InterfaceEngineSaveGuard`) -> review freeze (incident, arrest) -> `UpdateContentVersions` -> roadmap 1.11's hold tokens (a change that starts a hold on evidence moves its items' tokens: `EvidenceHoldTokens`; the open disposition request each is on is told: `EvidenceDispositionMarks`) -> `UpdateRowVersions` -> `AssignSqliteRecordNumbers` -> `StampOwningUnits` -> `UnitDefaultRestrictions.ApplyAsync` -> audit and outbox rows for the domain events (a custody event's row with its keyed digest, 1.11 D21: `StampCustodyDigestAsync`; a custody event the guard saw added with no such row refuses the save) -> `StampChangeRows` -> `RecordRestrictionStamper.Collect`, then (own transaction when it touched restrictions) `WriteAsync` + `RecordRestrictionStamper.ApplyAsync` + commit -> clear events -> `DispatchCommittedEventsAsync` + `MarkDeliveredAsync`. |
| 1002-1155 | `CompleteNotedChangesAsync`, `ImmediateDispatchTimeoutOrDefault`, `DispatchCommittedEventsAsync`, `MarkDeliveredAsync` | In-process dispatch after the commit; the outbox processor delivers only what this could not. Read-model handlers must be idempotent. |
| 1162-1200 | `StampCustodyDigestAsync`, `CustodyEntries` | Roadmap 1.11, D21: adds the custody event's digest, key id and format version to its change row (`CustodyDigest`), the save's events and items read from the tracker once; refuses the save with no custody key. |
| 1202-1332 | `StampChangeRows`, `ResolveAuditAgencyId`, `TryGetActorAgencyId`, `ResolveAgencyScope`, `TryGetCurrentTenantId`, `TryGetCurrentUserId`, `ResolveActorDisplayNamesAsync` | Who is acting, in which agency; the audit row names the user executing the save, never the aggregate's `CreatedBy`/`ModifiedBy`. |
| 1341-1379 | `AssignSqliteRecordNumbers` | Record numbers on SQLite (tests); PostgreSQL uses identity columns. |
| 1403-1466 | `UpdateContentVersions`, `ContentChangedNotice`, `UpdateRowVersions` | Content version and row version stamps. |
| 1469-1553 | `OnModelCreating`, `ApplySqliteOverrides`, `UseApplicationRowVersions` | Model build; SQLite-only overrides. |
| **1564-1615** | **`ApplyGlobalFilters`**, `ApplyReportFactFilters` | **The global query filters on every `AggregateRoot`:** `SoftDelete` (`IsDeleted`), `Jurisdiction` (tenant), `Agency` (`IAgencyOwned`, skipped when not agency-scoped). Named in `QueryFilterNames`. |
| 1617-1847 | `ApplyJurisdictionConfiguration`, `AppendFilterExpression` | `JurisdictionConfiguration` mapping; filter expression helper. |

`AppDbContext.Visibility.cs`: `ApplyVisibilityFilters` (24; a case's restrictions through `CaseRestrictionsAllow`, its
incident's unit or its assigned unit), `ApplyNameVisibilityFilter` (65), the placeholder methods `InReadScope`,
`RestrictionsAllow`, `CaseRestrictionsAllow`, `Held`, `Lacks`, `WithinUnits` (252-261: they throw, and the `InlineVisibility`
visitor at 267 swaps them for the real expression before translation).

## `Modules.Records.Application/Common/Extensions/AgencyScopeExtensions.cs` (956 lines)

`internal static class`. Limits a query to what the current user may see (`RecordAccess`): the active agency,
the record types the user can read, deleted records only for those who may see them (D30), restrictions
(`WhereRestrictionsAllow`) and read scope (`WhereInReadScope`). Take the access once per query: `var access = db.Access;`.

| Lines | Member | What it is |
|---|---|---|
| 29-159 | `WhereVisibleTo` for the read models (incident 29, arrest 41, citation 47, field contact 58, case 75, involvement 92, name 130, location 144, vehicle 151, property item 158) and `ReadAsNamedOnOrder` (140) | The read-model overloads: type not readable or agency empty -> `Where(_ => false)`. The vehicle and property item ones test only the type: the read model's Agency filter keeps another agency's unidentified vehicle or item that cannot be told apart. |
| 162-344 | `WhereVisibleTo` for aggregates (protection order 162, warrant 171, incident 178, arrest 191, citation 204, field contact 218, name 235, location 245, narrative 256, NIBRS report state 270) and `WhereReadableDeletedOrNot` (incident 306, arrest 316, citation 326, field contact 336) | Aggregate overloads; `WhereReadableDeletedOrNot` is for queries that switch the SoftDelete filter off. |
| 346-472 | `WhereVisibleTo` for `ReleaseRequest` (346), `VictimPseudonym` (355), `DigitalEvidenceReference` (364: with the incident), `CourtOrder` (373), `EvidenceItem` (389, roadmap 1.11 D23/D24: `evidence.read`'s scope through `EvidenceInScope` (427), and a restricted report's item only for a holder of `evidence.custody` or one who qualifies for the report), `WhereEvidenceReportAllows` (463: that report test, a sealed report never qualified for by a role; also for another user an act names) | Later modules. |
| 480-658 | `WhereRestrictionsAllow<T>` (480, 494, 510), `WhereCaseRestrictionsAllow<T>` (506: a case by its incident's unit or its assigned unit), `RecordAllows` (523, 550; `sealedByNoRole` skips `SeesEveryRestriction`'s short-cut for evidence), `UnitOf` (529), `Lacks` (583), `InlineLacks` visitor (590) | Restriction check; `Lacks` is a placeholder the visitor replaces before EF translates. |
| 661-790 | `WhereNameAllows` (661), `HiddenNamesAsync` (690), `NameAllows` (733), `RecordSeen` (750), `RecordInScope` (756), `InlineRecordSeen` (762), `ReplaceParameter` (787) | Names hidden because of the records they appear on (1.3 D15), or held for a court order (1.20 D29; `HeldNamesAsync`, 719, for whom they are held). |
| 804-956 | `ReadToDecide` overloads (incident 804, arrest 810, citation 816, field contact 822, case 831, court order 841, name 851, release copy 859, pseudonym 871, name involvement 881, vehicle involvement 891, property involvement 901, vehicle 910, location 917, arrest and citation name snapshots 921, 927, warrant 937, protection order 946), `WhereVisibleTo` for `ReleaseCopy` (952) | `ReadToDecide`: reads what a protective check needs (withholding a juvenile's row, marking a print JUVENILE, a restriction decided from a linked record) whatever the caller's permissions, restrictions or module switches, deleted rows included, but never outside the jurisdiction or the caller's active agency. Its values decide and are never shown (never select them into a DTO, page, CSV or PDF). Prefer it to a bare `IgnoreQueryFilters` so every such read is greppable. Comment at 745-731. |

## `Modules.Records.Application/Abstractions/RecordAccess.cs` (700 lines)

`public sealed class RecordAccess` (57): an immutable snapshot of what the signed-in user may see, built once per
query from the user's permissions and scopes. Read the class comment (7-55) first.

| Lines | Member | What it is |
|---|---|---|
| 57-121 | class, private constructor, `HeldAgencyWide` | Constructor takes the agency, the user, one bool per record type (incidents, arrests, citations, cases, names, locations, protection orders, release, property, warrants, sealed warrants, court orders, vehicles, calls for service, field contacts), the deleted-types flags and the restriction sources. |
| 123-219 | `ScopeFor` (128), `Effective` (131), `ReadScopeOf` (149), `ReadScopes` use, unit and division subtrees | Permission scope (own / unit / division / agency); unit and division are agency until the agency organises access by unit (D8). |
| 196-311 | restricted-access qualification, `UnqualifiedOn` (235), `UnqualifiedOnCase` (254), `HiddenWhateverTheirPart` (296), restriction sources | Which restriction categories the user qualifies for, per unit subtree; a case also at its assigned unit. `HiddenWhateverTheirPart`: the marks that hide a record even from who wrote it or is on its access list. |
| 329-339 | `WithRestrictionSources` | The context supplies the tables the check reads. |
| 341-418 | `AgencyId`, `UserId`, `CanRead*`, `QualifiesForUnownedJuvenile` (382) and `CanSeeDeleted*` flags | One flag per record type (module on and permission held); a call about a child, which no unit owns, needs `restricted.juvenile` at any scope; the deleted flags need the type's delete permission as well (D30). |
| **437-556** | **`For`** | **Builds the snapshot from `hasPermission`** (the only place the permission names map to the flags). |
| 558-650 | `AllOf` (562), `CanReadOwner` (576), `CanSeeDeletedOwner` (595), owner-type lists, `DeletedRecordTypes` (636) | System-mode snapshot (everything allowed); owner-type checks for notes, narratives and the like. |
| 651-700 | `ReadScopes`, `RestrictedQualification`, `ScopeUnits`, `RecordUnitSources` | Records the snapshot holds. |

## `Shared.Infrastructure/Persistence/RecordRestrictionStamper.cs` (1,454 lines)

`internal static class`. Keeps record restrictions (Juvenile flag and the rest) and access grants current inside the
save that changes them, in that save's transaction: if it fails the save fails, so no record is committed visible
when it should be restricted. Called from `AppDbContext.SaveChangesAsync` (`Collect` before the save, `ApplyAsync` after
it). It reads past every query filter (it decides, it never shows).

| Lines | Member | What it is |
|---|---|---|
| 30-125 | class comment, `Touched` (33) | What a save touched: incidents, arrests, citations, field contacts, names, narratives, and which parts a user took. |
| **151-295** | **`Collect`** | **Before the save:** walks the change tracker and notes every record touched directly or through a subject (person on the report or the contact, arrestee, offender, link, a name's birth date, merge or relink). |
| **316-364** | **`ApplyAsync`** | **After the save:** expand to linked records (`ExpandAsync` 606, `AddLinkedAsync` 651), recompute the flags (`StampAsync` 737), audit each flag change (`AuditRow` 1138; a court order's are counted, `AuditCounts` 1127), write grants (`GrantWriter` 1167). |
| 373-477 | `AuditGrants`, `GrantRow`, `GrantPart`, `WithOrigin` | Audit rows for grants. |
| 480-599 | `EverythingAsync` (480), `SyncAccessListGrantsAsync` (519), `BackfillContributorsAsync` (554) | Recompute for every record (a juvenile-age or role change); access-list sync; backfill. |
| 682-781 | `RulesAsync` (682), `AroundUtc`, `OccurrenceDates`, `StampAsync` (737) | The agency's juvenile age and restricting roles; flag recompute. |
| 788-901 | `RecordFacts`, `FactsCache` (794), `EndOrphanedListsAsync` (831), `LockRecordsAsync` (887) | Per-record facts the rules read; ending access lists a record no longer needs. |
| 906-1120 | `JuvenileIncidentsAsync` (906), `JuvenileArrestsAsync` (980), `JuvenileCitationsAsync` (1025), `JuvenileFieldContactsAsync` (1060), `BirthsAsync` (1095), `NibrsAgeHigh` (1106), `NarrativeOwnersAsync` (1109) | The Juvenile rule per record type. |
| 1167-1453 | `GrantWriter` (1167): `EnsureAsync` 1185, `SeenBeforeAsync` 1203, `AddAuthorsAsync` 1275, `SyncCaseGrantsAsync` 1316, `SyncOfficerGrantsAsync` 1398 | Author, contributor, case investigator or task-assignee, and reporting- or arresting-officer (post-MVP item 1) grants. |

## Also read before changing one of these

`ARCHITECTURE.md` section "Cross-Cutting Patterns" (tenancy, locks, soft delete), `Documents/architecture/record-restrictions.md` and
`Documents/architecture/infrastructure.md` (Persistence); the `agency-structure-and-permissions` skill for who may see what; the
1.3 specification (`Documents/specs/1.3-permissions-remaining.md`) by heading, not whole (see its `## ` lines).
