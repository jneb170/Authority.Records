# Area map: audit and access

**Checked at `91d56fd69e6cd16d5bcd30c45eaccbc85b3e7afb` (master, 9 December 2026).** Line numbers drift; member names do not: `grep -n '<member>' <file>` and read about 60 lines from there. Update the ranges here in the PR that moves a member by more than a screen.

## What it covers

- **Audit** (roadmap 1.4, done): `Documents/specs/1.4-complete-audit.md`; "Access audit" in `Documents/architecture/audit.md`.
- **Access** (1.3, PR 7 not built): `Documents/specs/1.3-permissions-remaining.md`. Of **1.3R** (`Documents/specs/1.3R-role-editor-and-units.md`) only the specification is merged: roles, units and restrictions have routes and one Blazor page, no React screen.
- `AppDbContext`, `AgencyScopeExtensions`, `RecordAccess` and `RecordRestrictionStamper` are tabled in `Documents/core-files-digest.md` ("the digest"; its ranges are older than this page's): read that, not the files.

## Audit: key types

Pipeline order: `Modules.Records.Application/AssemblyReference.cs:20-33` (`AuditBehavior`, `SessionGateBehavior`, `AuthorizationBehavior`, `RecordScopeBehavior`, `DemoRateLimitBehavior`, `ValidationBehavior`, `LockExpiryBehavior`). Audit is outermost; the session gate (roadmap 1.5 PR 3a) runs next, before any permission check.

Under `Modules.Records.Application/Abstractions/Audit/`:

| File | Lines | Members | What it is |
|---|---|---|---|
| `AuditedAttribute.cs` | 16-31 | `Subject`, `SubjectKey`, `OpensRecord` | On every request, with its `AuditKind` (`AuditKind.cs`). |
| `AuditRedactAttribute.cs` | 4-86 | `AuditMask` (4), `AuditIdentifier` (27), `AuditRedactAttribute` (71) | `Omit`, `Token` or `FreeText`; `AuditKeepAttribute` keeps a code readable. |
| `AuditSubject.cs` | 7-172 | `AuditSubjects` (15), `IAuditSubjectSource` (157), `IAuditSubjects` (163), `IAuditSubject` (169) | Record types; the request, response and item interfaces. |
| `AuditAccessEntry.cs` | 7-132 | `IAuditWriter` (80), `AuditUnavailableException` (117) | The access row and its writer; `AuditScope.cs` is the request's ambient scope. |
| `AuditIdentifierTokens.cs` | 25-181 | `Normalize` (75), `Format` (97) | Token shape; a token holds no digit. |

Under `Modules.Records.Application/Common/`:

| File | Lines | Members | What it is |
|---|---|---|---|
| `Behaviors/AuditBehavior.cs` | 66-178 | `Handle` (66) | Nested request skipped; a thrown one classified, written, rethrown; a success coalesced or written; a read refused if its row fails. |
| `Behaviors/AuditBehavior.cs` | 316-590 | `ShouldWriteSuccess` (316), `Build` (325), `SafeCriteria` (465), `SafeRequestSubjects` (541), `TryWriteAsync` (568) | A change that wrote change rows writes no access row. |
| `Audit/AuditRequestRules.cs` | 12-164 | `For` (66), `IsRead`, `RequestSubjects` (122), `ResponseSubjects` (141) | Per request type; subjects from the request's own properties. |
| `Audit/AuditCriteria.cs` | 30-428 | `Serialize` (60), `Walk` (194), `MaskedByName` (337), `ScrubFreeText` (408) | Criteria JSON, fail closed. |
| `Audit/AuditReadCoalescer.cs`, `Audit/RequestExceptionClassifier.cs` | The 10-second window; exception to outcome. |
| `Audit/RestrictedRecordAccessLog.cs` | 87-200 | `RecordOpenedAsync` (108), `RefusalCheck` (144), `DecideRefusalAsync` (175) | Restricted opens; was a "not found" a refusal. |

Under `Shared.Infrastructure/`:

| File | Lines | Members | What it is |
|---|---|---|---|
| `Audit/AppDbContextAuditWriter.cs` | 41-50 | `WriteAsync` (50) | The access row, in a context and scope of its own. |
| `Audit/AuditLogEntryFactory.cs` | 44-260 | `CreateFromDomainEvent` (44), `ScrubTypedTextPayload` (160) | Change rows from domain events; typed reasons scrubbed. |
| `Audit/AuditRecordStamp.cs` | 26-35 | `ApplyAsync` (35) | Stamps `RestrictedRecordId`; the viewer withholds by it. |
| `Audit/Integrity/AuditRowMacInterceptor.cs` | 19-84 | `Mac` (78) | Digest and MAC on every audit row. |
| `Audit/Integrity/AuditChainSealer.cs` | 37-104 | `SealBatchAsync` (84) | Hash chains. |
| `Audit/Integrity/AuditChainVerifier.cs` | 33-89 | `VerifyAsync` (54), `TryVerifyAsync` (72) | Verification. |
| `Audit/Integrity/AuditRetention.cs` | 81-110 | `ApplyAsync` (100), `Decide` (110) | The only code that removes audit rows. |
| `Audit/Integrity/AuditAlerts.cs` | 26-252 | `AuditAlertBook` (26), `AlertingAuditWriter` (209), `AuditAlertMonitor` (234) | Alerts. |
| `Audit/Integrity/AuditIdentifierTokenizer.cs` | 97-138 | `Tokenize` (106), `AuditIdentifierTokenLookup` (126) | Keyed tokens; the lookup. |
| `Audit/Integrity/AuditKeyTrail.cs` | 17-141 | `RecordAsync` (60) | At each start, the trail names each non-integrity key in use (identifier, user name, custody) and says when a lost one was replaced. |
| `Audit/Integrity/AuditKeyRing.cs`, `Audit/Integrity/AuditCanonical.cs`, `Audit/Integrity/AuditChains.cs` | Keys; canonical forms; chain ids and break reports. |
| `Identity/AuditingSignInManager.cs`, `Identity/SignInAuditRecorder.cs`, `Identity/AccountAuditInterceptor.cs` | Sign-in and account rows, outside MediatR. |

The Logs search: `Modules.Records.Application/Admin/Queries/GetAuditLogs/AuditLogQueryExecutor.cs` (`WithoutAuditManagement`, `SeenInFullAsync`). Settings: `Modules.Records.Application/Admin/AuditSettings.cs` (`SettingScope.Audit`).

## Access: key types

Under `Modules.Records.Application/`:

| File | Lines | Members | What it is |
|---|---|---|---|
| `Abstractions/Permissions.cs` | 15-344 | `AuditRead` (278), `AuditManage` (285), `All` (316) | Permission names. |
| `Abstractions/PermissionScope.cs` | 13-226 | `AllowedFor` (153), `Grant` (181) | Scopes; stored as `permission@scope`. |
| `Abstractions/RolePermissions.cs` | 14-320 | `RestrictedAccess` (238), `For` (276), `ScopeFor` (284), `LockedFor` (288) | Default role sets. |
| `Abstractions/RecordTargets.cs` | 19-145 | `ITargetsRecords` (19), `RecordTarget` (84), `CreatesRecordAttribute` (137), `ScopeCheckedInHandlerAttribute` (145) | How a command names its records. |
| `Abstractions/QueryFilterNames.cs`, `Abstractions/SystemAccess.cs` | Named filters; system mode for background work. |
| `Common/Behaviors/AuthorizationBehavior.cs` | 14-43 | `Handle` (24) | Enforces `RequiresPermissionAttribute`. |
| `Common/Scopes/RecordScopeCheck.cs` | 29-100 | `EnsureCoversAsync` (35), `CoversAsync` (69) | For `RecordScopeBehavior`: unseen is "not found", beyond scope is refused. |
| `Roles/UserRoleAssignmentRule.cs` | 26-83 | `Refusal` (61) | Who may give a role. |
| `Roles/AgencyRolePermissions.cs`, `Roles/RoleGrants.cs`, `Roles/Commands/AgencyRoleWriter.cs` | An agency's stored roles, cached; the one writer. |
| `Abstractions/RecordAccess.cs` | 387-494 | `For` (387) | The only map from permissions to flags. Digest. |
| `Common/Extensions/AgencyScopeExtensions.cs` | 676-715 | `ReadToDecide` (676) | And `WhereVisibleTo`. Digest. |

Under `Shared.Infrastructure/`:

| File | Lines | Members | What it is |
|---|---|---|---|
| `Persistence/AppDbContext.cs` | 601-742 | `SaveChangesAsync` (601), `Collect` (722), `ApplyAsync` (735) | The save stamps restrictions in its transaction. Digest. |
| `Persistence/AppDbContext.cs` | 1355-1399 | `ApplyGlobalFilters` (1355) | Soft-delete, tenant and agency filters. |
| `Persistence/AppDbContext.Visibility.cs` | 24-60 | `ApplyVisibilityFilters` (24) | The Visibility filter. |
| `Persistence/RecordRestrictionStamper.cs` | 135-255 | `Collect` (135), `ApplyAsync` (255) | Digest. |
| `Persistence/UnitDefaultRestrictions.cs`, `Persistence/RecordRestrictionMaintenance.cs` | A unit's default restriction; the rebuild. |
| `Identity/HttpTenantProvider.cs`, `Identity/HttpCurrentUserContext.cs` | Tenant and user for `/api`: the jurisdiction claim and the session's agency (`ActiveAgencyFeature`); the home agency (the `agency` claim) only for a jurisdiction-level permission. |
| `Identity/ActiveAgency.cs`, `Identity/ActiveAgencySwitcher.cs` | Classic B0: `ActiveAgency.Resolve` (D4), `AccountAgencies`, the feature; `ResolveAsync` (D5's reset), `CurrentAsync` (a circuit's agency, from the session, D19) and `SwitchAsync` (D6 to D8, rows in both agencies first; the API's `PUT` and the classic header both call it). |
| `Identity/UserRecordAccess.cs` | Another user's `RecordAccess`, from their roles and units. |
| `Identity/PasswordChangeReasons.cs`, `Identity/TemporaryPasswords.cs`, `Identity/OwnPasswordChange.cs` | The forced change (roadmap 1.5 PR 6b-1, D14, D15): the account's reason (`Temporary`, `Recovery`) and its cookie claim, with the demo exemption (`Applying`); generated passwords valid 7 days; a user's own change (the current password in the credential scope, the other sessions ended through `ISessionStore.EndUserSessionsAsync`, the cookie issued again with the same `sid`). The confinement is `Modules.Records.UI/Middleware/MustChangePasswordMiddleware.cs`, the page `Modules.Records.UI/Pages/Account/SetPassword.cshtml(.cs)`. |
| `Identity/RecordsPasswordValidator.cs`, `Identity/AccountRules.cs`, `Identity/BannedPasswords/BannedPasswordList.cs`, `Identity/PwnedPasswordsRangeCheck.cs` | The password rules (roadmap 1.5 PR 6a, D13): the only `IPasswordValidator` (registered in `AddRecordsIdentity`), so an account's creation, a reset and a change all meet them; the primary agency's `PasswordMinimumLength` (`IAccountRules`, D8); the bundled list (`passwords.txt.gz`, `version.txt`, read once); the optional range check (`Authentication:PasswordRangeCheck`). The demo exemption (D16) only while `Demo:Enabled`. |

Tenant per request scope: `Modules.Records.UI/Api/RecordsApi.cs:158-174` (`AddPrincipalOnlyTenancy`); pages and circuits get `BlazorTenantProvider`, which follows the same session's agency through the classic header's `Modules.Records.UI/Services/ActiveAgencyContext.cs` (D19; `MainLayout.razor`'s `FollowSessionAgencyAsync` reloads a page whose session has moved). The request's agency is put on it by `Modules.Records.UI/Middleware/SessionStateMiddleware.cs` (`InvokeAsync`); the page's stated agency is checked by `Modules.Records.UI/Api/ApiActiveAgencyFilter.cs` (409 `agency-changed`).

## Entry points

- **Audit requests** (`Modules.Records.Application/Admin/`, all `AuditKind.AuditRead`): `GetJurisdictionAuditLogsQuery`, `GetAuditStatusQuery`, `VerifyAuditIntegrityCommand` (`audit.read`); `AcknowledgeAuditAlertCommand`, `GetAuditSettingsQuery`, `SetAuditSettingsCommand` (`audit.manage`); Super has twins of three only: `GetSuperAuditLogsQuery`, `GetSuperAuditStatusQuery`, `AcknowledgeSuperAuditAlertCommand`.
- **Audit routes** (none for Super), `Modules.Records.UI/Api/AuditApiEndpoints.cs:48-138` (`MapAuditApi`): `GET /api/v1/audit/status`, `POST /api/v1/audit/verifications`, `POST /api/v1/audit/alerts/{id}/acknowledgements`, `POST /api/v1/audit/entries/search`, `GET` and `PUT /api/v1/audit/settings`.
- **Audit pages** (Blazor): `/admin/logs` and `/super/logs` render `Modules.Records.UI/Components/AuditLogViewer.razor` with `AuditIntegrityPanel`.
- **Roles**: `GetAgencyRolesQuery`, `SetAgencyRoleGrantsCommand`, `ResetAgencyRoleCommand`, and the Blazor page's `SetAgencyRolePermissionsCommand`. `Modules.Records.UI/Api/RoleApiEndpoints.cs`: `/api/v1/roles`, `/api/v1/roles/{role}/grants`, `/api/v1/roles/{role}/reset`. Page `/admin/roles`. A user's roles are set with the rest of the account (below).
- **User administration (classic B1a)**: the requests under `Modules.Records.Application/Users/` (`admin.users`, `AuditKind.Admin`; the options query `Reference`, as the page's lookups are): `GetManageableUsersQuery`, `GetManagedUserQuery`, `GetUserAdministrationOptionsQuery`, `CreateUserAccountCommand`, `UpdateUserAccountCommand`, `ResetUserPasswordCommand`, `UnlockUserAccountCommand`, `ResetUserAuthenticatorCommand`, `DeleteUserAccountCommand`. `Modules.Records.UI/Api/UserApiEndpoints.cs`: `/api/v1/users` (`GET`, `POST`), `/api/v1/users/options`, `/api/v1/users/{id}` (`GET`, `PUT`, `DELETE`), `/api/v1/users/{id}/password-reset`, `/api/v1/users/{id}/unlock`, `/api/v1/users/{id}/mfa-reset`. The React screen `/app/admin/users` (classic B1b, `web/src/features/users/`) is their one caller; the classic page `/admin/users` is removed (a redirect row in `ClassicRedirects`). Every rule (#118's agency boundary, D27 own roles, D37 grants and account takeover, Super-only users, the Warn-mode row first, the demo account's password) stays in `Modules.Records.UI/Services/UserManagementService.cs`; the handlers reach it through the port `IUserAccountAdministration` (`Modules.Records.Application/Abstractions/`, implemented by `Modules.Records.UI/Services/UserAccountAdministration.cs`), and the service reads its caller only through `Modules.Records.UI/Services/UserAdministrationCaller.cs` (the circuit's state in a circuit, `ICurrentUserContext.BrowserUser` on `/api`). The handlers add checks of their own: the user must be one the caller manages before anything else (`IUserManagementService.GetManageableByIdAsync`), so a missing user, one outside the caller's agencies and a Super-only one are one 404; a demo account is not deactivated, deleted, authenticator-reset or given another e-mail address (any change of the stored address, letter case included) while the demo runs (`DemoAccountRefusedException`, 403 `DemoAccount`, the owner's rulings of 12 and 13 December; the service already refused its password reset); and an administrator's own password and own authenticator app are not reset (`OwnPasswordResetRefusedException`, 403 `own-password-reset` with `setPasswordPath`; `OwnAuthenticatorResetRefusedException`, 403 `own-authenticator-reset` with `mfaPath`, classic B1b; rulings of 13 December), which the service refuses too (`OwnPassword`, `OwnAuthenticator`). A refusal is thrown (`Modules.Records.Application/Users/UserAccountRefusals.cs`), never returned. Inside a request the service's proxy leaves the row to the request's (D4); an `Admin` query whose answer lists records names them (`AuditBehavior`, `ResponseListsRecords`).
- **Restrictions**: `Modules.Records.Application/Restrictions/RecordRestrictionRequests.cs:87-130` (`GetRecordRestrictionsQuery`, `RestrictRecordCommand`, `LiftRecordRestrictionCommand`, `SetRecordAccessListCommand`) and `SetUnitDefaultRestrictionCommand`. `Modules.Records.UI/Api/RestrictionApiEndpoints.cs`: `/api/v1/records/{type}/{id}/restrictions`, `/api/v1/records/{type}/{id}/access-list`, `/api/v1/units/{unitId}/default-restriction`.
- **Structure** (no page): `Modules.Records.UI/Api/OrganizationApiEndpoints.cs` and `Modules.Records.UI/Api/ModuleApiEndpoints.cs`: `/api/v1/units`, `/api/v1/shifts`, `/api/v1/personnel`, `/api/v1/modules`.
- **Outside MediatR**: `PageRefusalAuditRecorder` and `AdminServiceAuditProxy` (`Modules.Records.UI/Services/Audit/`), over `AdminCallAuditRecorder.cs` in the application's `Common/Audit`. Origin: `UiAuditOrigin.cs`. Page policies: `RecordsAuthorizationPolicies.cs`.

## Tests

- `Modules.Records.Application.Tests/Audit/`: `RequestAuditCoverageTests` (every request: declared, subjects, redaction; `ChangesNamingNoRecord`), `AuditBehaviorTests`, `AuditCriteriaTests`.
- `Modules.Records.Application.Tests/Authorization/`: `CommandAuthorizationCoverageTests`, `RequestPermissionBaselineTests` (who may send what), `RecordVisibilityCoverageTests`, `RecordScopeCoverageTests` and `ReadToDecideCoverageTests` (source scans: filters, `WhereVisibleTo`, scopes, reads to decide).
- `Infrastructure.IntegrationTests/Persistence/SaveOverloadTests.cs` (no save skips the context's pipeline), `Infrastructure.IntegrationTests/Audit/` (`AccessAuditFlowTests`: the real pipeline) and `Infrastructure.IntegrationTests/Audit/Integrity/` (MAC, chains, breaks, retention, alerts, tokens).
- `Infrastructure.IntegrationTests/AgencyIsolation/`, `Infrastructure.IntegrationTests/Restrictions/` (`RestrictionStampFailureTests`: a failed stamp commits nothing), `Infrastructure.IntegrationTests/Organization/` (scopes), `Infrastructure.IntegrationTests/Identity/` (`SignInAuditTests`, `AccountAuditTests`, `DecisionReadTests`; the password rules: `RecordsPasswordValidatorTests`, `PasswordRulesTests`, `BannedPasswordListTests`, `PasswordLiteralsTests`; the forced change: `ForcedPasswordChangeTests`).
- `Modules.Records.UI.Tests/Account/` for the forced change through the host: `SetPasswordPageTests`, `MustChangePasswordMiddlewareTests`, `DemoPasswordChangeTests`; the Users screen's one showing of a generated password: `web/src/features/users/UsersScreen.test.tsx`.
- `Modules.Records.UI.Tests/Api/` (`AuditApiTests`, `AuditSearchApiTests`, `PageRefusalAuditTests`, `ApiTenancyTests`, `RoleApiTests`, `ActiveAgencyApiTests`, `UserAdministrationApiTests`); `Modules.Records.Application.Tests/Users/UserAdministrationRequestTests.cs`; `UiDataAccessArchitectureTests`, `ActiveAgencySourceTests`, `PagePermissionBaselineTests`; the classic header's agency: `Modules.Records.UI.Tests/Services/ActiveAgencyContextTests.cs` and `Modules.Records.UI.Tests/Admin/MainLayoutAgencyTests.cs`. `Infrastructure.IntegrationTests/Identity/` also holds `ActiveAgencyResolverTests` and the store's conditional updates (`UserSessionTests`).

## Shared files

See "Shared files" in `Documents/build-packets/README.md`.

- `Modules.Records.Application.Tests/Authorization/RequestRolesBaseline.tsv`: a line per new request.
- `Permissions.cs`, `PermissionCatalog.cs`, `RolePermissions.cs`: a new permission goes in all three, and in Admin's default or `RestrictedAccess`.
- `RecordAccess.cs` (a flag in `For`) and `AgencyScopeExtensions.cs` (a `WhereVisibleTo`) for a new record type; `AppDbContext.cs` for a new aggregate or save rule.
- `ChangesNamingNoRecord` (in `Modules.Records.Application.Tests/Audit/RequestAuditCoverageTests.Changes.cs`), with why, for a change about no record.
- `SettingsCatalog.cs`, `ConfigurationKeys.cs`; `ApiContracts.cs` and `web/openapi/v1.json` for a route; a migration snapshot.

## Review pack

For a diff that touches a request, a read of records, an audit row, a role or a setting. Check the reason of any new allow-list entry in these tests.

- [ ] **Every request is audited and permissioned**, with a baseline line. `RequestAuditCoverageTests.Every_request_declares_how_it_is_audited`, `CommandAuthorizationCoverageTests.Every_request_in_any_folder_requires_a_known_permission_and_keeps_Super_out`, `RequestPermissionBaselineTests.A_new_request_is_added_to_the_baseline`.
- [ ] **Subjects come from the request alone** (`RequestSubjects`), never a lookup. `AuditBehaviorTests.A_refused_change_names_the_record_it_asked_for_whatever_refused_it`.
- [ ] **Refusals are recorded**: audit stays outermost; a page refusal goes through `PageRefusalAuditRecorder`. `RequestAuditCoverageTests.The_audit_behavior_runs_first`, `AccessAuditFlowTests.A_refused_request_is_recorded_as_denied`.
- [ ] **A locked or ended browser session gets nothing** (roadmap 1.5 PR 3a): `SessionGateBehavior` right after the audit, and the management services' proxies, refuse it (`SessionLockedException`, recorded `Denied`, "Refused (session locked)"); work no browser sent passes; `SessionStateMiddleware` answers a locked session only its allowed list; the lock is decided on the row, never from the cache alone, and an unlock's row is written before access is restored. `SessionGateBehaviorTests`, `SessionIdleLockTests`, `SessionLockTests`. In the React shell (PR 3b) the lock screen covers the whole viewport at the lock (AC-11's concealment, which no server check can do): the page covers itself at the lock time (asking the server first, or by its own arithmetic when the server cannot answer in time), uncovers only when the server says the session is active, does not navigate while covered, and only `POST /api/v1/auth/reauthenticate` unlocks: `web/src/layout/LockScreen.test.tsx`, `web/src/auth/sessionLock.test.ts`, `web/e2e/session-lock.spec.ts`.
- [ ] **Every password set meets the rules, and nothing loosens them** (roadmap 1.5 PR 6a, D13; CJIS IA-5(1)(a)): `RecordsPasswordValidator` stays the only password validator, and a password is set only through `UserManager` (creation, reset, change), never by writing a hash; the minimum is the account's primary agency's, never below 8 nor a member agency's; the demo accounts are exempt only while `Demo:Enabled`; a password this repository has published (`BannedPasswordList.PublishedHere`) is refused, and the demo seeder never leaves one, or a refused configured one, as the demo administrator's working password (the shared demo account keeps its published `Demo@1234` only while it is the exempt, configured one); no message, log or audit row holds the password or the word that matched; the range check sends five hex characters of the SHA-1 (its client logs nothing), and its outage, or an answer that is not the API's, leaves the bundled list. `RecordsPasswordValidatorTests`, `PasswordRulesTests`, `BannedPasswordListTests`, `DemoSeederPasswordTests`; a new default or test password must pass `PasswordLiteralsTests`.
- [ ] **User administration keeps the page's rules over `/api/v1/users`** (classic B1a): the requests decide nothing the user service decides, and add only the reach check first, the demo accounts (no reset, deactivation, deletion or e-mail change while the demo runs) and the refusals of one's own password and authenticator app (classic B1b); a user out of reach is one 404 on every route, whatever the body holds; a refusal is thrown, so its row says refused; the caller is the request's user, never a circuit's; the generated password is in the answer only. `UserAdministrationApiTests` (each case of `UserRoleAssignmentTests` and `UserSignInAdministrationTests` once through the API), `UserAdministrationDemoApiTests`, `UserAdministrationAuditFailureTests`, `UserAdministrationRequestTests`, `ActiveAgencyApiTests.User_administration_follows_the_session_and_a_stale_agency_is_refused_before_anything_runs`.
- [ ] **No administrator chooses another user's password, and a forced change confines the session** (roadmap 1.5 PR 6b-1, D14, D15; CJIS IA-5 e, IA-5(1)(a)(2)): create and reset generate the password (`TemporaryPasswords`), return it once and never write it to a row, log or `ToString`; it works 7 days and its expiry is told only once it is right; a session with a reason reaches only `/account/set-password` and the sign-in pages (`MustChangePasswordMiddleware`, before enrolment), the API refuses its sign-in with no session before any second factor; the user's change proves the current password in the credential scope (counted toward the lockout), clears the reason in the save that sets the password, ends every other session with one row each and keeps the session's `sid`; demo accounts are exempt only while `Demo:Enabled`. `ForcedPasswordChangeTests`, `SetPasswordPageTests`, `MustChangePasswordMiddlewareTests`, `UsersScreen.test.tsx` (shown once, in no cache), `AdminServiceAuditProxyTests.A_created_user_is_named_by_the_row_and_the_generated_password_is_in_no_row`.
- [ ] **A read is not shown without its row** (`AuditBehavior.TryWriteAsync`). `AuditBehaviorTests.A_read_is_refused_when_its_row_cannot_be_written`.
- [ ] **An export names every record it holds, or is refused.** One row names at most `AuditBehavior.MaxSubjects` (50,000), so an export that could hold more refuses rather than cut: list and report exports over the agency's `ExportMaxRows`, the NIBRS file and response downloads past `MaxSubjects` (`NibrsSubmissionSendingSupport.EnsureExportNamesFit`, `NibrsSubmissionExportCapTests.A_download_names_every_record_or_is_refused`), and the list of a NIBRS response's unmatched lines past `MaxListSubjects` (`GetNibrsSubmissionResultsHandler`, 1.15 PR 6a).
- [ ] **Redaction**: an identifier or secret carries `[AuditRedact]`; each text property of a search, list or report carries that or `[AuditKeep]`. `RequestAuditCoverageTests.Identifiers_and_secrets_never_reach_the_audit_trail` and `Every_text_of_a_search_is_masked_or_kept_on_purpose`.
- [ ] **No identifier in clear** in a row, payload, log line or URL; typed reasons are scrubbed (`AuditLogEntryFactory.ScrubTypedTextPayload`). `TypedTextAuditTests.Typed_text_in_a_change_rows_payload_is_masked`. New tests assert absence with `IdentifierLeakAssert`.
- [ ] **Query filters stay on**: no bare `IgnoreQueryFilters()` in a handler; `WhereVisibleTo` on every read of a restrictable read model (domain event handlers are not scanned). `RecordVisibilityCoverageTests.No_handler_lifts_every_query_filter_with_a_bare_IgnoreQueryFilters_unless_listed`, `RecordVisibilityCoverageTests.Every_read_of_a_restrictable_read_model_applies_WhereVisibleTo_unless_listed`.
- [ ] **Tenant and agency isolation**: another agency's id finds nothing; `/api` takes the tenant from the signed-in session only, its agency checked against the account's agencies on every request, and nothing the client sends chooses it (classic B0). `ParentIdQueryGuardTests`, `ApiTenancyTests.ApiRequests_GetThePrincipalOnlyTenant_EverythingElseTheBlazorOne`, `SessionAgencyOnEveryRequestTests.Every_signed_in_request_has_its_agency_resolved_and_checked`, `ActiveAgencyApiTests.Nothing_a_client_sends_chooses_the_agency`, `A_stored_agency_the_account_may_no_longer_work_in_is_put_back_once_and_never_acted_in` and `The_pages_and_images_outside_the_api_follow_the_session_too`, and the classic header on the same value (`ActiveAgencyContextTests.A_circuit_works_in_the_agency_its_session_works_in_not_the_accounts_own`); a new reader of the `agency` claim, the feature, the header or the stored choice must join `ActiveAgencySourceTests` with why.
- [ ] **`ReadToDecide` values decide and are never shown.** `RecordVisibilityCoverageTests.Every_named_lift_of_the_Visibility_filter_is_listed_with_its_reason` lists the lifts. `ReadToDecideCoverageTests.Every_read_to_decide_is_reduced_to_decision_values_where_it_is_made_unless_listed` holds each read to decision values where it is made (no named type, no row handed on), and `Every_file_that_reads_to_decide_is_listed_with_what_its_values_decide` lists every use, direct or through `ReleaseDecideReads` and `ReleaseProtections`: a scan of shape, not flow, so read where a new or changed use's values go and the reason of its entry.
- [ ] **Restrictions are stamped inside the save's transaction** (`Shared.Infrastructure/Persistence/AppDbContext.cs:719-744`); `SystemAccess.Begin` wraps system work only. No save skips the pipeline: EF Core's `acceptAllChangesOnSuccess` overloads are refused, and the ordinary saves still write the change and outbox rows and dispatch (`SaveOverloadTests.An_overload_that_takes_acceptAllChangesOnSuccess_is_refused_and_writes_nothing`, `SaveOverloadTests.The_ordinary_saves_still_write_the_change_and_outbox_rows_and_dispatch_the_event`). A failed stamp commits nothing: `RestrictionStampFailureTests.A_change_that_would_restrict_a_record_is_not_saved_when_its_stamp_fails`. A race: `PostgresRestrictionStampRaceTests.Two_saves_restricting_one_record_at_once_each_keep_their_category_on_postgres` (PostgreSQL only).
- [ ] **Scope is enforced on commands**: `ITargetsRecords`, or one of the two attributes with why. `RecordScopeCoverageTests.Every_request_whose_permission_takes_a_narrower_scope_enforces_it`.
- [ ] **The server decides, not the page**: endpoints and pages add no rules and take no context. `AuditApiTests.ARoleWithoutAuditRead_Is403_OnEveryRoute_AndSignedOut401`, `UiDataAccessArchitectureTests.No_other_source_file_names_a_database`.
- [ ] **The chain holds**: every audit row is MACed and sealed, and every column is in the canonical form, so a changed or removed row is found. `AuditIntegrityTests.Every_column_of_an_audit_row_is_covered_by_the_canonical_form`, `AuditIntegrityTests.An_altered_column_is_found_at_its_entry`. A new column on an audit row joins `AuditCanonical`.
- [ ] **The trail protects itself**: only retention deletes rows; audit reads are shown only to `audit.manage`. `AuditRetentionTests.Nothing_but_retention_removes_audit_entries`, `AccessAuditFlowTests.A_read_of_the_audit_log_is_shown_only_to_those_who_manage_the_log`.
- [ ] **Stricter, never looser**: a setting keeps its floor (`SettingDefinition.MinimumFor`); nobody grants what they do not hold. `AuditSettingsTests.A_stored_retention_under_the_floor_reads_as_the_default`, `RoleApiTests.Nobody_grants_a_permission_they_do_not_hold_nor_wider_than_they_hold_it`.
