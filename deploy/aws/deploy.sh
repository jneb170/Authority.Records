#!/usr/bin/env bash
# Deploys or rolls back the app on the Lightsail host. The deploy workflow copies this
# file to /opt/authority-records next to docker-compose.yml and .env and runs it there.
#
#   deploy.sh deploy     Start the image named by APP_IMAGE in .env. Before stopping the
#                        running app it snapshots the databases, and if the new version
#                        does not report healthy within the wait it rolls back by itself.
#   deploy.sh rollback   Return to the image that was running before the last deploy and
#                        restore the snapshot taken by that deploy. The workflow calls this
#                        when the check it runs from outside fails.
#   deploy.sh reset      Return the public demo to its seeded state: set app.db and the
#                        uploaded mugshots aside and restart, so migrations and the demo
#                        seeder build the dataset again (with dates relative to today).
#                        auth.db is kept, so accounts, passwords and MFA stay. If the app
#                        does not come back healthy, the set-aside files are put back.
#                        Run nightly by .github/workflows/demo-reset.yml.
#
# Why the snapshot: migrations apply when the app starts, and redeploying an older image
# does not reverse them. Restoring the files taken just before the deploy returns the
# schema the older image expects. This is right for the public demo, whose data is
# fictional: records created between the deploy and the rollback are lost. An agency
# deployment needs backward-compatible migrations instead (see the production-operations
# skill, "Migrations").
#
# Files kept in this directory:
#   previous-image   image that was running before the last deploy (rollback target)
#   current-image    image the last successful deploy or rollback left running
# The snapshot lives on the app-db volume at /data/db/predeploy, with a for-image file
# naming the deploy it was taken for, so a rollback never restores a snapshot from an
# older deploy. A reset sets the previous data aside in /data/db/prereset and
# /data/uploads/prereset, kept until the next reset.
set -euo pipefail

cd "$(dirname "$0")"

# One deploy, rollback or reset at a time, including ones started by hand over SSH.
exec 9>.deploy.lock
if ! flock -w "${LOCK_WAIT:-600}" 9; then
  echo "Another deploy, rollback or reset is still running; giving up." >&2
  exit 1
fi

HEALTH_TRIES="${HEALTH_TRIES:-45}"       # x HEALTH_INTERVAL seconds; startup runs migrations
HEALTH_INTERVAL="${HEALTH_INTERVAL:-4}"  # and the demo seeder before the app listens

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
  id="$(docker compose ps -q app 2>/dev/null || true)"
  [ -n "$id" ] || return 0
  docker inspect --format '{{.Config.Image}}' "$id" 2>/dev/null || true
}

# Runs a shell snippet in a one-off app container with the app's volumes mounted. Uses
# the image currently named in .env; the app service must be stopped.
in_app_volumes() {
  docker compose run --rm --no-deps -T --entrypoint sh app -c "$1"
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

snapshot_databases() {
  local for_image="$1"
  log "Snapshotting the databases before the deploy."
  in_app_volumes "set -e
    rm -rf /data/db/predeploy
    mkdir -p /data/db/predeploy
    for f in /data/db/*.db /data/db/*.db-wal /data/db/*.db-shm; do
      if [ -e \"\$f\" ]; then cp -p \"\$f\" /data/db/predeploy/; fi
    done
    test -s /data/db/predeploy/app.db
    test -s /data/db/predeploy/auth.db
    printf '%s\n' '$for_image' > /data/db/predeploy/for-image"
}

restore_snapshot_for() {
  local failed_image="$1"
  log "Restoring the databases from the snapshot taken before $failed_image."
  in_app_volumes "set -e
    if [ ! -s /data/db/predeploy/app.db ] || [ ! -s /data/db/predeploy/auth.db ]; then
      echo 'No complete snapshot; leaving the databases as they are.'; exit 0
    fi
    if [ \"\$(cat /data/db/predeploy/for-image 2>/dev/null)\" != '$failed_image' ]; then
      echo 'The snapshot belongs to another deploy; leaving the databases as they are.'; exit 0
    fi
    rm -f /data/db/app.db /data/db/app.db-wal /data/db/app.db-shm \
          /data/db/auth.db /data/db/auth.db-wal /data/db/auth.db-shm
    for f in /data/db/predeploy/*.db*; do cp -p \"\$f\" /data/db/; done
    echo 'Databases restored.'"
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

do_rollback() {
  local failed_image target
  failed_image="$(env_image)"
  target="$(cat previous-image 2>/dev/null || true)"
  if [ -z "$target" ] || [ "$target" = "$failed_image" ]; then
    log "No earlier image to roll back to; leaving $failed_image in place."
    return 1
  fi

  log "Rolling back from $failed_image to $target."
  docker compose stop app
  set_env_image "$target"
  restore_snapshot_for "$failed_image"
  docker compose up -d --remove-orphans

  # The earlier image may predate /health, so wait for the sign-in page instead.
  if wait_until_up /account/login; then
    printf '%s\n' "$target" > current-image
    log "Rolled back to $target."
    return 0
  fi
  log "The earlier image did not come up either. Recent logs:"
  docker compose logs --tail 100 app || true
  return 1
}

do_deploy() {
  local new_image prev revision
  new_image="$(env_image)"
  [ -n "$new_image" ] || { log "APP_IMAGE is not set in .env."; exit 1; }
  revision="${new_image##*:}"

  prev="$(running_image)"
  # Re-running a deploy of the same image keeps the real rollback target.
  if [ -n "$prev" ] && [ "$prev" != "$new_image" ]; then
    printf '%s\n' "$prev" > previous-image
  fi

  log "Pulling $new_image."
  docker compose pull

  if [ -n "$prev" ]; then
    docker compose stop app
    if ! snapshot_databases "$new_image"; then
      log "The snapshot failed, so the deploy stops here. Restarting $prev."
      set_env_image "$prev"
      docker compose up -d --remove-orphans
      exit 1
    fi
  fi

  docker compose up -d --remove-orphans

  if wait_until_up "/health" "$revision"; then
    printf '%s\n' "$new_image" > current-image
    prune_images "$new_image" "$(cat previous-image 2>/dev/null || echo none)"
    docker compose ps
    return 0
  fi

  log "The new version did not report healthy. Recent logs:"
  docker compose logs --tail 100 app || true
  do_rollback || true
  exit 1
}

# Puts the set-aside data back after a reset that did not come up.
undo_reset() {
  log "Putting the data from before the reset back."
  docker compose stop app
  in_app_volumes "set -e
    # Only replace app.db when the set-aside copy exists: if setting aside failed
    # before app.db moved, the file in place is still the original.
    if [ -e /data/db/prereset/app.db ]; then
      rm -f /data/db/app.db /data/db/app.db-wal /data/db/app.db-shm
      for f in /data/db/prereset/app.db*; do mv \"\$f\" /data/db/; done
    fi
    if [ -d /data/uploads/prereset/mugshots ]; then
      rm -rf /data/uploads/mugshots
      mv /data/uploads/prereset/mugshots /data/uploads/mugshots
    fi"
  docker compose up -d --remove-orphans
  wait_until_up /health || true
}

do_reset() {
  local image
  image="$(env_image)"
  [ -n "$image" ] || { log "APP_IMAGE is not set in .env; nothing has been deployed here."; exit 1; }
  # The reset discards everything in app.db, which is only right for the public demo.
  if [ -f app.env ] && grep -qiE '^[[:space:]]*Demo__Enabled[[:space:]]*=[[:space:]]*"?false' app.env; then
    log "The demo is turned off in app.env (Demo__Enabled=false); not resetting."
    exit 1
  fi
  if ! probe /health >/dev/null; then
    log "The app is not healthy before the reset; not resetting, so there is a working state to return to."
    exit 1
  fi

  log "Resetting the demo data (image $image)."
  docker compose stop app
  if ! in_app_volumes "set -e
    rm -rf /data/db/prereset /data/uploads/prereset
    mkdir -p /data/db/prereset /data/uploads/prereset
    for f in /data/db/app.db /data/db/app.db-wal /data/db/app.db-shm; do
      if [ -e \"\$f\" ]; then mv \"\$f\" /data/db/prereset/; fi
    done
    if [ -d /data/uploads/mugshots ]; then mv /data/uploads/mugshots /data/uploads/prereset/mugshots; fi
    mkdir -p /data/uploads/mugshots"; then
    log "Could not set the data aside."
    undo_reset
    exit 1
  fi

  docker compose up -d --remove-orphans
  if wait_until_up /health; then
    log "Demo data reset to the seeded set."
    return 0
  fi

  log "The app did not come back healthy after the reset. Recent logs:"
  docker compose logs --tail 100 app || true
  undo_reset
  exit 1
}

case "${1:-}" in
  deploy)   do_deploy ;;
  rollback) do_rollback ;;
  reset)    do_reset ;;
  *) echo "usage: $0 deploy|rollback|reset" >&2; exit 2 ;;
esac
