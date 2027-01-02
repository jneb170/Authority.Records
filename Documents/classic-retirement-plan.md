# Retiring the classic Blazor pages

Written 9 December 2026, on the owner's decision (about 17:25 UTC): everything is in the React app (`web/`, served at
`/app/`); stop maintaining classic pages and remove them as soon as practical. This is an inventory and a plan. No code
changes. Method: `@page` directives under `Modules.Records.UI` (46 pages in 46 `.razor` files), the React routes in
`web/src/features/*/routes.tsx`, the header comments of each React screen (they say what "stays on the classic page"),
`grep` for dependents. Where parity rests on a comment rather than a read of the screen it says **verify**.

**Attacked on 9 December before the first removal PR** (base `e8af631`): the findings, the corrections made to this
file and the open owner questions are in [Attack notes](#attack-notes) at the end. The first three PRs have build
packets: `Documents/build-packets/classic-A0.md`, `classic-A1.md` and `classic-A2.md` (all built and deleted).

## Counts

| Disposition | Pages |
|---|---|
| REMOVE (React has parity; redirect) | 13 |
| PORT-THEN-REMOVE | 31 (five of them are one port, the Relationships screen) |
| KEEP-ON-SERVER | 2 `.razor` pages, plus 8 Razor Pages (`.cshtml`) that are not `@page` components (below) |

## Inventory

Permissions are the `Permissions.*` policy on the page's `[Authorize]`; "also" are `HasPermission` checks inside.
Dependents: **A11Y** `scripts/demo-browser/a11y.js` list, **SMOKE** `smoke.js` list, **NAV** `web/src/layout/navigation.tsx` (and `npm run menu`, which writes the host's copy),
**BASE** `PagePermissionBaselineTests` + `PageRefusalTests` (every page; see Risks), **RL** React links to the classic URL.
Sizes S/M/L are for the port, not the removal.

### Home, errors, account

| Page (route) | What it does | React parity | Permissions | Depends on it | Disposition |
|---|---|---|---|---|---|
| `Index` (`/`) | Classic home: counts, feed, map, area links | Full: `features/home` at `/app/`. Counts, feed, map dropped by decision (`e2e/home.spec.ts`) | policies per link, no page policy | A11Y, SMOKE, NAV brand, sign-in landing (`check-deploy.js` still tolerates it) | REMOVE, `/` redirects to `/app/` |
| `NotFound` (`/Error/404`) | 404 page for unmatched routes | None needed | anonymous | SMOKE (`/does-not-exist` must 404) | KEEP-ON-SERVER: a status page the host serves for any path; rewrite as a static or Razor page, not a Blazor component |
| `Account/ChangePassword` (`/account/change-password`) | Own password change | None | `[Authorize]` | A11Y, SMOKE, `Account/*` tests; packet 1.5-pr6b (1.5 PR 6a built, the page left as it was) | KEEP-ON-SERVER: an authentication flow, with sign-in, 2FA and logout. Becomes the Razor Page `/account/set-password` that packet 1.5-pr6b already specifies (S) |

### Incidents, arrests, citations, cases

| Page | What it does | React parity | Permissions | Depends on it | Disposition |
|---|---|---|---|---|---|
| `IncidentList` (`/incidents`) | Search, list, delete list | Full (`IncidentListScreen`) | IncidentRead; also IncidentWrite, IncidentDelete, ArrestRead | A11Y, SMOKE, NAV, BASE, `check-deploy.js` drove it until A0 (#651), which moved the step to `/app/incidents` | REMOVE |
| `IncidentCreate` (`/incidents/create`) | New report | Full (`IncidentCreateScreen`, duplicate check) | IncidentWrite | A11Y (with charge dialog), BASE | REMOVE |
| `IncidentDetails` (`/incidents/{n}`) | Report editor under lock | Yes since B4a: the NIBRS arrestees, the Texas segments (family violence, drug seizure, sexual assault) and the report status with the state's acceptance and deletion are on the React incident's NIBRS section, as is the report's last submission (1.15 PR 8b, `LastSubmissionBlock.tsx`) (`NibrsSection.tsx`) | IncidentRead; also IncidentArchive, IncidentDelete, ArrestRead/Write, CitationRead/Write, CaseRead | ~~A11Y x4, SMOKE, BASE, RL x3, `Nibrs/*` bUnit (8 files), `check-deploy.js`~~ | ~~PORT-THEN-REMOVE, L: the three NIBRS panels, ported in B4a; B4b removes the page. 1.15 PR 8 is built; the classic panel's read-only line was dropped. Its Incident Number field is still editable in Modify mode, which the server refuses since #729 (`incident.number.read-only`, shown as a banner)~~ Removed in B4 |
| `IncidentRelationships` (`/incidents/{n}/relationships`) | Record graph | None; React links here (`IncidentScreen.tsx:888`) | IncidentRead | A11Y, RL | ~~PORT-THEN-REMOVE (shared, see below)~~ Removed in B3 |
| `ArrestList` (`/arrests`) | List | Full | ArrestRead; also ArrestWrite | A11Y, SMOKE, NAV, BASE | REMOVE |
| `ArrestCreate` (`/arrests/create`, `/incidents/{i}/arrests/create`) | New arrest, optionally on an incident | Full (`ArrestCreateScreen`); incident-scoped form needs a redirect with its query string | ArrestWrite; also IncidentRead | A11Y, BASE, RL (`ArrestCreateScreen.tsx:424`) | REMOVE |
| `ArrestDetails` (`/arrests/{n}`, `/incidents/{i}/arrests/{n}`) | Arrest editor under lock | Whole since B11a: "Copy from the name record", the Photos card and the NIBRS section (`arrestNibrs.ts` over the shared `ArresteeNibrsSection`) are on the React arrest | ArrestRead; also ArrestWrite, ArrestDelete, IncidentRead | A11Y x2, SMOKE, BASE, `ArrestNibrsSectionTests`; since B8d also `check-deploy.js`'s classic step, the classic-page e2e tests in `classic-redirects.spec.ts` (menu Home and brand, the New hotkey, Save & New, the unsaved-changes prompt), `warrants-person.spec.ts`'s classic line, `WithheldRecordPageTests`' Cases link and `ClassicArrestPageAuditTests` | ~~PORT-THEN-REMOVE, M (L with the NIBRS section)~~ Removed in B11 (B11b): `/arrests/{n}` and `/incidents/{i}/arrests/{n}` redirect to `/app/arrests/by-number/{n}` |
| `ArrestRelationships` | Graph | None | ArrestRead | RL | ~~PORT-THEN-REMOVE (shared)~~ Removed in B3 |
| `CitationList` (`/citations`) | List | Full | CitationRead; also CitationWrite | A11Y, SMOKE, NAV, BASE | REMOVE |
| `CitationCreate` (`/citations/create`, `/incidents/{i}/citations/create`) | New citation, optionally on an incident | Full (`CitationCreateScreen`); the incident's "Add citation" opens it too (`LinkedRecordsSections.tsx`) | CitationWrite; also IncidentRead | A11Y, BASE, RL | REMOVE |
| `CitationDetails` (`/citations/{n}`, `/incidents/{i}/citations/{n}`) | Citation editor, corrections | Whole since B6a: Print links the server PDF, the defendant is removed in Modify, the NIBRS section and the defendant's warrants are React (not the location mini map) | CitationRead; also CitationWrite, CitationDelete, IncidentRead | A11Y x2, SMOKE, BASE, RL, `e2e/citations.spec.ts:93` asserts the classic link | ~~PORT-THEN-REMOVE, M~~ Removed in B6 (B6b): `/citations/{n}` and `/incidents/{i}/citations/{n}` redirect to `/app/citations/by-number/{n}` |
| `CitationRelationships` | Graph | None | CitationRead | RL | ~~PORT-THEN-REMOVE (shared)~~ Removed in B3 |
| `CitationTexasPrint` (`/citations/{n}/texas-print`) | Printable Texas citation form (two sizes) | Whole since B6a: the React record links the server PDF itself; only the classic page links the print page | CitationRead | `CitationDetails` Print button; `Pages/Citations/TexasCitationPdf.cshtml` and `Printing/CitationTexas*` stay | ~~PORT-THEN-REMOVE, M~~ Removed in B6 (B6b): `/citations/{n}/texas-print` redirects to `/app/citations/by-number/{n}`; the PDF route stays |
| `CaseList` (`/cases`) | Queues with counts, My tasks | Full (`CaseListScreen`) | CaseRead + IncidentRead; also CaseSupervise | A11Y, NAV, BASE | REMOVE |
| `CaseDetails` (`/incidents/{n}/case`) | The case: tasks, activity, screening, filings | Partial (checked by the attack): `CaseSteps` and `api.ts` have assign, status, close, screen, task, filing and Log activity, and `CaseScreen` prints the case report; the `CaseScreen` header's "read only" is stale. **Not in React:** closing or asking to close as "Cleared by exceptional means" (reason, date, the four conditions; `caseCodes.ts`, `closeChoices` leaves it out by decision 5 of `Documents/specs/web-cases.md`) and the still-cleared warning on a reopened case (`CaseDetails.razor:203`). `/cases/by-incident/{n}` exists; the "Open in the classic view" link (`CaseScreen.tsx:153`) goes with the page | CaseRead + IncidentRead; also CaseSupervise, IncidentClear, ArrestRead | A11Y x2, BASE, RL, packet PDF `FilingPacketPdf.cshtml` stays | ~~PORT-THEN-REMOVE, S to M (NIBRS clearance: PR B17)~~ Removed in B17 (#681): the close forms offer the exceptional clearance and the reopened case says the incident is still cleared; `/incidents/{n}/case` redirects to `/app/cases/by-incident/{n}` |

### Names and locations

| Page | What it does | React parity | Permissions | Depends on it | Disposition |
|---|---|---|---|---|---|
| `NameList` (`/names`) | Search | Partial: search by driver's licence number is classic (`NameListScreen.tsx:341,466`) | No page policy: bare `[Authorize]` from `_Imports.razor`; read is enforced in the requests (confirm where); also NameWrite | ~~A11Y, SMOKE, NAV, BASE, RL~~ | ~~PORT-THEN-REMOVE, S~~ Removed in B8d |
| `NameCreate` (`/names/create`) | New name, search before create | Full (`NameCreateScreen`, licence scan) | NameWrite | A11Y, BASE, `DriversLicenseScanPanelTests` | REMOVE |
| `NameDetails` (`/names/{n}`) | Master name profile | Partial: print (B10) and the merge link (B9) are classic; profile items (B8a), proposed updates and addresses (B8b), photos, merge history and links (B8c) are React, and relationships are the React screen since B3 | No page policy (bare `[Authorize]`); inside: NameWrite, NameDelete, NameMerge | ~~A11Y x3, SMOKE, BASE, `ClassicNamePageAuditTests`, `NameProtectionOrdersTests`, `ActiveWarrantsLineTests`~~ | ~~PORT-THEN-REMOVE, L~~ Removed in B8d |
| `NameDuplicates` (`/names/duplicates`) | Possible-duplicate review | None; API exists (`NameIndexApiEndpoints`: `/names/duplicates`, dismiss, reopen, scan) | NameMerge | ~~A11Y, NAV~~ | ~~PORT-THEN-REMOVE, M~~ Removed in B9 |
| `NameMerge` (`/names/merge`) | Merge two names | None; API exists (`/names/merge-preview`, `/names/merge`, unmerge). React links it (`NameScreen.tsx:845`) | NameMerge | ~~RL~~ | ~~PORT-THEN-REMOVE, M~~ Removed in B9 |
| `NamePrint` (`/names/{n}/print`) | Printable name sheet | ~~None; React links it (`NameScreen.tsx:838`)~~ The React name's Print report (PDF) since B10 | NameRead + RecordsPrint | ~~RL, `Printing/*`~~ | ~~PORT-THEN-REMOVE, M~~ Removed in B10 |
| `NameRelationships` | Graph | None | no page policy (bare `[Authorize]`, confirmed in B3) | RL | ~~PORT-THEN-REMOVE (shared)~~ Removed in B3 |
| `LocationList` (`/locations`) | Search | Full | No page policy (bare `[Authorize]`; the list's `AuthorizeView` uses LocationRead); also LocationWrite | A11Y, SMOKE, NAV, BASE | REMOVE |
| `LocationCreate` (`/locations/create`) | New location | Full (`LocationNewScreen`) | LocationWrite | A11Y, BASE | REMOVE |
| `LocationDetails` (`/locations/{n}`) | Location editor under lock | Full | no page policy (bare `[Authorize]`, confirmed in A4); also LocationWrite, LocationDelete | ~~A11Y x2, SMOKE, BASE, RL~~ | ~~REMOVE once the Relationships screen exists~~ Removed in A4 |
| `LocationRelationships` | Graph | None | no page policy (bare `[Authorize]`, confirmed in B3) | RL | ~~PORT-THEN-REMOVE (shared)~~ Removed in B3 |

**Relationships (five pages, 16 to 29 lines each, all wrappers of `RecordRelationshipsPanel`)** are one port: one React
screen over `GetRecordRelationshipsQuery`, whose DTO still carries the classic address in `navigationUrl` (served by
1.25 PR 13's `/{type}/by-number/{n}/relationships`, #698, API only). Size M, one PR. **Names and locations have no
`by-number` React route** (`routes.tsx` lists `/names/$nameId`, `/locations/$locationId` only), so a redirect from
`/names/{recordNumber}` needs one added: S, in the first names port. **Built in B3:** see the B3 row under "Proposed PR
sequence"; B3 added `/app/names/by-number/{n}` and `/app/locations/by-number/{n}`, so A4 and B8 have their targets.

### Administration and super

| Page | What it does | React parity | Permissions | Depends on it | Disposition |
|---|---|---|---|---|---|
| `Admin/Users` | Accounts, roles, resets, lockouts | Full (`UsersScreen`, B1b) | AdminUsers | A11Y, NAV, packets 1.3-pr7, 1.3R-pr8a, 1.5-pr6b, 7b, 8; `AgencySetupScreen.tsx:581` links it | PORT-THEN-REMOVE, L (access, passwords, 2FA). Removed in B1b (#703): a row in `ClassicRedirects` |
| `Admin/Roles` | Role permissions per agency | Full (`RolesScreen`, 1.3R PR 6) | AdminRoles | ~~NAV, `RolesPageScopeTests`~~ | ~~PORT-THEN-REMOVE, M~~ Removed by 1.3R PR 6; `/admin/roles` redirects |
| `Admin/Agencies` | Agency list, edit, set up | Partial: guided setup `/app/agencies/setup` only | AdminAgencies; also AgencySetUp | A11Y, NAV, `AgencySetupScreen.tsx:190,584` | PORT-THEN-REMOVE, M |
| `Admin/Configurations` | Agency settings, print logo, transfer | None; API exists (`ConfigurationApiEndpoints`) | AdminConfig | A11Y, SMOKE, NAV, `ConfigurationsPrintSectionsTests`, `AdministrativePanel.tsx:131` | PORT-THEN-REMOVE, L (settings catalogue is large) |
| `Admin/HotkeySettings` | Agency shortcut defaults | Partial: a user's own shortcuts, on My settings (`/app/settings`) | AdminConfig | A11Y, NAV | PORT-THEN-REMOVE, S |
| `Admin/LocationSettings` | Location index settings | None | AdminConfig | A11Y, NAV | PORT-THEN-REMOVE, S |
| `Admin/NameIndexSettings` | Match thresholds | None; API exists | AdminNameIndex | A11Y, NAV | PORT-THEN-REMOVE, S |
| `Admin/Nicknames` | Nickname pairs | None; API built (1.25 PR 14, `/admin/nicknames`; the standard list's load is not exposed) | AdminNameIndex | A11Y x2, NAV | PORT-THEN-REMOVE, S |
| `Admin/PicklistTypeList`, `Admin/PicklistItems` | Picklists | Full (`PicklistListsScreen`, `PicklistItemsScreen`, B5a) | AdminPicklists; AdminCodeTables | A11Y, NAV, `PicklistAdminMetadataTests` | PORT-THEN-REMOVE, M (one PR, both pages). Removed in B5a: two rows in `ClassicRedirects` |
| `Admin/Charges` | Charge catalogue, DPS import | Full (`ChargesScreen`, B5b) | ChargeSeed or AdminCharges | A11Y, NAV, `ChargesScreen.test.tsx`, `ChargeAdminApiTests` (moved from `AdminChargesPageTests`) | PORT-THEN-REMOVE, M. Removed in B5b: one row in `ClassicRedirects` |
| `Admin/Logs` | Audit log, integrity panel | None; API exists (`AuditApiEndpoints`, 1.4 PR 6) | AuditRead | A11Y x3, NAV, `AuditLogViewerTests`, `AuditAlertBannerTests` | PORT-THEN-REMOVE, M (audit) |
| `Admin/ReadModelRebuild` | Rebuild projections | None; API built (1.25 PR 14, `POST /admin/read-models/rebuild`) | AdminMaintenance | A11Y, SMOKE, NAV | PORT-THEN-REMOVE, S (owner question 2) |
| `Admin/TestDataGeneration` | Demo-only fake data | None, none wanted | DemoTestData | A11Y, SMOKE, NAV, `FakeNameGenerator` | REMOVE with no port (owner question 1) |
| `Super/Jurisdictions`, `Super/JurisdictionAdmins` | Jurisdictions and their admins | None | SuperJurisdictions | NAV | PORT-THEN-REMOVE, M (one PR, access) |
| `Super/Logs` | Cross-agency audit | None | SuperAuditRead | NAV | PORT-THEN-REMOVE: same screen as `Admin/Logs` (audit PR) |

### Stays on the server (not `@page` components)

`Account/Login`, `LoginMfa`, `Mfa`, `Logout`, `AccessDenied`, `Error`, `Citations/TexasCitationPdf`,
`Cases/FilingPacketPdf` (all `.cshtml`). Sign-in, second factor and sign-out must render with no script, and the two
PDFs are server renderers that the React print buttons call. Also kept: `HealthEndpoints`, `MugshotEndpoints`,
`WebAppEndpoints` (the `/app` fallback), `/api/v1`.

## Dependencies that move with the pages

- **`check-deploy.js`** gates deploy and rollback. Its steps "incident list" and "incident {n}" drove the classic
  `/incidents` and `table tbody tr td a[href^="/incidents/"]`, and waited for the heading "Incident Report". **Done in
  A0 (#651):** it opens `/app/incidents`, the first incident in React and that incident's classic page (the one
  classic step, kept until the last classic page goes; B4 moved it to the name search, B8 to the arrest page, and B11b,
  with no classic page left that a visitor may open, to a connection asked of the Blazor hub, `/_blazor/negotiate`). The nightly reset and the on-demand check run
  `master`'s copy against whatever is deployed (`demo-reset.yml`, `demo-check.yml`), so the rewritten check must pass
  on the image before the first removal and on the one after it.
- **`review-flow.js`** drives the classic home's review queues and the classic incident page. No workflow runs it (the
  `run-demo` skill lists it) and `web/e2e/incident-review.spec.ts` covers the flow in React but for a reviewer's
  approval: add that case there and delete the script, do not rewrite it. **Done in A0 (#651).**
- **`a11y.js` `DEFAULT_PAGES`** has about 50 classic entries (lines 66 to 95) and `smoke.js` 20. Each removal deletes the
  entry and checks the React equivalent exists in the `/app` block. Only `/account/*`, `/Account/Login` and the 404 stay.
- **`web/src/layout/navigation.tsx`** has about 14 entries that point at classic routes (~~`/names/duplicates`~~ B9, `configurations`, `read-model-rebuild`, `agencies`, `users`, `roles`, `hotkeys`, `nicknames`, `name-index-settings`, `location-settings`, `logs`). Each port repoints its own entry to the React route.
- **React links to classic URLs** (listed in the table under RL, plus `CaseScreen.tsx:153`, `AgencySetupScreen`, `SignInScreen`):
  each port removes its own link; the redirects cover the rest and the cleanup PR deletes the rest.
- **Redirect table.** It holds a row only for a page that has been removed; each removal PR adds its own rows. A row
  for a page that is still classic would hide that page (`/incidents/{n}` stayed the classic editor until B4). Rows to
  come, in the PR that removes the page (`/incidents/{n}` to `/app/incidents/by-number/{n}` came in B4 and
  `/incidents/{n}/case` to `/app/cases/by-incident/{n}` in B17): `/arrests/{n}`, `/citations/{n}` (and the nested `/incidents/{i}/arrests/{n}` forms) to
  their `by-number`, with `?autoModify=true` (a parameter of the five details pages, not of the create pages) turned
  into the React route's own (`?edit=1` on incidents, `incidents/routes.tsx:35-37`; `?modify=1` on arrests,
  `arrests/routes.tsx:58-60`; citations, names and locations have none yet), `/admin/*` to `/app/admin/*`. `*/create`
  goes to `*/new`. The nested create forms (`/incidents/{i}/arrests/create`, `/incidents/{i}/citations/create`) carry
  the incident's record number, and the React forms take its id (`?incident=<uuid>`), which a redirect cannot know
  without reading the incident: they go to `/app/incidents/by-number/{i}`. Names and locations have `by-number` routes
  since B3. A row keeps the removed page's permission policy, passes on only the query parameters it lists, and is a
  temporary redirect (see Attack notes, findings 4, 6 and 8).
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
  `ViewModels/`, `Helpers/` (`ListPageSizePreference`, view-state helpers; `Debouncer` went with the lists in A1a), `Interop/`, most of `wwwroot/js`, `wwwroot/css`.
- Circuit plumbing: `BlazorTenantProvider`, `BlazorCurrentUserContext`, `CircuitRequests` (the counting `ISender`),
  `RevalidatingIdentityAuthenticationStateProvider`, `UiAuditOrigin`, `RecordLockService` circuit cleanup,
  `KeyboardShortcutService`, `FragmentLanding`, `AuditStatusState`.
- UI services under `Services/` (about 40: `IncidentService`, `NameService`, `AdminService`, ...) that only wrap MediatR for pages.
  Likely survivors: `AgencyClock`, `ActiveAgencyContext`, `AgencyMembership`, `RecordOutputService` (if the print API uses it), mugshot handling.
  `NameAutoLinkNotice` and its notice on `NameDetails` went in the post-A2 cleanup (#682): only `NameCreate` set it.
- Gone in the post-A2 cleanup (#682), left with no caller by A1 and A2: the requests only the A1a pages sent
  (`LinkChargeToIncidentCommand`, `LinkChargeToArrestCommand`, `LinkChargeToCitationCommand`, `GenerateIncidentNumCommand`,
  their handlers and `RequestRolesBaseline.tsv` rows; a charge is linked by the incident, arrest and citation page saves and
  the arrest and citation creates, and a blank incident number is generated by `CreateIncident`), and the `app.css` rules only the
  removed pages used (`list-cell-truncate`, `record-form-header`, `record-grid-2`, `ar-generate-group`).
- Tests of the above, `PageRolesBaseline.tsv`, `PageRefusal*`.

## Packets to rewrite

29 of the 101 files in `Documents/build-packets` mentioned a `.razor` file or "classic page" when this was written (the folder holds 109 at `e8af631`; re-count before rewriting). Not queued for change
(React-only already or only prose): 1.8-pr4a, 1.8-pr6, 1.20-pr11, 1.12-pr3, 1.12-attack-notes, README.

| Packet | Classic part today | To become React-only it needs |
|---|---|---|
| 1.3R PR 6 (roles screens; built) | Deletes `Roles.razor`, repoints NavMenu link | Done: `/admin/roles` redirects, and the menu's entry opens the React list |
| ~~1.3-pr7, 1.3R-pr8a~~ | ~~Edit `Users.razor` (`SaveUserAsync`, role toggles)~~ | Done: both target the React Users screen (`web/src/features/users/`, B1b, #703) |
| 1.3R-pr8b | `MainLayout.razor` role label | Drop the classic header edit; the React shell shows roles |
| 1.3R-pr9 (built; packet deleted) | `Agencies.razor` calls `SetUpAgencyCommand` | Done: the React wizard only; the classic form names no role and no unit |
| 1.5-pr3a, 3b, 7a | `SessionLockHandler.razor`, `SessionWarning.razor`, `SignInSettingsBanner.razor`, `MainLayout.razor` | React shell parts only; the server lock page stays a Razor Page |
| 1.5-pr6b (1.5-pr6a built; packet deleted, the hint left for 6b's page) | `ChangePassword.razor` hint; `Users.razor` typed password | Razor Page `/account/set-password` (server-kept); Users part re-aimed to React |
| ~~1.5-pr7b, 1.5-pr8~~ | ~~Blazor dialog on Users; Users table columns~~ | Done: React `ReauthenticatePrompt` only; the React Users table (B1b, #703) |
| 1.11-pr9 (built React only; packet deleted), 1.14-pr5, 1.17-pr8 (built; packet deleted) | NavMenu links, `PrintUseReportNotice.razor`, `smoke.js` | Nothing in NavMenu (it follows `navigation.tsx`); smoke entry only for `/app/...` |
| 1.12-pr2, 1.12-pr10 | `LocationDetails.razor`, `LocationCreate.razor`, `LocationSearchModal.razor`, `CreateLocationViewModel` | Drop the Modify-link edit and the classic coordinate paths once locations are removed (A2); keep `LocationSearchModal` edits only while other classic pages use it |
| 1.15-pr8 (built; packet deleted) | `NibrsReportStatusPanel.razor` read-only line | Dropped: React only (`LastSubmissionBlock`) |
| 1.25-pr13 (built API-only, #698; packet deleted) | `navigationUrl` is the classic address | Done in B3: `navigationUrl` is the React `by-number` address |
| 1.25-pr14 | `Charges.razor` import reference | Done in B5b: the React Charges screen is its React half |
| 1.25-cleanup (built; packet deleted) | Waited for every client to send `expectedVersion` | Done: the Blazor pages and React screens send it, and the save validators require it |
| web-citations-pr8 (built; packet deleted) | Read `CitationDetails.razor`, `CitationTexasPrint.razor` for the classic Print | Built as links to the classic print page; B6 ports it, then the React links call the server PDF and the print page goes |
| 0.134-step5 | `grep ... --include=*.razor` (about 60 files) | Fewer files after removals; re-count at its base |

## Proposed PR sequence

Model and effort follow `next-steps`: risk outranks size. One rule for every removal: delete the page and its tests, add
the redirect, prune `a11y.js`/`smoke.js`, update `PageRolesBaseline.tsv`, and say which React test covers what a deleted
bUnit test covered.

### Group A: removals with redirects (parity exists)

| PR | Content | Size | Model / effort |
|---|---|---|---|
| ~~A0~~ | ~~Move `check-deploy.js`'s list step to the React app, keep one classic step until the last classic record page goes; delete `review-flow.js` (the React e2e covers it); **no page removed**.~~ Built (#651): the check opens `/app/incidents`, that incident in the React app and on its classic page | S | Opus high (it gates rollback) |
| ~~A1~~ | ~~Redirect table (`ClassicRedirects`) and its tests; remove `Index`, `IncidentList/Create`, `ArrestList/Create`, `CitationList/Create`; every link and navigation to them in the pages that stay.~~ Built: A1a (#671), the table and the six list and create pages; A1b (#676), `Index`, `HomeService` and the home's four requests, and the `/` row (a Super user to `/super/jurisdictions`) | M to L | Opus xhigh (routing, page-refusal audit, baseline) |
| ~~A2~~ | ~~Remove `LocationList/Create`, `CaseList`, `NameCreate` (`CaseDetails` is not at parity: B17).~~ Built (#679): their rows in `ClassicRedirects`; `/app/locations/new` asks for `location.write` and the case screens and menu entry for `incident.read` too (finding 12); the licence scan panel and the name match panel went with `NameCreate` | M | Opus xhigh (access: the pages' policies move to the redirects) |
| ~~A2c~~ | ~~Post-A2 cleanup: what A1 and A2 left with no caller.~~ Built (#682): the four requests only the A1a pages sent, with their handlers and baseline rows (their tests now go through the page saves); `NameAutoLinkNotice`; four `app.css` rules (see "Blazor-only code that dies with the pages") | S | Opus xhigh (request baseline, audit) |
| ~~A3~~ | ~~Retire `Admin/TestDataGeneration` (approved, owner question 1).~~ Built (#707): the page, its nav entries (classic and React), `GenerateTestArrests/Locations` with handlers, tests and baseline rows, `FakeNameGenerator`, the Places client and `AddressParser`; no redirect row (the address is now not-found); `demo.test-data` stays in the catalogue | S | Sonnet medium (pure delete) |
| ~~A3b~~ | ~~Remove `demo.test-data` and the `[DemoOnly]` check only it used (owner, 13 December, about 15:34, [rulings](rulings/classic-retirement.md)).~~ Built in 1.3 PR 7c (#708): the catalogue, defaults and web constants; a start-up step drops it from edited roles; `Permissions.Retired` | S | bundled |
| ~~A4~~ | ~~Remove `LocationDetails`, after port B3~~ Built: the page and `EditLocationViewModel` went, with the five `LocationService` methods only it called (`UpdateDetailsAsync`, the three lock ones and `SoftDeleteAsync`) (the requests stay: the API sends them); `/locations/{n}` is a `ClassicRedirects` row to `/app/locations/by-number/{n}` with no policy, as the page asked only for a signed-in user, its number named `LocationRecordNumber`; `?autoModify=true` is not passed on (only the removed create form sent it). The classic arrest, incident and name pages and `NameProfilePanel` link a location's `by-number` address; the React location screen lost its "Open in the classic view" link and the name screen's address card opens the React location. The crawl's classic location rows went (`a11y.js` had the React ones; `smoke.js` opens the `by-number` address). The audit log's location links (`AuditLogQueryExecutor`) still name `/locations/{n}` and arrive through the redirect. A signed-in user without `location.read`, whom the page's read refused with a `Denied` row, now gets the React route's "Page not found" with no request sent, as on the `/locations` and B3 rows (the plan's attack notes, finding 4) | S | Opus high (built as high-risk: the page's policy moves to a redirect) |

### Group B: ports (each removes its page), ordered by queued packets unblocked

| PR | Content | Packets unblocked | Size | Model / effort |
|---|---|---|---|---|
| ~~B0~~ | ~~The active agency through the API and in the React shell (a user of several agencies chooses one; today only the classic header can, Attack notes finding 1). No page removed. Specification `Documents/specs/classic-B0-active-agency.md`; packets `classic-B0a` (server, classic header) and `classic-B0b` (React shell). B0a built: #652 (the server and the client header) and #660 (the classic header on the session's agency)~~ Built: #652 and #660 (B0a), #665 (B0b, the React shell) | every removal | M to L, then M | Opus xhigh (tenant resolution, sessions, audit) |
| ~~B1~~ | ~~Users screen: accounts, roles, resets, lockouts; removes `Admin/Users`. Packeted as B1a (the requests and `/api/v1/users`; built, #702, its packet deleted) and B1b (the screen and the removal, `classic-B1b.md`), after 1.5 PR 6b-1 (`Documents/rulings/1.5.md`)~~ Built: #702 (B1a, the requests and `/api/v1/users`) and #703 (B1b, the React screen at `/app/admin/users`; the page's address a `ClassicRedirects` row with its `admin.users` policy; two refusals the owner ruled on 13 December: an administrator's own authenticator app, a demo account's e-mail address) | 1.3-pr7, 1.3R-pr8a, 1.5-pr6b, 7b, 8 (5) | L | Opus xhigh (access, passwords) |
| B2 | Roles screens (built as 1.3R PR 6) | 1.3R PR 6 itself | M | Opus xhigh |
| ~~B3~~ | ~~Relationships screen (five record types) over 1.25 PR 13's routes (#698), `navigationUrl` to React routes; removes 5 pages~~ Built: one screen, `web/src/features/relationships/`, at `/app/{incidents,arrests,citations,names,locations}/by-number/{n}/relationships`, each route asking for its type's read permission and `records.read` (the request's), as the record screens' links do; a related record opens through its type's `by-number` route, with new ones for names and locations (`NameByNumberScreen`, `LocationByNumberScreen`); `navigationUrl` is that address (`RecordRelationshipAddresses`). The five pages, `RecordRelationshipsPanel` and `RelationshipService` went; seven `ClassicRedirects` rows keep the pages' policies (none for names and locations), and name each record number by its type (`ArrestRecordNumber` and the like) so a refused redirect's audit row still names the record, as the page's did (`PageRefusalAuditRecorder`). The classic details pages' Relationships tab opens the React screen. Not carried over: the classic page's print notice (`PrintUseReportNotice`), as on the other React record screens | 1.12-pr2, 1.12-pr10 (2) | M | Opus high (built as high-risk: page policies and refusal audit) |
| ~~B4~~ | ~~Incident details gaps (NIBRS arrestees, Texas segments, report status); removes `IncidentDetails`. Split in two PRs~~ Built: B4a, #758 (the React NIBRS section takes the arrestees, the Texas family violence, Segment 9 and Segment 8 panels and the report status with the state's acceptance and deletion; the classic-view link under it went, and the NIBRS work queue opens an incident's row there; `Documents/specs/web-incidents.md`, NIBRS). B4b: the page went with the components and UI services only it used (the incident NIBRS section and its panels, `IncidentArresteesPanel`, the three Texas panels, `IncidentReviewPanel`, `IncidentDuplicateWarning`, `CasePanel`, `CaseStatusBadge`, `ReportPersonsSection`, the narratives' `SupplementReviewActions`, `EditIncidentViewModel`; `IIncidentNibrsService`, `IncidentDuplicateCheckService`, `CaseService`, `IReportPersonService`, `IIncidentReviewService`) and their bUnit tests; `NibrsReportStatusPanel` stays for the arrest's section until B11, and `UiErrors` moved to its own file. `/incidents/{n}` is a `ClassicRedirects` row to `/app/incidents/by-number/{n}` under `incident.read`, its number named `IncidentRecordNumber`; a row's new `Switches` turns `?autoModify=true` into `?edit=1`, which the `by-number` route carries on, so the report opens editing (the lock taken on arrival, or read only for a reader who may not write). The React incident gained what only the classic page offered: each reviewed supplement's review (`SupplementReviewPanel`, as on the case page), so the home page's supplement queue sends a reviewer who cannot read cases there; its "Open in the classic view" link went, and its `?edit=1` goes through Modify, so an approved report asks why first as the page's `?autoModify=true` did. The classic arrest and citation pages, `ArrestNibrsSection`, `IncidentReturnLinks`, the name links (`GetNameLinksHandler`) and the audit log (`AuditLogQueryExecutor`) link the `by-number` address; `PageRefusalAuditRecorder` lost the Incidents folder. `check-deploy.js`'s classic step is the name search; the crawl's classic incident rows moved to the arrest page or to the React incident. Left: a soft-deleted incident's NIBRS report deletion has no screen; "Record deletion" shows to a `nibrs.report` holder whose scope does not reach the incident (the server refuses it); and the React incident's Record card shows when it was created and changed but not by whom, which the classic page's `AuditInfoSection` named (the display names the incidents spec plans) | 1.15 PR 8 (built) | L | Opus xhigh |
| B5 | Picklists and Charges (with 1.25-pr14); removes 3 pages. Split in two PRs: B5a the two Picklists pages, B5b the Charges page. B5a built, #760: the React screens at `/app/admin/picklists` (`PicklistListsScreen`: every picklist type in its group, found by name, type key, description or group) and `/app/admin/picklists/$type` (`PicklistItemsScreen`: the items, switched-off ones too, Add item, Change of the label and place (a code never changes), Switch off and on, the required setting, and for a list with an NCIC table the table's facts and Load NCIC codes, offered to `admin.code-tables`; a list past 25 items gets a filter and the table shows at most 200 rows), in `web/src/features/picklists/`, both routes under `admin.picklists` as the pages were. The types' names, descriptions and groups moved from the UI host to the application (`Picklists/PicklistAdminMetadata.cs`, its Bootstrap icons dropped) and are served by `GetPicklistListsQuery` (`picklist.read`, audited as reference) at `GET /api/v1/admin/picklists`, with each type's NCIC table (field, title, code count, source). The two pages, the six `IPicklistService` methods only they called and their `app.css` rules went; the classic menu's entry is a plain anchor to the React list. `/admin/picklists` and `/admin/picklists/{PicklistType}` are `ClassicRedirects` rows under `admin.picklists`; the type is the one route value that is text, so a row's new `Words` writes it into the React address only as a short word (letters, digits, `-` or `_`, at most 40, as a query value passed on must be) and sends anything else to the list; the React screen matches the type ignoring case (the classic page took it as typed and showed an empty list for `race`), and says "Not a picklist" for one that names none. A refused redirect's audit row keeps the type as typed text, scrubbed (`PageRefusalAuditTests`). Not carried over: the classic page's success messages that hid after three seconds (the React ones stay until dismissed, as every React message does) B5b built, #761: the React screen at `/app/admin/charges` (`ChargesScreen`, in `web/src/features/charges/`), under `charge.seed` or `admin.charges` as the page's one policy was: the whole catalog by name, every state's rows, found as typed (offense, statute, DPS code, NIBRS code or level), inactive rows on by default and, for a Texas agency, the rows a later DPS list closed; another state's rows and switched-off rows marked beside the name, with a warning saying what to do about the former; for `admin.charges` Add charge and Change (agency-defined rows only, a row edited with its own state's levels, a legacy row's level read from its old text as the server does), Switch off and on, Delete (agency-defined rows, now behind a question), and in Texas the two DPS imports with their results. The page's state, DPS flag and per-state levels come from a new `GET /api/v1/admin/charges/states` (`GetChargeStatesQuery`, `config.read` as the client settings, so a role holding `admin.charges` without `charge.read` still adds charges and imports; audited as reference). The page, the seven `IChargeService` methods only it called and `AdminChargesPageTests` (its name-order, every-state search now in `ChargeAdminApiTests`) went; the classic menu's entry is a plain anchor. `/admin/charges` is a `ClassicRedirects` row whose one policy is `PermissionPolicyProvider.AnyOf(charge.seed, admin.charges)`, as the page's was; a refused caller's audit row names that policy. Not carried over: the separate Refresh button (the list follows what is typed and the switches) | 1.25-pr14 (1) | M | Opus high (built as high-risk: page policies move to redirects, refusal audit) |
| ~~B6~~ | ~~Citation Texas print and citation details gaps; removes `CitationTexasPrint`, `CitationDetails`. Split in two PRs: B6a the React citation's gaps, B6b the two pages' removal.~~ B6a built, #762: the React citation's Print links the server's PDF (`/citations/{n}/texas-pdf?size=letter|4`, each load logged as a print, Texas-gated) in a new tab, not the classic print page; Remove the defendant is staged in Modify as the other defendant changes are (Keep the defendant undoes it; the snapshot stays, as on the classic page, and the save now unlinks it from the name record too, `CitationNameSnapshot.UnlinkSource`, so nothing links the removed person through it); a NIBRS section (`web/src/features/nibrs/arrestee/ArresteeNibrsSection.tsx`, written for the arrest's B11 too) shows and edits the arrestee fields under the citation's lock, lists the apprehension's other records and the linked incidents with the report-as-arrestee switch, and shows the report status with the state's acceptance and deletion. Its code lists come from a new `GET /api/v1/citations/nibrs/code-lists` (`GetCitationNibrsCodeListsQuery`, `citation.read`, audited as reference; `/nibrs/code-lists` needs `incident.read`). The NIBRS queue, the submission screen and the incident's arrestees open a citation's row in that section; the state's answers go to the apprehension's record that holds the report. The defendant's active warrants (the page's `ActiveWarrantsLine`) show at the top of the React record (`ArrestWarrants` with `subject="defendant"`). Not carried over: the page's location mini map, as on the other React records. B6b built: the two pages went with the components only they used (`CitationCorrectionHistory`, `CitationCorrectionReasonField`, `EditCitationViewModel`) and their bUnit tests, and the UI service methods only they called (`ICitationService` keeps the four the Texas PDF's `CitationTexasPrintModelBuilder` reads; `IChargeService.GetByCitationAsync`, `IAgencyConfigurationService.GenerateCitationNumAsync` and `GetClientSettingsAsync`); the MediatR requests stay, as the API sends them, except `GenerateCitationNumCommand`, which nothing sends now (left with the citation requests that were already unsent, `GetCitationsByJurisdictionQuery`, `Link`/`UnlinkCitationToIncidentCommand` and `UpdateCitationDetailsCommand`, for the cleanup PR). `/citations/{n}`, `/incidents/{i}/citations/{n}` and `/citations/{n}/texas-print` are `ClassicRedirects` rows to `/app/citations/by-number/{n}` under `citation.read`, the number named `CitationRecordNumber`, so a refusal names the citation (and the incident after it on the nested address); `?autoModify=true` and the print page's `?size=` are not passed on (the React citation has no Modify switch, and its Print offers both sizes). `/citations/{n}/texas-pdf` stays. `PageRefusalAuditRecorder` lost the Citations folder. The React citation lost its "Open in the classic view" link; the property item's reports, the name links (`GetNameLinksHandler`), the audit log (`AuditLogQueryExecutor`) and the classic arrest's NIBRS section link the React citation. The crawl's classic citation rows went (`a11y.js` had the React ones; `smoke.js` opens the `by-number` address). `ActiveWarrantsLine`, `ArrestNibrsSection` and `NibrsReportStatusPanel` stay for the classic arrest and name pages | web-citations PR 8 (built) | M | Opus high (built as high-risk: NIBRS) |
| B7 | Agencies admin; removes `Admin/Agencies`. Packet `classic-B7.md`: a list and a change of name, no Delete | 1.3R-pr9 (built) | M | Opus xhigh (access) |
| ~~B8~~ | ~~Names completion: `by-number` routes, profile items, merge history, links, photo management, licence search; removes `NameList`, `NameDetails`.~~ Split in four PRs (the React profile lacked more than the plan listed: proposed updates and the primary and secondary address choice too): B8a the name index detail; B8b proposed updates (with a proposed SSN), the primary and secondary address choice and the list's driver's licence search; B8c photo management, merge history (unmerge) and linked records (relink); B8d the removal of the two pages and their redirect rows. B8a built: the React profile's "Name index detail" card (`web/src/features/names/profile/`) reads `GET /names/{id}/profile` and, while the user holds the name's lock, adds, corrects and removes aliases, other dates of birth, identifiers (with the possible-duplicate review), scars, marks and tattoos, addresses (`LocationPicker`), e-mail addresses and employers (a business linked through `BusinessPicker`), and records a description, after which the name is read again and the edit's base version follows it (as the Blazor page's `OnProfileDescriptorsChangedAsync`); a business gets the four kinds a business has. No server change; `Documents/specs/web-names.md`, "As built: name index detail (B8a)". B8b built: the profile's "Proposed updates" card (`web/src/features/names/proposals/`) copies a proposal into the form under the lock, its SSN by the proposal's id and masked value, and the save marks it applied before the release, or dismisses it after a question; the primary and secondary address are chosen with `LocationPicker` under the lock; the list's "Search by driver's license" sends the number in a `POST /names/search` body and keeps it in memory only. No server change; `Documents/specs/web-names.md`, "As built: proposed updates, addresses and licence search (B8b)". B8c built: the profile's photo card adds, makes primary and removes photos while the user holds the name's lock (`NameMugshots.tsx`, `photos/`), the "Merge history" card (`merges/NameMergeHistory.tsx`) shows the name's merges and undoes one with a reason (not while the name is edited), and the "Linked records" card (`merges/NameLinks.tsx`, `name.merge`) moves a record to another person with a reason. No server change; `Documents/specs/web-names.md`, "As built: photos, merge history and linked records (B8c)". The "More in the classic view" card lists what is left (print, B10; merging two names, B9). B8d built: `NameList` and `NameDetails` went with the components only they used (`NameProfilePanel`, `NameMergeHistory`, `NameLinksPanel`, `NameProtectionOrders`, `ExportCsvButton`, `ListLockCell`), `EditNameViewModel`, `NameProfileService` and the `INameService` and `INameIndexReviewService` methods only they called, and the tests of the page (`ClassicNamePageAuditTests`, `NameProtectionOrdersTests`); the MediatR requests stay, as the API sends them (`GetNamesByJurisdictionQuery`, unsent before, is left for the cleanup PR). `/names` and `/names/{n}` are `ClassicRedirects` rows to `/app/names` and `/app/names/by-number/{n}` with no policy, as the pages named none, the number named `NameRecordNumber`; the list read no query parameter and the page's `?autoModify=true` (sent only by the create form A2 removed) is not passed on. As in A4, a signed-in user without `name.read` no longer leaves a `Denied` row (the pages' list and record requests were refused and recorded): the redirect asks only for a signed-in user, and the React screens answer "Page not found" without a request. `ClassicNavigation` matches a removed route only when its `long` values are numbers, so `/names/duplicates` and `/names/merge` stay the Blazor router's. The classic menu's Names entry, the arrest page's suspect, the duplicate queue's and merge page's names and the audit log's name rows link the React list or name; the React name lost its classic-view links but print and merge. `check-deploy.js`'s classic step is now the arrest page of the first arrest listed, with its print dialog as the circuit proof; the crawl's classic name rows went (`a11y.js` had the React ones; `smoke.js` opens the React list and the `by-number` address); the e2e tests that drove the classic name page drive the classic arrest page, and `ClassicNamePageAuditTests` became `ClassicArrestPageAuditTests` (the prerendered arrest page asks the warrant line nothing); the pages' `app.css` rules went | 0 | L | Opus xhigh |
| ~~B9~~ | ~~Name duplicates and merge; removes 2 pages~~ One PR. Built: the React queue (`/app/names/duplicates`: tabs by status with the open count, each pair's strength, score, evidence and both names, "Not the same", "Put back on the queue", "Compare and merge", "Scan now", the last scan's time and counts) and merge screen (`/app/names/merge?first=&second=`: the preview, the survivor chosen, each differing field's value chosen, a required reason, a confirmation, the result), both under `name.merge` (`web/src/features/names/duplicates/`); the React name's "Merge" card links the merge screen with its number. One additive server change: the queue's page says when its last-scan counts may be withheld (`lastScanCountsWithheld`, D15: all 0 after a scan, to a reviewer who does not see every name; from the counts and the reviewer's access only, so it tells nothing more), so a reviewer is never shown 0s that are not counts. `NameDuplicates` and `NameMerge` went with the `INameIndexReviewService` methods only they called; `/names/duplicates` and `/names/merge` are `ClassicRedirects` rows under `name.merge` (the pages' policy), the merge row passing on `first` and `second`. The classic menu's and React menu's entries link the React queue; the React name's classic card keeps print only (B10). `WithheldRecordPageTests`' merge test runs over `POST /names/merge-preview`. `Documents/specs/web-names.md`, "As built: possible duplicates and merging two names (B9)" | 0 | M | Opus xhigh (merge is destructive) |
| ~~B10~~ | ~~Name print; removes `NamePrint`~~ One PR. Built: the name record prints as a PDF, as every other record print does (the owner's ruling of 18 December, `Documents/rulings/classic-retirement.md`): `PrintNameReportCommand` (by id or record number, `records.print` then `name.read`, the name read through `GetNameByIdQuery` or `GetNameByRecordNumberQuery` so its visibility applies) builds a `RecordReport` (identity, physical description, identification with the SSN's last four only, driver's licence, record; a business its name only) drawn by `RecordReportPdfDocument`, logged as `NamePrint` in the format `Pdf` (it was `BrowserPrint`), marked juvenile when the person is under the adult age; a victim with a pseudonym in force is printed without their name, identifiers or record number (in the label and file name too), the pseudonym named only to a holder, as the page did. `RecordNamePrintCommand` and `RecordedPrint` went with the page. `POST /names/{id}/report` and `POST /names/by-number/{n}/report` serve it (`OutputApiEndpoints`; `sections` must be empty); the React name's header has Print report (`PrintReportButton`) and lost its "More in the classic view" card. `NamePrint`, `PrintLayout` and `wwwroot/js/print.js` went; `/names/{n}/print` is a `ClassicRedirects` row to `/app/names/by-number/{n}` under `name.read` and `records.print` (the page's policies), so arriving prints nothing. `Documents/specs/web-names.md`, "As built: the name print (B10)" | 0 | S | Opus high |
| ~~B11~~ | ~~Arrest details gaps (re-copy snapshot, mugshots, arrestee NIBRS section); removes `ArrestDetails`. Split in two PRs, as B6: B11a the React arrest's gaps, B11b the page's removal.~~ B11a built: the React arrest's snapshot card offers "Copy from the name record" in Modify to a reader of names (staged, sent with Save as `refreshAtTimeOfName`, asking first over edited details); its Photos card is the name screen's gallery made shared (`web/src/features/photos/RecordPhotos.tsx`, a name's or an arrest's, over `/arrests/{id}/mugshots`, changed at once while the arrest is edited); its NIBRS section is the citation's `ArresteeNibrsSection` with an arrest owner (`arrestNibrs.ts`), its lists from a new `GET /api/v1/arrests/nibrs/code-lists` (`GetArrestNibrsCodeListsQuery`, `arrest.read`, audited as reference). The NIBRS queue, the submission items, the incident's arrestee rows and the citation's NIBRS section open an arrest's React section (`/app/arrests/{id}#sec-nibrs`); a role without `name.read` is no longer sent to the classic page for an arrest with no name (finding 14). `Documents/specs/web-arrests.md`, "As built: classic retirement B11a". B11b built: the page went, the last classic record page, with the components only it used (30: its NIBRS section and `NibrsReportStatusPanel`, `ActiveWarrantsLine`, the record action bar, tabs, pills, breadcrumbs and audit info, the charges, narratives and mugshot sections, the name, incident, location and charge search modals, the form field components, the location mini map, the list pager and the unsaved-changes dialog among them) and their bUnit tests, the helpers only it used (`ClassicNavigation` with `LeaveAfterRender`, `IncidentReturnLinks`, `ListPageSizePreference`, `LocationParseHelper`, `MatchStrengthDisplay`, `PlaceSelectedPayload`, `CreateLocationViewModel`), the UI services only it called (`IArrestService`, `IIncidentService`, `INameService`, `IChargeService`, `INarrativeService`, `IMugshotService`, `INibrsReportService`, `IArrestNibrsService`, `IRecordLockService`, whose lock-loss codes moved to `ApiRecordWrites`, `IRecordOutputService` with `fileDownload.js`, `IGoogleMapsInterop` with `googleMaps.js`, `FragmentLanding`; `ILocationService` keeps the one read the Texas PDF makes, and `IPicklistService.GetSettingAsync` and `IAgencyConfigurationService.GenerateArrestNumAsync` went), and the `app.css` rules only they styled (about 650 lines). `/arrests/{n}` and `/incidents/{i}/arrests/{n}` are `ClassicRedirects` rows to `/app/arrests/by-number/{n}` under `arrest.read`, the numbers named `ArrestRecordNumber` and `IncidentRecordNumber`, so a refusal names the arrest and then the incident; the page's `?autoModify=true` becomes `?modify=1`, which the `by-number` route carries on, and the React arrest goes through Modify on arrival (an approved report asks why first). `PageRefusalAuditRecorder` lost its page-folder naming (no page left has a record number in its address). The React arrest lost "Open in the classic view"; a name's links (`GetNameLinksHandler`) and the audit log (`AuditLogQueryExecutor`) open the React arrest by its number. The crawl's classic arrest rows went (the React arrest has its own), and `check-deploy.js`'s classic step asks the Blazor hub for a connection (no classic page is open to a visitor). The MediatR requests stay, as the API sends most of them; nothing sends `GenerateArrestNumCommand`, `GetArrestsByJurisdictionQuery`, `GetIncidentsByJurisdictionQuery`, `GetDeletedIncidentsQuery`, `GetLocationsByJurisdictionQuery`, `SearchLocationsQuery`, `LinkArrestToIncidentCommand`, `UnlinkArrestFromIncidentCommand` or the three `UnlinkChargeFrom*Command`s now (some were unsent before), left for the cleanup PR with the citation requests B6b listed. Left for C2: `IAgencyClock`'s entry and display members and `IActiveAgencyContext.AcquireSelectionLock`, which only the record pages used, and the classic Modify handling in `a11y.js`. `Documents/specs/web-arrests.md`, "As built: classic retirement B11b" | 0 | L | Opus xhigh (NIBRS) |
| B12 | Audit log screens (`Admin/Logs`, `Super/Logs`) | 0 | M | Opus xhigh (audit) |
| B13 | Super jurisdictions and admins. Since 1.5 PR 6b-1 the classic page's typed password is a temporary one (changed at first sign-in, within 7 days) and the page does not say so: the port generates it and shows it once, as the Users page does (`IUserManagementService.CreateAsync` without a password), and the typed-password overload goes. The port keeps what "Remove Admin" says about the templates the person kept (3.11 PR 13c, `/app/former-administrators`), and brings the list of locked-out administrators with its Unlock (1.5, #1030; `GetLockedOutAdministratorsQuery`, `UnlockLockedOutAdministratorCommand`), which has no route yet and no other screen | 0 | M | Opus xhigh |
| B14 | Configurations (with print logo, transfer). Two PRs: B14a the settings, B14b the logo, the file and the page's removal (`classic-B14a.md`, `classic-B14b.md`) | 0 | L | Opus high |
| B15 | Small settings: hotkeys (agency), location settings, name-index settings, nicknames. Two PRs (`classic-B15a.md`, `classic-B15b.md`) | 0 | M | Opus high |
| B16 | Read-model rebuild (approved, owner question 2). Packet `classic-B16.md` | 0 | S | Opus high |
| ~~B17~~ | ~~Exceptional clearance in the React close and ask-to-close forms, and the still-cleared warning; removes `CaseDetails` (and the classic link in `CaseScreen.tsx`)~~ Built (#681): `offersExceptionalClearance` and `closureAsks` (`caseActions.ts`) carry `CaseClosureChoices`' rules, the reasons and conditions come from `GET /nibrs/code-lists`; the row `/incidents/{IncidentRecordNumber:long}/case` (its refusals name the incident, as the page's did); `CaseFilingsSection`, `CaseClosureChoices` and the case service's page-only calls went with the page; the incident's case panel, closed-report banner and the name links' filing link open the React case | 0 | S to M | Opus xhigh (NIBRS clearance, `incident.clear`) |

### Group C: server-kept pages and the final deletion, last

| PR | Content | Size | Model / effort |
|---|---|---|---|
| ~~C1~~ | ~~`/account/set-password` Razor Page replacing `ChangePassword.razor` (packet 1.5-pr6b)~~ Built in 1.5 PR 6b-1 (#700): the page, forced and own changes; `ChangePassword.razor` deleted, `/account/change-password` redirects to the page (the header's link keeps that address) | M | Opus xhigh (authentication) |
| C2 | `NotFound` as a static status page; delete `Routes.razor`, `App.razor`, `MainLayout`, `NavMenu`, `Components/`, `ViewModels/`, `Helpers/`, `Interop/`, the UI services, circuit plumbing; claims-only tenant and user providers for every request | L | Opus xhigh (tenant resolution, audit origin) |
| C3 | Prune tests, `a11y.js`, docs (`ARCHITECTURE.md`, skills, `CLAUDE.md`), keep a small redirect map | M | Sonnet medium |

## Risks

- **Deep links and bookmarks.** Record numbers are printed on paper and in other systems; they must keep resolving. The
  redirect table and its tests ship with A1, holding the rows of the pages A1 removes; every later removal adds its
  rows and their tests (the nested incident forms and the query strings among them); names and locations have their
  `by-number` routes since B3. Keep the table after C2.
- **`check-deploy.js` and the e2e/axe suites.** A removed page leaves a 404 in `a11y.js`, `smoke.js` or
  `check-deploy.js`, and the last one rolls back a deploy. A0 comes first for that reason. The crawl keeps `/app` entries
  only; every classic entry removed needs the React page checked in the same PR.
- **bUnit tests must move, not vanish.** `Nibrs/*`, `Names/*`, `Admin/AuditLogViewerTests`, `ConfigurationsPrintSectionsTests`,
  `AdminChargesPageTests` (moved to `ChargeAdminApiTests` in B5b) and the form-accessibility tests assert behaviour (clearance rules, audit masking, print sections).
  For each, name the Vitest or Playwright test that covers it, or keep it if it tests server code. A removal PR lists them.
- **Audit and access coverage.** `RequestAuditCoverageTests` is about requests, which do not go, but `PageRefusal*`,
  `PagePermissionBaselineTests`, `ClassicNamePageAuditTests` (now `ClassicArrestPageAuditTests`) and `PageRefusalAuditRecorderTests` test page behaviour; once
  pages go, the refusal audit (a refused view is recorded) must still hold for the redirect target and the React API.
  Redirects must not leak whether a record exists to an unauthorised caller.
- **Gaps hidden by stale comments.** React headers (`CaseScreen`, `ArrestScreen`, `CitationScreen`) lag the code. Each
  removal PR re-reads the classic page against the React screen first.
- **Circuit and `ISender` plumbing.** Pages inject `ISender` through `CircuitRequests` so a closing circuit waits for in-flight
  work. `/api` already takes tenant and user from the principal alone (`RecordsApi.AddPrincipalOnlyTenancy`); what C2
  changes is every other request: the two PDF Razor Pages (they send MediatR requests), the mugshot endpoints, the
  status pages and the redirects, which today get `BlazorTenantProvider` and with it the agency chosen in the classic
  header. C2 only, after every page is gone and after B0, with `ApiTenancyTests` rewritten for the one provider.
  (After B0 that provider is no longer claims-only: it answers the session's active agency, checked against
  membership, `Documents/specs/classic-B0-active-agency.md`, D4.)
- **Queued packets editing pages that are going.** Rewrite the packets above before they start; a packet that edits `Users.razor`
  and a removal of it will collide.
- **Demo and sign-in landing.** `/` currently serves the classic home to anyone not redirected; check-deploy and the nightly
  reset assume sign-in lands in `/app/`.

## Owner questions

All six answered by the owner on 9 December, about 17:30 UTC: each recommendation approved
(`Documents/rulings/process.md`). The questions the attack raised are in Attack notes.

1. Retire `Admin/TestDataGeneration` outright? Recommend **yes**: demo-only, the seeder and the nightly reset cover it.
2. `Admin/ReadModelRebuild`: React screen (S) or an operator command? Recommend **React screen**, one button and its status, same permission.
3. Freeze classic pages now (security and data-loss fixes only; no new fields, no new panels)? Recommend **yes**, today; the packets above stop editing them.
4. Keep the classic-URL redirect map after the final deletion? Recommend **yes**, indefinitely; it is a small table and printed record numbers outlive the app version.
5. Confirm sign-in, second factor, logout, access-denied, the error page, `/account/set-password` and the two PDFs stay server-rendered Razor Pages. Recommend **yes**.
6. Confirm the classic home's counts, feed and map stay dropped (already the decision in `e2e/home.spec.ts`). Recommend **yes**.

## Attack notes

Attacked on 9 December 2026 at `e8af631`, before the first removal PR, by a session that had not written the plan. Read:
this file, the three area maps (web layout, audit and access, roles and assignments), `Program.cs` and the routing by
`grep`, the 1.23 specification's scope, the scripts under `scripts/demo-browser/`, and the code each finding names.
Nothing was run: a finding that needs the running app says so.

### Corrections made to this file

1. **`CaseDetails` is PORT-THEN-REMOVE, not REMOVE** (finding 2). Counts: REMOVE 13, PORT-THEN-REMOVE 31. A2 no longer
   removes it; B17 does.
2. **The redirect table holds only removed pages** (finding 8): "Dependencies that move with the pages" and the first
   Risk said A1 ships a row for every route, which would hide the pages that stay.
3. **`?autoModify=true` belongs to the details pages**, not to `*/create` (`grep SupplyParameterFromQuery`: the five
   details pages, plus `issued` on the citation list, `queue` on the case list, `Size` on the Texas print, `first` and
   `second` on the merge page).
4. **The nested create forms cannot be redirected to the React create forms** (finding 7).
5. **A0 deletes `review-flow.js`** instead of rewriting it, after adding the one step the React e2e lacks (finding
   13), and keeps one classic step (finding 5).
6. **The Risk on circuit plumbing** said removing it "changes how `/api` resolves tenant and user". `/api` is already
   claims-only; the change is to every other request (finding 15).
7. **B0 and B17 added** to the PR sequence; A1 and A2 re-described; the packet count dated (109 files at `e8af631`).
8. **Owner questions** marked answered (`Documents/rulings/process.md`, 9 December, about 17:30 UTC).

### Findings

**Blocker**

1. **A user of several agencies can work in another agency only on the classic pages.** The classic header's selector
   (`Shared/MainLayout.razor:221-227`, `SetActiveAgencyAsync`) sets `ActiveAgencyContext`, which `BlazorTenantProvider`
   reads. `/api` takes the agency from the principal's claim and nothing else (`HttpTenantProvider.GetAgencyId`;
   `http-api-conventions`: "A multi-agency user acts in their primary agency through the API";
   `Documents/specs/frontend-shell.md`, "Multi-agency users"; `Documents/specs/1.25-http-api-remaining.md`, "Choosing
   the active agency through the API", a follow-up never built). So every removal takes that record type away from
   such a user in every agency but their primary one, and a user who chose agency B in the classic header and follows
   a menu link into `/app/` reads and writes in agency A. A jurisdiction administrator with no home agency
   (`RolePermissions.cs:317-318`) may have no agency claim at all: not checked here. The plan did not list it.
   Owner question 1.

**High**

2. **`CaseDetails` is not at parity.** The classic close and ask-to-close forms offer "Cleared by exceptional means"
   with its reason, date and four conditions (`CaseDetails.razor:1449`, `CaseClosureChoices.For`), and a reopened case
   warns that the incident is still cleared (`:203`). The React close form leaves the disposition out on purpose
   (`web/src/features/cases/caseCodes.ts:140-151`, `closeChoices`; `Documents/specs/web-cases.md`, decision 5 and "Not
   in this item"), and no React file has the warning. The React incident screen can set the clearance on the incident
   (`nibrs/AdministrativePanel.tsx`), but the case's disposition cannot be chosen. Everything else the plan asked to
   verify is there (steps, filings, the case report print). Owner question 3.
3. **A navigation in code to a removed route does not reach the redirect.** `Routes.razor:2-4`: an in-app navigation
   to an unknown address shows `NotFound` in place. In the pages that stay, three kinds lead to a route A1 removes:
   the New hotkey (`RequestNewAsync`: `ArrestDetails.razor:1193,1198`, `IncidentDetails.razor:1048,1053`,
   `CitationDetails.razor:1504,1509`); the unsaved-changes prompt, whose target is `PendingReleaseTarget`
   (`IncidentDetails.razor:1066-1067`, `ArrestDetails.razor:1212`, `CitationDetails.razor:1523`) and whose navigation
   is a bare `Nav.NavigateTo(target)` (`IncidentDetails.razor:1078,1089`, `ArrestDetails.razor:1224,1235`,
   `CitationDetails.razor:1534,1545`); and the return after a delete
   (`ArrestDetails.razor:1596`, `CitationDetails.razor:1871`: `IncidentReturnLinks.Or(…, "/arrests")`). Changing the
   strings is not enough: each call that can carry an `/app/` address needs `forceLoad: true`, as
   `NavMenu.razor:322` leaves for `/app/`. A2 has the same three in `LocationDetails.razor` (637, 642, 656, 667, 678,
   856) and the first two in `NameDetails.razor` (1183, 1188, 1202, 1233, 1244). A clicked anchor is expected to load
   the address from the server (the plain `/app/` anchors of `ActiveWarrantsLine.razor:27` and `Agencies.razor:78`
   work that way), so anchors would follow the redirect, but each is repointed anyway. **Check all of it in the
   running app**; bUnit does not route.
4. **A refused page writes a `Denied` row; a refused React route writes nothing.** `PageRefusalResultHandler`
   records every refusal of a signed-in user by a permission policy, "a page's, a Razor Page's or an endpoint's"
   (roadmap 1.4 PR 4c, CJIS AU-2). The React guard (`web/src/layout/areas.ts:55`, `requireRead`) answers "Page not
   found" without a request, so nothing is written, today as after the removal. A redirect row that keeps the removed
   page's policy keeps the row for the classic address at no cost (the handler covers endpoints; the target reads
   `GET /incidents` in place of `Incidents.IncidentList`), keeps the 404 and the "module switched off" answers, and
   keeps `PageRefusalAuditTests` meaningful. A signed-out visitor is still sent to the server sign-in page with the
   address as `returnUrl`, and comes back through the redirect. The React guard is owner question 2.
5. **The deploy check runs `master`'s copy against whatever is deployed, and A0 as written would stop proving that a
   Blazor circuit starts.** `deploy.yml` runs `check-deploy.js` after a deploy and rolls back if it fails;
   `demo-reset.yml` and `demo-check.yml` run it against the public site at whatever version is there. After A1, the
   classic `/incidents` step finds no `a[href^="/incidents/"]` and every deploy rolls back: A0 first, as planned, and
   A0's steps must pass before and after A1. About 30 classic pages keep work no React screen has until the ports
   land, and a deploy that breaks the circuit would pass a React-only check. Keep one classic step (today the
   incident page); the PR that removes the page it opens repoints it at a classic page that remains, and C2 deletes
   it. Owner question 4.

**Medium**

6. **Redirects, query strings and open redirects.** Every classic record route is constrained (`{RecordNumber:long}`),
   so a target built from the route template and its typed values cannot leave the site. Rules for the table: the
   target is a fixed `/app/…` template; route values are written as numbers; only the query parameters a row lists
   are passed on (`issued` on `/citations`, `queue` on `/cases`; both exist in React with the same names, and a value
   React does not know falls back to its default), never the raw query string and never a `returnUrl`; `PathBase` is
   kept; GET and HEAD only. The fragment (`#nibrs-section`) is the browser's to carry. The sign-in pages already use
   `LocalRedirect` and `Url.IsLocalUrl`; the React sign-in confines `returnTo` to `/app/` (`auth/returnPath.ts`).
7. **The nested create forms have no target that needs no lookup.** `/incidents/{i}/arrests/create` carries a record
   number; `/app/arrests/new` and `/app/citations/new` take `?incident=<uuid>`. A redirect that read the incident
   would be an endpoint with a rule of its own and would tell a caller whether a number exists. Redirect both to
   `/app/incidents/by-number/{i}`. Today the classic incident page (`IncidentDetails.razor:452,514`) and
   `web/src/features/incidents/LinkedRecordsSections.tsx:223` link to the nested classic forms; both know the
   incident's id, so A1 changes them to link straight to `/app/arrests/new?incident={id}` and
   `/app/citations/new?incident={id}`. A caller the page admitted without `incident.read` cannot open the incident:
   for them the row goes to the plain create form, chosen from the caller's permissions, not from the record. Owner
   question 5.
8. **Temporary redirects, one row per removed page, and no route twice.** A permanent redirect is cached by browsers
   and survives a rollback to an image where the classic page was the only one: use 302 with `no-store` until C2. A
   redirect mapped for a route whose page still exists is an ambiguous match at request time: a test asserts no
   redirect template is also a page's.
9. **`/` to `/app/`, and the roles with little or nothing in React.** Three React links point at `/` as "the classic
   view" and would loop: `layout/AppShell.tsx:73`, `layout/NoScreensScreen.tsx:11`, `layout/NotFoundScreen.tsx:31`.
   **A Super user** (`RolePermissions.cs:119`) is sent today from `/`, and from any classic page outside `/super`, to
   `/super/jurisdictions` by the classic layout (`MainLayout.razor:243-250,290-297`); a plain `/` to `/app/` row would
   skip that and leave them on `NoScreensScreen`. The `/` row sends a Super user to `/super/jurisdictions`, decided
   from the principal alone. Whether the React session and menu work for a Super user, who has no tenant, was not
   run. **An Auditor** (`:184`) holds `config.read`, so `/app/` lands them on "My shortcuts"
   (`layout/navigation.tsx:182`; since 1.11 PR 9 their `evidence.read` lands them on Evidence), and they reach `/admin/logs` through the menu's `href` entry (`:175`). A1 proves
   both landings with an e2e test, or leaves `Index` in place.
10. **Tests, crawl rows and requests that go with the pages.** For A1 and A2: `PageRolesBaseline.tsv` (the removed
    routes' rows), `PageRefusalTests` (15 references to the removed page types, lines 28 to 172),
    `PageNotAuthorizedTests`, `PageRefusalAuditRecorderTests`, `Lists/ListStaleLoadTests` (source checks of the classic
    lists), `Accessibility/FormMarkupAccessibilityTests`, `Navigation/NavMenuAuthorizationTests`, and
    `Names/DriversLicenseScanPanelTests` (a component `NameCreate` hosts; it goes only if nothing else hosts the
    panel). **Two files load the removed routes over the real host:** `Authorization/RefusedRecordPageTests.cs`
    (`/citations` and `/citations/create` at 29 to 42 and 91, `/cases` at 59, and at 147 to 150 that the incident list
    hides "Sort by Arrests" from a role without `arrest.read`) and `Authorization/WithheldRecordPageTests.cs` (`/cases`
    at 21, the menu's `href="cases"` at 18, `href="/citations"` at 81). The sort check is a restricted column: it
    moves to a Vitest test of `IncidentListScreen` (`canReadArrests`). Each removal PR says, per deleted test, which
    test now holds the behaviour (the redirect tests for policies and refusals; Vitest and Playwright for the screen)
    or why none is needed. **The crawl's only checks of two dialogs that stay** are on removed pages:
    `a11y.js:72` (`/incidents/create`, "Add Charge": `ChargeSearchModal`, still on the details pages through
    `RecordChargesSection.razor`) and `:77` (`/arrests/create`, "Assign Name": `NameSearchModal`). Both rows move to
    a details page in Modify. No e2e test opens a page A1 or A2 removes (`web/e2e` uses classic addresses only for
    details pages that stay: the incident, arrest, name and citation pages). `RequestAuditCoverageTests` is
    unaffected, but `Index` is the only sender of `GetDashboardCountsQuery`, `GetRecentActivityQuery`,
    `GetMapMarkersQuery` and `CountMapMarkersQuery` (`Services/HomeService.cs:31-53`): delete them with their
    handlers, tests and `RequestRolesBaseline.tsv` rows, or they stay as audited requests nothing sends.
    `MarkerCoordinates`, in the same folder, stays: the analytics map uses it.
11. **Order against 1.23 and the queued packets.** A0 meets nothing of 1.23. A1 and A2 delete rows of
    `scripts/demo-browser/a11y.js` `DEFAULT_PAGES` (1.23 PR 2 edits around the list, 9c reads its account rows) and
    change `web/src/layout/AppShell.tsx` (1.23 PR 3, 1.5 PR 3a and 3b), `web/src/features/incidents/` and
    `web/src/features/arrests/` (1.23 PR 7), `web/src/features/locations/` (1.12 PR 8 and 10, 1.13 PR 5).
    One at a time on each. 1.12 PR 10 edits `LocationCreate.razor`, which A2 deletes: A2 first, and 1.12 PR 10 drops
    those lines. The removals shrink the classic half of the crawl, which 1.23's D2 leaves alone. 1.23 PR 9c (the
    classic account pages) follows C1, which replaces `ChangePassword.razor`.
12. **Where the React guard and the page policy differ.** Three create pages ask for the write permission, and their
    React routes for the read one: `/incidents/create` (`IncidentCreate.razor:2`, `incident.write`) against
    `/app/incidents/new` (`incidents/routes.tsx:28-33`, `readable`); `/arrests/create` against `/app/arrests/new`
    (`arrests/routes.tsx:48-51`); `/locations/create` (`LocationCreate.razor:2`) against `/app/locations/new`
    (`locations/routes.tsx:43`). A role an agency gave write without read passes the redirect's policy and is then
    told "Page not found". Citations (`citations/routes.tsx:36`) and names (`creatable`) already ask for write.
    `/cases` asks for `case.read` and `incident.read` (`CaseList.razor:2,5`); `/app/cases` asks for `case.read` alone
    (`cases/routes.tsx:19`), and the requests decide. A1 settles incidents and arrests, A2 locations and cases, each
    with a test.
13. **`review-flow.js` breaks at its first step once `Index` goes** (it waits for the classic home's
    `.review-queues`). Nothing runs it but a person following the `run-demo` skill.
    `web/e2e/incident-review.spec.ts` covers submit and withdraw, return, and amending an approved report; no e2e
    test has a reviewer approve a submitted report, which the script did (`review-flow.js:45-47`). A0 adds that case
    to the spec and deletes the script.

**Low**

14. `ArrestCreateScreen.tsx:420-426` sends a role without `name.read` to "the classic page". The classic dialog
    searches and reads names through the same requests (`NameSearchModal.razor:171,208,243`), so it serves that role
    no better: the sentence and its link go in A1. `CitationCreateScreen.tsx:475` points at the citation's classic
    page, which stays until B6.
15. The two PDF Razor Pages send MediatR requests (`TexasCitationPdf.cshtml.cs`, `FilingPacketPdf.cshtml.cs`) and get
    `BlazorTenantProvider` today (`RecordsApi.cs:154-171`; `ApiTenancyTests`, "everything else the Blazor one"). C2
    moves them to the claims-only pair, after B0. (B0 itself makes these requests follow the session's active
    agency, and the pair then reads that, not the claim alone: the B0 specification, D4 and D19.)
16. The packet folder has 109 files, not 101; 24 to 26 name a `.razor` file or a classic page, depending on the
    pattern. Re-count when the packets are rewritten.
17. `smoke.js` follows a redirect and prints the React page as a pass; the crawl would run a classic entry's
    `modify` clicks on a React page. Prune both lists in the removal PR; a green run does not show the entry is gone.
18. Audit rows from the React screens carry the origin `Api`, the classic pages' `Web` (`UiAuditOrigin.cs`). The Logs
    viewer's origin filter and any saved search by origin read differently after each removal; nothing is lost.
19. **Nothing A0 to A2 remove needs a server-rendered path by law or the CJIS Security Policy.** What must stay
    server-rendered is what the owner already kept (sign-in, the second factor, sign-out, access denied, the error
    page, the password page, the two PDFs), and with them the sign-in notice (1.5 PR 4) and the session lock page
    (1.5 PR 3a and 3b), which those packets already build as server pages. `ChangePassword.razor` was an interactive
    Blazor page: C1 came before C2 (built in 1.5 PR 6b-1, #700, which deleted it).
20. **No Blazor service or circuit plumbing dies in A0 to A2.** `MainLayout`, `NavMenu`, `KeyboardShortcutHandler`,
    `CircuitRequests`, `BlazorTenantProvider` and the UI services stay for the pages that stay. A1 may delete
    `HomeService` and `ReviewQueuesSection` if nothing else uses them, and A2 the components only the removed pages
    use (`grep -w` each). `Shared/ApplicationActivityHandler.razor` and `Middleware/ActivityCircuitHandler.cs`
    count work on a circuit as activity, so the outbox processor and `/health/ready` do not go idle under someone
    working on one page; they go in C2, when every request is an HTTP request that `ApplicationMaintenanceMiddleware`
    already counts.

### Checked, no finding

- **Permissions, restricted and juvenile records, the demo quota, validation:** the React screens send the same
  MediatR requests through `/api/v1`, so the pipeline is the same. What the classic lists do page-side for a role that
  may not read a linked type (a hidden sort or column) is tested over the pages today and must move (finding 10).
- **List exports and the deleted lists:** the six React lists export (`OutputApiTests` covers each, refused ones
  too), and the React incident list has the deleted list the classic one has, for `incident.delete`
  (`IncidentListScreen.tsx:39`).
- **Keyboard:** the React lists of incidents, arrests, citations, locations and names and the five create screens use
  `useShortcuts`; the case list has no hotkey on either side.
- **Locks:** a list shows who holds a lock on both sides; a create form takes none.
- **Printing:** the pages A1 and A2 remove print nothing but the list exports.

### Owner questions

1. **The active agency (finding 1).** Build the choice of agency for the API and the React shell (B0) before any
   record page is removed, or remove now and let a user of several agencies work only in their primary agency until
   B0? *Recommended:* B0 first. A0 can go today; B0 needs a short specification (the choice carried by the credential
   and audited, as the 1.25 specification's follow-up says) and is Opus 5.5 `xhigh`; A1 follows it. The other way
   round, a user can write a report into the wrong agency without the screen saying so.
   **Answered (9 December, about 18:29 UTC): B0 first**, `Documents/rulings/process.md`. The specification is
   `Documents/specs/classic-B0-active-agency.md`.
2. **A refused React route writes no audit row (finding 4).** Accept it, with the redirects keeping the row for the
   classic addresses? *Recommended:* accept, and record it in the audit item's rulings. The server writes a `Denied`
   row for every refused request for data; a route guard that sends no request has refused nothing the server knows
   of, and a row the browser reports could be forged or withheld.
   **Answered (9 December, about 18:29 UTC): accepted**, `Documents/rulings/process.md` and `Documents/rulings/1.4.md`.
3. **`CaseDetails` (finding 2).** Port the exceptional clearance into the React close forms (B17, Opus 5.5 `xhigh`,
   S to M) and then remove the page, or remove it now and leave the disposition to the API? *Recommended:* port
   first; a supervisor closing a case as cleared by exceptional means has no other screen.
   **Answered (9 December, about 18:29 UTC): port first (B17)**, `Documents/rulings/process.md`.
4. **The deploy check (finding 5).** Keep one classic step (today the incident page) in `check-deploy.js` until the
   last classic page is removed? *Recommended:* yes. It costs a few seconds per deploy and rolls back a deploy that breaks the pages
   NIBRS and administration still depend on.
   **Answered (9 December, about 18:29 UTC): yes**, `Documents/rulings/process.md`; built in A0.
5. **Bookmarks of the nested create forms (finding 7)** land on the incident, not on a new arrest or citation form.
   *Recommended:* yes; the alternative is a redirect that reads the record.
   **Answered (9 December, about 18:29 UTC): yes**, `Documents/rulings/process.md`.

Totals: 20 findings (1 blocker, 4 high, 8 medium, 7 low); 5 owner questions.
