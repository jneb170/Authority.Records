#!/usr/bin/env bash
# Runs `dotnet test` with the tests that need a real PostgreSQL switched on, the way CI does
# (.github/actions/test-postgres): starts the PostgreSQL installed on this machine if it is stopped,
# gives the current operating-system user a superuser role on it (local socket, no password), and
# sets AUTHORITY_TEST_POSTGRES to a connection string with no database.
#
#   scripts/test-postgres.sh                                   # the whole solution (--no-build -c Release)
#   scripts/test-postgres.sh ./Infrastructure.IntegrationTests/Infrastructure.IntegrationTests.csproj -c Release --no-build
#   scripts/test-postgres.sh --print                           # only start it and print the connection string
#
# Arguments go to `dotnet test` unchanged. Build first (CLAUDE.md, "Build and test commands").
# For a local or cloud development machine only: never point it at a shared server. It leaves the
# current user as a superuser of the local PostgreSQL, as CI's runner does.
set -euo pipefail

as_root() { if [[ "$(id -u)" == 0 ]]; then "$@"; else sudo "$@"; fi; }
as_postgres() { if [[ "$(id -u)" == 0 ]]; then runuser -u postgres -- "$@"; else sudo -u postgres "$@"; fi; }

if ! command -v pg_lsclusters >/dev/null 2>&1; then
  echo "Installing PostgreSQL (apt)…" >&2
  as_root apt-get update -qq && as_root env DEBIAN_FRONTEND=noninteractive apt-get install -y -qq postgresql >/dev/null \
    || { echo "Installing PostgreSQL failed." >&2; exit 1; }
fi

read -r PG_VER PG_NAME PG_PORT PG_STATUS _ < <(pg_lsclusters -h | head -n 1) \
  || { echo "PostgreSQL is installed but has no cluster (pg_lsclusters lists none); create one with pg_createcluster." >&2; exit 1; }
if [[ "$PG_STATUS" != online* ]]; then
  echo "Starting the local PostgreSQL cluster $PG_VER/$PG_NAME…" >&2
  as_root pg_ctlcluster "$PG_VER" "$PG_NAME" start 2>/dev/null || as_root service postgresql start >/dev/null
fi
for _ in $(seq 1 60); do pg_isready -q -h /var/run/postgresql -p "$PG_PORT" && break; sleep 1; done
pg_isready -q -h /var/run/postgresql -p "$PG_PORT" || { echo "PostgreSQL did not become ready within a minute." >&2; exit 1; }

role="$(id -un)"
[[ "$role" =~ ^[A-Za-z_][A-Za-z0-9_]*$ ]] || { echo "Unexpected user name for a role: $role" >&2; exit 1; }
as_postgres psql -X -q -At -v ON_ERROR_STOP=1 -p "$PG_PORT" -d postgres <<SQL >/dev/null
DO \$\$
BEGIN
  IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = '$role') THEN
    CREATE ROLE "$role";
  END IF;
  ALTER ROLE "$role" LOGIN SUPERUSER;
END
\$\$;
SQL

export AUTHORITY_TEST_POSTGRES="Host=/var/run/postgresql;Port=$PG_PORT;Username=$role"
if [[ "${1:-}" == "--print" ]]; then
  echo "$AUTHORITY_TEST_POSTGRES"
  exit 0
fi
if [[ $# -eq 0 ]]; then
  set -- ./Authority.Records.sln --no-build -c Release
fi
echo "AUTHORITY_TEST_POSTGRES=$AUTHORITY_TEST_POSTGRES" >&2
exec dotnet test "$@"
