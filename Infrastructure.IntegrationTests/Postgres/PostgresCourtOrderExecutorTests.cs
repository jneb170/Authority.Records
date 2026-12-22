using Infrastructure.IntegrationTests.CourtOrderRegister;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Carrying out an order (roadmap 1.20 PR 4b) on PostgreSQL, which production runs: every question the walk asks, in every table
/// it asks it of, with the foreign keys of the real schema; and what only a server with several connections can show, another
/// request writing about the record while it goes.
/// </summary>
public sealed class PostgresCourtOrderExecutorTests : CourtOrderExecutorHarness
{
    // Initialized before the harness builds its services.
    private readonly PostgresTestDatabase? _database = PostgresTestServer.IsConfigured ? new PostgresTestDatabase() : null;
    private readonly PostgresTestDatabase? _accountsDatabase = PostgresTestServer.IsConfigured ? new PostgresTestDatabase() : null;

    protected override Action<DbContextOptionsBuilder>? Accounts => _accountsDatabase is null ? null : o => o.UseNpgsql(_accountsDatabase.ConnectionString);

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        if (_database is null || _accountsDatabase is null)
            return;
        using (var accounts = _accountsDatabase.CreateAuthContext())
            accounts.Database.EnsureCreated();
        services.RemoveAll<AppDbContext>();
        services.AddScoped<AppDbContext>(sp => ActivatorUtilities.CreateInstance<AppDbContext>(sp,
            new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(_database.ConnectionString, npgsql => npgsql.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery)) // as in production
                .AddInterceptors(new AuditInterceptor(sp.GetRequiredService<IModificationContext>())).Options));
    }

    public override void Dispose()
    {
        base.Dispose();
        _database?.Dispose();
        _accountsDatabase?.Dispose();
    }

    [PostgresFact]
    public async Task An_arrest_goes_whole_on_postgres_and_a_row_written_meanwhile_goes_too()
    {
        var r = await ArrestWithEverythingAsync();
        var ids = await IdsOfAsync(r.ArrestId);
        Assert.True((await TracesAsync(ids, MayNameIt)).Count > 20);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        // Another request, past its own checks, commits a row about the arrest after the executor's last look and before its commit.
        Executor.AfterIntent = _ => _database!.Query(
            $"""
             INSERT INTO "RecordOutputs" SELECT * FROM jsonb_populate_record(NULL::"RecordOutputs", '{OutputOf(r.ArrestId)}'::jsonb) RETURNING "Id"::text
             """);

        await CarryOutAsync(orderId);

        Assert.Empty(await TracesAsync(ids, MayNameIt));
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        await using var accounts = CreateAccountsDb();
        Assert.NotNull((await accounts.CourtOrderJournalEntries.SingleAsync()).CompletedAtUtc);
        Assert.Contains(Executor.Said.Lines, l => l.Message.StartsWith("Cleared 1 rows written about a removed record", StringComparison.Ordinal));
    }

    private string OutputOf(Guid arrestId)
    {
        using var db = CreateDb();
        var values = db.Model.FindEntityType(typeof(RecordOutput))!.GetProperties().Where(p => !p.IsNullable || p.Name == nameof(RecordOutput.SubjectId)).ToDictionary(
            p => p.GetColumnName(), p => p.Name == nameof(RecordOutput.SubjectId) ? arrestId : Least(p.ClrType));
        return System.Text.Json.JsonSerializer.Serialize(values);
    }

    [PostgresFact]
    public async Task A_whole_matter_goes_on_postgres()
    {
        var r = await ArrestAsync();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Report", "Taken from the till."));
        var citation = await CitationAsync(r.NameId, "CT-26-CO1", r.IncidentNumber);
        var caseId = await OpenCaseAsync(r.IncidentId);
        await FileAsync(caseId, r.NameId, r.ArrestId);
        await AddFileAsync(AttachmentOwnerTypes.Case, caseId);
        var held = await ArrestAsync("AR-26-HELD", "Holder", "Hal", new DateTime(1960, 1, 1));
        await PrepareStateReportAsync(r.ArrestId, (held.ArrestId, held.ArrestRecordNumber));
        await SendStateReportAsync();
        await DeliverOutboxAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId),
            (CourtOrders.CitationRecord, citation), (CourtOrders.CaseRecord, caseId), (CourtOrders.NameRecord, r.NameId));

        await CarryOutAsync(orderId);

        Assert.Empty(await TracesAsync([r.ArrestId, r.IncidentId, citation, caseId, r.NameId, "from the till"], [.. MayNameIt, "CourtOrderSetAsides"]));
        await using var db = CreateDb();
        Assert.Equal(1, await db.Arrests.CountAsync(a => a.Id == held.ArrestId));
        Assert.True(await db.CourtOrderStoreCounts.CountAsync(c => c.OrderId == orderId) > 20);
    }

    [PostgresFact]
    public async Task A_save_that_meets_the_removal_waits_for_it_and_finds_nothing()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        Task<int>? other = null;
        Executor.AfterIntent = _ =>
        {
            other = Task.Run(async () =>
            {
                await using var db = CreateDb();
                return await db.Arrests.IgnoreQueryFilters().Where(a => a.Id == r.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.ArrestNum, "AR-26-BACK"));
            });
            // It has reached the row and waits: the executor holds the record until it commits.
            while (_database!.Query("SELECT 1 FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'").Count == 0)
                Thread.Sleep(20);
        };

        await CarryOutAsync(orderId);

        Assert.Equal(0, await other!.WaitAsync(TimeSpan.FromMinutes(1)));
        Assert.Null(await Send(new GetArrestByIdQuery(r.ArrestId)));
    }

    [PostgresFact]
    public async Task A_refused_order_changes_nothing_on_postgres()
    {
        var r = await ArrestAsync(); // the incident's own description waits for a review
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        Assert.Equal(CarryOutCourtOrderHandler.CannotFinishCode, (await RefusedAsync(orderId)).Code);

        await WithoutTextAsync(r.IncidentId);
        Executor.JournalFails = new IOException("No space left on device");
        Assert.Equal("court-order.journal", (await RefusedAsync(orderId)).Code); // after every row was deleted: all of them are back
        Assert.IsType<DomainException>(await Xunit.Record.ExceptionAsync(() => CarryOutAsync(orderId)));
        Assert.NotNull(await Send(new GetArrestByIdQuery(r.ArrestId)));
    }
}
