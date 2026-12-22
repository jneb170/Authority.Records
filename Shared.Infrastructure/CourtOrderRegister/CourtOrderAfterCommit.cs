using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>
/// What is left to do once an order's records are deleted for good (roadmap 1.20, D31 and A4): delete their files, which no
/// rollback could have brought back, say on the order that it is carried out once the last is gone, and mark the journal's
/// entries complete. Everything it does can be done again, so it runs right after the commit and then in the background until
/// nothing is left.
/// </summary>
public sealed class CourtOrderAfterCommit(IServiceScopeFactory scopes, ICourtOrderJournalStore journal, ILogger<CourtOrderAfterCommit> logger)
{
    /// <summary>How old an intent must be before it is reported: a younger one may belong to an order being carried out now.</summary>
    internal static readonly TimeSpan IntentGrace = TimeSpan.FromMinutes(30);

    // One pass at a time: the pass after a commit and the background one would try the same files.
    private readonly SemaphoreSlim _one = new(1, 1);

    // Said once per process, not every pass.
    private readonly ConcurrentDictionary<Guid, bool> _reported = new();

    /// <summary>A pass for one order right after its commit. The order is carried out whatever happens here: the background pass tries again.</summary>
    public async Task TryRunAsync(Guid orderId, CancellationToken cancellationToken)
    {
        try
        {
            await RunAsync(orderId, cancellationToken);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "The files of court order {OrderId} are not all deleted yet; trying again shortly.", orderId);
        }
    }

    /// <summary>Works off one order, or with null every order that has something left.</summary>
    public async Task RunAsync(Guid? orderId, CancellationToken cancellationToken)
    {
        await _one.WaitAsync(cancellationToken);
        try
        {
            using var system = SystemAccess.Begin();
            foreach (var (id, jurisdictionId) in await OrdersWithFilesAsync(orderId, cancellationToken))
                await DeleteFilesAsync(id, jurisdictionId, cancellationToken);
            await CompleteJournalAsync(orderId, cancellationToken);
        }
        finally
        {
            _one.Release();
        }
    }

    private async Task<List<(Guid Id, Guid JurisdictionId)>> OrdersWithFilesAsync(Guid? orderId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return (await db.CourtOrders.IgnoreQueryFilters().AsNoTracking()
                .Where(o => o.CarriedOutAtUtc != null && o.Status == CourtOrders.Confirmed && (orderId == null || o.Id == orderId))
                .Select(o => new { o.Id, o.JurisdictionId }).ToListAsync(cancellationToken))
            .Select(o => (o.Id, o.JurisdictionId)).ToList();
    }

    private async Task DeleteFilesAsync(Guid orderId, Guid jurisdictionId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(jurisdictionId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var files = await db.CourtOrderPendingFiles.Where(f => f.OrderId == orderId).ToListAsync(cancellationToken);
        var left = 0;
        foreach (var file in files)
        {
            try
            {
                await DeleteAsync(scope.ServiceProvider, file, cancellationToken);
                db.CourtOrderPendingFiles.Remove(file);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                left++;
                file.Failed(DateTime.UtcNow);
                logger.LogError(exception, "File {PendingFileId} of court order {OrderId} could not be deleted (attempt {Attempt}).",
                    file.Id, orderId, file.Attempts);
            }
        }
        if (left == 0)
            (await db.CourtOrders.IgnoreQueryFilters().FirstAsync(o => o.Id == orderId, cancellationToken)).FilesDeleted();
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Deletes the file and looks again: only a file that is no longer there is taken off the list.</summary>
    private static async Task DeleteAsync(IServiceProvider services, CourtOrderPendingFile file, CancellationToken cancellationToken)
    {
        Stream? still;
        switch (file.Store)
        {
            case CourtOrderPendingFile.MugshotStore:
                var photos = services.GetRequiredService<IMugshotStorageService>();
                await photos.DeleteAsync(file.Key, cancellationToken);
                still = await photos.OpenReadAsync(file.Key, cancellationToken);
                break;
            case CourtOrderPendingFile.RecordFileStore:
                var records = services.GetRequiredService<IRecordFileStore>();
                await records.DeleteAsync(file.Key, cancellationToken);
                still = await records.OpenReadAsync(file.Key, cancellationToken);
                break;
            default:
                throw new InvalidOperationException("A store this version does not know.");
        }
        if (still is null)
            return;
        await still.DisposeAsync();
        throw new IOException("The file is still there after it was deleted.");
    }

    /// <summary>
    /// Marks complete the entries whose scope line names them: their transaction was committed. Any other entry is an intent
    /// whose attempt was rolled back or never ended. It is reported, and what it names is never touched on its word: the records
    /// are still the agency's, and a person carries the order out again (A4).
    /// </summary>
    private async Task CompleteJournalAsync(Guid? orderId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var accounts = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var open = await accounts.CourtOrderJournalEntries.Where(e => e.CompletedAtUtc == null && (orderId == null || e.OrderId == orderId))
            .ToListAsync(cancellationToken);
        if (open.Count == 0)
            return;

        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var orders = open.Select(e => e.OrderId).Distinct().ToList();
        var carriedOut = (await db.CourtOrders.IgnoreQueryFilters().AsNoTracking().Where(o => orders.Contains(o.Id))
                .SelectMany(o => o.ScopeLines.Where(l => l.JournalEntryId != null), (_, l) => l.JournalEntryId!.Value).ToListAsync(cancellationToken))
            .ToHashSet();
        foreach (var entry in open)
        {
            if (carriedOut.Contains(entry.Id))
            {
                await SweepAsync(db, entry, cancellationToken);
                entry.Complete(DateTime.UtcNow);
                await journal.WriteCompletionAsync(entry, cancellationToken);
                await accounts.SaveChangesAsync(cancellationToken);
            }
            else if (entry.WrittenAtUtc < DateTime.UtcNow - IntentGrace && _reported.TryAdd(entry.Id, true))
            {
                logger.LogWarning(
                    "Journal entry {EntryId} of court order {OrderId} was never completed: that attempt to carry the order out did not finish. "
                    + "Nothing was deleted by it. If the order is not carried out, somebody has to do it again.", entry.Id, entry.OrderId);
            }
        }
    }

    /// <summary>
    /// A request that was already running while the order was carried out can have written a row that names a record it no longer
    /// finds: no foreign key holds most of them. Such a row belongs to a record that is gone, and goes too.
    /// </summary>
    private async Task SweepAsync(AppDbContext db, CourtOrderJournalEntry entry, CancellationToken cancellationToken)
    {
        var content = System.Text.Json.JsonSerializer.Deserialize<CourtOrderJournalContent>(entry.Content, CourtOrderJournalFileStore.Json)!;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var tables = new CourtOrderTables(db);
        var gone = new List<(string Table, Guid Id, Guid Line)>();
        foreach (var (table, ids) in content.Rows)
            gone.AddRange(ids.Where(id => Guid.TryParse(id, out _)).Select(id => (table, Guid.Parse(id), entry.LineId)));
        var rows = new CourtOrderRows();
        await new CourtOrderWalk(tables).FollowAsync(rows, gone, null, [CourtOrderKeyRule.GoesWith], cancellationToken);
        var journaled = gone.Select(g => (g.Table, g.Id)).ToHashSet();
        var swept = 0;
        foreach (var table in tables.InDeleteOrder(rows.Tables))
            foreach (var by in rows.In(table.Name).Values.Where(r => r.Id is not { } id || !journaled.Contains((table.Name, id)))
                         .GroupBy(r => r.Id is null ? r.Column : table.KeyColumns[0]))
                swept += await tables.DeleteAsync(table, by.Key, by.Select(r => r.Id ?? r.Of).Distinct().ToList(), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (swept > 0)
            logger.LogWarning("Deleted {Count} rows written about a removed record while court order {OrderId} was carried out.", swept, entry.OrderId);
    }
}

/// <summary>Runs <see cref="CourtOrderAfterCommit"/> at start, so what a stopped process left is finished first, and then every minute.</summary>
internal sealed class CourtOrderAfterCommitService(CourtOrderAfterCommit work, ILogger<CourtOrderAfterCommitService> logger) : BackgroundService
{
    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Off the host's start: on SQLite an async query completes synchronously, inside StartAsync.
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await work.RunAsync(null, stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(exception, "The work left by carried-out court orders failed; trying again shortly.");
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                await Task.Delay(Pause, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
