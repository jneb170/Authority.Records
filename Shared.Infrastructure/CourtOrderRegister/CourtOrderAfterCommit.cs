using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Attachments;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.Audit.Values;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>
/// What is left to do once an order's records are deleted for good (roadmap 1.20, D31 and A4): mark the journal's entries
/// complete, delete what a request already running wrote about a record that was going, delete the files, which no rollback
/// could have brought back, and say on the order that it is carried out once the last is gone. Everything it does can be done
/// again, so it runs right after the commit and then in the background until nothing is left. What fails for one order is
/// logged and stops no other.
/// </summary>
public sealed class CourtOrderAfterCommit(
    IServiceScopeFactory scopes, ICourtOrderJournalStore journal, IAuditTombstones tombstones, AuditAlertBook alerts, ILogger<CourtOrderAfterCommit> logger)
{
    /// <summary>How old an intent must be before it is reported: a younger one may belong to an order being carried out now.</summary>
    internal static readonly TimeSpan IntentGrace = TimeSpan.FromMinutes(30);

    /// <summary>
    /// When the rows written meanwhile are looked for a second time: by then no request that read the record before it went is
    /// still running.
    /// </summary>
    internal static readonly TimeSpan SweepAgainAfter = TimeSpan.FromMinutes(10);

    /// <summary>
    /// How far back the second look goes: after a restart, which forgets which orders had theirs, and while a month's report is
    /// being prepared. One still being prepared a day later is not looked into again.
    /// </summary>
    internal static readonly TimeSpan SweepAgainWithin = TimeSpan.FromDays(1);

    /// <summary>
    /// How long before the commit a request can have begun that writes its audit entry only now: the entry says when it began. The entries
    /// from before then were emptied with the records.
    /// </summary>
    internal static readonly TimeSpan LongestRequest = TimeSpan.FromHours(1);

    // Of what the traces are looked for once more: a line that marks its record leaves it and everything about it (PR 6b).
    private static readonly string[] TakeAway = CourtOrders.Dispositions.Where(CourtOrders.TakesAway).ToArray();

    // One pass at a time: the pass after a commit and the background one would try the same files.
    private readonly SemaphoreSlim _one = new(1, 1);

    // Said once per process, not every pass.
    private readonly ConcurrentDictionary<Guid, bool> _reported = new();

    // The orders that had their second look.
    private readonly ConcurrentDictionary<Guid, bool> _sweptAgain = new();

    // The orders whose records were removed again after a restore, when, and which lines: their second look is counted from then,
    // and the records database may not say that they were carried out.
    private readonly ConcurrentDictionary<Guid, (DateTime At, IReadOnlySet<Guid> Lines, IReadOnlySet<Guid> Sealed)> _removedAgain = new();

    // The rows of another agency's own log that its administrator was told of. A restart forgets them, and the alerts are asked then.
    private readonly ConcurrentDictionary<Guid, bool> _told = new();

    // What an entry written meanwhile is known by and the second look cannot read any more. The journal holds neither, so a restart forgets them.
    private readonly ConcurrentDictionary<Guid, Known> _known = new();

    /// <param name="Since">When they went. No second look is a day away (<see cref="SweepAgainWithin"/>), and nothing that says who the person is stays longer.</param>
    /// <param name="Numbers">The numbers of the records that went, for an entry that names one by number alone.</param>
    /// <param name="People">Who was taken out of a record that stays: the register forgets them once the order is verified (D28), which can be before that look.</param>
    private sealed record Known(DateTime Since, IReadOnlyDictionary<(string RecordType, long Number), Guid> Numbers, IReadOnlyList<AuditPersonOnRecord> People);

    /// <summary>
    /// A pass for one order right after its commit, or with null for every order. An order is carried out whatever happens here: the
    /// background pass tries again.
    /// </summary>
    public async Task TryRunAsync(Guid? orderId, CancellationToken cancellationToken)
    {
        try
        {
            await RunAsync(orderId, cancellationToken);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "The work after court order {OrderId} was carried out is not finished; trying again shortly.", orderId?.ToString() ?? "(any)");
        }
    }

    /// <summary>
    /// The records of <paramref name="lines"/> were removed again after a restore, at <paramref name="at"/>. A request may have been
    /// running then too, so what it wrote about them is looked for once none can be. <paramref name="told"/> are the rows of other agencies' own
    /// logs that they were told of already. <paramref name="sealedRecords"/> are those of the records that were sealed: a backup from before the order was entered
    /// has no line that says so.
    /// </summary>
    internal void RemovedAgain(Guid orderId, IEnumerable<Guid> lines, IEnumerable<Guid> told, IEnumerable<Guid> sealedRecords, DateTime at)
    {
        foreach (var row in told)
            _told.TryAdd(row, true);
        _removedAgain.AddOrUpdate(orderId, _ => (at, lines.ToHashSet(), sealedRecords.ToHashSet()),
            (_, before) => (at, before.Lines.Union(lines).ToHashSet(), before.Sealed.Union(sealedRecords).ToHashSet()));
    }

    /// <summary>
    /// The numbers of the records that an order's removal took, and whom it took out of those that stay, kept until its second look is done, and for a day at most:
    /// one whose files alone came back has none, and a month being prepared for the state can put it off for as long.
    /// </summary>
    internal void Knows(Guid orderId, IReadOnlyDictionary<(string RecordType, long Number), Guid> numbers, IReadOnlyList<AuditPersonOnRecord> people, DateTime at) =>
        _known[orderId] = new Known(at, numbers, people);

    /// <summary>Whether something of an order's records or person is still kept for its second look.</summary>
    internal bool StillKnows(Guid orderId) => _known.ContainsKey(orderId);

    /// <summary>
    /// Says on the order that something it took is gone only now (<see cref="CourtOrder.LastClearedAtUtc"/>). A statement of its own: the version a person's next step
    /// is compared with stays as it was, and nobody changed the order.
    /// </summary>
    internal static Task GoneNowAsync(AppDbContext db, Guid orderId, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        return db.CourtOrders.IgnoreQueryFilters().Where(o => o.Id == orderId)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.LastClearedAtUtc, now), cancellationToken);
    }

    /// <summary>Works off one order, or with null every order that has something left.</summary>
    public async Task RunAsync(Guid? orderId, CancellationToken cancellationToken)
    {
        await _one.WaitAsync(cancellationToken);
        try
        {
            using var system = SystemAccess.Begin();
            using var valuesLeftOut = RecordValueCapture.Suppress();
            var longAgo = DateTime.UtcNow - SweepAgainWithin;
            foreach (var known in _known.Where(k => k.Value.Since < longAgo).ToList())
                _known.TryRemove(known);
            // The journal first: that the records' own transaction was committed is known now, whatever fails after it.
            foreach (var order in await OrdersToSweepAsync(orderId, cancellationToken))
                await ForOneAsync(order, () => SweepAsync(order, cancellationToken));
            foreach (var (id, jurisdictionId) in await OrdersWithFilesAsync(orderId, cancellationToken))
                await ForOneAsync(id, () => DeleteFilesAsync(id, jurisdictionId, cancellationToken));
        }
        finally
        {
            _one.Release();
        }
    }

    private async Task ForOneAsync(Guid orderId, Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "The work after court order {OrderId} was carried out is not finished; trying again shortly.", orderId);
        }
    }

    private async Task<List<(Guid Id, Guid JurisdictionId)>> OrdersWithFilesAsync(Guid? orderId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return (await db.CourtOrders.IgnoreQueryFilters().AsNoTracking()
                .Where(o => o.CarriedOutAtUtc != null && (orderId == null || o.Id == orderId)
                            && (o.Status == CourtOrders.Confirmed || db.CourtOrderPendingFiles.Any(f => f.OrderId == o.Id)))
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
        if (files.Count > left)
            await GoneNowAsync(db, orderId, cancellationToken);
        // A file written meanwhile can be found after the order was already said to be carried out.
        if (left == 0 && await db.CourtOrders.IgnoreQueryFilters().FirstAsync(o => o.Id == orderId, cancellationToken) is { Status: CourtOrders.Confirmed } order)
            order.FilesDeleted();
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Deletes the file and looks again: only a file that is no longer there is taken off the list.</summary>
    internal static async Task DeleteAsync(IServiceProvider services, CourtOrderPendingFile file, CancellationToken cancellationToken)
    {
        await InStoreAsync(file.Store, async () =>
        {
            switch (file.Store)
            {
                case CourtOrderPendingFile.MugshotStore:
                    await services.GetRequiredService<IMugshotStorageService>().DeleteAsync(file.Key, cancellationToken);
                    break;
                case CourtOrderPendingFile.RecordFileStore:
                    await services.GetRequiredService<IRecordFileStore>().DeleteWhereverAsync(file.Key, cancellationToken);
                    break;
                default:
                    throw new InvalidOperationException("A store this version does not know.");
            }
            return true;
        });
        if (await ExistsAsync(services, file.Store, file.Key, cancellationToken))
            throw new IOException("The file is still there after it was deleted.");
    }

    /// <summary>Whether the file is in its store, an attachment's also where the sweep for leftover files sets them aside (roadmap 1.8, D15).</summary>
    internal static Task<bool> ExistsAsync(IServiceProvider services, string store, string key, CancellationToken cancellationToken) =>
        InStoreAsync(store, async () =>
        {
            switch (store)
            {
                case CourtOrderPendingFile.MugshotStore:
                    await using (var photograph = await services.GetRequiredService<IMugshotStorageService>().OpenReadAsync(key, cancellationToken))
                        return photograph is not null;
                case CourtOrderPendingFile.RecordFileStore:
                    return await services.GetRequiredService<IRecordFileStore>().HoldsAnywhereAsync(key, cancellationToken);
                default:
                    throw new InvalidOperationException("A store this version does not know.");
            }
        });

    /// <summary>
    /// What a store throws names the file's path, and with it the record it was of: a log that also names the order must not (D21).
    /// Only the kind of failure goes on.
    /// </summary>
    private static async Task<bool> InStoreAsync(string store, Func<Task<bool>> work)
    {
        try
        {
            return await work();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new IOException($"The {store} file store failed ({exception.GetType().Name}, 0x{exception.HResult:X8}).");
        }
    }

    /// <summary>
    /// Marks complete the entries whose scope line, lift or order names them, since their transaction was committed, and answers their orders,
    /// with those whose second look is due: only of an order that took something away. One that marks its records left them as they were, and what
    /// is written about them is theirs. Any other entry is an intent whose attempt was rolled back or never ended. It is
    /// reported, and what it names is never touched on its word: the records are still the agency's, and a person carries the
    /// order out again (A4).
    /// </summary>
    private async Task<List<Guid>> OrdersToSweepAsync(Guid? orderId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var accounts = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var now = DateTime.UtcNow;
        var (oldest, latest) = (now - SweepAgainWithin, now - SweepAgainAfter);
        var again = (await accounts.CourtOrderJournalEntries.AsNoTracking()
                .Where(e => e.CompletedAtUtc >= oldest && e.CompletedAtUtc <= latest && (orderId == null || e.OrderId == orderId) && TakeAway.Contains(e.Disposition))
                .Select(e => e.OrderId).Distinct().ToListAsync(cancellationToken))
            .Where(id => !_sweptAgain.ContainsKey(id))
            .Union(_removedAgain.Where(o => o.Value.At >= oldest && o.Value.At <= latest && (orderId == null || o.Key == orderId)).Select(o => o.Key)).ToList();
        var open = await accounts.CourtOrderJournalEntries.Where(e => e.CompletedAtUtc == null && (orderId == null || e.OrderId == orderId))
            .ToListAsync(cancellationToken);
        if (open.Count == 0)
            return again;

        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var orders = open.Select(e => e.OrderId).Distinct().ToList();
        var carriedOut = (await db.CourtOrders.IgnoreQueryFilters().AsNoTracking().Where(o => orders.Contains(o.Id))
                .SelectMany(o => o.ScopeLines.Where(l => l.JournalEntryId != null), (_, l) => l.JournalEntryId!.Value).ToListAsync(cancellationToken))
            .Concat(await db.CourtOrders.IgnoreQueryFilters().AsNoTracking().Where(o => orders.Contains(o.Id) && o.Lift!.JournalEntryId != null)
                .Select(o => o.Lift!.JournalEntryId!.Value).ToListAsync(cancellationToken))
            // The end of a retained line is named by the line that ended (PR 7b-3).
            .Concat(await db.CourtOrders.IgnoreQueryFilters().AsNoTracking().Where(o => orders.Contains(o.Id))
                .SelectMany(o => o.ScopeLines.Where(l => l.EndedAtUtc != null && l.EndJournalEntryId != null), (_, l) => l.EndJournalEntryId!.Value)
                .ToListAsync(cancellationToken))
            // That an order was reduced is named by the order (PR 10b).
            .Concat(await db.CourtOrders.IgnoreQueryFilters().AsNoTracking().Where(o => orders.Contains(o.Id) && o.ReductionJournalEntryId != null)
                .Select(o => o.ReductionJournalEntryId!.Value).ToListAsync(cancellationToken))
            // And so is what became of its person (PR 10c).
            .Concat(await db.CourtOrders.IgnoreQueryFilters().AsNoTracking().Where(o => orders.Contains(o.Id) && o.PersonJournalEntryId != null)
                .Select(o => o.PersonJournalEntryId!.Value).ToListAsync(cancellationToken))
            .ToHashSet();
        foreach (var entry in open.Where(e => carriedOut.Contains(e.Id)))
        {
            try
            {
                // The file first: an entry the accounts database calls complete is not looked at again.
                entry.Complete(now);
                await journal.WriteCompletionAsync(entry, cancellationToken);
                await accounts.SaveChangesAsync(cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                accounts.Entry(entry).State = EntityState.Unchanged;
                logger.LogError(exception, "Journal entry {EntryId} of court order {OrderId} could not be marked complete; trying again shortly.",
                    entry.Id, entry.OrderId);
            }
        }
        foreach (var entry in open.Where(e => !carriedOut.Contains(e.Id) && e.WrittenAtUtc < now - IntentGrace && _reported.TryAdd(e.Id, true)))
            if (entry.Disposition == CourtOrderJournalEntry.Lifted)
                logger.LogWarning(
                    "Journal entry {EntryId} of court order {OrderId} was never completed: that attempt to lift the order, or to end the line of a record it keeps closed, "
                    + "did not finish, or its end was not recorded before a backup was restored. The system does not act on it. If the order is not lifted, "
                    + "its lift has to be confirmed again, and so has the end of a line that has not ended.", entry.Id, entry.OrderId);
            else if (entry.Disposition == CourtOrderJournalEntry.Reduced)
                logger.LogWarning(
                    "Journal entry {EntryId} of court order {OrderId} was never completed: that attempt to end the order did not finish, or its end was not recorded "
                    + "before a backup was restored. The system does not act on it. If the order has not ended, somebody has to end it again.", entry.Id, entry.OrderId);
            else if (entry.Disposition == CourtOrderJournalEntry.PersonOut)
                logger.LogWarning(
                    "Journal entry {EntryId} of court order {OrderId} was never completed: what it says of the order's person was not saved, a later entry has taken its "
                    + "place, or its end was not recorded before a backup was restored. The system does not act on it.", entry.Id, entry.OrderId);
            else
                logger.LogWarning(
                    "Journal entry {EntryId} of court order {OrderId} was never completed: that attempt to carry the order out did not finish, "
                    + "or its end was not recorded before a backup was restored. The system does not act on it. If the order is not carried out, "
                    + "somebody has to do it again.", entry.Id, entry.OrderId);
        return [.. again, .. open.Where(e => carriedOut.Contains(e.Id) && TakeAway.Contains(e.Disposition)).Select(e => e.OrderId).Distinct()];
    }

    /// <summary>
    /// A request that was already running while the order was carried out can have written rows that name a record it no longer
    /// finds: no foreign key holds most of them. Such a row belongs to a record that is gone, and goes too, by the rules it would
    /// have gone by, its photograph, narrative or file with it. A row that stays and names one loses the pointer. What no rule
    /// can put right is reported, for a person. Asked right after the commit, and once more when no such request can be running;
    /// while a month's report to the state is being prepared, again each minute, for a day at most (<see cref="SweepAgainWithin"/>).
    /// </summary>
    private async Task SweepAsync(Guid orderId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var accounts = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var entries = await accounts.CourtOrderJournalEntries.AsNoTracking()
            .Where(e => e.OrderId == orderId && e.CompletedAtUtc != null && TakeAway.Contains(e.Disposition)).ToListAsync(cancellationToken);
        var now = DateTime.UtcNow;
        var again = _removedAgain.GetValueOrDefault(orderId);
        // Only what this records database says was carried out, or was removed from it again: in one restored to before the order, the
        // records are there again.
        var written = await db.CourtOrders.IgnoreQueryFilters().AsNoTracking().Where(o => o.Id == orderId)
            .SelectMany(o => o.ScopeLines.Where(l => l.JournalEntryId != null), (_, l) => new { EntryId = l.JournalEntryId!.Value, l.RecordId, l.WasSealed })
            .ToListAsync(cancellationToken);
        var lines = written.Select(l => l.EntryId).ToHashSet();
        var ofSealed = written.Where(l => l.WasSealed).Select(l => l.RecordId).Concat(again.Sealed ?? Enumerable.Empty<Guid>()).ToHashSet();
        entries.RemoveAll(e => !lines.Contains(e.Id) && again.Lines?.Contains(e.LineId) != true);
        if (entries.Count == 0)
            return;
        // Who was taken out of a report is read by the name index, which is the jurisdiction's.
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(entries[0].JurisdictionId);
        var journaled = entries.ToDictionary(e => e.Id, e => JsonSerializer.Deserialize<CourtOrderJournalContent>(e.Content, CourtOrderJournalFileStore.Json)!);
        var gone = entries.SelectMany(e => journaled[e.Id].Rows
                .SelectMany(t => t.Value.Where(id => Guid.TryParse(id, out _)).Select(id => (Table: t.Key, Id: Guid.Parse(id), Line: e.LineId))))
            .ToList();

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var tables = new CourtOrderTables(db);
        var walk = new CourtOrderWalk(tables);
        var rows = new CourtOrderRows();
        var withRequests = await CourtOrderGather.WithRequestsAsync(tables, gone.Select(g => (g.Table, g.Id)).ToList(), cancellationToken);
        await walk.FollowAsync(rows, gone.Where(g => !withRequests.Contains((g.Table, g.Id))), null, [CourtOrderKeyRule.GoesWith], cancellationToken);
        // A request to dispose of evidence that the journal names is there again while an item on it stays: nothing of it is swept then.
        var requests = gone.Where(g => g.Table == CourtOrderGather.EvidenceRequests).ToList();
        var kept = await CourtOrderGather.RequestsKeptAsync(tables, rows, requests.Select(r => r.Id).ToList(), cancellationToken);
        await walk.FollowAsync(rows, requests.Where(r => !kept.Contains(r.Id)), null, [CourtOrderKeyRule.GoesWith], cancellationToken);
        while (await CourtOrderGather.TakeSharedAsync(db, walk, rows, [], cancellationToken))
        {
        }
        // Another agency's own log of a record the agencies share is not this order's to clear (the owner, 28 December 2026): the removal
        // repeated after a restore leaves it and tells that agency's administrator, and so does this of a row written meanwhile.
        var theirs = new CourtOrderRows();
        var leftTo = new HashSet<(Guid Id, Guid AgencyId, Guid OutputId)>();
        var journaledRows = gone.Select(g => (g.Table, g.Id)).ToHashSet();
        foreach (var log in CourtOrderGather.LogsOfTheirAgency)
            foreach (var row in await CourtOrderGather.OfOtherAgenciesAsync(
                         tables, log, rows.Ids(log).Where(id => !journaledRows.Contains((log, id))).ToList(), entries[0].AgencyId, cancellationToken))
                if (rows.Remove(log, row.Id.ToString("D")))
                {
                    theirs.Add(log, row.Id, Guid.Empty);
                    leftTo.Add(row);
                }
        await CourtOrderGather.TakeMessagesAsync(tables, rows, new Dictionary<Guid, Guid>(), new Dictionary<Guid, Guid>(), cancellationToken);
        foreach (var (_, store, key) in await CourtOrderGather.FilesAsync(tables, rows, cancellationToken))
            db.CourtOrderPendingFiles.Add(new CourtOrderPendingFile(orderId, store, key, DateTime.UtcNow));
        await db.SaveChangesAsync(cancellationToken);

        var (swept, unresolved) = (0, 0);
        foreach (var of in rows.Tables.ToList())
            foreach (var (store, key) in CourtOrderWalk.Naming(of, CourtOrderKeyRule.Empties, CourtOrderKeyRule.RefersTo, CourtOrderKeyRule.Stops))
            {
                var table = tables[store.Table];
                var found = (await tables.SelectAsync(table, table.Column(key.Column), rows.Ids(of), [table.Column(key.Column)], cancellationToken))
                    .Where(r => !rows.Has(store.Table, CourtOrderTables.KeyOf(table, r)) && !theirs.Has(store.Table, CourtOrderTables.KeyOf(table, r))).ToList();
                if (found.Count > 0 && table.HasOwnId && CourtOrderGather.LogsOfTheirAgency.Contains(store.Table))
                {
                    var others = await CourtOrderGather.OfOtherAgenciesAsync(
                        tables, store.Table, found.Select(r => CourtOrderTables.ToGuid(r[0])).ToList(), entries[0].AgencyId, cancellationToken);
                    leftTo.UnionWith(others);
                    var ids = others.Select(r => r.Id).ToHashSet();
                    found.RemoveAll(r => ids.Contains(CourtOrderTables.ToGuid(r[0])));
                }
                foreach (var row in found)
                {
                    if (key.Rule == CourtOrderKeyRule.Empties)
                        swept += await tables.UpdateAsync(table, CourtOrderTables.ToGuid(row[0]),
                            table.Emptying(key).Concat(ofSealed.Contains(CourtOrderTables.ToGuid(row[^1])) ? table.StayingClosed() : []).ToDictionary(), cancellationToken);
                    else
                        unresolved++;
                }
            }
        // The journaled rows too: a read model has its record's own id, so one written again is under an id that already went.
        foreach (var table in tables.InDeleteOrder(rows.Tables))
            foreach (var by in rows.In(table.Name).Values.GroupBy(r => r.Id is null ? r.Column : table.KeyColumns[0]))
                swept += await tables.DeleteAsync(table, by.Key, by.Select(r => r.Id ?? r.Of).Distinct().ToList(), cancellationToken);
        // The trail as well: what such a request asked for, showed or changed.
        var looked = entries.Where(e => again.Lines is null || again.Lines.Contains(e.LineId)).ToList();
        var ended = again.Lines is not null ? again.At : looked.Max(e => Earlier(e.CompletedAtUtc!.Value, e.WrittenAtUtc + SweepAgainAfter));
        var said = looked.Select(e => new CourtOrderTrail.Line(e.LineId, e.Disposition, journaled[e.Id])).ToList();
        var known = _known.GetValueOrDefault(orderId);
        var emptied = await tombstones.ReplaceAsync(db, new AuditTombstoneRequest(entries[0].JurisdictionId)
        {
            Removed = await CourtOrderTrail.GoneAsync(tables, rows, cancellationToken),
            Numbers = known?.Numbers ?? new Dictionary<(string, long), Guid>(),
            Changed = await CourtOrderTrail.ChangedAsync(db, walk, orderId, said, cancellationToken),
            Read = CourtOrderTrail.Read(said),
            People = [.. (await CourtOrderTrail.PeopleAsync(db, entries[0].AgencyId, orderId, said, cancellationToken)).People.Union(known?.People ?? [])],
            ChangedBeforeUtc = ended,
            PlainMessages = CourtOrderStoreCatalog.PlainAuditMessages,
            WithWhatWasAsked = true,
            WrittenSinceUtc = (again.Lines is not null ? again.At : looked.Min(e => e.WrittenAtUtc)) - LongestRequest,
        }, cancellationToken);
        // A month being prepared for the state may have read the record before it went, and says so only once it is written. Asked
        // first: one that ends in between is then found below, or asked for again.
        var preparing = await CourtOrderGather.PreparingAsync(db, entries[0].AgencyId, cancellationToken);
        var named = await CourtOrderGather.NamedInContentAsync(db, tables, rows, entries[0].AgencyId, cancellationToken);
        var untold = await CourtOrderLeftToAgency.OfAsync(db, leftTo.Where(r => !_told.ContainsKey(r.Id)).ToList(), cancellationToken);
        if (swept > 0 || emptied.Any(e => e.Entries + e.Subjects > 0))
            await GoneNowAsync(db, orderId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        foreach (var agency in untold)
        {
            var log = AuditChains.For(AuditCategories.AuditRead, entries[0].JurisdictionId, agency.AgencyId);
            // The row stays for good, so a process that started since finds it again: told in either wording since the order was carried out, it is not told twice.
            if (!await alerts.WasOpenedSinceAsync(
                    AuditAlertKinds.RemovedRecordInPrintLog, log, [agency.Told(again: true), agency.Told(again: false)], entries.Min(e => e.WrittenAtUtc), cancellationToken))
                await alerts.OpenOrRaiseAsync(AuditAlertKinds.RemovedRecordInPrintLog, log, agency.Told(again.Lines is not null), cancellationToken);
            foreach (var row in agency.Rows)
                _told.TryAdd(row, true);
        }
        if (emptied.Sum(e => e.Entries + e.Subjects) is > 0 and var entriesEmptied)
            logger.LogWarning("Emptied {Count} audit entries written about a removed record while court order {OrderId} was carried out.", entriesEmptied, orderId);
        if (swept > 0)
            logger.LogWarning("Cleared {Count} rows written about a removed record while court order {OrderId} was carried out.", swept, orderId);
        if (unresolved > 0 || named)
            logger.LogError(
                "Something written while court order {OrderId} was carried out still names a record it removed, and the system cannot put it right "
                + "by itself ({Count} rows; in a stored report or copy: {InContent}). Somebody has to look.", orderId, unresolved, named);
        if (!preparing && entries.All(e => e.CompletedAtUtc <= now - SweepAgainAfter))
            _sweptAgain.TryAdd(orderId, true);
        if (!preparing && again.Lines is not null && again.At <= now - SweepAgainAfter)
            _removedAgain.TryRemove(KeyValuePair.Create(orderId, again));
        if (!_removedAgain.ContainsKey(orderId) && _sweptAgain.ContainsKey(orderId))
            _known.TryRemove(orderId, out _);
    }

    private static DateTime Earlier(DateTime one, DateTime other) => one < other ? one : other;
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
