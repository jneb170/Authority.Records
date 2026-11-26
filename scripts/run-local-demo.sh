#!/usr/bin/env bash
# Run the Blazor UI host locally the way production runs it: published output,
# ASPNETCORE_ENVIRONMENT=Production, SQLite, demo account + sample dataset seeded.
# Mirrors the ENV block in the Dockerfile. Intended for manual QA and for agents
# driving the app with Playwright (see scripts/demo-browser/).
#
# Usage:
#   scripts/run-local-demo.sh            # publish (if needed) and start in the background
#   scripts/run-local-demo.sh --fresh    # also wipe the SQLite databases first (re-seed)
#   scripts/run-local-demo.sh --stop     # stop the instance running from DEMO_WORK_DIR
#   scripts/run-local-demo.sh --sdk-only # only install the .NET 10 SDK if missing; start nothing
#   scripts/run-local-demo.sh --no-web   # do not build the React app in web/ (served at /app/)
#
# Environment overrides:
#   DEMO_WORK_DIR       working dir for publish output, data, logs (default /tmp/authority-demo)
#   DEMO_PORT           HTTP port (default 8080)
#   DEMO_ADMIN_PASSWORD password for admin@demo.authorityrecords.dev (default Local-Admin-1!)
#   DEMO_CREATE_LIMIT   Demo__RateLimit__MaxCreatesPerWindow (default: production default, 30/hour
#                       per demo visitor account; raise it for heavy create testing)
#   DEMO_LOG_LEVEL      Logging__LogLevel__Default (default Warning, as in production)
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
WORK="${DEMO_WORK_DIR:-/tmp/authority-demo}"
PORT="${DEMO_PORT:-8080}"
BASE="http://127.0.0.1:${PORT}"

FRESH=0
STOP=0
SDK_ONLY=0
NO_WEB=0
for arg in "$@"; do
  case "$arg" in
    --fresh) FRESH=1 ;;
    --stop) STOP=1 ;;
    --sdk-only) SDK_ONLY=1 ;;
    --no-web) NO_WEB=1 ;;
    -h|--help) sed -n '2,20p' "$0"; exit 0 ;;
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
  elif [[ ! -f "$WEB_OUT" || -n "$(find "$ROOT/web/src" "$ROOT/web/openapi" "$ROOT/web/index.html" "$ROOT/web/package.json" \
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
mkdir -p "$WORK"
echo "Publishing Modules.Records.UI to $WORK/pub…"
dotnet publish "$ROOT/Modules.Records.UI" -c Release -o "$WORK/pub" -nologo -v quiet >/dev/null

# 4. Data directories (equivalent of the Docker volumes).
if [[ "$FRESH" == 1 && -d "$WORK/data" ]]; then
  stop_app
  echo "Wiping $WORK/data"
  rm -rf -- "${WORK:?}/data"
fi
mkdir -p "$WORK/data/db" "$WORK/data/keys" "$WORK/data/uploads/mugshots"

# 5. Start in the background with production-equivalent configuration.
stop_app
echo "Starting on $BASE (log: $WORK/app.log)"
(
  cd "$WORK/pub"
  export ASPNETCORE_ENVIRONMENT=Production
  export ASPNETCORE_URLS="$BASE"
  export DefaultDatabaseProvider=Sqlite
  export ConnectionStrings__SqliteAppConnection="Data Source=$WORK/data/db/app.db;Cache=Shared;Foreign Keys=True"
  export ConnectionStrings__SqliteAuthConnection="Data Source=$WORK/data/db/auth.db;Cache=Shared;Foreign Keys=True"
  export DataProtection__KeysPath="$WORK/data/keys"
  export Mugshots__StoragePath="$WORK/data/uploads/mugshots"
  export Demo__AdminPassword="${DEMO_ADMIN_PASSWORD:-Local-Admin-1!}"
  export Logging__LogLevel__Default="${DEMO_LOG_LEVEL:-Warning}"
  if [[ -n "${DEMO_CREATE_LIMIT:-}" ]]; then export Demo__RateLimit__MaxCreatesPerWindow="$DEMO_CREATE_LIMIT"; fi
  nohup dotnet Modules.Records.UI.dll >"$WORK/app.log" 2>&1 &
  echo $! >"$WORK/app.pid"
)

# 6. Wait for readiness. Poll HTTP rather than grepping the log: at the production log
#    level (Warning) the "Demo account ready" Information line is never written.
for _ in $(seq 1 90); do
  if curl -fs -o /dev/null "$BASE/Account/Login"; then
    echo "Ready: $BASE  (click 'Explore the live demo', or sign in as admin@demo.authorityrecords.dev)"
    exit 0
  fi
  if ! kill -0 "$(cat "$WORK/app.pid")" 2>/dev/null; then
    echo "App exited during startup:" >&2; tail -40 "$WORK/app.log" >&2; exit 1
  fi
  sleep 2
done
echo "Timed out waiting for $BASE" >&2; tail -40 "$WORK/app.log" >&2; exit 1
