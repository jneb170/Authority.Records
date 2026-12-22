# syntax=docker/dockerfile:1
#
# Container image for the Blazor Server UI host (Modules.Records.UI).
# Built and pushed to GHCR by .github/workflows/deploy.yml and run on the AWS
# Lightsail instance via deploy/aws/docker-compose.yml.

# ── Front end ────────────────────────────────────────────────────────────────
# The React app in web/ (Documents/specs/frontend-shell.md), built into the UI project's wwwroot/app/ and served at
# /app/ by the .NET host. Node is pinned to an exact release.
FROM node:22.23.5-bookworm-slim AS web
WORKDIR /src/web
COPY web/package.json web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY web/ ./
RUN mkdir -p ../Modules.Records.UI/wwwroot && npm run build \
 && test -f ../Modules.Records.UI/wwwroot/app/index.html

# ── Build ────────────────────────────────────────────────────────────────────
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore first, using only the project files, so the restore layer is cached
# until a project or package reference changes.
COPY global.json ./
COPY Modules.Records.Domain/Modules.Records.Domain.csproj           Modules.Records.Domain/
COPY Modules.Records.Application/Modules.Records.Application.csproj Modules.Records.Application/
COPY Shared.Infrastructure/Shared.Infrastructure.csproj             Shared.Infrastructure/
COPY Modules.Records.UI/Modules.Records.UI.csproj                   Modules.Records.UI/
RUN dotnet restore Modules.Records.UI/Modules.Records.UI.csproj

COPY Modules.Records.Domain/      Modules.Records.Domain/
COPY Modules.Records.Application/ Modules.Records.Application/
COPY Shared.Infrastructure/       Shared.Infrastructure/
COPY Modules.Records.UI/          Modules.Records.UI/
# The built React app, before publish, so it ships as ordinary static web assets.
COPY --from=web /src/Modules.Records.UI/wwwroot/app/ Modules.Records.UI/wwwroot/app/
# Charge catalog files the UI project links into its output (SeedData/) for the demo
# seeder and the Test Data page: the per-state charge seeds and the Texas DPS offense code list.
COPY Documents/charges.*.json     Documents/
COPY Documents/dps/               Documents/dps/
RUN dotnet publish Modules.Records.UI/Modules.Records.UI.csproj \
      -c Release -o /app/publish --no-restore /p:UseAppHost=false
# Fail the build if the Blazor script is missing. Without it the site renders but no
# button, form or map works (see RequiresAspNetWebAssets in Modules.Records.UI.csproj).
RUN test -f /app/publish/wwwroot/_framework/blazor.server.js \
 || { echo "ERROR: wwwroot/_framework/blazor.server.js missing from publish output" >&2; exit 1; }
# Fail the build if the React app is missing: /app/ would be a 404.
RUN test -f /app/publish/wwwroot/app/index.html \
 || { echo "ERROR: wwwroot/app/index.html (the React app) missing from publish output" >&2; exit 1; }

# ── Runtime ──────────────────────────────────────────────────────────────────
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .

# The records and the accounts are in PostgreSQL (roadmap 1.6D): the db container in
# deploy/aws/docker-compose.yml, with the connection strings in postgres.env on the host (deploy.sh writes it).
#
# Persistent state lives on Docker volumes mounted at these paths:
#   /data/keys            ASP.NET Core Data Protection keys (auth cookies, antiforgery)
#   /data/uploads         Uploaded files, outside the web root, served only by the authorized
#                         routes: mugshots (LocalMugshotStorageService, the /mugshots endpoint),
#                         attachments (LocalRecordFileStore, roadmap 1.8), and incoming/, the
#                         upload buffer on the same volume, so a stored upload is renamed, not copied.
#   /data/court-order-journal  Which records court orders removed (CourtOrderJournalFileStore, roadmap 1.20):
#                         ids only. On a volume of its own, so that neither a restored database nor
#                         the nightly reset takes it back.
# Creating them here, owned by the non-root user, means new named volumes inherit
# that ownership on first mount; on a volume that already exists the app creates them.
RUN mkdir -p /data/keys /data/uploads/mugshots /data/uploads/attachments /data/uploads/incoming /data/court-order-journal \
 && chmod 700 /data/uploads/attachments /data/uploads/incoming /data/court-order-journal \
 && chown -R "$APP_UID" /data

ENV ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_HTTP_PORTS=8080 \
    DefaultDatabaseProvider=Postgres \
    DataProtection__KeysPath=/data/keys \
    Mugshots__StoragePath=/data/uploads/mugshots \
    Attachments__StoragePath=/data/uploads/attachments \
    CourtOrders__JournalPath=/data/court-order-journal

# The commit the image was built from, reported by GET /health so the deploy can confirm
# the new version is the one answering. Last, so a new commit does not invalidate the
# layers above.
ARG SOURCE_REVISION=unknown
ENV App__Revision=$SOURCE_REVISION

USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Modules.Records.UI.dll"]
