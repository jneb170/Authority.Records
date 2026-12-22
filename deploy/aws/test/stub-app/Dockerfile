# A stand-in for the app image, used only by deploy/aws/test-deploy.sh. It keeps its records
# the way the real image does, as far as deploy.sh can see: in the two PostgreSQL databases in
# the db container, created at startup as the app's role. It answers /health with its revision
# and /account/login, as the real app does. Built with PROVIDER=Sqlite it stands for an image
# from before the 1.6D cutover, which deploy.sh must refuse to start; it keeps nothing.
ARG BASE=mirror.gcr.io/library/postgres:16-bookworm
# The musl build: statically linked, so it runs on the Debian base whatever its glibc.
ARG BUSYBOX=mirror.gcr.io/library/busybox:1.37-musl
FROM ${BUSYBOX} AS busybox
FROM ${BASE}
COPY --from=busybox /bin/busybox /usr/local/bin/busybox
COPY stub-app.sh /usr/local/bin/stub-app
ARG PROVIDER=Postgres
ARG REVISION=unknown
ARG FAIL=
ENV DefaultDatabaseProvider=$PROVIDER \
    App__Revision=$REVISION \
    STUB_FAIL=$FAIL
# As the real image: the data directories belong to a non-root user, so new named volumes do too,
# and the snippets deploy.sh runs in one-off app containers run as that user. /data/db as the
# images before 1.6D PR 8 had it, for the compose file of the script before this one (the test's
# scenario 0), which still mounts the app-db volume there.
RUN mkdir -p /data/db /data/keys /data/uploads/mugshots /data/uploads/attachments /data/uploads/incoming /data/court-order-journal /www \
 && chmod 700 /data/uploads/attachments /data/uploads/incoming /data/court-order-journal \
 && chown -R 1654 /data /www
USER 1654
ENTRYPOINT ["/usr/local/bin/stub-app"]
