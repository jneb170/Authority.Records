# Area map: deploying and hosting

**Checked at `a2a588cdc18e0ebfeca5a8eebb0e36f3c4cadd33` (master, 9 December 2026).** Line numbers drift; member names do not: `grep -n '<member>' <file>` and read about 60 lines from there. Update the ranges here in the PR that moves a member by more than a screen.

## What it covers

How the application is built into an image, deployed, started and checked, and the code roadmap 1.6I changes to run it on AWS: the pipeline, the Lightsail stack, the image, start-up (migrations and data steps), health, Data Protection keys, file storage, host settings, and the state that assumes one process. Specification `Documents/specs/1.6I-aws-platform.md` (decisions D1 to D31); its `## Progress` ticks only PR 1, so **nothing of 1.6I is built**: this is the demo's deployment as it stands. Terraform conventions: `.claude/skills/production-operations/references/terraform-aws.md`. Operating the demo: `.claude/skills/production-operations/references/runbook.md`.

Flow today: a manual or nightly run of `deploy.yml` → build and test → image to GHCR → `deploy.sh deploy` on the host over SSH (snapshot, start, wait for `/health` to report the commit, roll back by itself) → the visitor check from the runner. On start the app itself migrates, runs the data steps and seeds, then serves.

Not built (packets below): the infra tree, the two AWS workflows, the project Shared.Infrastructure.Aws, `Startup:Mode`, the `workers` check.

## Key types

The pipeline and the Lightsail stack:

| File | Lines | Members | What it is |
|---|---|---|---|
| `.github/workflows/deploy.yml` | 54-247 | `skip_all` (128), `run_all` (143), `DOCS_RE` (190), `OTHER_WORKFLOWS_RE` (191) | The `Changes` job: which jobs a change runs. A path it does not know (a new top-level folder) counts as .NET code and runs everything. |
| `.github/workflows/deploy.yml` | 577-594 | `SOURCE_REVISION` (592) | `Image build (no push)`: a PR that changes the image's inputs (the Dockerfile, `deploy/`, a project file) builds it. |
| `.github/workflows/deploy.yml` | 595-673 | `SOURCE_REVISION` (641) | `Publish Image`: to GHCR, tagged with the commit, from a manual or nightly run only. |
| `.github/workflows/deploy.yml` | 674-796 | `DEPLOY_DIR`, `SSH_TARGET`, `DEMO_BASE_URL` (777), `EXPECTED_REVISION` (778) | `Deploy to Lightsail`: environment `production`, one at a time; copies the stack, runs `deploy.sh deploy` detached, then the visitor check, and `deploy.sh rollback` if that fails. |
| `.github/workflows/nightly.yml` | 39-99 | `decide` (39), `check` (70), `reset` (94) | Did `master` move; the crawl; test and deploy; reset the demo. Off at present (the wrap-up's "Deploys"). |
| `.github/workflows/deploy-script.yml` | 15-47 | | Runs `deploy/aws/test-deploy.sh` on any change under `deploy/aws/`, drafts included. |
| `deploy/aws/deploy.sh` | 176-202 | `start_app` (176), `probe` (182), `wait_until_up` (188) | Start and wait: `/health` must report the expected commit. |
| `deploy/aws/deploy.sh` | 218-433 | `ensure_postgres_env` (218), `check_postgres_env` (279), `start_db` (378), `ensure_app_role` (416) | The credential files and the role `authority`, whose password is set from `postgres.env` on every deploy. 1.6I D19 is this, for a platform with no host. |
| `deploy/aws/deploy.sh` | 451-524 | `snapshot_postgres` (451), `restore_postgres` (485) | The pre-deploy copy of each database and its restore. |
| `deploy/aws/deploy.sh` | 651-826 | `do_rollback` (651), `finish_rollback` (696), `abandon_deploy` (721), `do_deploy` (734) | Deploy and its own rollback: the previous image against the restored snapshot. |
| `deploy/aws/deploy.sh` | 838-1030 | `set_aside` (838), `undo_reset` (864), `do_undo_reset` (914), `do_reset` (968) | The demo reset: an empty records database, the mugshots and the attachments' files set aside (an empty `0700` attachment directory in their place; the upload buffer left alone), the accounts kept. A token per reset keeps an undo to its own set-aside, and the reset marks the snapshot's records database absent, so a later rollback restores only the accounts. |
| `deploy/aws/docker-compose.yml` | 17-53 | `ASPNETCORE_FORWARDEDHEADERS_ENABLED` (26), `env_file` (27) | The app: forwarded headers trusted from the proxy, `app.env` and `postgres.env`, the keys, uploads and court order journal volumes. |
| `deploy/aws/docker-compose.yml` | 55-94 | `POSTGRES_INITDB_ARGS` (70) | PostgreSQL 16 with the ICU `en-US` locale, on a network only the app shares. |
| `deploy/aws/docker-compose.yml` | 96-116 | `SITE_ADDRESS` (106), `ACME_EMAIL` (107) | Caddy: TLS and the proxy (`deploy/aws/Caddyfile` sets HSTS). |

The image: `Dockerfile` lines 10-49 (the React build, restore by project file, publish, two checks that the scripts are there), 52-81 (the runtime stage, `/data/keys`, `/data/uploads` and `/data/court-order-journal`, the `ENV` block: `DefaultDatabaseProvider`, `DataProtection__KeysPath`, `Mugshots__StoragePath`, `Attachments__StoragePath`, `CourtOrders__JournalPath`), 83-89 (`App__Revision` from `SOURCE_REVISION`, the non-root user). A new project must be added to both `COPY` lists (lines 25-34).

Start-up, health and settings:

| File | Lines | Members | What it is |
|---|---|---|---|
| `Modules.Records.UI/Program.cs` | 40-44 | `CheckNoticeCommand` (43) | The one other way the image starts (roadmap 1.6 D32): `check-notice` answers and exits before anything is registered, so it migrates, writes and listens for nothing. 1.6I PR 2's prepare mode is the next. |
| `Modules.Records.UI/Setup/CheckNoticeCommand.cs` | 19-114 | `IsAskedFor` (46), `RunAsync` (48) | `check-notice --time --lead-hours`: whether the installation's notice covers a release's time, by exit code (0 to 5; the runbook has the table), read through `Shared.Infrastructure/Identity/InstallationNoticeReader.cs` from the accounts database alone. 1.6 PR 9 calls it. |
| `Modules.Records.UI/Program.cs` | 63-72 | `AddDataProtection` (69), `SetApplicationName` (70), `PersistKeysToFileSystem` (71) | Keys in a directory when `DataProtection:KeysPath` is set; the application name is set only in this branch. |
| `Modules.Records.UI/Program.cs` | 85-187 | `DemoNotices` (85, a visitor's first notifications, roadmap 4.4), `DemoRoleChoice` (86) and `DemoEntry` (87: the demo's sign-in and its roles, roadmap 0.1), `DemoVisitorCleanupService` (90), `AddSimulatedSystems` (93, 1G.0 PRs 10, 11 and 15a: the simulated dispatch system and jail with the keys they hold and their line to this host's own address, and their connectors: only where the demo is on), `AddDemoVisitUpkeep` (95, roadmap 0.1: the upkeep of the list of the demo's visits; with the demo off only the end of the ones past their year), `NameDuplicateScanService` (101), `CitationVehicleIndexerService` (107), `AddAttachmentOrphanSweeper` (111, roadmap 1.8 PR 3b), `OwnListCleaner` (117, roadmap 5.1 and 4.4: what is past its days on a user's own lists), `UserSessionSweeper` (120), `SignInThrottleRecorder` (122, roadmap 1.5 PR 7a: a row for each address and minute whose sign-in tries were refused), `RecordTimeBackfillService` (127), `OrganizationMatchKeyBackfillService` (132, roadmap 1.13 PR 3b: the organizations' match keys once, then a full duplicate scan), `LocationBackfillService` (136, roadmap 1.12 PR 3: the numbers of the locations' coordinates, read once from their text), `ReportFactsWorker` (142), `AreaWorker` (148, roadmap 1.12 PRs 5b and 6a: which area each location is in and each report was in, after `LocationBackfillService`'s fills), `NibrsSubmissionWorker` (154), `NibrsRecheckWorker` (161), `InboundMessageWorker` (173, 1G.0 PR 2), `InterfaceContentCleaner` (176), `AcceptanceWorker` (181, 1G.0 PR 5c, renamed in PR 23), `OutboundDeliveryWorker` (187, 1G.0 PR 12b) | Nineteen of the hosted services, each "in the one deployed host". |
| `Modules.Records.UI/Program.cs` | 260-302 | `AddRecordsHealthChecks` (260), `UseHsts` (298), `CanonicalHostRedirectMiddleware` (301) | Health registered; HSTS and the `www` redirect outside Development. An outside system's call (`/api/v1/systems`, 1G.0 PR 11) is never redirected, here or to https: its key would cross again in the clear. |
| `Modules.Records.UI/Program.cs` | 364-563 | `PrepareAsync` (382), `RecordNumberList` (392), `AuditIntegrityStartup` (394), `FieldKeyRing` (398), `LegacyMugshotUrlRepair` (402), `RecordRestrictionBackfill` (416), `NameDescriptorCopy` (424), `AcceptanceCarryOver` (467), `RetiredOrganizationPicklists` (487), `OrganizationPicklistDefaults` (493), `StrayRegionSettingRows` (504), `RunStartupMaintenanceAsync` (511), `SuperUserBootstrapper` (516), `DemoSeeder` (532) | **Everything that writes before `app.Run()`**: migrate, the list of record numbers in use (roadmap 3.10: brought up to date at every start; a failure stops the start), the audit epoch, the field key ring's first keys (or a replacement for a key it cannot read; 1G.0 PR 2), the once-only data steps (the last three, `OrganizationPicklistDefaults`, roadmap 1.13 D22: the new organization defaults for existing agencies, `FieldContactPicklistSeed`, roadmap 1.17: the field contact picklists for existing agencies, and `StrayRegionSettingRows`, roadmap 3.11: agency rows under the region's seven keys that no agency could have set, soft-deleted; a failure of this one stops the start), the steps that run at every start (`AcceptanceCarryOver`, roadmap 1G.0 PR 22: what the release before left of its checkbox for automatic acceptance, written only where it differs from the rules by kind, a failure logged and the start going on; `RetiredOrganizationPicklists`, roadmap 1.13 A2: it writes only where it finds a retired item on), maintenance, the first Super user, the demo seed (with the demo off, the shared demo account an earlier run left is made an ordinary one instead, roadmap 1.5 PR 7a). 1.6I PR 2 splits this: every one of these goes on its prepare list as a step that writes. |
| `Modules.Records.UI/Endpoints/HealthEndpoints.cs` | 33-103 | `Path` (35), `LivePath` (36), `ReadyPath` (37), `AddRecordsHealthChecks` (46), `MapRecordsHealthChecks` (62) | Three anonymous endpoints; bodies hold statuses, check names and the commit only. |
| `Modules.Records.UI/Endpoints/HealthEndpoints.cs` | 120-238 | `ReadinessOptions` (120), `DatabaseHealthCheck` (136), `PendingMigrationsHealthCheck` (163), `OutboxLagHealthCheck` (193) | `/health` runs the first; `/health/ready` all three and `RestoreHealthCheck` (232, 1.20 PR 4c: what the last check after a restore left for a person; `Degraded`, never `Unhealthy`). No other worker is checked. |
| `Modules.Records.UI/Endpoints/SecurityTxtEndpoints.cs` | 17-99 | `AddSecurityTxt` (22), `MapSecurityTxt` (28), `SecurityTxtOptions` (68) | `/.well-known/security.txt` (roadmap 1.6 D27), anonymous, from the host settings `Security:Contact` and `Security:PolicyUrl`; 404 without a contact; a value that is not an address is left out and logged as an error at the start, which goes on. |
| `Shared.Infrastructure/Persistence/PostgresDatabaseStartup.cs` | 34-79 | `PrepareAsync` (46) | Waits for the server, then both contexts; answers whether the records database is empty. |
| `Shared.Infrastructure/Persistence/PostgresDatabaseStartup.cs` | 235-348 | `CreateOrMigrateAsync` (235), `RequireTheModelsTablesAsync` (291) | Creates the database through EF (**no locale given**), migrates, then checks every table and column of the model. |
| `Shared.Infrastructure/Persistence/DatabaseProviderOptions.cs` | 24-64 | `DatabaseProviderResolver` (24), `ProviderConfigKey` (26), `PostgresAppConnectionStringName` (32), `PostgresAuthConnectionStringName` (35), `Resolve` (45), `GetConnectionString` (64) | The provider and the two connection-string settings. |
| `Modules.Records.UI/Setup/SuperUserBootstrapper.cs` | 26-33 | `EmailConfigKey` (26), `PasswordConfigKey` (27), `RunAsync` (33) | The first Super user from two settings, one a secret: its password is temporary (roadmap 1.5, D14), renewed at a start while unchanged and expired. |
| `Shared.Infrastructure/DependencyInjection.cs` | 49-94 | `AddDataProtection` (57), `AuditChainSealerService` (67), `AuditVerificationService` (68), `AuditRetentionService` (71), `AuditAlertService` (82), `RestrictedRefusalService` (94) | Data Protection for the audit key ring; five more hosted services. |
| `Shared.Infrastructure/DependencyInjection.cs` | 181-186 | `OutboxProcessor` (183), `RecordTimeZoneLogging` (186) | The outbox processor as a hosted service. |
| `Shared.Infrastructure/DependencyInjection.cs` | 198-208 | `OutboxCleanupProcessor` (207), `OutboxCleanupService` (208) | Deletes delivered outbox messages after 7 days, at the start and every six hours. `HostedServiceRegistrationTests` fails for a hosted service that is written and not registered. |
| `Shared.Infrastructure/Audit/Integrity/AuditKeyRing.cs` | 74-104 | `AuditKeyRingBase` (74), `ProtectorPurpose` (82), `ConfiguredSetting` (89), `Protector` (98) | Audit keys live in the accounts database, wrapped by Data Protection, unless the host configures one. |
| `Shared.Infrastructure/Audit/Integrity/AuditKeyRing.cs` | 398-431 | `AuditKeyRing` (398), `IntegrityKeySetting` (406) | `Audit:IntegrityKey`; `Audit:IdentifierKey` is in `AuditIdentifierTokenizer.cs`. |

Host settings that are secrets today: the two connection strings (`postgres.env`), `Bootstrap:SuperUserPassword`, `Demo:AdminPassword`, and the audit keys when configured. `deploy/aws/app.env.example` lists the rest.

Files:

| File | Lines | Members | What it is |
|---|---|---|---|
| `Modules.Records.Application/Abstractions/IMugshotStorageService.cs` | 3-21 | `SaveAsync`, `OpenReadAsync`, `DeleteAsync` | Mugshots' store; takes a `byte[]`. Mugshots move behind `IRecordFileStore` with 1.6I. |
| `Shared.Infrastructure/Mugshots/LocalMugshotStorageService.cs` | 18-119 | `SaveAsync` (36), `OpenReadAsync` (61), `DeleteAsync` (75), `ResolveUnderRoot` (104) | Disk, under `Mugshots:StoragePath`, keys that leave the root refused. |
| `Modules.Records.Application/Abstractions/IRecordFileStore.cs` | 15-40 | `PutAsync`, `OpenReadAsync`, `DeleteAsync`, `MoveAsync`, `ListOlderThanAsync` | The stream-based store (1.8 PR 2, D14): keys, never paths, no extensions; the one 1.6I implements on S3. |
| `Shared.Infrastructure/Attachments/LocalRecordFileStore.cs` | 14-197 | `PutAsync` (21), `TryTakeBufferedUpload` (131), `Resolve` (187), `RecordFileKeys` | Disk, under `Attachments:StoragePath` (`/data/uploads/attachments`): a temporary name renamed into place, a buffered upload renamed from the buffer, keys of a fixed character set that cannot leave the root, files `0600` and directories `0700`. |
| `Shared.Infrastructure/Attachments/RecordFileStoreOptions.cs`, `LocalAttachmentUploadBuffer.cs`, `AttachmentIncomingCleanup.cs`, `NoAttachmentScanner.cs` | all | `RecordFileStorePaths` (`Root`, `Incoming`), `HasKnownScanner` | The `Attachments` host section, the upload buffer beside the store, its start-up clean-up (files over a day old), and the scanner hook's default (D18; an unknown `Attachments:Scanner` stops start-up). The clean-up is a hosted service that deletes at start (local files only, never the database): 1.6I PR 2's prepare and serve modes must place it. |
| `Shared.Infrastructure/Attachments/AttachmentOrphanSweeper.cs`, `RecordFileQuarantine.cs` | all | `RunOnceAsync`, `InUseAsync`, `PutBackAsync`; `LeftoverKeyOf`, `DeleteWhereverAsync`, `HoldsAnywhereAsync` | Once a day, sets aside in a quarantine folder of the store the attachment files that no record names, and puts back those a record names again (1.8 PR 3b, D15); court orders look for a file in both places. The runbook, "Leftover attachment files". |
| `Shared.Infrastructure/DependencyInjection.cs` | 333-356 | `MugshotStorageOptions` (333), `LocalMugshotStorageService` (334), `RecordFileStoreOptions` (339), `AttachmentUploadOptions` (344), `LocalRecordFileStore` (353), `LocalOutputBuffer` (355) | Where a store is registered, and where a download made of a record's files is written before it is sent. |
| `Modules.Records.Application/Attachments/AttachmentUploadOptions.cs`, `Modules.Records.UI/Api/AttachmentApiEndpoints.cs`, `Modules.Records.UI/Api/AttachmentUploadReader.cs` | all | `MaxUploadMegabytes`, `MaxConcurrentUploads`, `UploadTimeoutSeconds`, `UploadLimiterPolicy` | The host's upload limits (1.8 PR 5, A6): the file size (default 100 MB), uploads at once for the host (default 8; two per user) and the time a body has to arrive (default 900 s, then 408), each validated at start-up; per process, like the other limiters. The multipart body is streamed into the buffer, never bound. |
| `Modules.Records.UI/Endpoints/MugshotEndpoints.cs` | 18-68 | `MapMugshotEndpoints` (18) | Images are served only through this authorized endpoint. |

State that assumes one process (1.6I PR 8):

| File | Lines | Members | What it is |
|---|---|---|---|
| `Shared.Infrastructure/Outbox/OutboxProcessor.cs` | 44-62 | `RecordProgress` (44), `ExecuteAsync` (46), `HasRecentActivity` (54) | Polls only while this process saw recent activity. |
| `Shared.Infrastructure/Maintenance/ApplicationActivityTracker.cs` | 3-30 | `HasRecentActivity` (11), `RecordActivity` (14) | Activity, in memory. |
| `Shared.Infrastructure/Outbox/OutboxProcessorStatus.cs` | 9-16 | `LastProgressUtc` (14), `RecordProgress` (16) | What readiness reads; the model for 1.6I D21's status of every worker. |
| `Modules.Records.Application/Roles/AgencyRolePermissions.cs` | 104-237 | `Invalidate` (138), `Lifetime` (209) | An agency's role permissions, cached five minutes, invalidated in this process only. |
| `Modules.Records.Application/ModuleAccess/AgencyModules.cs` | 60-110 | `Invalidate` (60), `Lifetime` (108) | The same for modules. |
| `Modules.Records.Application/Organization/UserOrganizationResolver.cs` | 72-72 | `Invalidate` (72) | The same for units and assignments. |
| `Modules.Records.UI/Api/RecordsApi.cs` | 47-80 | `AddRateLimiter` (47) | The search across indices' two at once per user (1.14 PR 4), an attachment's upload (1.8 PR 5) and a filing packet with its files (1.8 PR 7b), each by user and by host; a refusal worded by its policy (`RateLimitRefusal`). The limits on wrong sign-in tries, counted per process and per client address, are `Shared.Infrastructure/Identity/SignInThrottle.cs` (1.5 PR 7a). |
| `Shared.Infrastructure/Identity/AuditingSignInManager.cs` | 63-70 | `RevokedSessions` (68) | A static memory that only spares duplicate audit rows; the session row is the authority. |

## Entry points

- **Workflows**: `deploy.yml` (push, pull request, manual, called by the nightly), `nightly.yml`, `demo-reset.yml`, `demo-check.yml`, `deploy-script.yml`, `a11y.yml`. Actions: `.github/actions/lightsail-ssh/action.yml`, `.github/actions/test-postgres/action.yml`, `.github/actions/playwright-apt-cache/action.yml` (keeps the packages `playwright install --with-deps` downloads).
- **Where CI runs**: the repository variable `CI_RUNNER` sends a private repository's pull request and master-push jobs to self-hosted runners; deploys, resets and `publish-image` stay on GitHub's. What a self-hosted machine needs is in the note above `jobs:` in `deploy.yml`.
- **On the host**: `deploy.sh deploy`, `rollback`, `reset`, `undo-reset` (`deploy/aws/deploy.sh:1031-1037` (`do_deploy`, `do_rollback`, `do_reset`)), each under the host lock; `deploy/aws/run-detached.sh` for the reset and rollback.
- **HTTP**: `GET /health`, `/health/live`, `/health/ready` and `/.well-known/security.txt` (anonymous); `GET /mugshots/{id}` (signed in, `records.read`).
- **Checks from outside**: `scripts/demo-browser/check-deploy.js:23-179` (`expectedRevision`, `checkHealth`, `settleReact`, `reactProblem`, `printContents`, `checkVisitorFlow`), which takes the site from `DEMO_BASE_URL` (`scripts/demo-browser/lib.js`); `scripts/demo-browser/smoke.js`.
- **Locally**: `scripts/run-local-demo.sh` (lines 236 to 246 set the same settings the image does).
- **Host configuration** is read as environment variables with `__` for nesting; agency settings (`SettingsCatalog`) are a different thing and are not part of this area.

## Tests

- `Modules.Records.UI.Tests/Health/HealthEndpointTests.cs`, `Modules.Records.UI.Tests/Health/ReadinessEndpointTests.cs`.
- `Modules.Records.UI.Tests/Endpoints/SecurityTxtTests.cs`; `Modules.Records.UI.Tests/Setup/CheckNoticeCommandTests.cs` (each exit code, and the application started as a process) and `Infrastructure.IntegrationTests/Postgres/PostgresInstallationNoticeTests.cs`.
- `Infrastructure.IntegrationTests/Postgres/PostgresDatabaseStartupTests.cs`, `Infrastructure.IntegrationTests/Postgres/PostgresProviderWiringTests.cs`, `Infrastructure.IntegrationTests/Persistence/MigrationSetModelTests.cs`.
- `Infrastructure.IntegrationTests/Mugshots/LocalMugshotStorageServiceTests.cs`, `Modules.Records.UI.Tests/Mugshots/MugshotEndpointTests.cs`, `Modules.Records.UI.Tests/Api/MugshotApiTests.cs`.
- `Infrastructure.IntegrationTests/Attachments/LocalRecordFileStoreTests.cs` (the store, the buffer's rename and start-up clean-up, the scanner default, the host options), `AttachmentRegistrationTests.cs` (the wiring, the clean-up as a hosted service, start-up refusing a bad setting), `Modules.Records.Application.Tests/Attachments/AttachmentUploadTests.cs` and `RecordFileTypesTests.cs` (1.8 PR 2).
- `Infrastructure.IntegrationTests/Audit/Integrity/AuditIntegrityTests.cs` (the key ring and lost Data Protection keys).
- `deploy/aws/test-deploy.sh` with `deploy/aws/test/` (the deploy script against a throwaway compose project); `scripts/ci/test_master_skip.py`, `scripts/ci/test_draft_state.py` (the classifier's helpers).
- The real PostgreSQL tests run only with `AUTHORITY_TEST_POSTGRES` (`scripts/test-postgres.sh`); 1.6I gates its S3 tests the same way.

## Shared files

See "Shared files" and "Order between items" in `Documents/build-packets/README.md`.

- **`deploy/aws/`** is in five other packets (1.5 PR 3a, 4, 6a, 7a; 1.20 PR 4b). **No 1.6I PR edits it.**
- **`.github/workflows/deploy.yml`**: 1.6I PR 5 changes the classifier only (lines 119 to 247); 1.23 PR 2 and classic A0 touch other workflows.
- **`Modules.Records.UI/Program.cs`**: 1.6I PR 2 (the start-up block) and PR 4 (the Data Protection block, which 1.5 PR 5b also reads), against every PR that adds a data step there (1.12 PR 5, 1.13 PR 2 and 3a, 1.17 PR 2, 1.5 PR 5b, 1.3R PR 8b, 1.20 PR 4c's restore check) or registers a hosted service there (1.12 PR 3, 1.13 PR 3b, 1.15 PR 5, 1.9 PR 7). A data step added after PR 2 goes into the prepare list, not beside `app.Run()`.
- **`Shared.Infrastructure/DependencyInjection.cs`**: 1.6I PR 3, 4 and 8a, against any PR that registers a service (1.8 PR 2 among them).
- **`Dockerfile`**: 1.6I PR 4 (the new project, the RDS certificate bundle) against 1.8 PR 2 (the attachments path).
- **`Modules.Records.UI/Endpoints/HealthEndpoints.cs`**: 1.6I PR 3 and 8a, and 1.6 PR 6 (the scanner check).
- **1.20 PR 4b and 4c** keep a journal on a compose volume of its own (`app-court-orders`), check the databases against it at start-up, and delete files at both mugshot locations: on AWS the journal needs a home that outlives a task, and the delete is the S3 store's (1.6I, "Risks" and D23).
- **A hosted service added by another item** after 1.6I PR 3 reports to the worker status, and after PR 8a waits for leadership; the packets of 1.12 PR 3, 1.13 PR 3b, 1.15 PR 5 and 1.20 PR 4c name such services, 1.9 PR 7 added `CitationVehicleIndexerService` and 1.8 PR 3b `AttachmentOrphanSweeper` (two of it at once could move one file).

What the packets add (`Documents/build-packets/1.6I-*.md`):

- **PR 2**: `Startup:Mode`; a prepare run that exits; a serving start that writes nothing and refuses a database that is behind; the administrator connection and the ICU locale.
- **PR 3**: a status every worker reports to, and a `workers` check on `/health/ready`.
- **PR 4**: the AWS project; Data Protection keys in S3 (4a); the S3 file store and mugshots through it (4b, after 1.8 PR 2).
- **PR 5**: the foundation template, the Terraform skeleton and versions, `Infrastructure checks`, the classifier.
- **PR 6**: the five modules, both values files, the tests of both settings.
- **PR 7**: `AWS development`, the deploy script, the nightly teardown, the first build.
- **PR 8**: leadership for the workers and a shared activity stamp (8a); invalidation across tasks (8b).
- **PR 9**: the ClamAV scanner, moved to 1.6 as its PR 6 (`Documents/build-packets/1.6-pr6.md`).

## Review pack

- [ ] **The demo's pipeline is untouched.** A 1.6I diff holds no change under `deploy/aws/`, to the `publish-image` or `deploy` jobs, or to `nightly.yml`, `demo-reset.yml`, `demo-check.yml`. `deploy/aws/test-deploy.sh` is the test of the script itself.
- [ ] **Defaults are today's behaviour.** A new host setting (`Startup:Mode`, `DataProtection:Store`, `Files:Store`) changes nothing when unset; neither the `Dockerfile`'s `ENV` block nor `docker-compose.yml` sets it. Every existing start-up test passes unchanged: `PostgresDatabaseStartupTests.AFirstStart_MigratesBothDatabases_AndLogsNoError`.
- [ ] **`/health` keeps its contract**: 200 with the commit when both databases answer, 503 otherwise, nothing else in the body. `HealthEndpointTests.BothDatabasesReady_Returns200WithRevision`, `ReadinessEndpointTests.Health_KeepsItsContract_WhenReadinessFails`. `deploy.sh`, the visitor check and the uptime monitor depend on it.
- [ ] **Health bodies name no user, record, connection or exception.** `HealthEndpointTests.EmptyDatabase_Returns503WithoutDetails`, `ReadinessEndpointTests.Ready_NoDatabase_Returns503WithoutDetails`. A new check adds a name and a status, nothing more.
- [ ] **Liveness touches no database**: `ReadinessEndpointTests.Live_IsHealthy_WithoutTouchingTheDatabases`. It is what a load balancer checks (1.6I D20), so a database outage must not fail it.
- [ ] **Every migration lets the previous image run** (the runbook's "Migrations", rules 1 to 3). On AWS the old tasks serve through the prepare run and after a rollback, so the rule is the deploy's safety, not only the rollback's.
- [ ] **A migration inserts no row** and the set matches the model: `MigrationSetModelTests.The_records_migrations_insert_no_row`, `MigrationSetModelTests.The_records_migrations_match_the_model`.
- [ ] **Errors and logs name the setting, never the connection string**: `PostgresDatabaseStartupTests.AServerThatNeverAnswers_FailsAfterTheWait_NamingTheSettingAndNotTheValue`. The same holds for a bucket, a role and a secret's name against its value.
- [ ] **No secret in a tracked file**: no password, key or connection string with a password in the repository, a values file, a workflow, a plan output or Terraform state (`CLAUDE.md`; 1.6I D6, D25). An email address or an account id is not a secret but is not committed either: it is a stack parameter or an environment variable.
- [ ] **No stored AWS key anywhere.** A workflow gets AWS access only through OIDC, in a named GitHub environment; only the `AWS development` workflow names such an environment or asks for an identity token (a step of `Infrastructure checks` enforces it once 1.6I PR 5 merges; nothing does today, and no such workflow exists today); a session never holds a credential (1.6I D8, D9).
- [ ] **Run logs are public.** The repository is, so a workflow prints no plan in full, no account id, endpoint or bucket name unmasked, and uploads no plan or state. No test enforces it; a reviewer reads the workflow for it.
- [ ] **The key store and the accounts database share a lifetime.** Lost Data Protection keys retire the audit key and start a new epoch: `AuditIntegrityTests.Lost_data_protection_keys_start_a_new_key_and_epoch_and_the_old_rows_cannot_be_checked`. A change that can destroy, restore or reset one without the other says what happens to the audit trail (1.6I D22).
- [ ] **A stored file is reached only through the authorized endpoint, and a key cannot leave its root**: `MugshotEndpointTests.NotSignedIn_IsRejected`, `MugshotEndpointTests.UserFromOtherTenant_Gets404`, `LocalMugshotStorageServiceTests.KeysEscapingTheRoot_AreRefused`. A new store passes the same cases; a bucket is never public.
- [ ] **The databases use the ICU `en-US` locale** (`POSTGRES_INITDB_ARGS` in `docker-compose.yml`). Whatever creates a database elsewhere gives the locale itself (1.6I D16); no test enforces it today.
- [ ] **The client address is trusted only because of what stands in front.** The app trusts forwarded headers from anyone (`ASPNETCORE_FORWARDEDHEADERS_ENABLED`); the limits on wrong sign-in tries are keyed on that address. Anything that lets a client reach the app without the proxy or load balancer breaks them. `Authentication:RequireMfa=false` is honoured by the connection's own peer and the absence of proxy headers, never by that address alone (`SignInHostSettings.IsThisMachine`).
- [ ] **One process works each queue.** Until 1.6I PR 8a nothing runs two app processes against one database: no values file, compose file or workflow sets a count above one, and a deploy stops the old process before it starts the new one (`deploy.sh` does; on ECS the service's minimum healthy percent is 0, 1.6I D13). No test enforces it today; 1.6I PR 6's `dev_shape` will. After PR 8a, a new hosted service waits for leadership, which its architecture test enforces.
- [ ] **A serving process does not write at start** (after 1.6I PR 2, in `Serve` mode), and a prepare run starts no hosted service and opens no port.
- [ ] **Development is fictional data only** (CJIS SI-12; the roadmap's "the demo never holds real records"). No step copies data from another environment into development. A rule for the reviewer: no test can enforce it.
- [ ] **Cost stays held** (1.6I, "What it costs"): the development plan holds only what the allow-list names (the `dev_cost` test, by 1.6I PR 5 and 6; nothing before them), the budget exists before the first build, and the teardown still runs.
- [ ] **A broken deploy undoes itself.** On the demo `deploy.sh` rolls back when `/health` does not report the commit or the visitor check fails (`deploy/aws/test-deploy.sh`); on AWS the deploy script puts the previous revision back (1.6I D27), because the load balancer checks only liveness.
