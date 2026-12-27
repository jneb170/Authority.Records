using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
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
}
