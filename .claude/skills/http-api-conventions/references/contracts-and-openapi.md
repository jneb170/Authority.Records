# HTTP API: contracts, OpenAPI and the TypeScript types

Moved out of `SKILL.md` so a session reads them only when it adds or changes a request or response record in
`ApiContracts.cs`, or the OpenAPI document or its generated TypeScript types. The general rules in `SKILL.md`
apply to all of them. The section names are unchanged.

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
  `date-time` format: a client must not read them as an instant in its own zone. A field
  that is a time on the agency's clock rather than the record's (a report's window, such as
  `DailyActivityDto.from` and `.to`) goes in `RecordsApi.AgencyWallClockResponseFields`
  instead, whose description names the agency's time zone.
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
- **A choice that changes what is recorded is required.** A non-nullable enumeration left out of a body binds as its first
  value, so where that would record something else (a closing's kind, a service's method, an outcome, a warrant's level
  and extradition) the request record marks it `[property: JsonRequired]`: left out, the body is a 400 `bad-request`
  and nothing is recorded (`WarrantApiEndpoints`, 1.16 PR 4). A field the validator already refuses when empty (a GUID,
  a date) needs no mark.
- **Paging.** Lists answer `PagedResult<T>` (or `IncidentsPage`) from the list page's own
  query, with `page` (1-based; past the last returns the last), `pageSize` (default
  `ListPaging.DefaultPageSize`, over `ListPaging.MaxPageSize` is a 400 from the query's
  validator) and `sort`/`descending` from the list's sort-field constants. Never add an
  unpaged list endpoint. The search across indices (`POST /search`, 1.14) is not a list: one
  kind is paged with the same `page` and `pageSize`, but a page past the last is empty, and the
  group's `count` says how many there are.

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
  client's type is `never`. One schema per status: a second `.Produces` for the same status replaces the first in the
  document, so a create that may answer less (the record number alone, for a writer who cannot read) declares its full
  answer and says so in its description (`WarrantApiEndpoints`, 1.16 PR 4). `OpenApiContractTests` fails when an operation has no success response, or a 200 or
  201 with no schema. Numbers are described as numbers only (the schema transformer in `RecordsApi.AddRecordsApi`), although
  the server still reads a number sent as a string.
- **Who a record names.** `GET /api/v1/users/display-names?ids=` (`GetUserDisplayNamesQuery`, `records.read`)
  names the users a record shows (created by, changed by, lock holder): users in the caller's jurisdiction only,
  by name only, never the e-mail the Blazor lookup falls back to. Lists and DTOs carry user ids, not names.
- **Settings that are not for every role** get a route behind the permission the pages ask: the Google Maps key is
  `GET /api/v1/locations/map-settings` (`location.read`, as the location pages and search are), not on
  `/agency/settings`, which every role reads. The classic home page's activity map, which had its own default, was
  removed in classic retirement A1b; the analytics map reads this answer.
- **Files.** A route that returns a file (a report PDF, a CSV export: `OutputApiEndpoints`) declares it with
  `.Produces(200, typeof(IFormFile), "application/pdf")`, which the document gives as a binary string (`byte[]` would
  read as base64 text), and answers `TypedResults.File(bytes, type, fileName)`, an attachment. One that writes a log
  row is a `POST` with the antiforgery token even though it changes no record. The one exception is the NIBRS submission's
  `GET /nibrs/submissions/{id}/file` (1.15 PR 6a): its first download sets `FileDownloadedAtUtc` (D17), and its
  specification keeps it a `GET`, like the other stored-file downloads (`GET /release-copies/{id}/file`), since that write
  only makes D17's rule stricter, never looser. Their request bodies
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
  A file that travels with typed fields (an attachment, 1.8 D19) is `multipart/form-data` read as it arrives, never
  bound (`IFormFile` binding reads the whole body first): `AttachmentUploadReader` streams the `file` part into the
  upload buffer, hashed on the way and stopped one byte past the host's limit, and takes the text parts in any order.
  The route's `RequestSizeLimit` is the host's file limit plus the form's overhead, it reads no agency setting (the
  agency's limits are the validator's, audited), and its only refusals are at the transport with no audit row: the
  form (400 `invalid-upload`), the host's limit (413), its rate limiter (429) and the time the body has to arrive (408). `.Accepts<AttachmentUploadForm>`
  describes the form in the OpenAPI document (a class used for nothing else) and makes routing answer 415 for another
  `Content-Type`; `.DisableAntiforgery()` leaves the check to `ApiAntiforgeryFilter`, which refuses a missing header
  before the body is read (1.8, A5).
- **Client settings.** A setting a screen needs (a timeout, a format, a required-field list) is added to
  `GetClientSettingsQuery`, read by `GET /api/v1/agency/settings`, with its code default, not given its own route. The one exception is a value that changes with the clock: a maintenance notice (`GET /agency/maintenance-notice`, roadmap 2.9; `GET /installation/maintenance-notice`, 1.6) has its own route so it can be read fresh on a short cache, not with the 5-minute client settings.
