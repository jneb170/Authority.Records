using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.RecordNumbering;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The clerk's list of shared numbers on PostgreSQL (roadmap 3.10): its queries group the list by number, take the first records of each and test every record's
/// visibility, which PostgreSQL translates and orders in its own way. What it shows to whom is in <c>DuplicateNumberListTests</c>, on SQLite.
/// </summary>
public sealed class PostgresDuplicateNumberListTests : MasterIndexHarness
{
    private readonly PostgresTestDatabase? _database = PostgresTestServer.IsConfigured ? new PostgresTestDatabase() : null;

    protected override void ConfigureServices(IServiceCollection services)
    {
        if (_database is null)
            return;
        services.RemoveAll<AppDbContext>();
        services.RemoveAll<IApplicationDbContext>();
        services.AddDbContext<AppDbContext>((sp, options) => options
            .UseNpgsql(_database.ConnectionString, npgsql => npgsql.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery))
            .AddInterceptors(new AuditInterceptor(sp.GetRequiredService<IModificationContext>())), ServiceLifetime.Transient);
        services.AddTransient<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
    }

    public override void Dispose()
    {
        base.Dispose();
        _database?.Dispose();
    }

    [PostgresFact]
    public async Task The_first_records_of_each_shared_number_are_read_in_order_with_how_many_there_are()
    {
        var when = new DateTime(2026, 7, 14, 22, 40, 0);
        var name = await CreateNameAsync("DOYLE", "SAM");
        var many = GetDuplicateNumbersHandler.MostRecords + 1;
        List<Guid> arrests = [], citations = [];
        for (var i = 0; i < many; i++)
        {
            await using var db = CreateDb();
            Assert.True(db.Database.IsNpgsql());
            var citation = new Citation(JurisdictionId, AgencyA, "Speeding", when, $"C{i}");
            db.Citations.Add(citation);
            citations.Add(citation.Id);
            if (i < 3)
            {
                var arrest = new ArrestFactory().Create(JurisdictionId, AgencyA, name, when, $"A{i}", null);
                db.Arrests.Add(arrest);
                arrests.Add(arrest.Id);
            }
            await db.SaveChangesAsync();
        }
        // From before the list: every citation has one number, and two of the three arrests.
        await using (var db = CreateDb())
        {
            await db.Citations.ExecuteUpdateAsync(s => s.SetProperty(c => c.CitationNum, "None"));
            await db.Arrests.Where(a => a.Id != arrests[1]).ExecuteUpdateAsync(s => s.SetProperty(a => a.ArrestNum, "26-1"));
            // All but the first of each.
            Assert.Equal(many - 1 + 1, await RecordNumberList.SyncAsync(db, CancellationToken.None));
        }

        var page = (await Send(new GetDuplicateNumbersQuery())).Page;

        Assert.Equal([("Arrest", 2), ("Citation", many)], page.Items.Select(n => (n.RecordType, n.RecordCount)));
        Assert.Equal([arrests[0], arrests[2]], page.Items[0].Records.Select(r => r.Id));
        Assert.Equal(citations.Take(GetDuplicateNumbersHandler.MostRecords), page.Items[1].Records.Select(r => r.Id));
        Assert.Equal((2, 1), ((await Send(new GetDuplicateNumbersQuery(2, 1))).Page.TotalCount, (await Send(new GetDuplicateNumbersQuery(2, 1))).Page.Items.Count));
    }

    [PostgresFact]
    public async Task A_large_database_with_one_number_on_very_many_records_is_filled_and_listed_in_time()
    {
        // 100,000 citations, half of them with one number. Statements that looked the list up again for each record took minutes here, past what a deploy waits
        // for and a request may take; reading it once takes about a second. The minute is a guard far from both, not a measure.
        await Send(new CreateCitationCommand("Speeding", new DateTime(2026, 7, 14, 22, 40, 0), [], "CT-1"));
        await using var db = CreateDb();
        foreach (var table in new[] { "Citations", "CitationReadModels" })
#pragma warning disable EF1002 // The table's name is one of the two above.
            await db.Database.ExecuteSqlRawAsync(
                $$"""
                INSERT INTO "{{table}}" SELECT r.* FROM (SELECT to_jsonb(c) AS j FROM "{{table}}" c) AS one, generate_series(1, 100000) AS i,
                LATERAL jsonb_populate_record(NULL::"{{table}}", one.j || jsonb_build_object(
                    'Id', md5(i::text)::uuid, 'RecordNumber', 5000000 + i, 'CitationNum', CASE WHEN i % 2 = 0 THEN 'NONE' ELSE 'OLD-' || i END)) AS r
                """);
#pragma warning restore EF1002

        using var guard = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        Assert.Equal(49_999, await RecordNumberList.SyncAsync(db, guard.Token));
        var number = Assert.Single((await Send(new GetDuplicateNumbersQuery())).Page.Items);

        Assert.Equal(("Citation", 50_000, GetDuplicateNumbersHandler.MostRecords), (number.RecordType, number.RecordCount, number.Records.Count));
        Assert.Equal(100_001, await db.RecordNumbersInUse.IgnoreQueryFilters().CountAsync());
    }

    [PostgresFact]
    public async Task The_start_reads_the_list_once_even_when_the_database_thinks_it_is_empty()
    {
        // As it does once a first fill was stopped half-way and what it wrote was cleaned up. With several hundred thousand records PostgreSQL then went through the
        // list again for each of them, while the fill made it longer, and did not finish. The plans show it without the records.
        await Send(new CreateCitationCommand("Speeding", new DateTime(2026, 7, 14, 22, 40, 0), [], "CT-1"));
        await using var db = CreateDb();
        await db.RecordNumbersInUse.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.Database.ExecuteSqlRawAsync("""VACUUM ANALYZE "RecordNumbersInUse";""");

        await using var transaction = await db.Database.BeginTransactionAsync();
        List<string> plans = [];
        foreach (var statement in RecordNumberList.Statements(postgres: true))
        {
            var planned = !statement.StartsWith("SET ", StringComparison.Ordinal);
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.Transaction = transaction.GetDbTransaction();
            command.CommandText = (planned ? "EXPLAIN " : "") + statement.Replace("{0}", "' '", StringComparison.Ordinal);
            await using var lines = await command.ExecuteReaderAsync();
            var plan = "";
            while (await lines.ReadAsync())
                plan += lines.GetString(0) + "\n";
            if (planned)
                plans.Add(plan);
        }

        Assert.Equal(3, plans.Count);
        Assert.All(plans, plan => Assert.Contains("RecordNumbersInUse", plan, StringComparison.Ordinal));
        Assert.All(plans, plan => Assert.DoesNotContain("Nested Loop", plan, StringComparison.Ordinal));
    }
}
