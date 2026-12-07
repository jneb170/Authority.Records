#!/usr/bin/env bash
# Deploys or rolls back the app on the Lightsail host. The deploy workflow copies this
# file to /opt/authority-records next to docker-compose.yml and .env and runs it there.
#
#   deploy.sh deploy     Start the image named by APP_IMAGE in .env. Before stopping the
#                        running app it snapshots the databases, and if the new version
#                        does not report healthy within the wait it rolls back by itself.
#                        Then it applies the Caddyfile the workflow copied (see reload_caddy).
#   deploy.sh rollback   Return to the image that was running before the last deploy and
#                        restore the snapshot taken by that deploy, and put back the
#                        Caddyfile from before it. The workflow calls this when the check
#                        it runs from outside fails.
#   deploy.sh reset      Return the public demo to its seeded state: set the records database
#                        and the uploaded mugshots aside and restart, so the app and the demo
#                        seeder build the dataset again (with dates relative to today). The
#                        accounts database is kept, so accounts, passwords and MFA stay. If
#                        the app does not come back healthy, the set-aside data is put back.
#                        Run nightly by .github/workflows/demo-reset.yml.
#   deploy.sh undo-reset Put back the data the last reset set aside, discarding the reseeded
#                        data. The reset workflow calls this when its visitor check fails
#                        (for example, the app came up but the seeder did not fill the database).
#
# Two kinds of storage (roadmap 1.6D, Documents/specs/1.6D-postgresql.md, section 8). An image
# keeps its records either in SQLite files (app.db, auth.db on the app-db volume) or in two
# PostgreSQL databases (authority_app, authority_auth) in the db container. Which one is read
# from the image's own DefaultDatabaseProvider, never guessed. Across the move from one to the
# other the image being replaced and the image replacing it differ, so every command here
# handles both:
#   snapshot   SQLite files are copied; each PostgreSQL database that exists is copied to
#              <name>_predeploy, and one that does not is recorded as absent. Both, whatever
#              the image being replaced uses.
#   rollback   Restores the storage of the image it returns to: for a SQLite image the files,
#              and the PostgreSQL databases as recorded (an absent one is dropped, so the next
#              attempt starts clean); for a PostgreSQL image the databases.
#   reset      The storage of the running image: app.db, or the database authority_app.
# A database is replaced by renaming it aside, renaming the copy in, then dropping the old one,
# never by dropping first, so an interrupted run leaves one of the two under the real name.
# A database counts as absent only when a query that succeeded says so: if PostgreSQL cannot be
# asked, the snapshot fails and the deploy stops with the old app running.
#
# Why the snapshot: migrations apply when the app starts, and redeploying an older image
# does not reverse them. Restoring the copies taken just before the deploy returns the
# schema the older image expects. This is right for the public demo, whose data is
# fictional: records created between the deploy and the rollback are lost. An agency
# deployment needs backward-compatible migrations instead (see the production-operations
# skill, "Migrations").
#
# PostgreSQL credentials, created here on the first deploy that needs them, mode 600, never
# overwritten, in no repository, workflow log or GitHub secret:
#   postgres.env       read by the app: its two connection strings, as the role `authority`
#                      (LOGIN CREATEDB, not a superuser). This script sets that role's password
#                      from the file on every deploy, so the file is the one place it lives.
#   postgres-init.env  read by the db container: the superuser password the image needs to
#                      initialise an empty data directory. This script then removes it from
#                      the role (PASSWORD NULL), so the superuser cannot sign in over the
#                      network at all; it works only over the socket inside the container,
#                      which is how this script reaches it.
#
# Files kept in this directory:
#   previous-image      image that was running before the last deploy (rollback target)
#   current-image       image the last successful deploy or rollback left running
#   predeploy-for       the image the last snapshot was taken for, written when the snapshot
#                       has finished, so a rollback never restores a snapshot from an older
#                       deploy. The SQLite copies are in /data/db/predeploy on the app-db
#                       volume, the PostgreSQL ones are <name>_predeploy databases, and
#                       predeploy-postgres records which databases were present.
#   prereset-complete   the image and storage kind a reset set data aside for, written when the
#                       set-aside finished. The data is in /data/db/prereset (SQLite),
#                       authority_app_prereset (PostgreSQL) and /data/uploads/prereset, kept
#                       until the next reset or an undo-reset.
#   reset-undo-failed   an undo that could not put the data back; resets refuse to run while
#                       it exists, so they never delete the only copy.
set -euo pipefail

cd "$(dirname "$0")"

# One deploy, rollback or reset at a time, including ones started by hand over SSH. The
# deploy workflow takes this lock itself before it moves the uploaded files into place, then
# runs this script with DEPLOY_LOCK_HELD=1 and the lock still held.
# Opened read-only (flock does not need write access), so a lock file first created by a
# run under sudo does not lock the ubuntu user out.
if [ "${DEPLOY_LOCK_HELD:-}" != 1 ]; then
  [ -e .deploy.lock ] || : > .deploy.lock
  exec 9<.deploy.lock
  if ! flock -w "${LOCK_WAIT:-600}" 9; then
    echo "Another deploy, rollback or reset is still running; giving up." >&2
    exit 1
  fi
fi

HEALTH_TRIES="${HEALTH_TRIES:-45}"       # x HEALTH_INTERVAL seconds; startup runs migrations
HEALTH_INTERVAL="${HEALTH_INTERVAL:-4}"  # and the demo seeder before the app listens
DB_TRIES="${DB_TRIES:-60}"               # x 2 seconds for the db container to accept connections

# The PostgreSQL layout (decision 2 of the 1.6D specification). Fixed names, all lower case,
# so they need no quoting in SQL.
PG_APP_DB=authority_app
PG_DATABASES="authority_app authority_auth"
PG_APP_ROLE=authority

log() { printf '%s %s\n' "$(date -u +%H:%M:%S)" "$*"; }

env_image() { sed -n 's/^APP_IMAGE=//p' .env | tail -n 1; }

set_env_image() {
  local tmp
  tmp="$(mktemp)"
  grep -v '^APP_IMAGE=' .env > "$tmp" || true
  printf 'APP_IMAGE=%s\n' "$1" >> "$tmp"
  cat "$tmp" > .env
  rm -f "$tmp"
}

running_image() {
  local id
  id="$(docker compose ps -q app 2>/dev/null | head -n 1 || true)"
  [ -n "$id" ] || return 0
  docker inspect --format '{{.Config.Image}}' "$id" 2>/dev/null || true
}

# sqlite, postgres or unknown: the storage an image uses, from its DefaultDatabaseProvider.
# The image decides (the Dockerfile sets it), so a rollback that starts an older image with
# the current compose file still uses that image's storage.
image_kind() { env_kind image "$1"; }

# The same for the running app container, whose environment also holds what app.env or an
# override file set, so a DefaultDatabaseProvider set there (against the guide) still counts.
running_kind() {
  local id
  id="$(docker compose ps -q app 2>/dev/null | head -n 1 || true)"
  if [ -z "$id" ]; then echo unknown; return 0; fi
  env_kind container "$id"
}

# env_kind image|container <ref>
env_kind() {
  local env provider
  if ! env="$(docker "$1" inspect --format '{{range .Config.Env}}{{println .}}{{end}}' "$2" 2>/dev/null)"; then
    echo unknown
    return 0
  fi
  provider="$(sed -n 's/^DefaultDatabaseProvider=//p' <<<"$env" | tail -n 1)"
  case "${provider,,}" in
    sqlite) echo sqlite ;;
    postgres | postgresql | npgsql) echo postgres ;;
    *) echo unknown ;;
  esac
}

# Runs a shell snippet in a one-off app container with the app's volumes mounted. Uses
# the image currently named in .env; the app service must be stopped.
in_app_volumes() {
  docker compose run --rm --no-deps -T --entrypoint sh app -c "$1"
}

# Starts the app and Caddy by name, never the whole project, so a db container that cannot be
# created does not stop a SQLite app from coming back.
start_app() {
  docker compose up -d --no-deps app caddy
}

# 0 when GET <path> on the app answers 2xx, asked from the Caddy container over the
# compose network (the same route real traffic takes, minus TLS).
probe() {
  docker compose exec -T caddy wget -q -T 10 -O - "http://app:8080$1" 2>/dev/null
}

# Waits for the app. With an expected revision, /health must report it, so an old
# container still answering is not mistaken for the new one.
wait_until_up() {
  local path="$1" expect="${2:-}" i body
  for i in $(seq 1 "$HEALTH_TRIES"); do
    if body="$(probe "$path")"; then
      if [ -z "$expect" ] || grep -q "\"revision\":\"$expect\"" <<<"$body"; then
        log "App is up ($path${expect:+, revision $expect})."
        return 0
      fi
    fi
    sleep "$HEALTH_INTERVAL"
  done
  return 1
}

# Nobody can run `free` on the host during the sprint, so each deploy prints it to the log.
report_memory() {
  log "Memory on the host (MB) and per container:"
  free -m || true
  docker stats --no-stream --format 'table {{.Name}}\t{{.MemUsage}}\t{{.MemPerc}}\t{{.CPUPerc}}' || true
}

# ── PostgreSQL ──────────────────────────────────────────────────────────────────────────────

# 32 random hex characters.
random_hex() { od -An -tx1 -N16 /dev/urandom | tr -d ' \n'; }

# Creates the two credential files when they are missing. Never overwrites one: the owner may
# have replaced a password by hand.
# Each file is written to a temporary name and moved into place only when the write and a check
# of it succeeded: a file is "never overwritten", so a truncated one would block every command.
ensure_postgres_env() {
  local pw
  if [ ! -e postgres-init.env ]; then
    pw="$(random_hex)"
    [[ "$pw" =~ ^[0-9a-f]{32}$ ]] || { log "Could not generate a password."; return 1; }
    if ! (umask 077
          printf '%s\n' \
            '# Superuser password for initialising an empty PostgreSQL data directory (deploy.sh).' \
            '# deploy.sh removes it from the role afterwards, so it opens nothing; keep the file.' \
            "POSTGRES_PASSWORD=$pw" > postgres-init.env.tmp &&
          grep -q "^POSTGRES_PASSWORD=$pw\$" postgres-init.env.tmp &&
          mv postgres-init.env.tmp postgres-init.env); then
      rm -f postgres-init.env.tmp
      log "Could not write postgres-init.env."
      return 1
    fi
    log "Created postgres-init.env."
  fi
  if [ ! -e postgres.env ]; then
    pw="$(random_hex)"
    [[ "$pw" =~ ^[0-9a-f]{32}$ ]] || { log "Could not generate a password."; return 1; }
    if ! (umask 077
     printf '%s\n' \
       '# The app'"'"'s PostgreSQL connections, as the role authority (deploy.sh). deploy.sh sets' \
       '# the role'"'"'s password from the first line on every deploy; both lines must carry the' \
       '# same one, letters and digits only. Mode 600; not in the repository.' \
       "ConnectionStrings__PostgresAppConnection='Host=db;Port=5432;Database=$PG_APP_DB;Username=$PG_APP_ROLE;Password=$pw;Maximum Pool Size=15'" \
       "ConnectionStrings__PostgresAuthConnection='Host=db;Port=5432;Database=authority_auth;Username=$PG_APP_ROLE;Password=$pw;Maximum Pool Size=15'" \
       > postgres.env.tmp &&
     [ "$(grep -c "Password=$pw;Maximum Pool Size=15'\$" postgres.env.tmp)" = 2 ] &&
     mv postgres.env.tmp postgres.env); then
      rm -f postgres.env.tmp
      log "Could not write postgres.env."
      return 1
    fi
    log "Created postgres.env."
  fi
  chmod 600 postgres-init.env postgres.env
}

# The role's password, from postgres.env, on standard output. Explains a failure on standard
# error (the caller captures standard output), and never prints a value.
app_role_password() {
  local app auth
  app="$(sed -n 's/^ConnectionStrings__PostgresAppConnection=//p' postgres.env | tail -n 1 | sed -n 's/.*[;'"'"'"]Password=\([^;'"'"'"]*\).*/\1/p')"
  auth="$(sed -n 's/^ConnectionStrings__PostgresAuthConnection=//p' postgres.env | tail -n 1 | sed -n 's/.*[;'"'"'"]Password=\([^;'"'"'"]*\).*/\1/p')"
  if ! [[ "$app" =~ ^[A-Za-z0-9]{16,128}$ ]]; then
    log "postgres.env has no usable password in ConnectionStrings__PostgresAppConnection (16 to 128 letters and digits)." >&2
    return 1
  fi
  if [ "$app" != "$auth" ]; then
    log "The two connection strings in postgres.env carry different passwords; they must be the same." >&2
    return 1
  fi
  printf '%s' "$app"
}

# Compose reads both files whenever it creates a container, and quotes a line it cannot parse
# in its error, password included, into the workflow log. So every command checks them first,
# before it stops anything, and names only the line. A line is a comment, blank, or
# KEY='value' or KEY=value, with no quote or $ inside the value.
check_postgres_env() {
  local f n line
  for f in postgres.env postgres-init.env; do
    [ -e "$f" ] || continue
    n=0
    while IFS= read -r line || [ -n "$line" ]; do
      n=$((n + 1))
      [[ -z "${line//[[:space:]]/}" || "$line" =~ ^[[:space:]]*# ]] && continue
      if ! [[ "$line" =~ ^[A-Za-z_][A-Za-z0-9_]*=(\'[^\'\$]*\'|[^\'\"\$#]*)$ ]]; then
        log "$f, line $n, is not KEY='value' with no quote or \$ inside the value; fix it on the host (the line is not shown, as it may hold a password)."
        return 1
      fi
    done < "$f"
  done
}

# psql as the container's superuser over the socket inside the container (trust, no password).
# SQL on standard input, one statement at a time, so CREATE and DROP DATABASE run outside a
# transaction and no value appears on a command line.
pg_exec() {
  docker compose exec -T db psql -X -q -At -v ON_ERROR_STOP=1 -U postgres -d postgres
}

# yes or no; fails when PostgreSQL could not be asked, which is never taken to mean "no".
pg_exists() {
  local out
  out="$(printf "SELECT CASE WHEN EXISTS (SELECT 1 FROM pg_database WHERE datname = '%s') THEN 'yes' ELSE 'no' END;\n" "$1" | pg_exec)" || return 1
  case "$out" in
    yes | no) printf '%s' "$out" ;;
    *) return 1 ;;
  esac
}

# Ends every session on the given databases (CREATE DATABASE ... TEMPLATE and RENAME refuse
# while one is connected). Prints a line only when it ended one: the app is stopped at every
# point this runs, so a session here is unexpected and worth seeing in the log.
pg_end_sessions_sql() {
  local list="" db
  for db in "$@"; do list="${list:+$list, }'$db'"; done
  printf "SELECT 'Ended ' || count(*) || ' session(s) still connected to ' || string_agg(DISTINCT datname, ', ') FROM (SELECT datname, pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname IN (%s) AND pid <> pg_backend_pid()) AS ended;\n" "$list"
}

# Runs SQL from standard input as pg_exec does, and logs what it printed (only the sessions
# line above prints anything).
pg_exec_logged() {
  local out line
  out="$(pg_exec)" || return 1
  while IFS= read -r line; do
    [ -z "$line" ] || log "$line"
  done <<<"$out"
}

# Runs renames (ALTER DATABASE statements on standard input) in one transaction, after ending
# the sessions on the databases named, and tries again if a session connects meanwhile.
# PostgreSQL renames a database inside a transaction, so a swap is all or nothing.
pg_renames() {
  local sql i
  sql="$(cat)"
  for i in 1 2 3 4 5; do
    if { pg_end_sessions_sql "$@"; printf 'BEGIN;\n%s\nCOMMIT;\n' "$sql"; } | pg_exec_logged; then
      return 0
    fi
    sleep 1
  done
  log "Could not rename the databases $*."
  return 1
}

pg_rename() {
  printf 'ALTER DATABASE %s RENAME TO %s;\n' "$1" "$2" | pg_renames "$1"
}

pg_drop() {
  { pg_end_sessions_sql "$1"; printf 'DROP DATABASE IF EXISTS %s WITH (FORCE);\n' "$1"; } | pg_exec_logged
}

# Puts <source> in place of <name>: in one transaction <name> is renamed aside and <source>
# renamed in, so at every moment one of them has the real name; then the old one is dropped.
# Does nothing when <source> does not exist (put in place by an earlier run that stopped
# before the drop, or never made). <name>_replaced only ever holds a database that was being
# replaced, so a leftover is dropped.
pg_replace() {
  local name="$1" source="$2" have
  have="$(pg_exists "$source")" || return 1
  if [ "$have" = yes ]; then
    pg_drop "${name}_replaced" || return 1
    have="$(pg_exists "$name")" || return 1
    { if [ "$have" = yes ]; then printf 'ALTER DATABASE %s RENAME TO %s_replaced;\n' "$name" "$name"; fi
      printf 'ALTER DATABASE %s RENAME TO %s;\n' "$source" "$name"
    } | pg_renames "$name" "$source" || return 1
  else
    log "$source does not exist; $name is left as it is."
  fi
  pg_drop "${name}_replaced"
}

# Starts the db container and waits until it accepts connections over TCP. The image's
# first-start initialisation runs a temporary server on the socket only, so a socket check
# alone could pass before the real server starts.
start_db() {
  local i
  log "Starting the database container."
  docker compose up -d --no-deps db || return 1
  for i in $(seq 1 "$DB_TRIES"); do
    if docker compose exec -T db pg_isready -q -h 127.0.0.1 -U postgres >/dev/null 2>&1 &&
       printf 'SELECT 1;\n' | pg_exec >/dev/null 2>&1; then
      log "The database is ready: $(printf 'SHOW server_version;\n' | pg_exec 2>/dev/null || echo '?')."
      return 0
    fi
    sleep 2
  done
  log "The database did not become ready. Recent logs (without DETAIL, STATEMENT and CONTEXT lines, which can quote record values):"
  docker compose logs --tail 50 db 2>&1 | grep -vE '(DETAIL|STATEMENT|CONTEXT|HINT): ' || true
  return 1
}

# The superuser signs in over the socket inside the container only: the image asks every other
# address for a password, and it has none. Its own statement, so it does not depend on
# postgres.env being usable.
clear_superuser_password() {
  if ! printf 'ALTER ROLE postgres WITH PASSWORD NULL;\n' | pg_exec >/dev/null; then
    log "Could not remove the superuser's network password."
    return 1
  fi
}

# Everything a command needs before it touches PostgreSQL: the credential files, the server,
# no superuser password, and the app's role with the password postgres.env holds now (so an
# edited password takes effect at the next deploy, reset or rollback, whichever comes first).
prepare_db() {
  ensure_postgres_env || return 1
  start_db && clear_superuser_password && ensure_app_role
}

# The app's own role, not a superuser, with its password from postgres.env. Idempotent, run by
# prepare_db. The password goes to psql on standard input (a shell builtin writes it), never on
# a command line.
ensure_app_role() {
  local pw
  pw="$(app_role_password)" || return 1
  # The server would otherwise write a failing statement, password included, to its log
  # (log_min_error_statement), and start_db prints that log into the workflow output.
  if ! printf '%s\n' \
      "SET log_min_error_statement = panic;" \
      "SET log_statement = 'none';" \
      "DO \$\$ BEGIN IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = '$PG_APP_ROLE') THEN CREATE ROLE $PG_APP_ROLE; END IF; END \$\$;" \
      "ALTER ROLE $PG_APP_ROLE WITH LOGIN CREATEDB NOSUPERUSER NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD '$pw';" \
      | pg_exec >/dev/null 2>&1; then
    # psql's error would quote the statement, password included, so it is not shown.
    log "Could not set up the database role $PG_APP_ROLE (the error is not shown, because it would contain the password; run the statements by hand to see it)."
    return 1
  fi
  log "The database role $PG_APP_ROLE is set up."
}

# ── Snapshot and restore ────────────────────────────────────────────────────────────────────

# The copy keeps the original's owner (the app's role). Made by the superuser, it would
# otherwise belong to the superuser, and after a rollback the app could no longer create
# tables: the public schema belongs to whoever owns the database. Database-level grants and
# settings (GRANT CONNECT, ALTER DATABASE ... SET) are not copied by CREATE DATABASE ...
# TEMPLATE; nothing sets any today. Whoever adds one must reapply it after a restore.
# The cluster the snapshot was taken on (PostgreSQL's system identifier, fixed at initdb), so a
# restore never acts on another one: a compose change that points db at another data directory
# would otherwise make every database look "absent" and the restore drop the live ones.
pg_cluster_id() {
  local out
  out="$(printf 'SELECT system_identifier FROM pg_control_system();\n' | pg_exec)" || return 1
  [[ "$out" =~ ^[0-9]+$ ]] || return 1
  printf '%s' "$out"
}

snapshot_postgres() {
  local db have owner cluster record=""
  cluster="$(pg_cluster_id)" || { log "Could not read the PostgreSQL cluster's identifier."; return 1; }
  record="cluster $cluster"$'\n'
  for db in $PG_DATABASES; do
    have="$(pg_exists "$db")" || { log "Could not ask PostgreSQL whether $db exists."; return 1; }
    if [ "$have" = yes ]; then
      owner="$(printf "SELECT pg_get_userbyid(datdba) FROM pg_database WHERE datname = '%s';\n" "$db" | pg_exec)" || return 1
      if ! [[ "$owner" =~ ^[a-z_][a-z0-9_]*$ ]]; then
        log "Unexpected owner of the database $db; not copying it."
        return 1
      fi
      { pg_end_sessions_sql "$db" "${db}_predeploy"
        printf 'DROP DATABASE IF EXISTS %s_predeploy WITH (FORCE);\n' "$db"
        printf 'CREATE DATABASE %s_predeploy TEMPLATE %s OWNER %s;\n' "$db" "$db" "$owner"
      } | pg_exec_logged || { log "Could not copy $db."; return 1; }
      log "Copied the database $db to ${db}_predeploy."
    else
      pg_drop "${db}_predeploy" || return 1
      log "The database $db does not exist yet; recorded as absent."
    fi
    record+="$db $( [ "$have" = yes ] && echo present || echo absent )"$'\n'
  done
  printf '%s' "$record" > predeploy-postgres
}

snapshot_databases() {
  local for_image="$1"
  rm -f predeploy-for predeploy-postgres
  log "Snapshotting the databases before the deploy."
  # SQLite files, if there are any: none is not an error (a host that already runs PostgreSQL).
  in_app_volumes "set -e
    rm -rf /data/db/predeploy
    mkdir -p /data/db/predeploy
    for f in /data/db/*.db /data/db/*.db-wal /data/db/*.db-shm; do
      if [ -e \"\$f\" ]; then cp -p \"\$f\" /data/db/predeploy/; fi
    done
    n=\$(ls /data/db/predeploy | wc -l)
    printf '%s\\n' '$for_image' > /data/db/predeploy/for-image
    echo \"Copied \$n SQLite file(s) to /data/db/predeploy.\"" || return 1
  snapshot_postgres || return 1
  printf '%s\n' "$for_image" > predeploy-for
}

# Only a snapshot on this volume that names <failed image>: a compose change that moved the
# app's /data/db mount would otherwise restore an older deploy's files over the live ones.
restore_sqlite() {
  local failed_image="$1"
  in_app_volumes "set -e
    if [ ! -d /data/db/predeploy ]; then echo 'No SQLite snapshot; the files are left as they are.'; exit 0; fi
    if [ \"\$(cat /data/db/predeploy/for-image 2>/dev/null)\" != '$failed_image' ]; then
      echo 'The SQLite snapshot on this volume was taken for another deploy; the files are left as they are.'; exit 0
    fi
    rm -f /data/db/*.db /data/db/*.db-wal /data/db/*.db-shm
    for f in /data/db/predeploy/*.db*; do
      if [ -e \"\$f\" ]; then cp -p \"\$f\" /data/db/; fi
    done
    echo 'SQLite files restored.'"
}

restore_postgres() {
  local db state
  if [ ! -f predeploy-postgres ]; then
    log "The snapshot has no record of the PostgreSQL databases."
    return 1
  fi
  prepare_db || return 1
  local recorded current
  recorded="$(sed -n 's/^cluster //p' predeploy-postgres)"
  current="$(pg_cluster_id)" || { log "Could not read the PostgreSQL cluster's identifier."; return 1; }
  if [ "$recorded" != "$current" ]; then
    echo "::warning::The PostgreSQL snapshot was taken on another cluster (the deploy's compose file pointed db at another data directory). The cluster db runs now was not used by that deploy, so its databases are left as they are."
    return 0
  fi
  while read -r db state; do
    [ -n "$db" ] || continue
    [ "$db" = cluster ] && continue
    case " $PG_DATABASES " in
      *" $db "*) ;;
      *) log "predeploy-postgres names a database this script does not manage; nothing restored."; return 1 ;;
    esac
    case "$state" in
      present) pg_replace "$db" "${db}_predeploy" || return 1; log "Restored the database $db." ;;
      absent)  pg_drop "$db" || return 1; pg_drop "${db}_replaced" || return 1; log "Dropped the database $db, which did not exist before the deploy." ;;
      *) log "Unreadable line in predeploy-postgres."; return 1 ;;
    esac
  done < predeploy-postgres
}

# Databases a failed deploy created and a rollback to a SQLite image could not drop, one name a line
# after the cluster they are on. Until they are dropped, a PostgreSQL image would start on them and
# keep the failed attempt's accounts, older than auth.db, instead of importing auth.db again
# (LegacyAuthImport copies only into empty databases). The next deploy of a PostgreSQL image drops
# them before it starts (drop_stale_postgres).
STALE_POSTGRES=postgres-stale

note_stale_postgres() {
  local dbs db
  [ -f predeploy-postgres ] || return 0
  dbs="$(awk '$1 != "cluster" && $2 == "absent" { print $1 }' predeploy-postgres)"
  [ -n "$dbs" ] || return 0
  { sed -n '/^cluster /p' predeploy-postgres
    for db in $dbs; do printf '%s\n' "$db"; done
  } > "$STALE_POSTGRES.tmp" && mv "$STALE_POSTGRES.tmp" "$STALE_POSTGRES"
}

# Drops the databases $STALE_POSTGRES names, on the cluster it names only, then removes it.
drop_stale_postgres() {
  local recorded current db
  [ -f "$STALE_POSTGRES" ] || return 0
  recorded="$(sed -n 's/^cluster //p' "$STALE_POSTGRES")"
  current="$(pg_cluster_id)" || { log "Could not read the PostgreSQL cluster's identifier."; return 1; }
  if [ "$recorded" != "$current" ]; then
    log "$STALE_POSTGRES was written on another cluster; the databases of this one are left as they are."
    rm -f "$STALE_POSTGRES"
    return 0
  fi
  while read -r db; do
    case "$db" in '' | 'cluster '*) continue ;; esac
    case " $PG_DATABASES " in
      *" $db "*) ;;
      *) log "$STALE_POSTGRES names a database this script does not manage; nothing dropped."; return 1 ;;
    esac
    pg_drop "$db" || return 1
    pg_drop "${db}_replaced" || return 1
    log "Dropped the database $db, which a deploy rolled back to SQLite had created."
  done < "$STALE_POSTGRES"
  rm -f "$STALE_POSTGRES"
}

# Restores the snapshot taken for <failed image>, for an image of <kind> to start on.
restore_snapshot_for() {
  local failed_image="$1" kind="$2" status=0
  if [ "$(cat predeploy-for 2>/dev/null)" != "$failed_image" ]; then
    log "No finished snapshot was taken for $failed_image; leaving the databases as they are."
    return 0
  fi
  log "Restoring the databases from the snapshot taken before $failed_image."
  case "$kind" in
    sqlite)
      restore_sqlite "$failed_image" || status=1
      # The SQLite image does not need these, so a failure does not fail the rollback. The databases the
      # failed deploy created are noted, and the next deploy of a PostgreSQL image drops them first.
      if ! restore_postgres; then
        note_stale_postgres
        echo "::error::The PostgreSQL databases could not be returned to their state before the deploy. The SQLite app does not use them. The next deploy of a PostgreSQL image drops the ones the failed deploy created ($STALE_POSTGRES) before it starts, so that the account import runs again; a database that existed before is left as the failed deploy left it."
      fi ;;
    postgres)
      restore_postgres || status=1 ;;
    *)
      restore_sqlite "$failed_image" || status=1
      restore_postgres || status=1 ;;
  esac
  return "$status"
}

# ── Caddy ───────────────────────────────────────────────────────────────────────────────────

# The workflow copies the Caddyfile next to this script, but `docker compose up -d`
# leaves a running Caddy container alone when only its mounted Caddyfile changed, so a proxy
# change (HSTS, issue #133) would wait for the next host restart. These functions apply it,
# and keep two copies so that neither a bad Caddyfile nor a rollback leaves the wrong one:
#   Caddyfile.applied   the Caddyfile Caddy last loaded successfully
#   Caddyfile.rollback  the one before it, kept only when the current deploy changed it
# A Caddyfile Caddy rejects never fails a deploy or rolls back a healthy app: Caddy keeps its
# running config, the last working file is put back on disk (so a restart can't load the bad
# one), and the run shows a warning. One that Caddy accepts but that breaks the site fails the
# visitor check; the rollback then puts the previous Caddyfile back along with the app.

caddy_container() { docker compose ps -q caddy 2>/dev/null || true; }

# Makes the running Caddy use ./Caddyfile. Returns 0 when Caddy serves it.
apply_caddyfile() {
  local id
  id="$(caddy_container)"
  # Normal case: Caddy is running and sees this file, so a reload applies it. `caddy reload`
  # validates first and keeps the running config if the new one fails.
  if [ -n "$id" ] && [ "$(docker inspect --format '{{.State.Running}}' "$id" 2>/dev/null)" = true ] &&
     docker compose exec -T caddy cat /etc/caddy/Caddyfile 2>/dev/null | cmp -s - Caddyfile; then
    docker compose exec -T caddy caddy reload --config /etc/caddy/Caddyfile --adapter caddyfile
    return
  fi
  # Caddy is not running, or still sees an old file: the Caddyfile is a single-file bind
  # mount, and a copy that replaced the file rather than writing over it is not seen. Validate
  # in a one-off container and recreate Caddy only if that passes.
  log "Caddy is not running or does not see the current Caddyfile; validating it."
  docker compose run --rm --no-deps -T caddy \
    caddy validate --config /etc/caddy/Caddyfile --adapter caddyfile || return 1
  if docker compose up -d --no-deps --force-recreate caddy; then
    return 0
  fi
  docker compose up -d --no-deps caddy || true
  return 1
}

# After a healthy deploy: apply the Caddyfile the workflow copied, if it changed.
reload_caddy() {
  if [ -z "$(caddy_container)" ]; then
    log "Caddy is not running; it starts with the current Caddyfile."
    return 0
  fi
  if [ -f Caddyfile.applied ] && cmp -s Caddyfile.applied Caddyfile; then
    log "The Caddyfile has not changed."
    return 0
  fi
  if apply_caddyfile; then
    if [ -f Caddyfile.applied ]; then cp Caddyfile.applied Caddyfile.rollback; fi
    cp Caddyfile Caddyfile.applied
    log "Caddy now uses the new Caddyfile."
    return 0
  fi
  if [ -f Caddyfile.applied ]; then
    cat Caddyfile.applied > Caddyfile   # written over, not replaced: see the bind mount above
    echo "::warning::Caddy did not take the new Caddyfile; the last working one is back on disk. A running Caddy keeps its previous config."
  else
    echo "::warning::Caddy did not take the new Caddyfile, and there is no earlier working copy to put back. Fix it before Caddy next restarts."
  fi
  docker compose up -d --no-deps caddy || true
  return 0
}

# On rollback: put back the Caddyfile from before the deploy (or the last one Caddy accepted,
# when the deploy never applied its own) and apply it.
restore_caddyfile() {
  local target=Caddyfile.rollback
  [ -f "$target" ] || target=Caddyfile.applied
  [ -f "$target" ] || return 0
  if cmp -s "$target" Caddyfile; then
    rm -f Caddyfile.rollback
    return 0
  fi
  log "Putting back the Caddyfile from before the deploy."
  cat "$target" > Caddyfile
  if [ -z "$(caddy_container)" ] || apply_caddyfile; then
    cp Caddyfile Caddyfile.applied
    rm -f Caddyfile.rollback
  else
    echo "::warning::Caddy did not take the earlier Caddyfile; check the proxy."
  fi
  return 0
}

# The compose file, kept the way the Caddyfile is (see above), because it configures the db
# container the app's records live in from the cutover:
#   docker-compose.applied.yml   the compose file of the last deploy or rollback that came up
#   docker-compose.rollback.yml  the one before it, kept only when the current deploy changed it
# A deploy whose database does not come up, and a rollback, put the earlier file back and
# recreate db with it, so a change to the db service (or a new image under its tag) that
# breaks the database is undone with the app.
note_compose_file() {
  rm -f docker-compose.rollback.yml
  if [ -f docker-compose.applied.yml ] && ! cmp -s docker-compose.applied.yml docker-compose.yml; then
    cp docker-compose.applied.yml docker-compose.rollback.yml
  fi
}

compose_file_came_up() {
  cp docker-compose.yml docker-compose.applied.yml
  cp .env .env.applied
}

# Puts the compose file from before this deploy back. 0 when it did (so db must be recreated).
restore_compose_file() {
  [ -f docker-compose.rollback.yml ] || return 1
  log "Putting back the compose file from before the deploy."
  cat docker-compose.rollback.yml > docker-compose.yml
  rm -f docker-compose.rollback.yml
}

# Keeps the current and previous app images and removes older ones, so the disk does not
# fill with one image per deploy. Images still in use are skipped by docker.
prune_images() {
  local repo keep_a="$1" keep_b="$2" ref
  repo="${keep_a%:*}"
  docker image ls "$repo" --format '{{.Repository}}:{{.Tag}}' | while read -r ref; do
    [ "$ref" = "$keep_a" ] || [ "$ref" = "$keep_b" ] || docker image rm "$ref" >/dev/null 2>&1 || true
  done
  docker image prune -f >/dev/null
}

# ── Commands ────────────────────────────────────────────────────────────────────────────────

do_rollback() {
  local failed_image target kind
  failed_image="$(env_image)"
  target="$(cat previous-image 2>/dev/null || true)"
  if [ -n "$target" ] && [ "$target" = "$failed_image" ] && [ -z "$(running_image)" ]; then
    # .env already names the target but no app runs: a rollback stopped after it restored the
    # data and changed .env (the host went down). Finish it.
    kind="$(image_kind "$target")"
    log "A rollback to $target stopped before the app started; starting it."
    finish_rollback "$target" "$kind"
    return
  fi
  if [ -z "$target" ] || [ "$target" = "$failed_image" ]; then
    log "No earlier image to roll back to; leaving $failed_image in place."
    return 1
  fi
  kind="$(image_kind "$target")"

  log "Rolling back from $failed_image to $target (storage: $kind)."
  docker compose stop app || true
  # The compose file first, so db (recreated by the restore below) runs as before the deploy.
  restore_compose_file || true
  # The one-off container that copies the SQLite files runs the target image, which is known
  # to start, not the failed one named in .env (the shell's APP_IMAGE wins over .env).
  if ! APP_IMAGE="$target" restore_snapshot_for "$failed_image" "$kind"; then
    echo "::warning::The databases could not all be restored from the snapshot; starting $target anyway."
  fi
  # Only now: a rollback stopped before this point (the host went down) can be run again,
  # because .env still names the failed image and previous-image the target. Each restore
  # step can be repeated.
  set_env_image "$target"
  finish_rollback "$target" "$kind"
}

finish_rollback() {
  local target="$1" kind="$2"
  # start_app never starts db, and the restore above starts it only when it had a snapshot.
  if [ "$kind" != sqlite ] && ! prepare_db; then
    echo "::warning::The database container is not ready; starting $target anyway."
  fi
  start_app || true
  restore_caddyfile

  # The earlier image may predate /health, so wait for the sign-in page instead.
  if wait_until_up /account/login; then
    printf '%s\n' "$target" > current-image
    compose_file_came_up
    log "Rolled back to $target."
    return 0
  fi
  log "The earlier image did not come up either. Recent logs:"
  docker compose logs --tail 100 app || true
  return 1
}

# A deploy that stops before it starts the new app: .env, the compose file and the Caddyfile go
# back to what the running app was started with (the workflow wrote the new ones in place), so a
# later reset or rollback never acts on files that were never started. The rollback copies of
# the last deploy that came up are left as they are; a failed snapshot leaves no snapshot.
abandon_deploy() {
  local prev="$1"
  if [ -f .env.applied ]; then cat .env.applied > .env; fi
  if [ -n "$prev" ]; then set_env_image "$prev"; fi
  if [ -f docker-compose.applied.yml ] && ! cmp -s docker-compose.applied.yml docker-compose.yml; then
    log "Putting back the compose file of the last deploy that came up."
    cat docker-compose.applied.yml > docker-compose.yml
  fi
  if [ -f Caddyfile.applied ] && ! cmp -s Caddyfile.applied Caddyfile; then
    cat Caddyfile.applied > Caddyfile   # written over, not replaced: see the bind mount above
  fi
}

do_deploy() {
  local new_image prev revision
  new_image="$(env_image)"
  [ -n "$new_image" ] || { log "APP_IMAGE is not set in .env."; exit 1; }
  revision="${new_image##*:}"

  prev="$(running_image)"

  if ! check_postgres_env; then
    abandon_deploy "$prev"
    exit 1
  fi

  log "Pulling $new_image."
  if ! docker compose pull; then
    # .env must keep naming the image that runs: a later reset or rollback acts on it.
    abandon_deploy "$prev"
    log "The pull failed, so the deploy stops here; nothing was changed${prev:+ and $prev keeps running}."
    exit 1
  fi
  log "$new_image keeps its records in: $(image_kind "$new_image")."

  # The database comes up before the app is stopped: if it cannot, the running app is left
  # alone. Needed whatever the new image uses, because the snapshot asks it what exists.
  if ! prepare_db; then
    log "The database is not ready, so the deploy stops here."
    # This deploy's compose file may have recreated db; put the earlier one back and bring db
    # and the running app back with it (from the cutover the app's records are in db).
    abandon_deploy "$prev"
    prepare_db || echo "::warning::The database did not come back with the earlier compose file either."
    [ -z "$prev" ] || start_app || true
    report_memory
    exit 1
  fi

  # Databases a cutover created and its rollback to SQLite could not drop (restore_snapshot_for): dropped
  # before a PostgreSQL image starts, never while one runs on them.
  if [ -f "$STALE_POSTGRES" ] && [ "$(image_kind "$new_image")" = postgres ]; then
    if [ "$(running_kind)" = postgres ] || ! drop_stale_postgres; then
      echo "::error::$STALE_POSTGRES names PostgreSQL databases a rolled-back deploy created, and they could not be dropped (or a PostgreSQL image is running on them). Starting a PostgreSQL image on them would keep that deploy's accounts instead of importing auth.db, so the deploy stops here; nothing was changed${prev:+ and $prev keeps running}. See the runbook's \"Roll back\"."
      abandon_deploy "$prev"
      exit 1
    fi
  fi

  if [ -n "$prev" ]; then
    docker compose stop app
    if ! snapshot_databases "$new_image"; then
      log "The snapshot failed, so the deploy stops here. Restarting $prev."
      abandon_deploy "$prev"
      prepare_db || echo "::warning::The database did not come back with the earlier compose file."
      start_app || true
      exit 1
    fi
  fi

  # From here on the deploy goes through, or rolls back. Written only now, so a deploy that
  # stopped earlier (above) leaves the rollback target and the rollback copies of the last deploy
  # that came up; copies from an earlier deploy must not be restored by this one's rollback.
  # Re-running a deploy of the same image keeps the real rollback target.
  if [ -n "$prev" ] && [ "$prev" != "$new_image" ]; then
    printf '%s\n' "$prev" > previous-image
  fi
  rm -f Caddyfile.rollback
  note_compose_file

  # Guarded: under set -e a failed `up` would exit with the app stopped and no rollback. A
  # failure here fails the health wait below, which rolls back.
  start_app || log "Starting $new_image failed."

  if wait_until_up "/health" "$revision"; then
    printf '%s\n' "$new_image" > current-image
    compose_file_came_up
    # The cutover's account import is recorded only in this container's log, which the next deploy replaces.
    if [ -n "$prev" ] && [ "$(image_kind "$prev")" = sqlite ] && [ "$(image_kind "$new_image")" = postgres ]; then
      local import_lines
      import_lines="$(docker compose logs --no-log-prefix app 2>/dev/null \
        | grep -E 'Importing the accounts|Copied [0-9]+ row|accounts import is committed|SQLite accounts|SQLite file' || true)"
      log "The account import at this cutover, from the app's log:"
      printf '%s\n' "${import_lines:-(no lines about the import)}"
      # The deploy is healthy either way, so nothing else would say that the accounts were not brought over: the
      # app starts without them, the seeder makes its own, and the visitor check signs in as a new visitor. Not a
      # failure by itself, because a return to PostgreSQL after a SQLite image finds its accounts already there.
      case "$import_lines" in
        *"accounts import is committed"*) ;;
        *) echo "::warning::This deploy went from a SQLite image to a PostgreSQL one, and the app's log has no \"The accounts import is committed\" line. If the PostgreSQL databases were new (the cutover), the accounts in auth.db were NOT copied and the seeder's stand in for them: roll back now (bash deploy.sh rollback; the runbook's \"Roll back\"), which returns to the SQLite image and its accounts. If the databases already held accounts, nothing is wrong." ;;
      esac
    fi
    prune_images "$new_image" "$(cat previous-image 2>/dev/null || echo none)"
    reload_caddy
    docker compose ps
    report_memory
    return 0
  fi

  log "The new version did not report healthy. Recent logs:"
  docker compose logs --tail 100 app || true
  do_rollback || true
  report_memory
  exit 1
}

# Sets the data of the running image aside: app.db or the database authority_app, and the
# uploaded mugshots. The accounts (auth.db, authority_auth) are not touched.
# The earlier set-aside is cleared first, then a marker is written on the volume, and only then is
# anything moved: an undo of a set-aside that stopped part way moves back only what has the
# marker beside it, never the previous night's copies.
set_aside() {
  local kind="$1" sqlite_clear="" sqlite_move="" have
  if [ "$kind" = sqlite ]; then
    sqlite_clear="rm -rf /data/db/prereset
    mkdir -p /data/db/prereset"
    sqlite_move="for f in /data/db/app.db /data/db/app.db-wal /data/db/app.db-shm; do
      if [ -e \"\$f\" ]; then mv \"\$f\" /data/db/prereset/; fi
    done"
  fi
  in_app_volumes "set -e
    $sqlite_clear
    rm -rf /data/uploads/prereset
    mkdir -p /data/uploads/prereset
    : > /data/uploads/prereset/.started
    $sqlite_move
    if [ -d /data/uploads/mugshots ]; then mv /data/uploads/mugshots /data/uploads/prereset/mugshots; fi
    mkdir -p /data/uploads/mugshots" || return 1
  if [ "$kind" = postgres ]; then
    pg_drop "${PG_APP_DB}_prereset" || return 1
    have="$(pg_exists "$PG_APP_DB")" || return 1
    if [ "$have" = yes ]; then
      pg_rename "$PG_APP_DB" "${PG_APP_DB}_prereset" || return 1
    fi
  fi
}

# Puts the data a reset set aside back, then always starts the app again, so a failure here
# never leaves the demo down. Works after a set-aside that stopped part way: only what has a
# set-aside copy is moved back, and what is in place is replaced only when the set-aside
# finished (it is then the reseeded data, not an original that never moved).
undo_reset() {
  local kind="$1" complete="$2" status=0 sqlite_part="" have_app have_aside
  log "Putting the data from before the reset back."
  docker compose stop app || true
  if [ "$kind" = sqlite ]; then
    sqlite_part="if [ $complete = 1 ]; then
      rm -f /data/db/app.db /data/db/app.db-wal /data/db/app.db-shm
    fi
    for f in app.db app.db-wal app.db-shm; do
      if [ -e /data/db/prereset/\$f ]; then mv -f /data/db/prereset/\$f /data/db/\$f; fi
    done"
  fi
  if ! in_app_volumes "set -e
    if [ ! -e /data/uploads/prereset/.started ]; then
      echo 'No set-aside of this reset on the volume; the files are left as they are.'; exit 0
    fi
    $sqlite_part
    if [ -d /data/uploads/prereset/mugshots ]; then
      rm -rf /data/uploads/mugshots
      mv /data/uploads/prereset/mugshots /data/uploads/mugshots
    fi
    rm -f /data/uploads/prereset/.started"; then
    status=1
  fi
  if [ "$kind" = postgres ]; then
    if [ "$complete" = 1 ]; then
      pg_replace "$PG_APP_DB" "${PG_APP_DB}_prereset" || status=1
    elif have_app="$(pg_exists "$PG_APP_DB")" && have_aside="$(pg_exists "${PG_APP_DB}_prereset")"; then
      if [ "$have_app" = no ] && [ "$have_aside" = yes ]; then
        pg_rename "${PG_APP_DB}_prereset" "$PG_APP_DB" || status=1
      fi
    else
      status=1
    fi
  fi
  if [ "$status" = 0 ]; then
    rm -f prereset-complete
  else
    log "Putting the data back failed; the set-aside data is still in /data/db/prereset, /data/uploads/prereset or the database ${PG_APP_DB}_prereset."
    date -u +%FT%TZ > reset-undo-failed || true
  fi
  start_app || status=1
  wait_until_up /health || status=1
  return "$status"
}

# The workflow's undo after a reset whose visitor check failed. Acts only on a finished
# set-aside taken for the image the app container runs, so it never puts back data from
# before a later deploy.
do_undo_reset() {
  local image marker_image marker_kind
  # The app may have stopped since the reset; the reset set .env to the image it started.
  image="$(running_image)"
  [ -n "$image" ] || image="$(env_image)"
  if [ ! -s prereset-complete ]; then
    log "No finished reset to undo."
    exit 1
  fi
  marker_image="$(sed -n 1p prereset-complete)"
  marker_kind="$(sed -n 2p prereset-complete)"
  if [ -z "$image" ] || [ "$marker_image" != "$image" ]; then
    log "The last reset was taken for $marker_image, not the app's ${image:-(none)}; not undoing it."
    exit 1
  fi
  case "$marker_kind" in sqlite | postgres) ;; *) log "Unreadable prereset-complete."; exit 1 ;; esac
  [ "$(env_image)" = "$image" ] || set_env_image "$image"
  if [ "$marker_kind" = postgres ] && ! prepare_db; then
    log "The database is not ready; nothing was changed."
    exit 1
  fi
  undo_reset "$marker_kind" 1 || exit 1
  log "Undid the reset."
}

# True when the running app's configuration turns the demo off, or when that cannot be
# read. Reads the environment of the running container, so every source compose merges
# counts (env_file, environment, override files), in either spelling of the key. Generous
# on purpose: a false positive only skips a reset, a false negative wipes a non-demo database.
demo_turned_off() {
  local id env
  id="$(docker compose ps -q app 2>/dev/null || true)"
  if [ -z "$id" ] || ! env="$(docker inspect --format '{{range .Config.Env}}{{println .}}{{end}}' "$id" 2>/dev/null)"; then
    log "Could not read the running app's environment; not resetting."
    return 0
  fi
  if grep -qiE '^Demo(__|:)Enabled=["'"'"']?(false|0|no|off)' <<<"$env"; then
    log "The demo is turned off in the app's environment (Demo:Enabled); not resetting."
    return 0
  fi
  return 1
}

do_reset() {
  local image kind
  # The image the app container runs, not .env: after a failed pull .env could name an image
  # that never started.
  image="$(running_image)"
  [ -n "$image" ] || { log "No app container; nothing has been deployed here."; exit 1; }
  kind="$(running_kind)"
  if [ "$kind" = unknown ]; then
    log "Cannot tell whether $image uses SQLite or PostgreSQL; not resetting."
    exit 1
  fi
  # The reset discards every record, which is only right for the public demo.
  if demo_turned_off; then
    exit 1
  fi
  if ! probe /health >/dev/null; then
    log "The app is not healthy before the reset; not resetting, so there is a working state to return to."
    exit 1
  fi
  if [ -e reset-undo-failed ]; then
    log "An earlier undo could not put the data back (reset-undo-failed); not resetting, which would delete the set-aside copy. Recover it by hand, then remove reset-undo-failed."
    exit 1
  fi
  if [ "$kind" = postgres ] && ! prepare_db; then
    log "The database is not ready; not resetting."
    exit 1
  fi

  log "Resetting the demo data (image $image, storage: $kind)."
  [ "$(env_image)" = "$image" ] || { log "Setting .env back to $image, the image that runs."; set_env_image "$image"; }
  docker compose stop app
  rm -f prereset-complete
  if ! set_aside "$kind"; then
    log "Could not set the data aside."
    undo_reset "$kind" 0 || true
    exit 1
  fi
  if ! printf '%s\n%s\n' "$image" "$kind" > prereset-complete; then
    log "Could not record the finished set-aside."
    undo_reset "$kind" 1 || true
    exit 1
  fi

  # Guarded: under set -e a failed `up` would exit with the data set aside and the app down.
  if start_app && wait_until_up /health; then
    log "Demo data reset to the seeded set."
    return 0
  fi

  log "The app did not come back healthy after the reset. Recent logs:"
  docker compose logs --tail 100 app || true
  undo_reset "$kind" 1 || true
  exit 1
}

case "${1:-}" in
  deploy)   do_deploy ;;
  rollback) check_postgres_env || exit 1; do_rollback ;;
  reset)    check_postgres_env || exit 1; do_reset ;;
  undo-reset) check_postgres_env || exit 1; do_undo_reset ;;
  *) echo "usage: $0 deploy|rollback|reset|undo-reset" >&2; exit 2 ;;
esac
