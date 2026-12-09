# Classic retirement PR B0a: the active agency on the session, for the API and the classic header

**Spec:** [Classic B0: the active agency through the API and the React app](../specs/classic-B0-active-agency.md#decisions), D1 to D15, D19, D22, D23; [Contract](../specs/classic-B0-active-agency.md#contract)
**Base:** `25a55c5` (9 December 2026)
**Risk, model, effort:** tenant resolution, sessions, audit and permissions (`next-steps`: access control, authentication, audit) → Opus 5.5 `xhigh`
**Review:** three rounds (the ship skill's "Rounds and reviewers by risk": `Identity`, audit, a migration); round 1 on a model other than Opus (Sonnet 5.5 `high`), at least one round on Opus 5.5 `xhigh`; the `security-review` skill before the PR is marked ready
**Size:** M to L
**Depends on:** nothing unmerged
**Collides with:** 1.3R PR 5a (`Shared.Infrastructure/Identity/HttpCurrentUserContext.cs`, `Modules.Records.UI/Api/AuthApiEndpoints.cs`: the second to merge rebases); 1.5 PR 3a and the other 1.5 packets (`Shared.Infrastructure/Identity/UserSession.cs`, `Shared.Infrastructure/Identity/SessionStore.cs`, `Modules.Records.UI/Middleware/SessionStateMiddleware.cs`); every other accounts migration (1.5 PR 5, 6b, 8; 1.3R PR 5b, 5c, 8b; 1.20 PR 4: one accounts migration open at a time, the second regenerates its snapshot); any PR that changes `web/openapi/v1.json` or `Modules.Records.UI/Api/ApiContracts.cs`; a PR that changes `web/src/locks/useRecordLock.ts`

Read the area maps first: [audit and access](../area-maps/audit-access.md) (tenancy, the review pack's "Tenant and agency isolation") and [roles and assignments](../area-maps/roles-assignments.md). Read the `http-api-conventions` skill ("Authentication", "Tenant and agency outside a circuit", "Errors") and the runbook's "Migrations" section.

## Scope
- The session row carries the chosen agency (D1 to D3); one resolver answers each request's agency and checks membership every time (D4, D5); `PUT /api/v1/auth/active-agency` and the classic header switch through one service, audited (D6 to D9).
- Permissions and `/auth/me` follow the active agency (D10, D11). The `X-Active-Agency` assertion is enforced (D12); the antiforgery binding is left alone (D13).
- The classic header reads and writes the same value; the script-written cookie goes (D19).
- The React **client**, and the lock release that bypasses it, send the header; the page restarts on `agency-changed`. So no merge order leaves a two-agency account unable to save or release. No selector: that is B0b.
- No handler, query filter or `RecordAccess` code changes: they already ask `ITenantProvider.GetAgencyId()`.

## Read first
- `Shared.Infrastructure/Identity/UserSession.cs:13-53` (`UserSession`, `AgencyId`): the row; `AgencyId` stays the home agency at sign-in (audit attribution).
- `Shared.Infrastructure/Identity/SessionStore.cs:9-22` (`SessionState`), `:85-139` (`FindAsync`, `WithAgenciesAsync`), `:166-181` (`AuthenticatedAsync`): **the model** for the new conditional update; `AgencyIds` does not say whether an agency is active or in the jurisdiction, which D4 needs.
- `Shared.Infrastructure/Identity/SessionValidator.cs:30-62` (`IsOpenAsync`) and `Modules.Records.UI/Middleware/SessionStateMiddleware.cs:20-35` (`InvokeAsync`): where the resolved agency is put on the request.
- `Shared.Infrastructure/Identity/HttpTenantProvider.cs:45-47` (`GetAgencyId`), `Shared.Infrastructure/Identity/HttpCurrentUserContext.cs:31-52` (`HasPermission`, `ScopeOf`, `AgencyOf`); `Modules.Records.UI/Services/BlazorCurrentUserContext.cs:54-78` (`HasPermission`, `HomeAgencyOf`): **the model** for active against home.
- `Modules.Records.UI/Api/RecordsApi.cs:142-171` (`AddPrincipalOnlyTenancy`), `:209-216` (`MapRecordsApi`); `Modules.Records.UI/Api/ApiAntiforgeryFilter.cs:18-40` (`ApiAntiforgeryFilter`): the model for the header filter.
- `Modules.Records.UI/Api/AuthApiEndpoints.cs:32-64` (`SecondFactorExemptPaths`), `:187-219` (`GetCurrentUser`, `DescribeAsync`, `Describe`); `Modules.Records.UI/Api/ApiContracts.cs:57-72` (`CurrentUserResponse`).
- `Shared.Infrastructure/Identity/SignInAuditRecorder.cs:58-90` (`RecordAsync`): the overload that takes an explicit agency; `:158-170` (`Entry`) marks a row refused by its action, and `:194-210` (`WriteAsync`) swallows a failed write unless the row issues a session (D8 needs both changed); `Modules.Records.Application/Abstractions/Audit/AuditValues.cs:115-155` (`AuthenticationActions`).
- `Modules.Records.UI/Services/ActiveAgencyContext.cs:84-101` (`SetActiveAgencyAsync`), `:110-160` (`LoadAsync`), `:187-188` (`PersistSelectionAsync`); `Modules.Records.UI/Services/BlazorTenantProvider.cs:59-65` (`GetAgencyId`); `Modules.Records.UI/Shared/MainLayout.razor:221-251` (`OnActiveAgencyChanged`, `OnLocationChanged`).
- `web/src/api/client.ts:46-109` (`onRequest`, `unwrap`): the replay after an `antiforgery` refusal (D13); `web/src/locks/useRecordLock.ts:495-507` (`releaseOnExit`): a `DELETE` sent with a bare `fetch`, which D12 would refuse without the header (`grep -rn 'fetch(' web/src` for any other); `web/src/auth/sessionEvents.ts:46-84` (`setUser`, `reportProblem`); `web/src/main.tsx:47-59` (`onUserChanged`).

## Files
**Create**
- `Shared.Infrastructure/Identity/ActiveAgency.cs` (new): the resolver (a pure function of the session, the account's agencies now and which of them are active and in its jurisdiction) and the request feature that carries its answer.
- `Shared.Infrastructure/Identity/ActiveAgencySwitcher.cs` (new): D6 to D8, modelled on `Shared.Infrastructure/Identity/SessionValidator.cs` (store and recorder together); reads memberships from the database.
- `Modules.Records.UI/Api/ApiActiveAgencyFilter.cs` (new): D12, modelled on `Modules.Records.UI/Api/ApiAntiforgeryFilter.cs`; ahead of the antiforgery filter; exempts `/auth/*`.
- One accounts migration under `Shared.Infrastructure/Persistence/Migrations/Auth/Postgres` (new).
**Change**
- `Shared.Infrastructure/Identity/UserSession.cs:28` (`AgencyId`): beside it, `ActiveAgencyId`; `Shared.Infrastructure/Persistence/AuthDbContext.cs:164-175` (`UserSessions`): its column.
- `Shared.Infrastructure/Identity/SessionStore.cs:9-22` (`SessionState`), `:124-139` (`WithAgenciesAsync`), `:166-181` (`AuthenticatedAsync`): the state carries `ActiveAgencyId` and what D4 needs; `SetActiveAgencyAsync(sessionId, userId, agencyId)` as one conditional update of an open row of that user, clearing the cached copy.
- `Modules.Records.UI/Middleware/SessionStateMiddleware.cs:22-34` (`InvokeAsync`): resolve, set the feature, D5's reset and its row. `Shared.Infrastructure/Identity/SessionValidator.cs:30-62` (`IsOpenAsync`): hand the middleware the state it already read.
- `Shared.Infrastructure/Identity/HttpTenantProvider.cs:45` (`GetAgencyId`): the feature. `Shared.Infrastructure/Identity/HttpCurrentUserContext.cs:31-49` (`HasPermission`, `ScopeOf`, `AgencyOf`): active and home apart.
- `Modules.Records.UI/Api/AuthApiEndpoints.cs:56-64` (`MapPost`): the `PUT`; `:187-219` (`Describe`): D11. `Modules.Records.UI/Api/ApiContracts.cs:63-72` (`CurrentUserResponse`): the new members and the request record. `Modules.Records.UI/Api/ApiProblems.cs:95-101` (`ConcurrencyCode`): `agency-changed`. `Modules.Records.UI/Api/RecordsApi.cs:142-154` (`AddPrincipalOnlyTenancy`): its remarks; `:209-216` (`MapRecordsApi`): the filter.
- `Modules.Records.Application/Abstractions/Audit/AuditValues.cs:115-155` (`AuthenticationActions`): `ActiveAgencyChanged`, `ActiveAgencyRefused`, `ActiveAgencyReset`; whatever lists the actions for the Logs viewer's filter. `Shared.Infrastructure/Identity/SignInAuditRecorder.cs:158-170` (`Entry`): `ActiveAgencyRefused` among the refused actions; `:194-210` (`WriteAsync`): the switch's rows fail the switch when they cannot be written (503 `audit-unavailable`), as a row that issues a session does.
- `Modules.Records.UI/Services/ActiveAgencyContext.cs:84-101`, `:110-160`, `:187-188` (`SetActiveAgencyAsync`, `LoadAsync`, `PersistSelectionAsync`): D19; `Modules.Records.UI/Services/BlazorTenantProvider.cs:59-65` (`GetAgencyId`); `Modules.Records.UI/Shared/MainLayout.razor:221-251` (`OnActiveAgencyChanged`, `OnLocationChanged`); `Modules.Records.UI/App.razor:17` (`agencySelection.js`).
- `web/openapi/v1.json` and `web/src/api/schema.gen.ts` (regenerated: `npm run gen:api`); `web/src/api/problems.ts:43-47` (`antiforgery`); `web/src/api/client.ts:46-60` (`onRequest`): the header on every request; `web/src/locks/useRecordLock.ts:495-507` (`releaseOnExit`): the same header; `web/src/auth/sessionEvents.ts:46-84` (`setUser`, `reportProblem`) and `web/src/auth/session.ts:11-30` (`sessionQuery`): the agency the page loaded for, and a restart (`onUserChanged`'s path) on `agency-changed` or another agency in `/auth/me`.
- Docs: the `http-api-conventions` skill ("Tenant and agency outside a circuit", "Authentication", the error codes), `ARCHITECTURE.md` (the sessions and "Tenant from the principal" paragraphs), [audit and access](../area-maps/audit-access.md) (the tenancy rows and their ranges), `.claude/skills/agency-structure-and-permissions/references/authority-records-today.md` ("Tenancy"), `Documents/specs/frontend-shell.md` ("Multi-agency users") and `Documents/specs/1.25-http-api-remaining.md` (the follow-up, now built).
**Delete**
- `Modules.Records.UI/wwwroot/js/agencySelection.js`.

## Owner rulings
- B0 before any record page is removed; this specification: `Documents/rulings/process.md`, 9 December, about 18:29 and 18:35 UTC.
- The classic pages are frozen except for security fixes (same file, about 17:30 UTC): D19's edits are that.
- The specification's six [owner questions](../specs/classic-B0-active-agency.md#owner-questions): build to the recommendations unless answered; questions 1, 2 and 5 are this PR's.

## Tests
The cases are the specification's ["How the tests prove no cross-agency read"](../specs/classic-B0-active-agency.md#how-the-tests-prove-no-cross-agency-read), 1 to 13.
- `Modules.Records.UI.Tests/Api/ActiveAgencyApiTests.cs` (new), modelled on `Modules.Records.UI.Tests/Api/AuthApiTests.cs` and `Modules.Records.UI.Tests/Api/ApiAuditTests.cs`, on `Modules.Records.UI.Tests/Api/ApiTestHost.cs:34-35` (`AgencyA`, `AgencyB`) with an account in both: cases 1 to 11. Fixed ids and numbers, no random value an assertion depends on; ids asserted absent with `IdentifierLeakAssert`.
- `Modules.Records.UI.Tests/Api/ApiTenancyTests.cs:22` (`ApiRequests_GetThePrincipalOnlyTenant_EverythingElseTheBlazorOne`): keep; add case 12's "every signed-in request has the resolved agency". An architecture test beside `Modules.Records.UI.Tests/Architecture/UiDataAccessArchitectureTests.cs` for case 12's file list.
- `Infrastructure.IntegrationTests/Identity/UserSessionTests.cs`: the conditional update (ended session, another account's `sid`), the cache cleared; the resolver's table of cases as plain unit tests.
- `Modules.Records.UI.Tests/Services/ActiveAgencyContextTests.cs` (new), modelled on `Modules.Records.UI.Tests/Services/BlazorCurrentUserContextTests.cs`: case 13.
- `web/src/api/client.test.ts`, `web/src/auth/sessionEvents.test.ts`, and the lock hook's tests (the release on `pagehide` carries the header): the header on every request; `agency-changed` not replayed; the replay after `antiforgery` keeps the page's agency. `Modules.Records.UI.Tests/Api/OpenApiSnapshotTests.cs` with the new snapshot.
- Run the PostgreSQL tests (`scripts/test-postgres.sh`): the migration builds the schema.

## Migration
One, accounts set: `auth.UserSessions.ActiveAgencyId uuid null`. Additive and nullable (the previous image runs against it); no backfill. Not a `DateTime`. No records migration.

## Split
**Taken.** B0a1 is #652 (the server and the client header, everything but D19); B0a2 is what remains of this packet, and
deletes it. Proposed, if the conductor wants smaller reviews: **B0a1** the server and the client header (everything but D19), Opus 5.5 `xhigh`; **B0a2** the classic header on the session value (D19), Opus 5.5 `xhigh`, S. B0a1 alone already changes behaviour: the `PUT` exists (no screen calls it yet), a jurisdiction administrator's API requests act in their first membership (D15), a two-agency account's unsafe requests need the header, and a page restarts on `agency-changed`. Until B0a2 the classic header still follows its own cookie, as today, so the two interfaces can disagree exactly as they do now, no worse. The two may merge apart; classic A1 waits for both and for B0b.

## Open for the owner
- Questions 1 (per session or per tab), 2 (start in the home agency) and 5 (rows in both agencies). Question 1 changes the design if answered the other way: it is answered, or taken as recommended under the owner's standing rule, before this PR starts. 2 and 5 are built as recommended unless answered first.
