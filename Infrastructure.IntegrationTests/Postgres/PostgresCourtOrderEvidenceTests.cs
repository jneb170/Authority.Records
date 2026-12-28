using Infrastructure.IntegrationTests.CourtOrderRegister;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Npgsql;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.Persistence;
using Shared.Infrastructure.Persistence.Migrations;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The checked exemption in the chain of custody's triggers (roadmap 1.20 PR 4d; 1.11, D6 and D28), on PostgreSQL, the only database that has
/// them: a row of evidence is deleted only in a transaction that says it carries out a court order, and only once the report the row belongs
/// to is gone; and a whole order passes them, with the foreign keys of the real schema.
/// </summary>
public sealed class PostgresCourtOrderEvidenceTests : CourtOrderEvidenceHarness
{
    // Initialized before the harness builds its services, and built by the migrations, which alone create the triggers: the harness finds the
    // tables there and creates nothing.
    private readonly PostgresTestDatabase? _database = PostgresTestServer.IsConfigured ? Migrated() : null;
    private readonly PostgresTestDatabase? _accountsDatabase = PostgresTestServer.IsConfigured ? new PostgresTestDatabase() : null;

    private readonly TestFieldKeys _keys = new();

    private static PostgresTestDatabase Migrated()
    {
        var database = new PostgresTestDatabase();
        try
        {
            using var app = database.CreateAppContext();
            app.Database.Migrate();
            return database;
        }
        catch
        {
            database.Dispose();
            throw;
        }
    }

    protected override Action<DbContextOptionsBuilder>? Accounts => _accountsDatabase is null ? null : o => o.UseNpgsql(_accountsDatabase.ConnectionString);

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IFieldProtector>(_ => _keys.Protector);
        if (_database is null || _accountsDatabase is null)
            return;
        using (var accounts = _accountsDatabase.CreateAuthContext())
            accounts.Database.EnsureCreated();
        services.RemoveAll<AppDbContext>();
        services.AddScoped<AppDbContext>(sp => ActivatorUtilities.CreateInstance<AppDbContext>(sp,
            new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(_database.ConnectionString, npgsql => npgsql.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery)) // as in production
                .AddInterceptors([new AuditInterceptor(sp.GetRequiredService<IModificationContext>()), .. sp.GetServices<AuditRowMacInterceptor>()]).Options));
    }

    protected override void BackUpRecords() => _database!.BackUp();
    protected override void RestoreRecords() => _database!.Restore();

    public override void Dispose()
    {
        base.Dispose();
        _database?.Dispose();
        _accountsDatabase?.Dispose();
        _keys.Dispose();
    }

    [PostgresFact]
    public Task A_removed_arrest_takes_its_evidence_and_the_whole_chain_with_it_on_postgres() => TheWholeChainGoesWithTheArrestAsync();

    [PostgresFact]
    public Task Evidence_taken_on_a_restored_record_goes_with_it_once_the_item_is_dealt_with_on_postgres() =>
        EvidenceTakenOnARestoredRecordGoesOnceItIsDealtWithAsync();

    [PostgresFact]
    public Task A_request_that_also_has_an_item_of_a_report_that_stays_keeps_its_row_and_its_terms_on_postgres() => ARequestWithAnItemThatStaysKeepsItsRowAsync();

    [PostgresFact]
    public Task A_hold_on_another_report_that_lists_the_item_stops_the_order_until_it_is_lifted_on_postgres() => AHoldOnAnotherReportThatListsTheItemStopsTheOrderAsync();

    [PostgresFact]
    public Task After_a_restore_what_was_recorded_of_the_evidence_since_is_asked_on_postgres() => WhatWasRecordedOfTheEvidenceSinceTheRestoreIsAskedAsync(true, true);

    [PostgresFact]
    public Task A_restored_request_that_was_given_an_item_that_stays_is_kept_on_postgres() => ARestoredRequestWithAnItemThatStaysIsKeptAsync();

    [PostgresFact]
    public Task A_request_that_two_records_share_waits_for_the_last_of_them_on_postgres() => ARequestThatTwoRecordsShareWaitsForTheLastOfThemAsync();

    /// <summary>
    /// Runs one statement in a transaction of its own, which says first that it carries out an order when <paramref name="marker"/> is given, and
    /// answers the SQLSTATE of its refusal, or null when it was let through and committed.
    /// </summary>
    private async Task<string?> RunAsync(string sql, string? marker)
    {
        await using var db = CreateDb();
        await using var transaction = await db.Database.BeginTransactionAsync();
        if (marker is not null)
            await db.Database.ExecuteSqlRawAsync("SELECT set_config('" + EvidenceCourtOrderExemption.Marker + "', {0}, true)", marker);
        try
        {
            await db.Database.ExecuteSqlRawAsync(sql);
            await transaction.CommitAsync();
            return null;
        }
        catch (PostgresException refusal)
        {
            return refusal.SqlState;
        }
    }

    /// <summary>The deletes of one item's chain, in the order the foreign keys allow, each by the item or the request it belongs to.</summary>
    private static IEnumerable<(string Table, string Sql)> DeletesOf(Chain chain)
    {
        string OfItem(string table) => $"DELETE FROM \"{table}\" WHERE \"EvidenceItemId\" = '{chain.Item:D}'";
        yield return ("EvidenceDispositionOutcomes", OfItem("EvidenceDispositionOutcomes"));
        yield return ("EvidenceDispositionDecisions", OfItem("EvidenceDispositionDecisions"));
        yield return ("EvidenceSignOffs", OfItem("EvidenceSignOffs"));
        yield return ("EvidenceDispositionTerms", $"DELETE FROM \"EvidenceDispositionTerms\" WHERE \"EvidenceDispositionRequestId\" = '{chain.Request:D}'");
        yield return ("EvidenceDispositionItems", OfItem("EvidenceDispositionItems"));
        yield return ("EvidenceInventoryLines", OfItem("EvidenceInventoryLines"));
        yield return ("EvidenceHoldReleases",
            $"DELETE FROM \"EvidenceHoldReleases\" WHERE \"EvidenceHoldId\" IN (SELECT \"Id\" FROM \"EvidenceHolds\" WHERE \"EvidenceItemId\" = '{chain.Item:D}')");
        yield return ("EvidenceHolds", OfItem("EvidenceHolds"));
        yield return ("EvidenceCustodyEvents", OfItem("EvidenceCustodyEvents"));
        yield return ("EvidenceDispositionRequests", $"DELETE FROM \"EvidenceDispositionRequests\" WHERE \"Id\" = '{chain.Request:D}'");
        yield return ("EvidenceItems", $"DELETE FROM \"EvidenceItems\" WHERE \"Id\" = '{chain.Item:D}'");
    }

    [PostgresFact]
    public async Task A_row_of_evidence_is_deleted_only_for_a_court_order_and_only_once_its_report_is_gone()
    {
        var order = Guid.NewGuid().ToString("D");
        var r = await WithoutTextArrestAsync();
        // One item taken in on an arrest that is there, and one on a report that is gone: no incident, arrest or citation has that id.
        var there = await EvidenceAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        var gone = await EvidenceAsync(InvolvementOwnerTypes.Arrest, Guid.NewGuid());
        var before = await RowsAsync();
        Assert.Equal(EvidenceCourtOrderExemption.ExemptTables.Order(), DeletesOf(gone).Select(d => d.Table).Order());

        foreach (var (table, sql) in DeletesOf(gone).Concat(DeletesOf(there)))
        {
            // Nobody said that an order is carried out, or what was said is no order's id.
            Assert.True(await RunAsync(sql, marker: null) == EvidenceAppendOnlyTriggers.RefusedSqlState, $"{table}: deleted with nothing said");
            Assert.True(await RunAsync(sql, marker: "yes") == EvidenceAppendOnlyTriggers.RefusedSqlState, $"{table}: deleted for no order");
        }
        // An order is carried out, and the report is still there.
        foreach (var (table, sql) in DeletesOf(there))
            Assert.True(await RunAsync(sql, order) == EvidenceAppendOnlyTriggers.RefusedSqlState, $"{table}: deleted while its report is there");
        // Never a change, never a whole table, and never a count, whatever is said.
        foreach (var table in EvidenceCourtOrderExemption.InsertOnlyTables)
            Assert.True(await RunAsync($"UPDATE \"{table}\" SET \"Id\" = \"Id\"", order) == EvidenceAppendOnlyTriggers.RefusedSqlState, $"{table}: changed");
        foreach (var table in EvidenceCourtOrderExemption.ExemptTables)
            Assert.True(await RunAsync($"TRUNCATE \"{table}\" CASCADE", order) == EvidenceAppendOnlyTriggers.RefusedSqlState, $"{table}: emptied");
        Assert.Equal(EvidenceAppendOnlyTriggers.RefusedSqlState, await RunAsync("DELETE FROM \"EvidenceInventories\"", order));
        Assert.Equal(before, await RowsAsync());

        // The order's own deletes of what belongs to the report that is gone, in one transaction as the executor runs them.
        await using (var db = CreateDb())
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await db.Database.ExecuteSqlRawAsync("SELECT set_config('" + EvidenceCourtOrderExemption.Marker + "', {0}, true)", order);
            foreach (var (_, sql) in DeletesOf(gone))
                Assert.True(await db.Database.ExecuteSqlRawAsync(sql) >= 1, sql);
            await transaction.CommitAsync();
        }

        var after = await RowsAsync();
        Assert.All(EvidenceCourtOrderExemption.ExemptTables, table => Assert.True(after[table] * 2 == before[table], $"{table}: {before[table]} rows, then {after[table]}"));
        // What was said ended with its transaction.
        Assert.Equal(EvidenceAppendOnlyTriggers.RefusedSqlState, await RunAsync($"DELETE FROM \"EvidenceItems\" WHERE \"Id\" = '{there.Item:D}'", marker: null));
    }

    [PostgresFact]
    public async Task A_request_and_its_terms_stay_while_an_item_on_it_is_of_a_report_that_is_there()
    {
        var order = Guid.NewGuid().ToString("D");
        var r = await WithoutTextArrestAsync();
        var there = await EvidenceAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        var gone = await EvidenceAsync(InvolvementOwnerTypes.Arrest, Guid.NewGuid());
        // The request of the item whose report is gone has the other item on it as well, taken off since.
        await PlaceAsync(gone.Request, there.Item, there.Event, Modules.Records.Domain.Entities.Evidence.EvidenceDispositionItemState.Removed);

        Assert.Equal(EvidenceAppendOnlyTriggers.RefusedSqlState,
            await RunAsync($"DELETE FROM \"EvidenceDispositionTerms\" WHERE \"EvidenceDispositionRequestId\" = '{gone.Request:D}'", order));
        Assert.Equal(EvidenceAppendOnlyTriggers.RefusedSqlState,
            await RunAsync($"DELETE FROM \"EvidenceDispositionRequests\" WHERE \"Id\" = '{gone.Request:D}'", order));
        // What the request holds of the item whose report is gone can go.
        Assert.Null(await RunAsync($"DELETE FROM \"EvidenceSignOffs\" WHERE \"EvidenceDispositionRequestId\" = '{gone.Request:D}' AND \"EvidenceItemId\" = '{gone.Item:D}'", order));
    }

    [PostgresFact]
    public async Task Taking_the_exemption_back_leaves_the_triggers_as_they_were()
    {
        var order = Guid.NewGuid().ToString("D");
        var gone = await EvidenceAsync(InvolvementOwnerTypes.Arrest, Guid.NewGuid());
        var item = $"DELETE FROM \"EvidenceInventoryLines\" WHERE \"EvidenceItemId\" = '{gone.Item:D}'";
        await using (var db = CreateDb())
            await db.Database.ExecuteSqlRawAsync(EvidenceCourtOrderExemption.Drop().Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal));

        Assert.Equal(EvidenceAppendOnlyTriggers.RefusedSqlState, await RunAsync(item, order));
        Assert.Equal(EvidenceAppendOnlyTriggers.RefusedSqlState, await RunAsync("TRUNCATE \"EvidenceCustodyEvents\" CASCADE", order));
        Assert.Empty(_database!.Query("SELECT proname::text FROM pg_proc WHERE proname LIKE 'evidence\\_%' ESCAPE '\\'"));

        await using (var db = CreateDb())
            await db.Database.ExecuteSqlRawAsync(EvidenceCourtOrderExemption.Create().Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal));
        Assert.Null(await RunAsync(item, order));
    }
}
