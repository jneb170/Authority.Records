# Runbook for the current deployment

## Contents

- [The stack in one screen](#the-stack-in-one-screen)
- [Deploy](#deploy)
- [Verify a deploy](#verify-a-deploy)
- [Roll back](#roll-back)
- [Migrations](#migrations)
- [Back up](#back-up)
- [Restore](#restore)
- [Logs and what to look for](#logs-and-what-to-look-for)
- [Background processing](#background-processing)
- [Routine maintenance](#routine-maintenance)
- [When something is wrong](#when-something-is-wrong)
- [Suspected security incident](#suspected-security-incident)

Procedures marked **(not yet exercised)** are standard practice that had not been run
against this deployment when written. Rehearse them on a local instance first.

## The stack in one screen

| Piece | Where | Notes |
|---|---|---|
| Host | One AWS Lightsail instance, Ubuntu 24.04, `/opt/authority-records` | Provisioned by `deploy/aws/provision-lightsail.ps1` and `cloud-init.sh` |
| App | Container from `Dockerfile`, image `ghcr.io/<owner>/<repo>:<sha>`, port 8080, non-root | `Modules.Records.UI`, Blazor Server, `ASPNETCORE_ENVIRONMENT=Production` |
| Proxy | Caddy container, ports 80 and 443 | Automatic Let's Encrypt certificates, proxies to `app:8080`, WebSockets |
| Databases | SQLite files `/data/db/app.db` and `/data/db/auth.db` on volume `app-db` | Provider fixed in the image: `DefaultDatabaseProvider=Sqlite` |
| PostgreSQL | `db` container, `postgres:16-bookworm`, volume `pg-data`, databases `authority_app` and `authority_auth` (roadmap 1.6D) | Empty until the cutover. On a network only the app shares, no published port. The app's role `authority` and its password are in `postgres.env` (mode 600, created by `deploy.sh`, applied at every deploy, reset and rollback); the superuser has no network password and is reached only with `docker compose exec db psql -U postgres`, so by whoever has a shell as `ubuntu` |
| Keys | ASP.NET Data Protection keys on volume `app-keys` | Losing them signs everyone out and invalidates reset tokens; they are stored unencrypted |
| Uploads | Mugshots on volume `app-uploads`, outside the web root, served through `/mugshots/{id}` | |
| Settings | `.env` (written by each deploy: `APP_IMAGE`, `SITE_ADDRESS`, `ACME_EMAIL`) and `app.env` (hand-maintained, never overwritten, mode 600) | Any ASP.NET setting, `__` for nesting |
| Pipeline | `.github/workflows/deploy.yml`: Build & Test, Publish Image, Deploy to Lightsail | The last two run only on `master`, not on pull requests |

On the host Compose prefixes volume names with the project name: `authority-records_app-db`
and so on.

## Deploy

A merge to `master` deploys. The workflow restores with NuGet audit failing on high and
critical advisories, builds, runs every test project (integration tests included), builds and
pushes the image tagged with the commit SHA, copies the compose file, Caddyfile and `.env`
and `deploy/aws/deploy.sh` to the host, and runs `deploy.sh deploy` there: check that both
PostgreSQL credential files parse, pull (a failed pull stops here and puts `.env` back),
create `postgres.env` and `postgres-init.env` if they are missing, start the `db` container
and wait for it, set up the role `authority` (a database that does not become ready stops
the deploy here), stop the app, snapshot both kinds of storage
(the SQLite files to `/data/db/predeploy`; each PostgreSQL database that exists to
`<name>_predeploy`, one that does not recorded as absent in `predeploy-postgres`), start
the new image, and wait up to about three minutes for `/health` (from inside the compose
network) to report the new commit. If it does not, the script prints the app's logs and
rolls back by itself. At the end it prints `free -m` and `docker stats --no-stream`. A
deploy that stops before it stops the app (credential files, pull, database) puts `.env`,
the compose file and the Caddyfile back to the ones the running app was started with, so a
later reset never starts files that were never deployed; the rollback target is recorded
only once the snapshot has been taken. The workflow runs `deploy.sh deploy` detached
(`deploy-deploy.log` on the host), so a cancelled run cannot stop it, or its own rollback,
half way.
Which storage an image uses is read from the image's `DefaultDatabaseProvider`
(`docker image inspect`); the snapshot covers both whatever the image being replaced uses. Once the app is healthy, if the Caddyfile
changed, it applies it with `caddy reload` (or, if Caddy is not running or still sees the old
file, validates the new one and recreates Caddy). A Caddyfile Caddy rejects shows as a
workflow warning, never as a failed deploy or a rollback: Caddy keeps its running config and
the last working Caddyfile (`Caddyfile.applied`) is put back on disk, so a later restart cannot
load the bad one. A Caddyfile Caddy accepts but that breaks the site fails the visitor check
below, and `deploy.sh rollback` then puts back the Caddyfile from before the deploy
(`Caddyfile.rollback`) as well as the app image and databases. The job then runs
`scripts/demo-browser/check-deploy.js` from the runner against the public site (sign in as
a demo visitor, open the incident list and one incident) and runs `deploy.sh rollback` if
that fails. Deploys are serialised by a concurrency group and are not cancelled
mid-flight. `.github/workflows/demo-check.yml` repeats the visitor check every hour, and
`.github/workflows/demo-reset.yml` resets the demo data every night (see "Reset the demo
data").

Things to know before merging:

- **Integration tests run in CI, but only on in-memory SQLite.** A green build says
  nothing about the SQL Server provider (see `agency-readiness.md`).
- **Migrations apply at startup** on SQLite. A migration that fails stops the app from
  starting, and the deploy job reports failure with the logs.
- **Every deploy restarts the app** and drops every Blazor Server circuit. Users see the
  reconnect overlay and lose unsaved form state. For an agency, deploy at the quietest
  hour and announce it.

## Verify a deploy

1. The workflow's deploy job is green: `deploy.sh` printed `App is up (/health, revision
   <sha>)` and the visitor check printed `Deploy check passed.`
2. On the host: `docker compose ps` shows both containers up, and
   `docker compose logs --since 10m app` shows no exception after startup and no
   migration error.
3. Sign in, open an existing incident, open a list page (read models), create and save a
   draft record (write path, outbox, projection).
4. If the change touched projections, compare a list page against the record it
   summarises. If they disagree after a restart but agreed before, look at the read-model
   rebuild path as `CLAUDE.md` says.

`node scripts/demo-browser/smoke.js` against a local instance does step 3 broadly before
merge; see the `run-demo` skill.

## Roll back

A failed deploy rolls back by itself (see "Deploy"). By hand, three ways
(`Documents/aws-deployment-guide.md`):

- On the host, `bash deploy.sh rollback`: returns to the image in `previous-image` and
  restores the snapshot taken by the deploy being undone (`predeploy-for` names it): for
  a SQLite image the files, and the PostgreSQL databases as recorded, a database that did
  not exist before the deploy being dropped (a failure there is a warning, since that
  image does not use them); for a PostgreSQL image the databases. A database is put back
  by renaming it aside and the copy in, in one transaction, then dropping the old one, and
  `.env` is changed only after the restore, so a rollback stopped half way can be run
  again; one that stopped after changing `.env` finds no app running and finishes by
  starting it. It also puts back the compose file from before the deploy
  (`docker-compose.rollback.yml`, kept like `Caddyfile.rollback`) before it touches the
  database, so `db` runs with its earlier settings. The `db` image is pinned by digest in the
  compose file, so a new build never arrives with a deploy unannounced. A snapshot names what
  it was taken on: the PostgreSQL cluster's system identifier in `predeploy-postgres`, and the
  deploy in `/data/db/predeploy/for-image` on the volume itself. A restore that finds another
  cluster, or another deploy's files, leaves the databases or files alone with a warning, so a
  deploy whose compose file moved `db`'s data directory or the app's volume cannot make a
  rollback drop or overwrite the live data. It refuses to restore a snapshot taken for another deploy, and does nothing when
  the previous image is already running. The workflow runs it detached
  (`run-detached.sh`; log in `deploy-rollback.log`).
- Re-run an earlier successful workflow run (**Actions, the run, Re-run all jobs**). This
  is a normal deploy of the older image: it does not restore any snapshot.
- On the host, set `APP_IMAGE` in `.env` to an older `:<sha>` tag and run
  `docker compose up -d`. Only the current and previous images are kept on the host, so
  an older one is pulled from GHCR (`docker login ghcr.io` first). The next deploy
  overwrites `.env`.

**Rolling back the image does not roll back the database.** The old code will run against
the schema the new code migrated to. That is safe only if the migration was additive
(next section). If it was not, the rollback is a restore from the pre-deploy backup, and
everything entered since is lost. `deploy.sh rollback` makes that restore automatically,
which is right for the demo's fictional data and wrong for an agency's records. Decide
which kind of release it is before merging, not during the outage.

## Reset the demo data

`.github/workflows/demo-reset.yml` runs `deploy.sh reset` every night (09:07 UTC) and
then the visitor check; run it on demand from **Actions, Demo reset, Run workflow**. The
script resets the storage of the image the app container runs (read from that image, not
from `.env`, which it sets back to that image if they differ). For a SQLite image it stops
the app, moves `app.db` (with its `-wal` and `-shm` files) to `/data/db/prereset`; for a
PostgreSQL image it drops `authority_app_prereset` and renames `authority_app` to it. Either
way it moves the mugshot directory to `/data/uploads/prereset` and starts the app (and
Caddy, by name, never the `db` container) on an empty records database, so migrations and
`DemoSeeder` rebuild the dataset as on a first start. `auth.db`, `authority_auth` and the
Data Protection keys are untouched. If `/health` does not answer within the usual wait, it
puts the data back and exits 1. If the app comes up but the visitor check then fails (for
example, the seeder did not fill the database), the workflow runs `deploy.sh undo-reset`,
which puts the set-aside data back. `undo-reset` acts only on a finished set-aside
(`prereset-complete` next to `deploy.sh`, naming the image and the kind) taken for the
image the app container runs. Either undo always starts the app again, even if putting the
data back fails; the set-aside copy then stays in `prereset` or `authority_app_prereset`,
and the script writes `reset-undo-failed` next to `deploy.sh`.
Resets refuse to run while that file exists, so the next night cannot delete the only copy:
recover the data from `prereset` by hand, then remove the file. The reset also refuses when
the app is unhealthy beforehand (no working state to return to) and when the running app
container's environment turns the demo off (`Demo__Enabled` or `Demo:Enabled` set to false,
0, no or off, from any source compose merges), because it discards everything in `app.db`,
which is right only for the public demo. The workflow runs `deploy.sh` detached from the SSH
session (`deploy/aws/run-detached.sh`), so cancelling the run cannot stop it halfway; its log
is in `deploy-reset.log` on the host. Setting the repository variable `DEMO_RESET` to
`off` skips the nightly run; a run started by hand ignores it. `deploy.sh` holds a lock
(`.deploy.lock`), so a reset started by hand waits for a deploy or rollback and the other
way round. The deploy job uploads into `incoming/` and moves the files into place only
once it holds that lock, so a running reset never has its script or `.env` changed under
it. The reset workflow has its own concurrency group: sharing the deploy job's would let a
queued reset cancel a queued deploy, because GitHub keeps one pending run per group.

Two consequences when changing the seeder or a migration: whatever a fresh database
needs must come from migrations or the seeder, because the reset tests the first-start
path every night; and a visitor's session survives the reset while the records they
created do not.

## Migrations

There are three migration sets and a change to the model usually needs all that apply:

| Context | Provider | Folder |
|---|---|---|
| `AppDbContext` | SQLite (production) | `Shared.Infrastructure/Persistence/Migrations/Sqlite` |
| `AppDbContext` | SQL Server | `Shared.Infrastructure/Persistence/Migrations/SqlServer`. An older `Shared.Infrastructure/Migrations/SqlServer` folder also exists and stops at March 2026; do not add to it |
| `AuthDbContext` | both | `Shared.Infrastructure/Persistence/Migrations/Auth/Sqlite` and `.../Auth/SqlServer` |

The provider is chosen by `DefaultDatabaseProvider`; `DependencyInjection.cs` swaps the
migrations assembly service per provider. Look at how the most recent migration pair was
generated (git log on those folders) and repeat it exactly; do not guess the `dotnet ef`
arguments. `dotnet ef migrations add` does not need a database connection.
Pitfall: the live SQL Server snapshot is the file in the old `Shared.Infrastructure/Migrations/SqlServer`
folder (namespace `...Persistence.Migrations.SqlServer`). `dotnet ef` writes a new snapshot to the first
`AppDbContextModelSnapshot.cs` it finds, so the SQLite run overwrites that file with the SQLite model. After
the SQLite `migrations add`, copy that file over `Persistence/Migrations/Sqlite/AppDbContextModelSnapshot.cs`,
`git checkout` the old-folder file, then run the SQL Server `migrations add`. Check both with
`migrations has-pending-model-changes`.

How they are applied:

- **SQLite:** on every startup, `Program.cs` calls `Database.MigrateAsync()` for both
  contexts, then runs an idempotent record-number repair.
- **SQL Server:** not applied at startup. The app refuses to start with pending
  `AppDbContext` migrations and tells the operator to run `scripts/update-db.ps1`, which
  reads the connection from user secrets or `ConnectionStrings__DefaultConnection`.

Rules for writing a migration that is safe to deploy and to roll back:

1. **Additive first (expand).** Add nullable columns, new tables, new indexes. The
   previous image ignores them, so an image rollback works.
2. **Backfill in the migration or in an idempotent startup step,** in batches if the
   table is large. Past examples in this repo: the SSN scrub from event payloads and the
   record-number repair.
3. **Remove later (contract).** Drop or rename the old column in a later release, once no
   deployed image reads it. A rename is an add, a copy and a later drop.
4. **Mind SQLite's limits.** SQLite cannot alter or drop columns in place for many cases;
   EF Core rebuilds the table (create new, copy, drop, rename). On a large table that is
   slow, holds a write lock and needs free disk about the size of the table. Check the
   generated migration for table rebuilds and test it on a copy of realistic size.
5. **Keep both providers in step** in the same pull request, or state plainly in it that
   SQL Server is being left behind. The integration tests run on in-memory SQLite and will
   not catch a missing SQL Server migration.
6. **Read models can be rebuilt; aggregates cannot.** A destructive change to a
   read-model table is recoverable through the rebuild. A destructive change to an
   aggregate table or the audit trail is not.
7. **Never edit a migration that has shipped.** Add another.

Before deploying a migration to real data: take the application-consistent backup below,
restore it locally, start the new image against the copy, and time the startup.

## Back up

What must be captured together: `app.db`, `auth.db`, the Data Protection keys, the
mugshot files and `app.env`. A database without its mugshots or a restore without the
keys is a partial restore.

**What exists:** daily automatic Lightsail instance snapshots at 06:00 UTC, seven kept
(see `provision-lightsail.ps1` and the deployment guide). They are crash-consistent
whole-disk images held in the same AWS account and region.

**Manual snapshot before a risky change** (from the guide):

```
aws lightsail create-instance-snapshot --instance-name authority-records \
  --instance-snapshot-name pre-change-<yyyymmdd>
```

**Application-consistent copy of the databases** (from the guide; stops the app briefly):

```bash
cd /opt/authority-records
docker compose stop app
docker run --rm -v authority-records_app-db:/db -v "$PWD":/out alpine \
  tar czf /out/db-backup.tgz -C /db .
docker compose start app
```

Extend the same pattern to `authority-records_app-keys` and
`authority-records_app-uploads` when a complete set is needed, and copy `app.env`.

**Online backup without stopping the app (not yet exercised).** SQLite supports a
consistent copy of a live database through its backup API (`sqlite3 app.db ".backup
'/out/app.db'"`) or `VACUUM INTO`. Copying the `.db` file with `cp` or `tar` while the app
is writing is not safe, because the write-ahead log may hold committed pages. The runtime
image has no `sqlite3` binary; run one from a throwaway container that mounts the volume.

What a demo does not need and an agency would (details in `agency-readiness.md`): copies
held off the host and outside the account, encrypted, taken more often than daily, with
retention matching the agency's records schedule, and a tested restore.

## Restore

**Whole instance (from the guide):** create a new instance from a snapshot in the
Lightsail console, then move the static IP to it. Everything since the snapshot is lost.

**Databases only (not yet exercised):**

1. Take a fresh backup of the current state first, even if it is broken.
2. `docker compose stop app`.
3. Replace the contents of the `app-db` volume with the backup set, removing any `-wal`
   and `-shm` files left from the broken state so they are not replayed over the restored
   file.
4. Restore keys and uploads from the same backup set if they are affected.
5. `docker compose start app`, watch the logs for migrations (an older backup will be
   migrated forward by the current image).
6. Rebuild read models from the Admin read-model rebuild page, and verify as after a
   deploy.

Ownership matters: the app runs as a non-root user and must own the restored files.

**Restore drill.** A backup that has never been restored is a hope. For any deployment
holding real records, restore the latest backup to a scratch machine on a schedule, start
the image against it, check record counts against production and record the date and
result. That record is contingency-plan evidence in a CJIS audit.

## Logs and what to look for

- `docker compose logs -f app` and `docker compose logs -f caddy`. Container logs are
  JSON files capped at 10 MB by 5 files per container, so they roll over quickly under
  load and are lost if the instance is lost.
- `Logging__LogLevel__Default` in `app.env` changes verbosity.
- In the application, Admin Logs and Super Logs show the audit trail (who changed what).
  That is the record of user actions; container logs are the record of system behaviour.

| Symptom in logs | Likely cause |
|---|---|
| Exception during startup mentioning a migration | A migration failed; the app will not start. Fix forward or restore |
| `Pending AppDbContext migrations were detected` | SQL Server provider with unapplied migrations; run `scripts/update-db.ps1` |
| `database is locked` / `SQLITE_BUSY` | Long write transaction or a bulk job contending with users |
| Antiforgery or cookie decryption errors for all users after a redeploy | Data Protection keys volume missing or unreadable |
| Repeated outbox failures or dead-letter writes | A projection handler is throwing; read models will be stale |
| Caddy certificate errors | DNS not pointing at the instance, or ports 80 and 443 blocked |
| Circuit disconnects for one user | Their network; for everyone at once, an app restart or memory pressure |

## Background processing

Inside the UI host: the outbox processor (domain events to projections; they are also
dispatched in-process on save), outbox cleanup, lock cleanup (expired record locks),
scheduled read-model rebuilds, and the maintenance coordinator that defers heavy work
until the app has been idle. The `Api` project is a worker host for the same outbox
processing and is not deployed in the Lightsail stack.

If list pages are stale: check for dead-lettered events, then run the read-model rebuild
from the Admin page (`RebuildReadModelsCommand`, Admin only).

## Routine maintenance

| When | What |
|---|---|
| Each deploy | Verify as above |
| Weekly | Skim app logs for errors; check disk free (`df -h`, `docker system df`); confirm the latest snapshot exists |
| Monthly | Reboot for kernel updates (unattended upgrades install them; containers restart by themselves); review Dependabot pull requests; restore drill if real data is held |
| On .NET or base-image security releases | Rebuild and redeploy; the image is only patched when rebuilt |
| Certificate renewal | Automatic through Caddy; nothing to do unless logs show failures |

Disk fills from SQLite growth, mugshots, the audit trail and outbox tables, and old images
(the deploy runs `docker image prune -f`). A full disk corrupts nothing by itself but
stops writes and can fail a migration halfway.

### Restore an agency's role to its default (not yet exercised)

Under D37 (`Documents/specs/1.3-permissions-remaining.md`) nobody gives a role a permission they
do not hold, so if an agency takes a permission away from every role (an administrator who
unticks `audit.read` everywhere, by mistake or on purpose), nobody in the agency can give it
back, and Super holds no `admin.roles`. Until 1.3 PR 7 adds a Super-only reset, an operator
restores the role: take a snapshot, then delete that agency's row for the role from
`AgencyRoles` in `app.db` (`DELETE FROM AgencyRoles WHERE AgencyId = '<agency id>' AND RoleName
= '<role>';`), and restart the app so the cached roles are reloaded. The role then follows its
recommended default. Record who asked, why, and the row's `Permissions` value before deleting
it; the audit trail keeps the role's earlier changes.

## When something is wrong

1. **Is it up?** `docker compose ps`; `curl -I https://<site>/account/login`.
2. **Did something just change?** Last workflow run, last `app.env` edit, last reboot.
   Most outages follow a change; roll it back first and investigate after, if the
   migration rule above allows.
3. **Is it resources?** `free -m`, `df -h`, `docker stats --no-stream`. The default
   bundle has 2 GB of RAM and 2 GB of swap.
4. **Is it data?** Errors on one record point to data; errors on every write point to the
   database file, disk or a lock.
5. **Preserve before repairing.** Snapshot the instance before deleting, restoring or
   rebuilding anything, so the broken state can still be examined.
6. **Tell the users.** For an agency, the fallback during an outage is paper reports
   entered later. Say when the system went down and when it returned so late entries can
   be dated correctly.

## Suspected security incident

For the demo, this is the owner's call. For a deployment holding criminal justice
information, the agency has reporting duties with short clocks; the `ncic-cjis` skill
gives the incident reporting requirement. Operationally:

- Do not wipe or redeploy over the evidence. Snapshot the instance first.
- Restrict access: Lightsail firewall, then disable affected accounts in the app (this
  ends their sessions through the security stamp check).
- Rotate what the host held: the deploy SSH key and its GitHub secret, anything in
  `app.env`, and the Data Protection keys (which signs every user out).
- Preserve container logs and the audit trail for the period.
- Record a timeline. Notify the agency's security contact; they notify the state.
