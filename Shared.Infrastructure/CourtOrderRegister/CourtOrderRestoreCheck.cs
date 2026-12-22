using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>What the check found, in counts: nothing here names an order, a record or a person.</summary>
/// <param name="Entries">Entries of the journal.</param>
/// <param name="RemovedAgain">Lines whose records had come back and were removed again.</param>
/// <param name="Unresolved">Lines whose records are back and could not be removed again (or, by a look, are back).</param>
/// <param name="Held">Records hidden until somebody has dealt with them.</param>
/// <param name="Damaged">Entries of which a copy is not as it was written, or whose copies differ.</param>
public sealed record CourtOrderRestoreReport(int Entries, int RemovedAgain, int Unresolved, int Held, int Damaged)
{
    /// <summary>Something is left that somebody has to look at.</summary>
    public bool NeedsAttention => Unresolved > 0 || Damaged > 0;
}

/// <summary>What the last check after a restore found, for readiness (D29).</summary>
public sealed class CourtOrderRestoreStatus
{
    private volatile State _state = new(null, false);

    /// <summary>The last check that ended; null before the first.</summary>
    public CourtOrderRestoreReport? Last => _state.Last;

    /// <summary>The latest check did not end: what it would have found is not known.</summary>
    public bool Failed => _state.Failed;

    internal void Set(CourtOrderRestoreReport report) => _state = new State(report, false);
    internal void SetFailed() => _state = new State(_state.Last, true);

    private sealed record State(CourtOrderRestoreReport? Last, bool Failed);
}

/// <summary>
/// The check after a restore (roadmap 1.20 PR 4c, D29 and A4). An old backup of the records brings back what a court ordered
/// destroyed, and nothing in that backup knows of the order. The carried-out journal, which is kept outside it, does. At start-up
/// and in each maintenance window every entry of it is held against the records database and the file stores, and its two copies
/// against each other. What has come back is removed again, by the rules it went by. What cannot be removed exactly is hidden from
/// everyone but those who carry court orders out (<see cref="RecordRestrictions.HeldForCourtOrder"/>), until somebody has dealt with it.
/// </summary>
/// <remarks>
/// <para>
/// Only an entry that was carried out counts: one that either home calls complete, or that a scope line names. Any other is an
/// attempt that was undone, and its records are the agency's. The epoch an entry carries is evidence, and never a reason to skip
/// it: an id of a database that was emptied cannot exist again unless its data came back.
/// </para>
/// <para>
/// Nothing here says which record it was about, in the log, the audit trail or the answer: only the order and counts (D21, D25).
/// </para>
/// </remarks>
public sealed class CourtOrderRestoreCheck(
    IServiceScopeFactory scopes, ICourtOrderJournalStore store, CourtOrderAfterCommit afterCommit, CourtOrderRestoreStatus status,
    AuditAlertBook alerts, ILogger<CourtOrderRestoreCheck> logger)
{
    /// <summary>The <c>EventType</c> of the audit rows.</summary>
    public const string Writer = "CourtOrderRestoreCheck";

    // One check at a time: start-up, a maintenance window and a look would find the same records.
    private readonly SemaphoreSlim _one = new(1, 1);

    // What an alert was already raised for by this process: a check runs in every window, and says each thing once.
    private readonly ConcurrentDictionary<Guid, bool> _told = new();

    /// <summary>Checks, and puts right what it can.</summary>
    public Task<CourtOrderRestoreReport> RunAsync(CancellationToken cancellationToken) => CheckAsync(apply: true, cancellationToken);

    /// <summary>
    /// Checks and changes nothing, in no database and no file: what a host that only serves asks at its start (1.6I, D18). What it
    /// finds is reported through readiness, for the step that prepares the databases to put right.
    /// </summary>
    public Task<CourtOrderRestoreReport> LookAsync(CancellationToken cancellationToken) => CheckAsync(apply: false, cancellationToken);

    private async Task<CourtOrderRestoreReport> CheckAsync(bool apply, CancellationToken cancellationToken)
    {
        await _one.WaitAsync(cancellationToken);
        try
        {
            using var system = SystemAccess.Begin();
            var report = await FindAsync(apply, cancellationToken);
            status.Set(report);
            return report;
        }
        catch
        {
            status.SetFailed();
            throw;
        }
        finally
        {
            _one.Release();
        }
    }

    private async Task<CourtOrderRestoreReport> FindAsync(bool apply, CancellationToken cancellationToken)
    {
        // The files first: an order carried out meanwhile writes its entry there first, so what is only there is young.
        var files = await store.ReadAsync(cancellationToken);
        IReadOnlyList<CourtOrderJournaled> journal;
        await using (var scope = scopes.CreateAsyncScope())
            journal = CourtOrderJournaled.Merge(
                await scope.ServiceProvider.GetRequiredService<AuthDbContext>().CourtOrderJournalEntries.AsNoTracking().ToListAsync(cancellationToken), files);
        if (journal.Count == 0)
            return new CourtOrderRestoreReport(0, 0, 0, 0, 0);

        var carriedOut = await CarriedOutAsync(journal, cancellationToken);
        if (apply)
            await WriteMissingCopiesAsync(journal, carriedOut, cancellationToken);
        foreach (var entry in journal.Where(e => e.Damaged && _told.TryAdd(e.Id, true)))
        {
            logger.LogError(
                "Journal entry {EntryId} of a carried-out court order is not as it was written in one of its two homes, or they differ. "
                + "Somebody has to compare them (runbook, \"After a restore\").", entry.Id);
            if (apply)
                await AlertAsync(entry.Copies.FirstOrDefault()?.JurisdictionId, "An entry of the journal of carried-out court orders is damaged.", cancellationToken);
        }

        var known = new List<CourtOrderJournaled>();
        var toHold = new List<CourtOrderJournaled>();
        await using (var scope = scopes.CreateAsyncScope())
        {
            var tables = new CourtOrderTables(scope.ServiceProvider.GetRequiredService<AppDbContext>());
            foreach (var entry in journal.Where(e => carriedOut.Contains(e.Id)))
                (IsUnderstood(entry, tables) ? known : toHold).Add(entry);
        }
        var back = await CameBackAsync(known, cancellationToken);

        var (again, unresolved, held) = (0, 0, 0);
        // An order carried out later can have found the traces of an earlier one gone: in the order they were carried out in.
        foreach (var order in known.GroupBy(e => e.Entry!.OrderId).Where(g => g.Any(e => back.Contains(e.Id))).OrderBy(g => g.Min(e => e.Entry!.WrittenAtUtc)))
        {
            if (!apply)
            {
                unresolved += order.Where(e => back.Contains(e.Id)).DistinctBy(e => e.Entry!.LineId).Count();
                continue;
            }
            var (removed, blocked) = await RepeatAsync(order.OrderBy(e => e.Entry!.WrittenAtUtc).ToList(), cancellationToken);
            again += removed;
            unresolved += blocked.DistinctBy(e => e.Entry!.LineId).Count();
            held += await TryHoldAsync(blocked, apply, cancellationToken) ?? 0;
        }
        foreach (var order in toHold.GroupBy(e => e.Copies.FirstOrDefault()?.OrderId))
            if (await TryHoldAsync([.. order], apply, cancellationToken) is var found and not 0)
                (unresolved, held) = (unresolved + order.Count(), held + (found ?? 0));
        return new CourtOrderRestoreReport(journal.Count, again, unresolved, held, journal.Count(e => e.Damaged));
    }

    /// <summary>The entries that were carried out: complete in either home, or named by the scope line itself.</summary>
    private async Task<HashSet<Guid>> CarriedOutAsync(IReadOnlyList<CourtOrderJournaled> journal, CancellationToken cancellationToken)
    {
        var carriedOut = journal.Where(e => e.CompletedAtUtc is not null).Select(e => e.Id).ToHashSet();
        var open = journal.Where(e => e.CompletedAtUtc is null).Select(e => e.Id).ToList();
        if (open.Count == 0)
            return carriedOut;
        await using var scope = scopes.CreateAsyncScope();
        carriedOut.UnionWith(await scope.ServiceProvider.GetRequiredService<AppDbContext>().CourtOrders.IgnoreQueryFilters().AsNoTracking()
            .SelectMany(o => o.ScopeLines.Where(l => l.JournalEntryId != null && open.Contains(l.JournalEntryId.Value)), (_, l) => l.JournalEntryId!.Value)
            .ToListAsync(cancellationToken));
        return carriedOut;
    }

    /// <summary>
    /// Writes to one home what only the other has: a database restored to before the order, or a volume that was lost. An intent
    /// that may still be being written is left alone.
    /// </summary>
    private async Task WriteMissingCopiesAsync(
        IReadOnlyList<CourtOrderJournaled> journal, HashSet<Guid> carriedOut, CancellationToken cancellationToken)
    {
        var before = DateTime.UtcNow - CourtOrderAfterCommit.IntentGrace;
        foreach (var entry in journal.Where(e => e is { Entry: not null } && (e.AccountsLack || e.FilesLack)
                                                 && (carriedOut.Contains(e.Id) || e.Entry.WrittenAtUtc < before)))
        {
            try
            {
                var copy = entry.Entry!;
                if (entry.CompletedAtUtc is { } completed)
                    copy.Complete(completed);
                if (entry.FilesLack)
                {
                    if (!store.HasIntent(entry.Id))
                        await store.WriteIntentAsync(copy, cancellationToken);
                    if (entry.CompletedAtUtc is not null)
                        await store.WriteCompletionAsync(copy, cancellationToken);
                }
                if (entry.AccountsLack)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var accounts = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
                    if (await accounts.CourtOrderJournalEntries.FirstOrDefaultAsync(e => e.Id == entry.Id, cancellationToken) is not { } row)
                        accounts.CourtOrderJournalEntries.Add(copy);
                    else if (entry.CompletedAtUtc is { } at)
                        row.Complete(at);
                    await accounts.SaveChangesAsync(cancellationToken);
                }
                logger.LogWarning("Journal entry {EntryId} of a court order was missing from one of its two homes and was written there again.", entry.Id);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Journal entry {EntryId} of a court order is missing from one of its two homes and could not be written there.", entry.Id);
            }
        }
    }

    /// <summary>
    /// Whether this version knows how to do again what the entry says was done. An older version, after a rollback, can meet a kind
    /// it does not know: such an entry holds its record, and is never skipped (A4).
    /// </summary>
    private static bool IsUnderstood(CourtOrderJournaled entry, CourtOrderTables tables)
    {
        if (entry.Entry?.Disposition != CourtOrders.Remove || entry.Content is not { } content
            || CourtOrderRemoval.FindTableOf(content.RecordType) is null
            || content.Files.Any(f => f.Store is not (CourtOrderPendingFile.MugshotStore or CourtOrderPendingFile.RecordFileStore)))
            return false;
        foreach (var (name, rows) in content.Rows)
        {
            if (tables.Find(name) is not { } table)
                return false;
            foreach (var row in rows)
                try
                {
                    if (CourtOrderJournaledLine.Read(name, row).Column is { } column ? table.Columns(column).Count != 1 : !table.HasOwnId)
                        return false;
                }
                catch (FormatException)
                {
                    return false;
                }
        }
        return true;
    }

    /// <summary>The entries of which a row or a file is there again.</summary>
    private async Task<HashSet<Guid>> CameBackAsync(IReadOnlyList<CourtOrderJournaled> known, CancellationToken cancellationToken)
    {
        var back = new HashSet<Guid>();
        if (known.Count == 0)
            return back;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using (await db.Database.BeginTransactionAsync(cancellationToken))
        {
            var tables = new CourtOrderTables(db);
            foreach (var by in known.SelectMany(e => new CourtOrderJournaledLine(e.Id, [e.Content!]).Rows.Select(r => (Entry: e.Id, r.Table, r.Column, r.Id)))
                         .GroupBy(r => (r.Table, r.Column)))
            {
                var table = tables[by.Key.Table];
                var column = by.Key.Column ?? table.KeyColumns[0];
                var entries = by.ToLookup(r => r.Id, r => r.Entry);
                foreach (var row in await tables.SelectAsync(table, column, entries.Select(e => e.Key).ToList(), [column], cancellationToken))
                    back.UnionWith(entries[CourtOrderTables.ToGuid(row[^1])]);
            }
        }
        foreach (var entry in known.Where(e => !back.Contains(e.Id)))
            foreach (var file in entry.Content!.Files)
                if (await CourtOrderAfterCommit.ExistsAsync(scope.ServiceProvider, file.Store, file.Key, cancellationToken))
                {
                    back.Add(entry.Id);
                    break;
                }
        return back;
    }

    /// <summary>
    /// Removes again what went with one order, all of its lines in one transaction. A line that something stands in the way of is
    /// left out and the others are planned again without it: a court ordered each of them destroyed.
    /// </summary>
    /// <returns>How many lines were done, and the entries of those that were not.</returns>
    private async Task<(int Removed, List<CourtOrderJournaled> Blocked)> RepeatAsync(List<CourtOrderJournaled> entries, CancellationToken cancellationToken)
    {
        var order = entries[0].Entry!;
        // A line carried out, restored and carried out again by hand has two entries: what either says went, goes.
        var lines = entries.GroupBy(e => e.Entry!.LineId).Select(g => new CourtOrderSubjectLine(
            g.Key, g.Last().Content!.RecordType, g.Last().Content!.RecordId, new CourtOrderJournaledLine(g.Last().Id, g.Select(e => e.Content!).ToList()))).ToList();
        var blocked = new HashSet<Guid>();
        using var noRebuild = CourtOrderRepeat.TryHoldRebuilds(order.JurisdictionId);
        if (noRebuild is null)
        {
            logger.LogWarning("Records a restored backup brought back are not removed yet: the read models are being rebuilt. Trying again in the next maintenance window.");
            return (0, entries);
        }
        while (lines.Where(l => !blocked.Contains(l.Id)).ToList() is { Count: > 0 } todo)
        {
            try
            {
                var carriedOutAt = entries.Max(e => e.CompletedAtUtc ?? e.Entry!.WrittenAtUtc);
                var obstacles = await RepeatOnceAsync(
                    new CourtOrderSubject(order.OrderId, order.JurisdictionId, order.AgencyId, todo, [], Again: true), carriedOutAt, cancellationToken);
                if (obstacles.Count == 0)
                    return (todo.Count, entries.Where(e => blocked.Contains(e.Entry!.LineId)).ToList());
                foreach (var reasons in obstacles.GroupBy(o => o.LineId))
                {
                    blocked.Add(reasons.Key);
                    logger.LogWarning(
                        "A record that court order {OrderId} removed is back from a restored backup and cannot be removed by itself. It is hidden until "
                        + "somebody has dealt with it. {Reasons}", order.OrderId, string.Join(' ', reasons.Select(o => o.Reason).Distinct()));
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                blocked.UnionWith(todo.Select(l => l.Id));
                logger.LogError(exception,
                    "The records that court order {OrderId} removed are back from a restored backup and could not be removed again. They are hidden, "
                    + "and the next check tries again.", order.OrderId);
            }
        }
        return (0, entries);
    }

    private async Task<IReadOnlyList<CourtOrderObstacle>> RepeatOnceAsync(CourtOrderSubject of, DateTime carriedOutAtUtc, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(of.JurisdictionId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // Nobody in particular: every record of the order's agency, as the executor reads in system mode.
        var access = RecordAccess.AllOf(of.AgencyId);
        await using var removal = new CourtOrderRemoval(
            db, await db.Database.BeginTransactionAsync(cancellationToken), of, scopes, store, afterCommit, logger);

        var order = await CourtOrderRepeat.FindAsync(db, access, of.OrderId, of.Lines.Select(l => l.Id).ToList(),
            scope.ServiceProvider.GetRequiredService<IAgencyTimeZoneProvider>().GetTimeZone(of.AgencyId), cancellationToken);
        var plan = await removal.PlanAsync(
            await CourtOrderRepeat.PersonNamesAsync(
                db, access, of.Lines.Select(l => new CourtOrderRemovedRecord(l.Id, l.RecordType, l.RecordId)).ToList(), cancellationToken),
            cancellationToken);
        if (plan.Obstacles.Count > 0)
            return plan.Obstacles;

        var done = await removal.DeleteAsync(cancellationToken);
        await CourtOrderRepeat.ResyncAsync(db, of.JurisdictionId, of.AgencyId, plan.Survivors, cancellationToken);
        var files = await removal.FindFilesAsync(cancellationToken);
        order?.Complete(db, done, carriedOutAtUtc);
        var orderStands = order is not null
            || await db.CourtOrders.IgnoreQueryFilters().AsNoTracking().AnyAsync(o => o.Id == of.OrderId && o.CarriedOutAtUtc != null, cancellationToken);
        db.AuditLogReadModels.Add(AuditRow(IntegrityActions.RestoredRecordsRemoved, of.OrderId, of.JurisdictionId, of.AgencyId,
            "Records that a court order had removed were back, as after a restored backup, and were removed again."
            + (orderStands ? string.Empty : " The order itself is not in the register as carried out: somebody has to enter that.")
            + (removal.TextsToRead == 0 ? string.Empty : " Records that stay have text that may speak of them: somebody has to read it."),
            new { lines = of.Lines.Count, rows = removal.RowsDeleted, files, orderStands, textsToRead = removal.TextsToRead }));
        await db.SaveChangesAsync(cancellationToken);
        await removal.CommitAgainAsync(cancellationToken);

        logger.LogWarning(
            "Records that court order {OrderId} removed were back, as after a restored backup, and were removed again ({Rows} rows, {Files} files). "
            + "The order is in the register as carried out: {OrderStands}. Texts of other records to read: {Texts}.",
            of.OrderId, removal.RowsDeleted, files, orderStands, removal.TextsToRead);
        if (!orderStands || removal.TextsToRead > 0)
            await AlertAsync(of.JurisdictionId, "Records a court order had removed were back and were removed again. The audit entry says what is left to do.", cancellationToken);
        return [];
    }

    /// <summary><see cref="HoldAsync"/>, or null when it failed: the other orders are still to be looked at.</summary>
    private async Task<int?> TryHoldAsync(IReadOnlyList<CourtOrderJournaled> entries, bool apply, CancellationToken cancellationToken)
    {
        try
        {
            return await HoldAsync(entries, apply, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogCritical(exception,
                "Records that a court order removed are back, as after a restored backup, and could be neither removed nor hidden. The next check tries again.");
            return null;
        }
    }

    /// <summary>
    /// Hides every whole record the entries name that is there, from everyone but those who carry court orders out, and answers how
    /// many there are. The mark stays until the record is removed: that nothing asks for it any more is a person's to say.
    /// </summary>
    private async Task<int> HoldAsync(IReadOnlyList<CourtOrderJournaled> entries, bool apply, CancellationToken cancellationToken)
    {
        var named = entries.SelectMany(e => e.Records(CourtOrderRemoval.SubjectTables)).Distinct().ToList();
        if (named.Count == 0)
            return 0;
        var of = entries.SelectMany(e => e.Copies).First();
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(of.JurisdictionId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var tables = new CourtOrderTables(db);
        var there = new List<(string Type, Guid Id, Guid JurisdictionId, Guid AgencyId)>();
        foreach (var by in named.GroupBy(r => r.Table))
            foreach (var row in await tables.SelectAsync(tables[by.Key], "Id", by.Select(r => r.Id).ToList(), ["JurisdictionId", "AgencyId"], cancellationToken))
                there.Add((CourtOrderRemoval.TypeOf(by.Key), CourtOrderTables.ToGuid(row[0]), CourtOrderTables.ToGuid(row[1]), CourtOrderTables.ToGuid(row[2])));
        if (there.Count == 0 || !apply)
            return there.Count;

        var ids = there.Select(r => r.Id).ToList();
        await RecordRestrictionStamper.LockRecordsAsync(db, ids, cancellationToken);
        var marks = await db.Set<RestrictedRecord>().IgnoreQueryFilters().Where(r => ids.Contains(r.RecordId)).ToDictionaryAsync(r => r.RecordId, cancellationToken);
        var (hidden, now) = (0, DateTime.UtcNow);
        foreach (var record in there)
        {
            if (!marks.TryGetValue(record.Id, out var mark))
                db.Set<RestrictedRecord>().Add(RestrictedRecord.HeldForCourtOrder(record.Id, record.JurisdictionId, record.AgencyId, record.Type, now));
            else if (!mark.Flags.HasFlag(RecordRestrictions.HeldForCourtOrder))
                mark.Set(mark.Flags | RecordRestrictions.HeldForCourtOrder, now);
            else
                continue;
            hidden++;
        }
        if (hidden == 0)
            return there.Count;
        db.AuditLogReadModels.Add(AuditRow(IntegrityActions.RestoredRecordsHeld, of.OrderId, of.JurisdictionId, of.AgencyId,
            "Records that a court order had removed are back, as after a restored backup, and could not be removed again by the system. "
            + "They are hidden from everyone but those who carry court orders out.", new { records = hidden }));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogError(
            "{Count} records that court order {OrderId} removed are back, as after a restored backup, and could not be removed again. They are hidden "
            + "from everyone but those who carry court orders out (runbook, \"After a restore\").", hidden, of.OrderId);
        await AlertAsync(of.JurisdictionId, "Records a court order had removed are back and could not be removed again. They are hidden until somebody has dealt with them.",
            cancellationToken);
        return there.Count;
    }

    private Task AlertAsync(Guid? jurisdictionId, string detail, CancellationToken cancellationToken) =>
        alerts.OpenOrRaiseAsync(AuditAlertKinds.RestoredRecords, AuditChains.For(AuditCategories.Integrity, jurisdictionId, null), detail, cancellationToken);

    /// <summary>A row of the change chain about the order, and only the order (D21).</summary>
    private static AuditLogReadModel AuditRow(string action, Guid orderId, Guid jurisdictionId, Guid agencyId, string message, object payload) =>
        AuditLogReadModel.CreateAccess(new AuditAccessEntry
        {
            Category = AuditCategories.Integrity,
            ActionType = action,
            EventType = Writer,
            Outcome = AuditOutcomes.Succeeded,
            Severity = "Critical",
            OccurredOnUtc = DateTime.UtcNow,
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            Source = AuditSources.System,
            Subjects = [AuditSubject.ById(AuditSubjects.CourtOrder, orderId)],
            Message = message,
            Payload = JsonSerializer.Serialize(payload),
        }, null);
}
