# Area map: roles and assignments

**Checked at `edcd79b18c0d717230c2d6012752ba4fb783d1ce` (master, 9 December 2026).** Line numbers drift; member names do not: `grep -n '<member>' <file>` and read about 60 lines from there. Update the ranges here in the PR that moves a member by more than a screen.

## What it covers

- **Roadmap 1.3R** (role editor, units and shifts, personnel assignments, scopes, the access picker): `Documents/specs/1.3R-role-editor-and-units.md`. Its `## Progress` ticks PR 1 (the specification); PR 2a (the units and shifts screens) is built, PR 2b and PRs 3 to 10 are unbuilt packets.
- **Under it, 1.3** (`Documents/specs/1.3-permissions-remaining.md`): built, every PR (modules, structure, restrictions, scopes, thirteen default roles; PR 7a the access reads; 7b and 7b-2 user roles through one request; 7c the separation-of-duties catalogue, its `user-admin-restricted` mode and the agency's permission pairs). Its final report is in "As built (PR 7c)".
- **Today:** default roles only, grants and scopes editable per agency; units, shifts and dated unit assignments have routes, and units and shifts React screens (1.3R PR 2a; personnel and modules in 2b); a user's roles are standing Identity roles, held in every agency they belong to, set through `SetUserRolesCommand` and user administration's requests (`UserRoleAssignment`); the agency's separation rules hold on every role and user save.
- Background: the `agency-structure-and-permissions` skill (`references/authority-records-today.md`).
- The shared pipeline (permissions, scopes, `RolePermissions`, `RecordAccess`, restrictions, the behaviors): `Documents/area-maps/audit-access.md`, "Access: key types".

## Key types

Under `Modules.Records.Application/Abstractions/`:

| File | Lines | Members | What it is |
|---|---|---|---|
| `RoleNames.cs` | 14-107 | `Super` (16), `CaseHolders` (68), `All` (71), `Agency` (78), `DisplayName` (106) | Role keys, code constants: thirteen agency roles and Super. |
| `PermissionCatalog.cs` | 4-205 | `AgencyPermissions` (13), `Requires` (146), `DescribeRole` (205) | **The catalogue**: each permission's area and text; what it requires (D34). |
| `IAgencyRolePermissions.cs` | 12-127 | `For` (18), `GrantedBy` (43), `ScopesGrantedBy` (77), `Invalidate` (100), `IsGrantedToUser` (112) | What roles grant in an agency; the walks enumerate `RoleNames.All`. |
| `IUserOrganization.cs` | 17-62 | `UserOrganization` (17), `For` (45), `TodayIn` (51), `ScopesByUnit` (59) | A user's units and subtrees on an agency-local date. |
| `ICurrentUserContext.cs`, `IUserDirectory.cs`, `IUserRecordAccess.cs`, `RolePermissions.Legacy.cs` | The caller (`IsInRole`, no role list); the accounts database; the earlier role sets (D26). |

Under `Modules.Records.Application/Roles/`:

| File | Lines | Members | What it is |
|---|---|---|---|
| `RoleGrants.cs` | 11-106 | `Defaults` (16), `Held` (60), `Widened` (78), `NotHeldBy` (89), `Stored` (104) | Default, legacy and held grants with scopes; what a change widens. |
| `AgencyRolePermissions.cs` | 16-170 | `IsGranted` (81), `RolesGrant` (89), `Load` (98), `AgencyRoleCache` (138) | The cached resolver: roles, requirements, modules, unit limits. |
| `Commands/AgencyRoleWriter.cs` | 16-127 | `WriteAsync` (26), `NotHeldBy` (79), `ThrowIfRoleChangesConflictAsync` (86), `Invalidate` (122) | **The writer** of the three role commands and Super's reset: version, D37, the separation rules the agency enforces (1.3 PR 7c), save, cache dropped. |
| `Commands/SetAgencyRoleGrants/SetAgencyRoleGrantsCommand.cs` | 16-95 | `SetAgencyRoleGrantsValidator` (26), `LockedFor` (64) | Agency roles and permissions only; locked ones kept. |
| `UserRoleAssignmentRule.cs` | 34-211 | `HoldsMore` (65), `HoldsMoreRoleTakenAway` (75), `HoldsMoreReactivated` (83), `Reach` (97), `UnknownRoles` (101), `Refusal` (112), `RestrictedAccessGiven` (134), `RefusesAccountTakeover` (155) | Who may give a role (D27, D37); the reach of `admin.users` (Q1 of 13 December); a user who holds more (Q2), whom no role is taken from and who is not reactivated (the ruling of about 14:29, 1.3 PR 7b-2). |
| `UserRoleAssignment.cs` | 27-196 | `CallerAsync` (41), `CheckAsync` (58), `ApplyAsync` (102), `ThrowIfHoldsMoreAsync` (120), `ThrowIfOwnAccount` (165); `UserRoleChange` (181) | **Giving and taking away a user's roles** (1.3 PR 7b): the one copy of the rule for agency administrators, the caller read from the store; a demo account's roles refused while the demo runs and a role taken away held to Q2's comparison (1.3 PR 7b-2); the warning row, then the write. `SetUserRolesCommand` and the create and update requests use it. |
| `LastAdministratorRule.cs` | 26-118 | `IsAdministrator` (37), `AgenciesLeftWithoutAsync` (49), `ThrowIfLeftWithoutAsync` (69), `SerializeAsync` (92); `LastAdministratorRefusedException` (114) | **The last administrator** (1.3 PR 7b, R14's definition), today only, on role removal, deactivation and deletion; one at a time in the process until 1.3R PR 5b's lock. |
| `RestrictedAccessGivenAudit.cs` | 14-206 | `RestrictedAccessGrant` (14), `EnforcedRefusalAsync` (60), `WriteAsync` (109) | The warning row of restricted access given (D27, Warn): one copy for the role writes, a reactivation (Q3 of about 16:09) and the service's agency grants and sign-in resets; Enforce refuses the grant instead, Off writes nothing (1.3 PR 7c). |
| `SeparationRules.cs` | 24-228 | `Named` (43), `ModeOf` (74), `IsOn` (86), `SettingValueFor` (102), `UserAdminRestrictedIn` (111); `ConflictRule` (142) with `ConflictIn` (152) and `AddsTo` (165); `ISeparationOfDuties` (192); `SeparationOfDutiesRefusedException` (221) | **The separation-of-duties catalogue** (1.3 PR 7c, D27): the four rules with their kinds, modes and settings; what a conflict is and when a save adds to one; the checks' interface; the 403 `separation-of-duties`. |
| `SeparationOfDuties.cs` | 13-140 | `ReadAsync` (32), `ThrowIfRoleChangesConflictAsync` (55), `ThrowIfUserChangeConflictsAsync` (96) | **The checks**: an agency's mode and pairs read; a role change refused when the role or an active holder would add to a conflict the agency enforces; a user change, in each agency they belong to after it. |
| `Queries/GetSeparationRules/`, `Queries/GetSeparationRuleUsers/`, `Commands/SetSeparationRule/`, `Commands/AddPermissionConflict/`, `Commands/RemovePermissionConflict/` | The rules with who is in conflict (`SeparationConflictReading`), a page of the users, a rule's mode (a setting written as the settings command writes it, `SetAgencyConfigurationHandler.StoreAsync`, with its own permission too), a pair added and removed; all `admin.roles` (1.3 PR 7c). |
| `Commands/SetUserRoles/`, `Commands/ResetAgencyRoleAsSuper/` | `SetUserRolesCommand` (`admin.users`, `PUT /users/{id}/roles`); Super's reset of any agency's role (`super.jurisdictions`). |
| `Commands/ResetAgencyRole/ResetAgencyRoleCommand.cs`, `Queries/GetAgencyRoles/GetAgencyRolesQuery.cs` | Reset; the list. `Commands/SetAgencyRolePermissions/`: the Blazor page's command. |
| `Queries/UserAccessReading.cs` | 59-187 | `InfoOf` (65), `Read` (75), `ReadOnlyWith` (120), `LimitsOf` (127), `WhyNot` (134), `AgencyUsers.ListAsync` (178); `NotInEffectReasons`, `RoleSourceDto` | **Another user's access in the agency** (1.3 PR 7a): sources and widest scope from `GrantsFor`, in effect by `IsGranted` (and `incident.read` for a case permission), why not; the users the reads cover (the agency's, of its jurisdiction). |
| `Queries/GetAgencyUsers/`, `Queries/GetPermissionCatalog/`, `Queries/GetPermissionHolders/`, `Queries/GetEffectiveAccess/` | The access reads (1.3 PR 7a): the directory (`admin.users`, paged), the catalogue, a permission's holders (paged users), a user's effective access (`admin.roles`). |

Under `Modules.Records.Domain/Entities/`:

| File | Lines | Members | What it is |
|---|---|---|---|
| `AgencyRole.cs` | 19-166 | `Permissions` (53), `Basis` (61), `Create` (74), `IsCustomized` (87), `KeepOnLegacyBasis` (98), `SetPermissions` (136) | A row per changed or legacy role; none means the default. |
| `Organization/OrgUnit.cs` | 10-281 | `OrgUnitKind` (10), `Path` (45), `MoveTo` (129), `Deactivate` (169) | The unit tree, a materialised path. |
| `Organization/Personnel.cs` | 9-217 | `Assign` (60), `End` (97), `Cancel` (122), `UnitAssignment` (158), `IsCurrentOn` (199) | One per user and agency; dated assignments, one primary a day. |
| `Organization/Shift.cs` | Shifts. Scope values: `Modules.Records.Domain/Common/OrganizationScopes.cs`. |
| `PermissionConflict.cs` | 15-101 | `Create` (48), `Ordered` (62), `SetMode` (72) | An agency's pair of permissions kept apart (1.3 PR 7c), in ordinal order, with its mode (`Modules.Records.Domain/Common/SeparationModes.cs`); its events in `DomainEvents/PermissionConflictDomainEvents.cs`. |

Under `Modules.Records.Application/Organization/`:

| File | Lines | Members | What it is |
|---|---|---|---|
| `UserOrganizationResolver.cs` | 15-184 | `For` (28), `TodayIn` (55), `Load` (65), `SubtreeOf` (120), `AgencyOrganizationCache` (154) | **Scope resolution**: assignments current on the date, their subtrees; cached per agency. |
| `Commands/OrgUnitCommands.cs` | 14-331 | `UpdateOrgUnitCommand` (24), `OrgUnitRules` (72), `NewlyReachingAsync` (128), `Defaults` (301) | Units; a move must not widen the mover's own reach. |
| `Commands/AssignmentCommands.cs` | 16-179 | `AssignUserCommand` (18), `EndAssignmentCommand` (30), `CancelAssignmentCommand` (35), `EnsureNotSelf` (77) | Unit assignments. |
| `Queries/OrganizationQueries.cs` | 16-239 | `PersonnelDto` (51), `GetPersonnelQuery` (76), `ShownName` (198) | Reads; emails and roles only with `admin.users`. |
| `Commands/ShiftCommands.cs`, `Commands/RecordOwningUnitCommands.cs`, `OrganizationScopeChangedHandler.cs` | Shifts; a record's owning unit; the setting's cache drop. |

The caller's units reach `RecordAccess` in `Modules.Records.Application/Common/CurrentRecordAccess.cs:12-43` (`Current`, `UnitsForScopes`); a module limited to units, `ModuleAccess/AgencyModules.cs:33-60` (`Allows`, `LimitedTo`).

Under `Shared.Infrastructure/`:

| File | Lines | Members | What it is |
|---|---|---|---|
| `Identity/UserRecordAccess.cs` | 13-54 | `ForAsync` (16) | Another user's access: their `UserRoles` and units. |
| `Identity/RecordsUserClaimsPrincipalFactory.cs` | 8-39 | `GenerateClaimsAsync` (20) | Role claims from Identity; `agency` claim, none for Super. |
| `Identity/CaseAssigneeDirectory.cs` | 24-110 | `GetAssigneesAsync` (30), `QueryAsync` (85) | Case holders, by `RoleNames.CaseHolders`. |
| `Identity/AccountChangeReader.cs` | 329-335 | `RoleGranted`, `RoleRevoked` | Account audit rows of a role given or taken. |
| `Audit/AuditLogEntryFactory.cs` | 548-688 | `AgencyRolePermissionsChangedDomainEvent` (548), `PermissionConflictAddedDomainEvent` (570), `OrgUnitChangedDomainEvent` (612), `PersonnelAssignmentChangedDomainEvent` (665) | Change rows of roles, the agency's permission pairs (`Separation`) and structure. |
| `Identity/UserRoleStore.cs` | 14-128 | `FindAsync` (16), `GetAgencyAccountsAsync` (38), `SetRolesAsync` (79) | **The user-role writer** (`IUserRoleStore`, 1.3 PR 7b): an account's stored roles and agencies, an agency's accounts for the last-administrator rule, the role write (removals first, stamp rotated). |
| `Identity/HttpCurrentUserContext.cs`, `Identity/UserDirectory.cs`, `Persistence/Configurations/OrganizationConfigurations.cs`, `Persistence/LegacyRoleBasis.cs`, `Persistence/RetiredPermissionCleanup.cs` | The caller on `/api`; agency users with roles; tables (`PermissionConflictEntityConfiguration.cs` too); start-up steps writing role rows (the last drops `demo.test-data`, classic A3b). |

Under `Modules.Records.UI/`:

| File | Lines | Members | What it is |
|---|---|---|---|
| `Services/UserManagementService.cs` | 108-778 | `GetCallerAgencyIdsAsync` (108), `GetCallerReachAsync` (129), `RoleGrantRefusalAsync` (184), `AccountTakeoverRefusalAsync` (248), `CreateAsync`, `UpdateAsync`, `ResetMfaAsync`, `DeleteAsync` | **The user-admin path for the account** (`IUserManagementService.cs`): the agencies within reach (Q1), an agency added (D37), takeover, Super-only users; roles only for a Super user (an agency administrator's go through the role writer, refused here), never a demo account's while the demo runs (1.3 PR 7b-2). |
| `Services/UserAccountAdministration.cs` | 17-110 | `UpdateAsync` (60), `IsProtectedDemoAccountAsync` (89) | The port `IUserAccountAdministration` over the service, for the requests under `Modules.Records.Application/Users/` (classic B1a). |
| `Api/SeparationApiEndpoints.cs` | 16-84 | `MapSeparationApi` (18) | `/api/v1/separation-rules` and `/api/v1/permission-conflicts` (1.3 PR 7c). |
| `Api/AuthApiEndpoints.cs` | 356-435 | `SwitchAgencyAsync` (356), `DescribeAsync` (387), `Describe` (403) | `GET /api/v1/auth/me`: role names (claims) and the active agency's permissions; `PUT /api/v1/auth/active-agency` (classic B0). |
| `Pages/Admin/Roles.razor`, `Services/BlazorCurrentUserContext.cs`, `Authorization/PermissionRequirement.cs` | `/admin/roles`; the caller on pages; page policies. |

## Entry points

- **Roles** (`admin.roles`): `GetAgencyRolesQuery`, `SetAgencyRoleGrantsCommand`, `ResetAgencyRoleCommand`, `SetAgencyRolePermissionsCommand`. `Modules.Records.UI/Api/RoleApiEndpoints.cs` (`MapRoleApi`): `GET /api/v1/roles`, `PUT /api/v1/roles/{role}/grants`, `POST /api/v1/roles/{role}/reset`; and Super's `POST /api/v1/agencies/{agencyId}/roles/{role}/reset` (`ResetAgencyRoleAsSuperCommand`, `super.jurisdictions`, 1.3 PR 7b), which replaced the runbook's manual restore.
- **Structure**: the requests above (`admin.org`; unit and shift lists `config.read`), `SetRecordOwningUnitCommand` (`records.route`), and `SetAgencyModuleCommand`, `SetAgencyModuleUnitsCommand`, `GetAgencyModulesQuery` (`admin.roles`). `OrganizationApiEndpoints.cs:26-143` (`MapOrganizationApi`): `/api/v1/units`, `/api/v1/units/{id}` (and `/deactivate`, `/reactivate`, `/members`), `/api/v1/units/defaults`; `/api/v1/shifts` likewise; `/api/v1/personnel`, `/api/v1/personnel/{userId}/assignments`, `/api/v1/assignments/{id}/end`, `DELETE /api/v1/assignments/{id}`; `/api/v1/modules/{key}/units`; `/api/v1/records/{type}/{id}/owning-unit`. `ModuleApiEndpoints.cs`: `/api/v1/modules/{key}`. Bodies: `ApiContracts.cs:477-531`.
- **Access reads** (1.3 PR 7a): `GetAgencyUsersQuery` (`admin.users`) at `GET /api/v1/users/directory` and `GetEffectiveAccessQuery` (`admin.roles`) at `GET /api/v1/users/{id}/access` (`Modules.Records.UI/Api/UserApiEndpoints.cs:46-66`); `GetPermissionCatalogQuery` and `GetPermissionHoldersQuery` (`admin.roles`) at `GET /api/v1/permissions` and `/permissions/{permission}/holders` (`Modules.Records.UI/Api/PermissionApiEndpoints.cs:15-37`, `MapPermissionApi`).
- **Users** (`admin.users`, classic B1a): the requests under `Modules.Records.Application/Users/` (`CreateUserAccountCommand` and `UpdateUserAccountCommand` give their roles through `UserRoleAssignment`, as `SetUserRolesCommand` at `PUT /api/v1/users/{id}/roles` does, 1.3 PR 7b), behind `/api/v1/users` (`UserApiEndpoints.cs`), and `/api/v1/users/display-names` for any reader. An administrator's own password and own authenticator app are not reset there (403 `own-password-reset`, `own-authenticator-reset`), nor a demo account's password, authenticator or e-mail changed, nor the account deactivated or deleted, while the demo runs (403 `DemoAccount`). Since 1.3 PR 7b (the owner's rulings of 13 December, #702): administration reaches only the agencies where the caller holds `admin.users` (Q1); no deactivation or deletion of a user whose roles grant more than the caller holds (Q2, 403) or of one's own account (Q6, 403); no role taken away, deactivation or deletion that leaves an agency with no administrator (409 `last-administrator`). Since 1.3 PR 7b-2 (the ruling of about 14:29): no role taken away from, and no reactivation of, a user who holds more (403), and no change of a demo account's roles while the demo runs (403 `DemoAccount`).
- **Separation of duties** (`admin.roles`, 1.3 PR 7c): `GetSeparationRulesQuery` at `GET /api/v1/separation-rules`, `GetSeparationRuleUsersQuery` at `GET /api/v1/separation-rules/{id}/users`, `SetSeparationRuleCommand` at `PUT /api/v1/separation-rules/{id}`, `AddPermissionConflictCommand` and `RemovePermissionConflictCommand` at `POST` and `DELETE /api/v1/permission-conflicts` (`SeparationApiEndpoints.cs`); the `UserAdminRestrictedMode` setting through the settings routes too (with `admin.roles`). No screen until 1.3R.
- **Blazor**: `/admin/roles`; no page for the structure. `/admin/users` is a redirect to the React screen since classic B1b (`ClassicRedirects`, its `admin.users` policy kept).
- **React** (`web/src/features/admin/`, 1.3R PR 2a): `/app/admin/units` (`UnitsScreen`, `UnitPanel`, `UnitScopeReadiness`) and `/app/admin/shifts` (`ShiftsScreen`) on `admin.org`, guarded by `requireAnyOf` (`web/src/layout/areas.ts`); Roles stays a link to the Blazor page in `web/src/layout/navigation.tsx`. The Users screen (`web/src/features/users/`, classic B1b): `/app/admin/users` (`UsersScreen`, `UserDialog`, `userForm.ts`) on `admin.users`: the list a page at a time (five columns, so it fits a 1024-pixel screen), the New and Edit dialog (role checkboxes, editable until 1.3R PR 8a but read-only on the administrator's own account, D27, as are Active and Delete there, Q6; the agencies the administrator may grant; Delete, which asks first), Unlock and the resets, each refusal shown as the server words it. A temporary password is held in the screen's state only, never a query or mutation cache; the administrator's own row offers no reset and links to `/account/set-password` and `/account/mfa`.
- **The access picker** (PR 10's restrictions panel, unbuilt) builds on `/api/v1/records/{type}/{id}/access-list`, `/api/v1/units` and `/api/v1/users/display-names` (ids already known). No route lists users to a `record.restrict` holder: open in `1.3R-pr10.md`.

## Tests

- `Modules.Records.Domain.Tests/Entities/`: `AgencyRoleTests`; `Organization/PersonnelTests.cs` and its neighbours.
- `Modules.Records.Application.Tests/Authorization/`: `DefaultRoleSetTests`, `PermissionCatalogTests`, `AgencyRoleCacheTests`, `UserAccessReadingTests`, `SeparationRulesTests` (1.3 PR 7c); elsewhere `CurrentRecordAccessTests`, `ConfigurationImportPlanTests`.
- `Modules.Records.Application.Tests/Users/`: `UserRolesRequestTests` (the role writer, the last administrator, Q1, Q2, Q6, with `UserAdministrationFakes`), `UserAdministrationRequestTests`, `SeparationOfDutiesRequestTests` (the modes on the user saves, Q3, Q4; the fakes' `Separation()` runs the real checks).
- `Infrastructure.IntegrationTests/Identity/`: `AgencyRolePermissionsTests`, `UserRecordAccessTests`, `UserDirectoryTests`, `UserRoleStoreTests`, `CaseAssigneeDirectoryTests`, `AccountAuditTests`.
- `Infrastructure.IntegrationTests/Organization/`: `OrgUnitCommandsTests`, `ShiftCommandsTests`, `AssignmentCommandsTests`, `UserOrganizationTests`, `ModuleUnitLimitTests`, the scope tests. Data steps: `Postgres/DefaultRoleSetStepsTests.cs`, `Postgres/RetiredPermissionCleanupTests.cs`. The import's role check: `Configurations/AgencyConfigurationTransferFlowTests.cs`.
- `Modules.Records.UI.Tests/`: `Account/UserRoleAssignmentTests.cs` (what stays in the service), `Account/UserRoleWriteCoverageTests.cs`, `Api/UserRolesApiTests.cs` (1.3 PR 7b), `Api/SeparationApiTests.cs` (1.3 PR 7c), `Api/UserAdministrationApiTests.cs`, `Api/RoleApiTests.cs`, `Api/AccessReadApiTests.cs`, `Api/OrganizationApiTests.cs`, `Api/ModuleApiTests.cs`.
- `web/src/features/admin/` (Vitest): `UnitsScreen.test.tsx`, `ShiftsScreen.test.tsx`, `UnitScopeReadiness.test.tsx`, `unitTree.test.ts`, `structureForms.test.ts`, `dates.test.ts`; `web/src/layout/areas.test.tsx` (`requireAnyOf`) and `navigation.test.ts`. Playwright: `web/e2e/admin-structure.spec.ts`.

## Shared files

See `Documents/build-packets/README.md` and "Collides with" in each packet (`1.3R-pr<N>.md` there).

- `web/openapi/v1.json` (regenerate): 1.3 PR 7 and every server PR (3a, 3b, 4, 5a, 5b, 5c, 9). `RequestRolesBaseline.tsv`: those adding a request.
- `AgencyRoleWriter.cs`: 3a, 4, 5b, 6. `RoleApiEndpoints.cs`: 3a, 4, 5b. `GetAgencyRolesQuery.cs` or its handler: 3a, 4, 6. `UserRoleAssignmentRule.cs`: 5a, 5b.
- `UserManagementService.cs`: 5a, 5b, 8a, and 1.5. `UserRoleAssignment.cs`, `SeparationOfDuties.cs` and `LastAdministratorRule.cs`: 5a, 5b. `web/src/features/users/` (B1b): 1.3 PR 7b (a Vitest case), 1.3R PR 8a (read-only roles), 1.5 PR 7b and PR 8. `CaseAssigneeDirectory.cs` and the import plan: 3b, then 5a.
- `AuditLogEntryFactory.cs`: 3a, 4. `ApiProblems.cs`: 3a, 5b. `ApiContracts.cs`: 4, 5a. `SettingsCatalog.cs`: 1.3 PR 7, 3b.
- Migration snapshots: records 3a; accounts 5b, 5c, 8b, never beside a 1.5 accounts PR. `AuthDbContext.cs`, `AccountChangeReader.cs`: 5b, 5c.
- The React admin folder PR 2 creates, `web/src/router.tsx`, `navigation.tsx`, `permissions.ts`, `scripts/demo-browser/a11y.js`: between them 2, 6, 7, 10. `Modules.Records.UI/Demo/`: 3a, 5a, 8a.

**What the remaining packets add.** 1.3 PR 7 comes before most of 1.3R; PRs 2, 3a and 10 can start now.

- **1.3 PR 7**: built (7a the review reads; 7b `SetUserRolesCommand` with the last administrator and Super's reset; 7c the separation catalogue). 1.3R's role and assignment PRs extend `SeparationOfDuties` to dated assignments (R13) rather than add a second check.
- **PR 2**: React units, shifts, personnel, modules. No server change.
- **PR 3a**: `AgencyRole` gains kind, names, `BasedOn`, retired, `DefaultsSeen`; create, copy, rename, retire; restricted access confirmed; resolution over the agency's rows, not `RoleNames.All`.
- **PR 3b** (after 3a): custom roles in `LockTakeoverRoles`, `PublicOutputPreparerRoles`, the configuration file; case holders by `case.work`, `CaseHolders` deleted.
- **PR 4**: preview, comparison, pending defaults (after 3a and 1.3 PR 7); confirmation on the module and structure commands (after 2 and 3a).
- **PR 5a** (after 3a and 1.3 PR 7): `IUserAgencyRoles.RolesOf`, every check moved onto it; nobody's access changes.
- **PR 5b** (after 5a): `RoleAssignment` in the accounts database, with dates; the last administrator over time.
- **PR 5c** (after 5a, in practice 5b): the agency or non-agency marker.
- **PR 6** (after 2, 3a, 4): React roles screens; deletes `Roles.razor` and `SetAgencyRolePermissionsCommand`.
- **PR 7** (after 2, 5b, 5c, 6): the person screen. It declares `AssignmentEndingNoticeDays` (ruling, 9 December).
- **PR 8a** (after 7): standing roles copied into assignments at start-up, then unread. **PR 8b** deletes them, only after 8a has **deployed**.
- **PR 9** (after 3a; not beside 1.5 PR 9): roles and units in agency setup (`POST /api/v1/agencies`).
- **PR 10**: the restrictions panel and its picker.

## Review pack

For a diff touching a role, a unit, an assignment or user administration. The pack in `audit-access.md` applies too.

- [ ] **Nobody grants what they do not hold**, on every path that writes a role: `AgencyRoleWriter.WriteAsync`, and the import (`ConfigurationImportPlan.Sections.cs:29-130`, `PlanRoles`). `AgencyRolePermissionsTests.Nobody_grants_a_permission_they_do_not_hold_but_anyone_may_take_one_away`, `ConfigurationImportPlanTests.A_role_never_gains_a_permission_the_importer_lacks`. Nor wider: "Stricter, never looser" in `audit-access.md`.
- [ ] **Every writer of role rows drops the cache**: the writer, the import (`ImportAgencyConfigurationCommand.cs:99-158`, `ApplyRolesAsync`), start-up steps, the demo seed. `AgencyRolePermissionsTests.Giving_a_role_a_permission_takes_effect_at_once`. `AgencyRoleRowWriterCoverageTests` lists the writers (the writer, the import, start-up steps, the demo seed, and migrations' raw-SQL helpers, which stay on its per-file allow-list: [rulings/1.3R.md](../rulings/1.3R.md)); a new writer means grep `AgencyRoles.Add` and `SetPermissions(` and the allow-list.
- [ ] **Locked permissions stay; requirements hold.** `AgencyRolePermissionsTests.The_administrator_role_keeps_user_and_role_management` and `A_permission_is_held_only_with_what_it_requires_and_a_role_is_saved_only_with_it`.
- [ ] **Super is kept out**, and a jurisdiction admin is managed by Super only. `AgencyRolePermissionsTests.Only_agency_roles_and_agency_permissions_can_be_set`, `UserRoleAssignmentTests.A_user_with_no_home_agency_is_managed_by_Super_users_only`.
- [ ] **Who may give a role** (`UserRoleAssignmentRule.Refusal`), only within the agencies where the caller holds `admin.users` (Q1). Enforced by `UserRoleAssignment` for every role write of an agency administrator (1.3 PR 7b); the service refuses theirs. `UserRolesRequestTests.A_role_granting_a_permission_the_caller_lacks_in_one_of_the_users_agencies_is_refused` and `User_administration_reaches_only_the_agencies_where_the_caller_holds_admin_users`; `UserAdministrationApiTests.A_role_that_reads_wider_than_the_administrator_is_refused`; `UserRolesApiTests.User_administration_reaches_only_the_agencies_where_the_administrator_holds_admin_users`; `UserRoleAssignmentTests.An_agency_administrators_role_change_is_refused_here_since_roles_go_through_the_role_writer`.
- [ ] **Nobody changes their own roles or assignments.** `UserRoleAssignmentTests.Nobody_changes_their_own_roles_but_may_edit_the_rest_of_their_account`, `AssignmentCommandsTests.Nobody_changes_their_own_assignments`.
- [ ] **No account takeover** by a reset; **a role change ends open sessions.** `UserRoleAssignmentTests.Resetting_the_sign_in_of_a_user_whose_roles_grant_more_than_the_caller_holds_is_refused` and `A_change_of_agencies_ends_the_users_open_sessions_and_a_rename_does_not`; `UserRolesApiTests.Roles_are_set_under_D27_and_D37_and_a_change_ends_the_users_sessions`.
- [ ] **No deactivation or deletion of a user who holds more, or of oneself** (Q2, Q6; restricted access aside, D27; unlock unchecked). `UserRolesRequestTests.A_user_whose_roles_grant_more_than_the_caller_holds_is_not_deactivated_or_deleted_restricted_access_aside`, `UserRolesApiTests.A_user_who_holds_more_is_not_deactivated_or_deleted_and_nor_is_ones_own_account_but_either_is_unlocked`.
- [ ] **No role taken away from, and no reactivation of, a user who holds more** (the ruling of about 14:29, 1.3 PR 7b-2: Q2's comparison over every role the user holds now, in every agency they belong to now, through `UserRoleAssignment.CheckAsync` on every request that writes roles; restricted access aside). `UserRolesRequestTests.No_role_is_taken_away_from_a_user_whose_roles_grant_more_than_the_caller_holds_restricted_access_aside` and `A_user_whose_roles_grant_more_than_the_caller_holds_is_not_reactivated_restricted_access_aside`, `UserRolesApiTests.A_user_who_holds_more_loses_no_role_and_is_not_reactivated_until_the_administrator_holds_it_too`, `UserAdministrationApiTests.Taking_a_role_away_is_held_to_what_the_administrator_holds_in_each_of_the_users_agencies`. Removing an agency is not held to it (owner question in #706).
- [ ] **Nobody resets their own sign-in from user administration** (the owner's rulings of 13 December): their own password (`own-password-reset`) and their own authenticator app (`own-authenticator-reset`), refused in the request before the user is looked up and in the service; the Users screen offers neither on the administrator's own row. `UserAdministrationApiTests.An_administrator_cannot_reset_their_own_password_here_and_is_sent_to_their_password_page`, `An_administrator_cannot_reset_their_own_authenticator_app_here_and_is_sent_to_their_two_step_page`; `UserSignInAdministrationTests.ResetMfa_OfTheCallersOwnAccount_IsRefused_AndChangesNothing`.
- [ ] **A demo account stays usable while the demo runs**: no reset, deactivation, deletion, e-mail change, role change or change of its agencies (403 `DemoAccount`; its agencies by the update request and the service, Q4 of about 16:09; the roles by the role writer's check on every request that writes them, and by the service for a Super user, 1.3 PR 7b-2). `UserAdministrationApiTests.Demo_accounts_are_not_reset_deactivated_deleted_or_given_another_e_mail_address_while_the_demo_is_on` and `A_demo_accounts_roles_are_not_changed_by_either_request_while_the_demo_is_on`, `UserRolesRequestTests.A_demo_accounts_roles_are_not_changed_while_the_demo_runs_by_any_request_that_writes_them`, `UserRoleAssignmentTests.A_Super_user_does_not_change_a_demo_accounts_roles_while_the_demo_is_on`.
- [ ] **A temporary password is shown once and kept nowhere** on the Users screen (no query or mutation cache, URL, storage or log). `UsersScreen.test.tsx` ("makes a user: … in no cache, and gone after Done").
- [ ] **An access read says what the check enforces, about this agency's users only, and no more than the caller may see** (1.3 PR 7a): `UserAccessReading.Read` takes `inEffect` from `IAgencyRolePermissions.IsGranted` (with `incident.read` for a case permission, as `RecordAccess` reads cases), never its own rule; the directory, holders and effective access reach users through `AgencyUsers.ListAsync` (the active agency's, of its jurisdiction, no demo visitor), and a nameless user's email reaches only `admin.users`. `AccessReadApiTests.Another_agencys_user_a_demo_visitor_and_a_missing_user_are_one_404` and `Each_read_needs_its_permission_and_a_user_without_a_name_is_not_shown_by_their_email_without_admin_users`, `UserAccessReadingTests`.
- [ ] **Only user administration and seeding give users roles.** `UserRoleWriteCoverageTests.Only_user_administration_and_seeding_add_roles_to_users`.
- [ ] **Assignments have dates; scope follows the current ones only**, at once. `PersonnelTests.Two_primary_assignments_never_cover_the_same_day`, `UserOrganizationTests.The_place_follows_the_date_end_dates_inclusive` and `The_structure_is_cached_and_the_commands_drop_the_cache`.
- [ ] **A unit in use is not deactivated.** `OrgUnitCommandsTests.Deactivation_waits_for_the_units_beneath_and_for_current_and_future_assignments`.
- [ ] **Role, unit and user-role changes are audited.** `AgencyRolePermissionsTests.A_change_is_audited_and_choosing_the_default_follows_it_again`, `OrgUnitCommandsTests.Every_change_is_audited_in_the_agency`, `AccountAuditTests.A_role_granted_and_revoked_are_named`.
- [ ] **The last administrator** (R14's definition: active, a home agency, `admin.users` and `admin.roles` there; a jurisdiction admin does not count): a role taken away, a deactivation or a deletion is refused (409) in each of the user's agencies, today only (1.3 PR 7b), and so is a Super user's role removal through the service (`UserRoleAssignmentTests.A_Super_users_role_removal_keeps_an_agencys_last_administrator`); agencies, a role's grants, resets, dates and a database lock are PR 5b's. `UserRolesRequestTests` (three cases), `UserRolesApiTests.An_agencys_last_administrator_keeps_their_role_their_account_and_its_active_state`.
- [ ] **The separation rules hold on every role and user save** (1.3 PR 7c): `AgencyRoleWriter` (the role commands and Super's reset) and the import call `ThrowIfRoleChangesConflictAsync`, `UserRoleAssignment.CheckAsync` and the update request `ThrowIfUserChangeConflictsAsync`; a grant of restricted access the caller lacks is recorded first under Warn and refused under Enforce, on every path that gives access (roles, agencies added, a reactivation, a sign-in reset). `SeparationRulesTests`, `SeparationOfDutiesRequestTests`, `SeparationApiTests.Under_Enforce_a_role_save_that_adds_to_a_conflict_is_refused_and_one_that_leaves_it_is_not`, `AgencyConfigurationTransferFlowTests.A_role_import_is_held_to_the_separation_rules_all_its_roles_together_and_a_retired_permission_is_left_out`.
- [ ] **Unbuilt, no test:** restricted access confirmed (PRs 3a, 4), one answer to "which roles here" (PR 5a).
