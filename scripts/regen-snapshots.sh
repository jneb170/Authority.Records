#!/usr/bin/env bash
# Regenerates web/openapi/v1.json, the committed OpenAPI snapshot, from the live document
# (OpenApiSnapshotTests with UPDATE_OPENAPI_SNAPSHOT=1). Run it after changing a route, a parameter
# or a contract, and again after merging origin/master when v1.json conflicts: rerun this script,
# never hand-merge the file. Idempotent: a second run leaves the tree unchanged.
#
# The TypeScript types (web/src/api/schema.gen.ts) are not committed: `npm run gen:api` makes them
# from v1.json on every web build and test, so there is nothing more to regenerate here.
#
# It does NOT regenerate the EF model snapshots (AppDbContextModelSnapshot.cs,
# AuthDbContextModelSnapshot.cs). A snapshot conflict is fixed by merging origin/master and
# regenerating the migration per the "Migrations" section of
# .claude/skills/production-operations/references/runbook.md.
set -euo pipefail
cd "$(dirname "$0")/.."

UPDATE_OPENAPI_SNAPSHOT=1 dotnet test ./Modules.Records.UI.Tests/Modules.Records.UI.Tests.csproj \
  -c Release --filter "FullyQualifiedName~OpenApiSnapshotTests" "$@"

git status --short -- web/openapi/v1.json
