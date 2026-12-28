# Front-end shell and theme prototypes

Steps 2 and 3 of the migration sequence in `Documents/frontend-stack-decision.md` (decision
D0): three theme prototypes, then the React front-end shell that every later React screen
is built in. Sprint track: API and front end (`Documents/sprint-2026-11.md`).

## Progress

Keep this list current. A restarted session picks up from the first unchecked line.

- [x] **PR 1: this specification** (#227, merged 2026-11-26), by itself. Attacked by a fresh agent on 2026-11-26;
      its 15 findings are folded in.
- [x] **PR 2: `web/` scaffold and the three theme prototypes** (#229, merged 2026-11-26). Vite, TypeScript, lint,
      Vitest, design tokens, the prototype pages over fixture data, 24 screenshots in
      `Documents/frontend-prototypes/` (with `README.md` and the recommendation, Night
      shift), a `Front end` CI job. Not served by the .NET host yet.
      Report the three directions and the recommendation to the conductor, then continue.
- [x] **PR 3: the shell** (#240, merged 2026-11-26). Served by `Modules.Records.UI` at `/app/`; `Dockerfile`, CI and
      `scripts/run-local-demo.sh`; the committed OpenAPI snapshot and generated types;
      sign-in (password, second factor, demo visitor) and sign-out; layout and navigation;
      `GET /api/v1/agency/settings` and `GET /api/v1/auth/options` (see [API gaps](#api-gaps));
      the shared form, table, pager, record-lock, status and error components; the incident
      list and incident editor as the reference screens; Playwright tests and the axe crawl
      over `/app`; `.claude/skills/frontend-conventions/SKILL.md`; the `run-demo` skill;
      `ARCHITECTURE.md`. Gets `security-review` and the access-focused reviewer.
- [x] **Report** the moment `frontend-conventions/SKILL.md` is on `master` (reported 2026-11-26).

**Item finished.** Left for later items: incident creation, offenses, people, narratives, NIBRS and lifecycle
actions in React (they link to the Blazor pages); lock takeover in the banner (built since, in `LockBanner`, once the API had it);
the map key and start point in `/agency/settings` (1.25 slice F); a render test of `IncidentScreen` with server
validation errors; a Docker image build check (not run locally: Docker Hub rate limit).

## Summary

A React and TypeScript single-page app in `web/`, built by Vite into
`Modules.Records.UI/wwwroot/app/` and served by the same host at `/app/`, beside the Blazor
pages that remain. It signs in with the existing Identity cookie through `/api/v1/auth`,
talks only to `/api/v1`, and decides nothing the server decides. The shell ships the
patterns every later screen copies, written down in the `frontend-conventions` skill, so
the other tracks can build their new-module screens without inventing their own.

## Who it is for

- **Patrol officer** (`Documents/personas.md`): keyboard-first entry that does not stall
  on a weak in-car connection, dark mode at night, a visible lock and draft state.
- **Records clerk and sergeant**: dense, sortable, paged lists; clear lock holders.
- **The other sprint tracks**: a shell and a conventions skill to build their screens in.
- **The demo audience**: a modern, coherent look that shows the rewrite is real.

## Decisions taken

The open questions in `Documents/frontend-stack-decision.md`, settled. Each is easy to
change later; none is a domain rule.

| Question | Decision | Why |
|---|---|---|
| Where the app lives | `web/` at the repository root, its own `package.json` and lockfile | The simplest choice the decision named; one repository, one PR per change across API and screen |
| Where it is served | `/app/` on the UI host, same origin as `/api/v1` and the Blazor pages | Same-origin cookie, no CORS, no second deployable. Blazor keeps `/`, `/incidents` and the rest until each page moves; Caddy needs no change |
| Component approach | **React Aria Components** (headless, accessible primitives) styled by our own CSS | Its combobox, table, date field, dialog and focus management meet WCAG 2.1 AA and keyboard use out of the box; headless keeps the theme ours |
| Styling | **CSS Modules** per component over **design tokens as CSS custom properties** (`web/src/theme/tokens.css`), light and dark, two densities | A change of direction is a token change; no runtime CSS-in-JS (CSP-friendly), no utility-class churn |
| Fonts and icons | Self-hosted from npm (`@fontsource/*`, `lucide-react`), bundled by Vite | No CDN, so the CSP stays `'self'` for the app's own assets |
| Router | **TanStack Router**, code-based routes, one `routes.tsx` per area added on one line in `web/src/router.tsx`, `basepath: '/app'` | Typed path and search parameters (list filters, sort and page live in the URL). Code-based rather than file-based (changed while building the shell): no generated route tree for parallel tracks to conflict over |
| Server data | **TanStack Query** over a typed **`openapi-fetch`** client | Caching, retries, background refresh; one client that adds the antiforgery header and maps problem details |
| Forms | **React Hook Form** with **Zod** schemas | As decided in D0. The server stays the authority (see [Validation](#forms-and-validation)) |
| Types from `/api/v1/openapi.json` | A committed snapshot, `web/openapi/v1.json`, checked by a .NET test; `openapi-typescript` turns it into `web/src/api/schema.gen.ts` on every build | A renamed C# record fails `dotnet test` (snapshot stale), and once regenerated fails `tsc` where a screen used the old name. No running server needed to build the front end |
| Unit and component tests | **Vitest** with **Testing Library** and **vitest-axe** in jsdom | Fast, Vite-native |
| End-to-end tests | **Playwright** against the real published host (`scripts/run-local-demo.sh`), plus the existing **axe** crawl extended to `/app` | The same production-equivalent instance the demo checks use; Playwright is already the repo's browser tool |
| Lint and format | ESLint (typescript-eslint, react-hooks, jsx-a11y) and Prettier | jsx-a11y catches missing labels before review |
| Node | Node 22 LTS, pinned in `web/.nvmrc` and `engines` | The version in the cloud sessions and on GitHub's runners |
| Package manager | npm with `package-lock.json`, `npm ci` everywhere, `npm audit --audit-level=high` in CI | Mirrors the NuGet audit gate (high and critical fail) |
| Demo visitor sign-in | The shell's "Explore the live demo" opens the first page (`/account/login`, with the page asked for as `returnUrl`), whose form posts the Razor Pages demo handler (`/Account/Login?handler=Demo`) with the antiforgery token | Reuses the reviewed per-visitor account flow; no new authentication endpoint. The demo and its roles are explained in one place |
| Second-factor enrolment | Stays on the Razor page `/account/mfa`; the shell links there on `mfa-required` | Enrolment is a security flow with QR codes and recovery codes; it moves later, not in the shell |
| Reference screens | The incident list and the incident editor (fields, location, occurred-on, lock) in React at `/app/incidents` | They exercise every shared component; the Blazor incident pages stay the primary ones until incidents move (sprint rule: changes to existing pages stay in Blazor) |
| How Blazor users reach `/app` | At first one "New interface (preview)" link in the Blazor navigation; since December 2026 the pages the host still serves draw the app's own menu and header ([Layout and navigation](#layout-and-navigation)) | So opening one does not look like leaving the app |
| Theme direction | Three prototypes; the shell continues with the recommended one; the owner may switch at a checkpoint, which is a token-file change | See [Theme prototypes](#theme-prototypes) |

## Layout of `web/`

```
web/
  package.json, package-lock.json, .nvmrc, tsconfig.json, vite.config.ts, eslint.config.js
  openapi/v1.json              committed OpenAPI snapshot (generated by the .NET test, never hand-edited)
  index.html                   the app entry
  prototypes.html              the theme prototypes entry (dev and preview only, not in the production build)
  src/
    main.tsx                   router, query client, theme
    api/                       schema.gen.ts (generated, gitignored), client.ts, problems.ts, queries per area
    auth/                      session query, sign-in, second factor, demo visitor, route guard
    theme/                     tokens.css (one block per direction, light and dark), density, global.css
    components/                shared components (form fields, data table, pager, lock banner, status message, dialog)
    layout/                    app frame, navigation, header, skip link, page header
    routes/base.tsx            root, sign-in and signed-in routes; router.tsx adds each area's routes
    features/incidents/        the reference screens' forms, columns and hooks
    prototypes/                the three theme prototypes and their fixture data
  e2e/                         Playwright tests against the published host
```

## Serving from `Modules.Records.UI`

- `vite build` writes to `Modules.Records.UI/wwwroot/app/` (`base: '/app/'`), a gitignored
  folder. `dotnet publish` then includes it as ordinary static web assets, so
  `MapStaticAssets` serves the hashed files with compression and long-lived caching.
- `Program.cs` maps `MapFallbackToFile("/app/{**path:nonfile}", "app/index.html")`, so a
  deep link such as `/app/incidents/42` loads the app. Client routes therefore never
  contain a dot (`:nonfile` would send them to the Blazor 404 page).
- `index.html` is served `Cache-Control: no-store` (through
  `StaticFileOptions.OnPrepareResponse` on the fallback), so a deploy is picked up on the
  next load and the page is not kept in the back/forward cache with records on it. Vite's
  `-[hash]` names are not fingerprints the .NET SDK recognises, so `MapStaticAssets` serves
  them with an ETag and revalidation, not as immutable; that is accepted (one 304 per file
  per load). A host test asserts the headers.
- After a deploy an old tab may ask for a chunk that no longer exists: that is a 404
  through the Blazor error page. The app listens for `vite:preloadError` and reloads once.
- If `wwwroot/app/index.html` is missing (a back-end-only build), `/app/` is a 404 and
  nothing else changes.
- The fallback is anonymous: the page itself holds no data (there is no fallback
  authorization policy). The app calls `GET /api/v1/auth/me`; a 401 shows the sign-in
  screen. `index.html` is a static asset, which `MfaEnforcementMiddleware` lets through, so
  a session that has not passed a second factor does reach the app; its first API call then
  answers 403 `mfa-required` and the app navigates to enrolment (see
  [Sign-in](#sign-in-and-the-session)).
- `SecurityHeadersMiddleware` already covers the app: scripts, styles and fonts are
  `'self'`, `connect-src 'self'` covers the API, and `style-src 'unsafe-inline'` covers
  React Aria's style attributes. Vite emits no inline script. `font-src` has no `data:`,
  so `build.assetsInlineLimit` keeps font files out of inlining. A Playwright test checks
  that no `/app` page reports a CSP violation.

## Build, CI, `Dockerfile` and the local demo

- **`Dockerfile`**: a `node:22.x` stage (pinned minor version) runs `npm ci` and
  `npm run build` in `web/`; the .NET build stage copies its output into
  `Modules.Records.UI/wwwroot/app/` before `dotnet publish`, and a
  `test -f /app/publish/wwwroot/app/index.html` fails the image build if the app is
  missing, like the existing Blazor script check. `.dockerignore` gains
  `Modules.Records.UI/wwwroot/app/` and `web/node_modules/`, so a stale local build is never
  copied in.
- **`deploy.yml` `Build & Test`**: unchanged for .NET. A new job, `Front end`, runs in
  `web/`: `npm ci`, `npm audit --audit-level=high`, `npm run lint`, `npm run typecheck`
  (which regenerates the types from the snapshot first), `npm test`, `npm run build`. The
  image publish needs both jobs. The conductor is asked to make `Front end` a required
  check.
- **OpenAPI snapshot**: a test in `Modules.Records.UI.Tests/Api/` fetches
  `/api/v1/openapi.json` from `ApiTestHost` (with `Api:OpenApiAnonymous` set for that
  host) and compares it with `web/openapi/v1.json`. The file is written normalised (keys
  sorted, two-space indent, LF line endings, `web/openapi/*.json text eol=lf` in
  `.gitattributes`), so a diff shows only what changed. When it differs the test fails and
  says how to update: run the same test with `UPDATE_OPENAPI_SNAPSHOT=1`, which writes the
  file. Every PR that changes the API therefore commits the new snapshot, and the
  `Front end` job typechecks the screens against it. **The snapshot is never hand-merged:**
  after merging `master`, regenerate it (the same rule as migration snapshots). Other
  tracks must be told (see [Effect on other tracks](#effect-on-other-tracks)).
- **`a11y.yml`**: installs Node, builds `web/` (through `run-local-demo.sh`), crawls the
  `/app` pages with the existing axe crawl at desktop and phone width in light and dark,
  and runs the Playwright end-to-end tests (`npm run e2e` in `web/`) against the same
  instance. `@playwright/test` in `web/` stays at the version the workflow installs.
- **`scripts/run-local-demo.sh`** builds `web/` when its sources are newer than
  `wwwroot/app/index.html`, then publishes as today. Without `npm` it warns and skips, but
  under `CI=true` it fails, so a CI crawl never runs against a missing app. `--no-web`
  skips it. The `run-demo` skill gains the `/app` URLs and the shell's test commands.
- **Development**: `npm run dev` in `web/` serves the app on port 5173 and proxies
  every path outside `/app/` (the API, the Razor account pages and their `/css` and `/lib`,
  mugshots) to the running host (`DEMO_BASE`, default `http://127.0.0.1:8080`), so the
  cookie stays same-origin.

## Sign-in and the session

All of it goes through the existing API and pages; the shell adds no authentication rule.

- **The notice** (roadmap 1.5 PR 4, CJIS AC-8): the anonymous `GET /api/v1/auth/options` gives its text, its version and
  whether a tick is asked for. No field or button shows before it, a failed read offers "Try again", and the password sign-in
  sends the version shown (the demo's sends none: `Documents/rulings/1.5.md`, 28 December). `notice-not-acknowledged` (the text
  changed since) reads it again.
- **Password**: `GET /api/v1/auth/antiforgery`, then `POST /api/v1/auth/sign-in` with the
  token. `second-factor-required` moves to the code step; `signed-in` stores the returned
  user in the session query and goes to the return path.
- **Second factor**: `POST /api/v1/auth/sign-in/mfa` with an authenticator code or, behind
  "Use a recovery code", a recovery code. Wording as on the Razor page. A code works once (roadmap 1.5 PR 5a), so the
  same one is refused at the next sign-in or unlock.
- **Must enrol** (`403 mfa-required` at sign-in, which leaves no session): the screen
  explains and links to `/account/login?returnUrl=%2Fapp%2F`. The user signs in there
  again, `MfaEnforcementMiddleware` sends `/app/` to enrolment with that return URL, and
  enrolment returns into the app. The shell builds no enrolment.
- **A session without a second factor** (403 `mfa-required` from any other call, `/me`
  included): a full navigation to `/account/mfa?returnUrl=<current /app path>`.
- **The layout**: on a computer the notice stands beside the fields (`SignInScreen.module.css`, `.columns`); at 40 rem and below, and
  for a code or a message alone, it is one narrow column.
- **Demo visitor**: a link, "Explore the live demo", to the first page (`/account/login`), which says what the demo is and lets
  the visitor choose a role (the owner, 28 December: `Documents/rulings/1.5.md`). It carries the page asked for as `returnUrl`.
  Shown only when the server says the demo is enabled (see [API gaps](#api-gaps)). The first page's form posts to
  `/Account/Login?handler=Demo`; the handler creates the visitor account and lands on `/app/start`, or on the page `returnUrl`
  names when that is a local, percent-encoded address other than the site root (`LoginModel.DemoLandingUrl`). A failure
  renders the page again with its message. The form also sends the role chosen (`DemoRole`):
  [As built: the demo's role](#as-built-the-demos-role).
- **The first page** (`/account/login`, with the project panel): one line on the app and the demo button, both in view on a
  phone; then a picture of one report at a desk and on a phone, what to look for, and the sign-in card with the notice in it,
  which the bar's "Sign in" link opens on; after a refused sign-in the card comes first, with the reason. The demo's button has no
  notice above it and no sentence about one. The bar's links are the
  place for further public pages. The mark, type and colours are this app's, set for every sign-in page in `wwwroot/css/app.css` (`.ar-auth-body`). The pictures are
  in `wwwroot/images/first-page/`, retaken with `scripts/demo-browser/first-page-pictures.js` when the report's page changes.
- **About this demo** (roadmap 0.1): `/app/about` is a public page, like sign-in, that says the data is fictional, lists what the demo shows and how to explore it, and, where the server's `About` settings name them, who built it (`builtBy` of the same options). It links to no code. The first page's bar links to it. Shown only where the demo sign-in is on (anonymous `GET /api/v1/auth/options`); elsewhere the address is not found.
- **Features page**: `/app/features` (`web/src/features/features-page/`) is public like About and shown only where it is. It says what the app does, with pictures of the seeded demo and links to the records that show it: a signed-out visitor who follows one signs in and lands on that record. The first page's bar, About and Home link to it, and its "Open the demo" goes to the site's root: the first page for anybody signed out. It claims only what the demo does today, so a PR that changes a screen, a record or a default role it names corrects its text, and its pictures are retaken with `scripts/demo-browser/features-pictures.js`.
- **Token handling**: the antiforgery token is held in memory only, fetched again after
  sign-in, sign-out and any `antiforgery` 400. Before replaying a request after such a
  400, the client re-reads `/me`: it retries once only if the `userId` is unchanged;
  otherwise (another tab signed in as someone else) it clears the cache and shows sign-in,
  so an action is never replayed as a different user. Nothing about the session is written
  to `localStorage`, `sessionStorage` or IndexedDB; the cookie is HttpOnly.
- **Return path**: parsed with `new URL(value, location.origin)`; accepted only when the
  origin is the app's and the decoded pathname starts with `/app/` and has no `..`
  segment; anything else becomes `/app/`. Tests cover `//evil`, `/\evil`,
  `https://evil/app/` and `/app/..%2f`.
- **Expiry**: a 401 with code `unauthenticated` from any route outside `/auth/sign-in*`
  means the session has ended. (A wrong password or code is also a 401, with code
  `sign-in-failed`, and is shown on the form.) The app then clears the query cache
  (records must not linger on a shared car computer) and shows the sign-in screen with the
  current path as the return path.
- **Shared computers**: the cache is also cleared on every sign-in, and whenever `/me`
  answers a different `userId` the page reloads from scratch (nothing in memory survives); sign-out in one tab is broadcast to the others
  (`BroadcastChannel`), which clear and show sign-in; on `pageshow` with `persisted` (a page
  restored from the back/forward cache) the app clears the cache and re-checks `/me`.
- **No background keep-alive**: nothing polls on a timer while the user is idle, so an
  unattended screen does not count as activity and locks at the agency's idle limit (roadmap 1.5 PR 3a: one timer to the
  next moment the page acts on, `auth/sessionLock.ts`; the server's session row decides)
  (`ActivityCircuitHandler`, `ApplicationMaintenanceMiddleware`). TanStack Query refetches
  on window focus and after the user's own actions only, not on reconnect (a car computer on patchy coverage
  reconnects often).
- **The idle lock** (roadmap 1.5 PR 3b, CJIS AC-11): at the lock time, having asked `GET /api/v1/auth/session`, the
  shell shows the lock screen (`layout/LockScreen.tsx`) over the whole viewport: the header, the navigation and every
  portal (an open dialog, popover or menu) are hidden, `inert` and `aria-hidden`, the cover is the top-most layer, and the
  title drops the record's number. The page keeps its state and unsaved work. It unlocks through
  `POST /api/v1/auth/reauthenticate`: the password, plus an authenticator or recovery code once inactivity reached 30
  minutes (every unlock at the default limit), or "Continue" for a demo-button session; "Sign out" is always there. A 401
  `session-locked` from any call shows the lock screen, never sign-in; reads refused meanwhile wait and are made again
  after the unlock (`retryQuery`), and a record lock's renewal refused so is a failure, like being offline. Shown again
  (`visibilitychange`, `pageshow`, `focus`), the page covers itself at once when its own lock time has passed, then asks
  the server. While covered the app does not navigate (the browser's Back included), and the cover comes down only for the page's own user (`/auth/me` is checked first). Tabs of one session lock and unlock together (the session channel; news is a reason to ask). Warnings
  (`layout/SessionWarning.tsx`, fixed): two minutes before the lock, with "Stay signed in", and 15 and 5 minutes before
  the absolute limit, at which the shell clears its cache and shows sign-in, locked or not.
- **Sign-out**: `POST /api/v1/auth/sign-out`, clear the cache, broadcast, go to the
  sign-in screen. The header's "Sign out" first lets a screen holding unsaved input ask in its own words, while the
  session is still open (`signOutAskingFirst`, `web/src/auth/session.ts`); Cancel keeps the page and the session. Once
  the session has ended (the lock screen's "Sign out", another tab, expiry, the absolute end) sign-in shows without a
  screen's prompt (`showSignIn`): nothing can be saved, and the prompt would keep the page on show. A session that ended by
  itself comes back to the page after sign-in (from the home page, to the starting screen); one somebody signed out of does not, so the next person starts on their own
  starting screen (3.11 PR 11). Another user signed
  in (news from another tab naming another user, or the session query's `/auth/me` naming someone else) loads
  `/app/start` afresh the same way, with no "Leave site?", the page hidden first and its title the app's
  (`startAfreshForAnotherUser`), as the lock leaves for `/account/unlock`. The lock's and the replay guard's same-user
  check (`sameUserStillSignedIn`) shows sign-in instead (`showSignIn`).
- **Multi-agency users** (classic B0, `classic-B0-active-agency.md`): the API acts in the
  agency the signed-in session works in, which `/auth/me` names (`agencyId`, `agencyName`,
  with `homeAgencyId` and the `agencies` it may switch to). The client states the agency its
  page loaded for in `X-Active-Agency` on every request. The header shows the agency's name;
  for a user of several agencies it is a select (`AgencySwitcher.tsx`) that, after a
  confirmation, sends `PUT /api/v1/auth/active-agency`, clears the query cache, tells the other
  tabs (`agency-changed` on the session channel) and loads the user's start, `/app/start`, afresh (D16). It is disabled,
  with the reason beside it, while the tab edits under a record lock or holds typed input. A tab
  that learns the session moved (the broadcast, a 409 `agency-changed`, or `/auth/me` naming
  another agency) restarts when idle; when editing it keeps the work under a blocking notice
  (`AgencyChangedNotice.tsx`): switch back and carry on, or discard and continue (D17). A switch
  does not touch record locks (D14), and nothing agency-specific is kept in browser storage
  (D18). A not-found page tells a user of several agencies the record may be in another (D20),
  and a link may carry `?agency=<id>`: the shell asks before switching and removes it from the
  address (D21). The classic header moves the same session (B0a2, D19).
- **Permissions in the UI**: navigation entries and actions are shown from the
  `permissions` list in `/auth/me`. That only hides what the server would refuse; the
  server's 403 is still handled everywhere (a role edit can land mid-session).

## Layout and navigation

- Skip link first, to `<main id="main-content">`; focus moves to the page's `h1` after each
  change of page inside the app (as `FocusOnNavigate` does in Blazor), but not on the first load, so the skip link is
  the first Tab stop and a screen reader starts at the top. A navigation on the same path (search parameters, a replace
  that clears history state) leaves focus where it is unless the control that had it went away or was disabled, and a
  screen that focuses a notice itself claims focus (`claimFocus`); `document.title` is
  "{Page} — Authority Records".
- Header: agency, user and role, theme (light, dark, system) and density (comfortable,
  compact) controls, sign-out. Theme and density are this device's choice, else the user's default from the server,
  both kept in `localStorage` (they hold no record data; `Documents/specs/3.11-customization-layers.md`, "As built: PR 8").
- Primary navigation (`<nav aria-label="Primary">`), declared once in
  `web/src/layout/navigation.tsx`. Entries without a React screen are plain links to the page the host
  still serves (full page load, same cookie); they move into the app as screens land. Collapses to a
  drawer on phone width.
- The menu opens with **Daily work**: Home, Search and the few places the person's own job uses, by the standard roles
  they hold (`layout/dailyWork.ts`; the table is below). What they may open is wider than what they come for, since a
  role is given permissions for coverage too, so the rest stands in groups of like kind, folded, one press away: Patrol,
  Indexes, Investigations, Records, Reports and Administration (in three parts: People and access, Lists and templates,
  System). A place under Daily work is taken out of its group, so each is in the menu once, and a group with nothing
  left is not shown. Personal (My settings, Help) stays open; Display, the theme and density, is the last fold. Each
  person sees only what their role can open.
- A role the agency made is not in the table: its work is read from what it may do (writing reports, holding evidence,
  submitting to the state, reviewing what comes in). Beside a standard role only the kinds of work that make a job count,
  not writing or reviewing. Somebody whose roles name no place (one that only reads, a Super user) finds the first of
  the groups open instead.
- What a person folds or opens is kept for them on the device (`layout/menuFolds.ts`), in `localStorage` as the theme is.
  A folded group still shows the entry of the page that is open, and beside its heading how much waits in the entries it
  hides (Incoming review, Interfaces).
- A row of the menu is `--menu-row`: 36 px with a mouse or where Standard was chosen, 32 px under Compact, and the
  touch target on a touch screen with no density chosen, under Touch and in the drawer. A patrol officer's whole menu is about 725 px high; every
  role's Daily work is on a laptop's first screen, and what a longer menu leaves below the edge is its last headings.
- The host draws the same menu and header around the pages it still serves (`NavMenu.razor`, `MainLayout.razor`), so
  opening one does not look like leaving the app: the entries come from `Modules.Records.UI/Shared/menu.json` and the
  colours from `wwwroot/css/tokens.css`, both written from `web/` by `npm run menu`, and `hostFrame.test.tsx` fails when
  either is behind. Both menus start with the page's own entry in view, and fold the same groups (`js/menu.js`).
  `HostMenu.Groups` works out Daily work as `menuGroups` does, from the same lists: `npm run menu` writes them too.

  | Standard role | Daily work, after Home and Search |
  | --- | --- |
  | Patrol officer | Incidents, Arrests, Citations, Field contacts, Calls, Names, Vehicles |
  | Patrol supervisor | Incidents, Arrests, Citations, Field contacts, Calls, Cases, Reports |
  | Investigator | Cases, Incidents, Arrests, Names, Vehicles, Evidence, Warrants |
  | Investigations supervisor | Cases, Incidents, Arrests, Names, Warrants, Reports |
  | Records clerk, records supervisor | Incidents, Arrests, Names, Incoming review, Records requests, Reports to check (where on), NIBRS work queue, Possible duplicate names |
  | Evidence technician | Evidence, Property, Incidents, Names |
  | Command staff | Reports, Analytics, Public outputs, Incidents, Cases |
  | Crime analyst | Reports, Analytics, Incidents, Calls, Field contacts, Beats and districts |
  | Agency administrator | Users, Roles, Personnel, Picklist items, Agency Settings, Interfaces, Logs |
  | Dispatcher | Calls, Names, Locations, Vehicles, Warrants, Protection orders |
  | Auditor | Logs, Evidence, Interfaces (no Home or Search: the role reads no records) |
  | Internal affairs investigator | Incidents, Arrests, Names, Reports |
  | Custodian of records | Adds none: the role is held beside one that reads records |
- A demo banner (`role="status"`) for demo users, as in Blazor.

## Shared components

Each is a thin layer over React Aria and the tokens, with a Vitest test including an axe
check.

| Component | What it does |
|---|---|
| `TextField`, `TextAreaField`, `SelectField`, `PicklistField`, `DateTimeField`, `CheckboxField` | Label bound to the control, required marker hidden from screen readers and spelled out, description and error tied by `aria-describedby`, `aria-invalid`. Registered with React Hook Form through one `FormField` wrapper |
| `Form` | Error summary (`role="alert"`) listing every error as a link to its field; on a failed submit focus moves to the summary (an improvement on Blazor, which does not move focus) |
| `DataTable` | React Aria table: caption, `aria-sort` headers with real buttons, keyboard row navigation, a row link, a stacked card layout that keeps every label when the list's own width has no room for its columns (1.23 PR 5) |
| `Pager` | `nav` with "Previous page", "Next page", rows-per-page, a polite live range; page, page size and sort in the URL |
| `StatusMessage` | `role="alert"`/`assertive` for errors, `role="status"`/`polite` otherwise, dismissible, never auto-hides |
| `ProblemMessage` | Renders a problem-details error by its `code` (not its status), with the trace id for `server-error` |
| `LockBadge`, `LockBanner`, `useRecordLock` | Who holds the lock, edit mode with the lock, renewal, release, the lock-lost state |
| `ConfirmDialog`, `UnsavedChangesGuard` | Modal dialog with focus trap; blocks route changes and tab close with unsaved edits |
| `EmptyState`, `PageHeader`, `Spinner` | As in Blazor |

### As built: `DateTimeField` (usability backlog item 4)

`web/src/components/DateTimeField.tsx`, bound to React Hook Form as `FormDateTimeField` (`components/form.tsx`), is the
one way a screen enters a date and time: the incident's Occurred on (create and editor), the arrest's Arrested at, the
citation's issue date and time and court appearance, a case step's Done on, a release request's Received at, an
attachment's Taken or signed at, a warrant's history times, and the daily activity report's shift. `TextField` no
longer takes `type="datetime-local"`.

- A labelled group of two parts named after the label ("Occurred on, date", "Occurred on, time"): the browser's date
  control, and the time of day typed as `1430`, `0930`, `930`, `14:30`, `9.30`, `14` (the hour) or, on a 12-hour
  clock, `2:30p`, `230pm`, `2 PM`, `12a` and `12p` (`time/typedTime.ts`, `parseTypedTime`). On leaving the time it is
  shown back as `HH:mm` on the 24-hour clock, whatever the agency's display clock, so the officer sees what was read;
  a time not understood says "Type a time such as 1430, 14:30 or 2:30p." under the field.
- **Now** fills both parts from the clock of the zone the field is in (`timeZone`, the record's or the agency's), and
  counts as typing (a form that drops its "which of a repeated hour" answer on a new time drops it). It is not offered
  read only, before the zone is known, or for the court appearance (`showNow={false}`: never now).
- The value is the one the `datetime-local` input gave (`2026-11-26T14:30` on that clock), so every form's checks and
  its handling of a repeated or skipped hour (`resolveLocal`, the agency's `AmbiguousLocalTime` and
  `NonexistentLocalTime`) are unchanged. A value only half entered (a date without a time, a time without a date, a
  time not understood, or, once the date part is left, a date the browser holds half typed) is kept as typed
  (`joinDateTime`), never as blank, so
  the form refuses it ("Enter a date and time.") instead of reading it as a cleared time; `isPartialDateTime` tells
  one where a form has no such check (the daily activity shift).
  A date still half typed when a form is saved from the keyboard (the browser fires no change for it) reads blank with
  `validity.badInput` on the date part, which carries the field's id: the citation editor checks it at save, as it does
  for its date-only fields.
- The zone's short name stands beside the time ("CST", "CDT"; "CDT/CST" in the hour a clock change repeats), for the
  date entered, else today (`zoneAbbreviationFor`, `time/zonedTime.ts`), and is read with the time part. No field
  carries a sentence naming the zone; a note names one only when a stored time was recorded in another zone (a
  citation issued on another agency's clock).
- The time part keeps the text keyboard on a phone or tablet, on purpose: `14:30` and `2:30p` need `:` and a letter.
- The field's `id` (the error summary's link and React Hook Form's focus) is the date part's. Tests set and read the
  field with `web/src/test/dateTime.ts` (Vitest) and `fillDateTime` (`web/e2e/helpers.ts`).

### As built: `HeightField` (usability backlog item 9)

`web/src/components/HeightField.tsx`, bound to React Hook Form as `FormHeightField` (same file), is the one way a
screen enters a person's height: the name form, a name's "Record a description", the Names list's Height from and to,
and the arrest's and the citation's copy of the person. Each is one box labelled Height; the two feet-and-inches boxes
and the "Height (inches)" box are gone.

- Typed as `510` or `600` (NCIC's HGT shape: feet, then two digits of inches; after a `0`, as in `070`, inches, as a
  licence's barcode encodes them), `5-10`, `5 10`, `5/10`, `5'10"`,
  `5′10″`, `5 ft 10 in`, `6'` or `6 ft` (feet alone), `70"` or `70 in`, or two digits alone (`70`, inches). One digit
  alone is feet. Inches after feet are 0 to 11 (`components/typedHeight.ts`, `parseHeight`).
- On leaving the box an understood height is shown back as `5'10"` (so `70` is seen to mean 5 feet 10 inches); a
  height not understood ("Type a height such as 510, 5-10, 5'10" or 70 (inches).") or outside the validators' 1 to 120
  inches ("Height must be from 1 inch to 10 feet.") is said under the box as it is left, and the form refuses it.
- The form's value is the text as typed; a stored height loads as `5'10"`; the save sends inches (`heightInches`),
  null when the box is blank. The arrest and citation form field is `sHeight`.
- The phone keyboard is the number pad: digits type every height (`510`, `70`). A hardware keyboard can type the rest.
- A read view shows a height with `formatHeight` (`5′ 10″`), the citation's copy of the person included.

### As built: `InfoTip` (usability backlog item A)

`web/src/components/InfoTip.tsx` puts a field's help behind an (i) beside its label, so an explanation a user needs once
no longer stands under the field on every visit. Every shared field takes it as `help`, beside `description`:
`TextField`, `SelectField`, `CheckboxField` and `FileField` (`fields.tsx`), `DateTimeField`, `SearchComboBox` (and so
`ChargePicker` and `LocationPicker`), and the form wrappers that pass their props on (`FormTextField`,
`FormDateTimeField`, and a screen's own wrappers that take `help`).

- **The (i).** A React Aria `DialogTrigger`: a button named "Help", with the field's label as its description (a name
  holding the label would also answer a search for the field's own control by its label), at least `--link-target`
  (24 px at a desk, the touch target with a touch screen; layout rule R2) with negative block margins so a label with
  help is no taller than its neighbours. With a touch screen the lower 8 to 10 px of its box lie under the top of the
  control, which is painted over it and takes a tap there, so about 34 px of it answers a tap (24 px is WCAG 2.5.8's
  minimum). A press, a tap, or Enter or Space opens a popover dialog named "Help: <label>"; Escape, a press outside or
  the button again closes it, and focus returns to the button. It is a Tab stop after the label (the owner's ruling,
  `rulings/usability.md`, 19 December). It carries `data-info-tip`, and every "focus the field's first button"
  selector skips it (`useFocusFirstInvalid`, the dialogs that focus their first field), since it comes before the
  control.
- **Read with the field.** The help is also the field's description, visually hidden after the visible description
  (`FieldDescription`, `FieldHelpText`), so a screen reader reads it with the field as before; the popover only shows
  it. A field with no help renders as it did, with no (i).
- **Which note goes where.** `description` stays visible for what the user must see while entering: an error or a load
  failure, a refusal or what the user's role cannot do, a warning or caution (legal, privacy, the audit trail, a record
  that cannot be changed afterwards, what a change overwrites, officer safety), the record's state or a live preview or
  count, and a short limit ("Optional.", "Up to 50 characters.", "8 digits, if any."). Anything else that
  explains what a field is for or how it is used is `help`. A note that held both was split ("Optional." kept, the rest moved). An example moved into the `placeholder` where the box is always
  editable (a search box, a dialog, the agency setup): the name pickers ("Doe or Doe, J"), the location, incident,
  business and picklist searches, the charge picker ("Words, a statute or a code"), the time zone id, the agency name.
  On a record form, which is also its read view, an example stays in the help, so an empty read-only box shows no
  grey text.
- **Left as they were.** The sign-in screen (outside this item's risk), the prototypes, and every note the rule above
  keeps visible. The amendment note was already said once, in the review slot, so the item's "once in the mode bar"
  needed no change.
- Tests: `InfoTip.test.tsx` (read with the field, opened by a press and by the keyboard, Escape returns focus, a
  select's and a combo box's list untouched, the checkbox, date-time and file fields, axe, never the focused invalid
  field).

### As built: the value look (entered data stands out)

On every record screen, what somebody typed or chose is the heaviest text, and the app's own words step back, so a
reader finds the record's facts without reading the prompts round them.

- **Tokens** (`theme/tokens.css`): `--color-value`, the strongest text colour of each direction and theme, with
  `--value-weight` (600; 700 in the Field direction) and `--value-prose-weight` for long typed text (500; 400 in
  Field). `tokens.test.ts` holds the value colour to at least the body text's contrast on every surface.
- **Shared fields** (`components/fields.module.css`, `ChoiceField.module.css`): a control's text, a selected option,
  a ticked checkbox and a chosen file take the value look; a placeholder is muted and italic; an unchosen select, an
  empty date box and a read-only field showing a stand-in are muted.
- **Read views** (`theme/global.css`): `dt` is muted, `dd` takes the value look. Screens write `<Dd>`
  (`components/Value.tsx`), which marks a stand-in ("Not recorded", "—", "[Withheld]", `isStandIn`'s list) so the
  app's word for "nothing here" or "not shown to you" never looks like something a person entered; `<StandIn>` does
  the same outside a list. "None" and "Unknown" are not in the list, because an officer can choose them: the screen
  marks them where it writes them for an empty value (`<Dd standIn>`), as it does a sentence of its own (a refusal, a
  "Withheld: …" with its reason). A rule or a law stated in full reads as plain text at full strength.
- **A muted class on a value** loses to the value look only through its own `dd.` rule: `dd.mono:not([data-stand-in])`
  in the four sheets whose monospace is muted for lists, so a plate, VIN or serial number reads as an entry.
- **A time still on another zone's clock** (the agency's zone changed since) shows the zone it was recorded in, beside
  the time and in a note, until it is changed (`DateTimeField`'s `recordedIn`, `otherZoneLabel`).
- **Notes** were cut to what must stay in sight (errors, warnings, legal cautions, state) in a few words; the rest
  moved behind the (i) or into a placeholder ("Next number if blank"). A record's page title no longer shows a
  loading message as its headline.
- Tests: `theme/valueLook.test.tsx` (no bare `<dd>`, the rules, no muted class on a value, the vocabulary, the marking), `tokens.test.ts`,
  `DateTimeField.test.tsx`, `zonedTime.test.ts`.

## Server data and record locks

- One query key factory per area (`['incidents', 'list', params]`,
  `['incidents', id]`). Mutations invalidate the keys they change. No optimistic update
  of a locked record: the server answer is shown.
- `useRecordLock(area, id)` runs the page's flow: **Modify** acquires the lock
  (`POST /{id}/lock`), the form becomes editable, **Save** sends the `PUT`, **Release**
  sends `DELETE /{id}/lock`.
- **Renewal** (`POST /{id}/lock/renew`) happens on user input, at most once every third of
  the agency's lock timeout, as `IncidentDetails.razor` does, never on a timer alone, so an
  abandoned screen lets its lock lapse.
- **Expiry warning** (WCAG 2.2.1): a visible countdown in the lock banner, and an
  announced warning (`role="alert"`) a minute before the lock lapses, with **Keep editing**,
  which renews it. At expiry the screen leaves edit mode and keeps the unsaved values on
  screen with a "your lock lapsed" message and **Modify again**.
- **Refusals**: a 409 shows `lockedBy`; a renew or save refused because the lock was lost
  or taken over keeps the user's edits on screen and says what happened.
- **Locks belong to the user, not the tab.** On load, if the record says the signed-in user
  already holds the lock (another tab, or a reload), the screen offers **Resume editing**
  instead of acquiring again, as Blazor does. Leaving the route or closing the tab releases
  the lock (`fetch` with `keepalive`) only if this tab acquired it and no other tab of the
  same user is editing the record: tabs announce "editing" and "stopped" on a
  `BroadcastChannel` with a per-tab id. Releasing on unload is a convenience; the lock's
  timeout is what guarantees it lapses.
- **Seeing other people's locks**: the record is refetched on window focus, after the
  user's own actions, and every 30 seconds only while the user has given input in the last
  two minutes (see [No background keep-alive](#sign-in-and-the-session)). A SignalR hub is
  not needed for the shell.
- **Lock takeover** (#127, a supervisor with `LockTakeoverRoles`) is in the lock banner, over
  `POST /{id}/lock/take-over`, for every record type the API has it for; the banner links to
  the Blazor record page only for a type it has not. How a screen gets it:
  `.claude/skills/frontend-conventions/SKILL.md`, "Record locks".
- **Escape** releases the lock only when no popover, menu or dialog consumed the key.

## Forms and validation

- Each form has a Zod schema for what can be checked without the server (lengths from the
  validators, required fields, formats). Its output type is checked against the
  generated request type with `satisfies`, so a renamed contract field breaks `tsc`.
- The server is the authority. A `400 validation` maps its `errors` keys
  (`Details.Description`, `IncidentNum`) onto form fields through one map per form; keys
  with no field go to the error summary. Domain refusals (422) and lock conflicts (409)
  show as a `ProblemMessage`, never as a field error.
- Lengths and other rules are not invented on the client: each one names the C# validator
  it mirrors in a comment, and a rule that is a per-agency setting (required fields, the
  numbering format) is read from the server, never hard-coded.
- Date and time: instants are sent with their offset and the record's IANA zone, as the
  API expects (`UpdateIncidentRequest`); the entry field shows the zone it is in.

## Accessibility (carried over from the Blazor pages, WCAG 2.1 AA)

Skip link and focused `main`; focus to `h1` on navigation; labelled `Primary` navigation
and a `main` landmark; every control has a bound label; required markers spelled out;
status and errors in live regions; sortable headers with `aria-sort` and real buttons;
tables with captions; the visible label kept in the accessible name on phone layouts
(WCAG 2.5.3); icon-only buttons labelled, icons hidden; dialogs modal, labelled and
focus-trapped; toggles with `aria-expanded`/`aria-pressed`; colour never the only signal
(locks and statuses carry text); visible `:focus-visible` outlines; text contrast 4.5:1 and
UI contrast 3:1 in both themes and every direction; targets of at least 24 px everywhere and 44 px
where a touch screen is present under the default Automatic density (48 px under Touch), with 16 px
field text there (roadmap 1.23, D8 to D10). Checked by `eslint-plugin-jsx-a11y`, `vitest-axe` per component and the axe
crawl per page.

## Keyboard shortcuts

The four hotkeys (New `Alt+N`, Modify `F2`, Save `Alt+S`, Release `Escape` by default)
work in the shell the same way, read from the bindings in `/agency/settings` (the person's own, else
their agency's, its region's or the product's: roadmaps 5.3 and 3.11), and are listed in a
shortcut panel.

The command palette (roadmap 2.5) opens on `Ctrl+K`, or `Cmd+K` on a Mac, and from the "Go to" box in the middle of the
header, which looks like the field it opens and drops down in its own place. It
jumps to a screen the sidebar shows, or opens an incident, arrest, citation or protection order by a typed number
(the by-number routes). A jurisdiction's own binding of the same key wins, and a key pressed inside another dialog is
left to it (`web/src/layout/CommandPalette.tsx`).

## Theme prototypes

Three directions for the incident list and an incident entry form, over fixture data, at
`/app/prototypes.html` in the dev and preview servers. Every colour, type and spacing
choice is a token; the components are shared, only the token block differs.

1. **Night shift**: dark-first, cool slate with a signal-amber accent, condensed sans and a
   monospace for record numbers. Dense; reads like a dispatch console.
2. **Case file**: light-first, warm paper neutrals and deep ink blue, a serif for headings
   over a plain sans. Reads like a well-kept file.
3. **Field unit**: high-contrast, large type and touch targets, a hyperlegible face, strong
   status colour blocks. Built for a tablet in a car.

Each gets desktop (1440×900) and phone (390×844) screenshots in light and dark, for both
screens: 24 PNG files in `Documents/frontend-prototypes/<direction>-<screen>-<viewport>-<theme>.png`.
The recommendation goes to the conductor with the paths; the shell continues with it.

## API gaps

The shell needs these and the API has none of them today. They are small, read-only
additions; the shell adds them in PR 3 unless the conductor assigns them to the API
session:

- **`GET /api/v1/agency/settings`**: the signed-in user's agency's name, IANA time zone,
  state, time display format, how ambiguous and non-existent local times are handled
  (`AmbiguousLocalTime`, `NonexistentLocalTime`), the record and narrative lock timeouts,
  the incident required fields, and the hotkey bindings, each with its code
  default when unset. One read the other tracks extend with their modules' settings,
  instead of growing `/auth/me`. Signed in, no permission beyond that (the pages read the
  same values for any signed-in user); tenant from the principal.
- **`GET /api/v1/auth/options`**, anonymous: whether the demo sign-in is offered
  (`Demo:Enabled`). Nothing else.
- **Lock takeover** over HTTP: built in 1.25 slice A, and the banner uses it (see above).

## Effect on other tracks

- **Every PR that changes `/api/v1`** must commit the regenerated `web/openapi/v1.json`
  (`UPDATE_OPENAPI_SNAPSHOT=1` on the snapshot test), and regenerate it again after
  merging `master` rather than hand-merging it. The test failure says so. The conductor is
  told when this lands, so it can add the rule to the sprint's merge step.
- **No React screen before the conventions skill is on `master`** (sprint rule).
- New-module screens go in `web/src/routes/<area>/` and `web/src/features/<area>/`, one
  area per track, so tracks do not edit the same files; the navigation entry is the only
  shared line.

## Testing

- Vitest: every shared component (behaviour and axe), the problem mapping, the validation
  error mapping, the return-path check, the antiforgery retry's user check, the lock hook's
  renew throttling, expiry warning and tab coordination.
- Playwright (`web/e2e/`, against the published host): password sign-in as the local
  admin with a second factor, a wrong password staying on the form, demo visitor sign-in,
  sign-out (and the other tab following), an expired session returning to sign-in,
  the incident list's sort and paging in the URL, editing an incident under the lock, the
  409 when a second browser holds it, a server validation error shown on its field, no
  console or CSP errors, keyboard-only use of the editor.
- .NET: the OpenAPI snapshot test; a host test, with its own temporary web root holding an
  `index.html` (so it does not depend on a local `npm run build`), that `/app/anything`
  returns the app with `no-store` and `/app/assets/missing.js` is a 404; tests for
  `/agency/settings` and `/auth/options` in `Modules.Records.UI.Tests/Api/`, including
  another agency's settings never being readable and `/auth/options` saying nothing else.

## Not in the shell

Moving name search (the next item), offline entry (3.10), saved views,
autosaved drafts, enrolment and password change in React, a SignalR hub, per-agency client
credentials, and removing any Blazor page.

## As built: the demo's role

A visitor chooses who they are when they enter the public demo, and can change it from the banner (roadmap 0.1), so they see
how the menus, actions and records differ by role. The server decides everything; the first page and the shell only ask.

**The roles.** `Modules.Records.UI/Demo/DemoVisitorRoles.cs` is a closed list of three, and a request names a key of it, never a
role of the product:

| Key | Shown as | The account holds |
|---|---|---|
| `supervisor` (chosen unless another is) | Supervisor | what the demo account holds: Supervisor and InvestigationsSupervisor |
| `patrol` | Patrol officer | Officer |
| `records` | Records clerk | Records |

Each has exactly what its role has in the product, as the demo agency configures it. The supervisor's and the clerk's lines say that
the guided tour is included: it is offered to a visitor who may open every stop, and an officer has no Incoming review. No key leads to an administrator's role. A
missing or empty key is the supervisor, as before there was a choice, so scripts and the deploy's visitor check are unchanged;
anything else is refused.

**One stay, one account for each role.** `DemoVisitorAccounts` makes the account on first use. A stay's accounts share the number and
the random token in their user names (`visitor-{number}-{token}[-patrol|-records]@…`, `DemoVisit`), which the server makes and reads
from the stored account, never from a request. The user name is unique, so a stay cannot get two accounts for a role. What the
visitor did in a role stays under that account's name, so changing back finds it. No migration.

**Entering** is the demo button's form post, with `DemoRole`. **Changing** is `PUT /api/v1/auth/demo-role` (`{"role": key}`,
`Api/DemoRoleApi.cs`); both go through `Demo/DemoEntry.cs`, the one place that signs a visitor in without a password. A change of role
is a new session: the one held ends, the new one ends when that one would have (12 hours after the visitor came in), and the audit has
a row for each that says the visitor changed role. A request still on its way with the cookie of the one that ended is refused without
deleting the browser's cookie (`SessionEndReasons.DemoRoleChanged`), which is the new session's by then. For the same reason a demo
visitor's cookie is never issued again, as other users' are by the check of the account each minute
(`ActiveUserSecurityStampValidator`): a late answer would put the old one back. The refusals are rows too, counted by the sign-in limit (`SignInThrottle`).

- Anybody but a demo visitor gets 404, and so does everyone where the choice is not offered.
- A role not on the list: 400. The page is shown again with a message, on the way in.
- The hour's visitor accounts used up (`Demo:Visitors:MaxNewAccountsPerHour`): 429 `demo-limit`, and the visitor keeps the role they
  have. On the way in, a supervisor still gets the shared demo account, as before; the other two are refused with a message, never
  handed another role.
- The stay's account for that role is being made by another request, or was deactivated or locked: 409 `demo-role-unavailable`.

**Where it is offered** (`DemoRoleChoice`): the demo is on, visitors get accounts of their own (`Demo:Visitors:Enabled`), and the demo
button signs in to the seeded demo account. Where an administrator pointed it at another account (`Demo:LoginEmail`), visitors are what
that account is, with no choice. `GET /api/v1/auth/options` lists the roles (`demoRoles`, empty where there is no choice) and
`/auth/me` names the visitor's (`demoRole`).

**The limits are the same for all three.** Each account has the visitor's create quota (its own, as a new visit has) and write size,
counts toward the hour's cap and the quota all visitors share, is deleted with the others after its retention, and cannot change its password or
address. The Records role holds the court order register's permissions, which a visitor could not reach before, so every change of a
court order is refused to a visitor in any role (`court-order.demo`, `CourtOrderRules.ChangesCourtOrder`): visitors share the demo's
records, and an order can close or remove them for everybody.

**In the app** (`web/src/layout/DemoBanner.tsx`, `web/src/auth/demoRole.ts`): the banner names the role and opens "Switch role". The
button is disabled, with the reason beside it, while the page holds an edit, typed input or something shown only once. After the
server agrees, the page tells the other tabs (another user is signed in, so they start afresh), hides itself, clears the cache and loads the same
address when the other role's menu has its entry, otherwise that role's starting screen. The page still open ignores what the last
user's requests are answered meanwhile (`sessionEvents.announceChangedUser`). The administration pages the host serves show the
banner without the button.

Tests: `Modules.Records.UI.Tests/Demo/DemoRoleTests.cs`, `DemoVisitorAccountsTests`, `DemoRateLimitBehaviorTests` (court orders),
`web/src/layout/DemoBanner.test.tsx`, `web/e2e/demo-role.spec.ts`.

## As built: the demo's visits

Who has tried the public demo, for the installation's operator: whether anybody does, and how (roadmap 0.1; the owner's decisions are in
[`rulings/0.1.md`](../rulings/0.1.md)). An agency's own installation records nothing: only the demo's entry (`Demo/DemoEntry.cs`) does.

**What is kept.** One row for each visit (`RecordedDemoVisit`, table `DemoVisits`): when the visitor came in, the latest sign of them, the
roles they took, the address they came from, and the city, region and country that address is roughly in. A change of role stays one visit.
Never what a visitor opened, and nothing the browser is asked for. A row is deleted after a year (`RecordedDemoVisit.KeptFor`).

**Where.** In the accounts database (`authority_auth`), because a reset of the demo sets the records database aside, the audit log with
it, and because a visitor's account and sessions are removed after two weeks. Restoring that database from a snapshot takes the list back
with it, and the copy a deploy makes of it (`authority_auth_predeploy`) keeps its entries, a year old or not, until the next deploy replaces it.

**The address** is the connection's as the server sees it (`UiAuditOrigin.AddressOf`, the audit log's own). Behind Caddy that is the last
entry of `X-Forwarded-For`, which Caddy writes itself, replacing what a visitor sent. An address that is not one of the public internet's
(`PublicAddresses`) is kept, and has no place.

**The place** is found on this server, never by asking another one about a visitor. `IpPlaceDatabase` fetches DB-IP's free "IP to City
Lite" file (about 60 MB, 120 MB unpacked, no account) from `download.db-ip.com` when a visit from a public address first waits for it, into
`Demo:Visits:PlacesPath` (the system's temporary folder unless set, so in a container it is fetched again after each deploy), and again when a new
month begins. It sends the month and nothing else. `Demo:Visits:FindPlaces` = `false`
switches it off. A place is a guess: a phone or a VPN can show another city.

**A visitor does not wait for a place, and a failure stops nobody.** One row is written after the sign-in; if it cannot be, the log names the
kind of error, without the address, and the visitor comes in all the same. At most 300 visits an hour are recorded
(`DemoVisitLog.MostInAnHour`), and 30 of them from one address (`MostFromOneAddressInAnHour`), counted one visitor at a time, so a machine pressing the button neither fills the
list nor keeps the people of that hour out of it; many machines together could. An IPv6 address counts as its /64. Only coming in adds an entry: a
change of role adds none, so somebody whose visit was not recorded stays unrecorded. `DemoVisitUpkeep` does the rest every minute: how long each visit has lasted, copied from its session; the places of the new ones; and once a day the rows past their year. Until the file is there, places wait.

**Who sees it.** `/app/demo-visits` ("Demo visits", System; `features/installation/DemoVisitsScreen.tsx`) from
`GET /api/v1/installation/demo-visits`, with `super.audit-read`, which only Super holds: no role of an agency, so no visitor. The menu
has it, and the page exists, only where the demo is offered. Where it no longer is, the visits stay until their year is up, unseen in the menu; the
request still answers Super. No address of a visit is in the audit log's account changes (`AccountChangeReader`
leaves the table out) or in the application's log. The demo agency's audit log has the address of each sign-in, as it had before (roadmap 1.4),
for the holders of `audit.read` until the next reset; no role a visitor takes holds it.

**The project's own checks** (after a deploy and a reset, and on demand) come in by the same button. `scripts/demo-browser/lib.js` sends
the cookie `ar-demo-check`, and those visits are listed apart and left out of the count. Anybody can send it, which hides them among the checks and does nothing else.

**Not recorded:** somebody who types the demo account's address and password on the sign-in form instead of using the button. Where the button
leads to another account (`Demo:LoginEmail`), the role is still written as "Supervisor", the demo's name for the button's own.

## As built: the Help page

`/app/help` (`web/src/features/help/`), a menu entry under Personal for anybody signed in (roadmap 1.6, control SA-5).
The text is the guides listed in `guides.ts`, one file each: officers (`officerGuide.ts`), reviewers
(`supervisorGuide.ts`), investigators (`investigatorGuide.ts`), evidence (`evidenceGuide.ts`), records clerks
(`clerkGuide.ts`) and administrators (`administratorGuide.ts`). A guide's name is only the first part of its tasks'
addresses: whose work a task is never follows it. A step marks a screen label with `**…**`, shown in bold: check those
when a screen changes.

Help answers "what do you want to do?" with little to read or scroll. The first page (`HelpScreen.tsx`) is a search box
and the tasks' titles under eleven topics, about a screen at a desk; each task has a page of its own
(`/app/help/officer-write-a-citation`, `HelpTaskScreen.tsx`) with its steps, a link that opens the screen the task
starts from, "Good to know", a picture where one helps, and the other tasks of its topic beside it. A task's address when every guide was on one
page (`/app/help#officer-write-a-citation`) leads to its page.

- **Whose work a task is follows the menu, never a role's name** (`audience.ts`): a task names the menu entry it starts
  from (`menu`, the entry's label) and may name permissions it needs besides (`needs`, any one: writing, where the entry
  asks only for reading). The first page lists the tasks of somebody's work under "Your work" and the rest under "Other
  help", folded. The shell and Help read the menu's sections through one hook (`layout/menuSections.ts`), so Help makes
  no request of its own. Tests hold each `menu` to an entry the menu has, and list the few tasks somebody who only
  reads is offered: a new task whose steps write names its permission in `needs`.
- **The screen the person came from is offered first** ("On Citations"): `cameFrom.ts` notes the path of each screen the
  router lands on, in memory only, and Help lists the tasks that start from that screen's menu entry. Somebody who opens
  Help in a new tab, or from a page the host serves, gets no such block.
- **Search** (`searchHelp.ts`) is over the titles, each task's other `words` (ticket for citation) and its steps, in the
  browser: every word typed must be in the task, and a title that holds them comes first. What is typed goes nowhere.
- **A picture only where it finds the place on a busy screen faster than words** (`pictures.ts`, a task's `picture`):
  one file of each theme, and only the theme's own is shown and loaded, smaller than the screen it shows; it opens at
  full size. Two tasks have one: the top of a draft report with the list of what it still needs, and the Supervisor
  review box. `scripts/demo-browser/help-pictures.js` takes them from a local demo, as a demo visitor: run it when one
  of those screens changes. None is of a screen that was changing when they were taken (Home, Recent, "Go to", sign-in,
  the heat map).

The pages show no agency's data.
