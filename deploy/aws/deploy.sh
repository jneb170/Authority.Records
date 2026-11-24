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
#   deploy.sh reset      Return the public demo to its seeded state: set app.db and the
#                        uploaded mugshots aside and restart, so migrations and the demo
#                        seeder build the dataset again (with dates relative to today).
#                        auth.db is kept, so accounts, passwords and MFA stay. If the app
#                        does not come back healthy, the set-aside files are put back.
#                        Run nightly by .github/workflows/demo-reset.yml.
#   deploy.sh undo-reset Put back the data the last reset set aside, discarding the reseeded
#                        data. The reset workflow calls this when its visitor check fails
#                        (for example, the app came up but the seeder did not fill app.db).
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
# /data/uploads/prereset, kept until the next reset or an undo-reset. The file
# /data/db/prereset/complete, written last and naming the image, marks a set-aside that
# finished. reset-undo-failed in this directory marks an undo that could not put the data
# back; resets refuse to run while it exists, so they never delete the only copy.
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

# Caddy. The workflow copies the Caddyfile next to this script, but `docker compose up -d`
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
  restore_caddyfile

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
  # A Caddyfile.rollback from an earlier deploy must not be restored by this one's rollback.
  rm -f Caddyfile.rollback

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
    reload_caddy
    docker compose ps
    return 0
  fi

  log "The new version did not report healthy. Recent logs:"
  docker compose logs --tail 100 app || true
  do_rollback || true
  exit 1
}

# Puts the data a reset set aside back, then always starts the app again, so a failure here
# never leaves the demo down. Works after a set-aside that stopped part way: only files with a
# set-aside copy are moved back, and the files in place are deleted first only when the
# set-aside finished (they are then the reseeded database, not originals that never moved).
undo_reset() {
  local status=0
  log "Putting the data from before the reset back."
  docker compose stop app || true
  if ! in_app_volumes "set -e
    if [ -e /data/db/prereset/complete ]; then
      rm -f /data/db/app.db /data/db/app.db-wal /data/db/app.db-shm
    fi
    for f in app.db app.db-wal app.db-shm; do
      if [ -e /data/db/prereset/\$f ]; then mv -f /data/db/prereset/\$f /data/db/\$f; fi
    done
    if [ -d /data/uploads/prereset/mugshots ]; then
      rm -rf /data/uploads/mugshots
      mv /data/uploads/prereset/mugshots /data/uploads/mugshots
    fi
    rm -f /data/db/prereset/complete"; then
    log "Putting the data back failed; the set-aside files are still in /data/db/prereset and /data/uploads/prereset."
    date -u +%FT%TZ > reset-undo-failed || true
    status=1
  fi
  docker compose up -d --remove-orphans || status=1
  wait_until_up /health || status=1
  return "$status"
}

# The workflow's undo after a reset whose visitor check failed. Acts only on a finished
# set-aside taken for the image now in .env, so it never puts back data from before a later
# deploy.
do_undo_reset() {
  local image marker
  image="$(env_image)"
  if ! marker="$(in_app_volumes "cat /data/db/prereset/complete 2>/dev/null || true" | tail -n 1)"; then
    log "Could not read /data/db/prereset/complete (the one-off app container failed); nothing was changed."
    exit 1
  fi
  if [ -z "$marker" ]; then
    log "No finished reset to undo."
    exit 1
  fi
  if [ "$marker" != "$image" ]; then
    log "The last reset was taken for $marker, not the running $image; not undoing it."
    exit 1
  fi
  undo_reset || exit 1
  log "Undid the reset."
}

# True when the running app's configuration turns the demo off, or when that cannot be
# read. Reads the environment of the running container, so every source compose merges
# counts (env_file, environment, override files), in either spelling of the key. Generous
# on purpose: a false positive only skips a reset, a false negative wipes a non-demo app.db.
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
  local image
  image="$(env_image)"
  [ -n "$image" ] || { log "APP_IMAGE is not set in .env; nothing has been deployed here."; exit 1; }
  # The reset discards everything in app.db, which is only right for the public demo.
  if demo_turned_off; then
    exit 1
  fi
  if ! probe /health >/dev/null; then
    log "The app is not healthy before the reset; not resetting, so there is a working state to return to."
    exit 1
  fi
  if [ -e reset-undo-failed ]; then
    log "An earlier undo could not put the data back (reset-undo-failed); not resetting, which would delete /data/db/prereset. Recover it by hand, then remove reset-undo-failed."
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
    mkdir -p /data/uploads/mugshots
    printf '%s\n' '$image' > /data/db/prereset/complete"; then
    log "Could not set the data aside."
    undo_reset || true
    exit 1
  fi

  # Guarded: under set -e a failed `up` would exit with the data set aside and the app down.
  if docker compose up -d --remove-orphans && wait_until_up /health; then
    log "Demo data reset to the seeded set."
    return 0
  fi

  log "The app did not come back healthy after the reset. Recent logs:"
  docker compose logs --tail 100 app || true
  undo_reset || true
  exit 1
}

case "${1:-}" in
  deploy)   do_deploy ;;
  rollback) do_rollback ;;
  reset)    do_reset ;;
  undo-reset) do_undo_reset ;;
  *) echo "usage: $0 deploy|rollback|reset|undo-reset" >&2; exit 2 ;;
esac
