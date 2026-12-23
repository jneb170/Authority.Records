# UI host (`Modules.Records.UI`)

Detail moved from `ARCHITECTURE.md` on 12 December 2026, its text unchanged except that a "see … above/below" now names the file it points to: the UI host: its service layer, tenant provider, pages and components (the HTTP API and the React front end have their own files, named in `ARCHITECTURE.md`). `ARCHITECTURE.md` is the map; it keeps every heading below with a pointer to it here. A feature's own detail goes in its specification's "As built" section and the area map (`Documents/area-maps/`); this file records the parts below as they stand.

## Project: `Modules.Records.UI`

Server-hosted Blazor UI. `Program.cs` uses `AddRazorComponents().AddInteractiveServerComponents()` and maps the app with `MapRazorComponents<App>().AddInteractiveServerRenderMode()`.

### Service Layer (`Services/`)

Thin wrappers around MediatR `ISender`. Blazor components never reference MediatR or command/query types directly — they call through service interfaces.

| Service | Key operations |
|---|---|
| `CitationService` | GetByRecordNumber, GetIssueProblems, GetChargeStatute, GetPrintNotices (what the Texas citation PDF reads; the rest went with the classic citation page in B6) |

There is a service for each other area the classic pages and the server's prints still use too (locations and picklists for the Texas citation PDF, agency configuration, administration), under `Services/`; the record services (incidents, arrests, names, narratives, charges, mugshots) went with the last classic record page in B11.

### Tenant Provider (`BlazorTenantProvider`)

Overrides `HttpTenantProvider` for pages and interactive server circuits (requests under `/api` keep `HttpTenantProvider`, and those under `/api/v1/systems` get `SystemsTenantProvider`; see `.claude/skills/http-api-conventions/references/as-built.md`). During SignalR-driven component interactions, `IHttpContextAccessor.HttpContext` can be `null`. `BlazorTenantProvider` falls back to `AuthenticationStateProvider` to read claims when the HTTP context is unavailable.

### Pages


#### Removed pages and their addresses (`Endpoints/ClassicRedirects.cs`)

The classic pages the React app replaced are removed (`Documents/classic-retirement-plan.md`; A1: the home page, and the incident, arrest and citation lists and create forms; A2: the location list and create form, the case list and the name create form; B17: the case page; B1: the Users page, `/admin/users`, under `admin.users`; B3: the five Relationships pages, to `/app/{area}/by-number/{n}/relationships`; A4: the location page; B4: the incident page, to `/app/incidents/by-number/{n}`; B5: the two Picklists pages, to `/app/admin/picklists` and `/app/admin/picklists/{type}`, under `admin.picklists`, and the Charges page, to `/app/admin/charges`, under its one policy met by `charge.seed` or `admin.charges`; B6: the citation page, under an incident or not, and its Texas print page, to `/app/citations/by-number/{n}`, under `citation.read`; B8: the name list, to `/app/names`, and the name page, to `/app/names/by-number/{n}`; B9: the possible duplicate queue and the merge page, to `/app/names/duplicates` and `/app/names/merge`, under `name.merge`, the merge page's `first` and `second` passed on; B10: the name print page, to `/app/names/by-number/{n}`, under `name.read` and `records.print`; B11: the arrest page, under an incident or not, to `/app/arrests/by-number/{n}`, under `arrest.read`, the last classic record page). Each removed route stays mapped as a GET and HEAD endpoint that answers 302 with `no-store` to its fixed `/app/…` screen, keeping the request's path base, writing a route value only as the number its `long` constraint admitted (or, for the one text value a row names in `Words`, the picklist page's type, only as a short word, anything else landing on the row's other target) and passing on only the query parameters its row lists (`issued` on `/citations`, `queue` on `/cases`), and only as a short word, or writing a switch its row maps as the React screen's own with a fixed value (the incident page's `?autoModify=true`, read as the page bound it, becomes `?edit=1`, which the React route carries to the incident's address and opens editing through Modify, an approved report asking why first as the page did; the arrest page's becomes `?modify=1`, which the arrest's `by-number` route carries on the same way). A row keeps the page's permission policies: a signed-out visitor is sent to sign in and returns through it, and a signed-in user the page refused is refused the same way by `PageRefusalResultHandler`, with a `Denied` row naming the row by method and route template (and the incident, for the nested create forms; a Relationships row names each record number by its type, `ArrestRecordNumber` and the like, so its refusal names the record first and then the incident it was reached through, as the page's did). The nested create forms (`/incidents/{n}/arrests/create`, `/incidents/{n}/citations/create`) go to the incident (`/app/incidents/by-number/{n}`), or to the plain create form for a caller without `incident.read`, chosen from the caller's permissions, never from a record. The case page (`/incidents/{n}/case`) goes to `/app/cases/by-incident/{n}`, which reads the incident and its case and replaces itself with the case's address; its row calls the number `IncidentRecordNumber`, so a refusal names the incident as the page's did. The site's root, the location list and page, the name list and page and the name and location Relationships addresses ask only for a signed-in user, as their pages did (the React routes then ask for `name.read` or `location.read` and `records.read`). The root, where every sign-in without a return address lands, sends a holder of `super.jurisdictions` (the Super role alone) to `/super/jurisdictions`, as the classic layout did, and everyone else to the React app's start (`/app/start`: the home page, or the starting screen they have, roadmap 3.11 PR 11). No lookup and no MediatR request; the owner keeps the table indefinitely. The classic pages left (administration and Super) navigate to the React app only by links, which the browser loads from the server; the helper that loaded a navigation in code from a record page (`Helpers/ClassicNavigation.cs`, with `LeaveAfterRender`) went with the arrest page in B11. `ClassicRedirectTests` and `ClassicRedirectRolesBaseline.tsv` (in `PagePermissionBaselineTests`) pin the behaviour and the roles.

#### `IncidentDetails.razor`

Removed in classic retirement B4, with the components only it used (its NIBRS section and Texas panels, the review panel and the narratives' supplement review actions, the case panel, the persons section and the duplicate warning) and their UI services. The incident is the React screen (`web/src/features/incidents/`, `Documents/specs/web-incidents.md`); `/incidents/{n}` redirects to `/app/incidents/by-number/{n}` under `incident.read` (above). `NibrsReportStatusPanel` went with the classic arrest's NIBRS section in B11.

#### Cases

The case queues and the case file are React screens (`/app/cases`, `/app/cases/$caseId` and `/app/cases/by-incident/$recordNumber`, `web/src/features/cases/`; specification `Documents/specs/web-cases.md`): the classic list went in classic retirement A2 and the classic case page (`/incidents/{n}/case`, a redirect now) in B17, once the React Close step offered "Cleared by exceptional means" and the reopened case said the incident is still cleared. On the React incident, `IncidentCaseCard` shows the case and opens the case file (the classic incident page's `CasePanel` went with it in B4).

#### Names

`NameList` and `NameDetails` were removed in classic retirement B8 (B8d), with the components only they used (`NameProfilePanel`, `NameMergeHistory`, `NameLinksPanel`, `NameProtectionOrders`, `ExportCsvButton`, `ListLockCell`), `EditNameViewModel`, `NameProfileService` and the `INameService` and `INameIndexReviewService` methods only they called; the name list and name are React screens (`web/src/features/names/`, `Documents/specs/web-names.md`). A signed-in user without `name.read` no longer leaves a `Denied` row there (the pages' requests were refused and recorded; the React screens answer "Page not found" without asking), as for the location page in A4. The duplicate queue (`NameDuplicates`) and the merge page (`NameMerge`) went in B9, with the `INameIndexReviewService` methods only they called (the nickname ones stay); the print page stays classic until B10.

#### `ArrestDetails.razor` / `CitationDetails.razor`

`CitationDetails` and its print page `CitationTexasPrint` were removed in classic retirement B6 (B6b), with the two correction components only they used and the `ICitationService` methods only they called (the service keeps what the Texas PDF reads); the citation is the React screen (`web/src/features/citations/`, `Documents/specs/web-citations.md`), and `/citations/{n}/texas-pdf` stays. `ArrestDetails`, the last classic record page, was removed in B11 (B11b), with the components only it used (its NIBRS section and report status panel, the warrant line, the record action bar, the charges, narratives and mugshot sections, the name, incident, location and charge search modals, the form field components and the list pager among them), the UI services only it called (`IArrestService`, `IIncidentService`, `INameService`, `IChargeService`, `INarrativeService`, `IMugshotService`, `INibrsReportService`, `IArrestNibrsService`, `IRecordLockService`, whose lock-loss codes moved to `ApiRecordWrites`, `IRecordOutputService`, `FragmentLanding`, `IGoogleMapsInterop` with `googleMaps.js`, and `fileDownload.js`) and the `app.css` rules only they used; the arrest is the React screen (`web/src/features/arrests/`, `Documents/specs/web-arrests.md`). No classic page left has a record's number in its address.

### Components (`Components/`)

| Component | Responsibility |
|---|---|
| `ConfirmDialog` | Modal confirmation dialog with `OnConfirm` / `OnCancel` callbacks |
| `NavMenu` (in `Shared/`) | Sidebar navigation in collapsible sections; each section and link is shown only if the user holds the permission it needs |
| `RedirectToLogin` | Renders nothing; navigates to `/account/login` when the user is not authenticated |

The folder holds the administration pages' other components (the audit viewer and integrity panel, the configuration transfer and print logo panels and others); the record pages' went with them (B4 to B11).
