# Area map: evidence and property custody

**Checked at `edcd79b18c0d717230c2d6012752ba4fb783d1ce` (master, 9 December 2026).** Line numbers drift; member names do not: `grep -n '<member>' <file>` and read about 60 lines from there. Update the ranges here in the PR that moves a member by more than a screen.

## What it covers

- Roadmap 1.11: `Documents/specs/1.11-evidence-custody.md` (D1 to D28 under "Decisions taken"; "Owner decisions"), rulings from 9 December in `Documents/rulings/1.11.md`. Its `## Progress`: PR 1 (the specification), PR 2 (permissions, module, settings, picklists, storage locations) and PR 3a (the item and its chain, domain and persistence: 3a-1 #648; the triggers, source scan and custody digest: 3a-2 #685) are done; PRs 3b to 10 are not built, one packet each (`Documents/build-packets/1.11-*.md`); attacked before 3a (`Documents/build-packets/1.11-attack-notes.md`).
- Today there is the **evidence item and its append-only chain of custody** (no request or route yet), its PostgreSQL triggers, each custody event's keyed digest in its change row and the function that checks it, the storage locations, the permissions and four settings nothing reads yet; **no hold, retention rule, disposition, inventory, label, print or digital reference**.
- Built on 1.10's property index (`Documents/specs/1.10-property-index.md`): the shared `PropertyItem` and its entries on reports.
- Skills: `rms-data-entry`, `agency-structure-and-permissions`, `modern-policing-practices`.

Flow as specified (not built): report property → intake by one person, acceptance by another → append-only custody events → holds, retention → disposition approved by a second person.

## Key types

Under `Modules.Records.Domain/`:

| File | Lines | Members | What it is |
|---|---|---|---|
| `Entities/Evidence/EvidenceStorageLocation.cs` | 10-250 | `EvidenceLocationKind` (10), `MaxDepth` (47), `LabelPrefix` (53), `Create` (106), `Update` (134), `MoveTo` (160), `Deactivate` (196), `Reactivate` (212), `NormalizeCode` (241) | The agency's location tree (D10), `IAgencyOwned`. The handler passes in whether it holds items. |
| `Entities/Evidence/EvidenceItem.cs` | 11-755 | `EvidenceStatus` (11), `EvidenceCustodyReason` (29), `EvidenceSeizureBasis` (42), `EvidenceItem` (67), `State` (166), `TakeIn` (206), `ConfirmWitness` (258), `Accept` (266), `Correct` (480), `UpdateNotes` (523), `Record` (561), `Times` (584), `SetState` (606), `EvidenceIntake` (743) | The item (D1 to D9, D25), `IUnitOwned`, never deleted: one method per act returns the event and moves the columns through the replay's `Apply`. |
| `Entities/Evidence/EvidenceCustodyEvent.cs` | 12-379 | `EvidenceCustodyKind` (12), `EvidenceCustodyEvent` (94), `EvidenceEventDetails` (361) | The chain's row (D6): flat columns, names and numbers of every user it names, no `ReceiptOutputId`. |
| `Entities/Evidence/EvidenceCustodyValues.cs` | 12-306 | `EvidencePerson` (12), `EvidenceOutsideParty` (35), `EvidencePlace` (63), `EvidenceEndpoint` (87), `EvidencePackage` (142), `EvidenceClassification` (228), `EvidenceStateRules` (281), `EvidenceAct` (294), `EvidenceDropOff` (297) | Values the methods take; `Checked` refuses what may not be recorded. |
| `Evidence/EvidenceChainReplay.cs` | 11-798 | `EvidenceCustodyState` (11), `EvidenceChainReplay` (102), `Replay` (108), `Apply` (178), `CheckCorrection` (656) | Every rule of the chain, as one function; corrections set aside on replay. |
| `Evidence/EvidenceValues.cs` | 11-338 | `EvidenceRetentionClasses` (11), `AtIntake` (65), `EvidenceIntakeWitness` (116), `EvidenceTagSources` (130), `EvidenceTags` (152), `EvidenceCategoryClasses` (213), `ClassOf` (309) | The fixed retention classes and the class at intake (D12); the four settings' parsers. |
| `Common/AgencyStates.cs` | 145-154 | `EvidenceSeizureBases` (145), `RecordsEvidencePawnshopFlag` (154) | Texas only (D2). |
| `DomainEvents/EvidenceLocationChangedDomainEvent.cs` | 4-32 | `EvidenceLocationChanges` (4), `EvidenceLocationChangedDomainEvent` (22) | A location's change: code, kind, changed field names. |
| `DomainEvents/EvidenceItemDomainEvents.cs` | 9-42 | `EvidenceItemTakenInDomainEvent` (9), `EvidenceCustodyEventRecordedDomainEvent` (21), `EvidenceItemNotesUpdatedDomainEvent` (38) | Ids, tag, kind, sequence; never names, typed values, notes or reasons. |
| `Common/ConfigurationKeys.cs` | 352-381 | `EvidenceTagFormat` (358), `EvidenceCategoryClasses` (381) | The four setting keys. |
| `Common/PicklistTypes.cs` | 113-118 | `EvidenceCategory` (115), `EvidenceCheckoutPurpose` (118) | Four picklists; defaults in `Common/PicklistDefaults.Evidence.cs`. |
| `Entities/ReportPropertySnapshot.cs` | 11-105 | `Of` (52), `Copy` (105) | 1.10: the item as a report recorded it; D4's intake copy. |

Under `Modules.Records.Application/`:

| File | Lines | Members | What it is |
|---|---|---|---|
| `Evidence/Locations/EvidenceLocationRequests.cs` | 38-88 | `GetEvidenceLocationsQuery` (40), `CreateEvidenceLocationCommand` (48), `UpdateEvidenceLocationCommand` (59), `MoveEvidenceLocationCommand` (69), `DeactivateEvidenceLocationCommand` (74), `ReactivateEvidenceLocationCommand` (79), `SeedEvidenceDefaultsCommand` (88) | Every evidence request today: the read `evidence.read`, `AuditKind.Reference`; the rest `evidence.manage`, `AuditKind.Admin`. |
| `Evidence/Locations/EvidenceLocationRequests.cs` | 131-251 | `EvidenceLocationRules`, `FindAsync` (145), `EnsureCodeFreeAsync` (154), `SaveWithCodeAsync` (168), `HoldsItemsAsync` (203), `DescendantsAsync` (220) | Another agency's location is "not found". `HoldsItemsAsync` counts the items not disposed of in the subtree. |
| `Evidence/Items/EvidenceTagNumbers.cs` | 18-69 | `NextGeneratedAsync` (31), `CheckPrePrintedAsync` (57), `IsUsedAsync` (67) | D3: generated through `AgencyNumbers`, skipping a used tag; pre-printed normalized and checked. |
| `Evidence/Locations/EvidenceDefaults.cs` | 14-96 | `StarterTree` (33), `CreateStarterTree` (47), `AddMissingAsync` (65) | Starter tree, picklist defaults; a new agency's at setup (`Configurations/Setup/AgencyDefaults.cs:139-146`). |
| `Abstractions/Permissions.cs` | 83-101 | `EvidenceRead` (83), `EvidenceCustody` (90), `EvidenceManage` (101) | The seven (D23). |
| `Abstractions/PermissionCatalog.cs` | 45-134 | `ActsOnTheArea` (125) | Rows 45-51; every act requires the read. |
| `Abstractions/RolePermissions.cs` | 75-270 | `EvidenceIntake` (78), `EvidenceOversight` (84), `RestrictedAccess` (238) | Default grants; the restricted three. |
| `Abstractions/PermissionScope.cs` | 56-79 | `ScopableOutsideModules` (61), `AppliedByVisibility` (73) | Only `evidence.read` takes a scope; unapplied until PR 3c. |
| `Abstractions/ModuleCatalog.cs` | 40-69 | `Evidence` (40) | The switchable module. |
| `Configurations/Settings/SettingsCatalog.cs` | 616-683 | `EvidenceTagSource` (619), `EvidenceCategoryClasses` (668) | The four declarations. |
| `Involvements/ReportProperty/PropertyReportRules.cs` | 59-90 | `EnsureReportMayChangeAsync` (59) | 1.10: when a report's property may change; D26's guard goes here. |

Under `Shared.Infrastructure/`:

| File | Lines | Members | What it is |
|---|---|---|---|
| `Persistence/Configurations/EvidenceConfigurations.cs` | 10-189 | `EvidenceStorageLocationConfiguration` (10), `EvidenceItemConfiguration` (39), `EvidenceCustodyEventConfiguration` (123) | Unique (agency, code); unique (agency, tag), one active item per property item (filtered on `"Status" <> 'Disposed'`), unique (item, sequence); row versions as concurrency tokens. |
| `Persistence/EvidenceAppendOnlyGuard.cs` | 19-138 | `AppendOnlyTypes`, `NeverDeletedTypes`, `FixedItemProperties`, `ChangedWithoutAnEvent`, `Apply` (70), `CheckEventsMoveWithTheirItems` (105) | D6 and D25 in every save, first, no exemption: no event changed or deleted, no item deleted or rewritten, no event without its item's state moving and no state moving without its events. PRs 4, 5a and 6 add their types. |
| `Persistence/EditedRoleEvidenceGrant.cs` | 37-83 | `Grants` (43), `KeptApart` (66), `RunAsync` (72) | Once at start-up (`Modules.Records.UI/Program.cs:323-325`): what edited roles could not be given. |
| `Audit/AuditLogEntryFactory.cs` | 612-621 | `EvidenceLocationChangedDomainEvent` (614) | The change row's wording. |
| `Persistence/AppDbContext.cs` | 165-170 | `EvidenceStorageLocations`, `EvidenceItems`, `EvidenceCustodyEvents` | The sets. Filters: `ApplyGlobalFilters`, and by hand for the events in `ApplyJurisdictionConfiguration`; the guard at the top of `SaveChangesAsync`; `IsCustodySequenceRace`; `Documents/core-files-digest.md`. |
| `Audit/AuditLogEntryFactory.cs` | 622-646 | `EvidenceItemTakenInDomainEvent` (625), `EvidenceItemNotesUpdatedDomainEvent` (642) | The three item events' change rows. |
| `Persistence/AppDbContext.cs` | 969-1001 | `StampCustodyDigestAsync` (969), `CustodyEntries` (991) | D21: each custody event's change row gets its digest, key id and version in the save that inserts the event (called where the save builds its change rows); no custody key, no save. |
| `Audit/Integrity/CustodyDigest.cs` | 9-294 | `CustodyDigestCheck` (9), `CustodyDigestStamp` (29), `Stamp` (70), `WithStamp` (79), `Read` (90), `CheckAsync` (110), `Canonical` (143), `Version1` (161) | D21: the canonical form (every event column; for `Submitted`, the item's tenant, owning unit, tag, property item, report and intake copy), frozen per version and pinned by a known-answer test; the check answers matches, differs or could not be checked, and differs for an event whose tenant is not its item's. |
| `Audit/Integrity/AuditCustodyKeyRing.cs` | 21-33 | `AuditCustodyKeyRing` (21) | The custody key: purpose `custody`, generated, never configured, kept for ever. |
| `Audit/Integrity/AuditKeyTrail.cs` | 17-141 | `Custody` (33), `RecordAsync` (60) | At each start (`AuditIntegrityStartup`), the trail names the key in use and says when a lost one was replaced (with an alert). |
| `Audit/Integrity/AuditCanonical.cs` | 138-160 | `Writer.Amount` (143), `Flag` (154), `Date` (158) | An amount at its column's scale, a flag, a calendar date: the same bytes from SQLite and PostgreSQL. |
| `Persistence/Migrations/EvidenceAppendOnlyTriggers.cs` | 26-111 | `RefusedSqlState` (31), `CreateAppendOnly` (38), `DropAppendOnly` (56), `CreateNeverDeleted` (72), `DropNeverDeleted` (90) | D6's triggers, a function per table, SQLSTATE `23001`. Frozen once merged: a change is a new method. PRs 4, 5a, 6 call it for their tables. |

Migrations: `Shared.Infrastructure/Persistence/Migrations/Postgres/20261208111439_AddEvidenceStorageLocations.cs`, `20261209182502_AddEvidenceItems.cs`, `20261211194623_AddEvidenceAppendOnlyTriggers.cs` (the triggers; no model change).

Under `Modules.Records.UI/`:

| File | Lines | Members | What it is |
|---|---|---|---|
| `Api/EvidenceApiEndpoints.cs` | 17-68 | `MapEvidenceApi` (17) | Every evidence route. |
| `Api/ApiContracts.cs` | 533-546 | `CreateEvidenceLocationRequest` (533), `UpdateEvidenceLocationRequest` (541), `MoveEvidenceLocationRequest` (546) | Bodies. |
| `Demo/DemoModules.cs` | 16-27 | `WithoutScreens` (24) | The demo's module is off until PR 9. |

## Entry points

- **MediatR.** The seven requests above (`Modules.Records.Application/Evidence/Locations/`), no other. 1.10: `Modules.Records.Application/PropertyItems/`, `GetReportPropertyQuery`.
- **HTTP.** `Modules.Records.UI/Api/EvidenceApiEndpoints.cs:17-64` (`MapEvidenceApi`), mapped at `Modules.Records.UI/Api/RecordsApi.cs:229`: `GET` and `POST /api/v1/evidence-locations`, `PUT /api/v1/evidence-locations/{id}`, `POST` on its `/move`, `/deactivate` and `/reactivate`, `POST /api/v1/evidence-defaults`. 1.10: `Modules.Records.UI/Api/PropertyApiEndpoints.cs:45-141` (`MapPropertyApi`): `/api/v1/property`, `/api/v1/incidents/{id}/property`.
- **Blazor pages.** None of its own: the settings, picklists (`Modules.Records.UI/Helpers/PicklistAdminMetadata.cs:98-101`) and permissions show on the admin pages.
- **React.** None (PR 9 creates the folder). 1.10: `web/src/features/property/`; `IncidentPropertySection.tsx` is the incident editor's Property card.

## Tests

- `Modules.Records.Domain.Tests/`: `Entities/Evidence/EvidenceStorageLocationTests.cs`, `Entities/Evidence/EvidenceItemTests.cs` (every act from every status, replay equals columns after every event), `Evidence/EvidenceValuesTests.cs`, `Common/StateProfileTests.cs`.
- `Modules.Records.Application.Tests/`: `Authorization/EvidencePermissionDefaultsTests.cs`, `Configurations/SettingsCatalogTests.cs`, seven lines of `Authorization/RequestRolesBaseline.tsv`.
- `Infrastructure.IntegrationTests/`: `Evidence/EvidenceLocationConcurrencyTests.cs` (`EvidenceLocationConcurrencyScenarios`, on SQLite and PostgreSQL), `Persistence/SaveOverloadTests.cs` (EF Core's `acceptAllChangesOnSuccess` overloads, which would skip the guard, are refused), `Evidence/EvidenceAppendOnlyTests.cs` (`EvidenceAppendOnlyScenarios`, both databases, PostgreSQL's built by the migrations, so with the triggers; the digest; the triggers and their `Down`), `Evidence/CustodyDigestTests.cs` (the form covers every column, at its scale), `Audit/Integrity/AuditCustodyKeyTests.cs`, `TestInfrastructure/TestCustodyKeys.cs` (the key a hand-built context needs), `Postgres/DefaultRoleSetStepsTests.cs`, `Configurations/AgencySetupFlowTests.cs`. 1.10: `MasterIndices/PropertyOnReportsFlowTests.cs`.
- `Modules.Records.UI.Tests/`: `Api/EvidenceApiTests.cs`, `Demo/DemoModulesTests.cs`, `Architecture/EvidenceAppendOnlyArchitectureTests.cs` (the source scan). 1.10: `Api/PropertyApiTests.cs`.
- Front end: none. 1.10: `web/e2e/property.spec.ts`.

## Shared files

The second to merge re-applies or regenerates ("Shared files" in `Documents/build-packets/README.md`). Packet ranges are older than this page: check them.

- `EvidenceApiEndpoints.cs`, `ApiContracts.cs`, `web/openapi/v1.json` (regenerate), `RequestRolesBaseline.tsv`: 3b, 4, 5a, 5b, 6, 7a, 7b, 8.
- `EvidenceConfigurations.cs`, the records snapshot (`Shared.Infrastructure/Persistence/Migrations/Postgres/AppDbContextModelSnapshot.cs`), `CourtOrderStoreCatalog.cs`, `DeletedRecordCatalog.cs`, `AppDbContext.cs`, `IApplicationDbContext.cs`: 3a, 4, 5a, 6, 8 (5b: the snapshot).
- The append-only guard and trigger helper 3a creates: 4, 5a, 6 (each calls the helper from its own migration; never edits it). The source scan reads the guard's types, so a new table needs no edit there; a file that names an evidence type and also bulk-changes other sets needs an entry in its `BulkBesideCustody` (3c's demo seeding, beside `DemoDataset.cs`'s bulk updates).
- `SettingsCatalog.cs`, `ConfigurationKeys.cs`, `SettingsCatalogTests.cs`: 3b, 4, 5a, 7a, 8. `PicklistTypes.cs`, `PicklistDefaults.Evidence.cs`: 5a, 8 (5a: `PicklistAdminMetadata.cs` too).
- `AgencyStates.cs`: 3a, 4, 5b. `RecordOutputs.cs`: 7a, 7b. `AuditSubject.cs`: 3b, 5a. `AuditLogEntryFactory.cs`: 3a, 6. `ApiProblems.cs`: 3b, 6.
- The demo's evidence seeder 3c creates: 4, 5b, 6. `DemoDataset.cs`: 3c. `DemoModules.cs`: 9.
- `web/src/router.tsx`, `web/src/layout/navigation.tsx`, `scripts/demo-browser/a11y.js`, the feature folder: 9, 10.

### What the remaining packets add

- **3b**: intake, the batch of custody acts, confirmations, corrections, reclassification, notes, five reads; the item routes in `MapEvidenceApi`. Changes `RequestExceptionClassifier.cs`, `DemoRateLimitBehavior.cs`, `AuditSubject.cs`.
- **3c**: the item's `WhereVisibleTo` in `AgencyScopeExtensions.cs` (scope, restricted reports) on 3b's reads and on the items its commands name; D26's guard in `PropertyReportRules.cs` and the report delete handlers; the demo's evidence; `RecordVisibilityCoverageTests.cs`.
- **4**: `EvidenceHold` and its release, derived holds, setting `EvidenceRetentionRules` with state floors (`AgencyStates.cs`), the 30-day delay on a loosening change (`SettingDefinition.cs`, `AgencySettings.cs`), the eligibility queue; hold routes.
- **5a**: `EvidenceDispositionRequest` and its rows, the separation check, the disposal custody kinds, two settings, picklist `EvidenceDestructionMethod`, a record number (`AssignSqliteRecordNumbers`); disposition routes.
- **5b**: the Texas rules as `StateProfile` members; the return to owner, its recipient a name link (`NameLinkRecordTypes.cs`, `NameMerge.cs`, the name-path handlers).
- **6**: `EvidenceInventory` and its lines, audit independence; inventory routes.
- **7a**: a Code 128 encoder, label and receipt PDFs in `Modules.Records.UI/Printing/`, settings `EvidenceBarcodeSymbology` and `EvidenceLabelSize`; the reserved location code (`EvidenceStorageLocation.Update`).
- **7b**: the chain-of-custody PDF checked both ways against the audit trail (a verifier in `Shared.Infrastructure/Audit/Integrity/`), disposition record, discrepancy report, list CSV; tags on the incident print (`PrintIncidentReportCommand.cs`).
- **8**: `DigitalEvidenceReference` on an incident, picklist `DigitalEvidenceSystem`, setting `DigitalEvidenceLinkTemplates`, routes under the incident; `IncidentReviewFreeze.cs` or `ReviewFreezeCoverageTests.cs`, as the owner decides.
- **9**: React part 1: list, item and chain, My evidence, scan station; "Take into evidence" in `IncidentPropertySection.tsx` and `incidentRules.ts`; `web/src/auth/permissions.ts`; the demo's module on.
- **10**: React part 2: locations, holds, dispositions, inventories, prints; the digital evidence card in `web/src/features/incidents/IncidentScreen.tsx`.

## Review pack

Most invariants are specified, not built: each names the PR that builds its guard, which then names its test here. The shared pipeline (audit, permissions, filters, `WhereVisibleTo`, restrictions): [audit and access](audit-access.md).

- [ ] **The chain is append-only (D6).** Event, hold, release, sign-off, decision and outcome rows are insert-only (confirmations are events, owner 9 December); items, requests and inventories are never deleted or soft deleted. The save guard (`EvidenceAppendOnlyGuard`, first in every save, no exemption; EF Core's `acceptAllChangesOnSuccess` overloads, which would skip it, are refused: `SaveOverloadTests.An_overload_that_takes_acceptAllChangesOnSuccess_is_refused_and_writes_nothing`): `EvidenceAppendOnlyScenarios.The_context_refuses_a_changed_or_deleted_custody_event_and_writes_nothing`, `The_context_refuses_a_deleted_soft_deleted_or_rewritten_item`. Bulk and raw SQL in the product's source, outside the migrations: `EvidenceAppendOnlyArchitectureTests.Nothing_outside_the_migrations_changes_a_custody_table_by_bulk_or_raw_sql` (the tables taken from the guard's types). On PostgreSQL the triggers (events: no `UPDATE`, `DELETE`, `TRUNCATE`; items: no `DELETE`, `TRUNCATE`): `PostgresEvidenceAppendOnlyTests.The_triggers_refuse_changing_deleting_or_truncating_the_chain_and_deleting_or_truncating_an_item`, `The_migrations_down_removes_exactly_its_triggers_and_functions_and_up_makes_them_again`; every PostgreSQL scenario runs with them. PRs 4, 5a and 6 add their tables to the guard and call the trigger helper.
- [ ] **State moves only with its event (D25)**: in the aggregate through `EvidenceChainReplay.Apply`, in the same save, never in a handler; no read model. `EvidenceItemTests` compares the columns with the replayed chain after every event (`Harness.Do`), and `EvidenceAppendOnlyScenarios.An_item_and_its_chain_read_back_as_written_and_replay_to_the_items_columns` after a round trip.
- [ ] **Corrections (D6, attack of 9 December).** Nothing a second person confirmed, never the submission's or acceptance's values, and only when the chain still replays: `EvidenceItemTests.What_a_second_person_confirmed_is_never_corrected_away`, `A_correction_is_refused_when_the_chain_would_no_longer_replay`.
- [ ] **Who may do what (D23).** `EvidencePermissionDefaultsTests.Each_role_holds_the_evidence_permissions_the_spec_gives_it`. Who moves, receives and confirms, each in their own session: not built, PR 3b.
- [ ] **Separation of duties.** Roles: `EvidencePermissionDefaultsTests.No_default_role_holds_both_halves_of_a_separated_duty`; the edited-role step completes no pair (`Shared.Infrastructure/Persistence/EditedRoleEvidenceGrant.cs:66-70` (`KeptApart`), `DefaultRoleSetStepsTests.On_SQLite_edited_roles_gain_the_evidence_permissions_nobody_could_give_them_once`). No rule refuses a role edited into both (1.3 PR 7). Per item (D15: the approver touched nothing of it; user ids; no Admin or Super exception): not built, PR 5a.
- [ ] **Holds and retention before disposal (D11 to D13).** Checked at request, approval and completion; a hold bumps its items' versions. Not built: PRs 4, 5a.
- [ ] **Agency only (D24).** Another agency never sees evidence or learns an item is held. Locations today: the `Agency` filter, `EvidenceLocationRules.FindAsync`, `EvidenceApiTests.Another_agencys_location_is_not_found`. Items and events: the `Agency` filter (by hand on the events), `EvidenceAppendOnlyScenarios.Another_agency_sees_neither_the_item_nor_its_chain`. Items, counts, matches, name paths: PRs 3c, 5b.
- [ ] **Restricted and sealed reports (D24).** A custodian sees the item and chain, not the report. Not built: PR 3c; until then 3b's reads fail closed. Today, by report permission only: `PropertyApiTests.AReportTypeTheReaderCannotRead_IsWithheld_NotShownAsNone`.
- [ ] **An occupied location stays put (D10).** The aggregate refuses (`EvidenceStorageLocationTests.A_move_is_refused_under_itself_while_it_holds_items_and_past_six_levels`) and `HoldsItemsAsync` counts the items: `EvidenceAppendOnlyScenarios.A_location_holding_an_item_is_neither_moved_nor_deactivated_until_the_item_leaves_it`. An act that puts an item in a location does not yet touch the location's token (PR 3b). Deactivated, never deleted (`Modules.Records.Application/Abstractions/DeletedRecordCatalog.cs:118`; no delete request).
- [ ] **Concurrent changes conflict.** `EvidenceLocationConcurrencyScenarios.Two_moves_that_cross_cannot_both_succeed`. Items (D9: sequence, row version): `EvidenceAppendOnlyScenarios.Two_acts_on_one_item_at_once_conflict_and_leave_no_gap_or_duplicate_in_the_sequence`; the 409 is PR 3b's.
- [ ] **A code or tag names one thing.** `EvidenceLocationConcurrencyScenarios.A_code_taken_between_the_check_and_the_save_is_the_code_taken_refusal`; a recode frees the old code today, and the owner's ruling that it stays reserved is PR 7a. A tag unique for ever and never changed (D3): `EvidenceAppendOnlyScenarios.The_tag_and_the_active_item_are_unique_in_the_agency`, `Generated_tags_skip_a_number_already_used_and_a_used_pre_printed_tag_is_refused`; the guard refuses a changed tag.
- [ ] **Views and changes are audited; rows hold codes, never typed text.** `RequestAuditCoverageTests.Every_request_declares_how_it_is_audited`, `EvidenceApiTests.Each_change_writes_a_change_row_naming_the_code_and_never_the_address`. An item's change rows name its tag and kind and hold no name or typed text: `EvidenceAppendOnlyScenarios.Each_change_row_names_the_tag_and_kind_and_holds_no_name_or_typed_text`. An item's views name the item (`AuditSubjects`, PR 3b). The custody digest (D21, PR 3a-2): every custody change row carries its event's keyed digest, key id and version, and an event read back recomputes to it on both databases (`EvidenceAppendOnlyScenarios.Each_event_is_saved_with_its_keyed_digest_and_recomputes_to_it_when_read_back`); a changed column of the event, or of what `Submitted` covers of the item, differs (`A_changed_column_of_an_event_or_of_what_its_submission_covers_no_longer_matches_its_digest`, `Bulk_sql_that_rewrites_an_event_is_refused_by_the_triggers_and_otherwise_breaks_its_digest`); a weight and a barrel length read back at their scales (`A_weight_and_a_barrel_length_read_back_to_the_digests_made_from_them`); an unreadable key "could not be checked" (`An_event_whose_key_cannot_be_read_could_not_be_checked_and_later_events_take_the_new_key`); no key, no save (`A_context_without_the_custody_key_saves_no_custody_event`); a new column needs a new version (`CustodyDigestTests.Every_column_of_the_event_and_of_what_a_submission_covers_of_the_item_is_in_the_form`), and version 1's bytes never change (`Version_1_gives_its_known_answers`). The print that checks both ways is 7b's.
- [ ] **Module off: refused, data kept.** `EvidenceApiTests.With_the_evidence_module_switched_off_every_route_is_refused_and_the_locations_are_kept`.
- [ ] **The server decides.** `EvidenceApiTests.A_role_without_evidence_manage_gets_403_and_reads_only_with_evidence_read`. The screens never decide eligibility or separation.
- [ ] **Stricter, never looser (D27).** Evidence policy needs `evidence.manage` besides `admin.config`: `EvidencePermissionDefaultsTests.The_four_settings_are_declared_in_the_evidence_area_with_their_permissions_and_defaults`. The 30-day delay and the legal floors: not built, PR 4.
- [ ] **State law through `StateProfile` (D18).** The intake fields are (D2): `StateProfile.EvidenceSeizureBases` and `RecordsEvidencePawnshopFlag`, Texas only, enforced by `EvidenceClassification.Checked` (`StateProfileTests.Texas_records_why_a_firearm_was_seized_and_the_pawnshop_flag_and_another_or_an_unknown_state_neither`, `EvidenceItemTests.A_texas_firearm_records_its_seizure_basis_and_nowhere_else_is_one_taken`). The floors and disposal rules come with PRs 4 and 5b, with citations, none for an agency outside Texas.
- [ ] **A report cannot drop held property (D26).** Unlink and delete refused while an item is active; voiding allowed. Not built: PR 3c.
- [ ] **Every table is classified in the PR that adds it (D28).** `CourtOrderStoreCatalogTests.Every_table_of_the_model_is_classified`.
- [ ] **Labels and links (D20, D22).** No person, owner, value or offense on a label; no URL typed or stored. Not built: PRs 7a, 8.
