using System.Diagnostics;
using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Search;
using Npgsql;
using Shared.Infrastructure.Persistence;
using Xunit.Abstractions;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The search's indexes (roadmap 1.14, PR 2: D10, D11 and amendment A3) on a database built by the migrations, as
/// production's is: the trigram indexes on the stored forms and on <c>lower()</c> of the display text, which only the
/// migration's hand-written SQL creates (<c>EnsureCreated</c> never runs it), the plain indexes on record numbers, a
/// match key's date of birth and first-name Soundex, and the pattern indexes on a location's ZIP code and street number.
/// Each must exist with its method and operator class (and, at volume, be usable by a predicate of the shape the search
/// writes: <see cref="PostgresSearchVolumeTests"/>); the migration must apply for a database owner who is not a superuser, as the demo's and production's roles are; and <c>lower()</c> on the database
/// must fold a letter as <see cref="SearchText.Lower"/> folds the typed word.
/// </summary>
public sealed class PostgresSearchIndexTests(ITestOutputHelper output)
{
    /// <summary>
    /// Every index this PR adds, with a predicate of the search's shape (D10) that it serves. <c>{j}</c> stands for the
    /// jurisdiction. The record-number, date-of-birth and Soundex predicates carry the jurisdiction, as every search does.
    /// </summary>
    public static readonly (string Table, string Index, string Predicate)[] SearchIndexes =
    [
        // Trigram indexes on the stored normal forms (model indexes).
        ("NameMatchKeyReadModels", "IX_NameMatchKeyReadModels_LastNameKey", "\"LastNameKey\" LIKE 'GARC%'"),
        ("NameMatchKeyReadModels", "IX_NameMatchKeyReadModels_FirstNameKey", "\"FirstNameKey\" LIKE 'JOS%'"),
        ("VehiclePlates", "IX_VehiclePlates_Number", "\"Number\" LIKE '%BC12%'"),
        ("VehicleReadModels", "IX_VehicleReadModels_Vin", "\"Vin\" LIKE '%123456'"),
        ("VehicleReadModels", "IX_VehicleReadModels_OwnerAppliedNumber", "\"OwnerAppliedNumber\" LIKE '%OAN12%'"),
        ("PropertyItemReadModels", "IX_PropertyItemReadModels_SerialNumber", "\"SerialNumber\" LIKE '%AB12C%'"),
        ("PropertyItemReadModels", "IX_PropertyItemReadModels_OwnerAppliedNumber", "\"OwnerAppliedNumber\" LIKE '%OAN12%'"),

        // Trigram indexes on lower() of the display text (the migration's SQL).
        ("NameReadModels", "IX_NameReadModels_LastOrBusinessName_LowerTrgm", "lower(\"LastOrBusinessName\") LIKE '%garc%'"),
        ("NameReadModels", "IX_NameReadModels_FirstName_LowerTrgm", "lower(\"FirstName\") LIKE '% jos%'"),
        ("NameReadModels", "IX_NameReadModels_MiddleName_LowerTrgm", "lower(\"MiddleName\") LIKE 'ann%'"),
        ("LocationReadModels", "IX_LocationReadModels_StreetAddress_LowerTrgm", "lower(\"StreetAddress\") LIKE '%14th%'"),
        ("LocationReadModels", "IX_LocationReadModels_City_LowerTrgm", "lower(\"City\") LIKE '%plano%'"),
        ("LocationReadModels", "IX_LocationReadModels_CommonPlaceName_LowerTrgm", "lower(\"CommonPlaceName\") LIKE '%park%'"),
        ("VehicleReadModels", "IX_VehicleReadModels_Model_LowerTrgm", "lower(\"Model\") LIKE '%f150%'"),
        ("PropertyItemReadModels", "IX_PropertyItemReadModels_Make_LowerTrgm", "lower(\"Make\") LIKE '%dewalt%'"),
        ("PropertyItemReadModels", "IX_PropertyItemReadModels_Model_LowerTrgm", "lower(\"Model\") LIKE '%dcd791%'"),
        ("IncidentReadModels", "IX_IncidentReadModels_IncidentNum_LowerTrgm", "lower(\"IncidentNum\") LIKE '%004583%'"),
        ("IncidentReadModels", "IX_IncidentReadModels_CFSNum_LowerTrgm", "lower(\"CFSNum\") LIKE '%cfs4583%'"),
        ("IncidentReadModels", "IX_IncidentReadModels_LocalNum_LowerTrgm", "lower(\"LocalNum\") LIKE '%l4583%'"),
        ("ArrestReadModels", "IX_ArrestReadModels_ArrestNum_LowerTrgm", "lower(\"ArrestNum\") LIKE '%ar-0045%'"),
        ("CitationReadModels", "IX_CitationReadModels_CitationNum_LowerTrgm", "lower(\"CitationNum\") LIKE '%ct00045%'"),
        ("CaseReadModels", "IX_CaseReadModels_IncidentNum_LowerTrgm", "lower(\"IncidentNum\") LIKE '%004583%'"),

        // Plain indexes (A3).
        ("IncidentReadModels", "IX_IncidentReadModels_JurisdictionId_RecordNumber", "\"JurisdictionId\" = '{j}' AND \"RecordNumber\" = 14583"),
        ("ArrestReadModels", "IX_ArrestReadModels_JurisdictionId_RecordNumber", "\"JurisdictionId\" = '{j}' AND \"RecordNumber\" = 14583"),
        ("CitationReadModels", "IX_CitationReadModels_JurisdictionId_RecordNumber", "\"JurisdictionId\" = '{j}' AND \"RecordNumber\" = 14583"),
        ("NameReadModels", "IX_NameReadModels_JurisdictionId_RecordNumber", "\"JurisdictionId\" = '{j}' AND \"RecordNumber\" = 14583"),
        ("LocationReadModels", "IX_LocationReadModels_JurisdictionId_RecordNumber", "\"JurisdictionId\" = '{j}' AND \"RecordNumber\" = 24583"),
        ("NameMatchKeyReadModels", "IX_NameMatchKeyReadModels_JurisdictionId_DateOfBirth", "\"JurisdictionId\" = '{j}' AND \"DateOfBirth\" = timestamp '1980-04-02'"),
        ("NameMatchKeyReadModels", "IX_NameMatchKeyReadModels_JurisdictionId_NameType_FirstNameSou~", "\"JurisdictionId\" = '{j}' AND \"NameType\" = 'Person' AND \"FirstNameSoundex\" = 'J200'"),
        ("LocationReadModels", "IX_LocationReadModels_Zip", "\"Zip\" LIKE '750%'"),
        ("LocationReadModels", "IX_LocationReadModels_StreetNumber", "\"StreetNumber\" LIKE '90%'"),
    ];

    [PostgresFact]
    public async Task Every_search_index_exists_after_the_migrations_with_its_method_and_operator_class()
    {
        using var database = await MigratedAsync();

        Assert.Equal("pg_trgm", Assert.Single(database.Query("SELECT extname FROM pg_extension WHERE extname = 'pg_trgm'")));
        foreach (var (table, index, _) in SearchIndexes)
        {
            var definition = Assert.Single(database.Query(
                $"SELECT indexdef FROM pg_indexes WHERE tablename = '{table}' AND indexname = '{index}'"))!;
            if (index.Contains("_JurisdictionId_", StringComparison.Ordinal))
                Assert.Contains("USING btree (\"JurisdictionId\", ", definition);
            else if (index is "IX_LocationReadModels_Zip" or "IX_LocationReadModels_StreetNumber")
                Assert.EndsWith(" text_pattern_ops)", definition);
            else if (index.EndsWith("_LowerTrgm", StringComparison.Ordinal))
                Assert.Matches(@"USING gin \(lower\(.+\) gin_trgm_ops\)$", definition);
            else
                Assert.Matches(@"USING gin \(""\w+"" gin_trgm_ops\)$", definition);
        }
    }

    [PostgresFact]
    public async Task The_model_declares_every_search_index_but_the_lower_ones_which_only_the_migration_creates()
    {
        using var database = await MigratedAsync();
        await using var app = database.CreateAppContext();

        var declared = app.GetService<IDesignTimeModel>().Model.GetEntityTypes()
            .SelectMany(e => e.GetDeclaredIndexes())
            .Select(i => i.GetDatabaseName())
            .ToHashSet(StringComparer.Ordinal);

        foreach (var (_, index, _) in SearchIndexes)
            Assert.Equal(!index.EndsWith("_LowerTrgm", StringComparison.Ordinal), declared.Contains(index));
        Assert.NotNull(app.GetService<IDesignTimeModel>().Model.FindAnnotation("Npgsql:PostgresExtension:pg_trgm"));
    }

    [PostgresRoleMakerFact]
    public async Task The_migrations_apply_for_a_database_owner_who_is_not_a_superuser()
    {
        var database = new PostgresTestDatabase();
        var role = "authority_test_owner_" + Guid.NewGuid().ToString("N");
        try
        {
            database.Query($"CREATE ROLE \"{role}\" NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE");
            database.Query($"GRANT \"{role}\" TO CURRENT_USER");
            database.Query($"ALTER DATABASE \"{database.Name}\" OWNER TO \"{role}\"");
            // Before PostgreSQL 15 the public schema belongs to the bootstrap superuser, and every role may create in
            // it; from 15 it belongs to the database's owner. Either way the owner may create the app's tables.

            // CI connects by peer authentication on the socket, so the role cannot log in itself: the connection
            // switches to it as it opens, and every statement of the migration runs as the database's owner.
            var asOwner = new NpgsqlConnectionStringBuilder(database.ConnectionString) { Options = $"-c role={role}" }
                .ConnectionString;
            await using (var app = new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(asOwner).Options,
                new TestTenantProvider(database.TenantId, database.AgencyId),
                new TestDomainEventDispatcher()))
            {
                var who = await app.Database.SqlQueryRaw<string>(
                    "SELECT current_user::text || ',' || (SELECT rolsuper::text FROM pg_roles WHERE rolname = current_user) AS \"Value\"")
                    .SingleAsync();
                Assert.Equal($"{role},false", who);

                await app.Database.MigrateAsync();
            }

            Assert.Equal("pg_trgm", Assert.Single(database.Query("SELECT extname FROM pg_extension WHERE extname = 'pg_trgm'")));
            Assert.Equal(role, Assert.Single(database.Query(
                "SELECT DISTINCT tableowner FROM pg_tables WHERE tablename IN ('NameReadModels', 'IncidentReadModels')")));
            Assert.Equal(SearchIndexes.Length, int.Parse(database.Query(
                "SELECT count(*) FROM pg_indexes WHERE indexname IN (" +
                string.Join(", ", SearchIndexes.Select(i => $"'{i.Index}'")) + ")").Single()!));
        }
        finally
        {
            database.Dispose();
            try
            {
                database.ExecuteOnServer($"DROP ROLE IF EXISTS \"{role}\"");
            }
            catch (PostgresException)
            {
                // A database not yet dropped still belongs to the role; its name and the role's say they are tests'.
            }
        }
    }

    [PostgresFact]
    public void Lower_on_the_database_folds_a_letter_as_the_search_lowers_the_typed_word()
    {
        // The database's collation is production's (ICU en-US, PostgresTestDatabase), which lower() follows.
        using var database = new PostgresTestDatabase();

        foreach (var word in new[] { "NÚÑEZ", "ÉLODIE", "GARCÍA-LÓPEZ", "STRAßE", "ØSTERGÅRD", "ŁUKASZ", "ÇAĞLAR", "26-004583" })
            Assert.Equal(SearchText.Lower(word), database.Query($"SELECT lower('{word}')").Single());

        // The two known differences (SearchText's remarks): ICU lowers a word-final capital sigma to a final sigma, and
        // a capital I with a dot to an i and a combining dot; invariant lowering does neither. If this starts to fail,
        // one side changed, and the remarks and postgresql.md should say so.
        Assert.Equal("οδυσσευς", database.Query("SELECT lower('ΟΔΥΣΣΕΥΣ')").Single());
        Assert.Equal("οδυσσευσ", SearchText.Lower("ΟΔΥΣΣΕΥΣ"));
        Assert.Equal("i\u0307stanbul", database.Query("SELECT lower('İSTANBUL')").Single());
        Assert.Equal("İstanbul", SearchText.Lower("İSTANBUL"));
    }

    /// <summary>
    /// Amendment A3: what this PR's indexes add to <c>RebuildReadModelsCommand</c> at its dearest, when every read-model
    /// row of the jurisdiction is missing (it writes no row that is right). Two measures, each with the indexes and without them: the database's share at
    /// the fixture's full volume (each read model the rebuild writes that gains an index here, deleted and written again
    /// in SQL), and the whole rebuild at a fifth of it (at full volume Entity Framework's change tracking alone takes
    /// minutes, with or without the indexes: 1.6's question). Not a check, since a runner's speed varies, so it runs
    /// only on request: set <c>AUTHORITY_TEST_SEARCH_REBUILD_TIMING=1</c> beside the PostgreSQL server
    /// (<c>scripts/test-postgres.sh</c>) and read the times in the test's output.
    /// </summary>
    [SearchRebuildTimingFact]
    public async Task Rebuild_timing_with_and_without_the_search_indexes()
    {
        string[] rewritten =
        [
            "NameReadModels", "NameMatchKeyReadModels", "IncidentReadModels", "ArrestReadModels", "CitationReadModels",
            "CaseReadModels", "VehicleReadModels", "PropertyItemReadModels",
        ];

        using (var full = SearchVolumeFixture.Create(SearchVolumeFixture.NameCount, SearchVolumeFixture.RowCount))
        {
            var database = full.Database;
            output.WriteLine($"Full volume ({full.Names} names, {full.Rows} of each other row) loaded in {full.LoadTime.TotalSeconds:F1} s.");
            foreach (var table in rewritten)
                database.Query($"CREATE TABLE \"copy_{table}\" AS SELECT * FROM \"{table}\"");

            TimeSpan Rewrite()
            {
                database.Query("VACUUM ANALYZE");
                var clock = Stopwatch.StartNew();
                foreach (var table in rewritten)
                {
                    database.Query($"DELETE FROM \"{table}\"");
                    database.Query($"INSERT INTO \"{table}\" SELECT * FROM \"copy_{table}\"");
                }

                return clock.Elapsed;
            }

            var with = Rewrite();
            var without = await WithoutSearchIndexesAsync(database, () => Task.FromResult(Rewrite()));
            var withAgain = Rewrite();
            output.WriteLine($"The read models rewritten in SQL, with the search indexes: {with.TotalSeconds:F1} s, " +
                             $"again {withAgain.TotalSeconds:F1} s; without them: {without.TotalSeconds:F1} s.");
        }

        using (var fifth = SearchVolumeFixture.Create(SearchVolumeFixture.NameCount / 5, SearchVolumeFixture.RowCount / 5))
        {
            var database = fifth.Database;
            output.WriteLine($"A fifth ({fifth.Names} names, {fifth.Rows} of each other row) loaded in {fifth.LoadTime.TotalSeconds:F1} s.");

            async Task<TimeSpan> Rebuild()
            {
                foreach (var table in rewritten)
                    database.Query($"DELETE FROM \"{table}\"");
                database.Query("VACUUM ANALYZE");
                var (elapsed, result) = await RebuildAsync(database);
                Assert.Equal(fifth.Names, result.NamesRebuilt);
                return elapsed;
            }

            // The first run warms the caches.
            var warm = await Rebuild();
            var with = await Rebuild();
            var without = await WithoutSearchIndexesAsync(database, Rebuild);
            var withAgain = await Rebuild();
            output.WriteLine($"RebuildReadModelsCommand, with the search indexes: {with.TotalSeconds:F1} s, again " +
                             $"{withAgain.TotalSeconds:F1} s (first run {warm.TotalSeconds:F1} s); without them: {without.TotalSeconds:F1} s.");

            var (nothingToWrite, _) = await RebuildAsync(database);
            output.WriteLine($"The same with every row right already: {nothingToWrite.TotalSeconds:F1} s.");
        }
    }

    /// <summary>Runs <paramref name="measure"/> with every index this PR adds dropped, then puts them back as they were.</summary>
    private static async Task<TimeSpan> WithoutSearchIndexesAsync(PostgresTestDatabase database, Func<Task<TimeSpan>> measure)
    {
        var definitions = SearchIndexes
            .Select(i => (i.Index, Definition: database.Query($"SELECT indexdef FROM pg_indexes WHERE indexname = '{i.Index}'").Single()!))
            .ToList();
        foreach (var (index, _) in definitions)
            database.Query($"DROP INDEX \"{index}\"");
        try
        {
            return await measure();
        }
        finally
        {
            foreach (var (_, definition) in definitions)
                database.Query(definition);
        }
    }

    private static async Task<(TimeSpan Elapsed, RebuildReadModelsResult Result)> RebuildAsync(PostgresTestDatabase database)
    {
        await using var app = database.CreateAppContext();
        var clock = Stopwatch.StartNew();
        var result = await new RebuildReadModelsHandler(app, new TestTenantProvider(database.TenantId, database.AgencyId))
            .Handle(new RebuildReadModelsCommand(), CancellationToken.None);
        return (clock.Elapsed, result);
    }

    private static async Task<PostgresTestDatabase> MigratedAsync()
    {
        var database = new PostgresTestDatabase();
        try
        {
            await using var app = database.CreateAppContext();
            await app.Database.MigrateAsync();
            return database;
        }
        catch
        {
            database.Dispose();
            throw;
        }
    }

    /// <summary>The plan of <c>SELECT * FROM table WHERE predicate</c>, one line of text per plan line.</summary>
    internal static string Explain(string connectionString, string table, string predicate, bool seqScanOff = false)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        if (seqScanOff)
            builder.Options = "-c enable_seqscan=off";
        using var connection = new NpgsqlConnection(builder.ConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand($"EXPLAIN SELECT * FROM \"{table}\" WHERE {predicate}", connection);
        using var reader = command.ExecuteReader();
        var lines = new List<string>();
        while (reader.Read())
            lines.Add(reader.GetString(0));
        return string.Join('\n', lines);
    }
}

/// <summary>The rebuild timing of amendment A3: run only when asked, beside a PostgreSQL server.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class SearchRebuildTimingFactAttribute : FactAttribute
{
    public const string EnvironmentVariable = "AUTHORITY_TEST_SEARCH_REBUILD_TIMING";

    public SearchRebuildTimingFactAttribute()
    {
        if (!PostgresTestServer.IsConfigured)
            Skip = $"Needs a PostgreSQL server: set {PostgresTestServer.EnvironmentVariable}.";
        else if (Environment.GetEnvironmentVariable(EnvironmentVariable) != "1")
            Skip = $"A timing, run on request: set {EnvironmentVariable}=1.";
    }
}

/// <summary>
/// A test that creates a role and hands it a database: skipped, with the reason, unless the test server's role may do
/// both (a superuser, as CI's is, or a role with CREATEROLE and CREATEDB).
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class PostgresRoleMakerFactAttribute : FactAttribute
{
    public PostgresRoleMakerFactAttribute()
    {
        if (!PostgresTestServer.IsConfigured)
        {
            Skip = $"Needs a PostgreSQL server: set {PostgresTestServer.EnvironmentVariable}.";
            return;
        }

        try
        {
            var builder = new NpgsqlConnectionStringBuilder(PostgresTestServer.ConnectionString) { Pooling = false };
            if (string.IsNullOrEmpty(builder.Database))
                builder.Database = "postgres";
            using var connection = new NpgsqlConnection(builder.ConnectionString);
            connection.Open();
            using var command = new NpgsqlCommand(
                "SELECT rolsuper OR (rolcreaterole AND rolcreatedb) FROM pg_roles WHERE rolname = current_user", connection);
            if (command.ExecuteScalar() is not true)
                Skip = "The test server's role cannot create a role and give it a database (needs CREATEROLE and CREATEDB).";
        }
        catch (NpgsqlException error)
        {
            Skip = $"Could not ask the test server what its role may do: {error.Message}";
        }
    }
}
