# Authority.Records — AWS Deployment Walkthrough

Production runs on a single **AWS Lightsail** instance (Ubuntu 24.04) with Docker:

```
GitHub push (master)
  └── GitHub Actions (.github/workflows/deploy.yml)
        ├── Build & Test
        ├── Publish Image ──────────► ghcr.io/<owner>/<repo>:<sha>
        └── Deploy (SSH) ───────────► Lightsail instance  /opt/authority-records
                                        ├── caddy  :80/:443  Let's Encrypt TLS, HTTP→HTTPS, WebSockets
                                        ├── app    :8080     Blazor Server UI (Modules.Records.UI)
                                        │     ├── volume app-keys     → /data/keys     (Data Protection keys)
                                        │     ├── volume app-uploads  → /data/uploads  (mugshots, attachments; served only by authorized routes)
                                        │     └── volume app-court-orders → /data/court-order-journal  (which records court orders removed)
                                        └── db     :5432     PostgreSQL 16: the records and accounts, reachable from app only
                                              └── volume pg-data      → databases authority_app, authority_auth
```

Since the 1.6D cutover (`Documents/specs/1.6D-postgresql.md`, PR 6) the image keeps its records and accounts in
PostgreSQL, and since 1.6D PR 8 `deploy.sh` starts no other kind of image. The demo's SQLite files from before the
cutover are on the `app-db` volume, which nothing mounts any more; it holds the accounts as they were on the cutover day,
so delete it (see "Backups").

| File | Purpose |
|------|---------|
| `Dockerfile` | Multi-stage build of the UI host image |
| `deploy/aws/provision-lightsail.ps1` | One-time script: key pair, instance, static IP, firewall, snapshots |
| `deploy/aws/cloud-init.sh` | First-boot setup on the instance (Docker, swap, deploy dir) |
| `deploy/aws/docker-compose.yml` | Production stack (app, PostgreSQL, Caddy) |
| `deploy/aws/deploy.sh` | Run on the host by the workflows: deploy, rollback, reset, undo-reset |
| `deploy/aws/test-deploy.sh` | Rehearses `deploy.sh` on a CI runner with stand-in images (`.github/workflows/deploy-script.yml`) |
| `deploy/aws/Caddyfile` | Reverse proxy / TLS config |
| `deploy/aws/app.env.example` | Optional app settings (replaces Azure "Application settings") |
| `.github/workflows/deploy.yml` | Build → push image → deploy over SSH |

**Why this shape:** it matches the old Azure footprint (one B1 App Service on the SQLite
provider) at a similar cost (~$12/month for the 2 GB bundle), and a single instance means
Blazor Server circuits need no sticky-session or SignalR backplane setup. Data lives on the
instance's disk, which survives redeploys and reboots, and is backed up by daily
Lightsail snapshots.

---

## Prerequisites

1. **AWS account** with permission to use Lightsail.
2. **AWS CLI v2** — https://docs.aws.amazon.com/cli/latest/userguide/getting-started-install.html
   — then sign in: `aws configure` (access key) or `aws configure sso`.
3. **OpenSSH client** (`ssh`, `ssh-keygen`) — built into Windows 10+, macOS, Linux.
4. **PowerShell** — Windows PowerShell 5.1 or PowerShell 7+.

---

## Step 1 — Provision the instance (one time)

```powershell
cd C:\path\to\Authority.Records
.\deploy\aws\provision-lightsail.ps1
```

Defaults: region `us-east-1`, bundle `small_3_0` (2 GB RAM), daily snapshots at 06:00 UTC.
Override as needed, e.g. `-Region us-east-2 -BundleId medium_3_0`. List the bundles
available to your account with:

```powershell
aws lightsail get-bundles --query "bundles[?isActive].[bundleId,price,ramSizeInGb]" --output table
```

The script is safe to rerun; it reuses anything that already exists. It:

- generates an SSH key at `~/.ssh/authority-records-deploy` (no passphrase, used by CI) and
  imports the public half into Lightsail
- creates the instance with `cloud-init.sh` as user data (installs Docker + Compose,
  adds 2 GB swap, creates `/opt/authority-records`)
- allocates and attaches a **static IP**
- opens ports 22, 80, 443 (TCP) and 443 (UDP, HTTP/3)
- enables **automatic daily snapshots**

It prints the static IP and the values for the next steps. Docker installation finishes
2–3 minutes after first boot; confirm with:

```powershell
ssh -i ~/.ssh/authority-records-deploy ubuntu@<STATIC_IP> "cloud-init status --wait && docker compose version"
```

**If it reports `status: error`**, see what failed:

```powershell
ssh -i ~/.ssh/authority-records-deploy ubuntu@<STATIC_IP> "cloud-init status --long; sudo tail -n 40 /var/log/cloud-init-output.log"
```

then rerun the setup by hand (it's safe to run more than once; the `-replace` strips any
Windows line endings):

```powershell
((Get-Content deploy\aws\cloud-init.sh -Raw) -replace "`r","") | ssh -i ~/.ssh/authority-records-deploy ubuntu@<STATIC_IP> "sudo sh -s"
```

> Lightsail prepends its own `#!/bin/sh` lines to the user data, so `cloud-init.sh` runs
> under `sh` (dash), not bash. Keep it POSIX: no `pipefail`, `[[ ]]` or arrays.

---

## Step 2 — DNS

At the registrar (Porkbun for `authorityrecords.dev`), replace the old Azure records:

| Type | Host | Answer |
|------|------|--------|
| `A` | *(blank — apex)* | Lightsail static IP |
| `A` | `www` | Lightsail static IP |

Delete the old `asuid` / `asuid.www` TXT records and the `www` CNAME to
`*.azurewebsites.net`; they are Azure-specific. An apex `ALIAS` works too, but a plain `A`
record is simplest.

> **Porkbun gotcha:** new domains ship with parking records (`ALIAS` at the apex, `CNAME`
> at `www` → `pixie.porkbun.com`). Edit those in place rather than adding alongside them.

Caddy requests Let's Encrypt certificates automatically the first time it starts with
DNS pointing at the instance. Nothing else to configure.

---

## Step 3 — GitHub configuration

In **Settings → Environments → production** (create the environment if needed):

**Secrets**

| Name | Value |
|------|-------|
| `LIGHTSAIL_HOST` | The static IP |
| `LIGHTSAIL_SSH_KEY` | Full contents of `~/.ssh/authority-records-deploy` (the private key) |
| `LIGHTSAIL_KNOWN_HOSTS` | The server's SSH host keys (pins the host key; see below) |

Generate `LIGHTSAIL_KNOWN_HOSTS` by reading the host keys over your (already verified) SSH
connection. Copying commands from a browser or chat overwrites the clipboard, so this saves
to a file instead:

```powershell
$ip = "<STATIC_IP>"   # exactly the value of LIGHTSAIL_HOST
ssh -i ~/.ssh/authority-records-deploy ubuntu@$ip "cat /etc/ssh/ssh_host_ed25519_key.pub /etc/ssh/ssh_host_rsa_key.pub" |
  ForEach-Object { "$ip " + (($_ -split ' ')[0..1] -join ' ') } |
  Tee-Object -FilePath "$HOME\lightsail-known-hosts.txt"
notepad "$HOME\lightsail-known-hosts.txt"   # Ctrl+A, Ctrl+C, paste into the secret
```

It should print two lines, `<STATIC_IP> ssh-ed25519 AAAA…` and `<STATIC_IP> ssh-rsa AAAA…`.

> Avoid `ssh-keyscan` on Windows: the built-in OpenSSH's `ssh-keyscan` fails against
> Ubuntu 24.04 with `choose_kex: unsupported KEX method sntrup761x25519-sha512@openssh.com`.
> (On macOS/Linux, `ssh-keyscan -t ed25519,rsa <STATIC_IP>` works too.)

**Variables**

| Name | Value |
|------|-------|
| `SITE_ADDRESS` | `authorityrecords.dev, www.authorityrecords.dev` |
| `ACME_EMAIL` | Email for Let's Encrypt expiry notices |

Then remove the obsolete Azure entries: secrets `AZURE_CREDENTIALS`,
`AZURE_SQL_CONNECTION_STRING`, `AZURE_WEBAPP_UI_NAME`, and variable
`DEFAULT_DATABASE_PROVIDER`.

The image is pushed to GitHub Container Registry using the workflow's built-in
`GITHUB_TOKEN`; no registry credentials need to be configured. The instance pulls with
that same short-lived token during each deploy.

---

## Step 4 — Deploy

Run **Actions → Build & Deploy (AWS Lightsail) → Run workflow**, or wait for the nightly run (`nightly.yml`), which deploys `master` when it moved. A push to `master` tests it but does not deploy.

1. ✅ Build & Test
2. ✅ Publish Image (`ghcr.io/<owner>/<repo>:<commit sha>`)
3. ✅ Deploy to Lightsail: copies the compose stack and `deploy.sh`, writes `.env`, then
   runs `deploy.sh deploy`, which snapshots the databases, restarts on the new image and
   waits for `/health` to report the new commit, then reloads Caddy so a changed Caddyfile
   takes effect. A Caddyfile Caddy rejects only raises a warning, and the last working one
   is put back on disk; a rollback also puts back the Caddyfile from before the deploy. It then signs in from outside as a demo
   visitor. If either check fails, the deploy rolls back by itself and the run fails (see
   [Monitoring and rollback](#monitoring-and-rollback)).

On first boot the app waits for the `db` container, applies the PostgreSQL migrations to
both empty databases, seeds the demo account, and is ready at https://authorityrecords.dev.

> **First smoke test before DNS is ready:** set `SITE_ADDRESS` to `:80` and browse to
> `http://<STATIC_IP>`. Switch it back to the real hostnames once DNS resolves and redeploy
> to get HTTPS. Over plain HTTP the pages load but nobody can sign in: since roadmap 1.5 the
> session and antiforgery cookies are `__Host-` cookies, which a browser sends only over HTTPS
> (`Authentication__AllowInsecureCookies` applies only to `localhost` and loopback addresses).

### First Super user

Development seeding does not run in production, so a fresh database has no Super user.
Bootstrap one once:

```bash
cd /opt/authority-records
cat >> app.env <<'EOF'
Bootstrap__SuperUserEmail='you@example.com'
Bootstrap__SuperUserPassword='<password>'
EOF
chmod 600 app.env
docker compose up -d
docker compose logs app | grep -i bootstrap
```

The password follows the password rules (roadmap 1.5, CJIS IA-5(1)(a)): at least 12
characters (the default minimum; a Super user belongs to no agency, so no agency's setting
changes it), at most 256, and no composition rules, so a passphrase of a few unrelated words
is best. It is refused when it is on the list of common passwords bundled with the
application, is a password this repository has published (the old `Change-Me-1!` example,
the old local defaults; never reuse the local demo's defaults in `scripts/run-local-demo.sh`
either), or contains the account's name (the bootstrapped account is named System Super, so
not `system` or `super`), its user name or the part of its e-mail address before the `@`, or
"Authority Records". Keep the
single quotes: they make Compose take the value literally, so a `$` in the password isn't
treated as a variable. The password itself can't contain a `'`. If the log shows
`Super user bootstrap failed: …`, it names the rule that wasn't met; fix the value with
`nano app.env` and run `docker compose up -d` again.

On startup the app creates the standard roles (Super, Admin, Supervisor, Officer,
Dispatcher, Records) and the Super user. It logs `Bootstrapped Super user …`. The configured
password is temporary (roadmap 1.5, D14; CJIS IA-5 e: it sits in a file on the host): the
first sign-in goes to `/account/set-password` for your own, then to two-step enrolment, and it
stops working 7 days after the start that made the account. If those 7 days pass first, start
again with the same two lines in place: the configured password gets 7 more days. Sign in, set
your password, then **delete those two lines** (`sed -i '/^Bootstrap__/d' app.env`) and run
`docker compose up -d` again. The step is
a no-op once any Super user exists, so it never resets a password.

### First region administrator

Some settings belong to the whole region (the jurisdiction), not to one agency: automatic linking of
names, the Google Maps key, and any value or lock the region sets for its agencies (roadmap 3.11).
No agency's own administrator can change them, and **an installation with a single agency has nobody
who can until this account exists**. Make one at install, or when an existing installation is upgraded
to a version with roadmap 3.11 PR 5: signed in as the Super user, open Jurisdictions, choose the
jurisdiction, then Admins, and add an administrator there. It is an Admin account with no home agency.
In a one-agency installation it may be the same person as the agency's administrator, with a second
account. They set the region's values and locks under Region settings (`/app/region/settings`).

---

## Operations

All commands run on the instance (`ssh -i ~/.ssh/authority-records-deploy ubuntu@<STATIC_IP>`),
in `/opt/authority-records`.

| Task | Command |
|------|---------|
| Status | `docker compose ps` |
| App logs (live) | `docker compose logs -f app` |
| Proxy / TLS logs | `docker compose logs -f caddy` |
| Restart | `docker compose restart app` |
| Apply `app.env` changes | `docker compose up -d --no-deps app` (a changed `postgres.env` needs a deploy or a reset instead, which also set the database role's password) |
| Health | `curl -s https://authorityrecords.dev/health` (`{"status":"Healthy","revision":"<commit>"}`) |
| Roll back the last deploy | `bash deploy.sh rollback` (previous image and the pre-deploy database snapshot; after a reset, `HEALTH_TRIES=120 bash deploy.sh rollback`, because the records are then seeded again) |
| Reset the demo data now | **Actions → Demo reset → Run workflow**, or `HEALTH_TRIES=120 bash deploy.sh reset` on the host (without it the wait is a deploy's, too short for an empty database) |
| Undo the last reset | `bash deploy.sh undo-reset` on the host (puts back the data the reset set aside; only for the image now running) |
| Deploy an older commit | Re-run that commit's successful workflow run (**Actions → run → Re-run all jobs**) |

### Monitoring and rollback

The demo is public and can be opened at any time, so three things guard it, and a nightly
reset keeps its data in the seeded state.

**Automatic rollback.** `deploy/aws/deploy.sh deploy` pulls, starts the `db` container and
waits for it (if it does not come up, the compose file of the last deploy that came up is
put back and `db` restarted with it), stops the app, takes a
snapshot of the databases (each one that exists is copied to `<name>_predeploy`, and one
that does not is recorded as absent), records the running image in `previous-image`, and
starts the new image. If `/health` does not
report the new commit within about three minutes, it puts back the compose file from before
the deploy, restores the databases from the snapshot (one that did not exist before is
dropped) and starts the previous image again.
A failed pull, a database that does not become ready, or an image that does not keep its
records in PostgreSQL (one from before the cutover) stops the deploy before the running app
is stopped, with `.env` naming the running image again. The deploy job then opens the site from a GitHub runner, signs in with **Explore the
live demo**, waits for the React home it lands on, opens the React incident list and its first incident, looks for a call from the simulated dispatch system and opens
the review queue (passed over while the interfaces module is off), and checks that a
Blazor page renders on the server and the hub the classic administration pages connect to answers a connection and its WebSocket handshake, as the visitor (no classic page is open to a
visitor since the arrest page went in classic retirement B11b) (`scripts/demo-browser/check-deploy.js`). If that fails,
the job runs `deploy.sh rollback`, detached from the SSH session so a cancelled run cannot
stop it half way (its log is `deploy-rollback.log` on the host). Either way the workflow run
fails and GitHub emails you. Each deploy prints `free -m` and `docker stats` at the end.

The snapshot is restored because migrations apply at startup and the older image may not
run against the newer schema. Records visitors created between the deploy and the
rollback are lost, which is acceptable only because the demo's data is fictional. The host
keeps two app images, the current one and the previous one; older ones are removed after
each successful deploy.

**Visitor check on demand.** `.github/workflows/demo-check.yml` runs the same visitor
check against `https://authorityrecords.dev` (set the repository variable `DEMO_URL` to
check another address) when you start it from **Actions → Demo check → Run workflow**. It
no longer runs hourly: the nightly reset and every deploy run the same check. A failed run
emails you and appears in the GitHub mobile app.

**Nightly run.** `.github/workflows/nightly.yml` runs at 09:07 UTC (03:07 in Texas in
winter, 04:07 in summer). If `master` differs from the commit the last successful Nightly run checked, it runs
the accessibility crawl, the end-to-end tests, the PostgreSQL smoke and every test on
`master`, then publishes and deploys it as described above; a merge to `master` on its own
no longer deploys, and a manual run of **Build & Deploy (AWS Lightsail)** deploys between
nights. GitHub turns scheduled workflows off after 60 days without repository activity;
turn it back on from **Actions → Nightly**.

**Nightly reset.** Last, the nightly run calls `.github/workflows/demo-reset.yml`, which
runs `deploy.sh reset` on the host and then the visitor check.
The script stops the app, sets the records aside (the database `authority_app` renamed to
`authority_app_prereset`) and the uploaded mugshots and attachments to `/data/uploads/prereset`, and starts
the app, whose migrations and demo seeder build the dataset again with dates relative to that
day. The image reset is the one the app container runs, not the one `.env` names. The accounts
(the database `authority_auth`) are kept, so accounts,
passwords, MFA enrolments and the roles you set in Admin, Users stay; any other change to
the demo agency (records, settings, picklists) goes back to the seeded set. The app is down
for some minutes while it fills the empty database. If it does not come back healthy, or the visitor check afterwards
fails, the earlier files are moved back (`deploy.sh undo-reset`) and the run fails, which
emails you. The set-aside data stays until the next reset. If putting it back fails,
the script leaves `reset-undo-failed` in `/opt/authority-records` and refuses later resets
until you recover what was not put back and remove that file: the files move back first, so
that is the database `authority_app_prereset`, and the mugshots and attachments in
`/data/uploads/prereset` only when moving them is what failed. The last deploy's snapshot of
the records would come back without their files after a reset, so a rollback after a reset
restores the accounts from the snapshot and drops the records database, which the older image
seeds again as on a first start. The script refuses
to run when the app is not healthy beforehand or when the running app's environment turns
the demo off (`Demo__Enabled=false`). A reset and a deploy never run at the same time on
the host: both take the lock in `deploy.sh`. To stop the nightly reset, set the repository
variable `DEMO_RESET` to `off`; a run started by hand still runs.

**Uptime alert within minutes (one-time setup).** The nightly visitor check catches a site that is up
but broken; an uptime service catches an outage quickly and can alert your phone. Use any
free service that checks a URL every few minutes and has a mobile app, for example
UptimeRobot or Better Stack:

1. Create an HTTP(S) monitor for `https://authorityrecords.dev/health`, interval 5
   minutes, alerting when the status is not 200. Add a keyword check for `Healthy` if
   the service offers one. A nightly reset takes the site down for some minutes after 09:07 UTC:
   set a maintenance window there, or alert only after two failed checks.
2. Turn on push alerts in the service's phone app, and email as a fallback.
3. Test it: on the host run `docker compose stop app`, wait for the alert, then
   `docker compose start app`.

`/health` is anonymous and returns only the status and the commit the image was built
from. It queries both databases, so it fails if either is missing or unreadable.

### App settings & secrets

Anything previously set as an Azure App Service *Application setting* goes in
`/opt/authority-records/app.env` (start from `deploy/aws/app.env.example`). Use `__` for
nested keys, e.g. `Demo__RateLimit__WindowMinutes=60`. Deploys never overwrite this file.

The database provider and paths are fixed in the image (`DefaultDatabaseProvider=Postgres`,
with the connection strings in `postgres.env` below, `DataProtection__KeysPath=/data/keys`). Do not set
`DefaultDatabaseProvider` in `app.env`: `deploy.sh` reads it from the image to decide what
to snapshot, restore and reset.

**Where to report a vulnerability (CJIS RA-5(11)).** Two settings publish `https://<host>/.well-known/security.txt`,
which anyone can read without signing in. Without the first, which is how the demo runs, the address answers 404.

- `Security__Contact`: a mailbox (`security@example.org`, published as `mailto:`) or an `https` page. Somebody must read
  it: set it only once it does.
- `Security__PolicyUrl` (optional): the `https` address of the reporting policy, such as this repository's
  [SECURITY.md](../SECURITY.md) on GitHub.

A mistyped value does not stop the app: it is left out, and the log says so at the start, naming the setting. So open the
address after setting either one.
The file's `Expires` is a year after the image was built. Both are for whoever runs the installation, not for an
agency, so they are not on Agency Settings.

**PostgreSQL passwords.** The first deploy that starts the `db` container creates two files
beside `app.env`, mode 600, and never overwrites them:

- `postgres.env`, read by the app: `ConnectionStrings__PostgresAppConnection` and
  `ConnectionStrings__PostgresAuthConnection`, both as the role `authority` (it may sign in
  and create databases; it is not a superuser), with one random 32-character password.
  `deploy.sh` sets the role's password from this file on every deploy, reset and rollback,
  so to change it, edit both lines (letters and digits only, 16 to 128 characters, inside the
  single quotes) and run a deploy or a reset straight away. Each of those commands refuses to
  start while a line of either file is not `KEY='value'`, and names only the line number.
- `postgres-init.env`, read by the `db` container: the superuser password the PostgreSQL
  image needs to initialise an empty data directory. `deploy.sh` then removes the
  superuser's password, so it cannot sign in over the network at all; `deploy.sh` reaches
  it over the socket inside the container (`docker compose exec db psql -U postgres`).

Neither password is in the repository, a workflow log or a GitHub secret. The `db`
container is on a network only the app shares (Caddy is not on it) and publishes no port.

Who can act as the database superuser: anyone with a shell on the host as `ubuntu` (a member
of the `docker` group, so `docker compose exec db psql -U postgres` works), which today means
whoever holds the `LIGHTSAIL_SSH_KEY` secret, and so every run of the deploy, reset and check
workflows in the `production` environment. That is the privileged-access list a CJIS audit
asks for. The superuser's initialisation password also stays in the `db` container's
environment (`docker inspect`), readable by the same people.

### Public demo

On first start the app seeds the **Demo Police Department**: a demo admin
(`admin@demo.authorityrecords.dev`), the public demo account that the sign-in page's
**Explore the live demo** button uses (Supervisor role), and a curated sample dataset. A visitor may choose to enter as a patrol
officer or a records clerk instead, and switch inside the demo; each role they take counts as one of the hour's visitor accounts
(`Demo__Visitors__MaxNewAccountsPerHour`, 120).
The dataset is seeded once and skipped once any Name exists in the demo jurisdiction.

- **Demo admin password:** set `Demo__AdminPassword` in `app.env`. It is re-applied on
  every start. Without it, the account has a random password and can't be used. It must
  pass the password rules above, and since the account is `admin@demo…` (Demo Admin, of the
  Demo Police Department) it may not contain `admin` or `demo`, and no password this
  repository has published (`Change-Me-1!` and the old local defaults) is accepted. A value
  the rules refuse is never the working password, and the log says so on every start
  (`Demo:AdminPassword does not meet the password rules`): an account that has it, or another
  published password, gets a random password; one with a password of its own keeps it.
  Before the first deploy after roadmap 1.5 PR 6a, check that the host's
  `Demo__AdminPassword` and any `Bootstrap__SuperUserPassword` pass; the demo still seeds
  either way.
- **Breached-password check (optional):** `Authentication__PasswordRangeCheck=PwnedPasswords`
  also asks the Pwned Passwords range API (`api.pwnedpasswords.com`) about each new password,
  and about one in use at a sign-in every 90 days (roadmap 1.5 PR 6b-2), sending only the first
  five hex characters of its SHA-1. Off by default: an agency turns it on once its CJIS Systems
  Agency allows the call. If the API cannot be reached, the bundled list alone decides and a
  warning is logged; sign-ins then ask again each time, waiting up to three seconds.
- **The notice before sign-in:** every sign-in page shows the four statements CJIS AC-8 requires; no setting changes or
  removes them. If your CJIS Systems Agency asks for wording of its own, put it in
  `Authentication__LogonNotice__Text` in `app.env`: one line of plain text in single quotes, up to 2,000 characters, with
  `\'` for an apostrophe (a bare one ends the text there: Docker Compose then refuses the whole file, or cuts the notice
  short and says nothing); it follows the four statements. `Authentication__LogonNotice__Acknowledgement=Checkbox` asks for a tick before signing in; by default
  selecting the sign-in button acknowledges the notice, and the page says so. The demo's button, where the demo is on, asks for
  neither. Nobody is signed out by a change of either.
  The log at start names a value that needs correcting. A misspelled setting name is not read and nothing says so, so open
  the sign-in page after a change.
- **Keep each wording.** The audit log's row of a sign-in names the version of the notice the user acknowledged, not its
  words. The version is the first 16 digits of the text's SHA-256, so it can always be worked out again from a kept copy.
  After setting or changing the wording, or turning the demo on or off, save what is shown and its version:

  ```bash
  curl -s https://your.domain/api/v1/auth/options | jq -j .notice > notice-$(date +%F).txt
  sha256sum notice-$(date +%F).txt | cut -c1-16    # the version, as noticeVersion in the audit log
  ```
- **Who built the demo:** `About__AuthorName`, `About__LinkedInUrl` and `About__WebsiteUrl`, shown on the sign-in page and
  on `/app/about`; with none set, no line is shown. `About__Enabled=false` hides the sign-in page's project panel
  and that line on both pages.
- **Maps:** `Demo__GoogleMapsApiKey`, a Google Maps browser key, is written to the demo region at every start; unset, the
  demo shows no maps. Limit the key to the site's address and the Maps APIs: see "The demo's maps" in the
  [runbook](../.claude/skills/production-operations/references/runbook.md#the-demos-maps).
- **Who has tried the demo:** a Super user's **Demo visits** screen lists each visit, with its IP address and roughly where that is,
  for a year and through every reset. The server fetches a free file of places from `download.db-ip.com` each month and after each
  deploy (about 60 MB, 120 MB unpacked in the container), and sends it nothing about a visitor; `Demo__Visits__FindPlaces=false` stops that, and places then read "Unknown".
- **Hide modules from the demo:** `Demo__DisabledModules=arrests,cases` (comma-separated module keys from
  `ModuleCatalog`: `incidents`, `arrests`, `citations`, `cases`). Applied to the demo agency after seeding, on
  every start; removing a key brings the module back with its data. An unknown key, or a core module, stops the
  start, and a failure to apply it is logged as an error. Modules whose screens have not merged yet
  (`DemoModules.WithoutScreens`: none since roadmap 1.17 PR 8a) are switched off whatever the setting says.
- **Turn the demo off:** `Demo__Enabled=false`. An agency's server must. Its demo accounts are then ordinary ones: they need a
  second factor, and at the next start every demo visitor is signed out, and the shared account can lock and loses its published
  password. That is for good: with the demo on again the button works as before, but nobody can sign in as that account with
  `Demo@1234` until the accounts database is made anew. While the demo is on, administrators see a banner on every page of the app that the server's sign-in settings do not
  meet the CJIS Security Policy; only the demo's own administrator (`admin@demo.authorityrecords.dev`) does not.
- **Re-seed after visitors have changed the data:** this happens every night (see
  "Nightly reset" under [Monitoring and rollback](#monitoring-and-rollback)). To do it now,
  run **Actions → Demo reset → Run workflow**.

### Backups

- **Automatic:** Lightsail takes a daily instance snapshot (last 7 kept). Restore by
  creating a new instance from a snapshot in the Lightsail console, then move the static
  IP to it.
- **Manual snapshot** before risky changes:
  `aws lightsail create-instance-snapshot --instance-name authority-records --instance-snapshot-name pre-change-$(Get-Date -Format yyyyMMdd)`
- **Copy the databases off the box** (PostgreSQL, since the 1.6D cutover): the daily instance
  snapshot includes the `pg-data` volume. A dump of one database, without stopping
  anything: `(umask 077; docker compose exec -T db pg_dump -U postgres -Fc authority_app > app.dump)`
  (and the same for `authority_auth`, whose dump holds every password hash and authenticator
  key: keep it mode 600 and off shared storage, and delete it when done), then `scp` them down.
  The runbook's "Restore" section restores one.
- **The SQLite files from before the cutover** are on the `app-db` volume, mounted nowhere since
  1.6D PR 8. They are not a backup of anything that runs: `auth.db` holds every account, password
  hash and authenticator key as they were on the cutover day, and a deploy of a commit from before
  the cutover would start on them. Once the first deploy after 1.6D PR 8 has passed, delete the
  volume on the host: `cd /opt/authority-records && docker volume rm authority-records_app-db`.
  The runbook's "Back up" covers the keys and the uploads.
- **The court order journal** (the `app-court-orders` volume, roadmap 1.20) is copied off the box apart from
  the rest, after each order that is carried out, and is never put back to an older state: it is what tells the app, after a
  restore, which records a court ordered removed. No deploy, rollback or reset touches it. The runbook's "Back up" and
  "After a restore" say how.

### Scaling

- Vertical: create a larger bundle from a snapshot (`medium_3_0` = 4 GB) and move the static IP.
- Horizontal scale-out is **not** supported by this topology: the PostgreSQL container and local mugshot and attachment
  storage are single-node, and Blazor Server circuits are stateful. Going multi-instance
  would mean a managed PostgreSQL (RDS or Lightsail's own, the same connection strings in
  `postgres.env`), S3 for mugshots and attachments, a shared Data Protection key store, and an ALB with
  sticky sessions.

### Security notes

- SSH is key-only (Lightsail Ubuntu default). Port 22 is open to the internet because
  GitHub-hosted runners have no fixed IP range; restrict it in the Lightsail console
  (**Networking → IPv4 Firewall**) if you deploy from a self-hosted runner instead.
- Ubuntu security updates install automatically (`unattended-upgrades`). Reboot
  occasionally for kernel updates: the containers restart on their own
  (`restart: unless-stopped`).
- **A proxy of your own.** Caddy, as set up here, tells the app who is calling, and replaces whatever address a caller claims.
  Another proxy or load balancer in front must do the same: set `X-Forwarded-For` and `X-Forwarded-Proto` itself on every
  request, and be the only way to reach the app. Without the address, everybody behind the proxy counts as one client for the
  limits on wrong sign-in tries (60 a minute in all), and a proxy on the app's own machine looks like a browser there, which
  `Authentication__RequireMfa=false` would excuse from the second factor.
- The app container runs as a non-root user. Data Protection keys are stored unencrypted
  on the `app-keys` volume (same as on Azure App Service); access to the instance is
  equivalent to access to those keys.
