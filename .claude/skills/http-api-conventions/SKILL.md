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

## Areas so far

One per line, so two PRs adding different areas merge cleanly:

- sign-in
- incidents (4.13 PR 9a: `POST /incidents/start`, a whole new report at once, all or nothing; `startKey` with every try, and a refusal's `part`: `Documents/specs/4.13-entry-by-type.md`, "As built: PR 9a"; PR 9b: its property, vehicles, state answers and family violence section, and `POST /incidents/{id}/filled-answers/follow`: "As built: PR 9b"; PR 10a-2: `filledAnswers` on `GET /incidents/{id}/nibrs`, and `versionBefore` on the follow's answer)
- narratives (post-MVP 12: `kindId` when one is added; a save changes the kind only with `changeKind`; the answer names the kind and who wrote it, `Documents/specs/narrative-kinds.md`)
- narrative-templates (2.4; 3.11 PR 13a: a role's beside the agency's and `/narrative-templates/{id}/hidden`, the region's at `/region/narrative-templates`, a person's own at `/me/narrative-templates`; 422 `narrative-template.own-not-allowed`; PR 13b: `/narrative-templates/roles`)
- arrests
- citations
- cases
- names
- locations (1.12 PR 5b: `/locations/{id}/areas`, by the caller's agency's own layers; PR 6b: `areaLayerId` with `areaCode` in the search's body; PR 7a: `/locations/{id}/premise-notes`; PR 7b: `/locations/{id}/verify`, `POST /locations/review-queue`)
- the geofile (1.12 PR 5a: `/area-layers`, a layer's `/versions` with the multipart import, a version's `/areas`, its `/activate` and its delete while a draft; PR 6a: `/area-layers/{id}/rederive`, 202, and `areas` on a report's view; 422 `area.import-refused` with `problems`, 422 `area.import-demo`, 409 `area.version-not-draft`, `area.version-date-taken`)
- property
- vehicles (1.9 PR 5: `/vehicles` with its plates, people, statuses, lock and searches, `/incidents/{id}/vehicles`)
- persons on an incident
- a record's related records (1.25 PR 13: `/{incidents|arrests|citations|names|locations}/by-number/{n}/relationships`)
- the numbers that two records share (3.10 PR 1: `/record-numbers/duplicates`)
- protection orders
- warrants
- field contacts (1.17 PRs 4a, 4b, 4c, 5, 6a and 6b: `/field-contacts` with `search`, `export`, `by-number`, `review-queue`, `retention-queue`, `disposals` and a disposal's `confirm` and `withdraw`, `options`, `officer-choices`, a contact's `submit`, `review`, `return`, `links`, `stop-data`, `holds`, `restore` and lock; the stop a record came from at `/citations|arrests/{id}/stop-contact`; the contacts linked to a report at `/incidents|arrests|citations/{id}/field-contacts`, and those on a name, vehicle or location at `/names|vehicles|locations/{id}/field-contacts`)
- picklists
- charges
- agency settings (1.26) and the settings and user names the React screens read
- the notice for every agency (1.6 PR 5: `/installation/maintenance-notice`, and Super's `/installation/maintenance-notice/setting`)
- the fields an agency adds to its incident reports (4.11 PR 1: `/admin/added-fields`, with `order`, `check` (a value typed in the preview; keeps nothing) and `{id}/active`; 404 `added-fields.unavailable` where the switch is off, 422 `added-field.built-in-name` until `confirmBuiltInName`; definitions only, no answer)
- who has tried the public demo (0.1: Super's `/installation/demo-visits`, `super.audit-read`)
- the narrative templates of jurisdiction administrators who have left (3.11 PR 13c: Super's `/installation/former-administrators/narrative-templates`, a list of counts, and a delete per person, 422 `narrative-template.still-writes`)
- the region's settings (3.11 PR 5: `/region/settings`, `/region/settings/{key}` and its `/preview`) and its picklists (3.11 PR 12: `/region/picklists`, `/region/picklists/{type}` and its `/preview`; an agency's change to a list the region locked is a 422 `picklist.region-locked`); a jurisdiction admin only
- the agency's modules (`/modules`; switching one on, and widening its unit limit, can need `confirmRestrictedAccess`, 1.3R PR 4a)
- the agency's roles with the scope of each grant (1.3 PR 5: `/roles`, `/roles/{role}/grants`, `/roles/{role}/reset`; 1.3R PR 3a: custom and retired roles, `?includeRetired=`, `POST /roles`, `PUT /roles/{role}`, `/roles/{role}/retire` and `/reinstate`, `confirmRestrictedAccess` and the `confirmation-required`, `role-retired` and `role-in-use` codes; 1.3R PR 4b: `/roles/preview`, a read with a body, and `/roles/{role}/accept-defaults`; 3.11 PR 10: the order of the roles and the settings of a role, `/roles/settings`, `/roles/order`, `/roles/{role}/settings/{key}`)
- the record prints and list exports
- NIBRS
- NIBRS submissions (1.15 PR 6a: `/nibrs/due`, `/nibrs/submissions` with a submission's `items`, `results`, `file`, `discard`, `sent`, `withdrawal`, `responses`, `acceptance`, and an item's `outcome` and `state-copy`; 6b: the work queue's submission kinds, `/nibrs/queue/submitted`, and the NIBRS views' `lastSubmission`)
- the signed-in user's own work (`/me/recent-work` and `/me/locks`, the React home page), pinned records (`/me/pins`, roadmap 5.5) and recently opened ones (`/me/recent`, roadmap 5.1: `Documents/specs/5.1-recent-records.md`), their notifications (`/me/notices`, roadmap 4.4: `Documents/specs/4.4-notifications.md`), and what they set for themselves: their default theme and density, their shortcuts, their starting screen and their lists' columns and starting filters (`/me/settings`, 3.11 PRs 8, 9a, 9b and 10; any signed-in user, one in no agency included)
- incident reopen requests (1.1 PR 8: `/incidents/{id}/reopen-request`, its `withdraw`, `approve` and `decline`, `/incidents/reopen-requests/awaiting`)
- arrest report review (1.1 PR 7, off by default: `/arrests/{id}/review`, `/arrests/reviews/awaiting`, `/arrests/reviews/returned`; an approved arrest report's amendments, #501: `POST /arrests/{id}/amendments`)
- reports and the analytics page (1.21: `/reports`, `/analytics`)
- a report's PDF or CSV (1.21 PR 5: `POST /reports/export`, in `OutputApiEndpoints` with the other prints and exports; a custom report's from 1.28 PR 7b)
- the custom report builder (1.28: `/reports/run`, `/reports/rows`, `/reports/saved`, `/reports/code-groups`, `/reports/officers`, `/reports/investigators`; a saved filter's charge names at `/charges/labels`)
- the media blotter and public statistics, prepared and issued (1.21 PR 9: `/reports/public-outputs`, `/reports/issued`)
- records release and victim pseudonyms (1.19 PR 4: `/release-requests`, `/release-copies`, `/release/calendar`, `/incidents/{id}/pseudonyms`, `/involvements/{involvementId}/pseudonym`, `/pseudonyms`; letters to a requester, 3.4: `/release-requests/{id}/letters`, `/release/letter-wording`; what a request costs, 3.4: `/release-requests/{id}/fees`, `/release-requests/{id}/payments`, `/release/payments/export`)
- record restrictions applied by a person and access lists (1.3 PR 4c: `/records/{type}/{id}/restrictions`, its `{category}/lift`, `/records/{type}/{id}/access-list`, and since 1.3R PR 10 `/records/{type}/{id}/restriction-marks` and `/records/access-list-choices`; a unit's default, `/units/{unitId}/default-restriction`)
- evidence custody (1.11 PR 2: the storage locations, `/evidence-locations` with its `move`, `deactivate` and `reactivate`, and `POST /evidence-defaults`; PR 3b: the items, `/evidence` with intake, `/{id}`, `/{id}/chain`, `/by-tag/{tag}`, `/mine`, `/{id}/notes`, the batch `/custody-events`, `/confirmations`, a correction and the reclassification; PR 9: `/evidence/people`, who may be named in an act; PR 6: the counts, `/evidence-inventories` with `/{id}` and its `/scans`, `/complete` and `/cancel`, and `/witnesses`, who may be named as a count's witness (PR 10b); PR 4a: the holds, `/evidence/{id}/holds`, `/evidence-holds` (a report's, by `ownerType` and `ownerId`) with its `/{id}/lift`, and `/evidence-hold-releases`; PR 4b: `/evidence/eligible`, the items whose keeping time has passed, and how long an item is kept beside its holds; PR 8: the digital evidence an incident names, `/incidents/{id}/digital-evidence` with `/{referenceId}/withdraw`; PR 7a: the prints, `/evidence/labels`, `/evidence/receipts` and `/evidence-locations/labels`; PR 5a-1: the requests to dispose of evidence, `/evidence-dispositions` with `/{id}` (PUT changes its terms, naming the `termsVersion` read) and its `/items/remove`, `/sign-offs`, `/decisions` and `/cancel`; PR 5a-2: its `/carry-out`; PR 7b: the papers, `/evidence/{id}/print`, `/evidence-dispositions/{id}/print` and `/evidence-inventories/{id}/print`, and the list as CSV, `/evidence/export`)
- lookups in the state and national files (1G.1, 1G.0 PR 18a: `/lookups` with an id the browser makes, `/lookups/{id}` read in parts with `?after=`, `/lookups/setup`, `/lookups/operators` with `/{id}`, its `end` and `history`; the answers are `no-store` and only for the session that asked; a connection's device name is `/interfaces/connections/{id}/device-name`)
- the audit log, its integrity and settings (1.4 PR 6a, 6b and 6b2: `/audit/entries/search` with its identifier lookup and message search, `/audit/status`, `/audit/verifications`, `/audit/alerts/{id}/acknowledgements`, `/audit/settings`)
- roles given for dates (1.3R PR 5b: `/personnel/{userId}/roles`, `/role-assignments/{id}` with its `/end` and `/revoke`, and `/roles/{role}/holders?on=`; 422 `role-assignment.*` for days that can't be given), and whether a person is agency personnel (1.3R PR 5c: `PUT /personnel/{userId}/affiliation`, read as `affiliation` with their roles and access and, since PR 7, in `/personnel`, `/personnel/{userId}` and `/access-review/people`)
- reviewing who may do what, on `audit.read` alone and read-only (1.3R PR 5b: `/access-review/roles` and its `/{role}/holders?on=`, `/access-review/people`, `/access-review/people/{userId}/roles` and `/access`)
- the access reads (1.3 PR 7a: `/users/directory`, `/users/{id}/access`, `/permissions`, `/permissions/{permission}/holders`; since 1.3R PR 5b with what is held from a later day, each role with its `startsOn` and `endsOn`)
- user administration (classic B1a: `/users`, `/users/options`, `/users/{id}` with `password-reset`, `unlock`, `mfa-reset` and, for somebody who has left, `narrative-templates` (3.11 PR 13b: a count and a delete, 422 `narrative-template.still-writes`), over the user service; the React Users screen's, classic B1b)
- user roles (1.3 PR 7b: `/users/{id}/roles`, over the role writer, with the last-administrator rule; Super's `/agencies/{agencyId}/roles/{role}/reset`)
- separation of duties (1.3 PR 7c: `/separation-rules`, `/separation-rules/{id}`, `/separation-rules/{id}/users`, `/permission-conflicts`, `/permission-conflicts/{id}`; 403 `separation-of-duties` with `rule`)
- the court order register (1.20 and 3.3 PR 3: `/court-orders`, `/court-orders/kinds`, an order's `/matters`, `/candidates`, `/scope` and a line's `/rows`, `/set-aside`, `/confirm`, `/hold`, `/receipt`, `/due-date`, `/close`)
- records retention (1.20R PR 2: `/retention/records/{type}/{id}`, where a record stands on the agency's schedule; `Kept` never says why)
- the search across indices (1.14 PR 4: `POST /search`, two at once for a user, 429 `search-busy`, 503 `search-timeout` and `search-rebuilding`)
- attachments (1.8 PR 5: `/{incidents|arrests|citations|cases}/{id}/attachments`, the list with `newFilesWithheld` and the multipart upload; `/attachments/{id}` with PATCH, DELETE, `content`, `download` and `restore`; 429 `upload-busy`, 400 `invalid-upload`, 408 `upload-timeout`, 413 `too-large`, 415 `attachment-kind-not-allowed`, 422 `attachment-limit-reached`, 500 `attachment-integrity`)
- a case filing's packet (`OutputApiEndpoints`: `/filings/{id}/packet`, `/packet/pdf`, and since 1.8 PR 7b `/packet/bundle`, a ZIP of the packet and the files its disclosure sent; 429 `download-busy`, 500 `attachment-integrity`)
- charge, picklist and nickname administration and the read-model rebuild (1.25 PR 14: `/admin/charges` with `dps-offense-codes`, `dps-nibrs-mapping`, `states` (the agency's state, its DPS list and each state's offense levels, since classic B5b) and `search` (the agency's shorthand for charges and the charges it moved up, post-MVP item 11: read with `charge.read`, changed with `admin.charges`), `/admin/picklists` (the types with their names, groups and NCIC tables, since classic B5), `/admin/picklists/{type}/items`, `/setting`, `/ncic-import`, `/missing-defaults` (the default arrest types an agency lacks), `/admin/picklist-items/{id}`, `/admin/nicknames`, `/admin/read-models/rebuild`, 409 `read-models.rebuild.running` while one runs for the jurisdiction; 422 `dps-file-refused`)
- the interface engine's connections (1G.0 PR 1: `/interfaces/connectors`, `/interfaces/activity` (PR 6: each connection's messages in counts), `/interfaces/connections` with `includeRetired`, a connection's `/history`, `/name`, `/agreement`, `/start-testing`, `/activate`, `/pause`, `/retire`, each change with `expectedVersion` and answering the connection; the engine's enumerations are strings, `InterfaceApiEndpoints.AddJsonConverters`; 422 `interface.live-traffic-off`, `interface.agreement-missing`, `interface.agreement-review-due`, `interface.second-person`, `interface.connector.unavailable`); a connection's mapping, sample and crosswalks (1G.0 PR 4: `/mappings` with `/{mappingId}`, `/lines`, `/put-live`, `/discard`, `/preview`, and (PR 15b) `/recent`, a version run on the messages that came, for who could open them; `/samples/{type}/{version}`, whose PUT takes the raw file as its body (413 `too-large`, 415 `unsupported-media-type`, 422 `interface.sample.unreadable`); `/crosswalks`, `/unmatched-codes`, `/crosswalks/{list}/entries`; each change with `expectedRevision`; 422 `interface.mapping.*`, `interface.crosswalk.*`). A connection's keys (1G.0 PR 3: `/keys`, `/keys/{keyId}/replace`, `/keys/{keyId}/revoke`, `interface.keys`; the key's text is in the answer that made it and no other; 422 `interface.key.*`). What a connection accepts without a person (1G.0 PR 22: `/acceptance`, `/acceptance/{kind}`, `/{kind}/confirm`, `/{kind}/proposal` with `expectedRevision` in the query, `/carried-over-note/put-away`; each change names the rule's own `expectedRevision` and answers all of it; 422 `interface.acceptance.*`, `interface.connection.nothing-to-accept`)
- for outside systems, with a connection's key and nothing of this skill's session, antiforgery or permissions (1G.0 PRs 3, 11 and 13b: `/systems/ping`, `/systems/messages/{type}` (a dispatch system's `call-for-service`, a jail's `custody-status`) and `/systems/messages/{id}`; a group, a sign-in and a document of their own, `Modules.Records.UI/Api/Systems/`; 401 `key-invalid` for every refusal, 429 `rate-limited`; no redirect ever, since the key would cross again)
- files uploaded to an interface connection (1G.0 PR 5a: `/interfaces/file-connections`, `/interfaces/connections/{id}/files` for the daily import and `/test-files` for a connection in test, each taking the raw file as its body and answering 202 with its batch, `/interfaces/batches/{batchId}` and `/test-batches/{batchId}`, a connection's `/numbering-breaks`; 413 `too-large`, 415 `unsupported-media-type`, 422 `interface.file.*`)
- calls for service (1G.0 PR 5a: `/calls`, `POST /calls/search` so no address or number searched for is in a URL, `/calls/{id}`, its `/remarks` (the caller and the dispatcher's remarks, `call.remarks`), and `POST /calls/{id}/reports`, a new incident started from the call)
- an interface's messages (1G.0 PR 9: `/interfaces/messages` with its views, `/interfaces/messages/groups` by cause, `/interfaces/messages/{id}`, its `/content` (an audited view; a refusal is a 403 with the reason), `POST /interfaces/messages/{id}/process-again` (204) and `POST /interfaces/messages/process-again` for a whole cause (how many went and how many are left; 422 `interface.message.*`); a connection's `/traffic` in counts by day or hour; `/interfaces/alert`, the live connections with a problem)
- what may leave through an interface (1G.0 PR 12a: `/interfaces/connections/{id}/would-send`, the dry run of a message over at most 31 days, 422 `interface.release.not-sent`; `/interfaces/ledger`, what was sent and what was held back, with a record's id and number only while its reader may see it; PR 12b-1: `sentBefore`, and a connection's `/rules` with `PUT .../draft` and `POST .../{ruleId}/put-live`, `/turn-off`, `/discard`, each with `expectedRevision` and answering the rules, 422 `interface.rule.*` (PR 14a: with what the connection is never sent; `/arrests/{id}/sending`, where the live rules send an arrest, never whether it was sent); PR 12b-2: `/interfaces/deliveries`, how sending stands on each connection, in counts, a connection's `/deliveries/records` and (PR 15b) `/sent-against-due` over at most 31 days, each refused to who may not know of court orders, `POST .../send-again/record`, `/failed` and `/period`, 422 `interface.send-again.connection`, and `/interfaces/ledger/{entryId}/content`, what a message said, 422 `interface.ledger.not-sent` and `interface.message.content-gone`, `.unreadable`, `.unopened`; PR 14b: `POST /interfaces/ledger/print`, 422 `interface.ledger.too-many`; PR 16: the monthly reports to the state among the ledger's lines, alone with `source=StateReports`, and `/interfaces/state-reports`, how they stand, each with its counts only for who holds `nibrs.report`; PR 13a: a connection's `/sending`, how it calls out and what it still needs, `PUT .../sending/secret`, whose text no route answers, and `POST .../check`, 422 `interface.secret.*`, `interface.check`, and `interface.sending.not-ready` on `/activate`)
- suggestions (1G.0 PR 5b: `/suggestions`, `/suggestions/counts`, `/suggestions/{id}` with its matches, `POST .../accept` (the reviewer's own values in the body; 409 `interface.suggestion.answered`, `.being-accepted` or `.settled`), `.../reject`, `.../undo`; `GET /incidents/{id}/sources`; `POST /calls/{id}/links`, a report written already linked to its call)
- entry types (4.13 PR 8a: `/entry-types` with `/{id}`, `/{id}/active`, `/order` and `/for-entry`, and `PUT /incidents/{id}/entry-type` for a draft; 422 `entry-type.too-many-active`, `entry-type.pattern-fixed`, `incident.entry-type.not-draft`, `incident.entry-type.off`, `incident.entry-type.offense`, `incident.entry-type.charge`)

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
   `ApiContracts.cs` only when the MediatR type cannot serve as it is (see "Contracts", in `references/contracts-and-openapi.md`).
4. Return the application DTO (`IncidentDto`, `NameDto`, `LocationDto`), so the API and
   the UI read the same thing. The one change is what the pages also hide: a name's SSN
   is masked (see "Errors").
5. Add tests in `Modules.Records.UI.Tests/Api/` against the real host (see "Testing").
6. Write the endpoint's detail in its spec's "As built" section (the map rule in `CLAUDE.md`, "Architecture
   overview"); correct `references/as-built.md` ("HTTP API") where the change makes it untrue; update the
   1.25 status line in `Documents/rms-feature-roadmap.md`, and this skill if a convention changed.

## Where the rest is

These sections moved to reference files, with their headings unchanged. Read the one your endpoint needs
before you write it (`grep -n '^## ' <file>` lists the sections):

- `references/locks-versions-lifecycle.md`: **Record locks over HTTP** (the lock, renew, release and
  take-over routes, and the lock conflict: any endpoint that changes a record that takes a lock),
  **Record versions (optimistic concurrency)** (the `version` every record answer carries and what a
  stale save gets back: any read or write of a versioned record), and **Record lifecycle, deletes and
  lookups by number** (transitions, deletes and restores, and finding a record by its number).
- `references/contracts-and-openapi.md`: **Contracts** (responses, the request records in
  `ApiContracts.cs`, and the rules every route follows: what the server checks, paging, enums, what a route
  declares it returns, files, uploads and client settings: before adding any route or changing a contract) and **OpenAPI and TypeScript types** (the generated
  document, the committed snapshot and the TypeScript types: before adding a route or changing its shape).
- `references/areas.md`: notes on particular areas (see "Notes on particular areas").
- `references/as-built.md`: the API as built, area by area (the "HTTP API" section moved from `ARCHITECTURE.md`
  on 12 December 2026): what each area's routes do today.

## Authentication

- **Same accounts, same cookie.** `POST /api/v1/auth/sign-in` (with `noticeAcknowledged: true`
  and the `noticeVersion` of the notice the client showed, from `GET /auth/options`), then
  `/sign-in/mfa` when the account has an authenticator (`AuthApiEndpoints.cs`). The
  session is the web app's Identity cookie, `__Host-AuthorityRecords`: HttpOnly,
  SameSite=Lax, Secure and path `/` on every host but a loopback one that allows insecure
  cookies (`SessionCookies`, roadmap 1.5). The cookie carries only the session's id; the
  session itself is a server-side row that `SessionStateMiddleware` checks on every
  request, so a cookie whose session ended (signed out, revoked, replaced, past its limit)
  gets 401 `unauthenticated`. No token is handed to browser script.
- **No path skips the second factor.** An account that must enrol is refused without a
  session (403 `mfa-required`); `Middleware/MfaEnforcementMiddleware.cs` refuses any other
  API request from a session without one, except the routes in
  `AuthApiEndpoints.SecondFactorExemptPaths`. An account that must set a new password first
  (a temporary password, a reset second factor; roadmap 1.5 PR 6b) is refused before any
  second factor, without a session (403 `password-change-required`); one whose password is on
  the banned list or too old is refused the same way, but only after a right code. And
  `Middleware/MustChangePasswordMiddleware.cs` refuses the same routes to a session the web
  app's sign-in confined to `/account/set-password`.
- **Signed in by default.** `MapRecordsApi` puts `.RequireAuthorization()` on the whole
  group. Only the sign-in routes (`antiforgery`, `options`, `sign-in`, `sign-in/mfa`, `sign-out`) are
  `.AllowAnonymous()`; a new anonymous route needs a reason that holds up in a CJIS review.
- **Never a redirect.** Under `/api` the cookie answers 401 or 403 instead of sending the
  sign-in page (`ConfigureCookieForApi`), and `ApiErrorMiddleware` gives the body.
- **Rate limits.** Sign-in, its code step and `reauthenticate` count wrong tries through `SignInThrottle`, in one
  count with the web app's pages (1.5 PR 7a): an endpoint that checks a password or a code calls `Begin` before
  anything else (`using`: a try not given back when its check is over was wrong), answers `SignInTryRefusal.Problem`
  when refused, and `GiveBack` once the password or code was right. The search across indices uses
  `api-search`, two at once per user id and no queue (1.14, A6). The attachment uploads use `api-upload`: two at
  once per user id chained to `Attachments:MaxConcurrentUploads` (8) for the host, no queue (1.8, A6); a filing packet with its files uses
  `api-filing-bundle`, one per user id and three for the host. A refusal is worded by its policy
  (`RecordsApi.RateLimitRefusal`): a new policy adds its own case there, or gets the generic 429.
- **CSRF.** Because a browser sends the cookie on any request, every unsafe method
  (POST, PUT, PATCH, DELETE) needs the antiforgery request token from
  `GET /api/v1/auth/antiforgery` in the `RequestVerificationToken` header
  (`ApiAntiforgeryFilter.cs`, on the whole group). The token is bound to the user and the
  session (`SessionAntiforgeryData`, roadmap 1.5 D22): fetch it again after signing in or
  out, including a new sign-in as the same user.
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
  search, a status, a date). Free text about no one, such as the charge catalog's `q` or the nickname table's `search`
  (given names and nicknames, 1.25 PR 14), stays a GET. A new list or search with such a filter gets both forms from the start. The body's
  property names are camelCase (`q`, `pageSize`, `suspectContains`), while the OpenAPI
  document spells the GET's query parameters as the record does (`Q`, `PageSize`); the
  server reads either case, and the generated types follow the document. The incident
  search's `excludeVoidedAndArchived` leaves out voided and archived incidents, which no
  arrest or citation may be linked to: a picker that links one sends it. It ranks an exact record, incident, CFS or
  local number first, then numbers that start with the term, then every other match, each
  newest first, so the number a person was given is on the first page; `totalCount` says
  how many matched, for a picker to ask for a narrower term. A new search over record
  numbers ranks the same way.
- **Not built yet:** per-agency client credentials that let a system use these routes (a field client, another agency).
  When they come, the tenant comes from the credential, never from the request.
- **An outside system's key** (the interface engine, 1G.0 PR 3; `Documents/specs/1G.0-interface-engine.md`, D25, D28) opens
  `/api/v1/systems` alone, and none of the routes this skill describes: `AuthorizationBehavior` refuses a key any request
  not marked `[InterfaceCallerRequest]`, a closed list. A new place that asks `ApiRoutes.IsApiRequest` says what a systems
  request gets there (`SystemsRequestCoverageTests`).

## Permissions: reuse, never re-implement

- Every MediatR request carries `[RequiresPermission(...)]`, enforced by
  `Modules.Records.Application/Common/Behaviors/AuthorizationBehavior.cs` before the
  handler runs (a person's own settings carry `[OwnAccountRequest]` instead, a closed list: signed in is enough; what an outside system's key
  may send carries `[InterfaceCallerRequest]`, another).
  Its `UnauthorizedAccessException` becomes 403 `forbidden`; when the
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
- A write can succeed for a user who cannot read the record back: no role holds a write
  without its area's read (1.3 PR 6, D34), but the read may reach fewer records than the
  write (its scope, or a restriction). After a write, read the record back with
  `ApiRecordWrites.ReadBackAsync` and answer success without the body (201 with
  `CreatedRecordResponse`, or 204) rather than a 403 for a change that was made.
- Visibility rules belong in the query, so the API cannot widen them. Where a request
  type has a flag that would (the charge search's `IncludeOtherStates`,
  `IncludeInactive`), the endpoint fixes it to the page's value and does not expose it
  (`LookupApiEndpoints.cs`). The one exception is reference data the owner ruled on (1.25 PR 14, Q3 of
  15 December): the admin lists `GET /admin/charges` and `GET /admin/picklists/{type}/items` pass those flags
  under the queries' own `charge.read` and `picklist.read`, as the evidence locations and units already do.
- Validation is the validators' (`ValidationBehavior.cs`); the demo create quota is
  `DemoRateLimitBehavior.cs` (requests marked `IRateLimitedCommand`); locks and
  lifecycle are the aggregates'. The API inherits all of them by sending the request.
- Audit is the pipeline's too (roadmap 1.4): `AuditBehavior` records every request the
  endpoint sends, with `Source` `Api`, the client's address and the session, refusals
  included, from the request's `[Audited]`. The endpoint writes no audit of its own. A
  read whose row cannot be written is refused with 503 `audit-unavailable`. An endpoint
  given a permission policy of its own (the API's routes ask only for a signed-in user)
  would be refused before any request runs; `PageRefusalResultHandler` records that
  refusal as a `Denied` row (1.4 PR 4c). Data served outside a request (a file stream, a
  minimal endpoint) still loads through an audited request: `UiDataAccessArchitectureTests`
  keeps the UI host off the database contexts.
- Before exposing a command, check every text it takes, nested inputs included, against
  its column width: a page's input `maxlength` bounded it, a client is not behind one,
  and a longer value is a 500 on PostgreSQL (SQLite does not enforce
  widths, so the tests would not see it). Add the validator's `MaximumLength` at or
  below the width (1.25 PR 6 did arrests and citations; `RecordTextWidthValidationTests`).
  Share the rules of an input two commands take (`NameSnapshotInputValidator`, the
  `Citation*InputValidator`s) instead of copying them.

## Tenant and agency outside a circuit

- For a request under `/api` (but `/api/v1/systems`: `SystemsTenantProvider` and `SystemsCurrentUserContext`, the
  key's agency and no user), `ITenantProvider` and `ICurrentUserContext` resolve to
  `HttpTenantProvider` and `HttpCurrentUserContext` (`Shared.Infrastructure/Identity/`): the
  jurisdiction claim, and the agency the signed-in **session** works in (classic B0,
  `Documents/specs/classic-B0-active-agency.md`). `SessionStateMiddleware` resolves it on every
  request from the server's session row (`UserSession.ActiveAgencyId`, null until the user
  chooses, which is the home agency), checked against the account's agencies now (a
  membership, active, in its jurisdiction), and puts it on the request as
  `ActiveAgencyFeature`; the `agency` claim is the home agency only (a jurisdiction-level
  permission follows it). The choice is made per request scope in
  `RecordsApi.AddPrincipalOnlyTenancy`; pages and the Blazor circuit keep
  `BlazorTenantProvider` and `BlazorCurrentUserContext`, which follow the same session's agency
  (the classic header's `ActiveAgencyContext`, D19), as do the pages and images outside `/api`.
- Nothing in a header, the query string or the body can choose the agency or the
  jurisdiction. Do not add an `agencyId` parameter. A multi-agency user chooses the session's
  agency with `PUT /api/v1/auth/active-agency` (`ActiveAgencySwitcher`: audited in both
  agencies before it takes effect, one 404 for every agency it may not enter);
  `GET /api/v1/auth/me` names the active agency, the home agency and the `agencies` it may
  switch to.
- A page **states** the agency it was loaded for in `X-Active-Agency`
  (`ApiActiveAgencyFilter`, ahead of the antiforgery filter, `/auth/*` exempt). It is an
  assertion, never a choice: another agency than the session's is 409 `agency-changed` and
  nothing runs; on an unsafe method it is required when the account may work in more than one
  agency (400 `bad-request`). The React client sends it on every request (`web/src/api/client.ts`)
  and on the lock release a closing tab sends with a bare `fetch`; a new request that bypasses
  the client must send it too. The antiforgery token is not bound to the agency (D13).
- The EF Core query filters do the scoping. Incidents, arrests and citations belong to
  one agency; names, locations, identifiable property items and identified vehicles are shared by the
  jurisdiction's agencies (issue #118), and a property item that cannot be told apart, or a vehicle with
  no VIN, owner-applied number or plate, is its entering agency's only (1.10 D6, 1.9 D1). A record outside the caller's scope does not exist for the query, so it is a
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
| 400 | `bad-request`, `antiforgery` | A body that is not valid JSON or does not bind; an unsafe request without `X-Active-Agency` from an account in more than one agency, or a header that is not one agency id; a missing or bad token (a missing header is refused before the body is read, 1.8 A5) |
| 400 | `invalid-upload` | An attachment upload whose body is not the form (`AttachmentUploadReader`, 1.8 A6): malformed multipart, no file part, a second one, an unknown or repeated part, a text part over 8 KB or not UTF-8; refused before any request runs, so no audit row |
| 400 | `notice-not-acknowledged` | `POST /auth/sign-in` without `noticeAcknowledged: true` and the `noticeVersion` that `GET /auth/options` gives now (roadmap 1.5 PR 4, CJIS AC-8); before any credential is checked |
| 401 | `unauthenticated` | Not signed in |
| 401 | `session-locked` | The session locked for inactivity (roadmap 1.5 PR 3a): every route but `GET auth/session`, `POST auth/reauthenticate`, the antiforgery token and sign-out, answered before anything else (`agency-changed` included); `SessionStateMiddleware` |
| 401 | `reauthentication-required` | An administrator's change (`[PrivilegedFunction]`, or a setting that decides sign-in, access or the audit log) when the password was given longer ago than the agency's `PrivilegedReauthenticationMinutes` (roadmap 1.5 PR 7b): nothing was done; `POST auth/reauthenticate` with the password, then the same request again, which the React client does by itself (`unwrap`). `ReauthenticationBehavior`. A new command that needs a permission of `PrivilegedPermissions.All` carries the attribute (`PrivilegedFunctionCoverageTests`) |
| 403 | `forbidden`, `module-switched-off`, `mfa-required`, `password-change-required`, `own-password-reset`, `own-authenticator-reset`, `DemoAccount` | `AuthorizationBehavior` (and a lock takeover the agency's `LockTakeoverRoles` does not allow); an administrator's reset of their own password from user administration (classic B1a, with `setPasswordPath`) or of their own authenticator app (classic B1b, with `mfaPath`); a demo account's reset, deactivation, deletion, e-mail change or role change while the demo runs (`DemoAccount`, the owner's rulings); in user administration, a role the caller cannot give, and the deactivation or deletion of their own account or of a user who holds more (`forbidden`, roadmap 1.3 PR 7b), and a role taken away from or a reactivation of such a user (1.3 PR 7b-2); the request's module is switched off for the agency (403, not 404: the route and records exist, and the refusal is the agency's configuration, which its users may know); a session without a second factor; an account that must set a new password first (roadmap 1.5 PR 6b-1: its sign-in, and every route but the exempt ones) |
| 404 | `not-found` | `ApiProblems.NotFound("incident")` (scope "agency"), `NotFound("name", "jurisdiction")` for the shared indices, or a handler's "Name record not found.", whose first word (or "Property item", "Protection order", "Person link", "Status entry", "Picklist item") gives the record and the scope (a vehicle, its plate or person link, a nickname: "jurisdiction"); a NIBRS submission's item that is not in the submission the route names (`NibrsSubmission.ItemNotFoundCode`, 1.15 PR 6a); an attachment withheld by the pseudonym rule or not served (`attachment-withheld`, `attachment-unavailable`: logged and on the audit row, never sent, 1.8 D12, D18) |
| 404 | `nibrs.texas.unavailable` | The Texas DPS NIBRS segments (`/incidents/{id}/nibrs/texas/...`) for an agency whose state has no addendum (`TexasNibrsAvailability.UnavailableCode`, roadmap 1.2): they do not exist for it |
| 408 | `upload-timeout` | An attachment upload whose body was still arriving after `Attachments:UploadTimeoutSeconds` (900 by default, 1.8 A6): refused with no audit row, so slow clients cannot hold the host's upload places |
| 409 | the domain's `record.lock*` code | A lock refusal, with `lockedBy` and `canTakeOver` when another user holds it, and `takenOver` when the caller's own lock was taken over |
| 409 | `record.lock.takeover.conflict` | A lock takeover that lost a race with another takeover or a save |
| 409 | `concurrency` | `DbUpdateConcurrencyException` |
| 409 | `agency-changed` | `X-Active-Agency` names another agency than the session works in (`ApiActiveAgencyFilter`, classic B0 D12): nothing ran, and a client never replays it |
| 409 | `last-administrator` | A change that would leave an agency with no administrator on some day from today on, with `date`, the first of them (`LastAdministratorRefusedException`, roadmap 1.3 PR 7b and 1.3R PR 5b): a role taken away, ended, revoked or cancelled, an account deactivated, deleted or taken out of the agency, or a role's grants changed, reset or imported. Nothing changed |
| 409 | `configuration-changed` | A configuration import whose agency, or its region's settings, changed after its preview (`ImportAgencyConfigurationCommand.ConfigurationChangedCode`) |
| 409 | `evidence-defaults.changed` | Two seeds of the evidence defaults at once (`EvidenceDefaults.ChangedMeanwhileCode`): seed again |
| 409 | `evidence.disposition.terms-changed` | The act names an earlier version of a disposition request's terms than the one in force (`EvidenceDispositionCodes.TermsChanged`, roadmap 1.11 PR 5a-1): read the request again |
| 409 | `evidence-inventory.open` | A count of the location, or of one above or beneath it, is already open (`EvidenceInventoryCodes.AlreadyOpen`, roadmap 1.11 PR 6); it does not say of which kind |
| 409 | `name.possible-duplicate`, `name.duplicate-blocked` | The name duplicate check (issue #128), with `matches`, `blocked`, `reasonRequired`, `reasonMissing` |
| 409 | `location.possible-duplicate` | The location duplicate check (roadmap 1.12 PR 4b) on a create or a save that sends `checkMatches`, with `matches` |
| 409 | `area.version-not-draft`, `area.version-date-taken`, `area.version-replaces` | An area version somebody put in force meanwhile, which is not activated again or deleted; a second version of one date without `replacesVersionId`, or with another version's (roadmap 1.12 PR 5a): read the versions again |
| 409 | `property.possible-duplicate` | The property item duplicate check (1.10, D9), with `matches`, `reasonRequired`, `reasonMissing` |
| 409 | `vehicle.possible-duplicate` | The vehicle duplicate check (1.9, D10) on a create, a VIN change or a restore, with `matches`, `blocked`, `vinIndexed`, `reasonRequired`, `reasonMissing` |
| 409 | `report.possible-duplicates` | Every duplicate question of a whole new report at once (`ReportPossibleDuplicatesException`, 4.13 PR 9a), with `place`, `people`, `reports`, `property` and `vehicles` (the last two since PR 9b), each question in its single check's shape |
| 409 | `report.already-started` | A start key whose report was saved from a request that differed (`ReportAlreadyStartedException`, 4.13 PR 9a), with `incidentId` and `recordNumber`: open that draft and add what it does not hold |
| 413 | `too-large` | A body over the route's `RequestSizeLimit`, which Kestrel applies (the configuration import's 1 MB); the test server does not, so test the endpoint's metadata. An attachment over the host's `Attachments:MaxUploadMegabytes` (the reader stops one byte past it, and answers Kestrel's own refusal of a longer body alike; no audit row) or over the agency's or the demo's limit (the validator's `too-large` error code, audited), both with `errors` keyed `Upload` |
| 415 | `unsupported-media-type`, `attachment-kind-not-allowed` | A body of a type the route does not take (routing's, from `Accepts`); an attachment whose bytes are no kind the agency takes (the validator's error code, audited), with `errors` |
| 422 | `incident.link.voided`, `incident.link.archived` | A link to or from a voided or archived incident (`IncidentLinkRefusedException`, 1.25 PR 8), with `incidentId` and `incidentRecordNumber` |
| 422 | `confirmation-required` | A change to a role, or to the structure (a module, its unit limit, a unit's parent, an assignment, `OrganizationScope`; 1.3R PR 4a), that gives or widens restricted access, or a permission of a module limited to units, without `confirmRestrictedAccess: true` (roadmap 1.3R, R10), with `permissions` naming each and `opens` describing each (`permission`, `area`, `description`, and for restricted access the `reason` it is kept apart, with the law the agency's state has on file): nothing changed |
| 422 | `dps-file-refused` | A DPS import's file that is not the workbook it reads, or holds rows it cannot read, or is far larger than any DPS file once unpacked (`DpsOffenseCodeFileException`, 1.25 PR 14), with the reader's message |
| 422 | `area.import-refused` | A boundary file or address-range table nothing was loaded from (roadmap 1.12 PR 5a), with `problems`: a `number` (the feature or the line) and a `message`, at most a list's worth |
| 422 | `role-retired` | A change to a retired role (roadmap 1.3R, R5): reinstate it first |
| 422 | `evidence.legal-hold` | An act or a print of an evidence item the caller is told of by its tag alone (`tagOnly`, of a report sealed to them: roadmap 1.20), whatever else stands in its way; in a batch it is the item's refusal (`EvidenceItemRules.LegalHoldCode`) |
| 422 | `attachment-limit-reached` | An upload or a restore on a record that holds as many attachments as the agency allows (1.8, D11) |
| 422 | the domain's code, or `refused` | Any other `DomainException`; an `InvalidOperationException` a handler wrote for the user. A citation not ready to issue is `citation.issue.incomplete` with the `problems` that block it; a VIN that fails its checks without a reason is `vehicle.vin-warning` with the `warnings` (codes, never the VIN) |
| 429 | `demo-limit`, `rate-limited`, `audit-lookup-limit`, `search-busy`, `upload-busy`, `download-busy` | The demo quota; the sign-in limit; an identifier lookup in the audit log past the agency's hourly limit for each user, or switched off (1.4 PR 6b2), with `limit` and `retryAfterSeconds`; a third search at once by one user (1.14, A6: `RecordsApi.RateLimitRefusal` words a limiter's refusal by its policy); a third upload at once by one user, or one past the host's (1.8, A6); a second filing packet with its files at once by one user, or a fourth on the host (1.8 PR 7b) |
| 500 | `server-error` | Anything else, logged with the trace id |
| 500 | `attachment-integrity` | A stored file missing, unreadable or not matching its SHA-256 (1.8, D16, A7), found before a byte was sent; the alarm's integrity row is written. Found while it is sent, the response is aborted instead |
| 503 | `audit-unavailable` | A read (view, search, list, print, export, audit read) refused because its access audit row could not be written (roadmap 1.4), or a switch of the session's agency that could not be recorded (nothing changed); the client may retry |
| 503 | `search-timeout`, `search-rebuilding` | A search across indices that ran past its 10-second budget, or met a rebuild of the read models (1.14, A6, `SearchUnavailableException`): never a partial answer |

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
  does, not a business rule: the number itself is still checked by the validator. Since
  1.3 PR 6 (D34) no role saves names without reading them, so a save whose read is refused
  (the name is restricted from the user) is the only case where the mask is not kept: it
  fails the SSN rule, and the client sends the number or leaves it out, which clears it.
  A new endpoint that returns names masks them the same way.
- Every API response is `Cache-Control: no-store` (`ApiErrorMiddleware`): responses carry
  criminal justice information.

## Notes on particular areas

Read `references/areas.md` only when the endpoint is in one of these areas:

- A name's profile (1.25 PR 12a)
- Photos and the licence scan (1.25 PR 12b)
- The name index's tools (1.25 PR 12c)
- Persons on an incident (1.25 slice F)
- Arrests: what a screen sends and reads (1.25 PR 8)
- NIBRS (roadmap 1.2 PRs 6a, 6b and 6c)

## Versioning

`ApiRoutes.V1` is the only version. A breaking change (a removed or renamed field, a
changed meaning, a new required field, a changed status code) gets a new group beside
`v1` (`ApiRoutes.cs`), and the old group keeps working until its clients have moved.
Adding an optional field, a new route or a new error code that existing clients can
treat as an unknown 4xx is not breaking.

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
