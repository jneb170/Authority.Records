# Classic B0: the active agency through the API and the React app

**Status:** specification, 9 December 2026, written at `25a55c5`. B0a built: the server and the client header in #652
(B0a1), the classic header (D19) in #660 (B0a2), the pages' permissions in no agency (D10) in #663. B0b (the React
selector, the notice, the not-found sentence and the `?agency=` prompt: D14, D16 to D18, D20, D21) in #665.
**Plan row:** `Documents/classic-retirement-plan.md`, "Proposed PR sequence", B0; its Attack notes, finding 1.
**Owner ruling:** B0 is built before any record page is removed; it blocks classic A1 and A2
(`Documents/rulings/process.md`, 9 December, about 18:29 UTC).
**Packets:** classic-B0a (server; built, deleted with B0a2), classic-B0b (React shell; built, deleted with #665).
**Owner rulings since the specification:** `Documents/rulings/classic-retirement.md`.

## The problem

A user who belongs to several agencies can work in an agency other than their primary one only on the classic
pages. The classic header's selector sets a per-circuit value that `BlazorTenantProvider` reads; a request under
`/api` takes the agency from the cookie's `agency` claim, which is always the primary agency. So the React app
reads and writes in the primary agency whatever the classic header says, and every classic page removed takes that
record type away from such a user in every other agency.

## What exists (checked at `25a55c5`)

- **Membership.** An account's primary ("home") agency is `ApplicationUser.AgencyId`; further agencies are rows of
  `AuthDbContext.UserAgencies`. A change of an account's roles or agencies rotates its security stamp
  (`UserManagementService.cs:474`), which ends its sessions within a minute.
- **Roles.** Identity roles are held by the account, not per agency; each agency has its own version of a role's
  permissions (`IAgencyRolePermissions.IsGranted(agencyId, userId, …)`). 1.3R PR 5a (`IUserAgencyRoles`) makes the
  roles per agency; it is not built. A jurisdiction-level permission follows the home agency
  (`RolePermissions.IsGrantedInJurisdiction`).
- **Classic.** `ActiveAgencyContext` (one per circuit) loads the account's active agencies, takes the initial choice
  from the cookie `authority-records-active-agency`, **which page script writes** (`wwwroot/js/agencySelection.js`),
  and checks it against the memberships. A switch writes no audit row. The selector is disabled while a create or
  modify page holds a "selection lock". `BlazorTenantProvider.GetAgencyId` answers the context's agency once it has
  loaded, and the `agency` claim before that, which is what a request with no layout gets (the two PDF Razor
  Pages, the mugshot endpoints).
- **API.** `HttpTenantProvider.GetAgencyId` is the `agency` claim. `HttpCurrentUserContext` passes that claim as
  both the agency worked in and the home agency. `GET /api/v1/auth/me` reports it as `agencyId`.
- **Sessions (1.5).** The cookie carries only a session id (`sid`). `UserSession` is the server's row for it;
  `SessionStateMiddleware` checks it on every signed-in request, and `SessionState.AgencyIds` is the account's
  agencies now (cached up to 10 seconds; a change through the store clears this process's copy at once). The
  antiforgery token is bound to the user and the `sid` (`SessionAntiforgeryData`, D22).
- **Scoping.** Every agency filter has one source: `ITenantProvider.GetAgencyId()`. `AppDbContext.CurrentAgencyId`
  (the global query filters, `ApplyGlobalFilters`), the `RecordAccess` snapshot, `AuthorizationBehavior`, the lock
  rules and the audit attribution all ask it. Incidents, arrests, citations and cases belong to one agency; names,
  locations and identified property and vehicles are shared by the jurisdiction.
- **Audit (1.4 D19).** Access rows take the actor's active agency. Sign-in, sign-out and session-end rows go to the
  session's `AgencyId`, the primary agency at sign-in.
- **No agency.** A Super user has no `agency` or `jurisdiction` claim. A jurisdiction administrator (Admin with no
  home agency) has an `agency` claim of `Guid.Empty` and may have memberships; classic gives them the first by name,
  the API none.
- **React.** `web/src/auth/sessionEvents.ts` already restarts the page when another user signs in
  (`onUserChanged`: clear the cache, load `/app/`; since #675 with no "Leave site?" and the page hidden
  first, `startAfreshForAnotherUser` in `web/src/auth/session.ts`), and broadcasts sign-in and sign-out to other tabs.
  `web/src/api/client.ts` adds the antiforgery header and, after an `antiforgery` refusal, fetches a new token and
  **replays the request once** for the same user. The header shows the agency's name from the settings query.

## Decisions

| # | Decision | Why |
|---|---|---|
| D1 | **The session row carries the choice**: `UserSession.ActiveAgencyId` (nullable; null means "not chosen"). The cookie still carries only the `sid` | A claim is rebuilt from the primary agency at every security-stamp check, and a re-issued cookie would leave other copies and open circuits behind. A request header cannot be sent by a download link, a PDF page, an image or a classic page, leaves no event to audit, and breaks the rule that the tenant comes from the credential, never the request (`http-api-conventions`). 1.5 left this door open ("Out of scope") |
| D2 | **One active agency per signed-in session**, shared by every tab and by both interfaces. Two sign-ins (two browsers) may be in different agencies | The classic header and the React header then cannot disagree, and a link from one to the other needs to carry nothing. Owner question 1 |
| D3 | **A new session starts in the home agency**; the choice is not remembered across sign-ins | Predictable at the start of a shift; the header says where you are. Owner question 2 |
| D4 | **Resolved on every request, and checked against membership every time.** After `SessionStateMiddleware` finds the session open, one resolver answers the request's agency from the agencies the account belongs to **now** that are active and in its jurisdiction (the "usable" ones): the row's `ActiveAgencyId` if usable; otherwise the home agency if usable; otherwise the first usable membership by name; otherwise none (`Guid.Empty`, which matches no agency-owned record). The answer is put on the request (`HttpContext.Features`); `HttpTenantProvider.GetAgencyId` reads it. A principal with no `agency` claim (a Super user), an anonymous request and background work get no answer, and the provider throws for them, as today | The stored value is the server's own, and it is still not trusted past the moment the membership ends. Nothing a client sends takes part. A deactivated home agency is not fallen back into (classic already skips it) |
| D5 | A stored choice that fails D4's check is **reset to null by the middleware** in one conditional update (the open row, still holding that stale value); only the request whose update changed the row writes the audit row (`ActiveAgencyReset`), in the agency D4 then answers, or with the session's sign-in attribution when there is none. The reset does not wait for the audit row: it must happen even when the row cannot be written | The session never acts in an agency the account has left, the trail says why the agency changed, and several requests arriving together write one row, as `SessionStore.EndAsync` does for a session's end |
| D6 | **The switch is `PUT /api/v1/auth/active-agency`** with `{ "agencyId" }`: signed in, second factor satisfied, antiforgery token. One service, `ActiveAgencySwitcher` (`Shared.Infrastructure/Identity`), used by the endpoint and by the classic header: it reads the account's agencies from the database (not the cache), requires the target to be one of them, active and in the jurisdiction, updates the open session's row for that user in one conditional statement, clears the store's copy, and writes the audit rows. It answers the `CurrentUserResponse` for the new agency | It is a session operation, like sign-in and sign-out, which `AuthApiEndpoints` also handles without MediatR; the rules live in the one service, not the endpoint |
| D7 | **A refused switch is a 404 `not-found`**, with the same body for an agency the account does not belong to, an inactive one, another jurisdiction's and an id that names nothing | No oracle for which agencies exist |
| D8 | **Every switch is audited, or it does not happen** (`Authentication` rows with the `sid`). On success, action `ActiveAgencyChanged`: one row in the agency left and one in the agency entered, each naming the other. The rows are written **before** the session row is updated; if they cannot be written nothing changes and the answer is 503 `audit-unavailable`, as a sign-in that cannot be recorded issues no session. A refusal writes one row of its own action, `ActiveAgencyRefused` (outcome `Denied`), in the agency the session is in, with the id asked for. Choosing the agency already active writes nothing | Each agency's administrator sees the arrival or departure in their own trail (1.4 D19: a row never leaves its agency), and no request acts in another agency with nothing to say why. `SignInAuditRecorder` marks a row refused by its action and swallows a failed write unless told the row issues a session, so both need a change. Owner question 5 |
| D9 | **Access rows need no change**: they take `ITenantProvider.GetAgencyId()`, which is now the active agency for the API too. Sign-in, sign-out and session-end rows stay with the session's `AgencyId` (the home agency at sign-in), as 1.4 wrote; the switch rows say where the session was in between | D19 holds as written |
| D10 | **Permissions follow the active agency.** `HttpCurrentUserContext` passes the active agency and the home agency separately, as `BlazorCurrentUserContext` does: an agency permission is the active agency's version of the user's roles; a jurisdiction-level one follows the home agency. `/auth/me`'s permissions, roles and switched-off modules are the active agency's | A sergeant in one agency is not a sergeant in the other (`permission-model.md`). When 1.3R PR 5a lands, `RolesOf(activeAgency, …)` slots in here |
| D11 | **`GET /auth/me`**: `agencyId` is the active agency (its documentation already says "in which agency"); new `agencyName`, `homeAgencyId`, and `agencies` (`id`, `name`, `code`, `isHome`: the agencies the session may switch to, the active one included; empty for a Super user) | The shell needs the list and the name without a second request |
| D12 | **A page states the agency it was loaded for, and the server refuses a request that disagrees.** The React app sends `X-Active-Agency: <id>` on every `/api/v1` request: through the client, and on the requests that bypass it (the lock release when a tab closes, `useRecordLock.ts`). It is an assertion, never a choice: when present and different from D4's answer, the request is refused before anything runs with 409 `agency-changed`. On an unsafe method (POST, PUT, PATCH, DELETE) it is **required** when the account belongs to more than one agency (400 `bad-request` without it). The `/auth/*` routes are exempt, so sign-out and the switch itself always work | A form left open in one tab while another tab switched would otherwise save into the new agency without the screen saying so. A header can only cause a refusal, so a forged one gains nothing |
| D13 | **The antiforgery token is not bound to the agency.** It stays bound to the user and the session and survives a switch | D12 already refuses a stale page, with a code the client never replays. Binding the token would add no protection, would throw away every tab's token at each switch, and would put the refusal on the one code the client answers by fetching a new token and sending the request again (`client.ts`, `unwrap`): safe only because D12 stands behind it. The stale-page guard must not be a refusal the client is built to retry |
| D14 | **A switch does not touch record locks.** A lock belongs to a user and a record; it is neither released nor moved. The tab that switches cannot be editing (D16). A lock held by another tab cannot be renewed or saved under while the session is elsewhere (D12 refuses both), so it lapses on its own timer unless the user switches back first | Releasing on switch would silently drop another tab's work; refusing the switch while any lock is held would let a lock on another device block it. Owner question 3 |
| D15 | **Super users are unchanged; a jurisdiction administrator gains what classic already gives.** A Super user has no agencies, sees no selector, and a switch answers D7's 404; no path lets one enter an agency. A jurisdiction administrator (no home agency) starts in their first usable membership by name: through the API that is new (today the API gives them `Guid.Empty`, so no agency-owned record), and it is intended, the same agency the classic header gives them today. `homeAgencyId` is null for them | `CommandAuthorizationCoverageTests` keeps Super out of every request; B0 adds no way in. The administrator's memberships are an administrator's grant, and the API now honours it as classic does |
| D16 | **React shell.** One agency: the header shows its name, as now. More than one: the header's agency block is a select labelled "Agency". It is disabled, with the reason beside it, while this tab is editing under a record lock or has unsaved changes, or shows something only once (D17). Choosing asks for confirmation, sends D6, then clears the query cache, tells the other tabs (`agency-changed` on the session channel) and loads `/app/` afresh, as `onUserChanged` does (both `/app/start` since 3.11 PR 11: the user's starting screen) | A full load drops every query, form value, setting, time zone, hotkey binding and permission of the agency left. `/app/`, not the current address: the record on screen belongs to the agency left |
| D17 | **Other tabs, and a tab that learns late.** A tab that hears the broadcast, gets 409 `agency-changed`, or reads an `/auth/me` naming another agency than it loaded for: if it is not editing, it restarts as D16. If it is editing, it shows a blocking notice: the session is now in agency B, this record belongs to A, nothing here can be saved until the session is back in A; with "Switch back to A" (D6, then it carries on) and "Discard and continue in B". "Editing" is a record lock held by this tab or a form with typed input: every such form registers through one guard hook, including the forms that have no unsaved-changes prompt today (B0b lists them). A page that shows what cannot be read again (a temporary password, at the end of agency setup or on the Users page; 1.5 PR 9) asks nothing and starts afresh once it is left, and the agency selector is disabled while it shows. Until B0b, B0a's client restarts in every case | Nothing is lost without the user choosing, and nothing is written in the wrong agency |
| D18 | **Nothing agency-specific is kept in browser storage.** The theme, density and "what's new" keys stay per browser. The query cache is cleared whole on a switch, so no query key needs the agency | No draft or cached record can cross agencies |
| D19 | **Classic header, until C2.** `ActiveAgencyContext` takes its initial agency from D4's resolver, not the script-written cookie; a switch in the classic header goes through `ActiveAgencySwitcher`; the cookie and `agencySelection.js` are deleted. At each in-circuit navigation the layout compares its agency with the session's and, when they differ and no page holds the selection lock, reloads the page from the server. `BlazorTenantProvider`, for a request with an `HttpContext` and no loaded context, uses D4's answer instead of the `agency` claim | Both interfaces read one value, a client-written cookie stops being a tenancy input, and the PDFs and mugshots follow the chosen agency. This is security work on frozen pages, allowed by the freeze |
| D20 | **Deep links carry no agency by default.** A record of another of the user's agencies is a 404, as for anyone (the API cannot tell "missing" from "not yours"). For a user with more than one agency the not-found screen adds, always: "You are working in B. If this record belongs to another of your agencies, switch agency and open the link again" | Said on every not-found, the sentence reveals nothing |
| D21 | **A link may carry `?agency=<id>`.** When it names one of the user's agencies other than the active one, the shell asks "This link is for A. You are working in B. Switch to A?" and switches only on a click (D6), then loads the link's address. Any other value is ignored without a message. No GET ever changes the session's agency | A crafted link cannot move a user silently. Links the app hands out for use elsewhere (copy link, a notification) add the parameter; B0 adds it wherever such a link exists today. Owner question 4 |
| D22 | **Session timers and account rules are unchanged**: the strictest value among every agency the account belongs to, and the primary agency's account rules (1.5 D8) | A switch must not loosen a timer |
| D23 | **No new setting.** Whether an account may work in an agency is its membership, which an administrator already controls | Nothing here differs between agencies or states |

## Contract

```
PUT /api/v1/auth/active-agency      { "agencyId": "<guid>" }
  200  CurrentUserResponse (for the new agency)
  400  antiforgery | validation     401  unauthenticated     403  mfa-required
  404  not-found                    (not a member, inactive, another jurisdiction, unknown: one body)
  503  audit-unavailable            the switch could not be recorded; nothing changed

Any /api/v1 request outside /auth/*
  X-Active-Agency: <guid>           optional on GET and HEAD; required on unsafe methods for an account in
                                    more than one agency
  409  agency-changed               the header names another agency than the session's; nothing ran
  400  bad-request                  required and absent
```

`agency-changed` joins `ApiProblems` and the client's `ProblemCodes`. No endpoint gains an `agencyId` parameter.

## Migration

One PostgreSQL migration for the accounts context: `auth.UserSessions.ActiveAgencyId uuid null`. Additive and
nullable, so the previous image runs against it; no backfill (null is the home agency). Nothing for the records
context. Follow the runbook's "Migrations" section.

## How the tests prove no cross-agency read

The fixture, on the real host (`Modules.Records.UI.Tests/Api`, `ApiTestHost`): an account that belongs to agencies A
(home) and B, with records of each agency-owned type in both; agency C in the same jurisdiction, which the account
does not belong to; an agency of another jurisdiction; an inactive agency the account belongs to.

1. **Before a switch** the account reads and writes in A; a record id of B is 404 on every agency-owned route
   family (incidents, arrests, citations, cases, their exports, the two PDF pages, a mugshot).
2. **After a switch to B** the same lists show only B's records, A's ids are 404, and a created record has
   `AgencyId` B and B's number format. Shared records (a name) are still found. The two PDF pages and the mugshot
   endpoint answer B's records and 404 A's: the requests outside `/api` follow the session too (D19).
3. **A refused switch** (C, the other jurisdiction's, the inactive one, a random id) is 404 with one body, leaves
   the row as it was, and writes one `ActiveAgencyRefused` row whose outcome is `Denied`; the next read is still in
   the agency before.
4. **Nothing a client sends chooses.** `X-Active-Agency: B` on a session in A is 409 and nothing ran (no record,
   no `Succeeded` row); the next request without the header is still in A. An `agencyId` in a query string or a
   body is ignored. The classic cookie naming B is ignored.
5. **The header rule.** An unsafe request without the header from the two-agency account is 400; from a
   one-agency account it runs (the existing suite stays green unchanged).
6. **Membership is checked on every request.** With the row's `ActiveAgencyId` set to an agency the account has
   left (written straight to the database), the next request acts in the home agency, the row is reset, and one
   `ActiveAgencyReset` row exists; no request acts in the agency left. Several requests sent together still leave
   exactly one row. The resolver's table of cases includes a deactivated home agency (the first usable membership,
   never the inactive one) and an account with no usable agency.
7. **Sessions are separate.** A second session of the same account stays in A when the first switches to B. An
   ended session cannot be switched; a `sid` of another account's session cannot be (the conditional update).
8. **The switch's own gates**: no antiforgery token 400, no second factor 403, signed out 401.
9. **Audit.** A switch writes one row in each agency; access rows after it carry B; A's audit search does not
   return B's rows. With the audit writer failing, the switch answers 503, the session row is unchanged and the
   next request is still in A.
10. **Permissions.** With a permission removed from a role in B and kept in A, `/auth/me` in B lacks it and the
    request is 403 in B and 200 in A. A jurisdiction-level permission is the same in both.
11. **No agency.** A Super user has an empty `agencies`, and a switch is 404; a jurisdiction administrator with
    memberships starts in the first by name.
12. **One source.** An architecture test lists the only files that may read the `agency` claim, the feature, the
    header or `ActiveAgencyId`. `ApiTenancyTests` gains: every signed-in request, under `/api` or not, has the
    resolved agency on it. `ParentIdQueryGuardTests` and the `AgencyIsolation` tests keep proving that the filters
    follow the provider.
13. **Classic.** `ActiveAgencyContext` loads from the session, switches through the switcher (audit rows written),
    and reloads when the session's agency differs at a navigation.
14. **React (Vitest).** The client sends the header on every request, and so does the lock release on `pagehide`;
    `agency-changed` is never replayed and restarts the page; after an `antiforgery` refusal the replay still carries the page's agency; the selector is
    absent for one agency and disabled while editing; the broadcast and the editing notice; the not-found sentence;
    the `?agency=` prompt never switches without a click and ignores an id that is not the user's. axe on the
    selector and the notice. Playwright only if the demo seed already has an account in two agencies (owner
    question 6).

## Residual risks

- **A classic tab left on one page** keeps acting in the agency its own header shows until its next navigation,
  while the session may have moved (D19). The screen and the action agree, every row it writes names that agency,
  and membership is still enforced (a membership change ends the session). It ends with the classic pages.
- **More than one application process.** Another process may hold a session's row for up to 10 seconds
  (`SessionStore.CacheLifetime`). In that window the React client's header disagrees with the stale process, which
  refuses (409) rather than act in the old agency. Production is one process today; a second needs the switch to
  bypass or invalidate that cache.
- **A download link that sends no header** (a plain anchor to an export) answers in the session's agency. An id of
  the agency left is 404; a list export would be the new agency's list. The React downloads go through
  `web/src/api/download.ts` (the client, so they carry the header); B0b checks no plain anchor to `/api/v1` and no
  request that bypasses the client without the header remains.
- **Until the account's membership change reaches the session** (the stamp check, up to a minute) D4 still checks
  membership, from the store's copy, at most 10 seconds old. The same copy holds an agency's active flag, and
  deactivating an agency rotates no stamp: a session may go on working in a just-deactivated agency for up to 10
  seconds, and an agency deactivated and reactivated within that window can reset a stored choice that is valid again
  (the session goes home, with its `ActiveAgencyReset` row). The switch itself reads the database, never the copy.
- **Roles are the account's, not the agency's, until 1.3R PR 5a.** Identity roles are held by the account in every
  agency it belongs to, and D10 takes each agency's own version of them: an account that is Admin (or Supervisor) in
  its home agency is Admin in every other agency it is a member of, with that agency's Admin permissions
  (`admin.users`, `admin.roles`, `admin.config`, the configuration import). The classic header already gave this;
  B0a makes it reachable through the API too. A membership is an administrator's grant, so grant one only where the
  account's roles should hold; `IUserAgencyRoles.RolesOf(activeAgency, …)` (1.3R PR 5a) ends it.

## Order and size

| PR | Content | Size | Model, effort | Review |
|---|---|---|---|---|
| B0a | The column and migration, the resolver, the providers, the switcher and its endpoint, the header rule, `/auth/me`, the audit rows, the classic header on the same value; the React client and the lock release send the header and restart on `agency-changed` (so no interval exists in which a two-agency account's writes are refused) | M to L | Opus 5.5 `xhigh` (tenant resolution, sessions, audit) | three rounds, and the `security-review` skill |
| B0b | The selector, the confirmation, the broadcast, the editing notice, the not-found sentence, the `?agency=` prompt; the shell's "chosen in the classic interface" note goes | M | Opus 5.5 `xhigh` (it decides when a write is abandoned and how the acting agency is shown) | three rounds, and the `security-review` skill |

B0a is independent of 1.3R PR 5a; both change `HttpCurrentUserContext`, so the second to merge rebases. Classic A1
and A2 start after B0b. C2 later deletes `BlazorTenantProvider` and `ActiveAgencyContext`.

## Owner questions

1. **One agency per signed-in session, or one per browser tab?** *Recommended:* per session (D2). A tab-level
   choice needs the agency in every request, which no download, PDF or classic page can send, and leaves no single
   switch to audit. A user who must watch two agencies at once can sign in twice (two browsers).
2. **Does a new sign-in start in the home agency, or in the agency last used?** *Recommended:* the home agency
   (D3). Remembering it is one more stored value and a surprise on a shared workstation.
3. **An edit left open in another tab when the session switches.** Refuse its saves until the user switches back
   (D14, D17), or refuse the switch while the user holds any record lock? *Recommended:* the first. The second is
   simpler to explain, but a lock left on another device then blocks the switch until it lapses.
4. **The `?agency=` prompt on a link (D21).** Build it in B0b, or only the sentence on the not-found screen (D20)?
   *Recommended:* build it; it is small and it is the only way a shared link can say which agency it is for.
5. **Where the switch is recorded.** One row in each of the two agencies (D8), or only in the agency entered?
   *Recommended:* both, so the administrator of the agency left sees the departure in their own trail.
6. **A demo account in two agencies**, so the Playwright suite and the public demo show the selector?
   *Recommended:* no. The host tests and Vitest cover it, and the public demo's visitors keep one agency. If the
   owner wants it shown, it is a `DemoSeeder` change of its own (Opus 5.5 `high`).
