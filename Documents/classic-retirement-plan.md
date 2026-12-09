# Retiring the classic Blazor pages

Written 9 December 2026, on the owner's decision (about 17:25 UTC): everything is in the React app (`web/`, served at
`/app/`); stop maintaining classic pages and remove them as soon as practical. This is an inventory and a plan. No code
changes. Method: `@page` directives under `Modules.Records.UI` (46 pages in 46 `.razor` files), the React routes in
`web/src/features/*/routes.tsx`, the header comments of each React screen (they say what "stays on the classic page"),
`grep` for dependents. Where parity rests on a comment rather than a read of the screen it says **verify**.

## Counts

| Disposition | Pages |
|---|---|
| REMOVE (React has parity; redirect) | 14 |
| PORT-THEN-REMOVE | 30 (five of them are one port, the Relationships screen) |
| KEEP-ON-SERVER | 2 `.razor` pages, plus 8 Razor Pages (`.cshtml`) that are not `@page` components (below) |

## Inventory

Permissions are the `Permissions.*` policy on the page's `[Authorize]`; "also" are `HasPermission` checks inside.
Dependents: **A11Y** `scripts/demo-browser/a11y.js` list, **SMOKE** `smoke.js` list, **NAV** `Shared/NavMenu.razor`,
**BASE** `PagePermissionBaselineTests` + `PageRefusalTests` (every page; see Risks), **RL** React links to the classic URL.
Sizes S/M/L are for the port, not the removal.

### Home, errors, account

| Page (route) | What it does | React parity | Permissions | Depends on it | Disposition |
|---|---|---|---|---|---|
| `Index` (`/`) | Classic home: counts, feed, map, area links | Full: `features/home` at `/app/`. Counts, feed, map dropped by decision (`e2e/home.spec.ts`) | policies per link, no page policy | A11Y, SMOKE, NAV brand, sign-in landing (`check-deploy.js` still tolerates it) | REMOVE, `/` redirects to `/app/` |
| `NotFound` (`/Error/404`) | 404 page for unmatched routes | None needed | anonymous | SMOKE (`/does-not-exist` must 404) | KEEP-ON-SERVER: a status page the host serves for any path; rewrite as a static or Razor page, not a Blazor component |
| `Account/ChangePassword` (`/account/change-password`) | Own password change | None | `[Authorize]` | A11Y, SMOKE, `Account/*` tests; packets 1.5-pr6a, 6b | KEEP-ON-SERVER: an authentication flow, with sign-in, 2FA and logout. Becomes the Razor Page `/account/set-password` that packet 1.5-pr6b already specifies (S) |

### Incidents, arrests, citations, cases

| Page | What it does | React parity | Permissions | Depends on it | Disposition |
|---|---|---|---|---|---|
| `IncidentList` (`/incidents`) | Search, list, delete list | Full (`IncidentListScreen`) | IncidentRead; also IncidentWrite, IncidentDelete, ArrestRead | A11Y, SMOKE, NAV, BASE, **`check-deploy.js` step "incident list" drives it** | REMOVE (rewrite check-deploy first) |
| `IncidentCreate` (`/incidents/create`) | New report | Full (`IncidentCreateScreen`, duplicate check) | IncidentWrite | A11Y (with charge dialog), BASE | REMOVE |
| `IncidentDetails` (`/incidents/{n}`) | Report editor under lock | Partial: NIBRS arrestees, Texas segments (family violence, drug seizure, sexual assault) and report status stay classic (`IncidentScreen.tsx:4`, `NibrsSection.tsx:525`) | IncidentRead; also IncidentArchive, IncidentDelete, ArrestRead/Write, CitationRead/Write, CaseRead | A11Y x4, SMOKE, BASE, RL x3, `Nibrs/*` bUnit (8 files), `check-deploy.js` | PORT-THEN-REMOVE, L: the three NIBRS panels. Overlaps packet 1.15-pr8 |
| `IncidentRelationships` (`/incidents/{n}/relationships`) | Record graph | None; React links here (`IncidentScreen.tsx:888`) | IncidentRead | A11Y, RL | PORT-THEN-REMOVE (shared, see below) |
| `ArrestList` (`/arrests`) | List | Full | ArrestRead; also ArrestWrite | A11Y, SMOKE, NAV, BASE | REMOVE |
| `ArrestCreate` (`/arrests/create`, `/incidents/{i}/arrests/create`) | New arrest, optionally on an incident | Full (`ArrestCreateScreen`); incident-scoped form needs a redirect with its query string | ArrestWrite; also IncidentRead | A11Y, BASE, RL (`ArrestCreateScreen.tsx:424`) | REMOVE |
| `ArrestDetails` (`/arrests/{n}`, `/incidents/{i}/arrests/{n}`) | Arrest editor under lock | Partial: re-copy the snapshot, mugshot add/remove (`ArrestScreen.tsx:4`), and the arrestee NIBRS section (`ArrestNibrsSection`, `ArrestDetails.razor:773`; no NIBRS code in `web/src/features/arrests/`, confirmed by review) | ArrestRead; also ArrestWrite, ArrestDelete, IncidentRead | A11Y x2, SMOKE, BASE, `ArrestNibrsSectionTests` | PORT-THEN-REMOVE, M (L with the NIBRS section) |
| `ArrestRelationships` | Graph | None | ArrestRead | RL | PORT-THEN-REMOVE (shared) |
| `CitationList` (`/citations`) | List | Full | CitationRead; also CitationWrite | A11Y, SMOKE, NAV, BASE | REMOVE |
| `CitationCreate` (`/citations/create`, `/incidents/{i}/citations/create`) | New citation, optionally on an incident | Full (`CitationCreateScreen`); `LinkedRecordsSections.tsx:223` still links the classic form | CitationWrite; also IncidentRead | A11Y, BASE, RL | REMOVE |
| `CitationDetails` (`/citations/{n}`, `/incidents/{i}/citations/{n}`) | Citation editor, corrections | Partial: charges and incidents are changed on the classic page (`CitationScreen.tsx:1-6`); print is classic | CitationRead; also CitationWrite, CitationDelete, IncidentRead | A11Y x2, SMOKE, BASE, RL, `e2e/citations.spec.ts:80` asserts the classic link | PORT-THEN-REMOVE, M |
| `CitationRelationships` | Graph | None | CitationRead | RL | PORT-THEN-REMOVE (shared) |
| `CitationTexasPrint` (`/citations/{n}/texas-print`) | Printable Texas citation form (two sizes) | None; packet web-citations-pr8 queues it | CitationRead | `CitationDetails` Print button; `Pages/Citations/TexasCitationPdf.cshtml` and `Printing/CitationTexas*` stay | PORT-THEN-REMOVE, M |
| `CaseList` (`/cases`) | Queues with counts, My tasks | Full (`CaseListScreen`) | CaseRead + IncidentRead; also CaseSupervise | A11Y, NAV, BASE | REMOVE |
| `CaseDetails` (`/incidents/{n}/case`) | The case: tasks, activity, screening, filings | Likely full: `CaseSteps` and `api.ts` have assign, status, close, screen, task, filing and Log activity; `CaseScreen` header says "read only" but is stale. **Verify** the clearance logic (`CaseDetails.razor:203,1449`) is in React; `/cases/by-incident/{n}` exists; a visible "Open in the classic view" link to delete (`CaseScreen.tsx:153`) | CaseRead + IncidentRead; also CaseSupervise, IncidentClear, ArrestRead | A11Y x2, BASE, RL, packet PDF `FilingPacketPdf.cshtml` stays | REMOVE (after the verify) |

### Names and locations

| Page | What it does | React parity | Permissions | Depends on it | Disposition |
|---|---|---|---|---|---|
| `NameList` (`/names`) | Search | Partial: search by driver's licence number is classic (`NameListScreen.tsx:341,466`) | No page policy: bare `[Authorize]` from `_Imports.razor`; read is enforced in the requests (confirm where); also NameWrite | A11Y, SMOKE, NAV, BASE, RL | PORT-THEN-REMOVE, S |
| `NameCreate` (`/names/create`) | New name, search before create | Full (`NameCreateScreen`, licence scan) | NameWrite | A11Y, BASE, `DriversLicenseScanPanelTests` | REMOVE |
| `NameDetails` (`/names/{n}`) | Master name profile | Partial: profile items, merge history, links, relationships, print, photo add/make-primary/remove (`NameScreen.tsx:3-4`) | No page policy (bare `[Authorize]`); inside: NameWrite, NameDelete, NameMerge | A11Y x3, SMOKE, BASE, `ClassicNamePageAuditTests`, `NameProtectionOrdersTests`, `ActiveWarrantsLineTests` | PORT-THEN-REMOVE, L |
| `NameDuplicates` (`/names/duplicates`) | Possible-duplicate review | None; API exists (`NameIndexApiEndpoints`: `/names/duplicates`, dismiss, reopen, scan) | NameMerge | A11Y, NAV | PORT-THEN-REMOVE, M |
| `NameMerge` (`/names/merge`) | Merge two names | None; API exists (`/names/merge-preview`, `/names/merge`, unmerge). React links it (`NameScreen.tsx:845`) | NameMerge | RL | PORT-THEN-REMOVE, M |
| `NamePrint` (`/names/{n}/print`) | Printable name sheet | None; React links it (`NameScreen.tsx:838`) | NameRead + RecordsPrint | RL, `Printing/*` | PORT-THEN-REMOVE, M |
| `NameRelationships` | Graph | None | no page policy (**verify**) | RL | PORT-THEN-REMOVE (shared) |
| `LocationList` (`/locations`) | Search | Full | No page policy (bare `[Authorize]`; the list's `AuthorizeView` uses LocationRead); also LocationWrite | A11Y, SMOKE, NAV, BASE | REMOVE |
| `LocationCreate` (`/locations/create`) | New location | Full (`LocationNewScreen`) | LocationWrite | A11Y, BASE | REMOVE |
| `LocationDetails` (`/locations/{n}`) | Location editor under lock | Full except the related-records link (`LocationScreen.tsx:347`); the screen also shows an unconditional "Open in the classic view" link (`:352-354`) to delete | no page policy (**verify**); also LocationWrite, LocationDelete | A11Y x2, SMOKE, BASE, RL (`nameCards.tsx:243`, `LocationScreen.tsx:347,352`); packets 1.12-pr2, 3, 10 | REMOVE once the Relationships screen exists |
| `LocationRelationships` | Graph | None | no page policy (**verify**) | RL | PORT-THEN-REMOVE (shared) |

**Relationships (five pages, 16 to 29 lines each, all wrappers of `RecordRelationshipsPanel`)** are one port: one React
screen over `GetRecordRelationshipsQuery`, whose DTO still carries the classic address in `navigationUrl` (packet
1.25-pr13). Size M, one PR. **Names and locations have no `by-number` React route** (`routes.tsx` lists `/names/$nameId`,
`/locations/$locationId` only), so a redirect from `/names/{recordNumber}` needs one added: S, in the first names port.

### Administration and super

| Page | What it does | React parity | Permissions | Depends on it | Disposition |
|---|---|---|---|---|---|
| `Admin/Users` | Accounts, roles, resets, lockouts | None (`api/users.ts` reads only) | AdminUsers | A11Y, NAV, packets 1.3-pr7, 1.3R-pr8a, 1.5-pr6b, 7b, 8; `AgencySetupScreen.tsx:581` links it | PORT-THEN-REMOVE, L (access, passwords, 2FA) |
| `Admin/Roles` | Role permissions per agency | None; API exists (`RoleApiEndpoints`) | AdminRoles | NAV, `RolesPageScopeTests` | PORT-THEN-REMOVE, M: packet 1.3R-pr6 already does it |
| `Admin/Agencies` | Agency list, edit, set up | Partial: guided setup `/app/agencies/setup` only | AdminAgencies; also AgencySetUp | A11Y, NAV, `AgencySetupScreen.tsx:190,584` | PORT-THEN-REMOVE, M |
| `Admin/Configurations` | Agency settings, print logo, transfer | None; API exists (`ConfigurationApiEndpoints`) | AdminConfig | A11Y, SMOKE, NAV, `ConfigurationsPrintSectionsTests`, `AdministrativePanel.tsx:131` | PORT-THEN-REMOVE, L (settings catalogue is large) |
| `Admin/HotkeySettings` | Agency shortcut defaults | Partial: a user's own shortcuts `/app/settings/shortcuts` | AdminConfig | A11Y, NAV | PORT-THEN-REMOVE, S |
| `Admin/LocationSettings` | Location index settings | None | AdminConfig | A11Y, NAV | PORT-THEN-REMOVE, S |
| `Admin/NameIndexSettings` | Match thresholds | None; API exists | AdminNameIndex | A11Y, NAV | PORT-THEN-REMOVE, S |
| `Admin/Nicknames` | Nickname pairs | None | AdminNameIndex | A11Y x2, NAV | PORT-THEN-REMOVE, S |
| `Admin/PicklistTypeList`, `Admin/PicklistItems` | Picklists | None in admin (React reads them); API exists | AdminPicklists; AdminCodeTables | A11Y, NAV, `PicklistAdminMetadataTests` | PORT-THEN-REMOVE, M (one PR, both pages) |
| `Admin/Charges` | Charge catalogue, DPS import, seed | None; picker only; API partial (packet 1.25-pr14) | ChargeSeed or AdminCharges | A11Y, NAV, `AdminChargesPageTests` | PORT-THEN-REMOVE, M |
| `Admin/Logs` | Audit log, integrity panel | None; API exists (`AuditApiEndpoints`, 1.4 PR 6) | AuditRead | A11Y x3, NAV, `AuditLogViewerTests`, `AuditAlertBannerTests` | PORT-THEN-REMOVE, M (audit) |
| `Admin/ReadModelRebuild` | Rebuild projections | None | AdminMaintenance | A11Y, SMOKE, NAV | PORT-THEN-REMOVE, S (owner question 2) |
| `Admin/TestDataGeneration` | Demo-only fake data | None, none wanted | DemoTestData | A11Y, SMOKE, NAV, `FakeNameGenerator` | REMOVE with no port (owner question 1) |
| `Super/Jurisdictions`, `Super/JurisdictionAdmins` | Jurisdictions and their admins | None | SuperJurisdictions | NAV | PORT-THEN-REMOVE, M (one PR, access) |
| `Super/Logs` | Cross-agency audit | None | SuperAuditRead | NAV | PORT-THEN-REMOVE: same screen as `Admin/Logs` (audit PR) |

### Stays on the server (not `@page` components)

`Account/Login`, `LoginMfa`, `Mfa`, `Logout`, `AccessDenied`, `Error`, `Citations/TexasCitationPdf`,
`Cases/FilingPacketPdf` (all `.cshtml`). Sign-in, second factor and sign-out must render with no script, and the two
PDFs are server renderers that the React print buttons call. Also kept: `HealthEndpoints`, `MugshotEndpoints`,
`WebAppEndpoints` (the `/app` fallback), `/api/v1`.

## Dependencies that move with the pages

- **`check-deploy.js`** gates deploy and rollback. Its steps "incident list" and "incident {n}" drive the classic
  `/incidents` and `table tbody tr td a[href^="/incidents/"]`, and wait for the heading "Incident Report". Rewrite for
  `/app/incidents` first; it is a precondition of the first removal.
- **`a11y.js` `DEFAULT_PAGES`** has about 50 classic entries (lines 66 to 95) and `smoke.js` 20. Each removal deletes the
  entry and checks the React equivalent exists in the `/app` block. Only `/account/*`, `/Account/Login` and the 404 stay.
- **`web/src/layout/navigation.tsx`** has about 14 entries that point at classic routes (`/names/duplicates`, `/admin/picklists`, `charges`, `configurations`, `read-model-rebuild`, `agencies`, `users`, `roles`, `hotkeys`, `nicknames`, `name-index-settings`, `location-settings`, `logs`). Each port repoints its own entry to the React route.
- **React links to classic URLs** (listed in the table under RL, plus `CaseScreen.tsx:153`, `AgencySetupScreen`, `SignInScreen`):
  each port removes its own link; the redirects cover the rest and the cleanup PR deletes the rest.
- **Redirect table** needed: `/incidents/{n}` to `/app/incidents/by-number/{n}`, `/incidents/{n}/case` to
  `/app/cases/by-incident/{n}`, `/arrests/{n}`, `/citations/{n}` (and the nested `/incidents/{i}/arrests/{n}` forms) to
  their `by-number`, `*/create` to `*/new` keeping `?autoModify=true` as the React parameter (arrests `?modify=1`, `arrests/routes.tsx:58`; incidents `?edit=1`, `incidents/routes.tsx:37`; verify citations, names, locations before A1), `/admin/*` to `/app/admin/*`.
  Names and locations need `by-number` routes first.
- **bUnit and UI tests** (`Modules.Records.UI.Tests`, 20 files use bUnit): `Nibrs/*` (8: incident and arrest NIBRS panels),
  `Admin/*` (viewer, banner, configurations, roles), `Charges/*`, `Names/*` (4), `Authorization/Page*` tests,
  `Navigation/NavMenuAuthorizationTests`, `Accessibility/*`, `Lists/*`, `Architecture/UiDataAccessArchitectureTests`,
  `Account/PageRefusalAuditRecorderTests`. Each either moves to Vitest/Playwright for the React screen or stays as it tests
  server code (see Risks).

## Blazor-only code that dies with the pages

Dead when the last page goes (a service stays if `Api/` or a `.cshtml` page still calls it; check each by `grep -w`, most
`Api/` hits today are doc comments naming the service):

- Host: `App.razor`, `Routes.razor`, `Shared/` (`MainLayout`, `NavMenu`, `NotFoundLayout`, `KeyboardShortcutHandler`,
  `ApplicationActivityHandler`), the `_blazor` hub and `AddRazorComponents`/interactive server wiring in `Program.cs`.
- All 80 or so `Components/*.razor` (pickers, modals, panels, `NameProfilePanel`, `AuditLogViewer`, NIBRS panels, ...),
  `ViewModels/`, `Helpers/` (`Debouncer`, `ListPageSizePreference`, view-state helpers), `Interop/`, most of `wwwroot/js`, `wwwroot/css`.
- Circuit plumbing: `BlazorTenantProvider`, `BlazorCurrentUserContext`, `CircuitRequests` (the counting `ISender`),
  `RevalidatingIdentityAuthenticationStateProvider`, `UiAuditOrigin`, `RecordLockService` circuit cleanup,
  `KeyboardShortcutService`, `FragmentLanding`, `AuditStatusState`.
- UI services under `Services/` (about 40: `IncidentService`, `NameService`, `AdminService`, ...) that only wrap MediatR for pages.
  Likely survivors: `AgencyClock`, `ActiveAgencyContext`, `AgencyMembership`, `RecordOutputService` (if the print API uses it), mugshot handling.
- Tests of the above, `PageRolesBaseline.tsv`, `PageRefusal*`.

## Packets to rewrite

29 of the 101 files in `Documents/build-packets` mention a `.razor` file or "classic page". Not queued for change
(React-only already or only prose): 1.8-pr4a, 1.8-pr6, 1.20-pr11, 1.12-pr3, 1.12-attack-notes, README, 1.25-pr13 prose.

| Packet | Classic part today | To become React-only it needs |
|---|---|---|
| 1.3R-pr6 (roles screens) | Deletes `Roles.razor`, repoints NavMenu link | Drop the NavMenu line; add `/admin/roles` redirect; keep the delete |
| 1.3-pr7, 1.3R-pr8a | Edit `Users.razor` (`SaveUserAsync`, role toggles) | Re-aim at the React Users screen (port B2); until then they would edit a page that is about to go |
| 1.3R-pr8b | `MainLayout.razor` role label | Drop the classic header edit; the React shell shows roles |
| 1.3R-pr9 | `Agencies.razor` calls `SetUpAgencyCommand` | Drop the page mention; the new parameters go last anyway |
| 1.5-pr3a, 3b, 7a | `SessionLockHandler.razor`, `SessionWarning.razor`, `SignInSettingsBanner.razor`, `MainLayout.razor` | React shell parts only; the server lock page stays a Razor Page |
| 1.5-pr6a, 6b | `ChangePassword.razor` hint; `Users.razor` typed password | Razor Page `/account/set-password` (server-kept); Users part re-aimed to React |
| 1.5-pr7b, 1.5-pr8 | Blazor dialog on Users; Users table columns | React `ReauthenticatePrompt` only; React Users table |
| 1.11-pr9, 1.14-pr5, 1.17-pr8 | NavMenu links, `PrintUseReportNotice.razor`, `smoke.js` | Delete the NavMenu lines; smoke entry only for `/app/...` |
| 1.12-pr2, 1.12-pr10 | `LocationDetails.razor`, `LocationCreate.razor`, `LocationSearchModal.razor`, `CreateLocationViewModel` | Drop the Modify-link edit and the classic coordinate paths once locations are removed (A2); keep `LocationSearchModal` edits only while other classic pages use it |
| 1.15-pr8 | `NibrsReportStatusPanel.razor` read-only line | React status line only (it is also the incident port's gap) |
| 1.25-pr13 | `navigationUrl` is the classic address | Emit React routes; this packet and the Relationships screen are one PR |
| 1.25-pr14 | `Charges.razor` import reference | API only; the Charges port (B5) is its React half |
| 1.25-cleanup | Waits for "React screens and the Blazor pages all send `expectedVersion`" | Trigger is met when the pages are gone; re-state it that way |
| web-citations-pr8 | Reads `CitationDetails.razor`, `CitationTexasPrint.razor` for the classic Print | React print buttons call the server PDF; deletes the classic print page |
| 0.134-step5 | `grep ... --include=*.razor` (about 60 files) | Fewer files after removals; re-count at its base |

## Proposed PR sequence

Model and effort follow `next-steps`: risk outranks size. One rule for every removal: delete the page and its tests, add
the redirect, prune `a11y.js`/`smoke.js`, update `PageRolesBaseline.tsv`, and say which React test covers what a deleted
bUnit test covered.

### Group A: removals with redirects (parity exists)

| PR | Content | Size | Model / effort |
|---|---|---|---|
| A0 | Rewrite `check-deploy.js` and the review flow to the React app; **no page removed** | S | Opus high (it gates rollback) |
| A1 | Redirect table (`ClassicRedirects`) and its tests; remove `Index`, `IncidentList/Create`, `ArrestList/Create`, `CitationList/Create` | M | Opus xhigh (routing, page-refusal audit, baseline) |
| A2 | Remove `LocationList/Create`, `CaseList`, `CaseDetails`, `NameCreate`, after the two `verify` checks | M | Opus xhigh (restricted-record access) |
| A3 | Retire `Admin/TestDataGeneration` (owner question 1) | S | Sonnet medium (pure delete) |
| A4 | Remove `LocationDetails`, after port B3 | S | Opus high |

### Group B: ports (each removes its page), ordered by queued packets unblocked

| PR | Content | Packets unblocked | Size | Model / effort |
|---|---|---|---|---|
| B1 | Users screen: accounts, roles, resets, lockouts; removes `Admin/Users` | 1.3-pr7, 1.3R-pr8a, 1.5-pr6b, 7b, 8 (5) | L | Opus xhigh (access, passwords) |
| B2 | Roles screens (packet 1.3R-pr6 as written, no NavMenu edit) | 1.3R-pr6 itself | M | Opus xhigh |
| B3 | Relationships screen (five record types) with 1.25-pr13; removes 5 pages | 1.25-pr13, 1.12-pr2, 1.12-pr10 (3) | M | Opus high |
| B4 | Incident details gaps (NIBRS arrestees, Texas segments, report status); removes `IncidentDetails` | 1.15-pr8 (1) | L | Opus xhigh |
| B5 | Picklists and Charges (with 1.25-pr14); removes 3 pages | 1.25-pr14 (1) | M | Opus high |
| B6 | Citation Texas print and citation details gaps; removes `CitationTexasPrint`, `CitationDetails` | web-citations-pr8 (1) | M | Opus high |
| B7 | Agencies admin; removes `Admin/Agencies` | 1.3R-pr9 (1) | M | Opus xhigh (access) |
| B8 | Names completion: `by-number` routes, profile items, merge history, links, photo management, licence search; removes `NameList`, `NameDetails` | 0 | L | Opus xhigh |
| B9 | Name duplicates and merge; removes 2 pages | 0 | M | Opus xhigh (merge is destructive) |
| B10 | Name print; removes `NamePrint` | 0 | S | Opus high |
| B11 | Arrest details gaps (re-copy snapshot, mugshots, arrestee NIBRS section); removes `ArrestDetails` | 0 | L | Opus xhigh (NIBRS) |
| B12 | Audit log screens (`Admin/Logs`, `Super/Logs`) | 0 | M | Opus xhigh (audit) |
| B13 | Super jurisdictions and admins | 0 | M | Opus xhigh |
| B14 | Configurations (with print logo, transfer) | 0 | L | Opus high |
| B15 | Small settings: hotkeys (agency), location settings, name-index settings, nicknames | 0 | M | Opus high |
| B16 | Read-model rebuild (owner question 2) | 0 | S | Opus high |

### Group C: server-kept pages and the final deletion, last

| PR | Content | Size | Model / effort |
|---|---|---|---|
| C1 | `/account/set-password` Razor Page replacing `ChangePassword.razor` (packet 1.5-pr6b) | M | Opus xhigh (authentication) |
| C2 | `NotFound` as a static status page; delete `Routes.razor`, `App.razor`, `MainLayout`, `NavMenu`, `Components/`, `ViewModels/`, `Helpers/`, `Interop/`, the UI services, circuit plumbing; claims-only tenant and user providers for every request | L | Opus xhigh (tenant resolution, audit origin) |
| C3 | Prune tests, `a11y.js`, docs (`ARCHITECTURE.md`, skills, `CLAUDE.md`), keep a small redirect map | M | Sonnet medium |

## Risks

- **Deep links and bookmarks.** Record numbers are printed on paper and in other systems; they must keep resolving. A
  redirect table, tested for every route above including the nested incident forms and query strings, ships with A1, and
  names and locations need `by-number` routes first. Keep the table after C2.
- **`check-deploy.js` and the e2e/axe suites.** A removed page leaves a 404 in `a11y.js`, `smoke.js` or
  `check-deploy.js`, and the last one rolls back a deploy. A0 comes first for that reason. The crawl keeps `/app` entries
  only; every classic entry removed needs the React page checked in the same PR.
- **bUnit tests must move, not vanish.** `Nibrs/*`, `Names/*`, `Admin/AuditLogViewerTests`, `ConfigurationsPrintSectionsTests`,
  `AdminChargesPageTests` and the form-accessibility tests assert behaviour (clearance rules, audit masking, print sections).
  For each, name the Vitest or Playwright test that covers it, or keep it if it tests server code. A removal PR lists them.
- **Audit and access coverage.** `RequestAuditCoverageTests` is about requests, which do not go, but `PageRefusal*`,
  `PagePermissionBaselineTests`, `ClassicNamePageAuditTests` and `PageRefusalAuditRecorderTests` test page behaviour; once
  pages go, the refusal audit (a refused view is recorded) must still hold for the redirect target and the React API.
  Redirects must not leak whether a record exists to an unauthorised caller.
- **Gaps hidden by stale comments.** React headers (`CaseScreen`, `ArrestScreen`, `CitationScreen`) lag the code. Each
  removal PR re-reads the classic page against the React screen first.
- **Circuit and `ISender` plumbing.** Pages inject `ISender` through `CircuitRequests` so a closing circuit waits for in-flight
  work. Removing it changes how `/api` resolves tenant and user: C2 only, after every page is gone, with the claims-only
  providers already used by `/api`.
- **Queued packets editing pages that are going.** Rewrite the packets above before they start; a packet that edits `Users.razor`
  and a removal of it will collide.
- **Demo and sign-in landing.** `/` currently serves the classic home to anyone not redirected; check-deploy and the nightly
  reset assume sign-in lands in `/app/`.

## Owner questions

1. Retire `Admin/TestDataGeneration` outright? Recommend **yes**: demo-only, the seeder and the nightly reset cover it.
2. `Admin/ReadModelRebuild`: React screen (S) or an operator command? Recommend **React screen**, one button and its status, same permission.
3. Freeze classic pages now (security and data-loss fixes only; no new fields, no new panels)? Recommend **yes**, today; the packets above stop editing them.
4. Keep the classic-URL redirect map after the final deletion? Recommend **yes**, indefinitely; it is a small table and printed record numbers outlive the app version.
5. Confirm sign-in, second factor, logout, access-denied, the error page, `/account/set-password` and the two PDFs stay server-rendered Razor Pages. Recommend **yes**.
6. Confirm the classic home's counts, feed and map stay dropped (already the decision in `e2e/home.spec.ts`). Recommend **yes**.
