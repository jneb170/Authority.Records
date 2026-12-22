using System.Diagnostics;
using Infrastructure.IntegrationTests.CourtOrderRegister;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.CourtOrderRegister;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Carrying out an order (roadmap 1.20 PR 4b) on PostgreSQL, which production runs: every question the walk asks, in every table
/// it asks it of, with the foreign keys of the real schema; and what only a server with several connections can show, another
/// request writing about the record while it goes.
/// </summary>
public sealed class PostgresCourtOrderExecutorTests : CourtOrderRestoreHarness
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

    protected override void BackUpRecords() => _database!.BackUp();
    protected override void RestoreRecords() => _database!.Restore();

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
            WaitUntilSomebodyWaits();
        };

        await CarryOutAsync(orderId);

        Assert.Equal(0, await other!.WaitAsync(TimeSpan.FromMinutes(1)));
        Assert.Null(await Send(new GetArrestByIdQuery(r.ArrestId)));
    }

    private void WaitUntilSomebodyWaits()
    {
        // The guard is long: it is for a change that lets nobody wait any more, not for a slow machine.
        var since = Stopwatch.StartNew();
        while (_database!.Query("SELECT 1 FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'").Count == 0)
        {
            Assert.True(since.Elapsed < TimeSpan.FromMinutes(2), "Nobody waited for the row.");
            Thread.Sleep(20);
        }
    }

    /// <summary>
    /// Evidence, a hold on it and a release of one name their report with no foreign key (1.11): each save holds the report's row, so
    /// one that meets the removal waits for it and is refused, and leaves nothing that names a report that is gone.
    /// </summary>
    private async Task RefusedWhenItsReportHasGoneAsync(string what)
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        Task? other = null;
        Executor.AfterIntent = _ =>
        {
            other = Task.Run(() => AddAsync(what, r.ArrestId));
            WaitUntilSomebodyWaits();
        };

        await CarryOutAsync(orderId);

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => other!.WaitAsync(TimeSpan.FromMinutes(1)));
        await using var db = CreateDb();
        Assert.Equal((0, 0, 0), (await db.EvidenceItems.IgnoreQueryFilters().CountAsync(), await db.EvidenceHolds.IgnoreQueryFilters().CountAsync(),
            await db.EvidenceHoldReleases.IgnoreQueryFilters().CountAsync()));
    }

    [PostgresFact]
    public Task Evidence_taken_in_while_its_report_goes_is_refused() => RefusedWhenItsReportHasGoneAsync("an item");

    [PostgresFact]
    public Task A_hold_placed_while_its_report_goes_is_refused() => RefusedWhenItsReportHasGoneAsync("a hold");

    [PostgresFact]
    public Task A_hold_released_while_its_report_goes_is_refused() => RefusedWhenItsReportHasGoneAsync("a release");

    /// <summary>The other way round: the hold was first, so the order waits for it and then finds it.</summary>
    [PostgresFact]
    public async Task A_hold_placed_just_before_its_report_goes_stops_the_order()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        Task refused;
        await using (var db = CreateDb())
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            db.EvidenceHolds.Add(HoldOn(r.ArrestId));
            await db.SaveChangesAsync();
            refused = Task.Run(() => CarryOutAsync(orderId));
            await Task.Run(WaitUntilSomebodyWaits);
            await transaction.CommitAsync();
        }

        await Assert.ThrowsAsync<DomainException>(() => refused.WaitAsync(TimeSpan.FromMinutes(1)));
        Assert.NotNull(await Send(new GetArrestByIdQuery(r.ArrestId)));
        await using var after = CreateDb();
        Assert.Equal(r.ArrestId, (await after.EvidenceHolds.SingleAsync()).OwnerId);
    }

    private static readonly EvidencePerson Technician = new(Guid.NewGuid(), "E. Technician", "4471");

    private EvidenceHold HoldOn(Guid arrestId) => EvidenceHold.OnReport(JurisdictionId, AgencyA, InvolvementOwnerTypes.Arrest, arrestId,
        new EvidenceHoldTerms(EvidenceHoldReason.Prosecutor, null, null, "Kept for the prosecutor."), Technician, DateTime.UtcNow);

    /// <summary>What the pages' own handlers save once they have looked at the report: only the save matters here.</summary>
    private async Task AddAsync(string what, Guid arrestId)
    {
        await using var db = CreateDb();
        object added = what switch
        {
            "an item" => Naming<EvidenceItem>(arrestId),
            "a hold" => HoldOn(arrestId),
            _ => Naming<EvidenceHoldRelease>(arrestId),
        };
        db.Add(added);
        await db.SaveChangesAsync();
    }

    /// <summary>An otherwise empty row that names the arrest: it is refused before it would be written.</summary>
    private static T Naming<T>(Guid arrestId) where T : class
    {
        var row = (T)Activator.CreateInstance(typeof(T), nonPublic: true)!;
        typeof(T).GetProperty(nameof(EvidenceItem.OwnerType))!.SetValue(row, InvolvementOwnerTypes.Arrest);
        typeof(T).GetProperty(nameof(EvidenceItem.OwnerId))!.SetValue(row, arrestId);
        return row;
    }

    /// <summary>
    /// Roadmap 1.20 PR 4c, D29: a real copy of the database put back in its place, as a restore does, with the accounts and the
    /// journal as they are.
    /// </summary>
    [PostgresFact]
    public async Task What_a_restored_backup_brought_back_is_removed_again_on_postgres()
    {
        var (r, orderId, ids) = await RemovedAsync();
        await RestoreAsync();
        Assert.True((await TracesAsync(ids, MayNameIt)).Count > 20);
        Assert.Equal(CourtOrders.Confirmed, (await GetAsync(orderId)).Status);

        var report = await CheckAsync();

        Assert.Equal(new CourtOrderRestoreReport(Entries: 1, RemovedAgain: 1, Unresolved: 0, Held: 0, Damaged: 0), report);
        Assert.Empty(await TracesAsync(ids, MayNameIt));
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        Assert.NotNull(await Send(new GetIncidentByIdQuery(r.IncidentId)));
        Assert.Equal(0, (await CheckAsync()).RemovedAgain);
    }

    [PostgresFact]
    public async Task What_cannot_be_removed_again_is_hidden_on_postgres_until_it_can()
    {
        var (r, orderId, ids) = await RemovedAsync();
        await RestoreAsync();
        await using (var db = CreateDb())
        {
            db.EvidenceHolds.Add(HoldOn(r.ArrestId));
            await db.SaveChangesAsync();
        }

        var report = await CheckAsync();

        Assert.Equal((0, 1, 1), (report.RemovedAgain, report.Unresolved, report.Held));
        Assert.True((await MarksOfAsync(r.ArrestId)).HasFlag(RecordRestrictions.HeldForCourtOrder));
        await using (var db = CreateDb())
        {
            Assert.True(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == r.ArrestId));
            await db.EvidenceHolds.IgnoreQueryFilters().ExecuteDeleteAsync();
        }

        Assert.Equal(1, (await CheckAsync()).RemovedAgain);
        Assert.Empty(await TracesAsync(ids, MayNameIt));
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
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
