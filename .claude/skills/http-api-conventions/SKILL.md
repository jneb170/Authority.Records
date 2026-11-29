---
name: http-api-conventions
description: How the Authority.Records HTTP API (/api/v1, roadmap 1.25) is built - authentication with the web app's cookie and second factor, antiforgery on unsafe methods, the permission checks it reuses from the MediatR requests (and where an endpoint must not add its own), tenant and agency taken from the signed-in principal outside a Blazor circuit, problem-details errors and their codes, the validation error shape, record locks over HTTP, paging, versioning, the OpenAPI document and the TypeScript types generated from its committed snapshot, and how an endpoint is tested against the real host. Use whenever a task adds, changes, removes or reviews an endpoint under Modules.Records.UI/Api, a request or response contract in ApiContracts.cs, an error code in ApiProblems, the OpenAPI document, or a test in Modules.Records.UI.Tests/Api; when a MediatR request is about to be exposed over HTTP; or when someone asks how a client, field app, CAD interface or the planned React front end talks to the server.
---

# HTTP API conventions

The API is a versioned route group, `/api/v1`, inside the Blazor UI host
(`Modules.Records.UI`), not the `Api` project (a skeleton that is not deployed). It exists
for the planned React front end (decision D0, `Documents/frontend-stack-decision.md`), a
field client, CAD and outside systems. Its one rule: **an endpoint sends the same MediatR
request the page sends, and decides nothing itself.** Everything below follows from that.

Wiring is in `Modules.Records.UI/Api/RecordsApi.cs`: `AddRecordsApi` (services, called in
`Program.cs`), `UseRecordsApiErrors` (pipeline, before authentication) and `MapRecordsApi`
(routes). Each record area has its own `*ApiEndpoints.cs` with a `Map*Api` extension that
`MapRecordsApi` calls.

## Adding an endpoint: the checklist

1. Find the MediatR request the page sends (through the UI service in
   `Modules.Records.UI/Services/`). If the page has none, the request is missing from the
   application layer: add it there, with its `[RequiresPermission]`, `[Audited]` and
   validator, and have the page use it too. Never write a handler, a query or a rule in
   the endpoint.
2. Map the route in the area's `*ApiEndpoints.cs` group, with `.WithSummary(...)` and,
   where a client needs more, `.WithDescription(...)`. Add the group to `MapRecordsApi`.
3. Bind query strings to a `sealed record` of nullable parameters with
   `[AsParameters]`, defaults applied in the endpoint (`IncidentListParameters`,
   `NameListParameters`, `LocationListParameters`). Bind a body to a request record in
   `ApiContracts.cs` only when the MediatR type cannot serve as it is (see "Contracts").
4. Return the application DTO (`IncidentDto`, `NameDto`, `LocationDto`), so the API and
   the UI read the same thing. The one change is what the pages also hide: a name's SSN
   is masked (see "Errors").
5. Add tests in `Modules.Records.UI.Tests/Api/` against the real host (see "Testing").
6. Update `ARCHITECTURE.md` ("HTTP API"), the 1.25 status line in
   `Documents/rms-feature-roadmap.md`, and this skill if a convention changed.

## Authentication

- **Same accounts, same cookie.** `POST /api/v1/auth/sign-in`, then
  `/sign-in/mfa` when the account has an authenticator (`AuthApiEndpoints.cs`). The
  session is the web app's Identity cookie, HttpOnly, SameSite=Lax, Secure over HTTPS
  (`RecordsApi.ConfigureCookieForApi`). No token is handed to browser script.
- **No path skips the second factor.** An account that must enrol is refused without a
  session (403 `mfa-required`); `Middleware/MfaEnforcementMiddleware.cs` refuses any other
  API request from a session without one, except the routes in
  `AuthApiEndpoints.SecondFactorExemptPaths`.
- **Signed in by default.** `MapRecordsApi` puts `.RequireAuthorization()` on the whole
  group. Only the sign-in routes (`antiforgery`, `options`, `sign-in`, `sign-in/mfa`, `sign-out`) are
  `.AllowAnonymous()`; a new anonymous route needs a reason that holds up in a CJIS review.
- **Never a redirect.** Under `/api` the cookie answers 401 or 403 instead of sending the
  sign-in page (`ConfigureCookieForApi`), and `ApiErrorMiddleware` gives the body.
- **Rate limits.** Sign-in steps use the `api-sign-in` policy, one fixed window per
  client address (`ApiOptions.SignIn`, environment `Api__SignIn__*`).
- **CSRF.** Because a browser sends the cookie on any request, every unsafe method
  (POST, PUT, PATCH, DELETE) needs the antiforgery request token from
  `GET /api/v1/auth/antiforgery` in the `RequestVerificationToken` header
  (`ApiAntiforgeryFilter.cs`, on the whole group). The token is bound to the user: fetch
  it again after signing in or out.
- **Identifiers never travel in a URL.** Proxy access logs, browser history and Referer
  headers keep URLs. A query on an SSN, licence or FBI number takes it in a POST body and
  needs the token too (`POST /api/v1/names/matches`); that is why `GET /names` has no
  licence-number filter although the Names page does (`NameListParameters`), and the body of
  `POST /names/search` has (`NameSearchRequest`, 1.25 PR 12a). A POST body may take more than
  its GET, never less.
- **Typed search text never travels in a URL either** (1.25 PR 15). A box a person types into can
  hold anything, a name or the start of an SSN typed without separators among them. So a list or
  search that takes free text about a person or a place has a POST form that takes the same
  parameters record as its JSON body (the names body adds the licence, above), answers the same,
  and needs the token: `POST
  /incidents/search`, `/arrests/search`, `/names/search`, `/locations/search`. A client sends
  typed text there; the GET stays for links and filters that carry none (an empty incident
  search, a status, a date). Free text about no one, such as the charge catalog's `q`, stays a
  GET. A new list or search with such a filter gets both forms from the start. The body's
  property names are camelCase (`q`, `pageSize`, `suspectContains`), while the OpenAPI
  document spells the GET's query parameters as the record does (`Q`, `PageSize`); the
  server reads either case, and the generated types follow the document. The incident
  search's `excludeVoidedAndArchived` leaves out voided and archived incidents, which no
  arrest or citation may be linked to: a picker that links one sends it. It ranks an exact record, incident, CFS or
  local number first, then numbers that start with the term, then every other match, each
  newest first, so the number a person was given is on the first page; `totalCount` says
  how many matched, for a picker to ask for a narrower term. A new search over record
  numbers ranks the same way.
- **Not built yet:** per-agency client credentials for systems (CAD, other agencies).
  When they come, the tenant comes from the credential, never from the request.

## Permissions: reuse, never re-implement

- Every MediatR request carries `[RequiresPermission(...)]`, enforced by
  `Modules.Records.Application/Common/Behaviors/AuthorizationBehavior.cs` before the
  handler runs. Its `UnauthorizedAccessException` becomes 403 `forbidden`; when the
  refused permission belongs to a module the agency switched off (or one whose module
  depends on a switched-off one), it throws `ModuleSwitchedOffException` instead, which
  becomes 403 `module-switched-off` naming the module (`module`, `moduleName`, and
  `dependsOn`, `dependsOnName` when that is the cause). `/auth/me`'s `switchedOffModules`
  lists the same, so a screen says "Arrests is switched off for this agency", not that the
  user's role lacks it. A module limited to units the user is not in is not switched off:
  that stays `forbidden`. The endpoint
  adds no role or permission check of its own, and no `[Authorize(Roles = ...)]`: a
  second check drifts from the first the day an agency edits its roles.
- **A switched-off module, or one limited to units** (1.3, #284), takes its permissions away
  from everyone it does not cover. Its pages answer as not found, with "{Module} is switched
  off for this agency" (the rule book). Its API routes answer 403 `module-switched-off` when
  the agency switched the module off (above), and 403 `forbidden` when it is limited to units
  the user is not in (`ModuleApiTests`, `OrganizationApiTests`). A handler that checks a further
  permission itself refuses through `PermissionRefusal.For`, so it says the same. Its records leave every other list and related-record
  view, and a count of them is `null` (withheld), never 0 ("Withheld counts" in the sprint
  rules). A client reads which modules are off from `GET /api/v1/auth/me`
  (`switchedOffModules`) and what the user holds from its permissions, and hides what it
  cannot use.
- Agencies edit what their roles hold (roadmap 1.3R), so a role may write a record but
  not read it. After a write, read the record back with `ApiRecordWrites.ReadBackAsync`
  and answer success without the body (201 with `CreatedRecordResponse`, or 204) rather
  than a 403 for a change that was made.
- Visibility rules belong in the query, so the API cannot widen them. Where a request
  type has a flag that would (the charge search's `IncludeOtherStates`,
  `IncludeInactive`), the endpoint fixes it to the page's value and does not expose it
  (`LookupApiEndpoints.cs`).
- Validation is the validators' (`ValidationBehavior.cs`); the demo create quota is
  `DemoRateLimitBehavior.cs` (requests marked `IRateLimitedCommand`); locks and
  lifecycle are the aggregates'. The API inherits all of them by sending the request.
- Audit is the pipeline's too (roadmap 1.4): `AuditBehavior` records every request the
  endpoint sends, with `Source` `Api`, the client's address and the session, refusals
  included, from the request's `[Audited]`. The endpoint writes no audit of its own. A
  read whose row cannot be written is refused with 503 `audit-unavailable`.
- Before exposing a command, check every text it takes, nested inputs included, against
  its column width: a page's input `maxlength` bounded it, a client is not behind one,
  and a longer value is a 500 on SQL Server and PostgreSQL (SQLite does not enforce
  widths, so the tests would not see it). Add the validator's `MaximumLength` at or
  below the width (1.25 PR 6 did arrests and citations; `RecordTextWidthValidationTests`).
  Share the rules of an input two commands take (`NameSnapshotInputValidator`, the
  `Citation*InputValidator`s) instead of copying them.

## Tenant and agency outside a circuit

- For a request under `/api`, `ITenantProvider` and `ICurrentUserContext` resolve to the
  claims-only `HttpTenantProvider` and `HttpCurrentUserContext`
  (`Shared.Infrastructure/Identity/`): the agency and jurisdiction claims of the signed-in
  principal, nothing else. The choice is made per request scope in
  `RecordsApi.AddPrincipalOnlyTenancy`; pages and the Blazor circuit keep
  `BlazorTenantProvider` and `BlazorCurrentUserContext`.
- Nothing in a header, the query string or the body can choose the agency or the
  jurisdiction. Do not add an `agencyId` parameter. A multi-agency user acts in their
  primary agency through the API.
- The EF Core query filters do the scoping. Incidents, arrests and citations belong to
  one agency; names, locations and identifiable property items are shared by the
  jurisdiction's agencies (issue #118), and a property item that cannot be told apart is its
  entering agency's only (1.10, D6). A record outside the caller's scope does not exist for the query, so it is a
  404, never a 403: the API cannot tell "missing" from "not yours" and must not try.
  When a list query would answer an empty list for a parent the caller cannot see, read
  the parent first and answer 404 (`IncidentApiEndpoints.ListNarrativesAsync`).

## Errors: problem details with a code

Every error is an RFC 9457 problem details body (`application/problem+json`) with a
stable `code` and the `traceId`, never a stack trace or exception type.
`ApiErrorMiddleware.cs` catches what the pipeline throws and maps it with
`ApiProblems.ForException`; a status that arrives without a body (a challenge, an
unknown route, a failed bind) gets one from `ApiProblems.ForStatus`. The full table is
in the remarks on `ApiProblems`:

| Status | Code | From |
|---|---|---|
| 400 | `validation` | FluentValidation, with `errors` keyed by the validator's property names (`Details.Description`, `LastOrBusinessName`), exactly as the UI receives them |
| 400 | `bad-request`, `antiforgery` | A body that is not valid JSON or does not bind; a missing or bad token |
| 401 | `unauthenticated` | Not signed in |
| 403 | `forbidden`, `module-switched-off`, `mfa-required` | `AuthorizationBehavior` (and a lock takeover the agency's `LockTakeoverRoles` does not allow); the request's module is switched off for the agency (403, not 404: the route and records exist, and the refusal is the agency's configuration, which its users may know); a session without a second factor |
| 404 | `not-found` | `ApiProblems.NotFound("incident")` (scope "agency"), `NotFound("name", "jurisdiction")` for the shared indices, or a handler's "Name record not found.", whose first word (or "Property item", "Protection order") gives the record and the scope |
| 404 | `nibrs.texas.unavailable` | The Texas DPS NIBRS segments (`/incidents/{id}/nibrs/texas/...`) for an agency whose state has no addendum (`TexasNibrsAvailability.UnavailableCode`, roadmap 1.2): they do not exist for it |
| 409 | the domain's `record.lock*` code | A lock refusal, with `lockedBy` and `canTakeOver` when another user holds it, and `takenOver` when the caller's own lock was taken over |
| 409 | `record.lock.takeover.conflict` | A lock takeover that lost a race with another takeover or a save |
| 409 | `concurrency` | `DbUpdateConcurrencyException` |
| 409 | `configuration-changed` | A configuration import whose agency changed after its preview (`ImportAgencyConfigurationCommand.ConfigurationChangedCode`) |
| 409 | `name.possible-duplicate`, `name.duplicate-blocked` | The name duplicate check (issue #128), with `matches`, `blocked`, `reasonRequired`, `reasonMissing` |
| 409 | `property.possible-duplicate` | The property item duplicate check (1.10, D9), with `matches`, `reasonRequired`, `reasonMissing` |
| 413 | `too-large` | A body over the route's `RequestSizeLimit`, which Kestrel applies (the configuration import's 1 MB); the test server does not, so test the endpoint's metadata |
| 422 | `incident.link.voided`, `incident.link.archived` | A link to or from a voided or archived incident (`IncidentLinkRefusedException`, 1.25 PR 8), with `incidentId` and `incidentRecordNumber` |
| 422 | the domain's code, or `refused` | Any other `DomainException`; an `InvalidOperationException` a handler wrote for the user. A citation not ready to issue is `citation.issue.incomplete` with the `problems` that block it |
| 429 | `demo-limit`, `rate-limited` | The demo quota; the sign-in limit |
| 500 | `server-error` | Anything else, logged with the trace id |
| 503 | `audit-unavailable` | A read (view, search, list, print, export, audit read) refused because its access audit row could not be written (roadmap 1.4); the client may retry |

Rules for new errors:

- Prefer throwing the right exception in the application or domain layer over
  catching in the endpoint. A new exception type that clients must act on gets a case in
  `ApiProblems.ForException` and a row in its remarks, so every endpoint answers it the
  same way (`PossibleDuplicateNameException` is the example).
- An `InvalidOperationException` message reaches the client only when it was thrown in a
  `Modules.Records.*` assembly (`ApiProblems.IsOurs`): framework messages can name
  internals. Never put an SSN, licence number or other identifier in an exception
  message; the problem body carries the message. Candidate lists carry evidence that a
  value matches, never the value (`NameMatchCandidateDto`).
- A stored SSN never leaves the server in full (issue #121): every `NameDto` a name
  endpoint returns carries it masked (`***-**-1234`, `SsnMask`), as the pages show it, and
  a save that sends the masked value back keeps the stored number
  (`NameApiEndpoints.SaveAsync`). That is the API's half of what the page's `SsnField`
  does, not a business rule: the number itself is still checked by the validator. A role
  that may save names but not read them cannot use the mask (its read is refused, so
  nothing is kept and the mask fails the SSN rule); it sends the number, or leaves it out,
  which clears it. A new endpoint that returns names masks them the same way.
- Every API response is `Cache-Control: no-store` (`ApiErrorMiddleware`): responses carry
  criminal justice information.

## Record locks over HTTP

Editing follows the page: `POST /{id}/lock`, then `PUT /{id}` (renew with
`POST /{id}/lock/renew` while the edit takes longer than the agency's lock timeout), then
`DELETE /{id}/lock`. `ApiRecordWrites.SendAsync` sends a lock command (or a delete, or a
takeover) and answers 204; `ApiRecordWrites.ChangeAsync` sends a save or a transition and
reads the record back; both turn a lock refusal into the 409 that
`ApiRecordWrites.LockConflictAsync` builds. Each area passes a `LockedRecord` that says what
to call the record, its id and how to read its lock. A record in
Draft (names and locations always are) may be saved without the lock when nobody holds
it, as on the page (`DefaultAuthorizationPolicy.EnsureCanModify`); the API does not
tighten or loosen that.

- **The lock-refusal 409** names the holder (`lockedBy`) when someone else holds a live
  lock: their id, and their name as `GET /api/v1/users/display-names` gives it (a name
  only, never the e-mail address, and null for a holder outside the caller's jurisdiction
  or without a name; `takenOver` names the user who took a lock the same way). With it
  comes `canTakeOver`: whether this caller may take over this record's lock now, by every
  check the takeover makes (`CanTakeOverRecordLockQuery`: the take-over command's
  permission, the agency's `LockTakeoverRoles`, the holder's agency for a shared record, a
  narrative the caller may change, and the record's own rules, such as a closed record
  that nobody can lock). It runs the take-over handlers' own checks
  (`LockTakeover.EnsureAllowedAsync`, `EnsureCanTakeOverLock`), so the advice and the
  takeover never disagree (1.25 PR 6); the pages' takeover button asks the same query. A
  client shows the button from it and copies none of the rules.
- **`records.read` shows who holds a lock** (agreed with the Permissions track after #314's
  review). A takeover needs it beside the record's write permission, checked first in
  `LockTakeover.EnsureAllowedAsync`, so the advice and the command agree for every role an
  agency builds: a role without it is offered no takeover and is refused one (403). The
  holder and the taker are named only for a caller with it, through
  `GetUserDisplayNamesQuery`, the request behind `GET /users/display-names`; for anyone else
  `displayName` is null (and a narrative, read under `records.read`, names no holder at
  all). Every default role holds it, and D34 will make every record write permission
  require it. No data migration: it is a tighter use of an existing permission.
- **Takeover** (issue #127) is `POST /{id}/lock/take-over` with `{ "reason": "...",
  "expectedHolderUserId": "..." }` (`TakeOverRequest`), sending the type's
  `TakeOver*LockCommand`. A role the agency's setting leaves out is a 403; a missing reason
  a 400; a free lock or the caller's own a 422 (`record.lock.takeover.free`, `.own`);
  losing a race to another takeover or save a 409 (`record.lock.takeover.conflict`), and
  so is a takeover whose `expectedHolderUserId` (the holder the client showed; optional)
  no longer holds the lock (1.25 PR 7), so a takeover never takes a lock from a user the
  screen did not name. The Blazor button sends the holder its page shows.
- **Reading the lock** is `GET /{id}/lock` (`RecordLockResponse`, 1.25 PR 7): `isLocked`,
  `lockedBy`, `canTakeOver` and `takenOver`, from the same code as the lock refusal
  (`ApiRecordWrites.LockStatusAsync`), without taking, renewing or writing anything (the
  version does not move). A screen offers a takeover, or explains a lost lock, as it
  opens, instead of waiting for a refusal. A record the caller cannot see is a 404.
- **The former holder** meets a lock-loss refusal (`record.lock.ownership`,
  `record.lock.required`, `record.lock.release.denied`) on their next save, renew or
  release; the 409 then carries `takenOver` (who, `takenAt` in UTC, the reason they gave)
  from `GetLockTakeoverNoticeQuery`, which answers only the user the lock was taken from,
  until they lock the record again by acquiring it or taking it over in turn. Their
  attempt to lock it again (`record.locked`) and the lock read carry `takenOver` too,
  but only while the user who took it still holds it: once that user lets it go, an old
  takeover explains nothing.

## A name's profile (1.25 PR 12a)

- **Routes per kind of detail**, under the name: `aliases`, `dates-of-birth` (other dates of
  birth), `identifiers`, `scars-marks-tattoos`, `addresses`, `emails`, `employers`. `POST
  /names/{id}/{kind}` adds, `PUT /names/{id}/{kind}/{itemId}` corrects (replacing every field),
  `DELETE /names/{id}/{kind}/{itemId}` removes. An add or correction answers `{ itemId, profile }`
  (`profile` null for a role that may change names but not read them). An alias, date, identifier,
  e-mail or open-ended address the name already has is not added again: its id comes back.
- **`GET /names/{id}/profile`** reads every kind and the dated description; `PUT
  /names/{id}/descriptors` records the description as of a date (`entryId` null when nothing
  changed).
- **Errors:** an item id not on the name, or removed, is a 404 (the domain's
  `name.profile.notfound`); a location in the body that is not there is a 422 (the name the route
  names is there); another user's lock is the lock conflict. The name has no lifecycle to check:
  a name is always a draft, so its details need no lock unless someone else holds one, as for the
  name's own save.
- **No identifier in a URL:** identifiers are changed by item id, with the value in the body. A
  Social Security Number is refused as an identifier (400 for an SSN-shaped value, 422 for an SSN
  type): it goes in the name's own SSN field. A state identification number is checked for
  duplicates as a create is (409 `name.possible-duplicate`, then `reviewedMatchNameIds`).
- **Linked records need their read permission:** a newly chosen address location needs
  `location.read`, and an employer's business `name.read` (refused as not found); one already on
  the detail stays.
- **Proposed updates:** `GET /names/{id}/proposed-updates` (the SSN masked, as every name answer
  masks the name's own), `POST /name-proposed-updates/{proposalId}/resolve` with `{ applied }`.
  Applying one is the client's: it saves the details through `PUT /names/{id}` under the lock, then
  marks it applied (refused without the lock). A proposed SSN is applied by sending its masked value
  as `socialSecurityNumber` with `socialSecurityNumberProposalId`; the server copies the number.
- **What the page fixes:** no detail is recorded from a source report (the profile panel records
  none).

## Photos and the licence scan (1.25 PR 12b)

- **Photos** have the same routes on a name and an arrest: `GET /{names|arrests}/{id}/mugshots`,
  `POST` the same path (an upload), `POST .../{mugshotId}/primary`, `DELETE .../{mugshotId}`.
  Each photo's `publicUrl` serves the image (`MugshotEndpoints`, the same cookie).
- **An upload is `multipart/form-data`**: one `file`, `makePrimary`, `capturedAt` (an instant with
  its offset). The endpoint refuses a body over `MugshotImages.MaxBytes` (5 MB, the validator's
  limit) before reading it: 413 `too-large`, and Kestrel's `RequestSizeLimit` stops a larger body
  sooner. The antiforgery token goes in the header, as for JSON, and a missing one is the same
  400 `antiforgery`: the route turns off the framework's own check for a form-bound endpoint
  (`DisableAntiforgery`), which answered first with a plain bad request, and leaves the check to
  the group's `ApiAntiforgeryFilter`. A file that is not a JPEG, PNG or WebP image by its bytes is
  a 400 on `Content` (the validator, so the page is held to it too); one declared as another of
  the three (a PNG saved as .jpg) is taken and stored as the type its bytes are.
- **Photos change under the record's own rules** (`MugshotOwnerRules`): first its write
  permission, `name.write` or `arrest.write` (403 for any id; the commands' own is only
  `records.write`, and the page's gallery changes photos only in edit mode, which needs the
  record's). Then its edit rules: a name's while nobody else edits it and not once retired
  (`name.merged`), an arrest's freely as a draft, under the editor's lock once open, never once
  closed (it cannot be locked, so 409 `record.lock.required`). A primary or removal's audit row
  names the photo and its record.
- **The licence scan** is `POST /names/licence-scan` with `{ payload }` (`name.write`): the
  scanner's text never travels in a URL or reaches the audit trail. A scan that cannot be read
  answers `success: false` with an `error`. Names and the address come back in ordinary case, as
  the page fills them in (the card prints capitals), with the card's codes as the agency's
  picklist items. `POST /names/{id}/licence-address` adds the card's address (a location found or
  created, `locationCreated`), so it also needs `location.read` and `location.write`, asked before
  anything is looked up. The handler cases a line in capitals (a line in mixed case is someone's
  typing, kept) and holds the state and country to the agency's picklists.

## The name index's tools (1.25 PR 12c)

- **Merging** (`name.merge`): `POST /names/merge-preview` with two record numbers (both
  required, 400; 404 when either is not a name in the jurisdiction), `POST /names/merge` with the
  survivor, the retired name, `fieldsFromRetired`, a `reason` and the `duplicateCandidateId` it
  resolves, and `POST /name-merges/{mergeId}/unmerge` with a `reason`. A merge moves every
  agency's records in the jurisdiction; a lock another user holds on one of them is the 409. A
  merge or possible duplicate in the route that is not there is a 404; a name or candidate in the
  body, or a name of the merge since deleted, a 422.
- **A name's merges** (`GET /names/{id}/merges`, `name.read`) and **its links**
  (`GET /names/{id}/links`, `name.merge` and `name.read`: your agency's records that point at
  it) read the name first, so an unknown one is a 404, not an empty list. The merges carry no
  count of what a merge moved: it spans every agency's records.
- **`POST /names/relink`** moves one of your agency's records (`recordType` as the links give it)
  from one name to another, with a `reason`. It needs `name.read` (403 for any record; the page
  offers it on the name's page) and is refused from a retired name (`name.merged`). Another
  agency's record, or one not there, is a 422 `name.link.not-found`. Its audit row is filed under
  the name moved from, and names the other name and the record.
- **The duplicate queue**: `GET /names/duplicates?status=&page=&pageSize=` (Open by default; also
  Dismissed, Closed, Merged; 25 a page, at most 100; a page or size out of range is a 400)
  answers the queue page's `NameDuplicatePageDto`, with when the scan last ran, and its audit
  row names both names of each pair. `POST /names/duplicates/{candidateId}/dismiss` and
  `/reopen` (audited under the pair), and `POST /names/duplicates/scan`, whose `FullScan` is the
  page's `false` (decision 3).

## Persons on an incident (1.25 slice F)

- **The routes** are the incident page's persons section (`ReportPersonService`):
  `GET /incidents/{id}/persons` (`ReportPersonsDto`: the people by role with the report's copy of
  each, and the people of the incident's linked arrests and citations), `POST` the same path with
  `{ nameId, roleId }` (201 with the entry's id, or 200 with `linkedToExisting` for the same name
  in the same role; no date of involvement, which the page never sends, so the age follows the
  report's own date), `PUT .../{involvementId}` (the whole row: role, statement taken,
  estimated age, description at the time; a role change answers the new entry's id),
  `POST .../{involvementId}/refresh` and `DELETE .../{involvementId}`.
- **No lock** in the commands: the report's links are records of their own. The page offers them
  only while the user edits the incident, so over HTTP a person may change while another user
  edits it, as the incident's property may; the review freeze still holds an approved or pending
  report. The report's status rules are the commands': a voided or archived incident takes no
  change, and a closed one keeps its copies (no refresh).
- **The routes name the incident**, read first: one not there, or deleted (it has no persons
  section), is a 404, and so is an entry that is not a person on it. A name or role the body
  names that is not there is a 422 (`ForReferencedRecord`).
- **`name.read`** for what comes from or copies the name record: a link without it is refused as
  the name not being there (as an arrest's new name is), and a refresh with a 403. The list gives
  such a reader the report's own copy of each person but no record number of the index (`null`),
  no comparison with the record, and only the linked arrests and citations that have a copy of
  their person, as an arrest's own answer does.

## Arrests: what a screen sends and reads (1.25 PR 8)

- **Without `name.read`** an arrest (read, list, save answer) names the person in its own words:
  `suspectName` is its record of them (`atTimeOfName`), and no record number of the name index is
  given (`nameRecordNumber`, the snapshot's `sourceNameRecordNumber`), as `primaryIncidentRecordNumber`
  is withheld without `incident.read`. The list's suspect filter and sort use that name too.
  `nameId` stays: the saves need it, and it opens nothing without `name.read`.
- **A create is one save:** `POST /arrests` takes `arrestTypeId` and `chargeIds` with the
  rest. The type is one of the agency's active arrest types; each charge is one the charge
  picker would offer for the arrest's date (the agency's own catalog, active, its state's,
  and in effect that day). Both are checked before the arrest number is taken, so a refused
  type or charge creates nothing and leaves no gap in the numbers.
- **Date only:** a save's `arrestedAtTimeUnknown: true` keeps a date-only arrest date-only
  when its date is corrected, as the create's does; `false` records the time as known. Left
  out, the save behaves as before the field existed: a time changed in the save (or sent with
  an ambiguous-time choice) is known, and an unchanged time keeps the arrest's flag. A client
  correcting the date of a date-only arrest sends `true`.
- **"Copy current Name"** is `refreshAtTimeOfName: true` on the save, which copies the
  arrestee afresh from the linked name; with `atTimeOfName` as well it is a 400.
- **Incident links:** an arrest is not linked to or unlinked from a voided incident (422
  `incident.link.voided`) or an archived one (422 `incident.link.archived`): on its create and
  save, and in the link and unlink commands (`IncidentLinkRules`). The codes are the link's own,
  not the record's `record.voided`, and the 422 names the incident (`incidentId`,
  `incidentRecordNumber`), so a screen puts the message on that link. A link it already has
  stays and the rest of the save goes through. Citations follow the same rule on their create,
  save, link and unlink (1.25 slice D's PR).
- **Delete:** only a draft arrest is deleted (422 `arrest.delete.not-draft`, in `Arrest.Delete`),
  as only a draft incident is (`incident.delete.not-draft`): the owner's rule, fixed, not a
  setting. A restore is not restricted. The citations session adds the same rule for a
  citation (`citation.delete.not-draft`, a draft that is not issued) with the citations slice.
- **Times:** an arrest answers `arrestedAt` (the time on the clock), `arrestedAtZone` (its
  label), `arrestedAtTimeZoneId` (the IANA zone it was entered in) and `arrestedAtUtc` (the
  instant, with a Z).
- **The lock's expiry:** `lockExpiresAtUtc` says when a live lock lapses unless renewed, by
  the reader's agency timeout; null when no live lock is held.

## NIBRS (roadmap 1.2 PRs 6a and 6b)

- **Routes under the incident** (`NibrsApiEndpoints`): `GET /incidents/{id}/nibrs`, `PUT .../cargo-theft`,
  `PUT .../clearance` and `POST .../clearance/removal`, `PUT .../texas/family-violence`, `POST`, `PUT`, `DELETE
  .../texas/sexual-assault[/{lineId}]` (the body is the line as the view answers it, so a client puts back what it read),
  `POST .../acceptance` and `POST .../deletion`; and `GET /nibrs/queue`. #181's segments: `POST .../offenses`,
  `.../victims`, `.../offenders` (201 with the id), `PUT` and `DELETE` on `.../{childId}`, `POST .../offenses/from-charges`
  and `POST .../offenders/unknown`.
- **Routes under an arrest or a citation:** `GET`, `PUT /arrests/{id}/nibrs` (the arrestee details as the view answers
  them), `PUT .../links/{incidentId}` (`{ reportAsArrestee }`), `POST .../acceptance` and `POST .../deletion` for the
  Group B report kept under the record; the same under `/citations/{id}/nibrs`.
- **A child the route names** that is not there is a 404 `not-found`: an offense, victim, offender or Segment 9 line not
  on the incident (the domain's `*NotFoundCode`), the empty id (the saves read it as "add"), and an incident not linked
  to the arrest or citation or out of the caller's reach (`NibrsArresteeErrors.LinkNotFoundCode`). The link flag of a
  voided or archived incident is the 422 its links get (`incident.link.voided`, `incident.link.archived`).
- **Names:** linking a victim or an offender to a name, or moving the link, needs name.read; without it the save is the
  422 a name that does not exist gets, and keeping the link copies nothing from the name. An arrest's or citation's
  suggestions hold nothing from the name index for a writer without name.read (the record's own snapshot, no
  ethnicity), on its NIBRS save and on its own save. The rules are the handlers'.
- **Group B acceptance** under `/arrests` or `/citations` needs every record of the apprehension (a 403 before any
  "not reported here"), since the answer would say which record is the primary.
- **List entries:** a null entry in a NIBRS list (offense codes, weapons, relationships, injuries) is a 400.
- **Locks:** the segment answers follow the NIBRS segments' rules (`Incident.EnsureCanEditNibrs`: free on a draft
  nobody holds, the caller's lock after); the clearance takes no lock but is refused while another user holds it
  (`record.locked`); acceptance and deletion write the report's state, not the incident, and take none. Every lock
  refusal is the incident's lock conflict (`IncidentApiEndpoints.Locked`). An arrest's or a citation's NIBRS data follows
  that record's edit rules (`EnsureCanChangeNibrs`), with its own lock conflict (`ArrestApiEndpoints.Locked`,
  `CitationApiEndpoints.Locked`); the incident's lock is not needed for the link flag.
- **What the view gives:** the query's gates, unchanged: an arrestee's details only for a reader who may open its
  arrests and citations, `currentFingerprint` only for a holder of `nibrs.report` who may open every arrestee.
- **The confirmation number** (`reference`) travels in the acceptance's body only: the acceptance answers 204 and echoes
  nothing, the request and command records do not print it, and the audit trail scrubs it as typed text (#369). The
  incident's view returns it as the record keeps it.
- **Enumerations** are strings over HTTP (`NibrsApiEndpoints.AddJsonConverters`), but `NibrsMappingKind`, which reached
  the API earlier as a number.

## Record versions (optimistic concurrency)

The lock keeps two users apart while both hold it; a version catches what it cannot: a
save from a client whose lock lapsed and was taken again, after someone else saved in
between (1.25 PR 5).

- **Every record answer carries `version`** (incidents, arrests, names, locations,
  narratives; citations from slice C): a list item, a read, a create, a save, a
  transition. It is opaque (a GUID today). **A version in an answer is one at which the
  record and the content shown agreed**, so a save sent back with it writes over nothing
  the client has not seen, and a client that finds the version it began with knows the
  record has not moved. Each record read model row stores the
  `LockableAggregateRoot.ContentVersion` its content was copied with (the projection's
  sync copies both together, and the rebuild does for the types it rebuilds) and its
  `ToDto()` carries it;
  `RecordVersionBehavior` settles it against the record's own, read as the answer is made.
  Where they agree, it stands. Where a projection has left the row behind, the item gets a
  version that matches nothing: a save made from its older content is refused 409 instead
  of written over the newer save. An item with no version (a row from before rows stored
  it; property items and vehicles, whose read models do not) gets the record's own. Add a
  new record DTO's shapes (alone, a list, a page) to that behavior; a new record read
  model stores
  `ContentVersion` as a concurrency token (its configuration says why), copies it in
  `From`/`Refresh`, and gets its line in
  `AppDbContext.ContentChangedNotice` and a handler for
  `RecordContentChangedDomainEvent<T>` in its projection.
- **A row follows every version move.** With each save that gives a name, incident,
  arrest, citation, location or narrative a new version, `AppDbContext` writes a
  `RecordContentChangedDomainEvent<T>` to the outbox, and the record's projection writes
  the row again on it (at commit, or on the outbox's delivery when the commit's own did
  not finish). Without it, a save that
  changes only what the record keeps in other tables (an incident's charges) would leave
  the row with the older version, and the next save from a fresh read would be refused.
  It is a notice from the persistence layer, not an aggregate's event: no audit row, not
  in `DomainEvents`. A screen can still meet a 409 from a read taken in the moment before
  a projection ran; word it as "someone saved meanwhile" and read again. Do not treat two
  different versions from two reads as two saves: a row that is behind gets a new
  non-matching version on every read until its projection runs.
- **Every record save takes `expectedVersion`** in its body (not `If-Match`: a list item
  carries its version too, and no header could): the `version` the client read. The
  command checks it once the lock is checked (`EnsureVersion`), and a save over a newer
  one is the 409 `concurrency` (`RecordVersionConflictException`), the answer a conflict
  the database reports gets. Left out it is not checked: optional until every client
  sends it, then required (a final step of 1.25).
- **What moves it.** `AppDbContext` gives a record a new version when it is added or a
  column of its own row changes, except the lock columns, the audit stamps and the
  concurrency tokens (`AuditInterceptor.LockColumns`, `.ConcurrencyColumns`), and the
  columns the record says are saved separately (`IContentVersioned.IsSavedSeparately`: an
  incident's NIBRS administrative segment, cargo theft and exceptional clearance, which the
  NIBRS section saves by its own commands and the incident save never writes). A save
  handler that changes what the record keeps in other tables calls `MarkContentChanged`
  only when it changed something there (an incident's charges; an arrest's incident links,
  charges and snapshot). A bulk `ExecuteUpdate` of a record's content columns sets
  `ContentVersion` itself, on the record and on its read-model row where that row is
  current (it carried the record's version before the update); a row that is behind is
  left alone, or its older content would go out as current
  (`ConvertLegacyDescriptorCodesHandler`); one that writes only
  derived or lock columns does not. Lock steps (acquire, renew, release, take over),
  read-model rebuilds and event replays never move it; `RecordVersionApiTests` proves each.
- **What does not.** Rows a screen saves by their own commands, not with the record (a
  name's profile items, an incident's NIBRS offense, victim and offender segments), do not
  move the record's version, so a screen that saves one mid-edit does not collide with
  itself; they have no version of their own yet. A command that writes the record's own
  columns does move it: a description recorded in a name's profile panel changes the
  name's current descriptors, which the name's save also writes.
- **Blazor pages** keep the version the edit began with (`_editVersion`, set when Modify
  fills the form and after each of the page's own saves and transitions), not the one the
  last reload brought, so a second Save after a 409 is refused again instead of
  overwriting. A page that changes the record itself mid-edit (the name's profile
  descriptors) moves its edit version on only when nothing else had moved it first.

## Record lifecycle, deletes and lookups by number

- **Transitions are `POST /{id}/{transition}`** (`open`, `close`, `archive`, `void`,
  `reopen`, `finalize`, `issue`, `restore`), with a `ReasonRequest` body where the command takes a reason. They
  go through `ApiRecordWrites.ChangeAsync`: 200 with the record read back, 204 for a role
  that may make the change but not read the record. The aggregate decides whether the
  transition is allowed (422 with its code) and whether it needs the lock (409). Where the
  page offers a transition or a delete only while the user edits the record, the command
  refuses it under another user's live lock (`RecordLockRules.EnsureNotBeingEditedByAnother`,
  `record.locked`): incidents' open and close, every arrest transition and delete, a
  name's, location's, narrative's or citation's delete, an arrest's archive (which also needs a final arrest,
  `arrest.archive.not-final`). Do not ask for the caller's own lock
  where the record's state leaves none to take: a closed arrest cannot be locked, so an
  archive that needed the lock became impossible once the closer's lock lapsed (1.25 PR 6).
  A citation stays a draft once issued, so its lock can always be taken: its issue, and a save of an issued
  citation (the charging document the defendant holds), need the caller's own lock in the aggregate
  (`Citation.Issue`, `UpdateDetails`), as a save past Draft does. Another user's lock is
  `record.lock.ownership`, which brings the take-over notice (1.25 slice C).
- **Allowed actions are `GET /{id}/actions`** (1.25 PR 10: incidents and arrests; citations
  and cases come with their slices). Each lifecycle action is `{ allowed, code, reason }`,
  asked of the action's own command:
  - its `[RequiresPermission]` first (`forbidden`), then its handler's own checks, run on a
    handler and database context of their own that are never saved (`ITransitionCheck`,
    `TransitionChecks`). Nothing else of the pipeline runs: there is no change to audit;
  - a refusal carries the code and message the command would answer with (`record.locked`,
    `incident.review.required`, `record.invalid.transition` and the rest);
  - `action.no-change` where the command would go through and change nothing (closing a
    closed record), and `record.deleted` for a deleted record's actions other than restore,
    whose commands answer 404;
  - a void's or reopen's reason, or a return's comments, is not asked for: the answer says
    whether it would go through with one;
  - an incident's also carry the review's `submit`, `withdraw`, `approve` and `return`, asked
    of the review's own commands the same way, for the review waiting now (with none, the
    decisions are refused as the commands refuse an unknown review);
  - the permission comes first, then the command's checks, and `action.no-change` only for
    a command that would go through: a refusal is never hidden behind "nothing to change".

  It is a route of its own, not a field of the record: the record's DTO is also what lists,
  saves and transitions answer, and the actions run a dozen checks. A screen reads it with
  the record and again after each change. It is audited as a view of the record, as its
  readiness, review and lock reads are: it tells where the record stands, and a refusal can
  quote what it lacks. The checks inside write no rows: asking is not an attempt. A deleted
  arrest's actions answer only a caller with `arrest.delete`, who may restore it; to anyone
  else it is a 404, as on its other routes.

  **A new lifecycle command** implements `ITransitionCheck<TCommand>` explicitly: `Handle`
  and the check share one `RunAsync(request, save, ct)` that returns before the save (and
  before anything else that writes, such as an incident's case intake on open) when `save`
  is false. Then add it to its record's actions query.
- **Soft delete is `DELETE /{id}`** (204), restore `POST /{id}/restore`, under the type's
  delete permission. Only a draft incident or citation is deleted, a citation only before it
  is issued (`incident.delete.not-draft`, `citation.delete.not-draft`, in the aggregates). A delete that takes a
  reason (a protection order) takes `{ "reason": "..." }` in the DELETE's body (`ReasonRequest`, `[FromBody]`), never in
  the query string. A deleted incident still reads, with `isDeleted` set, because the
  incident page shows it read-only and its read model keeps it; a deleted arrest, citation, name,
  location, property item or narrative is a 404 on every route but restore (and an arrest's
  `actions`, for a caller who may restore it) until restored. A deleted list is offered only through a paged
  query (`GET /incidents/deleted`).
- **A record with no lock, and items under it** (cases, 1.25 slice D: `CaseApiEndpoints`).
  A case has no edit lock, so its changes are `POST /cases/{caseId}/{step}` answering the
  case read back (200, or 204 for a role that may change cases but not read them). A route
  that creates an item under it (an activity entry, a task, a filing) answers 201 with
  `{ id }` (`CreatedItemResponse`). A command keyed by the item has the item's own route
  (`/case-tasks/{taskId}`, `/case-activities/{activityId}/strike`, `/filings/{filingId}`),
  answering 204 or what the command returns, so neither the body nor a parent id chooses
  the record. Where the page picks between two commands for one action (suspend in one
  step, or ask a supervisor), each is its own route and the command refuses the one that
  does not apply.
- **Read by record number** is `GET /{type}/by-number/{recordNumber:long}`, because the
  pages' addresses use record numbers and a client router will too.
- **What the page fixes, the endpoint fixes.** A request parameter the page always sends
  with one value is fixed in the endpoint and not exposed: `CloseIncidentCommand.Force`
  is always false, so the close route takes no body at all. Check every parameter of a
  request before exposing it, and say in the PR which ones were fixed.
- **Route on the command's own key.** The route carries the id the command is keyed on, so
  neither the body nor an ignored parent id chooses the record. A command keyed by a child
  id gets the child's own route. Where the specification nests the child under its parent
  instead (an entry of the property on an incident,
  `/incidents/{id}/property/{involvementId}`), the endpoint reads the parent's list first and
  answers 404 for a child that is not on the parent the route names
  (`PropertyApiEndpoints.NotOnIncidentAsync`), so the parent id is never ignored. A command that
  takes both ids (a protection order's history entry, `/protection-orders/{id}/service/{entryId}/withdraw`)
  lets the aggregate refuse an entry that is not on it with a code of its own
  (`protection-order.entry.not-found`), which the endpoint answers as the 404. Once the
  route's records are known to be there, a handler's "Location record not found." is about an
  id in the body, not the route: `ApiProblems.ForReferencedRecord` answers it as a 422.

## Contracts

- **Responses** are the application DTOs, unchanged but for the masked SSN. A wrapper exists only where one
  response must say more than the record: `CreateNameResponse` (the create may end on an
  existing record through automatic linking: 200 with `linkedToExisting`, not 201),
  `IncidentsPage`, `CreatedRecordResponse`.
- **Request bodies** get a record in `ApiContracts.cs` where the MediatR type does not
  bind cleanly (`IncidentDetails` has `required` members), where the record's id comes
  from the route (every save: the body never chooses which record is changed), or where
  binding the request type would let a client widen a query. Each has a method that builds
  the MediatR request (or its details) field for field, with no logic: `ToCommand`,
  `ToUpdateCommand`, `ToQuery` or, for incidents, `ToDetails`.
- **The server checks what the page's controls limit.** An API client is not behind a
  picker or a `maxlength`, so a rule the page enforces with its inputs belongs in the
  request's validator or handler: the name type is Person or Business, a business holds
  no person-only detail, values fit their columns, and a newly chosen address is a
  location in the jurisdiction (`NameDetailsRules`, `UpdateLocationDetailsCommandValidator`,
  `UpdateNameDetailsHandler`; an arrest's type and location in `SaveArrestPageHandler`).
  A newly chosen picklist value is an active item of its type in the agency
  (`NameProfileRules.EnsurePicklistItemAsync`), where a slice has added the check; a
  required picklist (the agency's picklist setting) is checked in the validator.
- **Links between records change where the page changes them.** An arrest's incidents are
  added and removed by the arrest save (lists to add and remove), under its lock; a
  command no page sends that skips the lock or the lifecycle (`LinkArrestToIncidentCommand`)
  is not exposed. A citation's incidents are the same: through its save, never
  `LinkCitationToIncidentCommand`.
- **A save replaces every field it carries**, like the page's Save; a field left out is
  cleared. Say so in the request record's summary and the route's description.
- **Date-only fields** (date of birth, deceased date) use `CalendarDateJsonConverter`:
  `1990-05-01`, and the `1990-05-01T00:00:00` a read returns, are that calendar date
  whatever zone follows, and a schema transformer in `RecordsApi.AddRecordsApi` describes
  them in the OpenAPI document as `format: date`. Date filters in a query string bind to
  `DateOnly?` (`NameListParameters`); the incident list's `createdFrom` and `createdTo`
  predate this and are `DateTime?`. Instants (when an
  incident occurred) are `DateTimeOffset` with the offset, plus the IANA zone id where the
  record keeps one (`UpdateIncidentRequest`). Where the command takes the time on the clock
  (arrests and citations, #134 step 4) the body does too, with `WallClockDateTimeJsonConverter`
  (`2026-11-20T14:30:00`, or a date alone; an offset or `Z` is a 400, never moved into the
  server's zone), beside `entryTimeZoneId`, the choice for a time that happened twice and
  the time-unknown flag. The schema transformer gives it a pattern and no `date-time` format.
  An optional one (a citation's court appearance) uses `NullableWallClockDateTimeJsonConverter`.
- **Name snapshots** (an arrest's arrestee as they were) are bound through
  `NameSnapshotRequest` (calendar dates) and answered masked through `ApiSnapshots`: a read
  carries `***-**-1234`, and a save that sends that mask back with the same arrestee keeps
  the stored number. Any other mask goes on as it is and the validator refuses it as not an
  SSN (400 on `AtTimeOfName.SocialSecurityNumber`), as for names. The save validator holds
  the snapshot to the name's rules (type, lengths, SSN, height, weight, dates) and the
  handler its picklist values and address locations to what the pickers offer.
- **Wall-clock response fields** (`ArrestDto.arrestedAt`, `CitationDto.issueDate`,
  `CitationOffenseDetailsDto.courtAppearanceDateTime`) are listed in
  `RecordsApi.WallClockResponseFields`, so the document gives them the same pattern and no
  `date-time` format: a client must not read them as an instant in its own zone.
- **Enums** serialize as numbers today (System.Text.Json's default, for example
  `ChargeDto.NibrsMappingKind` and the duplicate `matches[].action`). Switching to strings
  changes existing responses, so it is a decision to make before the first outside
  client, not in passing. An enum that first reaches the API in a new route may be a
  string from the start, with `[JsonConverter(typeof(JsonStringEnumConverter<T>))]` on
  the enum: the settings view's `SettingKind` and `SettingStatus`
  (`/api/v1/configuration/settings`) are, and a citation's `ViolationFlagKey` and
  `ViolationFlagSource`, whose numbers are not stable (the key is stored by name). A domain enum is made a string
  for HTTP only, by a converter in the HTTP JSON options, so the audit trail and the outbox keep numbers: the
  protection orders' enumerations (`ProtectionOrderApiEndpoints.AddJsonConverters`, 1.18) are.
- **Paging.** Lists answer `PagedResult<T>` (or `IncidentsPage`) from the list page's own
  query, with `page` (1-based; past the last returns the last), `pageSize` (default
  `ListPaging.DefaultPageSize`, over `ListPaging.MaxPageSize` is a 400 from the query's
  validator) and `sort`/`descending` from the list's sort-field constants. Never add an
  unpaged list endpoint.

## Versioning

`ApiRoutes.V1` is the only version. A breaking change (a removed or renamed field, a
changed meaning, a new required field, a changed status code) gets a new group beside
`v1` (`ApiRoutes.cs`), and the old group keeps working until its clients have moved.
Adding an optional field, a new route or a new error code that existing clients can
treat as an unknown 4xx is not breaking.

## OpenAPI and TypeScript types

- `GET /api/v1/openapi.json` is generated by Microsoft.AspNetCore.OpenApi from the
  routes, the parameter records and the DTOs (`RecordsApi.AddRecordsApi`). Only routes
  under `/api/v1/` are included. The `.WithSummary` and `.WithDescription` on each route
  are the documentation a client sees, so write them for a client. XML doc comments do
  not reach the document today (the UI project does not set
  `GenerateDocumentationFile`); they document the code only.
- Signed-in users only, unless `Api:OpenApiAnonymous` is set (`ApiOptions.cs`; on in the
  committed Development settings for local tooling, never on the demo or an agency's
  server).
- **TypeScript types come from a committed snapshot.** `web/openapi/v1.json` is the document, normalised (keys
  sorted, no `servers`); `OpenApiSnapshotTests` fails when the live document differs. **Every PR that changes a
  route, a parameter or a contract regenerates it** with
  `UPDATE_OPENAPI_SNAPSHOT=1 dotnet test ./Modules.Records.UI.Tests/Modules.Records.UI.Tests.csproj -c Release --filter "FullyQualifiedName~OpenApiSnapshotTests"`
  and commits it, and regenerates it again after merging `master` (never hand-merge it). The React build turns it
  into `web/src/api/schema.gen.ts` (`npm run gen:api`), so `npm run typecheck` in `web/` shows every screen the
  change affects (`.claude/skills/frontend-conventions/SKILL.md`).
- **Declare what a route returns.** A handler that returns `IResult` has no response schema unless the route says
  `.Produces<T>()` (and a route that answers 204 says `.Produces(StatusCodes.Status204NoContent)`); without it the
  client's type is `never`. `OpenApiContractTests` fails when an operation has no success response, or a 200 or
  201 with no schema. Numbers are described as numbers only (the schema transformer in `RecordsApi.AddRecordsApi`), although
  the server still reads a number sent as a string.
- **Who a record names.** `GET /api/v1/users/display-names?ids=` (`GetUserDisplayNamesQuery`, `records.read`)
  names the users a record shows (created by, changed by, lock holder): users in the caller's jurisdiction only,
  by name only, never the e-mail the Blazor lookup falls back to. Lists and DTOs carry user ids, not names.
- **Settings that are not for every role** get a route behind the permission the pages ask: the Google Maps key is
  `GET /api/v1/locations/map-settings` (`location.read`, as the location pages and search are), not on
  `/agency/settings`, which every role reads. The home page's activity map, which Blazor shows to every signed-in
  user, is a different screen and gets its own answer when it is built.
- **Files.** A route that returns a file (a report PDF, a CSV export: `OutputApiEndpoints`) declares it with
  `.Produces(200, typeof(IFormFile), "application/pdf")`, which the document gives as a binary string (`byte[]` would
  read as base64 text), and answers `TypedResults.File(bytes, type, fileName)`, an attachment. One that writes a log
  row is a `POST` with the antiforgery token even though it changes no record. Their request bodies
  (`PrintReportRequest`, the `*ExportRequest` records) live beside the routes in `OutputApiEndpoints.cs`, not in
  `ApiContracts.cs`, so the prints track does not edit the API track's shared files.
- **Uploads.** A route that takes a file (the print logo, `PUT /api/v1/configuration/print-logo`) reads the file
  itself as the body, not a multipart form: it declares `.Accepts<IFormFile>("image/png", "image/jpeg")` and a
  `RequestSizeLimit` at the request's own limit (routing then answers 415 for another `Content-Type`, and Kestrel
  413 for a larger body), reads at most one byte past that limit (the test
  server applies no `RequestSizeLimit`), and sends what it read. It refuses nothing itself before the request, so
  the permission is checked first and a refusal is audited; the request's validator judges the file, its first
  bytes deciding its type rather than the `Content-Type`. A `byte[]` property is never written into the audit
  row's criteria (`AuditCriteria`).
- **Client settings.** A setting a screen needs (a timeout, a format, a required-field list) is added to
  `GetClientSettingsQuery`, read by `GET /api/v1/agency/settings`, with its code default, not given its own route.

## Testing

- Tests live in `Modules.Records.UI.Tests/Api/` and use `ApiTestHost`, which starts the
  real `Program` in Production over named in-memory SQLite with the background services
  removed: the real Identity cookie, MFA middleware, MediatR pipeline, query filters and
  migrations. Do not mock the pipeline.
- `ApiTestHost.CreateUserAsync` makes an account in a role, agency and (optionally)
  jurisdiction, enrolled in a second factor by default; `SignedInAsync` gives an
  `ApiClient` that signs in, keeps the antiforgery token and sends it on unsafe
  requests. `Problem.ReadAsync` asserts the status, the problem media type and that no
  stack trace leaked. `ApiRecords` makes records the way a client does
  (`CreateCompleteIncidentAsync` fills what the default `IncidentRequiredFields` asks for
  before an incident is opened) and `ApiRecords.JsonAsync` reads a body with its status.
  `SetAgencySettingAsync` and `SetAgencyRolePermissionsAsync` set an agency's
  settings and roles; every default role holds every read permission, so a 403 on a read
  needs an agency role edited to drop it.
- Every area's tests cover at least: the full workflow (create, lock, save, read back,
  release, list); the validator's 400 with its field names; 403 for a role without the
  permission; 404 for a record outside the caller's scope (another agency, or another
  jurisdiction for the shared indices), with nothing of the record in the body; the 409
  naming a lock holder; and the routes in the OpenAPI document. Make names and numbers
  unique per test (a GUID suffix), because tests in a class share one database.
- Run them with
  `dotnet test ./Modules.Records.UI.Tests/Modules.Records.UI.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~Modules.Records.UI.Tests.Api"`.
