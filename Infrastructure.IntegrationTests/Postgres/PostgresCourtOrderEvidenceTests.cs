using System.Diagnostics;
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
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;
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
public sealed class PostgresCourtOrderEvidenceTests : CourtOrderEvidenceAnswerHarness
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

    protected override bool OtherWritesStay => true;

    protected override async Task ChangedMeanwhileAsync(AppDbContext db, Guid orderId)
    {
        await using var another = CreateDb();
        (await another.CourtOrders.SingleAsync(o => o.Id == orderId)).AnswerEvidence(CourtOrders.EvidenceToDo, Supervisor, DateTime.UtcNow);
        await another.SaveChangesAsync();
    }

    [PostgresFact]
    public async Task A_removed_arrest_takes_its_evidence_and_the_whole_chain_with_it_on_postgres()
    {
        var said = new List<string>();
        Executor.BeforeCommit = async db =>
            said.Add(await db.Database.SqlQueryRaw<string>("SELECT current_setting('" + EvidenceCourtOrderExemption.Marker + "', true) AS \"Value\"").SingleAsync());
        await TheWholeChainGoesWithTheArrestAsync();
        // In the order's own transaction, once its deletes are done: it says no more that it carries out an order.
        Assert.Equal([string.Empty], said);
    }

    [PostgresFact]
    public Task An_incident_takes_its_evidence_with_it_on_postgres() => AnIncidentTakesItsEvidenceWithItAsync();

    /// <summary>The terms' pointer at the name record is emptied past their trigger, which admits it for a court order alone, and the texts with it.</summary>
    [PostgresFact]
    public Task A_closed_return_stops_naming_a_removed_name_record_on_postgres() => AClosedReturnStopsNamingARemovedNameRecordAsync();

    [PostgresFact]
    public Task Earlier_terms_that_alone_name_a_removed_name_record_stop_naming_it_on_postgres() => EarlierTermsAloneStopNamingARemovedNameRecordAsync();

    /// <summary>The removal's own redaction of every typed column passes the triggers, when it is carried out and when the check repeats it after a restore.</summary>
    [PostgresFact]
    public Task A_person_is_taken_out_of_what_the_chain_says_on_postgres() => APersonIsTakenOutOfWhatTheChainSaysAsync();

    [PostgresFact]
    public Task An_order_on_one_person_goes_ahead_while_evidence_is_in_custody_on_postgres() => AnOrderOnOnePersonGoesAheadWhileEvidenceIsInCustodyAsync();

    /// <summary>Somebody else's answer is committed on a connection of its own while the order is being carried out.</summary>
    [PostgresFact]
    public Task An_answer_that_changes_while_the_order_is_carried_out_stops_it_on_postgres() => AnAnswerThatChangesWhileTheOrderIsCarriedOutStopsItAsync();

    [PostgresFact]
    public Task An_order_that_waits_for_its_evidence_waits_again_once_its_paper_is_corrected_on_postgres() => AnOrderThatWaitsForItsEvidenceWaitsAgainOnceCorrectedAsync();

    [PostgresFact]
    public Task Only_an_item_that_the_page_shows_is_left_to_another_order_on_postgres() => OnlyAnItemThatThePageShowsIsLeftToAnotherOrderAsync();

    [PostgresFact]
    public Task An_answer_given_since_the_order_was_shown_is_not_carried_out_unseen_on_postgres() => AnAnswerGivenSinceTheOrderWasShownIsNotCarriedOutUnseenAsync();

    [PostgresFact]
    public Task Evidence_on_a_linked_report_is_shown_before_the_order_goes_ahead_on_postgres() => EvidenceTheOrderHoldsNothingOnIsShownBeforeItGoesAheadAsync(LeftOn.LinkedReport);

    [PostgresFact]
    public Task Evidence_on_a_report_that_is_kept_is_shown_before_the_order_goes_ahead_on_postgres() => EvidenceTheOrderHoldsNothingOnIsShownBeforeItGoesAheadAsync(LeftOn.KeptReport);

    [PostgresFact]
    public Task Evidence_on_the_report_of_a_mistaken_arrest_is_shown_before_the_order_goes_ahead_on_postgres() =>
        EvidenceTheOrderHoldsNothingOnIsShownBeforeItGoesAheadAsync(LeftOn.ReportOfAMistakenArrest);

    [PostgresFact]
    public Task After_a_restore_the_order_is_finished_without_asking_again_on_postgres() => AfterARestoreTheOrderIsFinishedWithoutAskingAgainAsync();

    [PostgresFact]
    public Task A_filing_that_goes_with_the_person_does_not_quietly_end_a_hold_on_postgres() => AFilingThatGoesDoesNotQuietlyEndAHoldAsync(HeldBesides.Nothing);

    [PostgresFact]
    public Task A_day_that_counts_from_the_arrest_is_not_brought_forward_on_postgres() => ADayThatCountsFromTheArrestIsNotBroughtForwardAsync(KeptBy.Nothing);

    [PostgresFact]
    public Task A_day_that_counts_through_a_filing_that_goes_is_not_brought_forward_on_postgres() => ADayThatCountsThroughAFilingThatGoesIsNotBroughtForwardAsync();

    /// <summary>A refusal by the product's own triggers would come each time: it is an error to look into, not a change at the same moment to try again after.</summary>
    [PostgresFact]
    public async Task What_the_triggers_refuse_is_an_error_and_nothing_to_try_again()
    {
        var r = await WithoutTextArrestAsync();
        var item = await EvidenceAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await using (var db = CreateDb())
            await db.Database.ExecuteSqlRawAsync(EvidenceCourtOrderExemption.Drop().Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal));

        var refused = await Assert.ThrowsAsync<PostgresException>(() => CarryOutAsync(orderId));

        Assert.Equal(EvidenceAppendOnlyTriggers.RefusedSqlState, refused.SqlState);
        await using var after = CreateDb();
        Assert.Equal(item.Item, await after.EvidenceItems.IgnoreQueryFilters().Select(i => i.Id).SingleAsync());
        Assert.True(await after.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == r.ArrestId));
    }

    [PostgresFact]
    public Task A_hold_on_a_report_the_item_was_put_on_while_the_order_ran_stops_it_on_postgres() => AHoldOnAReportTheItemWasPutOnMeanwhileStopsTheOrderAsync();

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

    /// <summary>Gives every row of a table another text with its triggers off, as no application can: what stood there before a redaction.</summary>
    private Task<string?> SetPastTheTriggersAsync(string table, string column, string value) =>
        RunAsync($"ALTER TABLE \"{table}\" DISABLE TRIGGER USER; UPDATE \"{table}\" SET \"{column}\" = {value}; ALTER TABLE \"{table}\" ENABLE TRIGGER USER", marker: null);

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

    /// <summary>Whichever kind of report it is, and whichever way the row leads to it: while the report is there nothing of it goes, and once it is not, everything does.</summary>
    [PostgresFact]
    public async Task A_row_that_leads_to_a_report_waits_for_that_report_to_go_whatever_kind_it_is()
    {
        var order = Guid.NewGuid().ToString("D");
        var r = await WithoutTextArrestAsync();
        var citation = await CitationAsync(r.NameId, "CT-26-8");

        async Task<(string What, string Sql)[]> RowsOnAsync(string type, Guid report)
        {
            static string Delete(string table, Guid id) => $"DELETE FROM \"{table}\" WHERE \"Id\" = '{id:D}'";
            var item = await EvidenceAsync(type, report);
            var hold = await PlantAsync("EvidenceHolds", ("OwnerType", type), ("OwnerId", report));
            var lift = await PlantAsync("EvidenceHoldReleases", ("EvidenceHoldId", hold), ("Kind", EvidenceHoldReleaseKind.Lifted));
            var concluded = await PlantAsync("EvidenceHoldReleases", ("OwnerType", type), ("OwnerId", report), ("Kind", EvidenceHoldReleaseKind.ProsecutionConcluded));
            var link = await PlantAsync("EvidenceHoldReleases", ("OwnerType", type), ("OwnerId", report), ("EvidenceItemId", item.Item), ("Kind", EvidenceHoldReleaseKind.LinkEnded));
            return
            [
                ("the lift of a hold on the report", Delete("EvidenceHoldReleases", lift)), ("a hold on the report", Delete("EvidenceHolds", hold)),
                ("a prosecution's end", Delete("EvidenceHoldReleases", concluded)), ("a link's end", Delete("EvidenceHoldReleases", link)), .. DeletesOf(item),
            ];
        }

        foreach (var (type, there) in new[] { (InvolvementOwnerTypes.Incident, r.IncidentId), (InvolvementOwnerTypes.Arrest, r.ArrestId), (InvolvementOwnerTypes.Citation, citation) })
        {
            var ofThere = await RowsOnAsync(type, there);
            var kept = await RowsAsync();
            foreach (var (what, sql) in ofThere)
                Assert.True(await RunAsync(sql, order) == EvidenceAppendOnlyTriggers.RefusedSqlState, $"{type}, {what}: deleted while its report is there");
            Assert.Equal(kept, await RowsAsync());

            var ofGone = await RowsOnAsync(type, Guid.NewGuid());
            var both = await RowsAsync();
            Assert.All(EvidenceCourtOrderExemption.ExemptTables, table => Assert.True(both[table] > kept[table], $"{table}: no row whose report is gone"));
            foreach (var (what, sql) in ofGone)
                Assert.True(await RunAsync(sql, order) is null, $"{type}, {what}: refused though its report is gone");
            var after = await RowsAsync();
            Assert.All(EvidenceCourtOrderExemption.ExemptTables, table => Assert.Equal(kept[table], after[table]));
        }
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

    /// <summary>An item of the arrest that another incident lists: the order holds that incident's row as well.</summary>
    private async Task<(Record Arrest, Guid Other, Chain Item, Guid OrderId)> ListedElsewhereAsync()
    {
        var r = await WithoutTextArrestAsync();
        var other = await CreateIncidentAsync();
        var item = await EvidenceAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        await PlantAsync("PropertyInvolvements", ("PropertyItemId", item.Property), ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", other));
        return (r, other, item, await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));
    }

    /// <summary>The hold on the other report is being saved when the order comes: the order waits for it, and then finds it.</summary>
    [PostgresFact]
    public async Task A_hold_being_placed_on_another_report_that_lists_the_item_is_waited_for()
    {
        var (_, other, item, orderId) = await ListedElsewhereAsync();
        Task refused;
        await using (var db = CreateDb())
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            db.EvidenceHolds.Add(EvidenceHold.OnReport(JurisdictionId, AgencyA, InvolvementOwnerTypes.Incident, other,
                new EvidenceHoldTerms(EvidenceHoldReason.Prosecutor, null, null, "Kept for the prosecutor."),
                new EvidencePerson(Guid.NewGuid(), "E. Technician", "4471"), DateTime.UtcNow));
            await db.SaveChangesAsync();
            refused = Task.Run(() => CarryOutAsync(orderId));
            await Task.Run(WaitUntilSomebodyWaits);
            await transaction.CommitAsync();
        }

        var says = await Assert.ThrowsAsync<DomainException>(() => refused.WaitAsync(TimeSpan.FromMinutes(1)));

        Assert.Contains("A hold is in force on another report that lists its evidence.", says.Message, StringComparison.Ordinal);
        await using var after = CreateDb();
        Assert.Equal(item.Item, await after.EvidenceItems.IgnoreQueryFilters().Select(i => i.Id).SingleAsync());
    }

    /// <summary>
    /// Another transaction has written the other report and then writes the arrest: it waits for the order, and the order for it. The database ends one of
    /// them, here the order's, which is to be tried again and says so.
    /// </summary>
    [PostgresFact]
    public async Task An_order_that_waits_for_a_save_that_waits_for_it_is_one_to_try_again()
    {
        var (r, other, item, orderId) = await ListedElsewhereAsync();
        await using var saves = CreateDb();
        await using var transaction = await saves.Database.BeginTransactionAsync();
        // The database looks for such a circle once somebody has waited this long: the order does so first.
        await saves.Database.ExecuteSqlRawAsync("SET LOCAL deadlock_timeout = '5min'");
        await saves.Incidents.IgnoreQueryFilters().Where(i => i.Id == other).ExecuteUpdateAsync(s => s.SetProperty(i => i.Description, "Written first."));
        Task? second = null;
        Executor.BeforePlan = async db =>
        {
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM \"Arrests\" WHERE \"Id\" = {r.ArrestId} FOR UPDATE");
            second = Task.Run(() => saves.Arrests.IgnoreQueryFilters().Where(a => a.Id == r.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.ArrestNum, "AR-26-2ND")));
            await Task.Run(WaitUntilSomebodyWaits);
        };

        Assert.Equal("court-order.busy", (await Assert.ThrowsAsync<DomainException>(() => CarryOutAsync(orderId).WaitAsync(TimeSpan.FromMinutes(2)))).Code);

        Executor.BeforePlan = null;
        await second!.WaitAsync(TimeSpan.FromMinutes(1));
        await transaction.CommitAsync();
        await using (var db = CreateDb())
            Assert.Equal(item.Item, await db.EvidenceItems.IgnoreQueryFilters().Select(i => i.Id).SingleAsync());
    }

    /// <summary>Something that names the item, by a foreign key, was written after the look: the database refuses the item's delete, and the order is to be tried again.</summary>
    [PostgresFact]
    public async Task A_row_that_names_the_item_written_after_the_look_stops_the_order_and_goes_with_the_next_try()
    {
        var (r, _, item, orderId) = await ListedElsewhereAsync();
        Executor.BeforeDelete = _ => PlantAsync("EvidenceInventoryLines", ("EvidenceInventoryId", item.Count), ("EvidenceItemId", item.Item), ("Sequence", 2));

        Assert.Equal("court-order.busy", (await Assert.ThrowsAsync<DomainException>(() => CarryOutAsync(orderId))).Code);

        Executor.BeforeDelete = null;
        await using (var db = CreateDb())
            Assert.Equal(1, await db.Arrests.IgnoreQueryFilters().CountAsync(a => a.Id == r.ArrestId));
        await CarryOutAsync(orderId);
        await NoEvidenceIsLeftAsync();
    }

    [PostgresFact]
    public async Task A_request_and_its_terms_stay_while_an_item_on_it_is_of_a_report_that_is_there()
    {
        var order = Guid.NewGuid().ToString("D");
        var r = await WithoutTextArrestAsync();
        var there = await EvidenceAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        var gone = await EvidenceAsync(InvolvementOwnerTypes.Arrest, Guid.NewGuid());
        // The request of the item whose report is gone has the other item on it as well, taken off since.
        await PlaceAsync(gone.Request, there.Item, there.Event, EvidenceDispositionItemState.Removed);

        Assert.Equal(EvidenceAppendOnlyTriggers.RefusedSqlState,
            await RunAsync($"DELETE FROM \"EvidenceDispositionTerms\" WHERE \"EvidenceDispositionRequestId\" = '{gone.Request:D}'", order));
        Assert.Equal(EvidenceAppendOnlyTriggers.RefusedSqlState,
            await RunAsync($"DELETE FROM \"EvidenceDispositionRequests\" WHERE \"Id\" = '{gone.Request:D}'", order));
        // What the request holds of the item whose report is gone can go.
        Assert.Null(await RunAsync($"DELETE FROM \"EvidenceSignOffs\" WHERE \"EvidenceDispositionRequestId\" = '{gone.Request:D}' AND \"EvidenceItemId\" = '{gone.Item:D}'", order));
    }

    private async Task RunMigrationSqlAsync(string sql)
    {
        await using var db = CreateDb();
        await db.Database.ExecuteSqlRawAsync(sql.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal));
    }

    /// <summary>
    /// The second exemption (roadmap 1.20 PR 4d, second part): a typed word of an insert-only row is written over only in a transaction that says
    /// it carries out an order, only when nothing else of the row changes, and only by a text that carries a redaction's mark.
    /// </summary>
    [PostgresFact]
    public async Task A_typed_word_of_a_chain_is_written_over_only_for_a_court_order_and_only_by_a_redaction()
    {
        var order = Guid.NewGuid().ToString("D");
        var r = await WithoutTextArrestAsync();
        var there = await EvidenceAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        var before = await RowsAsync();
        Assert.Equal(EvidenceCourtOrderExemption.InsertOnlyTables.Except(["EvidenceInventoryLines", "EvidenceDispositionOutcomes"]).Order(),
            EvidenceCourtOrderRedaction.Texts.Keys.Order());

        var empty = 0;
        foreach (var (table, texts) in EvidenceCourtOrderRedaction.Texts)
            foreach (var column in texts)
            {
                // A column that has to have a text has none to be put where there was none.
                if (await SetPastTheTriggersAsync(table, column, "NULL") is null)
                {
                    empty++;
                    Assert.True(await RunAsync($"UPDATE \"{table}\" SET \"{column}\" = '{EvidenceCourtOrderRedaction.Mark}'", order) == EvidenceAppendOnlyTriggers.RefusedSqlState,
                        $"{table}.{column}: a text where there was none");
                }
                Assert.Null(await SetPastTheTriggersAsync(table, column, "''"));
                Assert.True(await RunAsync($"UPDATE \"{table}\" SET \"{column}\" = '{EvidenceCourtOrderRedaction.Mark}'", order) == EvidenceAppendOnlyTriggers.RefusedSqlState,
                    $"{table}.{column}: an empty text marked");
                Assert.Null(await SetPastTheTriggersAsync(table, column, "'Taken_from Ana Rivera, 100% of it!'"));
                var marked = $"UPDATE \"{table}\" SET \"{column}\" = 'Taken_from {EvidenceCourtOrderRedaction.Mark}, 100% of it!'";
                // Words that were never there, beside the mark; the words that were, in another order; and a wildcard where a letter was.
                foreach (var other in new[] { $"Nothing to say of {EvidenceCourtOrderRedaction.Mark}", $"Taken_from {EvidenceCourtOrderRedaction.Mark}, all of it!",
                             $"100% of it! {EvidenceCourtOrderRedaction.Mark} Taken_from", $"Taken_from {EvidenceCourtOrderRedaction.Mark}, 100% _f it!", $"%{EvidenceCourtOrderRedaction.Mark}",
                             // A mark where nothing was taken out: at the end, and between two words that are both still there.
                             $"Taken_from Ana Rivera, 100% of it!{EvidenceCourtOrderRedaction.Mark}", $"Taken_from {EvidenceCourtOrderRedaction.Mark}Ana Rivera, 100% of it!" })
                    Assert.True(await RunAsync($"UPDATE \"{table}\" SET \"{column}\" = '{other}'", order) == EvidenceAppendOnlyTriggers.RefusedSqlState,
                        $"{table}.{column}: rewritten as {other}");
                Assert.True(await RunAsync(marked, marker: null) == EvidenceAppendOnlyTriggers.RefusedSqlState, $"{table}.{column}: written with nothing said");
                Assert.True(await RunAsync(marked, marker: "yes") == EvidenceAppendOnlyTriggers.RefusedSqlState, $"{table}.{column}: written for no order");
                // Another text, with nothing to show that something was taken out; no text at all; and a redaction that also moves the row.
                Assert.True(await RunAsync($"UPDATE \"{table}\" SET \"{column}\" = 'Taken from somebody else'", order) == EvidenceAppendOnlyTriggers.RefusedSqlState,
                    $"{table}.{column}: another text");
                Assert.True(await RunAsync($"UPDATE \"{table}\" SET \"{column}\" = NULL", order) is not null, $"{table}.{column}: emptied");
                Assert.True(await RunAsync(marked + ", \"JurisdictionId\" = gen_random_uuid()", order) == EvidenceAppendOnlyTriggers.RefusedSqlState,
                    $"{table}.{column}: the row moved with it");
                Assert.True(await RunAsync(marked, order) is null, $"{table}.{column}: a redaction refused");
                // Written again as it is, it changes nothing, and that is refused as any change.
                Assert.True(await RunAsync(marked, order) == EvidenceAppendOnlyTriggers.RefusedSqlState, $"{table}.{column}: written as it was");
                // Another order's, of what the first one left.
                Assert.True(await RunAsync($"UPDATE \"{table}\" SET \"{column}\" = '{EvidenceCourtOrderRedaction.Mark} {EvidenceCourtOrderRedaction.Mark}, 100% of it!'", order) is null,
                    $"{table}.{column}: a second redaction refused");
            }
        Assert.True(empty > 0);
        // A request's terms stop pointing at a name record, and are never pointed at another.
        Assert.Equal(EvidenceAppendOnlyTriggers.RefusedSqlState,
            await RunAsync("UPDATE \"EvidenceDispositionTerms\" SET \"RecipientNameId\" = gen_random_uuid()", order));
        // The tables with no typed word take no change, whatever is said.
        foreach (var table in EvidenceCourtOrderExemption.InsertOnlyTables.Except(EvidenceCourtOrderRedaction.Texts.Keys))
            Assert.True(await RunAsync($"UPDATE \"{table}\" SET \"JurisdictionId\" = \"JurisdictionId\"", order) == EvidenceAppendOnlyTriggers.RefusedSqlState, $"{table}: changed");
        Assert.Equal(before, await RowsAsync());
        Assert.Equal(EvidenceAppendOnlyTriggers.RefusedSqlState, await RunAsync($"DELETE FROM \"EvidenceCustodyEvents\" WHERE \"EvidenceItemId\" = '{there.Item:D}'", order));
    }

    [PostgresFact]
    public async Task Taking_the_exemption_back_leaves_the_triggers_as_they_were()
    {
        var order = Guid.NewGuid().ToString("D");
        var gone = await EvidenceAsync(InvolvementOwnerTypes.Arrest, Guid.NewGuid());
        var item = $"DELETE FROM \"EvidenceInventoryLines\" WHERE \"EvidenceItemId\" = '{gone.Item:D}'";
        var word = $"UPDATE \"EvidenceCustodyEvents\" SET \"Reason\" = '{EvidenceCourtOrderRedaction.Mark}' WHERE \"EvidenceItemId\" = '{gone.Item:D}'";
        Assert.Null(await SetPastTheTriggersAsync("EvidenceCustodyEvents", "Reason", "'Quillfeather asked'"));
        // The second exemption first, as the migrations are taken back: it leaves the first as it was, to the letter.
        Assert.All(EvidenceCourtOrderRedaction.FunctionsBefore, function => Assert.Contains(function, EvidenceCourtOrderExemption.Create(), StringComparison.Ordinal));
        await RunMigrationSqlAsync(EvidenceCourtOrderRedaction.Drop());
        Assert.Equal(EvidenceAppendOnlyTriggers.RefusedSqlState, await RunAsync(word, order));
        Assert.Equal(["evidence_item_report_gone", "evidence_removal_order", "evidence_report_gone", "evidence_request_goes"],
            _database!.Query("SELECT proname::text FROM pg_proc WHERE proname LIKE 'evidence\\_%' ESCAPE '\\' ORDER BY 1"));
        await using (var db = CreateDb())
            await db.Database.ExecuteSqlRawAsync(EvidenceCourtOrderExemption.Drop().Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal));

        Assert.Equal(EvidenceAppendOnlyTriggers.RefusedSqlState, await RunAsync(item, order));
        Assert.Equal(EvidenceAppendOnlyTriggers.RefusedSqlState, await RunAsync("TRUNCATE \"EvidenceCustodyEvents\" CASCADE", order));
        Assert.Empty(_database!.Query("SELECT proname::text FROM pg_proc WHERE proname LIKE 'evidence\\_%' ESCAPE '\\'"));

        await using (var db = CreateDb())
            await db.Database.ExecuteSqlRawAsync(EvidenceCourtOrderExemption.Create().Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal));
        Assert.Equal(EvidenceAppendOnlyTriggers.RefusedSqlState, await RunAsync(word, order));
        await RunMigrationSqlAsync(EvidenceCourtOrderRedaction.Create());
        Assert.Null(await RunAsync(word, order));
        Assert.Null(await RunAsync(item, order));
    }
}
