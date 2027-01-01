using System.Data.Common;
using System.Diagnostics;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Commands.SaveNameEmail;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.History;
using Npgsql;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.Persistence;
using Xunit.Abstractions;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The store of past values on PostgreSQL (roadmap 1.29): what the migration writes, that two saves at once can't both write a first value, and that a
/// save finds a record's facts by an index however many there are (D23). What is kept is in <c>IndexFactCaptureTests</c>, on SQLite.
/// </summary>
public sealed class PostgresIndexFactTests(ITestOutputHelper output) : MasterIndexHarness
{
    private readonly PostgresTestDatabase? _database = PostgresTestServer.IsConfigured ? new PostgresTestDatabase() : null;
    private readonly ReadsOfTheStore _reads = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        if (_database is null)
            return;
        services.RemoveAll<AppDbContext>();
        services.RemoveAll<IApplicationDbContext>();
        services.AddDbContext<AppDbContext>((sp, options) => options
            .UseNpgsql(_database.ConnectionString, npgsql => npgsql.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery))
            .AddInterceptors(new AuditInterceptor(sp.GetRequiredService<IModificationContext>()), _reads), ServiceLifetime.Transient);
        services.AddTransient<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
    }

    public override void Dispose()
    {
        base.Dispose();
        _database?.Dispose();
    }

    private async Task SetPhoneAsync(AppDbContext db, Guid nameId, string phone)
    {
        var name = await db.Names.SingleAsync(n => n.Id == nameId);
        db.Entry(name).Property(n => n.PrimaryPhone).CurrentValue = phone;
    }

    [PostgresFact]
    public async Task The_migration_says_when_the_store_began_only_where_a_record_is_older()
    {
        // The migration just before, whichever it is.
        List<string> all;
        await using (var db = _database!.CreateAppContext())
            all = db.GetInfrastructure().GetRequiredService<IMigrationsAssembly>().Migrations.Keys.ToList();
        var own = all.FindIndex(id => id.EndsWith("_AddIndexFacts", StringComparison.Ordinal));
        async Task<string?> BeganAsync(bool withARecord)
        {
            using var database = new PostgresTestDatabase();
            await using var db = database.CreateAppContext();
            var migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
            await migrator.MigrateAsync(all[own - 1]);
            if (withARecord)
                await db.Database.ExecuteSqlRawAsync(
                    "SET session_replication_role = replica; INSERT INTO \"Locations\" SELECT (jsonb_populate_record(NULL::\"Locations\", jsonb_object_agg(a.attname, CASE "
                    + "WHEN a.atttypid = 'uuid'::regtype THEN to_jsonb(gen_random_uuid()) WHEN a.atttypid = 'boolean'::regtype THEN 'false'::jsonb "
                    + "WHEN a.atttypid IN ('integer'::regtype, 'bigint'::regtype, 'numeric'::regtype) THEN '1'::jsonb "
                    + "WHEN a.atttypid IN ('timestamptz'::regtype, 'timestamp'::regtype, 'date'::regtype) THEN to_jsonb(now()) "
                    + "WHEN a.atttypid = 'bytea'::regtype THEN to_jsonb('\\x00'::text) ELSE to_jsonb('x'::text) END))).* "
                    + "FROM pg_attribute a WHERE a.attrelid = '\"Locations\"'::regclass AND a.attnum > 0 AND NOT a.attisdropped AND a.attnotnull; "
                    + "RESET session_replication_role;");
            await migrator.MigrateAsync(all[own]);
            return database.Query("SELECT string_agg(\"Id\"::text || ' ' || (\"BeganAtUtc\" BETWEEN now() - interval '1 hour' AND now())::text, ',') FROM \"IndexFactState\"").Single();
        }

        Assert.Null(await BeganAsync(withARecord: false));
        Assert.Equal("1 true", await BeganAsync(withARecord: true));
    }

    [PostgresFact]
    public async Task Two_saves_at_once_write_one_first_value_for_a_field_and_for_a_detail_row()
    {
        var name = await CreateNameAsync("Carter", "Marcus", phone: "512-555-0100");
        var email = await Send(new SaveNameEmailCommand(name, null, "old@example.test"));

        await using (var one = CreateDb())
        await using (var other = CreateDb())
        {
            await SetPhoneAsync(one, name, "512-555-0111");
            await SetPhoneAsync(other, name, "512-555-0122");
            await one.SaveChangesAsync();
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => other.SaveChangesAsync());
        }
        await using (var one = CreateDb())
        await using (var other = CreateDb())
        {
            async Task ChangeAsync(AppDbContext db, string address) =>
                (await db.Names.Include(n => n.Emails).SingleAsync(n => n.Id == name))
                    .UpdateEmail(email, address, source: null, new UserModificationContext(UserA));
            await ChangeAsync(one, "one@example.test");
            await ChangeAsync(other, "other@example.test");
            await one.SaveChangesAsync();
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => other.SaveChangesAsync());
        }

        await using var db = CreateDb();
        Assert.Equal(["email:Changed", "email:First", "primary-phone:Changed", "primary-phone:First"],
            await db.IndexFacts.OrderBy(f => f.Field).ThenBy(f => f.Kind).Select(f => f.Field + ":" + f.Kind).ToListAsync());
    }

    /// <summary>
    /// D23's budget, kept as what makes it true: the save's reads of the store use an index. Measured once on five million facts, with
    /// AUTHORITY_TEST_INDEX_FACTS=5000000; the figures are in the specification's "As built".
    /// </summary>
    [PostgresFact]
    public async Task A_save_finds_a_records_facts_by_an_index_however_many_there_are()
    {
        var facts = int.TryParse(Environment.GetEnvironmentVariable("AUTHORITY_TEST_INDEX_FACTS"), out var asked) ? asked : 40_000;
        var name = await CreateNameAsync("Carter", "Marcus", phone: "512-555-0100");
        var email = await Send(new SaveNameEmailCommand(name, null, "old@example.test"));
        await using (var db = CreateDb())
        {
            db.Database.SetCommandTimeout(TimeSpan.FromMinutes(20));
            // Ten facts to a record, one in five of a detail row, one in ten from a report.
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"IndexFacts\" (\"Id\", \"JurisdictionId\", \"SubjectType\", \"SubjectId\", \"ItemId\", \"Field\", \"Value\", \"DateBasis\", \"RecordedAtUtc\", \"Kind\", "
                + "\"KindSaidBy\", \"SourceOwnerType\", \"SourceOwnerId\", \"Origin\", \"BesideOnly\") "
                + "SELECT gen_random_uuid(), {0}, 'Name', md5((i / 10)::text)::uuid, CASE WHEN i % 5 = 0 THEN md5('i' || (i / 10))::uuid END, "
                + "(ARRAY['name','primary-phone','primary-address','email','drivers-license'])[1 + i % 5], 'value ' || i, 'Recorded', now(), 'Changed', 'Default', "
                + "CASE WHEN i % 10 = 0 THEN 'Incident' END, CASE WHEN i % 10 = 0 THEN md5('r' || (i / 30))::uuid END, 'Edit', false FROM generate_series(1, {1}) AS i",
                JurisdictionId, facts);
            await db.Database.ExecuteSqlRawAsync("ANALYZE \"IndexFacts\"");
        }

        _reads.Seen.Clear();
        var took = new List<double>();
        for (var i = 0; i < 20; i++)
        {
            _reads.Time = TimeSpan.Zero;
            await using var db = CreateDb();
            await SetPhoneAsync(db, name, $"512-555-01{i + 10}");
            var watch = Stopwatch.StartNew();
            await db.SaveChangesAsync();
            watch.Stop();
            output.WriteLine($"save {watch.Elapsed.TotalMilliseconds:F1} ms, of which the store's reads {_reads.Time.TotalMilliseconds:F1} ms");
            took.Add(_reads.Time.TotalMilliseconds);
        }
        await Send(new SaveNameEmailCommand(name, email, "new@example.test"));
        output.WriteLine($"{facts} facts: the store's reads, median {took.Order().ElementAt(took.Count / 2):F2} ms");

        var plans = new List<string>();
        foreach (var (sql, parameters) in _reads.Seen.DistinctBy(s => s.Sql))
        {
            await using var connection = new NpgsqlConnection(_database!.ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand("EXPLAIN " + sql, connection);
            command.Parameters.AddRange(parameters);
            await using var reader = await command.ExecuteReaderAsync();
            var plan = new List<string>();
            while (await reader.ReadAsync())
                plan.Add(reader.GetString(0));
            plans.Add(string.Join('\n', plan));
        }
        Assert.Equal(2, plans.Count); // a name's own fields, and a detail row's
        Assert.All(plans, plan => Assert.DoesNotContain("Seq Scan", plan));
        Assert.Contains(plans, plan => plan.Contains("IX_IndexFacts_SubjectId_Field", StringComparison.Ordinal));
        Assert.Contains(plans, plan => plan.Contains("IX_IndexFacts_ItemId_Field", StringComparison.Ordinal));
    }

    /// <summary>Every read of the store, with what it asked for, and how long they took.</summary>
    private sealed class ReadsOfTheStore : DbCommandInterceptor
    {
        public List<(string Sql, NpgsqlParameter[] Parameters)> Seen { get; } = [];
        public TimeSpan Time { get; set; }

        private static bool IsOne(DbCommand command) =>
            command.CommandText.StartsWith("SELECT", StringComparison.Ordinal) && command.CommandText.Contains("\"IndexFacts\"", StringComparison.Ordinal);

        public override ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (IsOne(command))
            {
                Seen.Add((command.CommandText, command.Parameters.Cast<NpgsqlParameter>().Select(p => p.Clone()).ToArray()));
                Time += eventData.Duration;
            }
            return ValueTask.FromResult(result);
        }
    }
}
