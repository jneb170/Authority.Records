# Authority Records

A records management system (RMS) for law-enforcement agencies: incident reports, arrests and citations, plus the people and places connected to them.

**Live demo:** <https://authorityrecords.dev>. Choose a role (supervisor, patrol officer or records clerk) and click **Explore the live demo** to enter a fictional agency. No account is needed, and every person, address and record in the demo is made up.

## What it does

- **Incidents, arrests and citations.** Each has its own workflow, linked charges and free-text narratives. Records move through a lifecycle (Draft → Open → Closed → Archived) with rules for each step. For example, an incident can't close while its arrests are still open or its citations unissued.
- **Master Name and Location indexes.** A person or address is entered once and linked from every record it appears in, so a subject's history is one click away.
- **Pessimistic record locking.** Only one person can edit a record at a time. Locks renew while you work and expire when you leave, so a record is never stuck.
- **Multi-agency tenancy.** Jurisdictions and agencies are isolated with EF Core global query filters. Users can belong to several agencies and switch between them.
- **Role-based access.** A fixed catalogue of permissions held through Admin, Command, Supervisor, Officer, Investigator, Dispatcher, Records and Analyst roles; each agency can change what its roles hold on the Roles page, and every change is audited. Super administers jurisdictions.
- **Texas citation printing.** The official citation form is rendered as a server-generated PDF (QuestPDF) that matches the State layout.
- **Admin tooling.** Charge catalog (UCR/NIBRS), configurable picklists, hotkeys, read-model rebuilds, logs, and a fake-data generator.

## Architecture

```
Browser ──(React app and /api/v1)──▶ Modules.Records.UI
                                      │  thin endpoints
                                      ▼
                                 MediatR pipeline ── validation, demo rate limits
                                      │
                                      ▼
                          Modules.Records.Application  (CQRS commands / queries)
                                      │
                                      ▼
                           Modules.Records.Domain  (aggregates, factories, policies, events)
                                      │
                                      ▼
                    Shared.Infrastructure  (EF Core, Identity, tenancy, outbox, read models)
```

- **Domain-driven design.** Aggregates (`Incident`, `Arrest`, `Citation`, `Name`, `Location`) are created through factories and protect their own invariants: lifecycle transitions, lock ownership, soft delete and optimistic concurrency. They raise domain events for every change.
- **CQRS with MediatR.** Every use case is a `record` request with a co-located handler and FluentValidation validator. Cross-cutting concerns such as validation and abuse limits are pipeline behaviors.
- **Transactional outbox and read models.** `SaveChangesAsync` writes domain events to an outbox in the same transaction and dispatches them in-process, so projections update immediately. Background services retry failures and can rebuild projections from scratch.
- **One pipeline.** The React front end (`web/`) works through the authenticated HTTP API under `/api/v1`, whose endpoints send MediatR requests, so permissions, validation and lifecycle rules apply in one place; a few administration pages that are not yet ported send those requests in-process. Each handler gets its own transient `DbContext`.

[`ARCHITECTURE.md`](ARCHITECTURE.md) is the map of the components; it names the file under `Documents/architecture/` (or the skill reference) that holds each area's detail.

## Tech stack

C# · .NET 10 · ASP.NET Core · React · TypeScript · PostgreSQL · EF Core · REST API + OpenAPI · CQRS (MediatR) · Domain-driven design · FluentValidation · ASP.NET Core Identity · QuestPDF · xUnit · Vitest · Playwright · Docker · Caddy · AWS Lightsail · GitHub Actions

## Running locally

Requires the .NET 10 SDK and PostgreSQL 15 or later. The records and the accounts are two PostgreSQL databases (roadmap 1.6D). SQLite is only the tests' in-memory database, and SQL Server is no longer supported.

The quickest way is the script that runs the app the way the demo host does (published output, Production environment, the demo agency seeded). On Linux it installs and starts PostgreSQL if needed and creates its own role and databases:

```bash
scripts/run-local-demo.sh --fresh   # http://127.0.0.1:8080
scripts/run-local-demo.sh --stop
```

For `dotnet run`, give the app the two connection strings. No connection string with a password is committed, so put them in user secrets (`Modules.Records.UI` and `Shared.Infrastructure` share one store, which also serves `dotnet ef`) or in the `ConnectionStrings__PostgresAppConnection` and `ConnectionStrings__PostgresAuthConnection` environment variables:

```bash
dotnet user-secrets set "ConnectionStrings:PostgresAppConnection" "Host=localhost;Database=authority_app;Username=<role>;Password=<password>" --project Modules.Records.UI
dotnet user-secrets set "ConnectionStrings:PostgresAuthConnection" "Host=localhost;Database=authority_auth;Username=<role>;Password=<password>" --project Modules.Records.UI
dotnet run --project Modules.Records.UI
```

The app listens on <https://localhost:51753> and <http://localhost:51754>. On startup it creates the two databases when they are missing (the role must be allowed to, or must own them), applies the migrations, and seeds the demo agency, demo users and sample dataset.

`dotnet ef migrations add` and `has-pending-model-changes` don't connect to a database; the command for adding a migration is in the "Migrations" section of [`.claude/skills/production-operations/references/runbook.md`](.claude/skills/production-operations/references/runbook.md).

Or build the production container. It needs the same two connection strings, pointing at a PostgreSQL server it can reach; [`deploy/aws/docker-compose.yml`](deploy/aws/docker-compose.yml) runs it beside its own `db` container.

```bash
docker build -t authority-records .
```

```bash
docker run --rm -p 8080:8080 \
  -e ConnectionStrings__PostgresAppConnection="Host=<host>;Database=authority_app;Username=<role>;Password=<password>" \
  -e ConnectionStrings__PostgresAuthConnection="Host=<host>;Database=authority_auth;Username=<role>;Password=<password>" \
  authority-records
```

Then open <http://localhost:8080>.

## Working in the cloud

To work from any machine with a browser, open the repository in GitHub Codespaces (**Code → Codespaces → Create codespace on master**). The dev container in [`.devcontainer/`](.devcontainer/devcontainer.json) comes with the .NET 10 SDK, C# Dev Kit, an HTTPS dev certificate and restored packages. In its terminal:

```bash
scripts/run-local-demo.sh --fresh
```

The script installs and starts PostgreSQL in the container, and the app opens on forwarded port 8080. `dotnet test ./Authority.Records.sln` works there too and needs no database. `dotnet run --project Modules.Records.UI` (forwarded port 51753) needs a PostgreSQL server and the two connection strings, as above. The same container works locally with VS Code's **Dev Containers: Reopen in Container**.

## Tests

```bash
dotnet test ./Authority.Records.sln
```

- **Domain tests** construct aggregates directly and assert on both state and raised events.
- **Application tests** cover handlers and validators.
- **Integration tests** run the real DI container against in-memory SQLite.

## Deployment

Every push to `master` builds and tests the solution, unless the same tree already passed as a pull request on top of a green `master`; a nightly run (or one started by hand) publishes a container image to GHCR and deploys it over SSH to a single AWS Lightsail instance. The instance runs Docker Compose with Caddy, which handles automatic HTTPS. Databases, Data Protection keys and uploads live on Docker volumes, and the instance is snapshotted daily. See [`Documents/aws-deployment-guide.md`](Documents/aws-deployment-guide.md).

## About the demo

Each "Explore the live demo" click signs in a separate visitor account (for example "Demo Visitor 4821", a supervisor at the demo agency, or "Demo Officer 4821" for a patrol officer), so record locking, the audit trail and create quotas are per visitor. Open a record in two browsers and press Modify in both to see locking. Each visitor can create 30 records per hour, all visitors together 600 per hour (records made by Admins and the seeder don't count), and a save is capped at 64 KB, so the demo can't be used to fill the server. Visitor accounts are deleted after 14 days and can't change their password. Demo data is seeded once per agency by [`DemoDataset`](Modules.Records.UI/Demo/DemoDataset.cs). It goes through the same MediatR commands a user would trigger, so it passes the same validation, domain rules and projections.
