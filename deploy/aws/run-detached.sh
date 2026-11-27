# Runs `deploy.sh <command>` on the host detached from the SSH session, streams its log, and
# exits with its status. Used by .github/workflows/demo-reset.yml (reset, undo-reset) and
# deploy.yml (rollback after a failed visitor check) as
#   ssh host "cd /opt/authority-records && bash -s reset" < deploy/aws/run-detached.sh
# setsid puts deploy.sh in its own session with no terminal, and its output goes to a file,
# so neither SIGHUP nor a broken pipe reaches it when the job is cancelled or times out.
# Stays in the repository (not copied to the host): it is sent over SSH on each run.
set -u
cmd="$1"
log="deploy-$cmd.log"
: > "$log"
setsid nohup bash ./deploy.sh "$cmd" > "$log" 2>&1 < /dev/null &
pid=$!
tail -n +1 -f --pid="$pid" "$log"
wait "$pid"
