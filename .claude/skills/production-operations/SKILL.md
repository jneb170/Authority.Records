---
name: production-operations
description: Running Authority.Records as a system a police department depends on, as opposed to a demo - the operations runbook for this repository (deploy, verify, roll back, back up, restore, apply EF Core migrations (one PostgreSQL set per context since roadmap item 1.6D's cutover; SQLite is the tests' database only and SQL Server is retired), read logs, respond to an outage or a suspected breach), the list of gaps between the current Lightsail demo deployment and an agency-ready one (authentication hardening, encryption at rest, off-host backups, monitoring, high availability, CJIS hosting evidence), the move from SQLite and SQL Server to PostgreSQL (what differs between the three in this codebase, what the in-memory SQLite tests hide, and what CI, the local demo, the compose file and the nightly reset each need), and how to import an agency's legacy RMS data. Use this whenever a task touches the Dockerfile, docker-compose, Caddy, the deploy workflow, app.env settings, database provider or connection strings, a migration, a backup or restore, PostgreSQL, Npgsql, timestamp or case-sensitivity behaviour of the database, uptime, health checks, logging or alerting, data retention on the host, session or password settings, or a question such as "could a real department run this", "what would a CJIS audit ask", "how do we upgrade without losing data" or "how do we load their old records". Read it before adding a migration that changes or drops existing columns, and before changing anything under deploy/ or .github/workflows.
---

# Production operations

The live site is a public demo with fictional data. That shapes what exists today: one
small instance, PostgreSQL in a container beside the app with its data on a Docker volume, daily snapshots, migrations on startup, a
`/health` endpoint, automatic rollback of a failed deploy, and one nightly run that tests
`master`, deploys it if it moved and resets the demo data, with a visitor check whose
failure emails the owner. All of that is reasonable for a demo and none of it is negligent. The work of
this skill is knowing exactly which parts would have to change before a department put
real records in it, and operating what exists without losing data in the meantime.

A records system holds evidence. The standard is different from a typical web
application in three ways:

1. **Data loss is not recoverable by apology.** A lost arrest report can sink a
   prosecution. Backups are only real if a restore has been performed from them.
2. **Downtime has an operational cost at 3 a.m.** Officers write reports around the
   clock. There is no maintenance window nobody notices; there are only announced ones.
3. **Someone will audit it.** The agency answers to its state CJIS authority (Texas DPS)
   for how criminal justice information is stored, accessed and logged. Evidence of
   controls matters as much as the controls.

## Which reference to read

| You are working on | Read |
|---|---|
| Deploying, verifying, rolling back, backing up, restoring, migrations, logs, incident response on the current stack | `references/runbook.md` |
| What separates the demo deployment from one a department could run; what the database gives an agency; hosting for CJIS; a readiness checklist | `references/agency-readiness.md` |
| PostgreSQL or Npgsql: adding a `DateTime` property, an index filter, raw SQL in a migration, a text search or sort; a failing PostgreSQL step in `Build & Test`; anything in roadmap item 1.6D | `references/postgresql.md`, and the plan in `Documents/specs/1.6D-postgresql.md` |
| Loading an agency's existing records from its old system | `references/legacy-data-import.md` |
| Roadmap item 1.6: what a deployment holding real CJI needs control by control, staging and production, encryption and keys, off-account backups and the restore drill, alarms, the release process, the evidence package, and what is the owner's paperwork and not software | `Documents/specs/1.6-production-readiness.md` (its gap table and decisions), with `references/agency-readiness.md` and `references/terraform-aws.md` |
| Terraform, the AWS platform of roadmap item 1.6I, anything under `infra/`, the `AWS development` or `Infrastructure checks` workflows, OIDC roles, Terraform state, what a resource gives as CJIS hosting evidence | `references/terraform-aws.md`, and the decisions in `Documents/specs/1.6I-aws-platform.md` |

Source documents in the repo, which win over this skill when they disagree:
`Documents/aws-deployment-guide.md`, `.github/workflows/deploy.yml`, `Dockerfile`,
`deploy/aws/`, and the "Deployment" section of `CLAUDE.md`.

Related skills: `ncic-cjis` holds the CJIS Security Policy digest and its application
checklist; this skill maps those requirements onto this deployment and does not restate
them. `run-demo` covers starting a local production-equivalent instance, which is how to
rehearse most procedures here. `agency-structure-and-permissions` covers access control
inside the application.

## Working method

1. **Rehearse locally first.** `scripts/run-local-demo.sh --fresh` gives a
   production-configured instance on PostgreSQL. Try the migration, the restore or the config
   change there before touching the host.
2. **Take a backup before anything that changes data shape.** A migration, a bulk
   import, a provider switch. Confirm the backup file is non-empty and opens.
3. **Make migrations backward compatible with the previous image.** Rollback here means
   running the old image against the new schema, because migrations apply on startup and
   are not reversed by redeploying. See "Migrations" in the runbook.
4. **Change one thing per deploy** when the thing is infrastructure. Deploys are cheap; a
   combined schema change, Caddy change and settings change is not diagnosable.
5. **Write down what you did.** An agency's change log is audit evidence. In this repo
   the pull request is that record; say in it what was run on the host by hand.
6. **Never test against production data** and never copy real agency data into the demo,
   a development machine or a cloud session. CJIS requires synthetic data outside
   production.

## Hard rules

- No secrets in tracked files: no connection strings with passwords, no keys, no
  `app.env`. This is a `CLAUDE.md` convention and applies to documentation examples too.
- Do not remove or rename a Docker volume in `deploy/aws/docker-compose.yml`. The
  databases, the Data Protection keys, the mugshots and the attachments live on them.
- Do not change `AppDbContext` from transient or put the PostgreSQL data directory on network storage.
- Do not disable a failing migration or edit an applied migration. Add a new one.
- Do not delete audit trail rows to save space. Retention has a legal minimum; see
  `ncic-cjis`.
- Never run a destructive command on the host (volume removal, `docker system prune -a
  --volumes`, deleting database files, restoring over live data) without the owner's
  explicit go-ahead for that specific action.

## Honesty about verification

The procedures taken from `Documents/aws-deployment-guide.md` reflect what the repository
documents. Procedures this skill adds (`pg_dump` backup, restore drill, expand and
contract migrations) are standard practice but had not been executed against this
deployment when the skill was written. Each is marked. The first time one is used, run it
against a local instance, correct the skill if it was wrong, and remove the mark.
