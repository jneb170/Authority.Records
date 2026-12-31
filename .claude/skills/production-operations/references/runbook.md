# Runbook for the current deployment

## Contents

- [The stack in one screen](#the-stack-in-one-screen)
- [Deploy](#deploy)
  - [Tell users before a release](#tell-users-before-a-release)
- [Verify a deploy](#verify-a-deploy)
- [Roll back](#roll-back)
- [The demo's maps](#the-demos-maps)
- [The offline unlock trial](#the-offline-unlock-trial)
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
| Databases | PostgreSQL: `db` container, `postgres:16-bookworm`, volume `pg-data`, databases `authority_app` (records) and `authority_auth` (accounts) | Provider fixed in the image: `DefaultDatabaseProvider=Postgres` (since the 1.6D cutover). On a network only the app shares, no published port. The app's role `authority` and its password are in `postgres.env` (mode 600, created by `deploy.sh`, applied at every deploy, reset and rollback); the superuser has no network password and is reached only with `docker compose exec db psql -U postgres`, so by whoever has a shell as `ubuntu` |
| SQLite files | `app.db` and `auth.db` (and the `predeploy` and `prereset` copies) on volume `app-db`, mounted nowhere since 1.6D PR 8 | The demo as it was before the 1.6D cutover; nothing reads them. `auth.db` holds every account, password hash and authenticator key of that day, so the owner deletes the volume (see "Back up") |
| Keys | ASP.NET Data Protection keys on volume `app-keys` | Losing them signs everyone out and invalidates reset tokens; they are stored unencrypted |
| Uploads | Mugshots and attachments (roadmap 1.8) on volume `app-uploads`, outside the web root: mugshots served through `/mugshots/{id}`, attachments under `attachments/` (no extensions) through the attachment routes; `attachments/quarantine/leftover/` holds files set aside because no record names them ([Leftover attachment files](#leftover-attachment-files)); `incoming/` is the upload buffer, emptied of day-old files at start-up | |
| Court order journal | Volume `app-court-orders`: small files that say which records court orders removed (roadmap 1.20), by internal id; the same entries are in the accounts database | What the app removes again after a restore. `deploy.sh` never touches it. Backed up apart from everything else: see "Back up" |
| Settings | `.env` (written by each deploy: `APP_IMAGE`, `SITE_ADDRESS`, `ACME_EMAIL`) and `app.env` (hand-maintained, never overwritten, mode 600) | Any ASP.NET setting, `__` for nesting |
| Pipeline | `.github/workflows/deploy.yml`: Build & Test, Publish Image, Deploy to Lightsail | The last two run only from the nightly run (`nightly.yml`) or a manual run, never on a push or a pull request |

On the host Compose prefixes volume names with the project name: `authority-records_app-db`
and so on.

## Deploy

A merge to `master` no longer deploys: `.github/workflows/nightly.yml` (09:07 UTC) deploys `master` when it differs from the commit the last successful Nightly run checked, after running the crawl, the end-to-end tests, the PostgreSQL smoke and every test on it; a manual run of `Build & Deploy (AWS Lightsail)` deploys on demand. Several merges can therefore reach the host in one deploy, so each migration must still let the previous image run. The deploy restores with NuGet audit failing on high and
critical advisories, builds, runs every test project (integration tests included), builds and
pushes the image tagged with the commit SHA, copies the compose file, Caddyfile and `.env`
and `deploy/aws/deploy.sh` to the host, and runs `deploy.sh deploy` there: check that both
PostgreSQL credential files parse, pull (a failed pull stops here and puts `.env` back),
create `postgres.env` and `postgres-init.env` if they are missing, start the `db` container
and wait for it, set up the role `authority` (a database that does not become ready stops
the deploy here), stop the app, snapshot the databases
(each one that exists to `<name>_predeploy`, one that does not recorded as absent in
`predeploy-postgres`), start the new image, and wait up to about three minutes for `/health` (from inside the compose
network) to report the new commit. If it does not, the script prints the app's logs and
rolls back by itself. At the end it prints `free -m` and `docker stats --no-stream`. A
deploy that stops before it stops the app (credential files, pull, database) puts `.env`,
the compose file and the Caddyfile back to the ones the running app was started with, so a
later reset never starts files that were never deployed; the rollback target is recorded
only once the snapshot has been taken. The workflow runs `deploy.sh deploy` detached
(`deploy-deploy.log` on the host), so a cancelled run cannot stop it, or its own rollback,
half way.
The script starts only an image whose `DefaultDatabaseProvider` (read with `docker image
inspect`) is PostgreSQL: since 1.6D PR 8 an image from before the cutover, which keeps its
records in SQLite files, is refused right after the pull, with an `::error::` line and nothing
stopped. Once the app is healthy, if the Caddyfile
changed, it applies it with `caddy reload` (or, if Caddy is not running or still sees the old
file, validates the new one and recreates Caddy). A Caddyfile Caddy rejects shows as a
workflow warning, never as a failed deploy or a rollback: Caddy keeps its running config and
the last working Caddyfile (`Caddyfile.applied`) is put back on disk, so a later restart cannot
load the bad one. A Caddyfile Caddy accepts but that breaks the site fails the visitor check
below, and `deploy.sh rollback` then puts back the Caddyfile from before the deploy
(`Caddyfile.rollback`) as well as the app image and databases. The job then runs
`scripts/demo-browser/check-deploy.js` from the runner against the public site (sign in as
a demo visitor, see the React home render, open the React incident list and its first incident, see a call from the simulated dispatch system and open the review queue, then load a Blazor page's server
render and script, negotiate with the Blazor hub and complete its WebSocket handshake (no circuit is started), the one classic step kept while classic pages carry work: no classic page is open to a visitor
since classic retirement B11b removed the arrest page it opened before) and runs `deploy.sh rollback` if
that fails. CI runs the same script first, against a freshly seeded instance (`a11y.yml`, `PostgreSQL smoke`), which
cannot show what only the host's kept database lacks. Deploys are serialised by a concurrency group and are not cancelled
mid-flight. The nightly run then calls `.github/workflows/demo-reset.yml` to reset the demo
data (see "Reset the demo data"), which runs the visitor check again;
`.github/workflows/demo-check.yml` runs that check on demand only.

Things to know before merging:

- **Integration tests run in CI on in-memory SQLite, and the PostgreSQL tests on a real
  server** (`Build & Test`). There is no other provider: SQL Server was retired by 1.6D,
  which deleted its code in PR 7.
- **Migrations apply at startup** on PostgreSQL. A migration that fails stops the app from
  starting, the deploy's health wait fails, and `deploy.sh` rolls back to the snapshot it
  took.
- **Every deploy restarts the app** and drops every Blazor Server circuit. Users see the
  reconnect overlay and lose unsaved form state. For an agency, deploy at the quietest
  hour and announce it.

### Tell users before a release

A deploy restarts the app: open pages reconnect and unsaved typing is lost. For an installation agencies rely on, say so
first (roadmap 1.6, D32; CJIS CM-3). The demo's nightly deploy does not need it.

1. Signed in as Super, open **Installation notice** (`/app/installation-notice`) and write what will happen and when it
   begins, in UTC. Every signed-in user of every agency sees it above each page until then, beside their agency's own
   maintenance notice, the next time their page asks for it: at the next page they open, or when they come back to its tab.
   The one exception is a role whose agency took away "Read the agency's settings" (`config.read`, which every role has by
   default): tell such an agency directly.
2. Set it at least 24 hours ahead for an ordinary release. **Changing the message or the time starts that again**: users
   count as told from the last change.
3. Check it from the image that is serving, before the new one is deployed:

   ```bash
   docker compose exec -T app dotnet Modules.Records.UI.dll check-notice --time 2027-01-10T04:00:00Z --lead-hours 24
   ```

   | Exit code | Meaning |
   |---|---|
   | 0 | Covered: the notice is for that time, to the minute, and was set at least that long before it |
   | 1 | The notice could not be read, so nothing was checked |
   | 2 | The arguments are wrong: a UTC time with `Z` or an offset, and whole hours, are both needed |
   | 3 | No notice is set |
   | 4 | The notice is for another time |
   | 5 | The notice is for that time but was set too late |

   It reads the notice and the account that set it from the accounts database, writes nothing, starts nothing else and
   prints one line. It does not look
   at the clock: a window that has already gone by is still "covered", so deploy at the time you asked about. The release
   workflow (roadmap 1.6 PR 9) runs it as its gate.

Nothing takes the notice away when the release is done. It stops showing at its time by itself.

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
  restores the snapshot taken by the deploy being undone (`predeploy-for` names it): the
  databases as recorded, a database that did not exist before the deploy being dropped. It
  refuses, before it stops anything, an image in `previous-image` that keeps its records in
  SQLite (from before the cutover): starting one would bring back the accounts of the
  cutover day from the files on `app-db`. A database is put back
  by renaming it aside and the copy in, in one transaction, then dropping the old one, and
  `.env` is changed only after the restore, so a rollback stopped half way can be run
  again; one that stopped after changing `.env` finds no app running and finishes by
  starting it. It also puts back the compose file from before the deploy
  (`docker-compose.rollback.yml`, kept like `Caddyfile.rollback`) before it touches the
  database, so `db` runs with its earlier settings. The `db` image is pinned by digest in the
  compose file, so a new build never arrives with a deploy unannounced. A snapshot names the
  cluster it was taken on (its system identifier, in `predeploy-postgres`). A restore that finds
  another cluster leaves the databases alone with a warning, so a deploy whose compose file
  moved `db`'s data directory cannot make a rollback drop the live databases. It refuses to restore a snapshot taken for another deploy. After a reset
  the snapshot's records would come back without the files the reset set aside, so the reset
  records `authority_app` as absent in `predeploy-postgres`: a rollback after a reset restores
  the accounts and drops the records database, which the older image seeds again as on a first
  start: run that one as `HEALTH_TRIES=120 bash deploy.sh rollback`, since filling the database takes as long as in a reset. It does nothing when
  the previous image is already running. The workflow runs it detached
  (`run-detached.sh`; log in `deploy-rollback.log`).
- Re-run an earlier successful workflow run (**Actions, the run, Re-run all jobs**). This
  is a normal deploy of the older image: it does not restore any snapshot.
- On the host, set `APP_IMAGE` in `.env` to an older `:<sha>` tag and run
  `docker compose up -d`. Only the current and previous images are kept on the host, so
  an older one is pulled from GHCR (`docker login ghcr.io` first). The next deploy
  overwrites `.env`.

**An image from before the cutover** (one that keeps its records in SQLite) is never started by `deploy.sh` since
1.6D PR 8: a deploy, a rollback or a reset that would start one stops with an `::error::` line and changes nothing.
Re-running an old workflow run is different: it uploads that commit's own `deploy.sh` and compose file, which still
handle SQLite, and starts the old image on the files on `app-db`, bringing back every account as it was on the cutover
day (deleted ones included, with their old passwords and second factors). Do not deploy a commit from before the
cutover; the hazard ends when the owner deletes the `app-db` volume (see "Back up"). If it happened, deploy `master`:
the deploy replaces the SQLite app (with a `::warning::` saying so) and starts on the PostgreSQL databases, which the
old image never touched. It keeps the rollback target it had (`previous-image`, normally the PostgreSQL image that ran
before the SQLite one), so a failed deploy returns to that image on the databases restored from its snapshot; when
there is none, or it is the image being deployed, a failed deploy is left running unrestored, to fix by hand. A reset
refuses while the SQLite app runs.

**Rolling back the image does not roll back the database.** The old code will run against
the schema the new code migrated to. That is safe only if the migration was additive
(next section). If it was not, the rollback is a restore from the pre-deploy backup, and
everything entered since is lost. `deploy.sh rollback` makes that restore automatically,
which is right for the demo's fictional data and wrong for an agency's records. Decide
which kind of release it is before merging, not during the outage.

**Rolling back to an image from before 1.3R PR 5b** (roles given for dates): that image does not read `auth."RoleAssignments"`, so
everybody holds their standing roles only until the newer image runs again, and what was given by date grants nothing meanwhile. An
agency whose administrators hold it by date alone has none under that image, and only a jurisdiction admin or Super could change its people:
since the item's second part, one by date may stand in for the last standing one. So **before rolling back**, list the agencies with no
standing `Admin`, and give one there the role for good (`PUT /api/v1/users/{id}/roles`) before the image is changed:

```sql
-- docker compose exec -T db psql -U postgres authority_auth
SELECT a."Id", a."Name" FROM auth."Agencies" a WHERE NOT EXISTS (
  SELECT 1 FROM auth."AspNetUsers" u
  JOIN auth."AspNetUserRoles" ur ON ur."UserId" = u."Id"
  JOIN auth."AspNetRoles" r ON r."Id" = ur."RoleId" AND r."Name" = 'Admin'
  WHERE u."IsActive" AND u."AgencyId" <> '00000000-0000-0000-0000-000000000000'
    AND (u."AgencyId" = a."Id" OR EXISTS (
      SELECT 1 FROM auth."UserAgencies" m WHERE m."UserId" = u."Id" AND m."AgencyId" = a."Id"))
    AND u."JurisdictionId" = a."JurisdictionId"
    AND NOT EXISTS (  -- a Super user works in no agency
      SELECT 1 FROM auth."AspNetUserRoles" s JOIN auth."AspNetRoles" sr ON sr."Id" = s."RoleId"
      WHERE s."UserId" = u."Id" AND sr."Name" = 'Super'));
```

The rows are kept. Somebody who left an agency while the older image ran still has open rows there; joining it again under the newer image withdraws them.
Somebody who left **and** joined again while the older image ran holds the old roles by date once the newer one runs, with no check
and no line in the log. So after going forward again, compare the open rows with the changes of agencies made meanwhile (the audit
log's account entries), and revoke what should have ended. An image from before the agency or non-agency marker (roadmap 1.3R PR 5c)
does the same with a person's marker: check it for the same people, and set it again where it is no longer so.

## Reset the demo data

`.github/workflows/demo-reset.yml` runs `deploy.sh reset` every night (09:07 UTC) and
then the visitor check; run it on demand from **Actions, Demo reset, Run workflow**. The
script resets the storage of the image the app container runs (read from that image, not
from `.env`, which it sets back to that image if they differ, and it refuses an image that
is not a PostgreSQL one). It stops the app, drops `authority_app_prereset` and renames
`authority_app` to it, moves the mugshot and attachment directories to `/data/uploads/prereset`
(an empty attachment directory, `0700`, takes the old one's place; the buffer of uploads and of
filing packets being put together, `/data/uploads/incoming`, is left alone, as the app empties it of day-old files at start-up), marks
the pre-deploy snapshot's records database as absent (see "Roll back") and starts the
app (and Caddy, by name, never the `db` container) on an empty records database, so
migrations and `DemoSeeder` rebuild the dataset as on a first start. `authority_auth` and the
Data Protection keys are untouched, so the list of who has tried the demo stays (`Documents/specs/frontend-shell.md`, "As built: the demo's visits"). With `Demo__History__Enabled=true` in `app.env` the app also writes the demo's year of
history (130 incidents with their arrests and cases, `DemoDataset.History.cs`) once it answers, in the background and only on a
database it has just filled: it takes minutes on top of the seed's own, which is why it does not run before the app listens.
It starts `Demo__History__DelaySeconds` (300) after the app answers, so the visitor check has run before the lists are rebuilt under it; until it finishes (about four minutes) the lists show the seeded weeks only, then the year appears. If `/health` does not answer within the wait, it
puts the data back and exits 1. That wait is longer than a deploy's: at least eight minutes (`HEALTH_TRIES`, set in `demo-reset.yml`), because the app
fills the empty database before it answers, an estimated three minutes on this host in December 2026 and more with each addition to the seed. If the app comes up but the visitor check then fails (for
example, the seeder did not fill the database), the workflow runs `deploy.sh undo-reset`,
which puts the set-aside data back. `undo-reset` acts only on a finished set-aside
(`prereset-complete` next to `deploy.sh`, naming the image, the kind and the reset's token)
taken for the image the app container runs; one a SQLite reset left before 1.6D PR 8 is refused.
Each reset writes its token to `/data/uploads/prereset/.started` before it moves anything, and an
undo moves files back only when that marker holds its own reset's token, so a reset that failed
before clearing the last night's set-aside never puts those copies over the live files. Either
undo always starts the app again, even if putting the data back fails. The files are moved back
before the database, so what was not put back then stays in `authority_app_prereset` (and, only
where moving the files failed or the marker is another reset's, in `/data/uploads/prereset`),
and the script writes `reset-undo-failed` next to `deploy.sh`.
Resets refuse to run while that file exists, so the next night cannot delete the only copy:
recover the data from the set-aside copy by hand, then remove the file. The reset also refuses when
the app is unhealthy beforehand (no working state to return to) and when the running app
container's environment turns the demo off (`Demo__Enabled` or `Demo:Enabled` set to false,
0, no or off, from any source compose merges), because it discards every record, which is
right only for the public demo. The workflow runs `deploy.sh` detached from the SSH
session (`deploy/aws/run-detached.sh`), so cancelling the run cannot stop it halfway; its log
is in `deploy-reset.log` on the host. Setting the repository variable `DEMO_RESET` to
`off` skips the nightly run; a run started by hand ignores it. `deploy.sh` holds a lock
(`.deploy.lock`), so a reset started by hand waits for a deploy or rollback and the other
way round. Each gives up after 10 minutes, and a reset that fails can hold the lock longer: start a deploy only once the reset has ended, and
a reset only once the deploy's visitor check has. The deploy job uploads into `incoming/` and moves the files into place only
once it holds that lock, so a running reset never has its script or `.env` changed under
it. The reset workflow has its own concurrency group: sharing the deploy job's would let a
queued reset cancel a queued deploy, because GitHub keeps one pending run per group.

Two consequences when changing the seeder or a migration: whatever a fresh database
needs must come from migrations or the seeder, because the reset tests the first-start
path every night; and a visitor's session survives the reset while the records they
created do not.

To see whether the year of history is in, run **Demo check** from the Actions tab ten minutes after the reset. Its log ends with a
line saying what the demo holds. A finished year has about 110 incidents over 90 days old and about 110 closed cases; until then one
of the two is much lower.

## The demo's maps

Set `Demo__GoogleMapsApiKey='<key>'` in `app.env` and deploy (or reset): each start writes it to the demo region, on a kept
database too, and Analytics, the location screens and Beats and districts show Google's maps. Unset, nothing is written: a
key already stored stays until the next reset empties it.

Every map page sends the key to the browser, so what protects it is its restrictions. In Google Cloud (Keys & Credentials),
limit it to **Websites** `https://<the site's host>/*` and to the **Maps JavaScript API** and **Geocoding API** (address
search and picking a point on the map use the second), with both APIs enabled and billing on; a daily quota caps what a
misused key could cost. Analytics loads one map each time it is opened; the other screens wait for a button. A key Google
refuses shows a message on the map screens (Analytics then shows its drawing) and does not fail the deploy's visitor
check. Never put the key in the repository, a workflow or a ticket.

## The offline unlock trial

Off on every host unless `app.env` says otherwise (roadmap 3.10, PR 4; `Documents/offline-trial-steps.md`). It holds no record.

- **Turn it on**, only when the owner asks for it: `Offline__Trial=true` in `app.env`, then a deploy or a reset (the switch is read
  when the app starts). Check: `https://<host>/app/offline/trial.json` answers with the commit, and `/app/offline-trial` opens.
- **Turn it off**: take the line out, then a deploy or a reset. Check: `trial.json` is a 404, and `/app/sw.js` holds
  `registration.unregister()`. A device that has the app's worker loses it, and the files it kept, the next time it opens the
  app with a connection. The trial's own page then still offers to take the rest off.
- **Before going back to an image from before the trial** (before #1070), turn it off and let the devices that have it open the app
  once: an older image answers `/app/sw.js` with a 404, which leaves a worker in place. It still asks the server first for every page.
- **If a kept copy of the app misbehaves** on a device, turning the switch off is the cure for every device at once; for one
  device, clear the site's data in its browser.

## Migrations

Since the 1.6D cutover (PR 6) there is **one migration set per context, for PostgreSQL**, and a change to the model
adds one migration to the set of the context it changes:

| Context | Folder | Namespace |
|---|---|---|
| `AppDbContext` | `Shared.Infrastructure/Persistence/Migrations/Postgres` | `Shared.Infrastructure.Persistence.Migrations.Postgres` |
| `AuthDbContext` | `Shared.Infrastructure/Persistence/Migrations/Auth/Postgres` | `Shared.Infrastructure.Persistence.Migrations.Auth.Postgres` |

The SQLite and SQL Server sets are gone. SQLite is the test database only, and its schema comes from the model
(`EnsureCreated`); SQL Server was retired by 1.6D (its code deleted in PR 7). Each set starts at `InitialPostgres` / `InitialPostgresAuth`,
generated from the model at the cutover; the old history is not replayed.

To add one (no database is needed; the connection strings are never opened), from the solution root, with
`dotnet-ef` 10.0.15 (`dotnet tool update --global dotnet-ef --version 10.0.15`):

```bash
export DefaultDatabaseProvider=Postgres \
  ConnectionStrings__PostgresAppConnection="Host=unused;Database=unused_app" \
  ConnectionStrings__PostgresAuthConnection="Host=unused;Database=unused_auth"
dotnet ef migrations add <Name> --project Shared.Infrastructure --startup-project Shared.Infrastructure \
  --context AppDbContext --output-dir Persistence/Migrations/Postgres \
  --namespace Shared.Infrastructure.Persistence.Migrations.Postgres
# for the accounts: --context AuthDbContext --output-dir Persistence/Migrations/Auth/Postgres \
#   --namespace Shared.Infrastructure.Persistence.Migrations.Auth.Postgres
for context in AppDbContext AuthDbContext; do   # each must say no changes
  dotnet ef migrations has-pending-model-changes --project Shared.Infrastructure \
    --startup-project Shared.Infrastructure --context "$context"
done
```

`MigrationSetModelTests` fails `Build & Test` when either set no longer matches the model, so a model change without
its migration, or a snapshot merged by hand, cannot merge. Never edit `ModelSnapshot.cs` by hand.

**Regenerating a migration** (two PRs that each add one to the same set, or undoing one that has not merged):

1. Merge `master` (if that is the reason).
2. Put back `master`'s snapshot for the set: `git checkout origin/master --
   Shared.Infrastructure/Persistence/Migrations/Postgres/AppDbContextModelSnapshot.cs` (or
   `…/Auth/Postgres/AuthDbContextModelSnapshot.cs`).
3. Delete your migration and its designer file.
4. Run `migrations add` again.

Skip step 2 and the migration comes out empty: the snapshot already holds your change, so `migrations add` finds
nothing to do, `MigrationSetModelTests` still passes, and the host refuses a fresh database for a missing column.
(`migrations remove` does the same but wants a database connection.) If git merged the two snapshot edits cleanly and
the two migrations touch different tables, nothing needs regenerating (the sprint's "A migration PR need not
regenerate" rule). `dotnet ef` writes a set's first snapshot under `Shared.Infrastructure/Shared/Infrastructure/...`;
that happened once, at the cutover, and the files were moved into the folders above, where later runs update them in
place.

**A migration generated before 1.6D PR 7 (#491) merged:** its designer file names `SqlServerValueGenerationStrategy`
(the `SqlServer:` annotations on each `RecordNumber`), a type from the package PR 7 deleted. Git merges it with
`master` cleanly, but `Shared.Infrastructure` no longer compiles (`CS0103` in the designer). Regenerate it after
merging `master`, as above; the new designer carries no SQL Server annotations. The same applies to a merged snapshot
that still holds them.

**A branch from before the cutover that still carries SQLite and SQL Server migrations:** merge `master`, delete the
migration and designer files the branch added under the old folders (they no longer exist on `master`; do not restore
a snapshot), then run the command above once. Raw SQL in a migration is PostgreSQL: identifiers in double quotes,
`true` and `false` for booleans.

How they are applied: on every start, `PostgresDatabaseStartup` (called from `Program.cs`) waits for the server, then
runs `Database.MigrateAsync()` for both contexts and refuses a database that lacks a table or column of the model, or
one built by `EnsureCreated` before the cutover. Readiness (`/health/ready`) reports pending migrations.

Rules for writing a migration that is safe to deploy and to roll back:

1. **Additive first (expand).** Add nullable columns, new tables, new indexes. The previous image ignores them, so an
   image rollback works.
2. **Backfill in the migration or in an idempotent startup step,** in batches if the table is large. Reference rows a
   fresh database needs belong in the seeder, never only in a migration's SQL, nor in `HasData`: a new or reset records
   database must hold no row once migrated, or the start after the nightly reset does not move the audit chain heads to
   a new epoch (1.4 PR 5) and the new chains are reported as the old ones deleted
   (`MigrationSetModelTests.The_records_migrations_insert_no_row` fails on such a migration).
3. **Remove later (contract), in two releases.** An image whose model still maps a column reads it with every row of the
   entity, writes it, and refuses to start on a database without it (`PostgresDatabaseStartup.RequireTheModelsTablesAsync`),
   whether or not anything uses the value. So first a release that takes the column out of the model: `migrations add`
   proposes dropping it, and the migration is edited to leave it there, with a default (or nullable) where it is `NOT NULL`,
   so that both images can add a row (`StopUsingRegionSettingColumns` is the example). Then, once a deploy has carried that
   release, a migration that drops it: write its `DropColumn` by hand, since `migrations add` finds nothing to do for a column
   the model no longer has, and no test notices one left behind. If the values were copied somewhere first, that migration
   checks the copy before it drops anything, and stops with a message that says what to install, by its full revision (the
   migration stays in every later version, so "the version before" would soon be one without the copy): migrations run before the
   start-up steps, so an upgrade that skips the release with the copy step would otherwise lose them
   (`DropRegionSettingColumnsAndUserHotkeyOverrides` is the example; give the `RAISE` no `ERRCODE`, since Npgsql takes some
   codes, `55000` among them, for a passing fault, and EF then hides the message behind advice to retry). A rename is an add, a copy and those two.
4. **Mind locks on PostgreSQL.** Adding a column with a constant default is instant; changing a column's type, or
   adding a `NOT NULL` column without a default, rewrites the table under an exclusive lock. Check the generated SQL
   (`dotnet ef migrations script`) for such steps and test them on a copy of realistic size.
5. **Read models can be rebuilt; aggregates cannot.** A destructive change to a read-model table is recoverable
   through the rebuild. A destructive change to an aggregate table or the audit trail is not.
6. **Never edit a migration that has shipped.** Add another.
7. **No audit rows from a migration's SQL** (roadmap 1.4 PR 5a). Every audit row needs a MAC made with the installation's
   integrity key, which a migration cannot reach: a row a migration inserts with SQL is sealed as an unauthenticated insert
   and reported as a break on the next start. A data step that records its change does so as a start-up step through the
   application's context (`CompletedDataStep`, as the juvenile-only names backfill and `EditedAdminAuditManageGrant` do),
   which MACs the row. The five
   earlier steps that did (`EditedRoleGrant`, `PrintSectionsAsExclusionsStep`, `RestrictedJuvenileGrant`,
   `RetiredVehicleRolesOff`, `ArrestReviewData`) ran before integrity began, and their rows were MAC'd as legacy entries.

Before deploying a migration to real data: take the backup below, restore it locally, start the new image against the
copy, and time the startup.

## Back up

What must be captured together: the two PostgreSQL databases (`authority_app`, the records, and `authority_auth`,
the accounts), the Data Protection keys, the uploaded files (mugshots and attachments, the `app-uploads` volume), `app.env`
and `postgres.env`. A database without its uploaded files or a restore without the keys is a partial restore.

**The custody key (roadmap 1.11, D21).** Each evidence custody event's change row carries a keyed digest made with the
custody key, which lives in `auth.AuditKeys` protected by the Data Protection keys, like the other audit keys, and has no
host setting. Keys are kept for ever (a retired key is never deleted), so every digest stays checkable while the
accounts database and the `app-keys` volume are kept together. Lose either and a new custody key is made at the next
start (a `KeyReplaced` row, a critical line and a `KeyUnavailable` alert): the custody events digested before then can
no longer be checked, and the chain-of-custody print says "could not be checked" for each, never "verified".

**The field key ring (roadmap 1.6 D13; built by 1G.0 PR 2).** Interface message content (and, with 1.6 PR 3a, Social
Security numbers) is encrypted with field keys kept in `auth.FieldKeys`, protected by the Data Protection keys, with no
host setting. Retired keys are kept, so everything encrypted stays readable while the accounts database and the
`app-keys` volume are kept together. Lose the keys volume and the next start retires each key it cannot read, logs a
critical line naming it and makes a new one; lose the accounts database (or restore an older copy) and the keys made
since are gone, and new ones are made. Either way new values are protected again, and what the lost keys protected
fails closed (an interface message is tried again until its tries run out, then marked failed). Restore the keys
volume or the accounts database if one can be found: a running server reads a key again once its Data Protection key
is back, with no restart. There is no other way to read those values.

**The journal of carried-out court orders (roadmap 1.20, D29) is backed up apart.** An expunction deletes records for
good, and an old backup still has them. The only thing that knows they must go again is the journal: one entry for each
record removed, kept in the accounts database and as files on the `app-court-orders` volume. It holds internal ids and
digests and no name, but beside an old records backup it would show which of that backup's records were expunged, so
protect it as you protect the backups. After each order that is carried out, and at least as often as the databases, copy it
off the host to a place of its own:

```bash
(umask 077; docker run --rm -v authority-records_app-court-orders:/v:ro alpine tar czf - -C /v . > court-orders.tgz.new \
  && tar tzf court-orders.tgz.new > /dev/null && mv court-orders.tgz.new court-orders.tgz)
```

- Keep only the newest copy that is complete: an entry is never changed, so the newest holds every earlier one. The command
  replaces the copy you have only when the new one could be written and read back, and so should whatever takes it off the host.
- **It is not part of the set above, and is never put back to the day of a database backup.** An instance snapshot holds
  the journal as it was when the snapshot was taken, both homes of it, so after an order was carried out the snapshots
  from before it know nothing of it. The copy taken since is then the only thing that does.
- Keep it where few can write. The check after a restore removes records on its word, and its digests show damage, not
  who wrote an entry: they are made without a key.
- Lose the journal in both homes and nothing in the system knows what an old backup must not bring back, and the agency
  cannot simply ask for the order again: the clerk of court gives a copy of an expunction order only to the person it is
  about, unless the court orders otherwise (Code of Criminal Procedure 55A.356(c-1)).

**The SQLite files from before the 1.6D cutover** are on the `app-db` volume, which nothing has mounted since 1.6D
PR 8. They are not part of a backup: `auth.db` holds every account, password hash and authenticator key as they were on
the cutover day, and deploying a commit from before the cutover would start on them (see "Roll back"). The owner
deletes the volume once the first deploy after PR 8 has passed (a destructive step, so it is the owner's, by hand; take
a copy first only if one is wanted, mode 600, and delete it when done):

```bash
cd /opt/authority-records
docker volume rm authority-records_app-db
```

`docker volume rm` refuses while a container still uses the volume (an app started by an older compose file); deploy
first, then remove it.

**What exists:** daily automatic Lightsail instance snapshots at 06:00 UTC, seven kept
(see `provision-lightsail.ps1` and the deployment guide). They are crash-consistent
whole-disk images held in the same AWS account and region. PostgreSQL recovers from a
crash-consistent copy of its data directory as from a power cut. `deploy.sh` also keeps
`<name>_predeploy` and `authority_app_prereset` copies inside the cluster, which a lost
volume takes with it.

**Manual snapshot before a risky change** (from the guide):

```
aws lightsail create-instance-snapshot --instance-name authority-records \
  --instance-snapshot-name pre-change-<yyyymmdd>
```

**Copy of the databases, with the app running** (not yet exercised). `pg_dump` reads one
consistent snapshot of a database while the app writes; the two databases are dumped one
after the other, so a change between the two is in one dump only:

```bash
cd /opt/authority-records
(umask 077; docker compose exec -T db pg_dump -U postgres -Fc authority_app  > authority_app.dump)
(umask 077; docker compose exec -T db pg_dump -U postgres -Fc authority_auth > authority_auth.dump)
```

Copy the volumes `authority-records_app-keys` and `authority-records_app-uploads` with a throwaway container that
writes to the host shell, so the file gets the shell's mode 600 rather than root's 644, and `app.env` and
`postgres.env`, when a complete set is needed:

```bash
(umask 077; docker run --rm -v authority-records_app-keys:/v:ro alpine tar czf - -C /v . > keys.tgz)
(umask 077; docker run --rm -v authority-records_app-uploads:/v:ro alpine tar czf - -C /v . > uploads.tgz)
(umask 077; cp app.env postgres.env "$HOME"/)
```

**Every one of these files is a secret:** the accounts dump holds every password hash and authenticator key; the
Data Protection keys sign the sign-in cookies, so whoever reads them can sign in as anyone with the second factor
already passed; the records dump and the uploads are criminal justice information (and the records hold the
agency's map key); `postgres.env` holds the database passwords. Keep them mode 600, off shared storage, and delete
them when done. `/opt/authority-records` is world-readable (mode 755), so never leave one there with a wider mode.

What a demo does not need and an agency would (details in `agency-readiness.md`): copies
held off the host and outside the account, encrypted, taken more often than daily, with
retention matching the agency's records schedule, and a tested restore.

## Restore

**Whole instance (from the guide):** create a new instance from a snapshot in the
Lightsail console, then move the static IP to it. Everything since the snapshot is lost, the
newest entries of the court order journal among it: before you move the static IP, put the
newest copy of the journal back and check, as "After a restore" says.

**A database from a dump (not yet exercised):**

1. Take a fresh dump of the current state first, even if it is broken.
2. Hold the deploy lock for the whole restore, so no deploy, rollback or nightly reset
   starts the app between the drop and the restore (a start on an empty database migrates
   and seeds it): `exec 9<.deploy.lock && flock 9` in the shell you restore from, from
   `/opt/authority-records`.
3. `docker compose stop app`.
4. Re-create the database and restore into it, as its owner `authority` (the cluster's
   default collation is the ICU `en-US` the app expects), in one transaction that stops at
   the first error, so a failed restore leaves an empty database and not a partial one:

   ```bash
   docker compose exec -T db dropdb   -U postgres --force --if-exists authority_app
   docker compose exec -T db createdb -U postgres -O authority authority_app
   docker compose exec -T db pg_restore -U postgres -d authority_app --no-owner --role=authority \
     --exit-on-error --single-transaction < authority_app.dump
   ```

   The same for `authority_auth` if it is affected. If `pg_restore` fails, stop here: do
   not start the app on that database. Restoring the accounts without the records (or the
   reverse) is fine for the demo; an agency restores both from one set. **Leave the court order
   journal (the `app-court-orders` volume) as it is**: it has to be newer than the backup. An older accounts
   dump brings back the accounts as they were: an account disabled, a password changed or
   a second factor reset since then is undone, so do those again before people sign in.
5. Restore keys and uploads from the same set if they are affected. With the databases alone restored, attachments
   uploaded since the backup are files that no record names: read "After a restore" under
   [Leftover attachment files](#leftover-attachment-files) before anybody clears any.
6. `docker compose start app`, close the shell that holds the lock, and watch the logs: an
   older dump is migrated forward by the current image, and the start refuses a database
   that lacks a table or column. A dump taken before the versions of 22 and 23 December 2026 had copied a
   region's own settings and people's own shortcuts is refused too, if it holds any: the log names the one version to
   start on it first, which copies them (roadmap 3.11 PR 4b-2).
7. Do what "After a restore: records a court ordered removed" says, before anybody uses the system.
8. Rebuild read models from the Admin read-model rebuild page, and verify as after a
   deploy.

### After a restore: records a court ordered removed

A backup from before a court order was carried out brings the expunged records back. The app checks for that by itself
(roadmap 1.20 PR 4c), at each start before it answers anyone, and in each maintenance window (the first request after five quiet minutes): it holds the records database
and the files against the journal, removes again what is back, and hides what it cannot remove from everyone but the
people who carry court orders out (`court-order.carry-out`). An order of nondisclosure removed nothing: the check puts the mark that keeps its records
from the public on again, or takes it off again where the order was lifted since (1.20 PR 6b). An order that sealed removed nothing either: the check
seals its records again, empties again what the seal had emptied on the names, and never lifts such an order, whatever the journal says: a custodian of records does (1.20 PR 7b-2). A record that an order to destroy let the agency keep closed is sealed again the same way, while the order's other records are removed again, and the end of its line is never done again by the system (1.20 PR 7b-3). An order that had ended, so that the register had forgotten its person, ends again, and another order's line about a record that was removed since ends too (1.20 PR 10b). **A version from before PR 10b** does not understand the entry that says an order ended. It leaves it alone while nothing is back. After a restore it removes nothing of that order again: it hides the records and reports them, until the newer version has run. A rollback is a restore too (`deploy.sh` puts the databases
of before the deploy back); the nightly reset is not (an empty database has nothing to remove).

1. **Is the journal the newest there is?** After a restore of databases alone it is: the volume was not touched. On an
   instance made from a snapshot, or when the volume was lost, lay the newest copy over what is there. That loses nothing,
   because an entry is never changed. Then start the app again, so that it checks:

   ```bash
   cd /opt/authority-records
   docker compose stop app
   docker run --rm -i -v authority-records_app-court-orders:/v alpine tar xzf - -C /v < court-orders.tgz
   docker compose start app
   ```

   That keeps each file's owner and mode. A file put there any other way must be readable by the app's user (uid 1654):
   one it cannot read is reported as damaged, and the copy of that entry in the accounts database is used. When that
   database was restored to before the order, it has no such copy: nothing says then which records the entry is about, so none
   is removed or hidden until the file can be read. Make it the app user's and restart the app.

2. **Read the answer.** `docker compose exec -T caddy wget -q -O - http://app:8080/health/ready` lists `restore`.
   `Healthy`: nothing is back, or what was back is removed again. `Degraded` (the answer is still 200, so it never
   undoes a deploy): something waits for a person, or the check did not end.
   `docker compose logs app | grep -i "court order"` says what was done and what is left, by the order's id and in counts,
   never which record or who. The same is in the audit trail (`RestoredRecordsRemoved`, `RestoredRecordsHeld`, and `RestoredRecordsShown` for a report that stays and was hidden until a person was taken out of it again; `RestoredEntriesEmptied` when only the audit trail said again what an order had removed, and was emptied of it; `RestoredMarksSet` for an order of nondisclosure and `RestoredSealsSet` for an order that sealed, each with what was done and what is left; `RestoredOrderEnded` for an order that had ended). The audit
   alert "Records were not as a court order left them" is raised for every order the check removed records for again, also when
   nothing is left to do (records the system deletes by itself are something a person should know of), for every order whose audit entries it emptied again, for every order of nondisclosure and every order that sealed that it put right, for every order it ended again, and once for
   each order something is left of. If you restored nothing, an alert means that somebody changed the database, the files or
   the journal: treat it as a suspected security incident. One exception: the first start of the version that empties the audit trail (roadmap 1.20 PR 9) on an instance
   where orders were carried out before raises it once for each of them, with `RestoredEntriesEmptied` alone.
3. **Do what is left.** The check tries again in each maintenance window and at each start (restart the app to have it
   check now), and `restore` is `Healthy` once nothing is left:

   | What it says | What to do |
   |---|---|
   | Records are hidden and cannot be removed again | The log line gives the reasons, such as a hold on evidence of the report. Somebody with `court-order.carry-out` opens the record, which only they can see, and deals with the reason. The next check removes the record. A hidden name that other records still refer to shows on those records until they are corrected: do that first. An order that the backup has as confirmed, the system finishes by itself with the last of its records: until then nobody can change, hold, close or carry out that order. One that the backup has from before that is a person's (next row): it cannot be closed as withdrawn or as one with no records while the journal says it was carried out (1.20 PR 4d-2). Where its records are gone again, put it on hold with a note that says it was carried out. Evidence taken on the record since that is still in custody, or a hold on it, is dealt with first. A case opened on it since goes with it, and whoever manages the agency's audit log gets an alert that says when it was opened and by whom: whatever was recorded on it has to be worked again. Another agency's print of a name record since stays in that agency's log, and whoever manages that log gets an alert with the numbers of the prints: they decide what becomes of them |
   | The order itself is not in the register as carried out | The backup is from before the order was logged or confirmed, or from while it could not be matched. The records are gone; log the order again, from the copy the agency was served, or note on it that it was carried out. Not where the trail says `RestoredOrderEnded` for it: the order had ended, and is in the register again as it was left |
   | Records that stay have text that may speak of them | What a person had marked when the order was carried out is taken out again where the text is still the same one; the others may name the person: an older narrative or note of a record that stays, and so may a proposed update that waits on somebody else's name. Read them. Of an order for a mistaken identity it is also said where the backup does not have the name record of whoever took the person's place: the arrest or the citation then names nobody. Enter that person again and put them on it |
   | An arrest or a citation of a mistaken identity is hidden | It names somebody again, and nothing says whether that is the person the order took off it; or its link and its copy of the name are of two people; or a filing would have no defendant, because whoever took the place is not in the backup; or two orders put the record right one after the other and the backup has neither, so that it names whom the first one put there. Somebody with `court-order.carry-out` opens it. They bring the arrest's copy of the name up to date with its link, or put on it whom the order put there. For a filing they enter that person again and make them the filing's defendant, and leave the arrest to the next check, which takes the wrong person off it. Of two orders, they take whom the first one put there off it, entries too, and put on it whom the second did. The next check does the rest and shows the record again |
   | An order had ended and has ended again (`RestoredOrderEnded`) | The backup is from before somebody verified the order, or from before it was logged. It is in the register as it was left: its number, kind, dates, letters and the records by type and internal id, and nothing of whom it was about. Nothing is left to do unless the entry says that it has a new number: write the new one on the paper. A record the order keeps closed comes back in the custodians' list as due to be looked at, since what lifts it is on the paper alone. While something of the order still waits (a file to delete, a record that is back), it ends at a later check and only the log says so. An order that ended because another one removed its last record, and that ends again with that removal, has no entry of its own: the entry of the removal (`RestoredRecordsRemoved`) covers it |
   | An order ended, and that could not be done again (`RestoredOrderEnded`, "cannot be relied on") | The entry that says so, or another one of the order, is damaged, contradicted, not understood or missing. The register has the order as the backup had it, or not at all, so it can still name the person. What its sound entries say was removed is removed again all the same. Of a missing entry nothing says which record it was about: compare the order's scope with the records that are there. Put the entry right (the rows about entries below); the next check then does the rest. Where that cannot be done and the register has the order as carried out, verify it again from the paper (there is no way before roadmap 1.20 PR 11) |
   | What the register keeps of an order is as it had been left again (`RestoredOrderEnded`, "What the register keeps of an order") | The backup is from before a later order took this order's person out of a record that stays (1.20 PR 10c). The order is in force and can be lifted by the register's own number. Nothing is left to do. Tell nobody who asks about that order why it was put right: that a later order came is not theirs to know (3.3, D25) |
   | The same could not be done again (`RestoredOrderEnded` with `entry-in-doubt`, "somebody has to look") | The latest entry about the person of that order is damaged, contradicted or not understood; the log names the order. The register has it as the backup had it, so it can still name somebody whom a later order expunged. Put the entry right (the rows about entries below); the next check then does the rest. Where that cannot be done, compare the order's records with the paper of the later order. The register has no step yet to take the name off by hand (roadmap 1.20 PR 11): tell the custodian of records and whoever looks after this software, and issue no letter or certificate of that order |
   | An order has to be carried out again by hand (`RestoredOrderEnded` with `not-carried-out`) | The backup is from before an order was carried out that changed no record (each was exempted), so the journal has nothing to do it again by. The register has the order open, and it can still name somebody whom a later order expunged. Carry it out again from the paper; the next check then does the rest |
   | An order of nondisclosure was written again (`RestoredMarksSet`, "written again with its records alone") | The backup is from before it was logged. Its records are kept from the public, unless the entry says that it had been lifted, and it is in the register with its number, its kind and those records alone. The register has no way yet to enter the rest on an order that is carried out (roadmap 1.20 PR 11): keep the paper with the order's number. It can be lifted like any other. If the entry says that it has a new number, another order was given the old one since: write the new one on the paper |
   | An order of nondisclosure was lifted, or an entry says so, and that could not be done again (`RestoredMarksSet`, "it was lifted") | Its lift or another entry is damaged, contradicted, not understood or cannot be read, so nothing was changed: its records are as the backup has them. Best is to put the entry right (the next rows): the next check then does the rest. Where that cannot be done, look at the paper of the later order. If the register has the order as carried out and it was lifted, two people lift it again (there is no way before roadmap 1.20 PR 11). If the register has it as confirmed only, do not carry it out again: that would restrict what a court has released |
   | An order of nondisclosure could not be put right in the register (`RestoredMarksSet`, "cannot be relied on" and nothing of a lift) | One entry of its journal is damaged, contradicted or not understood, or one that can be any order's cannot be read. The records of its other entries are kept from the public, and that entry's own record is hidden where nothing says that it has its mark. The order removed nothing: delete none of them. Put the entry right first (the next rows); the next check then does the rest. Until then lift no other order that shares a record with it, and issue no release copy of a report on it |
   | An order that sealed was put right (`RestoredSealsSet`, "Its records are sealed again") | The backup is from before the order was carried out. Its records are sealed again, what the seal had emptied on the names is emptied again and kept on the order, and the order is carried out in the register with the lines the journal says sealed. Nothing is left to do unless the entry says more (next rows). A line that exempted a record is not in the journal: where the backup had the order, it is as the backup had it; compare the scope with the paper |
   | What a seal had emptied on name records was there again (`RestoredSealsSet`, "another order has removed those records since") | The backup is from before the seal, and the record it was on was destroyed since by another order. The number or the note is taken off the names again, and kept by an order that still seals a record of the same person where there is one. Nothing is left to do. It is done once: what somebody enters on the name afterwards stays |
   | An order that sealed was written again (`RestoredSealsSet`, "written again with the records it sealed alone") | The backup is from before it was logged. Its records are sealed, and it is in the register, for the custodians of records alone, with its number, its kind and the records it sealed. The court, the cause number, the person and any record it exempted are on the paper alone, and the register has no way yet to enter them on an order that is carried out (roadmap 1.20 PR 11): keep the paper with the order's number. It can be lifted like any other. If the entry says that it has a new number, write the new one on the paper |
   | An order that sealed was lifted since, and its records are sealed (`RestoredSealsSet`, "a custodian of records lifts the order again") | The backup is from before the lift. The system never lifts a seal on the journal's word: `restore` stays `Degraded` until people have. The order is listed with the open ones for the custodians of records (`liftToRepeat`). One custodian asks for the lift again and types the later order from the paper, and a second confirms it (one where the agency lets the same person confirm); there is no way before roadmap 1.20 PR 11. Do it before anybody relies on the records being open again: until then they are closed to everybody but the custodians |
   | An order that sealed could not be put right in the register (`RestoredSealsSet`, "cannot be relied on") | One entry of its journal is damaged, contradicted or not understood, or one that can be any order's cannot be read. The records of its other entries are sealed, and that entry's own record is hidden where it is without its seal. Nothing is written on the order, and what the seal had emptied on the names is there again until it is. The order removed nothing: delete none of them. Put the entry right first (the next rows); the next check then does the rest. Until then lift no other order that shares a record with it: the seal would come off that record too, and stay off until the next check |
   | A record that an order to destroy keeps closed was put right (`RestoredSealsSet`, "A record that an order to destroy keeps closed", "sealed again") | The backup is from before the order was carried out. The order's other records were removed again (their own rows above), this one is sealed again, what its seal had emptied on the names is emptied again and kept on its line, and the line is written as the journal has it. Nothing is left to do unless the entry says more (next rows) |
   | A retained record's line ended since, and the record is sealed (`RestoredSealsSet`, "a custodian of records ends the line again") | The backup is from before the end of the line. The system never takes a seal off on the journal's word: `restore` stays `Degraded` until people have. The line is in the custodians' list of retained records (`endToRepeat`). One custodian asks for the end again and types what lifted the retention from the paper, and a second confirms it (one where the agency lets the same person confirm); there is no way before roadmap 1.20 PR 11. Until then the record is closed to everybody but the custodians |
   | An order that keeps a record closed is not in the register, or not carried out there (`RestoredSealsSet`, "nothing there says why the record is closed") | The backup is from before the order was logged, or has it in another state than just before it was carried out, so the system did not carry it out again. The record is sealed on the journal's word. Enter the order from the paper, with that record retained and closed, and carry it out: the record is then kept closed by the new order's line, and the check says nothing more of the lost one. Where the register has the order, compare its scope with the paper before it is carried out: a line that was closed, or not, after the backup is why the system left it. Carried out with that record in ordinary use, the record stays sealed, no line can end that, and the check says nothing more of it: nothing puts that right yet. An order that only keeps records closed and removes none is never carried out again by the system: until it is carried out by hand, what its seal had emptied of a name (an FBI number) can be read again. Where the paper says that the retention ended since, end the line again once the order is carried out: the check does not list that end. Until then lift no order that seals the same record: nothing in the register would hold its seal |
   | Records under an order that seals are hidden (`RestoredRecordsHeld`, "an order that seals them") | The check could not seal them again at that moment: the read models were being rebuilt (the log says so), or the entry cannot be relied on (row above). Hidden, they are closed to everybody but those with `court-order.carry-out`. After a rebuild, the next check seals them and shows them to the custodians again: restart the app to have it check now. The order removed nothing: delete none of them |
   | An entry of the journal is damaged | One of its two copies is not as it was written. The sound one is used. Compare them: the file `<entry id>.intent.json` on the volume, and the row in `"CourtOrderJournalEntries"` in `authority_auth`. Put the sound one in place of the other. If neither is sound, the records they name are hidden, and whoever reads the entry decides. A file that cannot be read, of an entry the accounts database does not have, names none: make it readable (step 1) |
   | An entry cannot be relied on | What the register of court orders says contradicts it: the order is another agency's, was closed for good (no records, or withdrawn), or was carried out without that record. Or it says something no version of the app writes. Nothing is deleted on its word: records of the order's own agency are hidden, and another agency's are left as they are. The other records of the same order are hidden with them. Find out who wrote it. If the entry cannot be put right, an order that is still confirmed can be carried out again by hand, unless the system had already begun to finish it: that one waits for the entry |
   | The check did not end | The alert says so once, and the log has the error. When it is that the journal's folder cannot be read, make it the app user's (uid 1654, mode 700). Until a check ends, treat the restored records as if some of them should not be there |

   **Nothing is sent to other systems meanwhile** (roadmap 1G.0 PR 12b-1). Until a check has ended, or while an entry of the journal
   is damaged, records that a rule would send wait, for every agency; the log says "Nothing is sent to other systems". They go once
   the next check ends well.

   **The mark that hides a record is not lifted by hand.** It goes with the record. An entry this version does not
   understand (written by a newer image, before a rollback) hides its records until the newer image runs again.

**Restore drill.** A backup that has never been restored is a hope. For any deployment
holding real records, restore the latest backup to a scratch machine on a schedule, start
the image against it, check record counts against production and record the date and
result. That record is contingency-plan evidence in a CJIS audit.

### Disposed field contacts

An agency's records managers dispose of field contacts whose retention has run out (roadmap 1.17 PR 6b): one proposes, another confirms, and what the contacts say of
anybody is removed for good, from the audit log's entries too. Nothing disposes of a contact by itself. The list of disposals (`GET /api/v1/field-contacts/disposals?view=Confirmed`)
says who, when, under which schedule item, and which numbers.

**What a disposal does not reach**, and the agency's own retention of these has to:
- backups made before it, off-host copies and the snapshots `deploy.sh` keeps included, until they are rotated out;
- files exported, printed or sent before it;
- what somebody typed into a search of the audit log itself, and what a records manager typed as the disposal's reason (the API says to name nobody);
- a finished court order's own account of a contact on one of its lines, or set aside: the contact's number and what was typed about that decision stay in the order's tables (`CourtOrderScopeLines`, `CourtOrderSetAsides`) for as long as the
  order does.

**After a restore from before a disposal** its contacts are back as they were: expired, on no list, and on the retention queue. The record of the disposal is gone with it, so there is nothing that
removes them again. Compare the agency's own note of its disposals (or the list from the database that was replaced, if it can still be read) with the queue, and propose them again.

**A roll back past this version** works on the same database, before a disposal and after one: the version before starts, and its lists do not show a disposed contact. Two things differ until this version is back:
- its retention queue lists each disposed contact again, as an empty one with a number and a day. There is nothing to do with it;
- it does not know the mark that keeps closed the name of a child, or of somebody on a restricted contact, once the contact is disposed of. It takes the name off the list of closed names the next time it works that name out (somebody
  changes the name or a record it is on; for a name that is also on a deleted report, at its first start), and whoever reads names then finds it.

So after a disposal, go back only for as long as it takes. Once this version runs again, rebuild the read models (Administration, or `POST /api/v1/admin/read-models/rebuild`): that closes those names again by their marks, which the
older version leaves alone. (Tried on the demo's data on 25 December 2026, the version before and back.)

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
| Antiforgery or cookie decryption errors for all users after a redeploy | Data Protection keys volume missing or unreadable |
| Repeated outbox failures or dead-letter writes | A projection handler is throwing; read models will be stale |
| Caddy certificate errors | DNS not pointing at the instance, or ports 80 and 443 blocked |
| `Tries to sign in from … are refused for … seconds: too many wrong passwords or codes …`, or `Tries to unlock or confirm a password from …` (warning) | Sixty wrong tries in a minute from one address, or ten for one account from it: somebody guessing, or a program with an old password. It ends by itself within a minute of the last wrong try, so if the line comes back every minute find the machine that sends them and stop it, or block an outside address at the firewall; the audit log has one `SignInThrottled` row for each such address and minute, with how many tries were refused. Right passwords are never counted, but until the minute is over they are refused too: for that one account after ten, for everybody at that address after sixty. If the line goes on to say that an `X-Forwarded-For` was not read, the proxy in front is counted as one client: see "A proxy of your own" in `Documents/aws-deployment-guide.md` |
| `Below the CJIS Security Policy: …` (warning) at startup | A sign-in setting in `app.env` is looser than the policy, or the demo is on: the line names the setting and says whether it is ignored. Administrators see a banner on every page of the app while any is set (the demo's own administrator, only for a setting other than the demo). Expected on the demo |
| `Tries to … from … are refused for 2 seconds: … were being checked at the same moment` (warning) | More than sixty people behind one address, or ten for one account, pressed the button within the same moment. They are told to try again in 2 seconds, and nothing is wrong unless it keeps coming back: then the database or the audit trail answers slowly, or a program sends sign-ins without waiting for the answers |
| `Sign-in tries come from more than … addresses within a minute …` (warning) | A distributed flood: addresses past that many are not counted. The account lockout still holds. Block the traffic at the host's firewall or in front of it |
| Circuit disconnects for one user | Their network; for everyone at once, an app restart or memory pressure |
| `Audit integrity break in chain …` (critical) | The verifier or the sealer found an audit row altered, inserted outside the app, or missing, a deleted chain, or an altered head. Treat as a suspected security incident (below) until explained; each break is also an `Integrity` row. Roadmap 1.4, `Documents/specs/1.4-complete-audit.md`, "Integrity" |
| `Audit alert opened: …` (critical) | An audit alert opened (1.4 PR 5e): an audit row could not be written (`WriteFailed`), rows waited more than 15 minutes for the sealer (`SealerBehind`), a break (`Break`), an audit key that cannot be read (`KeyUnavailable`), or no completed verification in 48 hours (`VerifierOverdue`). It is in `auth.AuditAlerts` and stays open until acknowledged; see "Audit alerts" below |
| `The audit integrity key … cannot be read` (critical) at startup | The Data Protection keys volume was lost or replaced, or `Audit__IntegrityKey` was changed or removed (a deliberate change logs this too): a new audit key and epoch began, and rows sealed with the old key can no longer be verified (`KeyUnavailable`). Restore the keys volume, or the earlier configured key, if that was not intended |
| `The field key …` or `The digest key … of the field key ring cannot be read` (critical) at startup | The Data Protection keys volume was lost or replaced, or the accounts database restored without it: a new key was made. What the old field key protected (interface message content) cannot be opened; content digested with an old digest key no longer matches a repeat of it. See "Back up", the field key ring |
| `… are back, as after a restored backup, and could not be removed again. They are hidden …` (error), or `… could be neither removed nor hidden …` (critical) | A restored database brought back records a court ordered removed. See "After a restore: records a court ordered removed" |
| `… keeps from the public are without its mark, as after a restored backup …` (error, or critical when they could not be hidden either), or `Court order …, which keeps records from the public, could not be held against its journal …` (error) | An order of nondisclosure lost its marks with a restored database, and they could not be put on again. The order removed nothing: delete nothing. See the same section |
| `The file store has … attachment files, and the database has no attachment at all …`, or `… attachment files have no attachment in the database, more than crashes leave …` (critical) | The app runs on a database that was restored or reset, or on the wrong one. None was set aside. See "Leftover attachment files" |
| `Set aside … attachment files that no attachment in the database names …` (warning) | An upload stored its file and the app stopped before it saved the record, or the file could not be deleted after a save that failed; or the databases were put back to an earlier time, by a restore **or a roll back**, and the files are the agency's own. See "Leftover attachment files" before you delete any |
| `… attachment files that no attachment names are set aside, waiting for a person.` (warning, once a day) | Files set aside on an earlier day are still there. It stops when a person has dealt with each: "Leftover attachment files" |
| `The attachment file … could not be moved to …` (error) | A file is there under both names, or the folder cannot be written to. See "Leftover attachment files" |
| `The sweep for leftover attachment files did not finish …` (error) | The database did not answer, or a folder under `/data/uploads/attachments` cannot be read: the error below the line says which. The next sweep starts afresh; the same line each day means that none finishes until it is put right |
| `The stored file of attachment … is missing from the file store …` (critical) | Somebody opened an attachment whose file is not in its place. Look for it under `/data/uploads/attachments/quarantine/leftover/` first (its name is the id in the line **without the hyphens**): after a restore a file can be set aside there, and the next sweep puts it back by itself. Restore it from a backup only when it is not there |
| `Journal entry … of a carried-out court order is not as it was written …` (error) | A copy of a court order journal entry was changed or damaged, or the two differ. The same section says how to compare them. Nobody should be able to change one: ask who could write to the volume or to the accounts database |
| `Interface message … try … failed with …FieldProtectionException (NotAuthentic …)` or `(Malformed …)` (critical) | A message's stored content failed its integrity check: it was changed in the database, moved from another message, or is not in the protector's format. The message is failed at once, not tried again. Treat it as a suspected security incident: who can write to the records database, and when (PostgreSQL's log, the host's access). The content itself cannot be read, and nothing about it is logged |
| `The audit identifier key … cannot be read`, `The audit username key … cannot be read`, `The audit custody key … cannot be read`, or `The audit … key … is unreadable` / `is missing` (critical) at startup | The Data Protection keys volume was lost or replaced, `Audit__IdentifierKey` changed or was removed, or (missing) the key's row was deleted from the accounts database: a new key was made, and a `KeyReplaced` `Integrity` row says so. Identifiers tokenized before it can no longer be matched by a search (nothing is disclosed: they were never stored); evidence custody events digested before it can no longer be checked ("could not be checked" on the chain-of-custody print, roadmap 1.11). Restore the keys volume, the earlier configured key or the accounts database if one can be found; a missing key row is a suspected security incident |

**Identifier tokens (roadmap 1.4 PR 5b).** An identifier the audit trail records as such (an SSN, licence, plate, phone
number, e-mail address, date of birth or other number in a search's criteria, an account's e-mail address and phone
number) is written only as its token (`idt-…`), an HMAC under the installation's identifier key, and a user name under a
user-name key of its own. In text a user typed (a search term, a reason), each SSN- or phone-shaped run is its token;
other identifiers typed into a reason stay as typed, as the record keeps them. Both keys are generated on the first start of the version that brings them
and kept in `auth.AuditKeys`, protected by the Data Protection keys like the integrity key, so the `app-keys` volume is
also what lets a search match tokens written before a restart. `Audit__IdentifierKey` in `app.env` (base64, at least 32
bytes, never in a tracked file, and never a key that is or was `Audit__IntegrityKey`) overrides the generated identifier
key; the user-name key has no setting. The trail names each key in use (`KeyRecorded` rows, on the first start and after
each reset), the custody key of roadmap 1.11 among them (see "Back up"). Losing the keys, or changing the configured key, makes a new key (a `KeyReplaced` row, and a critical line);
the old tokens then match nothing. Setting a configured key over the generated one writes a `KeyReplaced` row too, at
Information: the generated key can still be read, so its tokens still match. Rows written before PR 5b keep "provided" and `[SSN]`, and so does a rollback to an
image from before it; nothing needs a migration or a data step.

**Audit integrity (roadmap 1.4 PR 5a).** Every audit row is MAC'd with the installation's integrity key, generated on
first start and stored in the accounts database (`auth.AuditKeys`) protected by the Data Protection keys; chain heads
are in the accounts database too. The first start of the version that brings it MACs every audit row already there, as a
legacy entry, before the app serves anything. Since 1.4 PR 5d it is set-based (one `UPDATE` per 100 rows, read from
where the last batch stopped): about 0.1 ms a row on PostgreSQL (100,000 rows in 9 s locally; it was about 1 ms a row),
so the deploy's health wait of about three minutes covers some 1.8 million rows. Time it on a copy of realistic size before
deploying to a larger database. A first start that stops partway (the container restarted, the database went
away) leaves its epoch's window open, and the next start finishes it and says so in its `EpochStarted` row. So the Data Protection keys volume (`app-keys`) is now also what makes the audit trail
verifiable: back it up with the databases, and never restore one database without the other and the keys unless you
expect the verifier to report it. `Audit__IntegrityKey` in `app.env` (base64, at least 32 bytes) overrides the
generated key; it is never stored, and changing it keeps the earlier rows verifiable only while the earlier key is
readable (a generated one, or the same configured one). A rollback to an image from before 1.4 PR 5a writes audit rows
with no MAC; once the new image returns, the sealer seals them as unauthenticated inserts and reports each, which is
expected after such a rollback. The nightly reset sets the records database aside and the app creates a new one, which
holds nothing once migrated and so starts a new epoch (an `EpochStarted` row): a reset reports nothing, even when its
first start stops before the app is up. Changing `Audit__IntegrityKey` to another key starts a new epoch too, and the
rows the earlier key sealed are then reported once per run as `KeyUnavailable`. `deploy.sh undo-reset` puts the set-aside
records database back while the accounts database keeps the reset's epoch: the verifier then reports the put-back
chains against the reset's heads (altered rows, deleted tails). That is what a records database restored on its own
looks like, so it is expected after an undo. A break, once found, counts on every daily run until it is acknowledged as a
known exception (1.4 PR 5e, "Audit alerts" below): the run logs it as critical again, writes no `VerificationPassed` row for
any chain, and checks a chain with a gap in full each day. An acknowledged break is still checked and reported as
acknowledged, and no longer keeps the run from passing. The demo's nightly reset starts a new epoch, which clears the
breaks there (their alerts stay open until acknowledged). Known limits: both databases sit in one PostgreSQL cluster under one role, so the heads
protect against a copy or restore of one database, not against someone holding the role (1.6 and 1.6I); a row deleted in
the seconds before the sealer reaches it leaves no trace. Someone holding the role still cannot MAC a row without the
Data Protection keys: deleting the epochs is reported (`EpochsMissing`) and opens no legacy window, unless every other
trace of integrity is wiped too, which the next start's "Audit integrity began" row then records.

**Audit retention (roadmap 1.4 PR 5d).** Once a day (first 20 minutes after a start) `AuditRetention` removes each
agency's access entries older than its `AuditAccessRetentionDays` (default 1,095 days; never under 365), and the system's
access log's under the default; change, account and integrity entries are never removed. It writes a MAC'd checkpoint in
`auth.AuditChainCheckpoints` before it removes anything, so the verifier continues each chain from there; a run that stops
partway leaves entries the checkpoint covers, which the next run removes. Nothing is removed in the first 30 days after
the version that brings it: a chain with no retention state yet keeps everything, and the saved period waits 30 days, as
any cut does. It stops at the first entry that does not check out or that the sealer flagged (an unauthenticated
insert, as after a rollback to an image from before 1.4 PR 5a), so a break's evidence stays until the break is acknowledged,
and that agency's log then grows past its period; the verifier reports the break. Once it is acknowledged (1.4 PR 5e),
retention goes past it and removes the entries after it that are past the cutoff, and the break's own entries only together
with a later entry that checks out and is past the cutoff (an altered entry's own time cannot be trusted); the break's
record and its `BreakDetected` row stay, and the `RetentionApplied` row counts the break's entries it removed. A cut of the period waits 30 days from the first run that sees it (an Integrity
`RetentionChanged` row says when it applies), a longer period applies at once, and `AuditPurgeSuspended` keeps
everything (a hold for litigation or an investigation); lifting the hold waits 30 days, as a cut does. Each run logs `Audit retention: N entries removed from M access
chains`; each chain's removal is a `RetentionApplied` row. Rows deleted from the start of a chain by hand, with no
checkpoint of the application's, are reported as missing rows; a checkpoint changed in `auth.db` fails its MAC and is
reported (`AlteredHead`). Restoring `auth.db` from before a purge makes the verifier report the purged rows as missing;
restore the databases together. A rollback to an image from before 1.4 PR 5d after retention has removed anything
(at the earliest 30 days after that deploy) makes the older verifier report each trimmed chain's start as missing rows:
it knows no checkpoint. A retention state put back from an older copy of the accounts database no longer matches the
trail's last `RetentionChanged` row (its period, its cut waiting and since when; the row itself must check out, and no
newer change row may be missing; this holds against a copy of the accounts database, not against someone who can also
change the records database, accepted until 1.6I) and is reported with a critical `Audit retention of chain …` line, and retention starts
again keeping everything. A failed audit write or state save between a change's row and its state is reported the same
way on the next run; that report is expected after such a failure. After the Data Protection keys are lost, each chain retention had shortened is reported
as missing rows before its checkpoint, which can no longer be checked, and retention keeps every entry the lost key
sealed until those breaks are acknowledged (1.4 PR 5e), and then until an entry sealed with the new key is past the
cutoff: an entry whose key is lost goes only together with a later one that checks out, so a full retention period after
the loss. `RecordTimeBackfill` and `LegacyMugshotUrlRepair`, which change records with set-based
updates, each write one `MaintenanceUpdate` Integrity row naming the job and how many rows it changed.

**Audit alerts (roadmap 1.4 PR 5e; CJIS AU-5).** An alert opens in `auth.AuditAlerts` (so it survives a restart and does
not depend on the records database), or is refreshed (its count and when it was last seen) while one of the same kind is
open for the same log, for: an audit row that could not be written (`WriteFailed`, on the failed row's log: a read refused
or a change that went on without its access row), rows waiting more than 15 minutes for the sealer (`SealerBehind`), each
break (`Break`, one per break record), an audit key that cannot be read (`KeyUnavailable`: the integrity key at a start, or
an identifier, user-name or evidence custody key), records a court ordered removed that a restored backup brought back and
that somebody has to deal with (`RestoredRecords`, roadmap 1.20 PR 4c: on the jurisdiction's integrity log), a case that somebody opened on such a report
after the restore and that went with it (`RestoredCaseRemoved`), another agency's print of a name record that was removed
again, or that was made while an order removed it (`RemovedRecordInPrintLog`; both 1.20 PR 4d-2, each on the log of the agency it is for, one for each thing told: only those who manage that log read what it says, and the host's log line leaves it out), and no scheduled verification completed in 48 hours (`VerifierOverdue`, counted from
`auth.AuditVerifierRuns`, or from the epoch's start). Each opening logs `Audit alert opened: …` as critical and, but for a
break (whose `BreakDetected` row stands for it), writes an `AlertOpened` `Integrity` row. A failed write's alert is written
by the alert monitor within seconds, not on the request's path. `Audit__AlertWebhookUrl` in `app.env` (an absolute http or
https address; nothing is posted without it) gets a JSON `POST` within a minute of each opening, holding only the alert's
kind, when it opened and the host's name (`Audit__AlertHostName`, or the container's name), never which log, agency or
entry; a post that fails is tried again after 30 seconds, doubling up to an hour between tries, while the alert is open.
Redirects are not followed. Who receives it is the agency's procedure. An alert stays open until acknowledged with a reason
of 10 to 500 characters, which is recorded first (an `AlertAcknowledged` `Integrity` row in the never-purged change log):
an agency's audit managers (`audit.manage`) acknowledge the alerts on their own access log, Super (`super.audit-manage`)
those on the shared logs and on the audit trail as a whole. Acknowledging a break's alert records the break as a known
exception (retention above). The requests exist from PR 5e (`AcknowledgeAuditAlertCommand`, `GetAuditStatusQuery`,
`VerifyAuditIntegrityCommand`), sent by `/api/v1/audit` (PR 6a) and by the Logs page's integrity panel (PR 6c: "Acknowledge"
with the reason, for `audit.manage`; on `/super/logs` for Super), and every classic (Blazor) page shows audit readers a
banner while alerts are open, Super's on its `/super` pages (read at most every five minutes, each read an audit-read row). A gap (missing rows, a deleted tail
or chain) is acknowledged only as far as it reached when recorded: entries deleted next to it later are a new break, with
its own alert; a break at an entry is acknowledged with the entry as it was, and the entry changed afterwards reopens it
(a critical line, a `BreakDetected` row saying it "is open again", a new alert). A rollback to the image from before 1.4
PR 5e keeps every break record valid for it (the scope these use has a MAC of its own); it knows no alert, and after it
the alerts acknowledged meanwhile stay as they were. `/health`, `/health/live` and `/health/ready` do not change: they are anonymous and must not say whether
tampering was seen. A record altered in `auth.AuditAlerts` by hand fails its MAC and reads as open while it is open or was
acknowledged in the last 30 days; someone holding the accounts database can still delete an alert row, or mark one
acknowledged with an older date (the break records, MAC'd, and the trail's rows remain), accepted until 1.6I. After the
Data Protection keys are lost, the alerts acknowledged in the last 30 days read as open again, for Super to close.

## Background processing

Inside the UI host: the outbox processor (domain events to projections; they are also
dispatched in-process on save), the outbox cleanup (`OutboxCleanupService`: at the start and every six hours it
deletes messages delivered, and dead letters queued again, more than 7 days ago, and logs "Outbox cleanup removed" with
the count when it deleted any; `OutboxCleanup__RetentionPeriod` (`7.00:00:00`, from a day to 365) and
`OutboxCleanup__ExecutionInterval` (`06:00:00`, from a minute to a day) change the two times, and a message that was not delivered is never deleted), lock
cleanup (expired record locks), scheduled read-model rebuilds, and the maintenance coordinator that defers heavy work
until the app has been idle. The coordinator also runs the check for records a court ordered removed (`CourtOrderRestoreCheck`;
see "After a restore"). The audit sealer chains audit rows, and the refusal drain
(`RestrictedRefusalService`, roadmap 1.3 D22, #505) writes the `RestrictedRecordRefused` rows
of refused attempts queued in `RestrictedRefusalChecks` within seconds of each attempt; a check
that stays there, with a critical "could not be recorded yet" log line, is one the audit store
refused, and it is retried every few minutes at most. The attachment sweep (`AttachmentOrphanSweeper`, roadmap 1.8
PR 3b) sets aside files that no record names, an hour after each start and then once a day (see "Leftover attachment files"). The NIBRS re-check worker (`NibrsRecheckWorker`, roadmap
1.15 PR 5a) re-evaluates an agency's accepted NIBRS reports after a change of a setting they follow, which the save
queues in `NibrsRecheckQueue`; a row that stays with `Attempts` above zero, beside a warning line "could not be rebuilt"
and an error line naming the report row, is an agency with a record its report can't be built from: once the record is
put right the next try (after a wait that doubles up to six hours) clears it. Before 1.15 PR 5a the re-check ran in the outbox delivery
itself; a dead-lettered `AgencyConfigurationSetDomainEvent` for a NIBRS setting from then is not queued again, so run
`POST /api/v1/nibrs/reports/recheck` for that agency (owner ruling on #654, Q2). The `Api` project is a worker host for the same outbox
processing and is not deployed in the Lightsail stack.

The acceptance worker (`AcceptanceWorker`, roadmap 1G.0; `CallDraftWorker` before PR 23's second part, with its settings now
under `Interfaces:AcceptanceWorker`) answers incoming data for the connections and kinds an agency
set to accept automatically. It takes what a system sent live before anything of a file, so a file of thousands holds up
nothing else. A file larger than its connection's number is decided and then waits, for as long as it takes, until a person
confirms its count: that is no fault, and the connection's page and the upload's page show it. Before each act it counts the connection's limits (roadmap 1G.0 PR 23), and a limit reached
stops that connection's acceptance: nothing is lost, the connection keeps receiving, and everything waits in Incoming
review for a person. No log line marks a stop. It is one row of the audit log and of the connection's history (by the
system, with what was found), a banner for whoever may switch acceptance on, and a notification on their Home; a person
starts it again on the connection's page with a reason, and nothing here needs an operator. Five tries that failed on
our side stop it too: read the log for the cause before anyone starts it again. A failed try is an error line
(`could not be answered automatically`), or an information line (`changed, or its report did, while it was being
answered automatically`) where its save met somebody else's. A deploy or a rollback neither stops nor starts a
connection: the stop is stored, and the image before this one honours it.

If list pages are stale: check for dead-lettered events, then run the read-model rebuild
from the Admin page (`RebuildReadModelsCommand`, Admin only).

## Routine maintenance

| When | What |
|---|---|
| Each deploy | Verify as above |
| Weekly | Skim app logs for errors; check disk free (`df -h`, `docker system df`); confirm the latest snapshot exists |
| Monthly | Reboot for kernel updates (unattended upgrades install them; containers restart by themselves); review Dependabot pull requests; restore drill if real data is held; look at the [leftover attachment files](#leftover-attachment-files) |
| On .NET or base-image security releases | Rebuild and redeploy; the image is only patched when rebuilt |
| Quarterly (January, April, July, October) | [Refresh the banned password list](#refresh-the-banned-password-list) |
| Certificate renewal | Automatic through Caddy; nothing to do unless logs show failures |

Disk fills from database growth, mugshots and attachments, the audit trail and outbox tables, and old images
(the deploy runs `docker image prune -f`). A full disk corrupts nothing by itself but
stops writes and can fail a migration halfway.

### Leftover attachment files

An upload stores its file first and saves the attachment's record after it. When the app stops between the two, or cannot delete the file
after a save that failed, a file is left that no record names and nobody can see. It is still criminal justice information. Once a day
`AttachmentOrphanSweeper` (roadmap 1.8 PR 3b) moves such files, at least 24 hours old, from `/data/uploads/attachments/att/` to
`/data/uploads/attachments/quarantine/leftover/att/`, under the same folders and name. **It never deletes one: that is a person's decision.**

**Look at what is set aside**, from `/opt/authority-records`. Nothing printed, or `No such file or directory` where no file was ever set aside, means there is nothing:

```bash
docker compose exec -T app find /data/uploads/attachments/quarantine/leftover -type f -printf '%TY-%Tm-%Td %TH:%TM  %s bytes  %P\n'
docker compose logs app | grep -i "attachment file"
```

The time (UTC) is when the file was uploaded. The folders are the jurisdiction's id, the agency's id, the year and the month; the name is the
attachment's id, which no record has. A name that starts with `.put-` is part of a file, from an upload that was cut off.

**Deal with each file:**

1. **Were the databases put back to an earlier time since it was uploaded?** A restore does that, and so does every roll back, one that a failed deploy did by itself included. The runs of `Build & Deploy (AWS Lightsail)` and `Nightly`
   on the Actions tab since that day show those (`deploy-deploy.log` and `deploy-rollback.log` on the host hold the last run only); ask whoever keeps the host about one done by hand. Then stop here and read "After a restore": whoever uploaded the file saw that succeed.
2. Ask the agency who uploaded a file at that time. An upload that failed with an error is in its audit trail (`AddAttachmentCommand`, not
   successful) at about that time; one the app went down during is not, and the app's log shows the start after it. Whoever it was saw
   the upload fail, and has normally added the file again: the record then has it.
3. Find out whether a record has the same file. The size on the screen is rounded and proves nothing; this compares the content. It prints the kind of record, the id in its page's address
   and the attachment's number for each attachment of that agency that is the same file, and nothing under the file's own hash when there is none.
   Part of a file (`.put-…`) matches nothing, so it needs the agency's word (step 4):

   ```bash
   f=att/<jurisdiction>/<agency>/<yyyy>/<MM>/<name>
   sum=$(docker compose exec -T app sha256sum "/data/uploads/attachments/quarantine/leftover/$f" | cut -c1-64); echo "$sum"
   docker compose exec -T db psql -U postgres -d authority_app -At -v sum="$sum" -v key="$f" <<'SQL'
   SELECT "OwnerType", "OwnerId", "Sequence" FROM "Attachments"
   WHERE "Sha256" = :'sum' AND NOT "IsDeleted" AND split_part("StorageKey", '/', 3) = split_part(:'key', '/', 3);
   SQL
   ```

4. Delete that one file when the query names an attachment **and** somebody at the agency has opened it on its record, or when the agency says in writing that the file is not needed. Keep a note of its name,
   the day and who decided. Whoever handles the files is cleared for criminal justice information, and does not copy them off the host to look at them:

   ```bash
   docker compose exec -T app rm /data/uploads/attachments/quarantine/leftover/att/<jurisdiction>/<agency>/<yyyy>/<MM>/<name>
   ```

   A file the agency wants on a record is added to it as any other, by the person who has it. Do not leave files here for longer than it takes to ask:
   nothing says whose they are, so no search for a court order, a records request or a retention date finds them. Look here also before a court order of that agency is carried out.

**After a restore**, or a roll back, the database may lack attachments that were added since the backup. Their files look just the same, but they are the agency's own,
perhaps the only copies of its photographs. Delete none until the agency has gone through what was lost.

- **10 or fewer** in all are set aside, each as it turns a day old. When a database that has their records is put in place (a newer
  backup, or the one that was replaced), the next sweep puts them back by itself. Until then such a record says that its file is missing; restart the app to
  have it done in an hour.
- **More than 10, those not yet a day old among them, or a database without any attachment:** the sweep moves nothing and logs a critical line each day until it is settled. First make sure
  that the app is on the right database. This lists the files a day old that no record names, in the folder you are in, and changes nothing:

  ```bash
  umask 077
  docker compose exec -T db psql -U postgres -d authority_app -At > named.txt <<'SQL'
  SELECT "StorageKey" FROM "Attachments" UNION SELECT "Key" FROM "CourtOrderPendingFiles";
  SQL
  docker compose exec -T app find /data/uploads/attachments/att -type f -mmin +1440 -printf 'att/%P\n' > stored.txt
  LC_ALL=C comm -13 <(LC_ALL=C sort named.txt) <(LC_ALL=C sort stored.txt) > leftover.txt; wc -l named.txt stored.txt leftover.txt
  ```

  `named.txt` empty beside a full `stored.txt` is an empty or a wrong database, or a query that failed: find out which before you go on. Once it is settled that the records are
  gone for good, set the files of the list aside by hand, since the sweep goes on standing down while there are more than 10. Make the list again just before.
  Nothing is written over, and a sweep would put back a file moved by mistake:

  ```bash
  docker compose exec -T app sh -c 'cd /data/uploads/attachments && umask 077 && while IFS= read -r key; do
    mkdir -p "quarantine/leftover/${key%/*}" && mv -n "$key" "quarantine/leftover/$key"; done' < leftover.txt
  ```

  The agency adds the files it needs again, and the rest is dealt with as above.
- **"could not be moved" in the log**, again each day: the file is most often in both places, as when an older copy of the uploads was laid over the volume after a sweep.
  The commands above leave it alone. Compare the two, with the two names from the log:

  ```bash
  docker compose exec -T -w /data/uploads/attachments app cmp att/<…>/<name> quarantine/leftover/att/<…>/<name> && echo the same
  ```

  If they are the same, delete the one under `quarantine/leftover/`. Where the line says that the file could not be moved **to `att/…`**, a record names it and has it again: that is all. Where it says **to
  `quarantine/leftover/…`**, no record does: such a file counts toward the 10, and the next sweep sets it aside. If they are not the same, keep both and find out why.

A file that a court order removes is never set aside: the order deletes it, and tries again until it is gone (`"CourtOrderPendingFiles"`). An order also deletes a file that
had been set aside before, so do not rename or move files in this folder.

`app.env` can change `AttachmentOrphanSweeper__Enabled` (`true`), `AttachmentOrphanSweeper__InitialDelay` (`01:00:00`, at most 7 days) and
`AttachmentOrphanSweeper__Interval` (`1.00:00:00`, from a minute to 7 days). Write days before the point (`2.00:00:00`): `48:00:00` is read as 48 days, and the app does not start with a time out of
its range. Turn it off while somebody works on a restored database or its files, and bring the app back with `docker compose up -d --no-deps app`: a `start` or a `restart` keeps the settings it had. The 24 hours and the
10 files are fixed.

### Refresh the banned password list

The password rules (roadmap 1.5 PR 6a, D13; CJIS IA-5(1)(a)(1), (10) to (13)) refuse any password on the list bundled
in the image, `Shared.Infrastructure/Identity/BannedPasswords/` (`passwords.txt.gz`, with its source, licence and date in
`version.txt`). The policy asks for the list to be refreshed and compared again every quarter. In a pull request:

1. In an empty directory of its own, download the two source files from SecLists (MIT,
   `https://github.com/danielmiessler/SecLists`), and note the commit they came from
   (`git ls-remote https://github.com/danielmiessler/SecLists refs/heads/master`):
   `Passwords/Common-Credentials/100k-most-used-passwords-NCSC.txt` and
   `Passwords/Common-Credentials/xato-net-10-million-passwords-100000.txt`, both from
   `https://raw.githubusercontent.com/danielmiessler/SecLists/<commit>/`. If SecLists has moved or retired either file,
   or its licence is no longer permissive, stop and ask the owner which list replaces it.
2. Run `python3 -I scripts/refresh-banned-passwords.py --commit <commit> --date <today, YYYY-MM-DD> <NCSC file> <xato file>`
   from the repository root. It rewrites `passwords.txt.gz` and the `Version`, `Entries` and `Source` lines of
   `version.txt`, and refuses a list of fewer than 100,000 entries.
3. Set `ConfigurationKeys.BannedPasswordListVersion` (`Modules.Records.Domain/Common/ConfigurationKeys.cs`) to the same
   date: the settings page shows it beside "Minimum password length", and `BannedPasswordListTests` fails until they agree.
4. Run `PasswordLiteralsTests` (a test or default password the new list refuses is replaced, as PR 6a did) and the
   identity tests, then merge; the next deploy ships it.

The list applies to passwords set from then on, and to those already set at each account's next sign-in (roadmap 1.5 PR
6b-2): a password now on it still signs in, with the second factor, but its session does nothing until a new one is set on
`/account/set-password`. Nobody is signed out by the deploy. How many it reached is in the audit log: `AccountChanged` rows
whose message ends in "(Listed)."

### Give an installation a region administrator

Name auto-linking, the Google Maps key and the region's own values and locks (roadmap 3.11 PR 5) are changed only by a region
administrator, an Admin with no home agency. An installation from before that version, or with one agency, may have none:
add one as the Super user (`Documents/aws-deployment-guide.md`, "First region administrator").

### Let an interface connection call out over HTTPS

An interface that signs what it sends (roadmap 1G.0 PR 13a; `jail-https` is the first) calls only an address the operator
approved, and no screen sets it. The agency gives the connection's id, the last part of its page's address, and the other
party gives the address in writing. In `deploy/aws/app.env` on the host:

```
Interfaces__ApprovedAddresses__<connection id>__Url=https://jail.example.gov/arrests
Interfaces__ApprovedAddresses__<connection id>__Networks__0=203.0.113.0/24
```

- The id is written without its dashes in a variable's name (`3f2a…`, 32 digits); the server reads it either way.
- `Url` is `https`, whole, with no user, query or fragment. `Networks__0`, `__1` and so on are the ranges its name may lead to: ask
  the other party for them, 20 at most. Where it cannot say, `__AnyPublicAddress=true` instead (`true` and no other word: with one
  the server cannot read, the whole entry is passed over, and the page says that no address is approved). An entry with neither, or
  both, approves nothing. A link-local or cloud metadata address is never called, whatever is named. Ranges also stand in for what is not
  checked: a certificate its issuer revoked.
- Restart the app for a change to take effect. The connection's page then shows the address, or what is wrong with it. Give the
  other party the address as the page shows it: it is part of what is signed.
- No secret goes here: the agency stores the signing secret on the connection's page, and it is encrypted in the database.
- Nothing real is called while `Interfaces__LiveTraffic` is off, as it is on the demo host. Turning it on is the owner's decision.

### Restore an agency's role to its default

Under D37 (`Documents/specs/1.3-permissions-remaining.md`) nobody gives a role a permission they
do not hold, so if an agency takes a permission away from every role (an administrator who
unticks `audit.read` everywhere, by mistake or on purpose), nobody in the agency can give it
back. Since 1.3 PR 7b a Super user resets the role: `POST /api/v1/agencies/<agency id>/roles/<role>/reset`
(signed in as Super, with the antiforgery token; no body; `ResetAgencyRoleAsSuperCommand`, `super.jurisdictions`).
The role then follows its recommended default, scopes included, and the change is in the audit trail like any
role change. Record who asked and why. Under separation of duties (1.3 PR 7c), when the agency's `user-admin-restricted`
rule or one of its own permission pairs is on Enforce, a reset that adds to a conflict (the default gives the role a
restricted-access permission while one of its users also administers users or roles, or both sides of a pair) is refused
with 403 `separation-of-duties` and changes nothing; the response's `rule` names the rule. The agency then takes the
other side away first, or switches the rule to Warn (its own `admin.roles` holder, through `PUT /api/v1/separation-rules/<id>`,
recorded as a setting change) and back after the reset. Resetting a role on its legacy basis (`"Basis"` = `Legacy`, roadmap 1.3
PR 6) puts it on today's default, which may be narrower than what it held: say so to whoever asked. The manual
restore (a snapshot, then deleting the agency's row for the role from `"AgencyRoles"` in the records database
and restarting the app) is for an instance where no Super user can sign in; it skips the separation check, so under
Enforce confirm first that no user of the agency would then hold both sides of a rule it enforces.
An agency whose Admin role was edited before roadmap 1.4 PR 5c
gets `audit.manage` from the start-up step `EditedAdminAuditManageGrant`, once; an Admin role it skipped (one the agency
took it off, one holding it only at a scope it cannot be held at, or one whose list could not take it: a warning in the
log names each) is restored this way (Super's reset) if the agency asks. Likewise an agency whose Records or records supervisor role was
edited before roadmap 1.15 PR 3 gets `nibrs.submit` (the monthly NIBRS submission) from the start-up step
`EditedRecordsRoleNibrsSubmitGrant`, once, where the role holds `nibrs.report` and the agency never took `nibrs.submit`
off it.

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

### A user cannot sign in with a temporary password

Since roadmap 1.5 PR 6b-1 an administrator never types a user's password: "New User" and "Reset password" on the Users
page show a generated one once, valid 7 days, and the user's first sign-in goes to `/account/set-password` for their own
(after an administrator's two-step reset too, then a new authenticator). A temporary password past its 7 days is
refused with "This temporary password has expired" (an `Authentication` `NotAllowed` row): the administrator resets the
password again and hands the new one over in person. Five wrong current passwords on the page lock the account, as at
sign-in. The bootstrapped Super's configured password is temporary as well: if its 7 days pass before anyone signs in,
start the app again with the same `Bootstrap__*` lines in `app.env`, which gives it 7 more days (the log says so), then
sign in and set the Super's own.

### A user is asked for a new password at sign-in

Since roadmap 1.5 PR 6b-2 a sign-in asks for a new password, once the code was right, when the one used is on the banned
list or in use longer than the agency's `PasswordMaxAgeDays` ("Longest password age", 365 days by default and at most). The
user sets it on the page they land on; an administrator need not do anything, and a reset only makes them do it twice. On
the React sign-in screen they are sent to the older sign-in page for it, which takes the next authenticator code, not the
one just used. The account's `AccountChanged` row says which of the two it was (`Listed` or `Expired`).

### The only administrator is locked out

Five wrong passwords or codes in a row (recovery codes too since roadmap 1.5 PR 5a) lock an account until an administrator
unlocks it on the Users page. For an administrator nobody else can unlock, a Super user does it: Jurisdictions, the
jurisdiction's **Admins**, and **Unlock** beside their name under "Locked out after too many wrong passwords or codes". That
list shows only while an administrator there is locked out.

1. Be sure who is asking: call them back on a number you already had.
2. Press **Unlock**. It asks for the Super user's password when that was last given over 15 minutes ago.
3. They sign in with the same password and authenticator as before. The agency's audit log says "Account unlocked." with the
   Super user's name.

A phone whose clock is wrong locks the account again: have its clock set automatically first, or use a recovery code. Where the
list says that their temporary password has run out, unlocking does not let them in: only another administrator of their agency can reset
it, and no screen or step on the server does that yet for an only administrator, or for a jurisdiction administrator ("Whole
jurisdiction" in the list), whom no agency's administrator manages. So give each agency a second administrator, who can do
both.

**When there is no button, use the server.** That is so for a Super user's own account; for an administrator whose list line
says that another administrator can unlock them, when that one can't be reached; and when no Super user can sign in. Be as sure
who is asking, then unlock the account in the database:

```sql
-- docker compose exec -T db psql -U postgres authority_auth
UPDATE auth."AspNetUsers" SET "LockoutEnd" = NULL, "AccessFailedCount" = 0
WHERE "NormalizedEmail" = upper('admin@agency.example') RETURNING "Email";
```

It must return one row. The password and the second factor stay as they were. The statement writes no audit row, so record who
asked, who ran it and when.

## Suspected security incident

For the demo, this is the owner's call. For a deployment holding criminal justice
information, the agency has reporting duties with short clocks; the `ncic-cjis` skill
gives the incident reporting requirement. Operationally:

- Do not wipe or redeploy over the evidence. Snapshot the instance first.
- Restrict access: Lightsail firewall, then disable affected accounts in the app (this
  ends their sessions through the security stamp check, and the server's record of each
  session, so no copy of a cookie works afterwards). To end every session at once, end the
  open rows: `UPDATE auth."UserSessions" SET "EndedUtc" = now(), "EndReason" = 'Revoked'
  WHERE "EndedUtc" IS NULL;` (each cookie is refused within 10 seconds, and a page left open
  within about a minute more; the statement writes no audit row, so record when it ran in
  the timeline).
- Rotate what the host held: the deploy SSH key and its GitHub secret, anything in
  `app.env`, and the Data Protection keys (which signs every user out).
- Preserve container logs and the audit trail for the period.
- Record a timeline. Notify the agency's security contact; they notify the state.
