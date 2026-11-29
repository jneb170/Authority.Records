# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Sprint paused since 2026-11-27 06:30 UTC

The multi-session sprint of 2026-11-26 (`Documents/sprint-2026-11.md`) stopped early, when
the owner's usage ran out. Until the owner restarts it, this file and the `ship` skill apply
unchanged: `master` must build and pass its tests, it deploys nightly (see "Deployment"), and no PR merges itself.
Two things from the sprint stand: new modules get React screens only, and the rules the
tracks agreed in the rule book's later sections still describe the code. To pick the work
up, read "Paused" at the end of `Documents/sprint-2026-11-state.md`: it lists every open
draft PR, and each of those carries a "Resume here" note at the top of its body. Remove
this section when the sprint is closed for good.

## Build and test commands

Use the solution root as the working directory.

```bash
dotnet restore -p:NuGetAuditMode=all -p:WarningsAsErrors="NU1903%3BNU1904"
dotnet build ./Authority.Records.sln --no-restore -c Release
dotnet test ./Authority.Records.sln --no-build -c Release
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

`Infrastructure.IntegrationTests` takes about a minute and is most of the full run. While iterating, run the affected test project with a `FullyQualifiedName` filter; run the full suite once before pushing.

CI runs every test project, `Infrastructure.IntegrationTests` included (in-memory SQLite), and a failing test blocks publish and deploy. A draft PR gets no CI: the builds, tests, crawl and smoke run once it is marked ready. A push to `master` skips its tests only when `scripts/ci/master-skip.py` finds the same tree already passed as a PR on top of a green `master`. The tests under `Infrastructure.IntegrationTests/Postgres` that need a real PostgreSQL (roadmap 1.6D) run in CI against the PostgreSQL on the runner image (`.github/actions/test-postgres`); locally they are skipped unless `AUTHORITY_TEST_POSTGRES` holds a connection string with no database, for example `Host=localhost;Username=postgres`. No tests carry a `Category` trait, so don't rely on category filters to select them. Check `.github/workflows/deploy.yml` before changing build, migration, publish, or deployment behavior.

## Running the demo locally (manual QA, screenshots, UI verification)

```bash
scripts/run-local-demo.sh --fresh       # production-equivalent instance on http://127.0.0.1:8080
node scripts/demo-browser/smoke.js      # Playwright crawl: errors + screenshots in /tmp/authority-demo/shots
scripts/run-local-demo.sh --stop
```

In Claude Code cloud sessions the live site and the GHCR image are unreachable, `dotnet` isn't preinstalled (unless the session runs in the owner's `Authority.Records` cloud environment, whose setup script installs the .NET 10 SDK). The script and `scripts/demo-browser/lib.js` work around both. Read `.claude/skills/run-demo/SKILL.md` (the `run-demo` skill) before driving the app. It covers accounts, seeded record numbers, the per-visitor demo create quota, and Playwright gotchas.

## Deployment

Production runs on a single AWS Lightsail instance: the UI host is built into a container image (`Dockerfile`), pushed to GHCR, and run with Docker Compose behind Caddy (`deploy/aws/`). Production uses PostgreSQL (since roadmap 1.6D's cutover), in the `db` container beside the app; its data, the Data Protection keys and mugshot uploads live on Docker volumes, and migrations apply on app startup. See `Documents/aws-deployment-guide.md`. Configuration that would have been an App Service setting is an environment variable (`deploy/aws/app.env` on the host).

The site is a public demo, but nobody relies on it being up or current at every moment, so a merge no longer deploys. `.github/workflows/nightly.yml` (09:07 UTC) compares `master` with the revision the demo reports and, if `master` moved, runs the crawl, the end-to-end tests, the PostgreSQL smoke and every test on it, then deploys it; then it resets the demo data (`.github/workflows/demo-reset.yml`: `deploy.sh reset` restarts on an empty records database, the accounts database is kept, so the seeder runs as on a first start). To deploy between nights, run `Build & Deploy (AWS Lightsail)` from the Actions tab. `deploy/aws/deploy.sh` snapshots the databases before each deploy and rolls back by itself if `GET /health` does not report the new commit; the workflow then signs in as a visitor with `scripts/demo-browser/check-deploy.js` and rolls back if that fails. The reset runs the same visitor check; `.github/workflows/demo-check.yml` runs it on demand only. Since several merges can deploy together, every migration must still let the previous image run. A migration must still let the app start against the seeded demo data, and a fresh database must get everything it needs from migrations and `DemoSeeder`.

## Architecture overview

Authority.Records is a law-enforcement records management system (RMS) for incident, arrest, and citation tracking. It is a layered .NET 10 application. Read `ARCHITECTURE.md` before making large cross-cutting changes.

**Projects:**
- `Modules.Records.UI` — Blazor Server main host and the HTTP API (`/api/v1`); registers `AddApplication()` and `AddInfrastructure(...)`, overrides `ITenantProvider` and `ICurrentUserContext` with the Blazor-aware implementations for pages and circuits (and the claims-only ones for `/api`), uses scoped UI services as thin wrappers over MediatR.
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

- **Two entry points, one pipeline.** Blazor pages call UI services in `Modules.Records.UI/Services/*.cs`, which send MediatR requests directly. The authenticated HTTP API (roadmap 1.25) lives in the same host under `/api/v1` (`Modules.Records.UI/Api/`) and sends the same MediatR requests, so permissions, validation, the demo quota, locks and lifecycle rules apply unchanged. Its areas so far, one per line so two PRs adding different areas merge cleanly:
  - sign-in
  - incidents
  - narratives
  - arrests
  - citations
  - cases
  - names
  - locations
  - property
  - persons on an incident
  - protection orders
  - picklists
  - charges
  - agency settings (1.26) and the settings and user names the React screens read
  - the agency's modules
  - the record prints and list exports
  - NIBRS

  Endpoints stay thin: no database access, no rules of their own. For `/api` requests the tenant and user come from the signed-in principal only (`HttpTenantProvider`, `HttpCurrentUserContext`), errors are problem details (`ApiProblems`), and unsafe methods need the antiforgery token. Its OpenAPI document is `/api/v1/openapi.json` (signed-in users only outside Development). Read `.claude/skills/http-api-conventions/SKILL.md` before adding or changing an endpoint. Other endpoints are only health (`HealthEndpoints`) and mugshot images (`MugshotEndpoints`).
- **`AppDbContext` is transient** — each MediatR handler gets its own EF Core context to avoid Blazor Server circuit concurrency issues. Do not change this to scoped.
- **`AuthDbContext` is scoped.** For pages and the Blazor circuit the UI host replaces `HttpTenantProvider` with `BlazorTenantProvider`, because SignalR-driven Blazor interactions cannot rely on `HttpContext`. Requests under `/api` keep the claims-only `HttpTenantProvider` (chosen per request scope in `RecordsApi`).
- **Application requests are `record` types** implementing `IRequest<T>`. Handlers and validators are `sealed` and co-located with their request inside the aggregate feature folders.
- **Audit is in the pipeline.** Every request carries `[Audited(AuditKind.…)]` beside `[RequiresPermission]`; `AuditBehavior`, outermost in the pipeline, records it (refusals included), and `RequestAuditCoverageTests` fails without it. Views and prints name their record (`Subject`/`SubjectKey` or `IAuditSubjectSource`), searches, lists and exports return items implementing `IAuditSubject`, a property holding an identifier or a secret carries `[AuditRedact]`, and each text property of a search or list carries `[AuditRedact(AuditMask.FreeText)]` (typed text) or `[AuditKeep]` (a code or sort field). See "Access audit" in `ARCHITECTURE.md`.
- **Validation** is centralized through `Modules.Records.Application/Common/Behaviors/ValidationBehavior.cs`. Add FluentValidation validators rather than duplicating validation in handlers or UI services.
- **Aggregate creation** goes through domain factories (`IncidentFactory`, `ArrestFactory`, etc.). Constructors are intentionally restricted; private parameterless constructors are reserved for EF materialization.
- **`AppDbContext.SaveChangesAsync`** persists domain events into the outbox and dispatches them in-process so projections update immediately. Read-model handlers must be idempotent because rebuild/replay paths exist.
- **Scheduled read-model rebuilds** run in infrastructure background services and can repopulate projections from aggregate tables. If persisted data looks correct before restart but wrong after restart, inspect the rebuild path as well as the write path.
- **Soft delete and tenant isolation** are enforced via EF Core global query filters. Use `IgnoreQueryFilters()` only when a test or admin flow truly needs deleted or cross-tenant data.
- **Pessimistic record locking** is a first-class feature. Check aggregate methods before bypassing lock ownership or lifecycle rules in handlers or UI flows.
- **Configurable, with defaults.** Agencies differ, so any agency-specific choice a feature makes (routing, numbering, required fields, deadlines, templates, which roles can do what) is a per-agency setting or picklist with a recommended default, not a hard-coded rule. A setting's key goes in `ConfigurationKeys` and the setting is declared once in `SettingsCatalog` (`Modules.Records.Application/Configurations/Settings/`) with its type, default, range or allowed values and legal floor, not as a `RuleFor` in `AgencyConfigurationValidators.cs`; values are stored in `AgencyConfiguration`, and new code reads them through `AgencySettings` (roadmap 1.26). Only what law or the CJIS Security Policy fixes stays fixed, and configuration may be stricter than the law but never looser. See "Configurable, with defaults" in `Documents/rms-feature-roadmap.md`.
- **Texas first, any state.** Texas is the first state supported and the default (`ConfigurationKeys.AgencyState` = `TX`), but the product must work in any state. Bake in state-specific logic only where it can't conflict with another state's law (a Texas form, the DPS code list, a Texas statute cited on a Texas document), and switch it on through `StateProfile` (`Modules.Records.Domain/Common/AgencyStates.cs`) rather than checking for Texas where it's used. Anything that differs between states, such as an age, deadline, statute citation or offense classification, is a per-agency setting whose default comes from the state profile. Agencies outside Texas must never see a Texas form or have a Texas statute cited for them. Server-side handlers enforce the gate, not just the UI (see `DpsListAvailability`).
- **EF Core migrations:** to add one, follow the "Migrations" section of `.claude/skills/production-operations/references/runbook.md` (one PostgreSQL set per context, and how to regenerate one without an empty migration).
- **PostgreSQL is the database (roadmap 1.6D).** `Build & Test` builds the schema on PostgreSQL, and the tests run on in-memory SQLite as well. A new `DateTime` property, in either context, needs a name ending in `Utc` (a UTC instant) or an entry in `DateTimeKindConvention.LocalNames` (a wall-clock time or calendar date), and no value conversion of its own; a new index filter needs its PostgreSQL form in `AppDbContext.PostgresIndexFilters`; a number shown to users follows the existing `RecordNumber` configurations. A search that should ignore case lower-cases both sides in the query. See `.claude/skills/production-operations/references/postgresql.md`. A model change adds one PostgreSQL migration per context it changes, nothing else (the runbook's "Migrations" section has the command).
- **No database credentials in tracked files.** No committed connection string carries a password: the PostgreSQL ones with a password exist only in `postgres.env` on the demo host (mode 600, written by `deploy/aws/deploy.sh`) and in `scripts/run-local-demo.sh`'s work directory, and CI's use the runner's local socket with none. For `dotnet run`, developers supply `ConnectionStrings__PostgresAppConnection` and `ConnectionStrings__PostgresAuthConnection` through user secrets (shared by `Modules.Records.UI` and `Shared.Infrastructure`) or environment variables. The SQL Server `DefaultConnection` (integrated security) remains until 1.6D PR 7 deletes it.
- **Tests use xUnit.** Domain tests construct aggregates directly and assert on both state and raised domain events. Integration tests use in-memory SQLite with real DI wiring rather than heavy mocking.

## Important files to read before deeper changes

- `ARCHITECTURE.md`
- `.github/workflows/deploy.yml`
- `Dockerfile` and `deploy/aws/docker-compose.yml`
- `Modules.Records.UI/Program.cs`
- `Shared.Infrastructure/DependencyInjection.cs`
- `Modules.Records.Application/AssemblyReference.cs`
- `Modules.Records.Application/Common/Behaviors/ValidationBehavior.cs`

## Suggesting next steps

Whenever you suggest a next step (a roadmap item, a follow-up fix, a PR to start), name the model and effort to run it with, plus a few words on why. Pick by the cost of a mistake, not the size of the change. Use the first rule that matches, so risk always outranks size and tier:

- **Fable 5.2, `high`:** planning a new step, and building its first slice (the step's first PR), in one of the hardest cross-cutting designs (1.3, 1.6D, 3.2, 3.3). The step's later PRs follow the rules below; for these four that means Opus 5.5 at `xhigh`.
- **Opus 5.5, `xhigh`:** work that touches access control or authentication, audit or another CJIS Security Policy control, evidence chain of custody, a statutory duty or a legal document, a state or FBI submission, CJIS hosting, or existing data, whatever its size or tier. For example: permissions (1.3, 1.3R), audit (1.4), sessions and sign-in (1.5, 4.5), the HTTP API (1.25), PostgreSQL (1.6D), production and CJIS readiness (1.6I, 1.6), NIBRS (1.2, 1.15, 1G.3), records release (1.19), sealing and expunction (1.20, 3.3), evidence custody (1.11), legacy import (3.2), state interfaces (1G.1, 1G.4), the hosting and AI data decisions (D3, D4), tier 0 issues on security, NIBRS codes, time handling or citations, and any migration that touches existing columns.
- **Opus 5.5, `high`:** other tier 1 and tier 1G features, and anything of size M, L or XL in `Documents/rms-feature-roadmap.md` (0.1 included).
- **Sonnet 5.5, `medium`:** small work with none of the risks above: other tier 0 issues, size S items such as tier 2 easy wins and tier 5 polish, doc updates, UI polish.

Anything no rule covers, such as the field client decision (D1), defaults to Opus 5.5 at `high`. Read-only search and summarizing subagents you delegate to are outside these rules: run them on Haiku 5.5 or Sonnet 5.5 at `low`, whatever the topic. `max` is for a single stubborn bug that `xhigh` didn't crack, not for planned work.

Effort here is the reasoning effort to run the suggested work with. It is not a `/code-review` level, and nothing in this section asks for `/code-review` at `max`.
