using System.Data.Common;
using Infrastructure.IntegrationTests.Restrictions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The audit log's filter lists on PostgreSQL, whose order of a column's values is a language's and not the bytes', as SQLite's is; that no statement asks
/// every row of the log for one, which would be right and slow; and what a reader is told beside a sealed record.
/// </summary>
public sealed class PostgresAuditLogFilterListsTests : AuditLogOfRecordsHarness
{
    private readonly PostgresTestDatabase? _database = PostgresTestServer.IsConfigured ? new PostgresTestDatabase() : null;
    private readonly Statements _sent = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        if (_database is null)
            return;
        // As the host registers it: a context for each request that asks for one.
        services.RemoveAll<AppDbContext>();
        services.RemoveAll<IApplicationDbContext>();
        services.AddSingleton(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(_database.ConnectionString, npgsql => npgsql.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery)).AddInterceptors(_sent).Options);
        services.AddTransient<AppDbContext>(sp => ActivatorUtilities.CreateInstance<AppDbContext>(sp, sp.GetRequiredService<DbContextOptions<AppDbContext>>()));
        services.AddTransient<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
    }

    public override void Dispose()
    {
        base.Dispose();
        _database?.Dispose();
    }

    [PostgresFact]
    public async Task However_few_rows_are_read_first_the_lists_are_each_columns_values_and_no_statement_asks_every_row()
    {
        await using var db = CreateDb();
        await db.AuditLogReadModels.ExecuteDeleteAsync(); // those of the agency's settings
        await AuditLogFilterListsTests.AssertAreEachColumnsValuesAsync(db, JurisdictionId, AgencyA);

        var log = db.AuditLogReadModels.AsNoTracking();
        foreach (var sayingTheirType in new[] { log, log.Where(x => x.RecordType != "arrest") })
        {
            foreach (var sample in new[] { 1, AuditLogFilterLists.Sample })
            {
                _sent.Texts.Clear();
                await AuditLogFilterLists.OfAsync(db, log, sayingTheirType, CancellationToken.None, sample);

                Assert.Equal(3, _sent.Texts.Count(t => t.Contains("WITH RECURSIVE", StringComparison.Ordinal)));
                var lists = _sent.Texts.Where(t => t.Contains("SELECT DISTINCT", StringComparison.Ordinal)).ToList();
                Assert.NotEmpty(lists);
                Assert.All(lists, t => Assert.Contains("WHERE", t));
                // With the whole log read first there is no severity left to look for, so nothing asks for one again.
                if (sample == AuditLogFilterLists.Sample && !ReferenceEquals(log, sayingTheirType))
                    Assert.Equal(3, lists.Count); // the two of what is read first, and the types that are on no row shown with its type
            }
        }
    }

    /// <summary>
    /// A reader's own change of a sealed record is left out, told by its columns or by its text alone. Somebody else's is shown as about a sealed record, and
    /// so is a read of the log by its number: their severity is offered to filter by, their type and act are not.
    /// </summary>
    [PostgresFact]
    public async Task Beside_a_sealed_record_the_log_leaves_out_and_offers_on_postgres_what_it_does_on_sqlite()
    {
        var records = await OfOneNumberAsync();
        var (closed, number) = records[AuditSubjects.Citation];
        var open = records[AuditSubjects.Arrest].Id;
        AuditLogReadModel Changed(string act, string type, Guid record, Guid by, string payload = "{}") => AuditLogReadModel.Create(Guid.NewGuid(), Guid.NewGuid(), act, act,
            DateTime.UtcNow, JurisdictionId, record, 1, type, act, by, "Changed.", payload, agencyId: AgencyA);
        await using (var db = CreateDb())
        {
            db.AuditLogReadModels.AddRange(
                Changed("ByColumn", AuditSubjects.Citation, closed, Reader),
                Changed("InText", AuditSubjects.Location, Guid.NewGuid(), Reader, $$"""{"OwnerId":"{{closed}}"}"""),
                Changed("OfAnother", AuditSubjects.Arrest, open, Reader, $$"""{"OwnerId":"{{open}}"}"""),
                Changed("Somebodys", AuditSubjects.Citation, closed, Custodian));
            await db.SaveChangesAsync();
        }
        AsCustodian();
        await RowsAsync(new(RecordNumber: number));
        string[] acts = ["ByColumn", "InText", "OfAnother", "Somebodys"];
        async Task<AuditLogQueryResult> LookAsync() => await Send(new GetJurisdictionAuditLogsQuery(Asked()));

        AsReaderWithout(Permissions.RestrictedSealed);
        var before = await LookAsync();
        Assert.Equal(acts, before.AvailableActionTypes.Intersect(acts).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(before.Items, r => r.RecordType == AuditLogQueryExecutor.SealedRecordType);

        await SealAsync(AuditSubjects.Citation, closed);
        AsReaderWithout(Permissions.RestrictedSealed);
        var after = await LookAsync();
        Assert.Equal(["OfAnother"], after.AvailableActionTypes.Intersect(acts));
        Assert.Equal(["OfAnother", "Somebodys"], after.AvailableSeverities.Intersect(acts).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(after.Items, r => r.Severity is "ByColumn" or "InText");
        Assert.Equal(AuditLogQueryExecutor.SealedRecordType, Assert.Single(after.Items, r => r.Severity == "Somebodys").RecordType);
        var byNumber = Assert.Single(before.Items, r => r.UserId == Custodian && r.EventType == nameof(GetJurisdictionAuditLogsQuery));
        Assert.Equal(AuditLogQueryExecutor.SealedRecordType, Assert.Single(after.Items, r => r.Id == byNumber.Id).RecordType);

        AsCustodian();
        Assert.Equal(acts, (await LookAsync()).AvailableActionTypes.Intersect(acts).Order(StringComparer.Ordinal));
    }

    private sealed class Statements : DbCommandInterceptor
    {
        public List<string> Texts { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Texts.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}
