# The deploy files before roadmap 1.6D PR 5

`deploy.sh` and `docker-compose.yml` exactly as `master` had them at 52248ef, before PR 5
(#281) added the PostgreSQL container. `deploy/aws/test-deploy.sh` deploys with them first, so
the first deploy of the new script is rehearsed over the state the old one leaves on the host
(an app container with no `data` network, the old snapshot and reset markers on the volume, no
kept compose file). Never deployed; delete this folder with the SQLite handling in PR 8.
