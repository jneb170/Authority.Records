#!/usr/bin/env bash
# Tests deploy/aws/deploy.sh against a throwaway compose project on this machine, with stand-in
# app images (deploy/aws/test/stub-app) that keep their records in the PostgreSQL databases, as the
# real image does, and one that says it keeps them in SQLite, as an image from before the 1.6D
# cutover did, which every command must refuse. Roadmap 1.6D, Documents/specs/1.6D-postgresql.md,
# section 8: none of this can be rehearsed on the host, so it is rehearsed here.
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

# stub <revision> <Sqlite|Postgres> [fail|fresh]: builds and pushes a stand-in app image.
stub() {
  docker build -q -t "$app_repo:$1" \
    --build-arg BASE="$pg_image" --build-arg BUSYBOX="$busybox_image" \
    --build-arg PROVIDER="$2" --build-arg REVISION="$1" --build-arg FAIL="${3:-}" \
    "$here/test/stub-app" >/dev/null
  docker push -q "$app_repo:$1" >/dev/null
}
stub s1 Sqlite                # an image from before the cutover: deploy.sh never starts it
stub p1 Postgres
stub p2 Postgres
stub p3bad Postgres fail
stub p4fresh Postgres fresh   # fails only when it has to create authority_app (after a reset)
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
     GHCR_USER=test GHCR_TOKEN=test-token SITE_ADDRESS=http://site.test ACME_EMAIL=deploy-test@example.invalid "$@" \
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
# The revision once it is <expected>, waiting up to 30 seconds: for an app the script restarts and
# does not wait for (after a failed snapshot), or one the test starts by hand.
revision_when() {
  local i r=""
  for i in $(seq 1 30); do
    r="$(revision)"
    [ "$r" = "$1" ] && break
    sleep 1
  done
  printf '%s' "$r"
}
env_image() { sed -n 's/^APP_IMAGE=//p' "$host/.env" | tail -n 1; }
volume_sh() { docker run --rm -v "${project}_app-uploads:/data/uploads" "$busybox_image" sh -c "$1"; }
# The journal of what court orders removed (roadmap 1.20): what is in it, whatever was done to the databases since.
journal_sh() { docker run --rm -v "${project}_app-court-orders:/data/court-order-journal" "$busybox_image" sh -c "$1"; }
check_journal() { check "$(journal_sh 'cat /data/court-order-journal/one.intent.json')" removed "the court order journal is as it was after $1"; }
# The volumes the app container mounts, and when it started (a command that stopped nothing leaves it).
app_mounts() { docker inspect -f '{{range .Mounts}}{{.Name}} {{end}}' "$(dc ps -q app)"; }
app_started() { docker inspect -f '{{.State.StartedAt}}' "$(dc ps -q app)"; }
psql_su() { dc exec -T db psql -X -At -U postgres -d "${2:-postgres}" -c "$1"; }
databases() { psql_su "SELECT coalesce(string_agg(datname, ' ' ORDER BY datname), '') FROM pg_database WHERE datname LIKE 'authority%'"; }
# The same without the deploy snapshot's <name>_predeploy copies, which a successful deploy keeps
# for the workflow's rollback; for the checks that a reset or undo left nothing of its own.
reset_leftovers() { psql_su "SELECT coalesce(string_agg(datname, ' ' ORDER BY datname), '') FROM pg_database WHERE datname LIKE 'authority%' AND datname NOT LIKE '%\\_predeploy'"; }
# What Caddy answers a plain http:// call for a host that is not the site's own, as it answers one for a site it serves over https.
plain_http() { dc exec -T caddy wget -S -T 5 -O /dev/null "http://localhost$1" 2>&1 || true; }
# What Caddy answers with SITE_ADDRESS=:80, the first smoke test before there is DNS (Caddyfile): a second one beside it, on the same network.
plain_site() { dc run -T --rm --no-deps -e SITE_ADDRESS=:80 caddy sh -c "caddy start --config /etc/caddy/Caddyfile >/dev/null 2>&1; wget -S -T 5 -O /dev/null http://localhost$1" 2>&1 || true; }
notes() { psql_su "SELECT string_agg(text, '|' ORDER BY ctid) FROM note" "$1"; }
owner() { psql_su "SELECT pg_get_userbyid(datdba) FROM pg_database WHERE datname = '$1'"; }
stub_tables() { psql_su "SELECT coalesce(string_agg(tablename, ' ' ORDER BY tablename), '') FROM pg_tables WHERE tablename LIKE 'schema_%'" "$1"; }

# ── 0. The upgrade from the script before this one ──────────────────────────────────────────

say "0. The first deploy of this script over a host the script before it set up"
mkdir -p "$work/new"
cp "$src/deploy/aws/deploy.sh" "$src/deploy/aws/docker-compose.yml" "$work/new/"
cp "$here/test/upgrade-from/deploy.sh" "$here/test/upgrade-from/docker-compose.yml" "$src/deploy/aws/"
deploy p1 || fail "first deploy with the old script"
deploy p2 || fail "deploy with the old script"
workflow_reset || fail "reset with the old script"
check "$(revision)" p2 "the old script runs p2"
check "$(sed -n 2p "$host/prereset-complete")" postgres "the old script's reset left its marker"
check_has "$(app_mounts)" "${project}_app-db" "the old compose file mounts app-db"
psql_su "INSERT INTO note VALUES ('before the upgrade')" authority_app >/dev/null
cp "$work/new/deploy.sh" "$work/new/docker-compose.yml" "$src/deploy/aws/"
deploy p1 || fail "the first deploy of this script"
check "$(revision)" p1 "p1 answers"
check_lacks "$(app_mounts)" "${project}_app-db" "the app no longer mounts app-db"
check "$(cat "$host/previous-image")" "$app_repo:p2" "the rollback target is the image the old script started"
check "$(grep -v "^cluster " "$host/predeploy-postgres" | tr '\n' '|')" "authority_app present|authority_auth present|" "the snapshot holds both databases"
if workflow_undo_reset; then fail "an undo-reset acted on the old script's reset"; fi
pass "an undo-reset leaves the old script's reset (taken for p2) alone"
workflow_rollback || fail "rollback to the image the old script started"
check "$(revision)" p2 "back on p2"
check_has "$(notes authority_app)" "before the upgrade" "with its records"
check "$(stub_tables authority_app)" "schema_p2" "restored from the snapshot (p1's schema change is gone)"
check "$(cmp -s "$host/docker-compose.yml" "$here/test/upgrade-from/docker-compose.yml" && echo same)" same "and the compose file it was started with"
check_has "$(app_mounts)" "${project}_app-db" "which mounts app-db again"
# A clean host for the scenarios below.
dc down -v --remove-orphans >/dev/null 2>&1
find "$host" -mindepth 1 -maxdepth 1 ! -name docker-compose.test.yml -exec rm -rf {} +

# ── 1. First deploy on an empty host ────────────────────────────────────────────────────────

say "1. First deploy, no databases anywhere"
deploy p1 || fail "first deploy"
check "$(revision)" p1 "the app answers"
check "$(databases)" "authority_app authority_auth" "the app created both databases"
check "$(owner authority_app) $(owner authority_auth)" "authority authority" "owned by the app's role"
check "$(psql_su "SELECT datlocprovider::text || ' ' || daticulocale FROM pg_database WHERE datname = 'authority_app'")" "i en-US" "ICU en-US collation"
check_lacks "$(app_mounts)" "_app-db" "the app does not mount app-db"
check_has "$(app_mounts)" "${project}_app-court-orders" "the app mounts the court order journal's own volume"
check "$(journal_sh 'stat -c "%a %u" /data/court-order-journal')" "700 1654" "the journal is the app user's alone"
dc exec -T app sh -c 'echo removed > /data/court-order-journal/one.intent.json' || fail "the app's user cannot write the journal"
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
check_has "$(plain_http '/login?a=1')" "ocation: https://localhost/login?a=1" "plain http:// is sent to https://"
check_lacks "$(plain_http /api/v1/systems/ping)" "ocation: https" "but not an outside system's call: following the redirect would send its key in the clear again"
check_has "$(plain_http /api/v1/systems/ping)" "HTTP/1.1 404" "which the app answers"
check_has "$(plain_site /health)" "HTTP/1.1 200" "with SITE_ADDRESS=:80 the app answers over plain http://, with no redirect"
[ ! -e "$host/predeploy-for" ] || fail "no snapshot on a first deploy"
pass "no snapshot on a first deploy"

# ── 2. A deploy with a snapshot, a failed deploy, a failed pull ─────────────────────────────

say "2. Deploy, with a snapshot"
psql_su "INSERT INTO note VALUES ('record from p1')" authority_app >/dev/null
deploy p2 || fail "deploy p2"
check "$(revision)" p2 "p2 answers"
check "$(cat "$host/previous-image")" "$app_repo:p1" "rollback target"
check "$(cat "$host/predeploy-for")" "$app_repo:p2" "snapshot taken for p2"
check "$(grep -v "^cluster " "$host/predeploy-postgres" | tr '\n' '|')" "authority_app present|authority_auth present|" "both databases recorded as present"
check "$(owner authority_app_predeploy) $(owner authority_auth_predeploy)" "authority authority" "the copies belong to the app's role"

say "2a. A snapshot that fails stops the deploy and starts the running app again"
# A leftover copy PostgreSQL refuses to drop (a template database), so the snapshot's first step fails.
psql_su "ALTER DATABASE authority_app_predeploy IS_TEMPLATE true" >/dev/null
if deploy p1; then fail "deployed although the snapshot failed"; fi
check "$(revision_when p2)" p2 "p2 answers again"
check "$(env_image)" "$app_repo:p2" ".env names p2"
[ ! -e "$host/predeploy-for" ] || fail "no snapshot is recorded"
pass "no snapshot is recorded"
psql_su "ALTER DATABASE authority_app_predeploy IS_TEMPLATE false" >/dev/null
deploy p2 || fail "deploy p2 again"
check "$(cat "$host/previous-image")" "$app_repo:p1" "a re-run keeps the real rollback target"

say "3. A deploy that does not come up restores the databases"
psql_su "INSERT INTO note VALUES ('record from p2')" authority_app >/dev/null
app_notes="$(notes authority_app)"
auth_notes="$(notes authority_auth)"
if deploy p3bad; then fail "the failing deploy reported success"; fi
check "$(revision)" p2 "p2 answers again"
check "$(notes authority_app)" "$app_notes" "authority_app as before the failed deploy"
check_journal "a failed deploy"
check "$(notes authority_auth)" "$auth_notes" "authority_auth as before"
check "$(stub_tables authority_app)" "schema_p1 schema_p2" "the failed image's schema change is gone"
check "$(owner authority_app) $(owner authority_auth)" "authority authority" "the restored databases belong to the app's role"
check "$(databases)" "authority_app authority_auth" "no _predeploy or _replaced database left"
check "$(env_image)" "$app_repo:p2" ".env names p2"
check "$(cat "$host/current-image")" "$app_repo:p2" "current-image is p2"

say "4. A pull that fails changes nothing and puts .env back"
if deploy missing; then fail "the deploy of a missing image reported success"; fi
check "$(env_image)" "$app_repo:p2" ".env names the running image again"
check "$(revision)" p2 "p2 still answers"

say "5. A deploy stops, with the old app running, when PostgreSQL cannot be asked"
if deploy p1 TEST_DB_IMAGE="$busybox_image" DB_TRIES=5; then fail "deployed without a database"; fi
check "$(revision)" p2 "p2 still answers"
check "$(env_image)" "$app_repo:p2" ".env names p2"
dc up -d --no-deps db >/dev/null 2>&1   # the real image again, on the same volume
for i in $(seq 1 30); do psql_su 'SELECT 1' >/dev/null 2>&1 && break; sleep 1; done
check "$(notes authority_app)" "$app_notes" "authority_app untouched"

# ── 3. Images from before the cutover ───────────────────────────────────────────────────────

say "6. A deploy of an image that keeps its records in SQLite is refused before anything is stopped"
started="$(app_started)"
cp "$host/previous-image" "$work/previous-image.before"
cp "$host/predeploy-for" "$work/predeploy-for.before"
if deploy s1; then fail "deployed a SQLite image"; fi
check "$(revision)" p2 "p2 still answers"
check "$(app_started)" "$started" "the running app was not stopped"
check "$(env_image)" "$app_repo:p2" ".env names p2 again"
check "$(cat "$host/previous-image")" "$(cat "$work/previous-image.before")" "the rollback target is unchanged"
check "$(cat "$host/predeploy-for")" "$(cat "$work/predeploy-for.before")" "and so is the snapshot"
check_has "$(cat "$host/deploy-deploy.log")" "::error::$app_repo:s1 keeps its records in SQLite files" "it says why"

say "6a. A rollback to an image that keeps its records in SQLite is refused, and the running app stays"
echo "$app_repo:s1" > "$host/previous-image"
if workflow_rollback; then fail "rolled back to a SQLite image"; fi
check "$(revision)" p2 "p2 still answers"
check "$(app_started)" "$started" "the running app was not stopped"
check "$(env_image)" "$app_repo:p2" ".env names p2"
check "$(notes authority_app)" "$app_notes" "the databases are untouched"
check_has "$(cat "$host/deploy-rollback.log")" "::error::$app_repo:s1 keeps its records in SQLite files" "it says why"
cp "$work/previous-image.before" "$host/previous-image"

say "6b. An undo-reset refuses the marker of a reset of SQLite files"
printf '%s\nsqlite\n' "$app_repo:p2" > "$host/prereset-complete"
if workflow_undo_reset; then fail "undid a reset of SQLite files"; fi
check_has "$(cat "$host/deploy-undo-reset.log")" "SQLite image's files" "it says why"
check "$(app_started)" "$started" "the running app was not stopped"
check "$(notes authority_app)" "$app_notes" "the databases are untouched"
rm -f "$host/prereset-complete"

say "6c. An app from before the cutover, left running by hand: no reset, and a deploy returns to PostgreSQL"
# As an old commit's workflow run would leave it: the SQLite image started with that commit's files.
check "$(cat "$host/previous-image")" "$app_repo:p2" "the rollback target before"
sed -i "s|^APP_IMAGE=.*|APP_IMAGE=$app_repo:s1|" "$host/.env"
dc up -d --no-deps app >/dev/null 2>&1
check "$(revision_when s1)" s1 "the SQLite image runs"
if workflow_reset; then fail "reset a SQLite app"; fi
check_has "$(cat "$host/deploy-reset.log")" "::error::$app_repo:s1 keeps its records in SQLite files" "the reset refuses it"
check "$(revision)" s1 "and stops nothing"
deploy p1 || fail "deploy over the SQLite app"
check "$(revision)" p1 "p1 answers"
check "$(notes authority_app)" "$app_notes" "on the PostgreSQL records as they were"
check_has "$(cat "$host/deploy-deploy.log")" "::warning::$app_repo:s1, the running app, keeps its records in SQLite files" "it says what it replaced"
check "$(cat "$host/previous-image")" "$app_repo:p2" "the SQLite image is not made the rollback target"
workflow_rollback || fail "rollback after the deploy over the SQLite app"
check "$(revision)" p2 "the rollback returns to the PostgreSQL image from before"
check "$(databases)" "authority_app authority_auth" "on the databases restored from the snapshot"
check "$(notes authority_app)" "$app_notes" "with the records as they were"

# ── 4. Rollbacks ────────────────────────────────────────────────────────────────────────────

say "7. A rollback after a deploy that pointed db at another data directory leaves the live databases alone"
psql_su "INSERT INTO note VALUES ('live before the move')" authority_app >/dev/null
cp "$src/deploy/aws/docker-compose.yml" "$work/compose.before-move"
sed -i '/POSTGRES_INITDB_ARGS/a\      PGDATA: /var/lib/postgresql/elsewhere' "$src/deploy/aws/docker-compose.yml"
if deploy p3bad; then fail "the failing deploy reported success"; fi
check "$(revision)" p2 "p2 answers again"
check_has "$(notes authority_app)" "live before the move" "the live records are still there"
grep -qF "::warning::The PostgreSQL snapshot was taken on another cluster" "$log_file" || fail "the rollback says why it left them"
pass "the rollback says why it left them"
cp "$work/compose.before-move" "$src/deploy/aws/docker-compose.yml"

say "8. A rollback that stopped half way can be run again"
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

say "8a. A rollback never restores a snapshot taken for another deploy"
deploy p2 || fail "deploy p2"
psql_su "INSERT INTO note VALUES ('after the second p2 deploy')" authority_app >/dev/null
echo "$app_repo:other" > "$host/predeploy-for"
(cd "$host" && bash ./deploy.sh rollback </dev/null) >>"$log_file" 2>&1 || fail "rollback"
check "$(revision)" p1 "p1 answers"
check_has "$(notes authority_app)" "after the second p2 deploy" "the databases are left as they were"

say "8b. A rollback that stopped after changing .env is finished by running it again"
deploy p2 || fail "deploy p2"
dc stop app >/dev/null 2>&1
sed -i "s|^APP_IMAGE=.*|APP_IMAGE=$(cat "$host/previous-image")|" "$host/.env"
(cd "$host" && bash ./deploy.sh rollback </dev/null) >>"$log_file" 2>&1 || fail "resumed rollback"
check "$(revision)" p1 "p1 answers"

# ── 5. Reset ────────────────────────────────────────────────────────────────────────────────

say "9. Reset and undo-reset"
deploy p2 || fail "deploy p2"
psql_su "INSERT INTO note VALUES ('visitor record')" authority_app >/dev/null
volume_sh 'mkdir -p /data/uploads/mugshots; echo jpeg > /data/uploads/mugshots/two.jpg'
# Owned by the app's user, as the app writes them, so the reset (run as that user) can move and delete them.
volume_sh 'mkdir -p /data/uploads/attachments/att/a /data/uploads/incoming
  echo pdf > /data/uploads/attachments/att/a/one; echo part > /data/uploads/incoming/upload-1
  chown -R 1654 /data/uploads/attachments /data/uploads/incoming'
app_notes="$(notes authority_app)"
auth_notes="$(notes authority_auth)"
workflow_reset || fail "reset"
check "$(notes authority_app)" "created by p2" "authority_app reseeded"
check "$(notes authority_auth)" "$auth_notes" "authority_auth untouched"
check "$(notes authority_app_prereset)" "$app_notes" "the old records are set aside"
check "$(owner authority_app)" authority "the new database belongs to the app's role"
check "$(volume_sh 'ls /data/uploads/mugshots | wc -l')" 0 "mugshots set aside"
check "$(volume_sh 'ls -A /data/uploads/attachments | wc -l')" 0 "attachments set aside"
check "$(volume_sh 'stat -c "%a %u" /data/uploads/attachments')" "700 1654" "the new attachments directory is the app user's alone"
check "$(volume_sh 'cat /data/uploads/prereset/attachments/att/a/one')" pdf "the attachments are kept in the set-aside"
check "$(volume_sh 'cat /data/uploads/incoming/upload-1')" part "the upload buffer is left alone"
check_journal "a reset"
check "$(sed -n 2p "$host/prereset-complete")" postgres "the reset recorded its kind"
token="$(sed -n 3p "$host/prereset-complete")"
[[ "$token" =~ ^[0-9a-f]{32}$ ]] || fail "the reset recorded a token: [$token]"
pass "the reset recorded a token"
check "$(volume_sh 'cat /data/uploads/prereset/.started')" "$token" "the volume's marker holds the reset's token"
check "$(grep -E '^authority_(app|auth) ' "$host/predeploy-postgres" | sort | tr '\n' ' ')" "authority_app absent authority_auth present " \
  "the snapshot's records database is marked absent, the accounts kept"
workflow_undo_reset || fail "undo-reset"
check "$(notes authority_app)" "$app_notes" "the records from before the reset are back"
check "$(reset_leftovers)" "authority_app authority_auth" "nothing left over"
check "$(volume_sh 'cat /data/uploads/mugshots/two.jpg')" jpeg "mugshots back"
check "$(volume_sh 'cat /data/uploads/attachments/att/a/one')" pdf "attachments back"
check_journal "an undo-reset"
[ ! -e "$host/prereset-complete" ] || fail "the marker is removed after the undo"
pass "the marker is removed after the undo"
if workflow_undo_reset; then fail "a second undo did something"; fi
pass "a second undo refuses"

say "9a. A volume with no attachments directory: the reset leaves an empty one, the undo removes reseeded files"
volume_sh 'rm -rf /data/uploads/attachments'
workflow_reset || fail "reset"
check "$(volume_sh '[ -d /data/uploads/attachments ] && stat -c "%a %u" /data/uploads/attachments')" "700 1654" "an attachments directory is made, the app user's alone"
check "$(volume_sh 'ls -A /data/uploads/attachments | wc -l')" 0 "and it is empty"
volume_sh 'mkdir -p /data/uploads/attachments/att/b; echo png > /data/uploads/attachments/att/b/seeded
  chown -R 1654 /data/uploads/attachments'
workflow_undo_reset || fail "undo-reset"
check "$(volume_sh 'ls -A /data/uploads/attachments | wc -l')" 0 "the reseeded attachments are gone"

say "9b. A reset that fails before it clears the last set-aside leaves the files in place"
workflow_reset || fail "reset"
# The last reset's set-aside, with its marker, cannot be removed: the reset fails before it
# writes its own marker, so the undo it runs must not take the last reset's copies for its own.
volume_sh 'echo new > /data/uploads/mugshots/new.jpg
  mkdir -p /data/uploads/attachments/att/c; echo png > /data/uploads/attachments/att/c/reseeded
  chown -R 1654 /data/uploads/mugshots /data/uploads/attachments
  chown 0 /data/uploads/prereset; chmod 755 /data/uploads/prereset'
app_notes="$(notes authority_app)"
if workflow_reset; then fail "the reset that could not clear the last set-aside reported success"; fi
check "$(revision)" p2 "the app answers again"
check "$(notes authority_app)" "$app_notes" "the records are left as they were"
check "$(volume_sh 'cat /data/uploads/mugshots/new.jpg')" new "the mugshots in place are kept, not the last reset's put over them"
check "$(volume_sh 'cat /data/uploads/attachments/att/c/reseeded')" png "and the attachments in place"
[ ! -e "$host/reset-undo-failed" ] || fail "there was nothing to undo"
pass "there was nothing to undo"
volume_sh 'chown 1654 /data/uploads/prereset'

say "9c. An undo-reset leaves everything as it is when the set-aside on the volume is another reset's"
workflow_reset || fail "reset"
volume_sh 'echo other > /data/uploads/prereset/.started'
app_notes="$(notes authority_app)"
if workflow_undo_reset; then fail "the undo of another reset's set-aside reported success"; fi
check "$(revision)" p2 "the app answers again"
check "$(notes authority_app)" "$app_notes" "the reseeded records are left in place"
check "$(volume_sh 'ls -A /data/uploads/attachments | wc -l')" 0 "and the files"
check "$(volume_sh 'cat /data/uploads/prereset/attachments/att/c/reseeded')" png "the set-aside is kept"
[ -e "$host/reset-undo-failed" ] || fail "the failed undo is marked"
pass "the failed undo is marked"
rm -f "$host/reset-undo-failed"

say "9d. A rollback after a reset restores the accounts and seeds the records afresh: the snapshot's lost their files"
deploy p1 || fail "deploy p1"
auth_notes="$(notes authority_auth)"
deploy p2 || fail "deploy p2"
psql_su "INSERT INTO note VALUES ('after the p2 deploy')" authority_auth >/dev/null
workflow_reset || fail "reset"
psql_su "INSERT INTO note VALUES ('after the reset')" authority_app >/dev/null
workflow_rollback || fail "rollback"
check "$(revision)" p1 "p1 answers"
check "$(notes authority_auth)" "$auth_notes" "the accounts are restored from the snapshot"
check "$(notes authority_app)" "created by p1" "the records database is new, seeded by p1, not the snapshot's"
check "$(stub_tables authority_app)" "schema_p1" "with p1's schema"
check_journal "a rollback"

say "10. A reset whose app does not come back is undone by itself"
deploy p4fresh || fail "deploy p4fresh"
psql_su "INSERT INTO note VALUES ('kept through a failed reset')" authority_app >/dev/null
volume_sh 'echo kept > /data/uploads/attachments/three; chown 1654 /data/uploads/attachments/three'
app_notes="$(notes authority_app)"
if workflow_reset; then fail "the failed reset reported success"; fi
check "$(revision)" p4fresh "the app answers again"
check "$(notes authority_app)" "$app_notes" "the records from before the reset are back"
check "$(volume_sh 'cat /data/uploads/attachments/three')" kept "the attachments from before the reset are back"
check "$(reset_leftovers)" "authority_app authority_auth" "nothing left over"
[ ! -e "$host/reset-undo-failed" ] || fail "the undo succeeded"
pass "the undo succeeded"

say "10a. The reset refuses while an earlier undo is marked as failed"
date -u > "$host/reset-undo-failed"
if workflow_reset; then fail "the reset ran"; fi
check "$(notes authority_app)" "$app_notes" "authority_app untouched"
rm -f "$host/reset-undo-failed"

say "11. The reset resets the running image when .env names another, and puts .env right"
set_env() { sed -i "s|^APP_IMAGE=.*|APP_IMAGE=$1|" "$host/.env"; }
deploy p2 || fail "deploy p2"
set_env "$app_repo:p1"
workflow_reset || fail "reset"
check "$(revision)" p2 "the reset restarted the running image, not the one in .env"
check "$(env_image)" "$app_repo:p2" ".env names it again"

say "11a. An undo-reset refuses a reset taken for another image than the one running"
workflow_reset || fail "reset"
deploy p1 || fail "deploy p1 after the reset"
if workflow_undo_reset; then fail "the undo acted on a reset taken before a later deploy"; fi
check_has "$(cat "$host/deploy-undo-reset.log")" "not undoing it" "it says why"
deploy p2 || fail "back to p2"

# ── 6. The compose file ─────────────────────────────────────────────────────────────────────

say "12. A compose file whose database does not start is put back, with the database and the app"
cp "$src/deploy/aws/docker-compose.yml" "$work/compose.good"
sed -i 's/"max_connections=40"/"no_such_setting=1"/' "$src/deploy/aws/docker-compose.yml"
if deploy p1 DB_TRIES=10; then fail "deployed with a database that does not start"; fi
check "$(cmp -s "$host/docker-compose.yml" "$work/compose.good" && echo same)" same "the earlier compose file is back"
check "$(psql_su 'SELECT 1')" 1 "the database answers again"
check "$(revision)" p2 "p2 answers"
cp "$work/compose.good" "$src/deploy/aws/docker-compose.yml"

say "12a. A rollback after a failed visitor check puts back the compose file from before the deploy"
sed -i 's/"max_connections=40"/"max_connections=41"/' "$src/deploy/aws/docker-compose.yml"
deploy p1 || fail "deploy with a changed db service"
check "$(psql_su 'SHOW max_connections')" 41 "the deploy applied the db change"
workflow_rollback || fail "rollback"
check "$(revision)" p2 "back on p2"
check "$(cmp -s "$host/docker-compose.yml" "$work/compose.good" && echo same)" same "the earlier compose file is back"
check "$(psql_su 'SHOW max_connections')" 40 "and the database runs with it"
cp "$work/compose.good" "$src/deploy/aws/docker-compose.yml"

say "12b. A deploy that stops at the pull puts its compose file back, so the next reset does not start it"
sed -i 's/"max_connections=40"/"no_such_setting=1"/' "$src/deploy/aws/docker-compose.yml"
if deploy missing; then fail "the deploy of a missing image reported success"; fi
check "$(cmp -s "$host/docker-compose.yml" "$work/compose.good" && echo same)" same "the compose file of the running app is back"
workflow_reset || fail "the reset after the stopped deploy"
check "$(psql_su 'SELECT 1')" 1 "the database answers"
check "$(revision)" p2 "p2 answers"
cp "$work/compose.good" "$src/deploy/aws/docker-compose.yml"

# ── 7. The credential files ─────────────────────────────────────────────────────────────────

say "13. A line in postgres.env Compose cannot read stops each command before it changes anything"
cp "$host/postgres.env" "$work/postgres.env.good"
printf "Broken='unterminated %s\n" "$app_pw" >> "$host/postgres.env"
if deploy p1; then fail "the deploy ran with a broken postgres.env"; fi
check "$(revision)" p2 "p2 still answers"
check "$(env_image)" "$app_repo:p2" ".env names the running image again"
if workflow_reset; then fail "the reset ran with a broken postgres.env"; fi
check "$(revision)" p2 "p2 still answers after the refused reset"
cp "$work/postgres.env.good" "$host/postgres.env"

say "14. A password changed in postgres.env takes effect at the next reset"
new_pw="$(od -An -tx1 -N16 /dev/urandom | tr -d ' \n')"
sed -i "s/Password=$app_pw;/Password=$new_pw;/g" "$host/postgres.env"
workflow_reset || fail "reset with a new password"
check "$(revision)" p2 "p2 answers, connected with the new password"
check "$(network_login authority postgres "$new_pw")" authority "the new password signs in"
check "$(network_login authority postgres "$app_pw")" "" "the old one no longer does"

# ── 8. Nothing secret in the output ─────────────────────────────────────────────────────────

say "15. No password in any output"
for f in "$log_file" "$host"/deploy-*.log; do
  [ -e "$f" ] || continue
  if grep -qF -e "$app_pw" -e "$new_pw" -e "$init_pw" "$f"; then fail "a password appears in $(basename "$f")"; fi
done
if dc logs db 2>&1 | grep -qF -e "$app_pw" -e "$new_pw" -e "$init_pw"; then fail "a password appears in the database log"; fi
pass "no password in the workflow output, the detached logs or the database log"

printf '\nAll %d checks passed.\n' "$passed"
