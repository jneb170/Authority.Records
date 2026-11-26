#!/bin/bash
# The stand-in app (see the Dockerfile). It creates its records when they are missing, as the
# real app's migrations and seeder do, naming its revision in them, and otherwise leaves them
# alone. STUB_FAIL makes a version that breaks: "fail" marks the data, as a bad migration
# would, and never answers; "fresh" never answers when it had to create the records database
# (a seeder that fails after a reset).
set -euo pipefail
rev="${App__Revision:-unknown}"
kind="${DefaultDatabaseProvider,,}"
fail="${STUB_FAIL:-}"
created=0
say() { echo "stub-app $rev: $*"; }
pg() { psql -X -q -At -v ON_ERROR_STOP=1 "$@"; }

case "$kind" in
  sqlite)
    mkdir -p /data/db
    if [ ! -s /data/db/app.db ]; then echo "seeded by $rev" > /data/db/app.db; created=1; fi
    [ -s /data/db/auth.db ] || echo "accounts from $rev" > /data/db/auth.db
    if [ "$fail" = fail ]; then echo "broken by $rev" >> /data/db/app.db; fi
    ;;
  postgres)
    conn="${ConnectionStrings__PostgresAppConnection:?no PostgreSQL connection string}"
    export PGHOST=db PGUSER=authority
    PGPASSWORD="$(sed -n 's/.*Password=\([^;]*\).*/\1/p' <<<"$conn")"
    export PGPASSWORD
    for i in $(seq 1 60); do
      if pg -d postgres -c 'SELECT 1' >/dev/null 2>&1; then break; fi
      sleep 1
    done
    for db in authority_auth authority_app; do
      if [ "$(pg -d postgres -c "SELECT count(*) FROM pg_database WHERE datname = '$db'")" = 0 ]; then
        pg -d postgres -c "CREATE DATABASE $db"
        pg -d "$db" -c "CREATE TABLE note (text text NOT NULL)"
        pg -d "$db" -c "INSERT INTO note VALUES ('created by $rev')"
        [ "$db" = authority_app ] && created=1
      fi
    done
    # A table only this revision's schema has, as its migrations would add.
    pg -d authority_app -c "CREATE TABLE IF NOT EXISTS \"schema_$rev\" (id int)"
    if [ "$fail" = fail ]; then pg -d authority_app -c "INSERT INTO note VALUES ('broken by $rev')"; fi
    ;;
  *) say "unknown provider '$DefaultDatabaseProvider'"; exit 1 ;;
esac

if [ "$fail" = fail ] || { [ "$fail" = fresh ] && [ "$created" = 1 ]; }; then
  say "failing on purpose ($fail)"
  exec sleep infinity
fi

mkdir -p /www/account
printf '{"status":"Healthy","revision":"%s"}' "$rev" > /www/health
echo ok > /www/account/login
say "listening"
exec busybox httpd -f -p 8080 -h /www
