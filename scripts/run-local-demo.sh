#!/usr/bin/env bash
# Run the Blazor UI host locally the way production runs it: published output,
# ASPNETCORE_ENVIRONMENT=Production, PostgreSQL (as the image since the 1.6D cutover), demo
# account + sample dataset seeded.
# Mirrors the ENV block in the Dockerfile. Intended for manual QA and for agents
# driving the app with Playwright (see scripts/demo-browser/).
#
# Usage:
#   scripts/run-local-demo.sh            # publish (if needed) and start in the background
#   scripts/run-local-demo.sh --fresh    # also wipe the databases first (re-seed)
#   scripts/run-local-demo.sh --postgres # accepted and ignored: PostgreSQL is the only provider (1.6D)
#   scripts/run-local-demo.sh --stop     # stop the instance running from DEMO_WORK_DIR
#   scripts/run-local-demo.sh --sdk-only # only install the .NET 10 SDK if missing; start nothing
#   scripts/run-local-demo.sh --no-web       # do not build the React app in web/ (served at /app/)
#   scripts/run-local-demo.sh --no-publish   # reuse an existing $DEMO_WORK_DIR/pub (implies --no-web)
#   scripts/run-local-demo.sh --publish-only # build web/ and publish to $DEMO_WORK_DIR/pub, then exit
#   scripts/run-local-demo.sh --test-clock   # start as Development, with the clock tests move forward
#                                            # (POST /test/clock/advance?minutes=N; roadmap 1.5 PR 3a). Never
#                                            # production-equivalent: for the idle lock's end-to-end tests only.
#
# Environment overrides:
#   DEMO_WORK_DIR       working dir for publish output, data, logs (default /tmp/authority-demo)
#   DEMO_PORT           HTTP port (default 8080)
#   DEMO_ADMIN_PASSWORD password for admin@demo.authorityrecords.dev (default Orchard-Signal-Basalt-3)
#   DEMO_SUPER_PASSWORD password for super@demo.authorityrecords.dev, the local Super user (default Granite-Meadow-Lantern-5),
#                       made on a fresh database by the production bootstrap (Bootstrap__SuperUser*), as a host's
#                       first start makes one; the end-to-end tests sign it in (classic retirement A1b). Temporary
#                       (roadmap 1.5, D14): the first sign-in sets the Super's own password, which the end-to-end
#                       tests take from DEMO_SUPER_OWN_PASSWORD (web/e2e/helpers.ts, default Granite-Meadow-Lantern-6).
#   DEMO_CREATE_LIMIT   Demo__RateLimit__MaxCreatesPerWindow (default: production default, 30/hour
#                       per demo visitor account; raise it for heavy create testing)
#   Demo__Visitors__MaxNewAccountsPerHour  the cap on new visitor accounts an hour (default: production
#                       default, 120; past it every sign-in shares one account). 0 lifts it, as CI (CI set) does.
#   DEMO_HISTORY        1 writes the demo's year of history (Demo__History__Enabled) in the background once the app
#                       listens, minutes after "Ready", on a fresh database; 0 skips it. Default 1, but 0 when CI is
#                       set, so the end-to-end tests see the same records on every run.
#   DEMO_OFFLINE_TRIAL  1 turns the offline unlock trial on (Offline__Trial; roadmap 3.10, PR 4): the page /app/offline-trial, opened at
#                       http://localhost:<port> (a browser makes no passkey for 127.0.0.1). Default 0, as on every host, but 1
#                       when CI is set, for its end-to-end test (web/e2e/offline-trial.spec.ts) and the crawl of its page. Not in
#                       CI's PostgreSQL smoke (the job `smoke` of a11y.yml), which checks the app as a host really runs it.
#   DEMO_LOG_LEVEL      Logging__LogLevel__Default (default Warning, as in production)
#   DEMO_POSTGRES       an Npgsql connection string with no database, for a
#                       role that may create databases (CI sets it from .github/actions/test-postgres).
#                       Unset: this machine's own PostgreSQL, started (and installed with apt) if
#                       needed, with a role authority_demo whose password is kept in DEMO_WORK_DIR.
#                       The two databases are named after DEMO_PORT (authority_demo_<port>_app and
#                       _auth), so instances on different ports run side by side. The role is one
#                       for the machine: a start from another DEMO_WORK_DIR gives it that
#                       directory's password, so restart an instance still running from the first.
#                       The app applies the PostgreSQL migrations at startup, as on the demo host.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
WORK="${DEMO_WORK_DIR:-/tmp/authority-demo}"
PORT="${DEMO_PORT:-8080}"
# The port also names the PostgreSQL databases, so only digits.
[[ "$PORT" =~ ^[0-9]+$ ]] || { echo "DEMO_PORT must be a number, not '$PORT'." >&2; exit 2; }
BASE="http://127.0.0.1:${PORT}"

FRESH=0
# PostgreSQL only since the cutover (roadmap 1.6D, PR 6): the image no longer runs SQLite.
POSTGRES=1
STOP=0
SDK_ONLY=0
NO_WEB=0
NO_PUBLISH=0
PUBLISH_ONLY=0
TEST_CLOCK=0
for arg in "$@"; do
  case "$arg" in
    --fresh) FRESH=1 ;;
    --postgres) ;; # the default; kept so older callers still work
    --stop) STOP=1 ;;
    --sdk-only) SDK_ONLY=1 ;;
    --no-web) NO_WEB=1 ;;
    --no-publish) NO_PUBLISH=1; NO_WEB=1 ;;
    --publish-only) PUBLISH_ONLY=1 ;;
    --test-clock) TEST_CLOCK=1 ;;
    -h|--help) sed -n '2,/^set -euo pipefail/{/^set -euo pipefail/d;p;}' "$0"; exit 0 ;;
    *) echo "Unknown argument: $arg" >&2; exit 2 ;;
  esac
done

stop_app() {
  # Anchor the pattern to the start of the command line. An unanchored
  # `pgrep -f "dotnet Modules.Records.UI.dll"` (or `pkill -f Modules.Records.UI`) also
  # matches any shell whose command text mentions it, e.g. the caller's `bash -c ...`,
  # and kills that shell.
  #
  # Only stop the instance that runs from this DEMO_WORK_DIR (its working directory is
  # "$WORK/pub"), so instances started with other DEMO_WORK_DIR/DEMO_PORT values keep running.
  local pids
  pids="$(own_pids)"
  if [[ -n "$pids" ]]; then
    echo "Stopping running instance (pid $pids)"
    kill $pids || true
    for _ in $(seq 1 20); do [[ -n "$(own_pids)" ]] || break; sleep 0.5; done
  fi
}

own_pids() {
  local pid cwd
  for pid in $(pgrep -f '^dotnet Modules\.Records\.UI\.dll' || true); do
    cwd="$(readlink -f "/proc/$pid/cwd" 2>/dev/null || true)"
    if [[ "$cwd" == "$(readlink -f "$WORK")/pub" ]]; then echo -n "$pid "; fi
  done
}

if [[ "$STOP" == 1 ]]; then stop_app; exit 0; fi

# 1. .NET 10 SDK. In Claude Code cloud sessions the dot.net install script host
#    (builds.dotnet.microsoft.com) is blocked, but packages.microsoft.com is reachable.
if ! command -v dotnet >/dev/null 2>&1 || ! dotnet --list-sdks 2>/dev/null | grep -q '^10\.'; then
  echo "Installing .NET 10 SDK from packages.microsoft.com (apt)…"
  . /etc/os-release
  curl -sSL "https://packages.microsoft.com/config/ubuntu/${VERSION_ID}/packages-microsoft-prod.deb" -o /tmp/packages-microsoft-prod.deb
  dpkg -i /tmp/packages-microsoft-prod.deb >/dev/null
  apt-get update -qq
  DEBIAN_FRONTEND=noninteractive apt-get install -y -qq dotnet-sdk-10.0 >/dev/null
fi
dotnet --list-sdks | grep '^10\.' | tail -1
if [[ "$SDK_ONLY" == 1 ]]; then exit 0; fi

# 2. The React app (web/), built into Modules.Records.UI/wwwroot/app/ so the publish below serves it at /app/
#    (Documents/specs/frontend-shell.md). Rebuilt only when a source is newer than the last build. Without npm it is
#    skipped with a warning, except in CI (CI=true), where a missing app would make the /app checks fail obscurely.
WEB_OUT="$ROOT/Modules.Records.UI/wwwroot/app/index.html"
if [[ "$NO_WEB" == 0 ]]; then
  if ! command -v npm >/dev/null 2>&1; then
    if [[ "${CI:-}" == "true" ]]; then echo "ERROR: npm is required to build web/ (the app at /app/)." >&2; exit 1; fi
    echo "WARNING: npm not found; /app/ will not be served. Install Node 22 or pass --no-web." >&2
  elif [[ ! -f "$WEB_OUT" || -n "$(find "$ROOT/web/src" "$ROOT/web/public" "$ROOT/web/openapi" "$ROOT/web/index.html" "$ROOT/web/package.json" \
        "$ROOT/web/package-lock.json" "$ROOT/web/vite.config.ts" "$ROOT/web"/tsconfig*.json -newer "$WEB_OUT" -print -quit)" ]]; then
    echo "Building the React app (web/)…"
    # npm ci again whenever the lockfile is newer than the installed packages.
    (cd "$ROOT/web" \
      && { [[ -f node_modules/.package-lock.json && ! package-lock.json -nt node_modules/.package-lock.json ]] \
           || npm ci --no-audit --no-fund >/dev/null; } \
      && npm run build >/dev/null)
  fi
fi

# 3. Publish. Run the *published* output: running bin/Release with
#    ASPNETCORE_ENVIRONMENT=Production makes /_framework/blazor.server.js return 500
#    (the static web assets manifest points at the source tree), so Blazor never starts.
# Private to this user: it holds the PostgreSQL password, the Data Protection keys and the published app.
[[ -d "$WORK" ]] || install -d -m 700 "$WORK"
[[ -O "$WORK" ]] || { echo "$WORK belongs to another user; set DEMO_WORK_DIR to a directory of your own." >&2; exit 1; }
# A shared directory such as /tmp (sticky, or writable by its group or by everyone) is not made private: that would
# break it for others.
if [[ -k "$WORK" || -n "$(find "$WORK" -maxdepth 0 \( -perm -o+w -o -perm -g+w \) 2>/dev/null)" ]]; then
  echo "$WORK is a shared directory; set DEMO_WORK_DIR to a directory of your own inside it." >&2; exit 1
fi
chmod 700 "$WORK"   # one made by an earlier run may be readable by others
if [[ "$NO_PUBLISH" == 1 ]]; then
  [[ -f "$WORK/pub/Modules.Records.UI.dll" ]] || { echo "ERROR: --no-publish requires $WORK/pub/Modules.Records.UI.dll to exist." >&2; exit 1; }
  echo "Reusing published app in $WORK/pub"
else
  echo "Publishing Modules.Records.UI to $WORK/pub…"
  dotnet publish "$ROOT/Modules.Records.UI" -c Release -o "$WORK/pub" -nologo -v quiet >/dev/null
fi
if [[ "$PUBLISH_ONLY" == 1 ]]; then exit 0; fi

# 4. Data directories (equivalent of the Docker volumes).
if [[ "$FRESH" == 1 && -d "$WORK/data" ]]; then
  stop_app
  echo "Wiping $WORK/data"
  rm -rf -- "${WORK:?}/data"
fi
mkdir -p "$WORK/data/keys" "$WORK/data/uploads/mugshots" "$WORK/data/uploads/attachments"
mkdir -p -m 700 "$WORK/data/court-order-journal"

# 4b. PostgreSQL: a role and two databases with the ICU en-US collation the demo host
#     uses (a local cluster defaults to C.UTF-8, which sorts by code point). The app applies the
#     migrations at startup. Admin statements go to psql: as the postgres operating-system user for this
#     machine's cluster, or with DEMO_POSTGRES's own credentials.
PG_APP_DB="authority_demo_${PORT}_app"
PG_AUTH_DB="authority_demo_${PORT}_auth"
pg_admin() {
  if [[ -n "${DEMO_POSTGRES:-}" ]]; then
    # The password, if any, through the environment, not psql's command line.
    PGPASSWORD="$(pg_password "$DEMO_POSTGRES")" psql -X -q -At -v ON_ERROR_STOP=1 -d "$(pg_conninfo "$DEMO_POSTGRES" postgres)" "$@"
  elif [[ "$(id -u)" == 0 ]]; then
    runuser -u postgres -- psql -X -q -At -v ON_ERROR_STOP=1 -p "${PG_PORT:-5432}" -d postgres "$@"
  else
    sudo -u postgres psql -X -q -At -v ON_ERROR_STOP=1 -p "${PG_PORT:-5432}" -d postgres "$@"
  fi
}
pg_password() { sed -n 's/.*[Pp]assword=\([^;]*\).*/\1/p' <<<"$1"; }
# An Npgsql connection string (Host=...;Username=...) as libpq keywords, with <database>; no password.
pg_conninfo() {
  local out="" part key value
  IFS=';' read -ra parts <<<"$1"
  for part in "${parts[@]}"; do
    [[ "$part" == *=* ]] || continue
    key="$(tr '[:upper:]' '[:lower:]' <<<"${part%%=*}" | tr -d ' ')"
    value="${part#*=}"
    case "$key" in
      host|server) out+=" host='$value'" ;;
      port) out+=" port='$value'" ;;
      username|userid|user) out+=" user='$value'" ;;
    esac
  done
  printf '%s dbname=%s' "$out" "$2"
}
if [[ "$POSTGRES" == 1 ]]; then
  if [[ -n "${DEMO_POSTGRES:-}" ]]; then
    PG_BASE="$DEMO_POSTGRES"
    PG_OWNER=""
  else
    as_root() { if [[ "$(id -u)" == 0 ]]; then "$@"; else sudo "$@"; fi; }
    if ! command -v pg_lsclusters >/dev/null 2>&1; then
      echo "Installing PostgreSQL (apt)…"
      as_root apt-get update -qq && as_root env DEBIAN_FRONTEND=noninteractive apt-get install -y -qq postgresql >/dev/null
    fi
    # The first cluster pg_lsclusters lists; the app connects to its port.
    read -r PG_VER PG_NAME PG_PORT PG_STATUS _ < <(pg_lsclusters -h | head -n 1) \
      || { echo "PostgreSQL is installed but has no cluster (pg_lsclusters lists none); create one with pg_createcluster." >&2; exit 1; }
    if [[ "$PG_STATUS" != online* ]]; then
      echo "Starting the local PostgreSQL cluster $PG_VER/$PG_NAME…"
      as_root pg_ctlcluster "$PG_VER" "$PG_NAME" start 2>/dev/null || as_root service postgresql start
    fi
    for _ in $(seq 1 30); do pg_admin -c 'SELECT 1' >/dev/null 2>&1 && break; sleep 1; done
    PG_OWNER=authority_demo
    # 32 hex digits, made here; anything else in the file is replaced, since it goes into SQL run as postgres.
    if [[ ! -f "$WORK/postgres-password" || ! "$(<"$WORK/postgres-password")" =~ ^[0-9a-f]{32}$ ]]; then
      rm -f "$WORK/postgres-password"   # so the new file gets the umask's mode, not the old one's
      (umask 077; od -An -tx1 -N16 /dev/urandom | tr -d ' \n' > "$WORK/postgres-password")
    fi
    # On standard input, so the password is on no command line. No CREATEDB: this script creates both databases.
    printf "DO \$\$ BEGIN IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = '%s') THEN CREATE ROLE %s; END IF; END \$\$;\nALTER ROLE %s WITH LOGIN NOCREATEDB NOSUPERUSER PASSWORD '%s';\n" \
      "$PG_OWNER" "$PG_OWNER" "$PG_OWNER" "$(cat "$WORK/postgres-password")" | pg_admin >/dev/null
    PG_BASE="Host=127.0.0.1;Port=$PG_PORT;Username=$PG_OWNER;Password=$(cat "$WORK/postgres-password")"
  fi
  stop_app
  for db in "$PG_APP_DB" "$PG_AUTH_DB"; do
    if [[ "$FRESH" == 1 ]]; then
      echo "Dropping the database $db"
      pg_admin -c "DROP DATABASE IF EXISTS \"$db\" WITH (FORCE)"
    fi
    if [[ "$(pg_admin -c "SELECT count(*) FROM pg_database WHERE datname = '$db'")" == 0 ]]; then
      pg_admin -c "CREATE DATABASE \"$db\" TEMPLATE template0 ENCODING 'UTF8' LOCALE_PROVIDER icu ICU_LOCALE 'en-US'${PG_OWNER:+ OWNER $PG_OWNER}"
    fi
    # Only the owner connects (by default every role may).
    pg_admin -c "REVOKE CONNECT, TEMPORARY ON DATABASE \"$db\" FROM PUBLIC"
  done
fi

# 5. Start in the background with production-equivalent configuration.
stop_app
echo "Starting on $BASE (log: $WORK/app.log)"
(
  cd "$WORK/pub"
  export ASPNETCORE_ENVIRONMENT=Production
  # The test clock exists only in a Development host (Modules.Records.UI/Endpoints/TestClockEndpoints.cs).
  if [[ "$TEST_CLOCK" == 1 ]]; then export ASPNETCORE_ENVIRONMENT=Development; fi
  export ASPNETCORE_URLS="$BASE"
  export DefaultDatabaseProvider=Postgres
  export ConnectionStrings__PostgresAppConnection="$PG_BASE;Database=$PG_APP_DB;Maximum Pool Size=15"
  export ConnectionStrings__PostgresAuthConnection="$PG_BASE;Database=$PG_AUTH_DB;Maximum Pool Size=15"
  export DataProtection__KeysPath="$WORK/data/keys"
  export Mugshots__StoragePath="$WORK/data/uploads/mugshots"
  # Attachments (roadmap 1.8) beside the mugshots, buffered in uploads/incoming; --fresh empties both with the data.
  export Attachments__StoragePath="$WORK/data/uploads/attachments"
  export CourtOrders__JournalPath="$WORK/data/court-order-journal"
  export Demo__AdminPassword="${DEMO_ADMIN_PASSWORD:-Orchard-Signal-Basalt-3}"
  # A Super user, through the production bootstrap (Setup/SuperUserBootstrapper.cs): once one exists it does nothing.
  export Bootstrap__SuperUserEmail="super@demo.authorityrecords.dev"
  export Bootstrap__SuperUserPassword="${DEMO_SUPER_PASSWORD:-Granite-Meadow-Lantern-5}"
  export Logging__LogLevel__Default="${DEMO_LOG_LEVEL:-Warning}"
  # The year of history (demo sprint S-c): written in the background after the app listens. Not in CI by default.
  DEMO_HISTORY="${DEMO_HISTORY:-$([[ -n "${CI:-}" ]] && echo 0 || echo 1)}"
  if [[ "$DEMO_HISTORY" == "1" ]]; then export Demo__History__Enabled=true Demo__History__DelaySeconds=0; fi
  DEMO_OFFLINE_TRIAL="${DEMO_OFFLINE_TRIAL:-$([[ -n "${CI:-}" && "${GITHUB_JOB:-}" != "smoke" ]] && echo 1 || echo 0)}"
  if [[ "$DEMO_OFFLINE_TRIAL" == "1" ]]; then export Offline__Trial=true; fi
  # Plain HTTP on 127.0.0.1: the session cookies keep their pre-1.5 names and are Secure only over HTTPS. Honoured only
  # for a request to localhost or a loopback address (roadmap 1.5, D3); any other host gets the __Host- cookies.
  export Authentication__AllowInsecureCookies=true
  if [[ -n "${DEMO_CREATE_LIMIT:-}" ]]; then export Demo__RateLimit__MaxCreatesPerWindow="$DEMO_CREATE_LIMIT"; fi
  # CI's end-to-end suite signs in more visitors than the hourly cap on new visitor accounts (120); past it every
  # sign-in shares one account and the tests that need two users fail. In CI, with no cap chosen, there is none.
  if [[ -n "${CI:-}" && -z "${Demo__Visitors__MaxNewAccountsPerHour:-}" ]]; then
    export Demo__Visitors__MaxNewAccountsPerHour=0
  fi
  nohup dotnet Modules.Records.UI.dll >"$WORK/app.log" 2>&1 &
  echo $! >"$WORK/app.pid"
)

# 6. Wait for readiness. Poll HTTP rather than grepping the log: at the production log
#    level (Warning) the "Demo account ready" Information line is never written.
STARTED_AT=$SECONDS
for _ in $(seq 1 90); do
  if curl -fs -o /dev/null "$BASE/Account/Login"; then
    echo "Ready after $((SECONDS - STARTED_AT)) s: $BASE  (click 'Explore the live demo', or sign in as admin@demo.authorityrecords.dev)"
    exit 0
  fi
  if ! kill -0 "$(cat "$WORK/app.pid")" 2>/dev/null; then
    echo "App exited during startup:" >&2; tail -40 "$WORK/app.log" >&2; exit 1
  fi
  sleep 2
done
echo "Timed out waiting for $BASE" >&2; tail -40 "$WORK/app.log" >&2; exit 1
