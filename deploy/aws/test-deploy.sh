#!/usr/bin/env bash
# Tests deploy/aws/deploy.sh against a throwaway compose project on this machine, with stand-in
# app images (deploy/aws/test/stub-app) that keep their records in SQLite files or in the
# PostgreSQL databases, as the real images do. Roadmap 1.6D, Documents/specs/1.6D-postgresql.md,
# section 8: the move to PostgreSQL cannot be rehearsed on the host, so it is rehearsed here.
#
#   bash deploy/aws/test-deploy.sh
#
# Needs Docker with the compose plugin, python3 with PyYAML, flock, and network access to pull
# PostgreSQL, Caddy, BusyBox and the registry image. Run in CI by
# .github/workflows/deploy-script.yml. Leaves nothing behind (see cleanup).
#
# The deploy, rollback, reset and undo are run with the command strings the two workflows
# send, read from .github/workflows/deploy.yml and demo-reset.yml, with ssh and scp replaced
# by local stand-ins, so a quoting mistake in a workflow fails here too.
#
# The real compose file is used, with an override that only swaps where the db and Caddy
# images come from (whichever registry answers) and drops Caddy's published ports.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/../.." && pwd)"

work="$(mktemp -d)"
host="$work/host"        # stands in for /opt/authority-records
src="$work/src"          # stands in for the workflow's checkout
mkdir -p "$host" "$src/deploy/aws" "$work/bin"
log_file="$work/test.log"

project="ardeploytest$$"
export COMPOSE_PROJECT_NAME="$project"
export COMPOSE_FILE="docker-compose.yml:docker-compose.test.yml"
registry_port="${TEST_REGISTRY_PORT:-5099}"
app_repo="localhost:$registry_port/authority-stub"

# Quick waits for the stand-in, which starts in a second.
export HEALTH_TRIES=40 HEALTH_INTERVAL=1 DB_TRIES=60 LOCK_WAIT=60

passed=0
say()  { printf '\n== %s\n' "$*"; }
pass() { passed=$((passed + 1)); printf '   ok   %s\n' "$*"; }
fail() {
  printf '   FAIL %s\n' "$*"
  printf '\nThe test failed. The last workflow output:\n'
  tail -n 60 "$log_file" 2>/dev/null || true
  printf '\nRecent app and db logs:\n'
  dc logs --tail 20 app db 2>/dev/null || true
  exit 1
}
check() { if [ "$1" = "$2" ]; then pass "$3"; else fail "$3: expected [$2], got [$1]"; fi; }
check_has() { if grep -qF -- "$2" <<<"$1"; then pass "$3"; else fail "$3: [$2] not in [$1]"; fi; }
check_lacks() { if ! grep -qF -- "$2" <<<"$1"; then pass "$3"; else fail "$3: [$2] found in [$1]"; fi; }

dc() { (cd "$host" && docker compose "$@"); }

cleanup() {
  local status=$?
  (cd "$host" 2>/dev/null && docker compose down -v --remove-orphans >/dev/null 2>&1) || true
  docker rm -f "$project-registry" >/dev/null 2>&1 || true
  docker image ls "$app_repo" --format '{{.Repository}}:{{.Tag}}' 2>/dev/null | xargs -r docker image rm -f >/dev/null 2>&1 || true
  rm -rf "$work"
  exit "$status"
}
trap cleanup EXIT

# ── Images ──────────────────────────────────────────────────────────────────────────────────

compose_image() {
  python3 -c 'import sys, yaml; print(yaml.safe_load(open(sys.argv[1]))["services"][sys.argv[2]]["image"])' \
    "$repo/deploy/aws/docker-compose.yml" "$1"
}

# The image the compose file names if its registry answers, else the same official image from
# Google's mirror of Docker Hub. ECR Public refuses anonymous pulls from shared addresses at
# times ("Data limit exceeded"); the host pulls from its own.
pick_image() {
  local want="$1" mirror="$2"
  if timeout 300 docker pull -q "$want" >/dev/null 2>&1; then echo "$want"; return; fi
  timeout 300 docker pull -q "$mirror" >/dev/null || { echo "Could not pull $want or $mirror" >&2; return 1; }
  echo "$mirror"
}

say "Images"
db_image="$(compose_image db)"
pg_image="$(pick_image "$db_image" "mirror.gcr.io/library/${db_image##*/library/}")"
caddy_image="$(pick_image "$(compose_image caddy)" "mirror.gcr.io/library/caddy:2.10-alpine")"
busybox_image="$(pick_image "${TEST_BUSYBOX_IMAGE:-mirror.gcr.io/library/busybox:1.37-musl}" "docker.io/library/busybox:1.37-musl")"
registry_image="$(pick_image "${TEST_REGISTRY_IMAGE:-mirror.gcr.io/library/registry:2}" "docker.io/library/registry:2")"
echo "   db $pg_image, caddy $caddy_image"
export TEST_DB_IMAGE="$pg_image" TEST_CADDY_IMAGE="$caddy_image"

docker run -d --name "$project-registry" -p "127.0.0.1:$registry_port:5000" "$registry_image" >/dev/null
for i in $(seq 1 30); do
  if (exec 3<>"/dev/tcp/127.0.0.1/$registry_port") 2>/dev/null; then break; fi
  sleep 1
done

# stub <revision> <Sqlite|Postgres> [fail]: builds and pushes a stand-in app image.
stub() {
  docker build -q -t "$app_repo:$1" \
    --build-arg BASE="$pg_image" --build-arg BUSYBOX="$busybox_image" \
    --build-arg PROVIDER="$2" --build-arg REVISION="$1" --build-arg FAIL="${3:-}" \
    "$here/test/stub-app" >/dev/null
  docker push -q "$app_repo:$1" >/dev/null
}
stub s1 Sqlite
stub s2 Sqlite
stub s3bad Sqlite fail
stub p1 Postgres
stub p2 Postgres
stub p3bad Postgres fail
stub p4fresh Postgres fresh   # fails only when it has to create authority_app (after a reset)
stub s4fresh Sqlite fresh     # the same for app.db
pass "stand-in images built"

# ── The host and the workflow steps ─────────────────────────────────────────────────────────

cp "$repo/deploy/aws/docker-compose.yml" "$repo/deploy/aws/Caddyfile" "$repo/deploy/aws/deploy.sh" \
   "$repo/deploy/aws/run-detached.sh" "$src/deploy/aws/"
cat > "$host/docker-compose.test.yml" <<'YAML'
# Test only: where the db and Caddy images come from, and no published ports.
services:
  db:
    image: ${TEST_DB_IMAGE}
  caddy:
    image: ${TEST_CADDY_IMAGE}
    ports: !reset []
YAML

# ssh and scp stand-ins: the "host" is this machine, the target is ignored.
cat > "$work/bin/ssh" <<'SH'
#!/bin/bash
shift
exec bash -c "$1"
SH
cat > "$work/bin/scp" <<'SH'
#!/bin/bash
dest="${!#}"
dest="${dest#*:}"
cp "${@:1:$#-1}" "$dest"
SH
# docker login and logout against GHCR are the only commands not run for real.
real_docker="$(command -v docker)"
cat > "$work/bin/docker" <<SH
#!/bin/bash
case "\${1:-}" in
  login) cat >/dev/null; exit 0 ;;
  logout) exit 0 ;;
esac
exec "$real_docker" "\$@"
SH
chmod +x "$work/bin/"*

# The run: text of a workflow step, by its name.
step_script() {
  python3 - "$repo/.github/workflows/$1" "$2" "$3" <<'PY'
import sys, yaml
wf = yaml.safe_load(open(sys.argv[1]))
steps = [s for s in wf["jobs"][sys.argv[2]]["steps"] if s.get("name") == sys.argv[3]]
if len(steps) != 1:
    sys.exit(f"{sys.argv[1]}: no single step named {sys.argv[3]!r} in job {sys.argv[2]}")
print(steps[0]["run"])
PY
}

# run_step <workflow> <job> <step name> [VAR=value ...]: runs the step as GitHub's runner would.
run_step() {
  local file="$1" job="$2" name="$3" script
  shift 3
  script="$(step_script "$file" "$job" "$name")"
  if grep -q '\${{' <<<"$script"; then
    fail "$file, step '$name': uses an expression the test cannot evaluate"
  fi
  (cd "$src" && env PATH="$work/bin:$PATH" DEPLOY_DIR="$host" SSH_TARGET=ubuntu@test-host \
     GHCR_USER=test GHCR_TOKEN=test-token SITE_ADDRESS=:80 ACME_EMAIL=deploy-test@example.invalid "$@" \
     bash --noprofile --norc -eo pipefail -c "$script") >>"$log_file" 2>&1
}

# deploy <revision> [VAR=value ...]: the workflow's upload and deploy steps.
deploy() {
  local rev="$1"
  shift
  run_step deploy.yml deploy "Upload compose stack" APP_IMAGE="$app_repo:$rev" "$@" &&
  run_step deploy.yml deploy "Deploy" "$@"
}
workflow_rollback()   { run_step deploy.yml deploy "Roll back (the visitor check failed)"; }
workflow_reset()      { run_step demo-reset.yml reset "Reset"; }
workflow_undo_reset() { run_step demo-reset.yml reset "Undo the reset (the visitor check failed)"; }

# ── What the test looks at ──────────────────────────────────────────────────────────────────

revision() { dc exec -T caddy wget -q -T 5 -O - http://app:8080/health 2>/dev/null | sed -n 's/.*"revision":"\([^"]*\)".*/\1/p'; }
env_image() { sed -n 's/^APP_IMAGE=//p' "$host/.env" | tail -n 1; }
app_db() { docker run --rm -v "${project}_app-db:/data/db" "$busybox_image" sh -c 'cat /data/db/app.db 2>/dev/null' | tr '\n' '|'; }
volume_sh() { docker run --rm -v "${project}_app-db:/data/db" -v "${project}_app-uploads:/data/uploads" "$busybox_image" sh -c "$1"; }
psql_su() { dc exec -T db psql -X -At -U postgres -d "${2:-postgres}" -c "$1"; }
databases() { psql_su "SELECT coalesce(string_agg(datname, ' ' ORDER BY datname), '') FROM pg_database WHERE datname LIKE 'authority%'"; }
# The same without the deploy snapshot's <name>_predeploy copies, which a successful deploy keeps
# for the workflow's rollback; for the checks that a reset or undo left nothing of its own.
reset_leftovers() { psql_su "SELECT coalesce(string_agg(datname, ' ' ORDER BY datname), '') FROM pg_database WHERE datname LIKE 'authority%' AND datname NOT LIKE '%\\_predeploy'"; }
notes() { psql_su "SELECT string_agg(text, '|' ORDER BY ctid) FROM note" "$1"; }
owner() { psql_su "SELECT pg_get_userbyid(datdba) FROM pg_database WHERE datname = '$1'"; }
stub_tables() { psql_su "SELECT coalesce(string_agg(tablename, ' ' ORDER BY tablename), '') FROM pg_tables WHERE tablename LIKE 'schema_%'" "$1"; }

# ── 0. The upgrade from the script before this one ──────────────────────────────────────────

say "0. The first deploy of this script over a host the previous one set up"
mkdir -p "$work/new"
cp "$src/deploy/aws/deploy.sh" "$src/deploy/aws/docker-compose.yml" "$work/new/"
cp "$here/test/upgrade-from/deploy.sh" "$here/test/upgrade-from/docker-compose.yml" "$src/deploy/aws/"
cat > "$host/docker-compose.test-v0.yml" <<'YAML'
services:
  caddy:
    image: ${TEST_CADDY_IMAGE}
    ports: !reset []
YAML
export COMPOSE_FILE="docker-compose.yml:docker-compose.test-v0.yml"
deploy s1 || fail "deploy with the old script"
workflow_reset || fail "reset with the old script"
check "$(revision)" s1 "the old script runs s1"
cp "$work/new/deploy.sh" "$work/new/docker-compose.yml" "$src/deploy/aws/"
export COMPOSE_FILE="docker-compose.yml:docker-compose.test.yml"
deploy s2 || fail "the first deploy of this script"
check "$(revision)" s2 "s2 answers"
check "$(docker inspect -f '{{range $k, $v := .NetworkSettings.Networks}}{{$k}} {{end}}' "$(dc ps -q app)" | tr ' ' '\n' | grep -c _data)" 1 "the app is on the data network"
check "$(cat "$host/predeploy-for")" "$app_repo:s2" "the snapshot was taken"
check "$(databases)" "" "no PostgreSQL database"
if workflow_undo_reset; then fail "an undo-reset acted on the old script's reset"; fi
pass "an undo-reset leaves the old script's reset alone"
workflow_rollback || fail "rollback to the image the old script started"
check "$(revision)" s1 "back on s1"
# A clean host for the scenarios below.
dc down -v --remove-orphans >/dev/null 2>&1
find "$host" -mindepth 1 -maxdepth 1 ! -name docker-compose.test.yml -exec rm -rf {} +

# ── 1. First deploy on an empty host ────────────────────────────────────────────────────────

say "1. First deploy, no databases anywhere (SQLite image)"
deploy s1 || fail "first deploy"
check "$(revision)" s1 "the app answers"
check "$(app_db)" "seeded by s1|" "the SQLite image created its files"
check "$(databases)" "" "no PostgreSQL database"
check "$(stat -c %a "$host/postgres.env") $(stat -c %a "$host/postgres-init.env")" "600 600" "credential files are mode 600"
check "$(psql_su "SELECT rolsuper::text || rolcreatedb::text || rolcanlogin::text || rolcreaterole::text FROM pg_roles WHERE rolname = 'authority'")" "falsetruetruefalse" "role authority: not a superuser, may create databases and sign in"
check "$(psql_su "SELECT rolpassword IS NULL FROM pg_authid WHERE rolname = 'postgres'")" t "the superuser has no password"
init_pw="$(sed -n 's/^POSTGRES_PASSWORD=//p' "$host/postgres-init.env")"
app_pw="$(sed -n "s/^ConnectionStrings__PostgresAppConnection=.*Password=\([^;']*\).*/\1/p" "$host/postgres.env")"
[ ${#init_pw} = 32 ] && [ ${#app_pw} = 32 ] && [ "$init_pw" != "$app_pw" ] || fail "two different 32-character passwords"
pass "two different 32-character passwords"
network_login() { docker run --rm --network "${project}_data" -e PGPASSWORD="$3" "$pg_image" psql -X -At -h db -U "$1" -d "$2" -c 'SELECT current_user' 2>/dev/null || true; }
check "$(network_login postgres postgres "$init_pw")" "" "the superuser cannot sign in over the network, even with the init password"
check "$(network_login authority postgres "$app_pw")" authority "the app's role signs in over the network"
check_has "$(dc exec -T caddy nslookup db 2>&1 || true)" "can't find db" "Caddy cannot even resolve the database's name"
check "$(docker network inspect -f '{{.Internal}}' "${project}_data")" true "the data network is internal"
[ ! -e "$host/predeploy-for" ] || fail "no snapshot on a first deploy"
pass "no snapshot on a first deploy"

# ── 2. A deploy with a snapshot, a failed deploy, a failed pull ─────────────────────────────

say "2. Deploy, with a snapshot of both kinds"
deploy s2 || fail "deploy s2"
check "$(revision)" s2 "s2 answers"
check "$(cat "$host/previous-image")" "$app_repo:s1" "rollback target"
check "$(cat "$host/predeploy-for")" "$app_repo:s2" "snapshot taken for s2"
check "$(grep -v "^cluster " "$host/predeploy-postgres" | tr '\n' '|')" "authority_app absent|authority_auth absent|" "both databases recorded as absent"
before="$(app_db)"

say "2a. A snapshot that fails stops the deploy and starts the running app again"
# A directory in the old snapshot the app's user cannot empty, so the snapshot's first step fails.
volume_sh 'mkdir -p /data/db/predeploy/locked && touch /data/db/predeploy/locked/f && chmod 555 /data/db/predeploy/locked'
if deploy s1; then fail "deployed although the snapshot failed"; fi
check "$(revision)" s2 "s2 answers again"
check "$(env_image)" "$app_repo:s2" ".env names s2"
[ ! -e "$host/predeploy-for" ] || fail "no snapshot is recorded"
pass "no snapshot is recorded"
volume_sh 'chmod -R 755 /data/db/predeploy/locked && rm -rf /data/db/predeploy/locked'
deploy s2 || fail "deploy s2 again"

say "3. A deploy that does not come up rolls back to the files from before it"
if deploy s3bad; then fail "the failing deploy reported success"; fi
check "$(revision)" s2 "s2 answers again"
check "$(app_db)" "$before" "app.db is as it was before the failed deploy (no 'broken by s3bad')"
check "$(env_image)" "$app_repo:s2" ".env names s2"
check "$(cat "$host/current-image")" "$app_repo:s2" "current-image is s2"

say "4. A pull that fails changes nothing and puts .env back"
if deploy missing; then fail "the deploy of a missing image reported success"; fi
check "$(env_image)" "$app_repo:s2" ".env names the running image again"
check "$(revision)" s2 "s2 still answers"

say "4a. A rollback leaves the SQLite files alone when the volume's snapshot names another deploy"
deploy s1 || fail "deploy s1"
volume_sh "echo 'other' > /data/db/predeploy/for-image; echo 'after the s1 deploy' >> /data/db/app.db"
(cd "$host" && bash ./deploy.sh rollback </dev/null) >>"$log_file" 2>&1 || fail "rollback"
check "$(revision)" s2 "back on s2"
check_has "$(app_db)" "after the s1 deploy" "app.db is not replaced by a snapshot of another deploy"
before="$(app_db)"

say "5. A deploy stops, with the old app running, when PostgreSQL cannot be asked"
if deploy p1 TEST_DB_IMAGE="$busybox_image" DB_TRIES=5; then fail "deployed without a database"; fi
check "$(revision)" s2 "s2 still answers"
check "$(env_image)" "$app_repo:s2" ".env names s2"
check "$(app_db)" "$before" "app.db untouched"
dc up -d --no-deps db >/dev/null 2>&1   # the real image again, on the same volume
for i in $(seq 1 30); do psql_su 'SELECT 1' >/dev/null 2>&1 && break; sleep 1; done

# ── 3. Reset on SQLite ──────────────────────────────────────────────────────────────────────

say "6. Reset and undo-reset on SQLite"
volume_sh 'echo visitor record >> /data/db/app.db; mkdir -p /data/uploads/mugshots; echo jpeg > /data/uploads/mugshots/one.jpg; cat /data/db/auth.db' >/dev/null
with_visitor="$(app_db)"
auth_before="$(volume_sh 'cat /data/db/auth.db')"
workflow_reset || fail "reset"
check "$(app_db)" "seeded by s2|" "app.db reseeded"
check "$(volume_sh 'cat /data/db/auth.db')" "$auth_before" "auth.db kept"
check "$(volume_sh 'ls /data/uploads/mugshots | wc -l')" 0 "mugshots set aside"
check "$(sed -n 2p "$host/prereset-complete")" sqlite "the reset recorded its kind"
workflow_undo_reset || fail "undo-reset"
check "$(app_db)" "$with_visitor" "app.db from before the reset is back"
check "$(volume_sh 'cat /data/uploads/mugshots/one.jpg')" jpeg "mugshots back"
[ ! -e "$host/prereset-complete" ] || fail "the marker is removed after the undo"
pass "the marker is removed after the undo"
if workflow_undo_reset; then fail "a second undo did something"; fi
pass "a second undo refuses"

say "6a. A SQLite reset whose app does not come back is undone by itself"
deploy s4fresh || fail "deploy s4fresh"
before_reset="$(app_db)"
if workflow_reset; then fail "the failed reset reported success"; fi
check "$(revision)" s4fresh "the app answers again"
check "$(app_db)" "$before_reset" "app.db from before the reset is back"
[ ! -e "$host/reset-undo-failed" ] || fail "the undo succeeded"
pass "the undo succeeded"

say "6b. The reset refuses while an earlier undo is marked as failed"
date -u > "$host/reset-undo-failed"
if workflow_reset; then fail "the reset ran"; fi
check "$(app_db)" "$before_reset" "app.db untouched"
rm -f "$host/reset-undo-failed"
deploy s2 || fail "back to s2"
sqlite_before_cutover="$(app_db)"

# ── 4. The cutover ──────────────────────────────────────────────────────────────────────────

say "7. Cutover to a PostgreSQL image, and the rollback after a failed visitor check"
deploy p1 || fail "cutover"
check "$(revision)" p1 "p1 answers"
check "$(databases)" "authority_app authority_auth" "the app created both databases"
check "$(owner authority_app) $(owner authority_auth)" "authority authority" "owned by the app's role"
check "$(psql_su "SELECT datlocprovider::text || ' ' || daticulocale FROM pg_database WHERE datname = 'authority_app'")" "i en-US" "ICU en-US collation"
check "$(app_db)" "$sqlite_before_cutover" "SQLite files untouched"
# The stand-in app copies no accounts, as an app whose import was skipped would not.
check_has "$(cat "$host/deploy-deploy.log")" '::warning::This deploy went from a SQLite image to a PostgreSQL one, and the app'"'"'s log has no "The accounts import is committed" line' "a cutover whose log shows no committed import says so"
workflow_rollback || fail "rollback"
check "$(revision)" s2 "back on s2"
check "$(env_image)" "$app_repo:s2" ".env names s2"
check "$(databases)" "" "the databases the failed cutover created are gone"
check "$(app_db)" "$sqlite_before_cutover" "SQLite files as before"

say "7a. A cutover whose app does not come up rolls itself back to SQLite"
if deploy p3bad; then fail "the failing cutover reported success"; fi
check "$(revision)" s2 "back on s2"
check "$(env_image)" "$app_repo:s2" ".env names s2"
check "$(databases)" "" "the databases the failed cutover created are dropped"
check "$(app_db)" "$sqlite_before_cutover" "SQLite files as before"

say "7b. A rollback to a SQLite image works with the database container broken"
deploy p1 || fail "cutover"
dc stop app >/dev/null 2>&1
TEST_DB_IMAGE="$busybox_image" dc up -d --no-deps db >/dev/null 2>&1 || true
run_step deploy.yml deploy "Roll back (the visitor check failed)" TEST_DB_IMAGE="$busybox_image" DB_TRIES=5 || fail "rollback"
check "$(revision)" s2 "s2 answers without a database"
check_has "$(cat "$host/deploy-rollback.log")" "::error::The PostgreSQL databases could not be returned" "the rollback reports the databases as an error"
check "$(app_db)" "$sqlite_before_cutover" "SQLite files as before"
check "$(grep -v "^cluster " "$host/postgres-stale" 2>/dev/null | tr '\n' '|')" "authority_app|authority_auth|" "the databases the failed cutover created are noted"
dc up -d --no-deps db >/dev/null 2>&1
for i in $(seq 1 30); do psql_su 'SELECT 1' >/dev/null 2>&1 && break; sleep 1; done
check "$(databases)" "authority_app authority_auth" "they are still there"
# What the failed cutover's accounts would be: kept, they would stand in for auth.db.
psql_su "INSERT INTO note VALUES ('stale account')" authority_auth >/dev/null

say "8. Cutover again (dropping the failed one's databases first), re-run, then the rollback of the re-run"
deploy p1 || fail "cutover"
check_lacks "$(notes authority_auth)" "stale account" "the failed cutover's accounts are gone, so the import runs again"
check "$([ -e "$host/postgres-stale" ] && echo kept || echo removed)" removed "the note of them is removed"
psql_su "INSERT INTO note VALUES ('visitor account')" authority_auth >/dev/null
deploy p1 || fail "re-run of the cutover"
check "$(cat "$host/previous-image")" "$app_repo:s2" "a re-run keeps the SQLite image as the rollback target"
check "$(grep -v "^cluster " "$host/predeploy-postgres" | tr '\n' '|')" "authority_app present|authority_auth present|" "the re-run snapshot holds the databases"
workflow_rollback || fail "rollback of the re-run"
check "$(revision)" s2 "back on s2"
check "$(app_db)" "$sqlite_before_cutover" "SQLite files as before"
check "$(databases)" "authority_app authority_auth" "the databases are kept as the re-run found them"
check_has "$(notes authority_auth)" "visitor account" "with what was in them"

say "9. An older SQLite image deployed after the cutover, then forward again"
deploy p1 || fail "cutover"
psql_su "INSERT INTO note VALUES ('record from p1')" authority_app >/dev/null
deploy s1 || fail "deploy of a SQLite image while PostgreSQL holds data"
check "$(revision)" s1 "s1 answers"
check "$(grep -v "^cluster " "$host/predeploy-postgres" | tr '\n' '|')" "authority_app present|authority_auth present|" "the databases were snapshotted anyway"
deploy p2 || fail "forward to p2"
check "$(revision)" p2 "p2 answers"
check_has "$(notes authority_app)" "record from p1" "the PostgreSQL records survived the round trip"

# ── 5. PostgreSQL to PostgreSQL ─────────────────────────────────────────────────────────────

say "10. A failed deploy of a PostgreSQL image restores the databases"
psql_su "INSERT INTO note VALUES ('record from p2')" authority_app >/dev/null
app_notes="$(notes authority_app)"
auth_notes="$(notes authority_auth)"
if deploy p3bad; then fail "the failing deploy reported success"; fi
check "$(revision)" p2 "p2 answers again"
check "$(notes authority_app)" "$app_notes" "authority_app as before the failed deploy"
check "$(notes authority_auth)" "$auth_notes" "authority_auth as before"
check "$(stub_tables authority_app)" "schema_p1 schema_p2" "the failed image's schema change is gone"
check "$(owner authority_app) $(owner authority_auth)" "authority authority" "the restored databases belong to the app's role"
check "$(databases)" "authority_app authority_auth" "no _predeploy or _replaced database left"
check "$(env_image)" "$app_repo:p2" ".env names p2"

say "10a. A rollback after a deploy that pointed db at another data directory leaves the live databases alone"
psql_su "INSERT INTO note VALUES ('live before the move')" authority_app >/dev/null
cp "$src/deploy/aws/docker-compose.yml" "$work/compose.before-move"
sed -i '/POSTGRES_INITDB_ARGS/a\      PGDATA: /var/lib/postgresql/elsewhere' "$src/deploy/aws/docker-compose.yml"
if deploy p3bad; then fail "the failing deploy reported success"; fi
check "$(revision)" p2 "p2 answers again"
check_has "$(notes authority_app)" "live before the move" "the live records are still there"
grep -qF "::warning::The PostgreSQL snapshot was taken on another cluster" "$log_file" || fail "the rollback says why it left them"
pass "the rollback says why it left them"
cp "$work/compose.before-move" "$src/deploy/aws/docker-compose.yml"

say "11. A rollback that stopped half way can be run again"
deploy p1 || fail "deploy p1"
deploy p2 || fail "deploy p2"
psql_su "INSERT INTO note VALUES ('after p2 deploy')" authority_app >/dev/null
dc stop app >/dev/null 2>&1
# As if the host went down right after the swap: the copy has the real name, the database it
# replaced is still there, .env still names the failed image.
psql_su "ALTER DATABASE authority_app RENAME TO authority_app_replaced" >/dev/null
psql_su "ALTER DATABASE authority_app_predeploy RENAME TO authority_app" >/dev/null
(cd "$host" && bash ./deploy.sh rollback </dev/null) >>"$log_file" 2>&1 || fail "rollback after the interruption"
check "$(revision)" p1 "p1 answers"
check "$(databases)" "authority_app authority_auth" "the leftover database is dropped"
check_lacks "$(notes authority_app)" "after p2 deploy" "authority_app is the copy from before the deploy"

say "11a. A rollback never restores a snapshot taken for another deploy"
deploy p2 || fail "deploy p2"
psql_su "INSERT INTO note VALUES ('after the second p2 deploy')" authority_app >/dev/null
echo "$app_repo:other" > "$host/predeploy-for"
(cd "$host" && bash ./deploy.sh rollback </dev/null) >>"$log_file" 2>&1 || fail "rollback"
check "$(revision)" p1 "p1 answers"
check_has "$(notes authority_app)" "after the second p2 deploy" "the databases are left as they were"

say "11b. A rollback that stopped after changing .env is finished by running it again"
deploy p2 || fail "deploy p2"
dc stop app >/dev/null 2>&1
sed -i "s|^APP_IMAGE=.*|APP_IMAGE=$(cat "$host/previous-image")|" "$host/.env"
(cd "$host" && bash ./deploy.sh rollback </dev/null) >>"$log_file" 2>&1 || fail "resumed rollback"
check "$(revision)" p1 "p1 answers"

# ── 6. Reset on PostgreSQL ──────────────────────────────────────────────────────────────────

say "12. Reset and undo-reset on PostgreSQL"
deploy p2 || fail "deploy p2"
psql_su "INSERT INTO note VALUES ('visitor record')" authority_app >/dev/null
volume_sh 'mkdir -p /data/uploads/mugshots; echo jpeg > /data/uploads/mugshots/two.jpg'
app_notes="$(notes authority_app)"
auth_notes="$(notes authority_auth)"
workflow_reset || fail "reset"
check "$(notes authority_app)" "created by p2" "authority_app reseeded"
check "$(notes authority_auth)" "$auth_notes" "authority_auth untouched"
check "$(notes authority_app_prereset)" "$app_notes" "the old records are set aside"
check "$(owner authority_app)" authority "the new database belongs to the app's role"
check "$(volume_sh 'ls /data/uploads/mugshots | wc -l')" 0 "mugshots set aside"
check "$(sed -n 2p "$host/prereset-complete")" postgres "the reset recorded its kind"
workflow_undo_reset || fail "undo-reset"
check "$(notes authority_app)" "$app_notes" "the records from before the reset are back"
check "$(reset_leftovers)" "authority_app authority_auth" "nothing left over"
check "$(volume_sh 'cat /data/uploads/mugshots/two.jpg')" jpeg "mugshots back"

say "13. A reset whose app does not come back is undone by itself"
deploy p4fresh || fail "deploy p4fresh"
psql_su "INSERT INTO note VALUES ('kept through a failed reset')" authority_app >/dev/null
app_notes="$(notes authority_app)"
if workflow_reset; then fail "the failed reset reported success"; fi
check "$(revision)" p4fresh "the app answers again"
check "$(notes authority_app)" "$app_notes" "the records from before the reset are back"
check "$(reset_leftovers)" "authority_app authority_auth" "nothing left over"
[ ! -e "$host/reset-undo-failed" ] || fail "the undo succeeded"
pass "the undo succeeded"

say "14. The reset resets the running image when .env names another, and puts .env right"
set_env() { sed -i "s|^APP_IMAGE=.*|APP_IMAGE=$1|" "$host/.env"; }
deploy p2 || fail "deploy p2"
set_env "$app_repo:s1"
workflow_reset || fail "reset"
check "$(revision)" p2 "the reset restarted the running image, not the one in .env"
check "$(env_image)" "$app_repo:p2" ".env names it again"

say "14-1. An undo-reset refuses a reset taken for another image than the one running"
workflow_reset || fail "reset"
deploy p1 || fail "deploy p1 after the reset"
if workflow_undo_reset; then fail "the undo acted on a reset taken before a later deploy"; fi
check_has "$(cat "$host/deploy-undo-reset.log")" "not undoing it" "it says why"
deploy p2 || fail "back to p2"

say "14a. A compose file whose database does not start is put back, with the database and the app"
cp "$src/deploy/aws/docker-compose.yml" "$work/compose.good"
sed -i 's/"max_connections=40"/"no_such_setting=1"/' "$src/deploy/aws/docker-compose.yml"
if deploy p1 DB_TRIES=10; then fail "deployed with a database that does not start"; fi
check "$(cmp -s "$host/docker-compose.yml" "$work/compose.good" && echo same)" same "the earlier compose file is back"
check "$(psql_su 'SELECT 1')" 1 "the database answers again"
check "$(revision)" p2 "p2 answers"
cp "$work/compose.good" "$src/deploy/aws/docker-compose.yml"

say "14b. A rollback after a failed visitor check puts back the compose file from before the deploy"
sed -i 's/"max_connections=40"/"max_connections=41"/' "$src/deploy/aws/docker-compose.yml"
deploy p1 || fail "deploy with a changed db service"
check "$(psql_su 'SHOW max_connections')" 41 "the deploy applied the db change"
workflow_rollback || fail "rollback"
check "$(revision)" p2 "back on p2"
check "$(cmp -s "$host/docker-compose.yml" "$work/compose.good" && echo same)" same "the earlier compose file is back"
check "$(psql_su 'SHOW max_connections')" 40 "and the database runs with it"
cp "$work/compose.good" "$src/deploy/aws/docker-compose.yml"

say "14c. A deploy that stops at the pull puts its compose file back, so the next reset does not start it"
sed -i 's/"max_connections=40"/"no_such_setting=1"/' "$src/deploy/aws/docker-compose.yml"
if deploy missing; then fail "the deploy of a missing image reported success"; fi
check "$(cmp -s "$host/docker-compose.yml" "$work/compose.good" && echo same)" same "the compose file of the running app is back"
workflow_reset || fail "the reset after the stopped deploy"
check "$(psql_su 'SELECT 1')" 1 "the database answers"
check "$(revision)" p2 "p2 answers"
cp "$work/compose.good" "$src/deploy/aws/docker-compose.yml"

# ── 7. The credential files ─────────────────────────────────────────────────────────────────

say "15. A line in postgres.env Compose cannot read stops each command before it changes anything"
cp "$host/postgres.env" "$work/postgres.env.good"
printf "Broken='unterminated %s\n" "$app_pw" >> "$host/postgres.env"
if deploy p1; then fail "the deploy ran with a broken postgres.env"; fi
check "$(revision)" p2 "p2 still answers"
check "$(env_image)" "$app_repo:p2" ".env names the running image again"
if workflow_reset; then fail "the reset ran with a broken postgres.env"; fi
check "$(revision)" p2 "p2 still answers after the refused reset"
cp "$work/postgres.env.good" "$host/postgres.env"

say "16. A password changed in postgres.env takes effect at the next reset"
new_pw="$(od -An -tx1 -N16 /dev/urandom | tr -d ' \n')"
sed -i "s/Password=$app_pw;/Password=$new_pw;/g" "$host/postgres.env"
workflow_reset || fail "reset with a new password"
check "$(revision)" p2 "p2 answers, connected with the new password"
check "$(network_login authority postgres "$new_pw")" authority "the new password signs in"
check "$(network_login authority postgres "$app_pw")" "" "the old one no longer does"

# ── 8. Nothing secret in the output ─────────────────────────────────────────────────────────

say "17. No password in any output"
for f in "$log_file" "$host"/deploy-*.log; do
  [ -e "$f" ] || continue
  if grep -qF -e "$app_pw" -e "$new_pw" -e "$init_pw" "$f"; then fail "a password appears in $(basename "$f")"; fi
done
if dc logs db 2>&1 | grep -qF -e "$app_pw" -e "$new_pw" -e "$init_pw"; then fail "a password appears in the database log"; fi
pass "no password in the workflow output, the detached logs or the database log"

printf '\nAll %d checks passed.\n' "$passed"
