# PostgreSQL and Npgsql in this codebase

## Contents

- [How to read this file](#how-to-read-this-file)
- [Where the change stands](#where-the-change-stands)
- [Where SQLite, SQL Server and PostgreSQL differ](#where-sqlite-sql-server-and-postgresql-differ)
- [Timestamps](#timestamps)
- [Case and sorting](#case-and-sorting)
- [Record numbers](#record-numbers)
- [The concurrency token](#the-concurrency-token)
- [Raw SQL](#raw-sql)
- [Migrations](#migrations)
- [What the in-memory SQLite tests hide](#what-the-in-memory-sqlite-tests-hide)
- [What each environment needs](#what-each-environment-needs)
- [Operating PostgreSQL on the demo host](#operating-postgresql-on-the-demo-host)
- [Not verified](#not-verified)

The plan, the order of the pull requests and the decisions are in
`Documents/specs/1.6D-postgresql.md`. This file holds the facts the plan rests on.

## How to read this file

Every statement carries one of these marks:

- **[code]** read in this repository on 2026-11-26 (`master` at `eeebddc`).
- **[run]** tried on 2026-11-26 in a scratch copy of the repository: PostgreSQL 16.15
  (Ubuntu package), `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.4, EF Core 10.0.15. The
  scratch copy was not committed; the pull requests in the specification build it
  properly.
- **[docs: page]** read on the page named.
- **[unverified]** believed, not checked. The documentation sites of PostgreSQL, Npgsql,
  Microsoft and GitHub could not be reached from the sprint's cloud sessions, so anything
  that could not be tried is in this group. Check it before relying on it, then change
  the mark.

When code changes make a statement untrue, correct it in the same pull request.

## Where the change stands

Since the specification's PR 6 (the cutover) production and the demo run PostgreSQL, with one
PostgreSQL migration set per context; since PR 7 the SQL Server provider is gone, and since PR 8
(which closed 1.6D) the account import and the deploy script's SQLite handling are too. Statements
below about "today", and the sections marked **[code]** on 2026-11-26, describe the state before
the cutover unless a paragraph here says what changed. Update this section as the PRs merge.

**PR 2 (#244).** The provider can be selected (`DefaultDatabaseProvider=Postgres`; the
spellings `PostgreSQL` and `Npgsql` are accepted too) with
`ConnectionStrings:PostgresAppConnection` and `PostgresAuthConnection`, and the model
builds for it: `DateTimeKindConvention` (called by both contexts),
`AppDbContext.ApplyPostgresOverrides` and `PostgresIndexFilters` (both deleted by PR 7). The `Run tests` step of
`Build & Test` runs `Infrastructure.IntegrationTests/Postgres` against the PostgreSQL
installed on the runner image, started by the composite action
`.github/actions/test-postgres`.

**PR 3.** The host starts on PostgreSQL: `PostgresDatabaseStartup` (called from `Program.cs`) waits up to
`Database:StartupWaitSeconds` (60) for the server, refuses two connection strings that name one database, then builds
each database with `EnsureCreated` while the PostgreSQL migration set is empty, and with `Migrate` once it exists
(refusing a database `EnsureCreated` built). Either way it then refuses a database that lacks a table or column of
the model (types and indexes are not compared). `Modules.Records.UI.Tests/Postgres` starts the real host there in
Production with the demo seeded and sweeps every list and search query; `scripts/run-local-demo.sh --postgres` runs
it locally, and the `PostgreSQL smoke` job (in `a11y.yml`) crawls every page on it and fails on a flagged page
(`SMOKE_STRICT=1`), on a failing deploy visitor check (`check-deploy.js`), or on any `fail:` or `crit:` line in the app's log. The charge search lower-cases both sides. A service that
lives as long as a Blazor circuit takes a context per call from `IApplicationDbContextFactory`: on PostgreSQL two calls
sharing one context throw (`Documents/architecture/infrastructure.md`).

**PR 4.** `LegacyAuthImport` (called by `PostgresDatabaseStartup` after the accounts database was built) copied the
accounts from the SQLite file named by `LegacyAuthImport:SqlitePath` (the `Dockerfile` set `/data/db/auth.db`) into
PostgreSQL, keeping every id, in one transaction, then moved the identity sequences past the copied ids. It ran only
when neither database held a row (the cutover, or a start after one whose import failed). PR 8 deleted it and its
setting. The accounts readers (`UserLookupService` and the directories)
take an accounts context per call (`AccountsContextLease`), since the home page's sections looked names up at once.

**Before PR 6: the shared-context sweep.** The administration services take a lease per call too, and the two charge
validators that read the database a context per validation. `Modules.Records.UI.Tests/Architecture/ScopedContextHolderTests`
reads the host's registrations and fails when a service keeps a context its scope's concurrent requests would share,
without needing PostgreSQL. The `PostgreSQL smoke` job (in `a11y.yml`) runs in the nightly run, on a push to master
that master-skip.py does not skip, and on a ready pull request that changes anything but docs and assistant
configuration.

**PR 6, the cutover.** The PostgreSQL migration sets exist (`Persistence/Migrations/Postgres`,
`…/Auth/Postgres`, from `InitialPostgres` and `InitialPostgresAuth`), and the SQLite and SQL Server sets are deleted.
The image sets `DefaultDatabaseProvider=Postgres`; `scripts/run-local-demo.sh` and the accessibility crawl run on
PostgreSQL only. `PostgresDatabaseStartup` migrates: it creates the database and the empty history table first, since
EF's migrator otherwise logs its probe of a missing history table as a failed command on every first start, and it
counts a database holding only that table as new, so a first migration that failed is tried again rather than taken for
one `EnsureCreated` built. On SQLite `Program.cs` builds the schema from the model (`EnsureCreated`), for the tests
only. `MigrationSetModelTests` guards the PostgreSQL sets. How to add a migration is in the runbook's "Migrations".

**PR 7, SQL Server retired.** Its provider branch, package (`Microsoft.EntityFrameworkCore.SqlServer`, and with it the
`System.Security.Cryptography.Pkcs` pin it needed), `SqlServerMigrationsAssembly`, the Development-only pending-migration
check that pointed at `scripts/update-db.ps1`, that script, `tools/Authority.Records.DataMigration`, the
`DefaultConnection` settings, the SQLite file defaults in `Shared.Infrastructure/appsettings.json` and the startup step
that created their folders are deleted. `DefaultDatabaseProvider=SqlServer`
is still refused with a message naming 1.6D. The entity configurations are written for PostgreSQL: `RecordNumber` is
`UseIdentityByDefaultColumn().HasIdentityOptions(startValue: …)`, index filters are PostgreSQL SQL (SQLite reads them
too), and a `RowVersion` a configuration mentions is `IsConcurrencyToken()`; `UseApplicationRowVersions` makes every
`RowVersion` an application-filled token on every provider. So `ApplyPostgresOverrides` and `PostgresIndexFilters` are
gone, and only `ApplySqliteOverrides` and `AssignSqliteRecordNumbers` remain, for the tests. The PostgreSQL model did
not change (`has-pending-model-changes` reported none, and a probe migration came out empty), so there is no migration:
the snapshot was regenerated by `dotnet ef` without the SQL Server annotations, and the same annotation lines were
removed from the existing designer files, whose `Up` and `Down` are untouched. `dotnet ef` refuses
`DefaultDatabaseProvider=Sqlite`, which has no migration set. `SqliteMigrationsAssembly` stays: without it a SQLite
test host would report the PostgreSQL migrations as pending. The audit writer's one retry, which covered a SQL Server
deadlock, now covers a PostgreSQL deadlock (`40P01`) or serialization failure (`40001`).

**PR 8, the close-out.** `LegacyAuthImport`, its tests and `LegacyAuthImport__SqlitePath` in the `Dockerfile` are
deleted. `deploy/aws/deploy.sh` handles PostgreSQL only: its snapshot, rollback, reset and undo no longer copy, restore
or set aside SQLite files, and every command refuses, before it stops anything, an image whose `DefaultDatabaseProvider`
is not PostgreSQL (one from before the cutover) and an undo of a SQLite reset; a deploy over such an app found running
replaces it and keeps the rollback target it had (normally the PostgreSQL image that ran before). The compose file no longer mounts
`app-db` in the app; the volume is kept, holding the SQLite files from before the cutover, until the owner deletes it
(the runbook's "Back up"). `test-deploy.sh` rehearses the first deploy of this script over a host the previous one set
up. One guard of the import stays for another reason: a records migration must insert no row
(`MigrationSetModelTests.The_records_migrations_insert_no_row`), because a reset records database must read as empty for
the audit chain heads to move to a new epoch (1.4 PR 5).

**PR 5 (built before PR 3).** The demo's compose file has a `db` container
(`postgres:16-bookworm`, volume `pg-data`, on an internal network only the app shares), and
`deploy/aws/deploy.sh` snapshots, rolls back and resets both SQLite files and PostgreSQL
databases, reading which one an image uses from its `DefaultDatabaseProvider`. The image
still selects SQLite, so the container runs empty. `deploy/aws/test-deploy.sh`
(`.github/workflows/deploy-script.yml`) rehearses every path with stand-in images.

**If a PostgreSQL test, or the model itself, fails on your pull request,** the message
names one of these:

- *A `DateTime` property is neither an instant nor a local value.* This one stops the
  model from building, so it shows in many tests at once, on SQLite too. Rename the
  property to end in `Utc` if it is a UTC instant, or add it to
  `DateTimeKindConvention.LocalNames` if it is an agency wall-clock time or a calendar
  date. It applies to `AuthDbContext` as well as `AppDbContext`, and to complex types.
- *A `DateTime` property already has a value conversion.* The convention would replace
  it. A `DateTime` stored as a `DateTime` needs none of its own; one stored as a number
  or text needs a decision in `DateTimeKindConvention`.
- *An index filter is written in SQL Server syntax* (`[Column]`, or a boolean compared
  with 0 or 1). Write it in the entity configuration in PostgreSQL SQL: identifiers in
  double quotes, `true` and `false` for booleans; SQLite reads the same. Then add its
  meaning to `EachPartialIndex_CoversTheRowsItIsMeantTo`.
- *An identity column that is not a key starts at 1.* Declare it as the existing
  `RecordNumber` columns are, with `UseIdentityByDefaultColumn()` and
  `HasIdentityOptions(startValue: …)`. For the SQLite tests, add it beside the others in
  both `AppDbContext.AssignSqliteRecordNumbers` and the `ValueGeneratedNever()` lines of
  `ApplySqliteOverrides`.
- *A column declares a SQL Server type* (`nvarchar(...)`, `datetime`, and so on). Remove
  the `HasColumnType`, or give the PostgreSQL type.

To run those tests locally, start a PostgreSQL (`service postgresql start` in a cloud
session), create a role that may create databases, and set `AUTHORITY_TEST_POSTGRES` to a
connection string with no database. A superuser, or a role in `pg_signal_backend`, drops
each test database at once; another role may have to wait a moment for an autovacuum
worker to leave it, which the fixture does. The tests that build only the model need no server.

## Where SQLite, SQL Server and PostgreSQL differ

| Topic | SQLite (the tests only, since PR 6) | SQL Server (retired: refused since PR 6, its code deleted by PR 7) | PostgreSQL (the demo and every deployment, since PR 6) | Files |
|---|---|---|---|---|
| Provider selection | `DefaultDatabaseProvider=Sqlite` | `SqlServer` and unknown values are refused, naming 1.6D **[code]** | `Postgres`, added by PR 2, and the default when unset since PR 6 **[code]** | `Shared.Infrastructure/Persistence/DatabaseProviderOptions.cs`, `DependencyInjection.cs` (`ConfigureProvider`), `AppDbContextFactory.cs`, `AuthDbContextFactory.cs` |
| Databases | Two files, `app.db` and `auth.db` **[code]** | One database for both contexts (`DefaultConnection`) **[code]** | Two databases, `authority_app` and `authority_auth` (specification, decision 2) | `Dockerfile`, `deploy/aws/docker-compose.yml` |
| Schema at startup | `EnsureCreated()` from the model; no migration set since PR 6 **[code]** | No migration set since PR 6 **[code]** | `PostgresDatabaseStartup`: creates a missing database and the empty history table, then `MigrateAsync()` on both contexts **[run]** | `Modules.Records.UI/Program.cs`, `Shared.Infrastructure/Persistence/PostgresDatabaseStartup.cs` |
| `RecordNumber` | Assigned in `AppDbContext.AssignSqliteRecordNumbers` from `MAX + 1` **[code]** | Identity column with a seed **[code]** | Identity column with its start value: copied from the SQL Server seed in `AppDbContext.ApplyPostgresOverrides` until PR 7, declared in each configuration (`HasIdentityOptions`) since **[run]** | `AppDbContext.cs`, `Persistence/Configurations/{Incident,Arrest,Citation,Name,Location,Narrative,PropertyItem,Vehicle,ProtectionOrder,Warrant}Configuration.cs` |
| `RowVersion` | `BLOB` concurrency token filled by `UpdateRowVersions()` **[code]** | `rowversion`, generated by the server **[code]** | `bytea` concurrency token filled by `UpdateRowVersions()` **[run]** | `AppDbContext.cs` |
| Filtered index SQL | Brackets are accepted, and so is the PostgreSQL form the configurations use since PR 7; the `IncidentNum` filter is dropped **[code]** | `[Column] = 0` **[code]** | Needs `"Column" = false`; the bracket form is a syntax error **[run]** | `IncidentConfiguration.cs`, `ChargeConfiguration.cs`, `InvolvementLinkConfigurationExtensions.cs`, `ReleaseConfigurations.cs` |
| `DateTime` | Stored as text, no check; the provider reads every value back as `Unspecified` **[code]** | `datetime2`, no check; the provider reads every value back as `Unspecified` **[unverified]** | Kind must match the column type or the save throws **[run]** | See [Timestamps](#timestamps). Since PR 2 `DateTimeKindConvention` gives an instant read through `AppDbContext` the kind `Utc` on every provider **[run]** |
| `=` on text | Case-sensitive **[unverified]** | Depends on the collation; the usual default ignores case **[unverified]** | Case-sensitive **[run]** | See [Case and sorting](#case-and-sorting) |
| `LIKE` | Ignores case for ASCII letters **[unverified]** | Follows the collation **[unverified]** | Case-sensitive; `ILIKE` ignores case **[run]** | `SearchChargesHandler.cs` lower-cases both sides |
| `ORDER BY` on text | By code point: `Adams, Baker, adams` **[unverified]** | By collation **[unverified]** | By the database's collation. ICU `en-US`: `adams, Adams, alvarez, Álvarez, baker, Baker`. `C`: `Adams, Baker, adams, alvarez, baker, Álvarez` **[run]** | List and search handlers |
| Writers at once | One **[unverified]** | Many | Many | Reason for the item |

Explicit SQL Server column types in the model: only `HasColumnType("datetime2")` on
`Incident.OccurredOn` and `IncidentReadModel.OccurredOn` **[code]**. PostgreSQL has no
such type and `CREATE TABLE` fails until it is cleared **[run]**. PR 7 deleted both, and
`PostgresModelTests.NoColumn_KeepsASqlServerType` fails for a new one.

With those corrections `EnsureCreated()` builds 78 tables for `AppDbContext`, and the
generated script contains 215 `timestamp with time zone`, 35 `bytea`, 6 identity and 4
`date` columns **[run]**.

Adding the Npgsql package beside the SQL Server and SQLite packages compiles without
ambiguous extension methods: `UseIdentityColumn(seed:, increment:)` still binds to SQL
Server's **[run]**. (PR 7 removed the SQL Server package; the configurations call Npgsql's
`UseIdentityByDefaultColumn` and `HasIdentityOptions`.)

## Timestamps

- Npgsql maps a `DateTime` property to `timestamp with time zone` by default **[run]**
  (all 215 columns came out that way).
- Saving a `DateTime` of kind `Unspecified` to such a column throws
  `Cannot write DateTime with Kind=Unspecified to PostgreSQL type 'timestamp with time
  zone', only UTC is supported` **[run]**.
- A `timestamp with time zone` value is read back as `DateTimeKind.Utc`, and a
  `timestamp without time zone` value as `Unspecified` **[run]**.
- The model's `DateTime` property names, with how many entity types declare each
  **[run]** (from `Model.GetEntityTypes()`):
  - End in `Utc`: 60 names, for example `LinkedAtUtc` (14), `CreatedAtUtc` (8),
    `RecordedAtUtc` (8), `LockedAtUtc` (6).
  - Instants without the suffix: `CreatedAt` (33), `ModifiedAt` (33), `OccurredOn` (2),
    `IncidentOccurredOn` (1). `OccurredOn` is UTC by
    `Documents/time-handling-decision.md` **[code]**.
  - Wall-clock times: `ArrestedAt` (2), `IssueDate` (2), `CourtAppearanceDateTime` (1)
    **[code]** (the time-handling decision).
  - Calendar dates held in a `DateTime`: `DateOfBirth` (7), `DeceasedDate` (4),
    `AffidavitSignedDate` (1) **[code]** (the time-handling decision); `InvolvedOn` (3,
    the date a person's age is worked out on), `FromDate` and `ToDate` (2 each, on
    `NameAddress` and `NameEmployer`), `EffectiveDate` (1, on `DatedHistoryEntry`: "Stored
    as a date; any time part is dropped") **[code]**.
- `AppDbContext`'s model has no `DateTimeOffset` properties **[run]**. `AuthDbContext`'s
  has three: `Agency.CreatedAtUtc`, `Jurisdiction.CreatedAtUtc` and Identity's
  `LockoutEnd` **[code]**. Npgsql accepts a `DateTimeOffset` only with a zero offset
  **[unverified]**; the seeder created a jurisdiction, an agency and users on PostgreSQL
  without error **[run]**.
- PostgreSQL keeps microseconds; .NET ticks are a tenth of that **[unverified]**. A
  value read back can differ from the one saved in its last digit.
- A convention that gives the first two groups a converter (write as UTC, read as `Utc`)
  and the last two a converter (write and read as `Unspecified`) plus the column type
  `timestamp without time zone`, applied on every provider:
  - lets a citation be saved and read on PostgreSQL with `CreatedAt` as `Utc` and
    `IssueDate` as `Unspecified` **[run]**;
  - passes all 4,667 existing tests on SQLite (Domain 1,168, Application 1,685, UI 1,122,
    Integration 691, Api 1) **[run]**;
  - leaves `dotnet ef migrations has-pending-model-changes` reporting no change for both
    contexts on both the SQLite and the SQL Server set **[run]**.
- `DateTime.UtcNow` inside a query becomes `now()` and `DateTime.Now` becomes
  `now()::timestamp` **[run]**. No query in the application, infrastructure or UI
  services uses either inside a query; every use is captured in a local first **[code]**
  (surveyed 2026-11-26). Keep it that way: a captured value goes through the column's
  converter, a translated `now()` does not.
- The round-trip format `ToString("O")` ends in `Z` for kind `Utc` and in nothing for
  `Unspecified` **[run]**. `CaseDisclosableItems.ActivityFingerprint` hashes that text and
  compares it with fingerprints stored on filings, so it now drops the kind first; a
  search on 2026-11-26 found no other place that stores or compares a timestamp's text
  **[code]**.
- `System.Text.Json` writes a `Utc` `DateTime` with a trailing `Z` and an `Unspecified`
  one without **[unverified]**. After the convention, API responses and new outbox
  payloads carry the `Z` for instants.
- The switch `Npgsql.EnableLegacyTimestampBehavior` would map every `DateTime` to
  `timestamp without time zone` and skip the kind checks **[unverified]**. It is not used:
  it is global, and it would store instants with no marker that they are UTC.

## Case and sorting

Surveyed 2026-11-26 across `Modules.Records.Application`, `Shared.Infrastructure`,
`Modules.Records.UI/Services`, `/Demo` and `/Api` **[code]**:

- **Lower-cased on both sides since 2026-11-26 (QA):** `Charges/Queries/SearchCharges/SearchChargesHandler.cs`
  (`EF.Functions.Like` on `StatuteCitation`, `OffenseName`, `UcrCode`, `ChargeLevel`,
  `CrimeAgainst`, `DpsOffenseCode`, `NibrsCandidateCodes`), whose `LIKE` used to rely on SQLite
  ignoring case. On PostgreSQL `'Assault' LIKE '%assault%'` is false and
  `lower('Assault') LIKE lower('%ASSAULT%')` is true **[run]**. The statute section and each word
  are escaped, so `_` and `%` match only themselves; `PostgresBehaviorTests` checks the case, both wildcards, and a section stored in capitals **[run]**, and
  `PostgresHostTests.TheChargeSearch_IgnoresCase_OnPostgres` searches in three cases through the API.
  The term is lower-cased A to Z only, as SQLite's `lower()` does, so a name such as "DAÑO"
  typed as stored still matches on SQLite. PostgreSQL's `lower()` follows the database's
  collation and folds Ñ too, so there "DAÑO" typed as stored does not match (only "daño"
  does): a gap for the cutover to close, for example by folding the term per provider
  **[run]**. A name stored with a lower-case non-ASCII letter ("daño") matches a term with
  that letter in capitals ("DAÑO") on neither.
- **Already lower-case both sides, so unchanged:** the list pages
  (`GetIncidentsPageHandler`, `GetArrestsPageHandler`, `GetCitationsPageHandler`,
  `GetLocationsPageHandler`), `SearchLocationsHandler` (since 1.12 PR 4a, through the list's filters) and `Names/Queries/SearchNames/NameSearchCriteria.cs`.
- **Compare against stored upper-case keys, so unchanged:** name matching
  (`NameMatchKeyReadModel`, `NameNickname`, `MatchNormalizer`) and every Identity lookup
  (`NormalizedEmail`, `NormalizedUserName`, the role's `NormalizedName`).
- **Use `string.Contains` with no normalisation:** `SearchIncidentsHandler.cs:38-41`, `Cases/Queries/GetCases/GetCasesQuery.cs:82`,
  `Admin/Queries/GetAuditLogs/AuditLogQueryExecutor.cs:132-136`. EF translates `Contains`
  to `instr` on SQLite, which is case-sensitive **[unverified]**, so these are believed
  to be case-sensitive on both databases. PR 3 checks one of them on both before deciding they
  need no change.
- **Exact equality on codes and keys** (picklist types and values, configuration keys,
  role names, charge `UcrCode` and `OffenseName`): case-sensitive on both.
- **No `string.Equals(…, StringComparison)` inside a query**, and no collation is set
  anywhere in the model.
- **Unique indexes that include text** are case-sensitive on both: `Incident.IncidentNum`,
  the two on `Charge`, `PicklistItem (PicklistType, Value)`, `PicklistSetting`,
  `AgencyConfiguration.Key`, `AgencyRole.RoleName`, `AgencySequenceCounter.CounterKey`,
  `CitationViolationFlag.Key`, `IncidentOffense.OffenseCode`, and the match-key and link
  indexes.
- `Modules.Records.UI/Demo/DemoVisitorAccounts.cs:158` compares ISO timestamp text with
  `string.Compare` inside a query. It depends on the collation ordering digits and
  punctuation as code points do; ICU `en-US` does for the characters involved
  **[unverified]**. PR 3 tests the visitor clean-up on PostgreSQL.
- 27 list and search queries sort by a text column in the database. On PostgreSQL the
  order follows the database collation (table above).

The rule from the specification: a query that should ignore case lower-cases both sides
itself. Such a predicate cannot use a plain index. That is acceptable at demo volumes;
item 1.14 adds indexes for search.

**Search indexes (roadmap 1.14 PR 2, migration `AddSearchIndexes`) [run]:** the model declares `pg_trgm`
(`HasPostgresExtension`, a trusted extension, so the database's owner creates it without being a superuser:
`PostgresSearchIndexTests` applies the migrations as such an owner) and trigram GIN indexes on the stored normal forms
(match keys `LastNameKey` and `FirstNameKey`, `VehiclePlate.Number`, the vehicle's `Vin` and owner-applied number, the
property item's `SerialNumber` and owner-applied number). The migration's hand-written SQL adds 15 trigram GIN indexes
on `lower("Column")` of the display text the search compares (`*_LowerTrgm`: names, location address, city and place
name, vehicle model, property make and model, incident, CFS, local, arrest and citation numbers, a case's incident
number); EF Core cannot
declare an index on an expression, so they are not in the model or the snapshot, `EnsureCreated` does not make them,
and they must be put back by hand if the migration is ever regenerated (its comment says so). Plain indexes serve the
rest: `(JurisdictionId, RecordNumber)` on the incident, arrest, citation, name and location read models, a match key's
date of birth and first-name Soundex, and `text_pattern_ops` on a location's ZIP code and street number (a plain B-tree
serves `LIKE 'x%'` only under the C collation). The search lowers a typed word with `SearchText.Lower`
(`ToLowerInvariant`), which folds every letter as `lower()` does under ICU `en-US` (checked on the database), not A to
Z only as the charge search's `LowerAscii` above, but for two context-sensitive cases ICU alone handles: a word-final
capital sigma (`lower()` gives ς, `Lower` σ) and a dotted capital I (`lower()` gives i and a combining dot, `Lower`
leaves İ), so a word holding either does not find a stored name that holds it in capitals (unless typed as ς, or
without the İ); both escape `%`, `_` and `\` through `SearchText.EscapeLike`. Rows
written after a GIN index is built wait in its pending list, which the planner prices as unindexed, until a `VACUUM` or
autovacuum's analyze moves them in; a manual `ANALYZE` alone does not. `PostgresSearchVolumeTests` shows the planner
choosing each index on its own for a selective term at 50,000 to 100,000 rows (`SearchVolumeFixture`), but the city's:
every city is shared by thousands of locations, and a word matching a tenth of a table is read faster without it.

`citext` and nondeterministic ICU collations are the two database-side alternatives. In
PostgreSQL 16 `LIKE` does not work with a nondeterministic collation **[unverified]**.
Neither can be exercised by the SQLite tests.

A database created by `CREATE DATABASE … TEMPLATE template0 LOCALE_PROVIDER icu ICU_LOCALE
'en-US'` works on the Ubuntu build of PostgreSQL 16 and records a collation version
**[run]**. The cloud sessions' cluster defaults to `C.UTF-8` **[run]**, so a database
created without those options sorts by code point there.

## Record numbers

- A test that inspects identity start values or other schema-only settings must read the
  design-time model (`context.GetService<IDesignTimeModel>().Model`). `DbContext.Model` is
  a trimmed copy for running queries and does not carry them **[run]**.

- Six aggregates have a `RecordNumber` that appears in URLs: seeds 10000 (incident,
  arrest, citation, name), 20000 (location), 30000 (narrative) **[code]**.
- On PostgreSQL the configurations' `UseIdentityColumn(seed, 1)` produces
  `bigint GENERATED BY DEFAULT AS IDENTITY` with no start value; adding
  `HasIdentityOptions(startValue: 10000)` produces `… (START WITH 10000)` **[run]**. Since
  PR 7 the configurations say `UseIdentityByDefaultColumn().HasIdentityOptions(startValue: …)`
  themselves, which gives the same model **[run]** (no pending model change).
- A seeded demo database then has incidents from 10000 and locations up to 20019
  **[run]**.
- `GENERATED BY DEFAULT` lets an insert supply a value, which the cutover's account import
  used and a future records import (3.2) will. An identity column does not move its sequence when a
  value is supplied **[unverified]**; an import must reset the sequence afterwards
  (`setval`). The auth tables with identity keys are the Identity claim tables; every
  "Explore the live demo" click inserts a user claim
  (`Modules.Records.UI/Demo/DemoVisitorAccounts.cs`) **[code]**.
- `SqliteRecordNumberRepair` renumbered rows left by an early SQLite default
  (`ABS(RANDOM())`); PR 6 deleted it with the SQLite demo. No such row can exist in a PostgreSQL database.
- A sequence can leave gaps (a rolled-back insert uses a value) **[unverified]**. Record
  numbers are identifiers, not a count; agency-facing numbers (`IncidentNum` and so on)
  come from `AgencySequenceCounter`, not from these columns **[code]**.

## The concurrency token

- `RowVersion` is a `byte[]` on `AggregateRoot` and on `AgencySequenceCounter`. A
  configuration that mentions it says `IsConcurrencyToken()` (since PR 7; SQL Server's
  `IsRowVersion()` before), and most do not mention it **[code]**.
  `AppDbContext.UseApplicationRowVersions` makes every `byte[]` property named
  `RowVersion` a concurrency token that is never generated, on every provider, so the
  tests and production check the same thing **[code]**.
- `AppDbContext.UpdateRowVersions()` sets a new GUID on every added or modified entity
  on every provider **[code]**.
- On PostgreSQL that treatment (not generated, concurrency token) works: the demo
  seeder and the browser crawl ran with it **[run]**. What Npgsql does with a `byte[]`
  configured as `IsRowVersion()` was not tried **[unverified]**; no configuration uses it.
- PostgreSQL's own row version, the `xmin` system column, is the alternative
  **[unverified]**. It is not used, so that the tests and production share one mechanism.

## Raw SQL

- Production code has none: no `FromSql`, `ExecuteSql`, `SqlQuery` or `CommandText`
  outside tests and `tools/` (deleted by PR 7) **[code]**. 49 `ExecuteUpdate` and `ExecuteDelete` calls are
  LINQ and ran on PostgreSQL where the seeder and crawl reach them **[run]**.
- Tests with SQLite-only SQL **[code]**: `Modules.Records.UI.Tests/Api/ApiTestHost.cs:152,196`
  (`upper(Id)`), `Infrastructure.IntegrationTests/Locks/LockTakeoverFlowTests.cs:485`,
  `Outbox/ClaimLease/OutboxClaimLeaseTests.cs:75-85` (a trigger),
  `Charges/ChargeStateMigrationTests.cs` and `Time/RecordTimeBackfillTests.cs`
  (`PRAGMA table_info`, bracketed identifiers). They stay on SQLite.
- Migrations with SQL in the SQLite set **[code]**: `AddCitationOffenseDetailsAndFlags`,
  `AddAuditAgencyId`, `ScrubSsnFromEventPayloads`, `AddChargeStatuteAndDpsCodes`,
  `AddCaseScreening`, `AddCaseFiling`, `AddChargeState`. Each updates rows that already
  exist; none inserts a row a fresh database needs. Neither context uses `HasData`.
- In a PostgreSQL migration, EF creates tables and columns with their exact names, so
  raw SQL must quote them (`"Incidents"."IsDeleted"`) and use `true` and `false`
  **[run]** (the generated script).
- **Triggers** (roadmap 1.11 PR 3a-2, D6) **[run]**: `AddEvidenceAppendOnlyTriggers` creates, from
  `Shared.Infrastructure/Persistence/Migrations/EvidenceAppendOnlyTriggers.cs`, a PL/pgSQL function per table and
  row and statement triggers raising SQLSTATE `23001`: `EvidenceCustodyEvents` refuses `UPDATE`, `DELETE` and
  `TRUNCATE`, `EvidenceItems` refuses `DELETE` and `TRUNCATE` (also when another table's `TRUNCATE … CASCADE` reaches
  them). They exist only in a database built by the migrations: `EnsureCreated` (the SQLite tests, and PostgreSQL tests
  that use it) builds none, so a test that needs them migrates (`PostgresEvidenceAppendOnlyTests`). The helper is frozen
  once a migration that calls it has shipped: a change is a new method. They stop no reset, snapshot or restore (each
  drops or copies whole databases) and no PostgreSQL test (each creates a database of its own).

## Migrations

- The sets on 2026-11-26 **[code]** (PR 6 replaced them with the two PostgreSQL sets): `Persistence/Migrations/Sqlite` (32 migrations),
  `Persistence/Migrations/SqlServer` (35), the older `Migrations/SqlServer` (31, and the
  live SQL Server snapshot), `Persistence/Migrations/Auth/Sqlite` (1) and
  `Auth/SqlServer` (2). `NamespaceFilteredMigrationsAssembly` picks a set by the last
  part of its namespace.
- Generating a PostgreSQL migration works with no database:
  `DefaultDatabaseProvider=Postgres dotnet ef migrations add InitialPostgres --context
  AppDbContext --output-dir Persistence/Migrations/Postgres --namespace
  Shared.Infrastructure.Persistence.Migrations.Postgres`, run in `Shared.Infrastructure`
  with the two PostgreSQL connection strings set in the environment (any value), and the
  same for `AuthDbContext` with `Auth/Postgres` **[run]**. The app migration is about
  3,600 lines.
- **Pitfall.** While another set exists, that command does not create a snapshot in the
  new folder. It overwrote `Migrations/SqlServer/AppDbContextModelSnapshot.cs` and
  `Persistence/Migrations/Auth/Sqlite/AuthDbContextModelSnapshot.cs` with the PostgreSQL
  model **[run]**. Delete the old sets first, then generate.
- `dotnet ef database update` applied both migrations to a server with neither database
  and created them **[run]**. `has-pending-model-changes` then reported none **[run]**.
- `Database.HasPendingModelChanges()` runs without a connection **[run]**, so a test can
  guard the set.
- `GET /health/ready` reports pending migrations through `GetPendingMigrationsAsync` on
  both contexts **[code]** (`Modules.Records.UI/Endpoints/HealthEndpoints.cs:166`); that
  needs no change.
- `MigrateAsync()` in EF Core 9 and later refuses to run when the model has changes the
  set does not cover **[unverified]**, and nothing in the repository turns that warning
  off **[code]**. So a missing migration stops the app at startup instead of failing
  later (the guard test catches it first), and a migration set that has fallen behind the
  model cannot be brought back by reverting: see "The cutover's gates" in the
  specification.
- The expand-and-contract rules in the runbook still apply. Two of SQLite's limits go
  away: PostgreSQL alters and drops columns in place, and most schema changes run inside
  the migration's transaction **[unverified]**.

## What the in-memory SQLite tests hide

The existing suites build a SQLite schema with `EnsureCreated()` and cannot see:

1. A `DateTime` saved with the wrong kind. SQLite stores any kind. The convention's
   classification test narrows this; only a PostgreSQL test proves a save.
2. Index filter SQL and column types PostgreSQL rejects.
3. Case in `LIKE`, and the order of mixed-case or accented text.
4. Identity behaviour: start values, and what happens when a value is supplied.
5. The migration set itself. `EnsureCreated()` builds from the model, so a missing or
   wrong migration passes every SQLite test. Today three classes do run the SQLite
   migrations (`ChargeStateMigrationTests`, `RecordTimeBackfillTests`,
   `ReadinessEndpointTests`), and `ApiTestHost` starts the real host, which migrates
   **[code]**.
6. Concurrency. SQLite allows one writer, so two saves never overlap. On PostgreSQL the
   outbox claim, the sequence counter and record locks meet real concurrent writers. The
   code already uses optimistic tokens and claim leases **[code]**; nothing was load
   tested **[unverified]**.
7. Transaction behaviour. In PostgreSQL a failed statement aborts its transaction until
   rollback **[unverified]**; code that catches a database error and keeps using the same
   transaction would fail. None was seen in the seeder or crawl **[run]**.
8. Text length. PostgreSQL enforces `character varying(n)` (293 such columns) **[run]**
   (the generated script); SQLite ignores the length **[unverified]**. A value longer than
   its `HasMaxLength` saves in tests and fails in production. Validators are the
   defence.
9. Precision. PostgreSQL keeps microseconds; SQLite keeps all seven digits of a .NET
   tick. A value that is hashed, compared or used as a key both before it is saved and
   after it is read back (`DateTime.UtcNow` has sub-microsecond digits) matches on
   SQLite and not on PostgreSQL. `CaseDisclosableItems.ActivityFingerprint` hashes
   `PerformedOnUtc` and `StruckOnUtc`. Its only caller, `CaseDisclosableItems.ReadAsync`,
   takes it from rows read back from the database without tracking, so within one
   database the stored and the recomputed fingerprint see the same digits **[code]**.
   A new caller that fingerprints an entity before it is saved would break that on
   PostgreSQL only. For the same reason, anything that moves existing records from
   SQLite into PostgreSQL (the plan moves none; a legacy import, 3.2, might) must
   recompute the fingerprints stored on filings, or every disclosed activity will show
   as changed since it was sent.

## What each environment needs

| Environment | Today **[code]** | After the item |
|---|---|---|
| CI, `Build & Test` (`.github/workflows/deploy.yml`) | Runs every test project on in-memory SQLite; no services | The runner image's own PostgreSQL, started by `.github/actions/test-postgres` (nothing is pulled), and `AUTHORITY_TEST_POSTGRES`; the same job, so the required check keeps its name |
| CI, accessibility crawl (`.github/workflows/a11y.yml`) | `scripts/run-local-demo.sh --fresh`, SQLite files | The same script on PostgreSQL, started by the same action, with `DEMO_POSTGRES` |
| `scripts/run-local-demo.sh` | Publishes, sets the `Dockerfile`'s environment by hand, SQLite files under `DEMO_WORK_DIR/data/db`; `--fresh` deletes them | Uses `DEMO_POSTGRES` or the machine's cluster; `--fresh` drops and re-creates two databases |
| Cloud session | .NET SDK from the environment's setup script or the script above | PostgreSQL 16 is already installed and stopped in the image used on 2026-11-26: `pg_lsclusters` shows `16 main … down`, and `service postgresql start` starts it **[run]**. Whether every environment's image has it is **[unverified]**, so the script installs it when missing |
| `Dockerfile` | `DefaultDatabaseProvider=Sqlite` and two SQLite connection strings | `DefaultDatabaseProvider=Postgres`; connection strings come from `postgres.env` on the host |
| `deploy/aws/docker-compose.yml` | Since PR 5: `app`, `db` and `caddy`; volumes `app-db`, `app-keys`, `app-uploads`, `caddy-data`, `caddy-config` and `pg-data`; `db` only on the internal network `data` with `app` | Since PR 8 the app no longer mounts `app-db`; the volume stays declared, holding the pre-cutover SQLite files until the owner deletes it |
| `deploy/aws/deploy.sh` | Since PR 5: both kinds (specification, section 8). Snapshot copies the SQLite files that exist and each PostgreSQL database that exists; rollback restores the target image's storage; reset sets aside `app.db` or `authority_app`; markers `predeploy-for`, `predeploy-postgres`, `prereset-complete` beside the script **[run]** (`deploy/aws/test-deploy.sh`) | PostgreSQL only since PR 8: an image that is not a PostgreSQL one is refused before anything is stopped; the markers keep their format **[run]** (`deploy/aws/test-deploy.sh`) |
| Nightly reset (`.github/workflows/demo-reset.yml`) | Runs the `deploy.sh` **already on the host** through `run-detached.sh` from `master`; the undo step's quote was fixed in PR 2. Since PR 5 the reset reads the image from the running container and sets `.env` back to it, and a failed pull puts `.env` back | Unchanged |
| Development (`dotnet run`) | SQLite files from `appsettings.Development.defaults.json`; SQL Server is the default in `Shared.Infrastructure/appsettings.json` (PR 6 made PostgreSQL the default; PR 7 deleted the SQL Server settings) | PostgreSQL through user secrets or environment variables |

**JIT is off for the app's sessions** (`DatabaseProviderResolver.WithoutJit`, 1.17 PR 6a): the connection adds `-c jit=off` to its `Options`,
unless the connection string's own `Options` name `jit`. With `Options` in the connection, Npgsql passes over the `PGOPTIONS` environment
variable: put what it would set in the connection string's `Options`. The visibility tests make a list's estimated cost cross the JIT thresholds at a few
thousand rows, and compiling took seconds where the reading takes 40 ms **[run]**. A pooler between the app and the server may refuse a
startup option: PgBouncer passes over it with `ignore_startup_parameters = options`, and the role then needs `jit = off` **[unverified]**.

The app started in the Production configuration on PostgreSQL with `EnsureCreated()`,
seeded the demo agency, answered `/health` as healthy, and `scripts/demo-browser/smoke.js`
passed every page at both widths, flagging only its deliberate 404 **[run]**. The log
showed one `ObjectDisposedException` on a disposed `AppDbContext` during the crawl. Its cause
(development plan D3, 29 November): Blazor disposed a closing circuit's scope, and the records
contexts of the requests still running in it, without waiting for them; closing tabs during
their loads also broke Npgsql's reads (stream and message errors) **[run]**. A closing circuit now
waits for its running requests first (`CircuitRequests`, see `Documents/architecture/infrastructure.md`); 900 tab closes
then logged no error **[run]**. The same error came back intermittently right after a fresh start (7 December): a
not-found page, re-executed for a 404 in a scope of its own, returned while the layout's
maintenance notice was still reading, and ASP.NET Core disposed that scope under it. Every HTTP
request's scope now waits for its running requests as well (`RequestScopeDrainMiddleware`, see
`Documents/architecture/infrastructure.md`).

## Operating PostgreSQL on the demo host

For the design see the specification, section 8. Facts it relies on:

- `CREATE DATABASE x TEMPLATE y` fails with `source database "y" is being accessed by
  other users` while any session is connected to `y` **[run]**.
- `ALTER DATABASE y RENAME TO z` fails the same way **[run]**.
- `DROP DATABASE y WITH (FORCE)` ends the sessions and drops it **[run]**.
- The official image applies `POSTGRES_USER`, `POSTGRES_PASSWORD`, `POSTGRES_DB` and
  `POSTGRES_INITDB_ARGS` only when the data directory is empty; `POSTGRES_USER` is a
  superuser; connections over the Unix socket inside the container use `trust`
  authentication **[docs: hub.docker.com/_/postgres]**.
- The Alpine variants support ICU locales from PostgreSQL 15
  **[docs: hub.docker.com/_/postgres]**. The Debian image is used anyway.
- Defaults on the Ubuntu package: `shared_buffers` 128 MB, `max_connections` 100
  **[run]**. Npgsql's default pool limit is 100 connections per connection string
  **[unverified]**; the demo sets it lower than the server's limit.
- Memory on the 2 GB instance has not been measured **[unverified]**. `deploy.sh` prints
  it after each deploy.
- `ALTER DATABASE … RENAME` runs inside a transaction block, so two renames commit
  together; `CREATE DATABASE` and `DROP DATABASE` do not **[run]** (16.16). `deploy.sh`
  swaps a database and its copy that way.
- A database made by `CREATE DATABASE … TEMPLATE` belongs to the role that ran it, unless
  `OWNER` says otherwise. Since PostgreSQL 15 the `public` schema belongs to the database's
  owner (`pg_database_owner`), so a copy made by the superuser and renamed into place would
  stop the app's role creating tables. `deploy.sh` copies with the original's owner
  **[run]**. Database-level grants (`datacl`, such as a `REVOKE CONNECT … FROM PUBLIC`) and
  `ALTER DATABASE … SET` settings are not copied by the template, so a restore loses them
  **[run]** (PR 5's access review). Nothing sets either today; whoever adds one (1.6I) must
  reapply it after a restore.
- The image's `pg_hba.conf` trusts the socket and `127.0.0.1` inside the container and asks
  every other address for a password (`scram-sha-256`) **[run]**. With the superuser's
  password set to `NULL`, it cannot sign in from another container at all **[run]**
  (`test-deploy.sh` checks it from the data network).
- During its first start the image runs a temporary server on the socket only; a socket
  `pg_isready` can pass before the real server listens. `deploy.sh` and the compose health
  check ask over TCP **[run]**.
- `--locale-provider=icu --icu-locale=en-US` in `POSTGRES_INITDB_ARGS` gives `template1`
  and every database created later `datlocprovider = i`, `daticulocale = en-US` **[run]**.
- An anonymous pull of `public.ecr.aws/docker/library/postgres:16-bookworm` from a cloud
  session was refused with "Data limit exceeded" and worked again twenty minutes later
  **[run]**; Docker Hub answered 429 to the same session. `mirror.gcr.io/library/…` served
  the same official images both times. `test-deploy.sh` falls back to it.
- A consistent backup of a running server is `pg_dump -Fc` per database
  **[unverified]**; unlike SQLite it needs no stop and no special handling of
  write-ahead files. The runbook's "Back up" and "Restore" sections describe it.

## Not verified

Collected here so the next session can clear them. None blocks PR 2.

1. PostgreSQL 16's end-of-support date.
2. The Npgsql documentation's own statement of the `DateTime` kind rules. The behaviour
   itself was run.
3. That `Migrate` refuses to run with pending model changes.
4. `LIKE` with nondeterministic collations in PostgreSQL 16.
5. SQLite's and SQL Server's comparison and sort rules, as stated in the table.
6. Npgsql's default pool size and timeouts.
7. (Settled by PR 2's CI runs. A `services:` PostgreSQL container is reachable from the
   job on `localhost` at the mapped port, but an anonymous pull from ECR Public can be
   refused on a GitHub runner with "Data limit exceeded", so CI uses the PostgreSQL
   installed on the runner image instead (`.github/actions/test-postgres`). The demo
   host pulls from ECR Public from its own address and does not share the runners'
   quota.)
8. (Settled in PR 2: the four names marked in [Timestamps](#timestamps) were checked
   against their entities and are calendar dates.)
9. Memory use of the database container beside the app on the host.
