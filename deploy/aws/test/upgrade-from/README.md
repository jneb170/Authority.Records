# The deploy files before roadmap 1.6D PR 8

`deploy.sh` and `docker-compose.yml` exactly as `master` had them at 81cb0db, before 1.6D PR 8
removed the SQLite handling and the app's `app-db` mount: the files the demo host runs until the
first deploy after PR 8. `deploy/aws/test-deploy.sh` deploys and resets with them first, so the
first deploy of the new script, and a rollback from it, are rehearsed over the state the old one
leaves on the host (its snapshot record, its reset marker, its kept compose file, an app that
still mounts `app-db`). Never deployed from here.

When a later change to `deploy.sh` must be rehearsed over the state of the one before it, replace
these two files with `master`'s at that change's base and say so here; when none needs it any more,
delete this folder and scenario 0 of the test.
