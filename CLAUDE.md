# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Build and test commands

Use the solution root as the working directory.

```bash
dotnet restore -p:NuGetAuditMode=all -p:WarningsAsErrors="NU1903%3BNU1904"
dotnet build ./Authority.Records.sln --no-restore -c Release
scripts/test-affected.py    # the tests the change touches; CI runs the whole suite
```

The restore is the one CI runs (`.github/workflows/deploy.yml`, "Restore dependencies"), so a local run fails on the same high and critical NuGet advisories.

Run an individual test project for faster feedback (`--no-build` reuses the Release build above, so rebuild after any edit):

```bash
dotnet test ./Modules.Records.Domain.Tests/Modules.Records.Domain.Tests.csproj -c Release --no-build
dotnet test ./Modules.Records.Application.Tests/Modules.Records.Application.Tests.csproj -c Release --no-build
dotnet test ./Modules.Records.UI.Tests/Modules.Records.UI.Tests.csproj -c Release --no-build
dotnet test ./Infrastructure.IntegrationTests/Infrastructure.IntegrationTests.csproj -c Release --no-build
dotnet test ./Api.Tests/Api.Tests.csproj -c Release --no-build
```

Run a single test using `FullyQualifiedName` filtering (more reliable than category filtering here):

```bash
dotnet test ./Modules.Records.Domain.Tests/Modules.Records.Domain.Tests.csproj --filter "FullyQualifiedName~Modules.Records.Domain.Tests.Entities.NameTests.Constructor_CreatesPerson_WithAllRequiredFields" -c Release --no-build
```

Run only what a change touches while iterating (after the build):

```bash
scripts/test-affected.py             # the tests for what this branch and the working tree changed, plus the tree-wide ones
scripts/test-affected.py --dry-run   # the plan only; --base REF compares against something other than origin/master
scripts/test-affected.py --full      # the whole solution, with the PostgreSQL tests
```

It maps changed files to test projects and `FullyQualifiedName` filters by folder and class name (a test file runs the classes it declares; a source file runs the tests named for its area; a file that names no area, a pipeline behavior or a data file runs the projects that build on it whole), and goes through `scripts/test-postgres.sh` when persistence, migrations or entity configurations changed. Any code change also runs the tree-wide tests (architecture, coverage, catalog, baseline and snapshot). A filter that selects no test fails the run. It selects by name, so it is a guide, not proof. **Do not run the whole suite before pushing:** CI's run on the PR is the full run. What to run locally, and the exceptions, are in the `ship` skill, "Which tests, when".

CI runs every test project, `Infrastructure.IntegrationTests` included (in-memory SQLite), and a failing test blocks publish and deploy. A draft PR gets no build or test (only the `Changes` jobs, and the deploy-script test when `deploy/aws/` changes): the builds, tests, crawl and smoke run once it is marked ready. A push to `master` skips its tests only when `scripts/ci/master-skip.py` finds the same tree already passed as a PR on top of a green `master`. The tests under `Infrastructure.IntegrationTests/Postgres` that need a real PostgreSQL (roadmap 1.6D) run in CI against the PostgreSQL on the runner image (`.github/actions/test-postgres`); locally they are skipped unless `AUTHORITY_TEST_POSTGRES` holds a connection string with no database, for example `Host=localhost;Username=postgres`. `scripts/test-postgres.sh` starts the local PostgreSQL, sets that variable and runs `dotnet test` with your arguments (the whole solution, `--no-build -c Release`, by default). No tests carry a `Category` trait, so don't rely on category filters to select them. Check `.github/workflows/deploy.yml` before changing build, migration, publish, or deployment behavior.

### Slow commands

Make slow commands finish sooner. Still run every test and check you normally would, just as often, including the slow ones. Split slow commands into parts that don't depend on each other and run them at the same time in one tool call. When you write a script to check or measure something, make it finish in about a minute, unless you need a longer run to get a reliable answer. Don't save time in a way that could overload the computer, damage the project or make the results less reliable. Before deleting something you didn't create, look at what it contains, and ask first if it holds anything the user didn't mention. Still ask for authorization when you normally would.

In this repository:

- **Can run together:** a .NET test run, the front end's checks as one chain (`npm run lint && npm run typecheck && npm test` in `web/`), `scripts/check-area-maps.py` and `scripts/check-cjis-evidence.py`.
- **Keep one at a time:** two .NET builds in the same working tree (they write the same output folders), `npm run typecheck`, `npm test` and `npm run build` (each writes the generated API types), a build and a `--no-build` test run that reads its output, and several whole .NET test projects at once (a loaded machine makes timing-sensitive tests fail).

## Running the demo locally (manual QA, screenshots, UI verification)

```bash
scripts/run-local-demo.sh --fresh       # production-equivalent instance on http://127.0.0.1:8080
node scripts/demo-browser/smoke.js      # Playwright crawl: errors + screenshots in /tmp/authority-demo/shots
scripts/run-local-demo.sh --stop
```

In Claude Code cloud sessions the live site and the GHCR image are unreachable, `dotnet` isn't preinstalled (unless the session runs in the owner's `Authority.Records` cloud environment, whose setup script installs the .NET 10 SDK). The script and `scripts/demo-browser/lib.js` work around both. Read `.claude/skills/run-demo/SKILL.md` (the `run-demo` skill) before driving the app. It covers accounts, seeded record numbers, the per-visitor demo create quota, and Playwright gotchas.

## Deployment

Production runs on a single AWS Lightsail instance: the UI host is built into a container image (`Dockerfile`), pushed to GHCR, and run with Docker Compose behind Caddy (`deploy/aws/`). Production uses PostgreSQL (since roadmap 1.6D's cutover), in the `db` container beside the app; its data, the Data Protection keys and mugshot uploads live on Docker volumes, and migrations apply on app startup. Configuration that would have been an App Service setting is an environment variable (`deploy/aws/app.env` on the host). Nobody relies on the public demo being up or current at every moment, so a merge no longer deploys: `.github/workflows/nightly.yml` (09:07 UTC) deploys `master` if it moved since the commit the last successful Nightly run checked, after the crawl, the end-to-end tests, the PostgreSQL smoke and every test, then resets the demo data (`demo-reset.yml`: `deploy.sh reset` restarts on an empty records database, the accounts database is kept, so the seeder runs as on a first start). To deploy between nights, run `Build & Deploy (AWS Lightsail)` from the Actions tab. `deploy/aws/deploy.sh` snapshots the databases before each deploy and rolls back by itself if `GET /health` does not report the new commit, and the visitor check (`scripts/demo-browser/check-deploy.js`) rolls back if it fails; the reset runs it too, and `demo-check.yml` runs it on demand only. The steps, the snapshots and the reset are in the runbook of the `production-operations` skill (`references/runbook.md`) and `Documents/aws-deployment-guide.md`: read them before changing `deploy/`, a workflow, a migration, `DemoSeeder` or the seed data.

Since several merges can deploy together, every migration must still let the previous image run. A migration must still let the app start against the seeded demo data, and a fresh database must get everything it needs from migrations and `DemoSeeder`.

## Architecture overview

Authority.Records is a law-enforcement records management system (RMS) for incident, arrest, and citation tracking. It is a layered .NET 10 application. Read `ARCHITECTURE.md` before making large cross-cutting changes. It is a map (about 30 KB): the overview, solution structure, runtime diagram and cross-cutting patterns, and an index naming the file that holds each project's or area's detail (`Documents/architecture/*.md`, or the `http-api-conventions` and `frontend-conventions` skills' `references/as-built.md`); read only the ones the work needs.

**`ARCHITECTURE.md` stays a map.** A feature's detail goes in its specification's "As built" section (add one if the spec has none) and the relevant area map (`Documents/area-maps/`), not in `ARCHITECTURE.md`. `ARCHITECTURE.md` changes only when a project, a cross-cutting pattern, the runtime picture or its index changes; a heading moved out of it keeps a one-line "Moved to <path>#<anchor>" pointer, because documents cite its sections by name. New detail is not added to the `Documents/architecture/` files and the API and front-end skills' `references/as-built.md` either: when a change makes their text untrue, correct it there.

**Projects:**
- `Modules.Records.UI` — Blazor Server main host and the HTTP API (`/api/v1`); registers `AddApplication()` and `AddInfrastructure(...)`, overrides `ITenantProvider` and `ICurrentUserContext` with the Blazor-aware implementations for pages and circuits (and the HTTP ones for `/api`, which read the signed-in session's agency), uses scoped UI services as thin wrappers over MediatR.
- `Modules.Records.Application` — CQRS use cases organized by aggregate area (`Incidents`, `Arrests`, `Citations`, etc.) with MediatR requests, handlers, and FluentValidation validators.
- `Modules.Records.Domain` — Aggregates, factories, lifecycle/state rules, soft-delete, optimistic concurrency, and domain events.
- `Shared.Infrastructure` — EF Core persistence, Identity, tenant resolution, audit, locking cleanup, outbox processing, and read-model background services.
- `Api` — Skeleton web host (tenant and exception middleware, no endpoints, no services registered, not in the container image); not an application boundary. The outbox processor and other background services run in `Modules.Records.UI`.

**Core flow:**

```
UI service or /api endpoint → MediatR command/query → domain aggregate(s) via IApplicationDbContext and factories → EF Core persistence → domain event dispatch → read-model/projector updates
```

**Core aggregates:** `Incident` (Draft → Open → Closed → Archived, with supervisor reopen from Closed), `Arrest`, `Citation`, `Charge` (reference data), `Case` (the investigative file on an incident), and the master-index records `Name`, `Location`, `Narrative`, `PropertyItem` and `Vehicle` (with its plates, person links and, per agency, `VehicleStatusEntry`). Cross-aggregate relationships are `IncidentArrestLink` and `IncidentCitationLink`.

## Key conventions

- **Two entry points, one pipeline.** Blazor pages call UI services in `Modules.Records.UI/Services/*.cs`, which send MediatR requests directly. The authenticated HTTP API (roadmap 1.25) lives in the same host under `/api/v1` (`Modules.Records.UI/Api/`) and sends the same MediatR requests, so permissions, validation, the demo quota, locks and lifecycle rules apply unchanged. Pages and UI services inject `ISender`, never `IMediator` or `IPublisher`: the host's `ISender` counts each request, so a closing circuit waits for it before Blazor disposes the contexts it reads through (`CircuitRequests`). Its areas are listed in the `http-api-conventions` skill ("Areas so far"). Outside systems have a route group of their own, `/api/v1/systems` (`Modules.Records.UI/Api/Systems/`), opened by a connection's key and never by a session: its tenant is the key's, and it has no user.

  Endpoints stay thin: no database access, no rules of their own. For `/api` requests (but `/api/v1/systems`, where the tenant is the key's and there is no user) the tenant and user come from the signed-in session only (`HttpTenantProvider`, `HttpCurrentUserContext`: the principal's jurisdiction and user, and the agency the server's session row works in, classic B0), errors are problem details (`ApiProblems`), and unsafe methods need the antiforgery token. Its OpenAPI document is `/api/v1/openapi.json` (signed-in users only outside Development). Read `.claude/skills/http-api-conventions/SKILL.md` before adding or changing an endpoint. Other endpoints are only health (`HealthEndpoints`), `/.well-known/security.txt` (`SecurityTxtEndpoints`), mugshot images (`MugshotEndpoints`) and the removed classic pages' addresses, the site's root among them, each a redirect to its React screen (a Super user's root to the Super pages) under the page's own policies (`ClassicRedirects`).
- **`AppDbContext` is transient** — each MediatR handler gets its own EF Core context to avoid Blazor Server circuit concurrency issues. Do not change this to scoped.
- **`AuthDbContext` is scoped.** For pages and the Blazor circuit the UI host replaces `HttpTenantProvider` with `BlazorTenantProvider`, because SignalR-driven Blazor interactions cannot rely on `HttpContext`. Requests under `/api` keep `HttpTenantProvider` (chosen per request scope in `RecordsApi`), which reads the agency the signed-in session works in (classic B0), never a claim or the request; those under `/api/v1/systems` get `SystemsTenantProvider`, which reads the key's.
- **Application requests are `record` types** implementing `IRequest<T>`. Handlers and validators are `sealed` and co-located with their request inside the aggregate feature folders.
- **Audit is in the pipeline.** Every request carries `[Audited(AuditKind.…)]` beside `[RequiresPermission]`, except the two that read and save the signed-in person's own theme, density, keyboard shortcuts, starting screen and lists (`GetMySettingsQuery`, `SetMySettingsCommand`), which carry `[OwnAccountRequest]` instead of a permission (owner, 22 and 23 December 2026: `Documents/rulings/3.11.md`), and what an outside system sends with its connection's key (`[InterfaceCallerRequest]`, a closed list; roadmap 1G.0 PR 3); `AuditBehavior`, outermost in the pipeline, records it (refusals included), and `RequestAuditCoverageTests` fails without it. Views, prints and changes name their record (`Subject`/`SubjectKey` or `IAuditSubjectSource`, from the request alone; a change about no record is listed in `ChangesNamingNoRecord` with why), searches, lists and exports return items implementing `IAuditSubject`, a property holding an identifier or a secret carries `[AuditRedact]`, and each text property of a search or list carries `[AuditRedact(AuditMask.FreeText)]` (typed text) or `[AuditKeep]` (a code or sort field). See "Access audit" in `Documents/architecture/audit.md`.
- **Validation** is centralized through `Modules.Records.Application/Common/Behaviors/ValidationBehavior.cs`. Add FluentValidation validators rather than duplicating validation in handlers or UI services.
- **Aggregate creation** goes through domain factories (`IncidentFactory`, `ArrestFactory`, etc.). Constructors are intentionally restricted; private parameterless constructors are reserved for EF materialization.
- **`AppDbContext.SaveChangesAsync`** persists domain events into the outbox and dispatches them in-process so projections update immediately. Read-model handlers must be idempotent because rebuild/replay paths exist.
- **Scheduled read-model rebuilds** run in infrastructure background services and can repopulate projections from aggregate tables. If persisted data looks correct before restart but wrong after restart, inspect the rebuild path as well as the write path.
- **Soft delete and tenant isolation** are enforced via EF Core global query filters. Use `IgnoreQueryFilters()` only when a test or admin flow truly needs deleted or cross-tenant data.
- **Pessimistic record locking** is a first-class feature. Check aggregate methods before bypassing lock ownership or lifecycle rules in handlers or UI flows.
- **Configurable, with defaults.** Agencies differ, so any agency-specific choice a feature makes (routing, numbering, required fields, deadlines, templates, which roles can do what) is a per-agency setting or picklist with a recommended default, not a hard-coded rule. A setting's key goes in `ConfigurationKeys` and the setting is declared once in `SettingsCatalog` (`Modules.Records.Application/Configurations/Settings/`) with its type, default, range or allowed values and legal floor, not as a `RuleFor` in `AgencyConfigurationValidators.cs`; values are stored in `AgencyConfiguration`, and new code reads them through `AgencySettings` (roadmap 1.26). Only what law or the CJIS Security Policy fixes stays fixed, and configuration may be stricter than the law but never looser. See "Configurable, with defaults" in `Documents/rms-feature-roadmap.md`.
- **Sprint rules that stand.** New modules get React screens only (`frontend-conventions` skill), and the rules the tracks agreed in the later sections of `Documents/sprint-2026-11.md` ("Rules added during the sprint") still describe the code. The sprint itself is closed: `Documents/sprint-2026-11-state.md`, "Closed".
- **Texas first, any state.** Texas is the first state supported and the default (`ConfigurationKeys.AgencyState` = `TX`), but the product must work in any state. Bake in state-specific logic only where it can't conflict with another state's law (a Texas form, the DPS code list, a Texas statute cited on a Texas document), and switch it on through `StateProfile` (`Modules.Records.Domain/Common/AgencyStates.cs`) rather than checking for Texas where it's used. Anything that differs between states, such as an age, deadline, statute citation or offense classification, is a per-agency setting whose default comes from the state profile. Agencies outside Texas must never see a Texas form or have a Texas statute cited for them. Server-side handlers enforce the gate, not just the UI (see `DpsListAvailability`).
- **EF Core migrations:** to add one, follow the "Migrations" section of `.claude/skills/production-operations/references/runbook.md` (one PostgreSQL set per context, and how to regenerate one without an empty migration).
- **PostgreSQL is the database (roadmap 1.6D).** `Build & Test` builds the schema on PostgreSQL, and the tests run on in-memory SQLite as well. A new `DateTime` property, in either context, needs a name ending in `Utc` (a UTC instant) or an entry in `DateTimeKindConvention.LocalNames` (a wall-clock time or calendar date), and no value conversion of its own; the entity configurations are written for PostgreSQL, so a new index filter is PostgreSQL SQL (identifiers in double quotes, `true` and `false` for booleans) and a number shown to users follows the existing `RecordNumber` configurations (`UseIdentityByDefaultColumn` and `HasIdentityOptions`). A search that should ignore case lower-cases both sides in the query. See `.claude/skills/production-operations/references/postgresql.md`. A model change adds one PostgreSQL migration per context it changes, nothing else (the runbook's "Migrations" section has the command).
- **No database credentials in tracked files.** No committed connection string carries a password: the PostgreSQL ones with a password exist only in `postgres.env` on the demo host (mode 600, written by `deploy/aws/deploy.sh`) and in `scripts/run-local-demo.sh`'s work directory, and CI's use the runner's local socket with none. For `dotnet run`, developers supply `ConnectionStrings__PostgresAppConnection` and `ConnectionStrings__PostgresAuthConnection` through user secrets (shared by `Modules.Records.UI` and `Shared.Infrastructure`) or environment variables.
- **Tests use xUnit.** Domain tests construct aggregates directly and assert on both state and raised domain events. Integration tests use in-memory SQLite with real DI wiring rather than heavy mocking. A value an assertion depends on is fixed or counted, never random (`NextIncidentNumber` in `MasterIndexHarness`), and a date that must not be in the future is a fixed one or days in the past, never the UTC date: for some hours after UTC midnight (six on US Central standard time) the agency is still on the day before. Digits are asserted absent from JSON or text that holds ids, timestamps or a trace id with `IdentifierLeakAssert` (in the integration tests; the domain and UI test projects link it, and another links it the same way when it needs it), not a bare `Assert.DoesNotContain`: a GUID holds four given digits about once in 4,500. A wait in a test is for an event, with a long guard against hanging, not for a number of seconds.
- **Generated files.** `web/openapi/v1.json` and the two EF model snapshots (`AppDbContextModelSnapshot.cs`, `AuthDbContextModelSnapshot.cs`) are marked `linguist-generated` in `.gitattributes` (collapsed on GitHub, still diffed) and are left out of the saved review diff unless the review covers an API contract or a migration (`ship` skill, `references/independent-review.md`). A `v1.json` conflict is fixed by merging `origin/master` and running `scripts/regen-snapshots.sh`, never by hand-merging. A snapshot conflict is fixed by merging `origin/master` and regenerating the migration per the runbook's "Migrations" section.

## Important files to read before deeper changes

- `ARCHITECTURE.md` (the map; its index names the detail file you need)
- `.github/workflows/deploy.yml`
- `Dockerfile` and `deploy/aws/docker-compose.yml`
- `Modules.Records.UI/Program.cs`
- `Shared.Infrastructure/DependencyInjection.cs`
- `Modules.Records.Application/AssemblyReference.cs`
- `Modules.Records.Application/Common/Behaviors/ValidationBehavior.cs`
- `Documents/core-files-digest.md`: the four big core files (`AppDbContext`, `AgencyScopeExtensions`, `RecordAccess`, `RecordRestrictionStamper`) with line ranges, so you read the member you need, not the file

## Spending context

Every character a session reads is billed again on each later turn, and review rounds read the most. So:

- **Read by range.** Use the Read tool with `offset` and `limit` (or `sed -n 'A,Bp'`), or `grep -n` first, instead of `cat` on a file over about 300 lines. A long file's headings (`grep -n '^#'`) say where to start. This holds for specifications, skills, `ARCHITECTURE.md`, the `Documents/architecture/` files and the core files above.
- **Read the diff once.** Save `git diff origin/master...HEAD` to a file and read that, rather than running it again; a reviewer is given the saved path (`ship` skill, `references/independent-review.md`).
- **Never read a saved tool result back whole.** When the harness says it saved a large output to a file, `grep` it or read a range.
- **Filter what a command prints** (`| head`, `--stat`, `grep`), and skip files already in your context (`CLAUDE.md` is).
- **Load a skill only when its description matches the task**, and read the reference files it names only for the part you need.

## Conductor runs

When the owner writes **"Run X/Y"**, for example "Run 3/5", it is a conductor run: up to two Opus sessions at once (Sonnet as needed, Fable queued), new work for X hours then finish what is running, nothing past Y hours without approval, no deploy unless asked. The rules and modifiers are in `Documents/conductor-runs.md`.

## Suggesting next steps

Whenever you suggest a next step (a roadmap item, a follow-up fix, a PR to start), name the model and effort to run it with, by the rules in the `next-steps` skill (`.claude/skills/next-steps/SKILL.md`): read it before you suggest one.
