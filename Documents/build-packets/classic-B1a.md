# classic B1a: user administration through MediatR and `/api/v1/users`

**Spec:** none; the plan [Group B: ports](../classic-retirement-plan.md#group-b-ports-each-removes-its-page-ordered-by-queued-packets-unblocked), row B1, split here (see "Split"); owner ruling on the order: [1.5 rulings](../rulings/1.5.md)
**Base:** `73d9091` (12 December 2026)
**Risk, model, effort:** who may create, change, reset or delete whose account (agency boundary #118, D27 own roles, D37 grants and account takeover), sign-in reset and lockout release, passwords; `next-steps` access and authentication → Opus 5.5 `xhigh`
**Review:** up to three rounds (Identity, access and the HTTP API are on the `xhigh` list); round 1 Sonnet 5.5 `high`, at least one Opus 5.5 `xhigh`; `security-review` in self-review
**Size:** L
**Depends on:** 1.5 PR 6b-1 (`1.5-pr6b.md`), by the owner's ruling, so that no `/api/v1` route ever takes a password an administrator chose: create and reset generate it and show it once. If 6b-1 is not on `master`, do not start. Classic B0 is built.
**Collides with:** `Modules.Records.UI/Services/UserManagementService.cs` and `IUserManagementService.cs` (1.5 PR 6b-1 and 8, 1.3R PR 8a, 1.3 PR 7b: all re-aimed at what this PR builds); `Modules.Records.UI/Api/UserApiEndpoints.cs` (1.3 PR 7a: its `GET /users` is the same route); `RecordsApi.cs`, `web/openapi/v1.json`, `RequestRolesBaseline.tsv` (every API PR); `UserRoleWriteCoverageTests.cs`

## Scope
- **No request fronts user administration today.** The classic page calls `IUserManagementService`, which holds every rule (agency boundary, D27, D37, Super-only users, account takeover, the Warn-mode audit row) and reads its caller from `AuthenticationStateProvider`, which exists only in a Blazor circuit. An endpoint may carry no rule of its own (`http-api-conventions`, "Permissions: reuse, never re-implement"), so this PR builds the requests and the routes; the page is untouched and keeps working through the service.
- **Requests** in `Modules.Records.Application/Users/Commands` and `/Queries` (the Admin audit rule asks for exactly one of the two in the namespace), each `[RequiresPermission(Permissions.AdminUsers)]` and `[Audited(AuditKind.Admin)]`: list the users the caller manages; one user; the options (roles that can be given, agencies the caller may grant); create; update (name, email, active, primary agency, agencies, roles: as the page's one Save does); reset password; unlock; reset the authenticator app; delete. A request names its user as audit subject (`IAuditSubjectSource`, `AuditSubjects.User`), a password or temporary password carries `[AuditRedact]` and is in no response log.
- **Rules stay where they are**: the handlers call a port, `IUserAccountAdministration` (`Modules.Records.Application/Abstractions/`), implemented in `Modules.Records.UI/Services/` over `IUserManagementService`, so the page and the API share one copy and this PR is behaviour parity, not a rule move. Moving `UserRoleAssignmentRule` into `SetUserRolesCommand` stays 1.3 PR 7b's. The service gets its caller through one resolver that answers the circuit's state in a circuit and `ICurrentUserContext.BrowserUser` on `/api` (no circuit there); its stored-roles read (D37: not the session's remembered roles) is kept.
- **Routes** `/api/v1/users` (`UserApiEndpoints.cs`, beside `display-names`): `GET /`, `GET /{id}`, `GET /options`, `POST /`, `PUT /{id}`, `POST /{id}/password-reset`, `POST /{id}/unlock`, `POST /{id}/mfa-reset`, `DELETE /{id}`. The answer to create and password-reset carries the generated password once, with `Cache-Control: no-store`. A failed `IdentityResult` becomes a problem by its code: `OutsideAgency`, `RoleNotHeld`, `OwnRoles`, `ManagedBySuperOnly`, `AccountTakeover`, `DemoAccount` 403 `forbidden`; `AuditUnavailable` as the pipeline's `audit-unavailable` problem (`ApiProblems.AuditUnavailableCode`); a missing or other-agency user 404; Identity's own (duplicate email, weak password) 400 `validation` on `email` or the password field. The response never says whether an out-of-agency user exists.
- **Unblocks** (what each needs from B1a): 1.3 PR 7b changes the update request's roles into `SetUserRolesCommand` and adds the last-administrator rule; 7a's `GetAgencyUsersQuery` takes another route (below); 1.3R PR 8a and 1.5 PR 8 add fields to the list and update requests; 1.5 PR 7b's re-authentication attribute goes on these requests, not on a page.

## Read first
- `Modules.Records.UI/Services/UserManagementService.cs:78-156` (`GetManageableUsersAsync`, `GetCallerAgencyIdsAsync`, `RoleGrantRefusalAsync`): the agency boundary; `:112-124` is the caller read to replace.
- `Modules.Records.UI/Services/UserManagementService.cs:191-328` (`GetCallerStoredRolesAsync`, `AccountTakeoverRefusalAsync`, `SuperOnlyRefusalAsync`, `AuditRestrictedAccessGivenAsync`): D37, takeover, the row written before the change, refused when it cannot be written.
- `Modules.Records.UI/Services/UserManagementService.cs:330-498` (`CreateAsync`, `UpdateAsync`), `:500-610` (`ResetPasswordAsync`, `UnlockAsync`, `ResetMfaAsync`, `DeleteAsync`, `CanManageUserAsync`): the writes; read them after 6b-1 changed them.
- `Modules.Records.UI/Pages/Admin/Users.razor:262-281` (`OnInitializedAsync`) and `:347-393` (`SaveUserAsync`): what the screen loads and the field rules (names, email, primary agency, at least one role, password on create). The Super branch (`GetCallerAgencyIdsAsync` null) is reached only through `Modules.Records.UI/Pages/Super/JurisdictionAdmins.razor` (B13): Super holds no `admin.users`.
- `Modules.Records.UI/Services/Audit/AdminServiceAuditProxy.cs:220-265` (`Describe`): how a service call is recorded today; a call inside a request is covered by the request's row (D4).
- `Modules.Records.Application/Roles/UserRoleAssignmentRule.cs:26-159` (`Refusal`, `RestrictedAccessGiven`, `RefusesAccountTakeover`): codes and texts, kept.
- `Modules.Records.Application/Roles/Commands/SetAgencyRoleGrants/SetAgencyRoleGrantsCommand.cs:15-30` (`SetAgencyRoleGrantsCommand`): the model for a request; `Modules.Records.UI/Api/RoleApiEndpoints.cs:15-73` (`MapRoleApi`): the model for the routes, their descriptions and the body records.
- `Modules.Records.Application/Users/Queries/GetUserDisplayNames/` and `Modules.Records.UI/Api/UserApiEndpoints.cs:10-26` (`MapUserApi`): where the new files and routes join; `Modules.Records.UI/Api/RecordsApi.cs:242-244` (`MapUserApi`) is already mapped.
- `Modules.Records.Application.Tests/Audit/RequestAuditCoverageTests.cs:206-214` (`Administration_is_a_query_or_a_command`) and `Modules.Records.UI.Tests/Account/UserRoleWriteCoverageTests.cs:17-27` (`Allowed`): the two guards the new files meet.

## Files
**Create**
- `Modules.Records.Application/Users/Commands/*` and `Users/Queries/*` (new), one folder per request, request, validator and handler together; `Modules.Records.Application/Abstractions/IUserAccountAdministration.cs` (new): the port and its result types (a refusal is a code and a text, never an Identity type, which `Application` does not reference).
- `Modules.Records.UI/Services/UserAccountAdministration.cs` (new): the port over `IUserManagementService`, registered beside it in `Modules.Records.UI/Program.cs:182` (`AddAuditedAdminService`).
**Change**
- `Modules.Records.UI/Api/UserApiEndpoints.cs:10-26` (`MapUserApi`): the nine routes; its "managing users is not in the API" summary.
- `Modules.Records.UI/Services/UserManagementService.cs:112-124` (`GetCallerAgencyIdsAsync`) and `:580-582` (`GetCallerIdAsync`): the one caller resolver; the constructor's `AuthenticationStateProvider` goes behind it, and `UserSignInAdministrationTests`, `UserRoleAssignmentTests` keep their `FixedAuthState` through it.
- `Modules.Records.UI.Tests/Account/UserRoleWriteCoverageTests.cs:17-27` (`Allowed`): only if a file that adds roles is added (it should not be).
- `Modules.Records.Application.Tests/Authorization/RequestRolesBaseline.tsv`, `web/openapi/v1.json` (regenerate, never merge by hand), the `http-api-conventions` skill's "Areas so far", `ARCHITECTURE.md`'s accounts section.

## Owner rulings
- 1.5 PR 6b-1 before the Users port, so no API route takes a chosen password: [1.5 rulings](../rulings/1.5.md), question 2.
- Classic pages are frozen (security and data-loss fixes only): [process rulings](../rulings/process.md); a jurisdiction administrator with no agency active is not refused ([classic retirement rulings](../rulings/classic-retirement.md), 11 December, 13:56 UTC): check the new routes with that account (an Admin with no home agency).
- Roles stay per account until 1.3R PR 5a ([classic retirement rulings](../rulings/classic-retirement.md), 9 December, 22:17 UTC): the update request writes them as the page does.

## Tests
- `Modules.Records.UI.Tests/Api/UserAdministrationApiTests.cs` (new), modelled on `Modules.Records.UI.Tests/Api/RoleApiTests.cs`: 401, 403 without `admin.users`, antiforgery, 400, 404 for another agency's user and for a missing one alike; every case of `UserRoleAssignmentTests` and `UserSignInAdministrationTests` once through the API (own roles, D37 per agency, unknown role, Super-only user, takeover with the Warn row first, unlock, authenticator reset ends sessions); the generated password is in the answer once, never in the audit row, the list or a later read.
- `Modules.Records.UI.Tests/Api/ActiveAgencyApiTests.cs`: a user of two agencies acts only in the session's agency; a stale `X-Active-Agency` is refused (409) before anything runs; an Admin with no home agency.
- `Modules.Records.Application.Tests`: the validators; `RequestAuditCoverageTests` and `RequestRolesBaseline.tsv` pass with the new requests; `Modules.Records.UI.Tests/Api/OpenApiSnapshotTests.cs`.
- Keep `UserRoleAssignmentTests`, `UserSignInAdministrationTests`, `AdminServiceAuditProxyTests` green unchanged: the page still uses the service.

## Migration
None.

## Split
This is the first half of the plan's B1 (L, "access, passwords, 2FA"): the server half here, the screen and the removal in [classic-B1b](classic-B1b.md). One PR would mix a security-critical server change (a new way in to every account rule) with a UI port and a page removal, and the screen cannot be built without these routes. B1a changes no screen and removes no page, so it can be reviewed alone against `UserRoleAssignmentTests`.

## Open for the owner
- **Route clash with 1.3 PR 7a.** Its `GET /users` (agency users with unit, for pickers and the access review) is the route this PR needs for the manageable list. Recommendation: B1a keeps `GET /users`; PR 7a's read moves to `GET /users/directory`, and its packet is rewritten before it starts.
- **Demo accounts.** The service refuses only a demo account's own password change. With an API an administrator could also reset, deactivate or delete the shared demo sign-in account or a visitor's. Recommendation: refuse those on the demo accounts (`IsDemoAccountAsync`, code `DemoAccount`), tested.
- **1.5 PR 6b-1 not yet built.** If the owner wants B1a first, it ports the typed password into the API (the ruling forbids it). Recommendation: keep the ruling's order.
