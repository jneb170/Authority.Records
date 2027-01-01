using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.ExceptionServices;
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
using Shared.Infrastructure.Audit.Values;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>What the check found, in counts: nothing here names an order, a record or a person.</summary>
/// <param name="Entries">Entries of the journal.</param>
/// <param name="RemovedAgain">Lines whose records had come back and were removed again.</param>
/// <param name="Unresolved">Lines whose records are back and could not be removed again (or, by a look, are back).</param>
/// <param name="Held">Records hidden until somebody has dealt with them.</param>
/// <param name="Damaged">Entries of which a copy is not as it was written, or whose copies differ.</param>
/// <param name="MarksSet">Orders that mark or seal records whose marks, lift or place in the register were as before, or what a seal had emptied of a name, and were put right.</param>
/// <param name="EndedAgain">Orders that had ended, or that still named a record another order removed, were as before, and were put right (PR 10b).</param>
public sealed record CourtOrderRestoreReport(int Entries, int RemovedAgain, int Unresolved, int Held, int Damaged, int MarksSet = 0, int EndedAgain = 0)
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
/// An order that only marks its records, and its lift, are done again as well (CourtOrderRestoreCheck.Marks.cs), and one that had ended ends again
/// (CourtOrderRestoreCheck.Endings.cs). So are the seals (CourtOrderRestoreCheck.Seals.cs and Retained.cs) and what they had emptied of a name (CourtOrderRestoreCheck.Names.cs).
/// </summary>
/// <remarks>
/// <para>
/// Only an entry that was carried out counts: one that either home calls complete, or that a scope line names. Any other is an
/// attempt that was undone, and its records are the agency's. The epoch an entry carries is evidence, and never a reason to skip
/// it: an id of a database that was emptied cannot exist again unless its data came back.
/// </para>
/// <para>
/// Records are deleted on the journal's word, so an entry has to be whole, of a form this version writes, and not at odds with the
/// register (<see cref="DoubtedAsync"/>). One that is not hides what it names and deletes nothing. The digests show damage and not
/// intent: whoever can write to a home of the journal can write an entry that passes (the specification, "Risks"), so every
/// removal here raises an alert.
/// </para>
/// <para>
/// Nothing here says which record it was about, in the log, the audit trail or the answer: only the order and counts (D21, D25).
/// </para>
/// </remarks>
public sealed partial class CourtOrderRestoreCheck(
    IServiceScopeFactory scopes, ICourtOrderJournalStore store, CourtOrderAfterCommit afterCommit, CourtOrderRestoreStatus status,
    AuditAlertBook alerts, IAuditTombstones tombstones, ILogger<CourtOrderRestoreCheck> logger)
{
    /// <summary>The <c>EventType</c> of the audit rows.</summary>
    public const string Writer = "CourtOrderRestoreCheck";

    // One check at a time: start-up, a maintenance window and a look would find the same records.
    private readonly SemaphoreSlim _one = new(1, 1);

    // What an alert was already raised for by this process, by the id of the entry or the order: a check runs in every window,
    // and says each thing once.
    private readonly ConcurrentDictionary<Guid, bool> _told = new();
    private static readonly Guid TheCheckItself = Guid.Empty;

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
            // As nobody. A maintenance window opens on some user's request, and whatever asks who is calling would be told of that
            // user: an order of another agency would not be found, and the audit trail would name them for what they did not do.
            Task<CourtOrderRestoreReport> check;
            using (ExecutionContext.SuppressFlow())
                check = Task.Run(() => FindAsSystemAsync(apply, cancellationToken), cancellationToken);
            var report = await check;
            status.Set(report);
            _told.TryRemove(TheCheckItself, out _);
            return report;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw; // the application is stopping: nothing is known to be wrong
        }
        catch
        {
            status.SetFailed();
            if (apply && _told.TryAdd(TheCheckItself, true))
                await AlertAsync(null, "The check for records a restored backup brought back did not finish. The log says why. It is tried again.", cancellationToken);
            throw;
        }
        finally
        {
            _one.Release();
        }
    }

    private async Task<CourtOrderRestoreReport> FindAsSystemAsync(bool apply, CancellationToken cancellationToken)
    {
        using var system = SystemAccess.Begin();
        using var valuesLeftOut = RecordValueCapture.Suppress();
        return await FindAsync(apply, cancellationToken);
    }

    private async Task<CourtOrderRestoreReport> FindAsync(bool apply, CancellationToken cancellationToken)
    {
        // What an order just carried out, or a process that stopped after its commit, has left to do is not a restore's doing.
        if (apply)
            await afterCommit.TryRunAsync(null, cancellationToken);
        // The files first: an order carried out meanwhile writes its entry there first, so what is only there is young.
        CourtOrderJournalObjects files;
        ExceptionDispatchInfo? unread = null;
        try
        {
            files = await store.ReadAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The accounts database says by itself what has to go, and it goes. But an entry that only the store has is not known
            // of: the check did not end, whatever it did.
            logger.LogError(exception, "The files of the journal of carried-out court orders cannot be read. The accounts database's copy is used alone.");
            unread = ExceptionDispatchInfo.Capture(exception);
            files = new CourtOrderJournalObjects([], new HashSet<Guid>(), new HashSet<Guid>());
        }
        var report = await FindAsync(files, apply, copyBack: apply && unread is null, cancellationToken);
        unread?.Throw();
        return report;
    }

    /// <param name="copyBack">Both homes were read, so an entry one does not hold is missing there and is written there again.</param>
    private async Task<CourtOrderRestoreReport> FindAsync(CourtOrderJournalObjects files, bool apply, bool copyBack, CancellationToken cancellationToken)
    {
        IReadOnlyList<CourtOrderJournaled> journal;
        await using (var scope = scopes.CreateAsyncScope())
            journal = CourtOrderJournaled.Merge(
                await scope.ServiceProvider.GetRequiredService<AuthDbContext>().CourtOrderJournalEntries.AsNoTracking().ToListAsync(cancellationToken), files);
        if (journal.Count == 0)
            return new CourtOrderRestoreReport(0, 0, 0, 0, 0);

        var (carriedOut, doubted) = await CarriedOutAsync(journal, cancellationToken);
        if (copyBack)
            await WriteMissingCopiesAsync(journal.Where(e => !doubted.Contains(e.Id)), carriedOut, cancellationToken);
        foreach (var entry in journal.Where(e => e.Damaged && _told.TryAdd(e.Id, true)))
        {
            logger.LogError(
                "Journal entry {EntryId} of a carried-out court order is not as it was written in one of its two homes, or they differ. "
                + "Somebody has to compare them (runbook, \"After a restore\").", entry.Id);
            if (apply)
                await AlertAsync(entry.Copies.FirstOrDefault()?.JurisdictionId, "An entry of the journal of carried-out court orders is damaged.", cancellationToken);
        }

        var known = new List<CourtOrderJournaled>();
        var unknown = new List<CourtOrderJournaled>();
        // That an order was reduced is about the register alone (PR 10b): it says nothing of a record, and shares its line's place with the order's lift. It is
        // held apart from what was done, so that one that cannot be relied on stands in nothing's way.
        // So is what became of the person of an order in force (PR 10c).
        var (notes, understood) = (journal.Where(e => carriedOut.Contains(e.Id) && e.IsOfReduction).ToList(), new HashSet<Guid>());
        var people = journal.Where(e => carriedOut.Contains(e.Id) && e.IsOfPerson).ToList();
        await using (var scope = scopes.CreateAsyncScope())
        {
            var tables = new CourtOrderTables(scope.ServiceProvider.GetRequiredService<AppDbContext>());
            foreach (var entry in journal.Where(e => carriedOut.Contains(e.Id) && !e.IsOfRegister))
                (IsUnderstood(entry, tables) ? known : unknown).Add(entry);
            understood.UnionWith(notes.Concat(people).Where(e => IsUnderstood(e, tables)).Select(e => e.Id));
        }
        var wereCarriedOut = known.Concat(unknown).Where(e => e.Copies.Count > 0).Select(e => e.Copies[0].OrderId).ToHashSet();
        // An entry of a seal took nothing either, and neither did the lift of an order that sealed: the seal is put on again by the one, and nothing is
        // lifted by the other (B6).
        // So is the entry of a record retained and closed inside an order to destroy, and the end of its line (PR 7b-3): held with the seals, apart
        // from what the order removed.
        var seals = known.Where(e => CourtOrderJournalForm.IsOfSealingOrder(e.Content!) || IsOfRetainedLine(e)).ToList();
        known.RemoveAll(e => CourtOrderJournalForm.IsOfSealingOrder(e.Content!) || IsOfRetainedLine(e));
        // An entry of a mark took nothing, so nothing of it can come back, and its record is always there: it is asked about by itself.
        var marks = known.Where(e => e.IsOfMark).ToList();
        known.RemoveAll(e => e.IsOfMark);
        // By order, the lines whose record the journal says was sealed with what the order removed: those the register has to have as closed (PR 7b-3).
        var closed = seals.Where(e => IsOfRetainedLine(e) && e.Entry!.Disposition == CourtOrders.Seal).ToLookup(e => e.Entry!.OrderId, e => e.Entry!.LineId);
        var (back, rowsBack) = await CameBackAsync(known, closed, cancellationToken);
        var toFinish = apply ? await AwaitedAsync(known.Where(e => !doubted.Contains(e.Id)), closed, cancellationToken) : [];

        // One entry in doubt, or not understood, keeps the others of its order too: they were removed as one, and a part removed now would
        // leave an order that neither the check nor a person can finish. A line that a person carried out by hand since has a later entry.
        var latest = known.Concat(marks).Concat(seals).GroupBy(e => e.Entry!.LineId).ToDictionary(g => g.Key, g => g.Max(e => e.Entry!.WrittenAtUtc));
        var notUnderstood = unknown.Where(e => e.Copies.Count > 0).Select(e => e.Copies[0])
            .Where(c => !latest.TryGetValue(c.LineId, out var since) || since <= c.WrittenAtUtc).Select(c => c.OrderId).ToHashSet();
        bool CanRepeat(IEnumerable<CourtOrderJournaled> order) => !order.Any(e => doubted.Contains(e.Id) || notUnderstood.Contains(e.Entry!.OrderId));
        // An entry nobody can read may be a line of any of these orders, or its lift: none is written, or lifted, as if the rest were all of it.
        var isAllRead = !journal.Any(e => e.Copies.Count == 0);
        var endings = EndedOrders(notes, understood, known.Concat(marks).Concat(seals), doubted, order => isAllRead && !notUnderstood.Contains(order));
        var sealedRecords = seals.Where(e => e.Entry!.Disposition == CourtOrders.Seal).Select(e => e.Content!.RecordId).ToHashSet();
        // By the rows that went: a record that somebody was taken out of is named by its entry too, and stayed.
        var wentAt = known.Where(e => !doubted.Contains(e.Id)).SelectMany(e => e.Content!.Rows.Where(t => CourtOrderRemoval.SubjectTables.Contains(t.Key))
                .SelectMany(t => t.Value.Select(id => (Id: Guid.Parse(id), e.Entry!.WrittenAtUtc))))
            .GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.Min(r => r.WrittenAtUtc));

        var (again, unresolved, held) = (0, 0, 0);
        // Whom orders took out again just now, by the record that stays: a seal that is put on again after that would keep what it had emptied of them (B7).
        var takenOut = new List<(CourtOrderSubject By, IReadOnlyDictionary<Guid, IReadOnlySet<Guid>> People)>();
        var hidden = new HashSet<Guid>();
        var stillBack = new HashSet<Guid>();
        async Task<Kept> HideAsync(IReadOnlyList<CourtOrderJournaled> entries, bool isBack)
        {
            hidden.UnionWith(entries.SelectMany(e => e.Records(CourtOrderRemoval.SubjectTables)).Select(r => r.Id));
            return await KeepAsync(entries, isBack, apply, cancellationToken);
        }

        // An order carried out later can have found the traces of an earlier one gone: in the order they were carried out in.
        foreach (var order in known.GroupBy(e => e.Entry!.OrderId).Where(g => g.Any(e => back.Contains(e.Id)) || toFinish.Contains(g.Key)).OrderBy(g => g.Min(e => e.Entry!.WrittenAtUtc)))
        {
            var left = order.OrderBy(e => e.Entry!.WrittenAtUtc).ToList();
            if (!apply)
                left.RemoveAll(e => !back.Contains(e.Id));
            else if (!CanRepeat(left))
                logger.LogError(
                    "Records that court order {OrderId} removed are back, and an entry of its in the journal cannot be relied on: it or its end cannot be read, "
                    + "this version does not understand it, or the register of court orders says otherwise. Nothing is deleted on its word (runbook, \"After a restore\").", order.Key);
            else
            {
                (var removed, left) = await RepeatAsync(left, back, rowsBack, closed[order.Key].ToHashSet(), seals, sealedRecords, endings, takenOut, cancellationToken);
                again += removed;
            }
            // What could not be finished with nothing back is not back either: the log says why, and the next check tries again.
            if (left.Count == 0 || !order.Any(e => back.Contains(e.Id)))
                continue;
            stillBack.Add(order.Key);
            if (apply && CanRepeat(order)) // otherwise it is a person's to carry out again
                await LeaveToTheSystemAsync(order.ToList(), closed[order.Key].ToHashSet(), SealedWhen(seals, order.Min(e => e.Entry!.WrittenAtUtc)), cancellationToken);
            unresolved += left.DistinctBy(e => e.Entry!.LineId).Count();
            held += (await HideAsync(left, isBack: true)).Hidden;
        }
        // What is back and waits, with the records that stay and that somebody is on again. One that is only named by a removal, and is as that left it, is not among them.
        var backRecords = known.Where(e => stillBack.Contains(e.Entry!.OrderId)).SelectMany(e => e.Records(CourtOrderRemoval.SubjectTables).Select(r => r.Id).Append(e.Content!.RecordId)).ToHashSet();
        var removedRecords = wentAt.Keys.Union(backRecords).ToHashSet();
        // An order that took records away and had ended, first: a record it keeps closed is sealed again below, and its line is there to say so.
        var (endedAgain, notEnded) = await SetEndingsAsync(endings.Values.Where(e => e.Removes).ToList(), stillBack, removedRecords, sealedRecords, apply, cancellationToken);
        unresolved += notEnded;
        // A line that marked its record and cannot be relied on hides it only where nothing else says what became of that: the record was never gone. So does
        // a line that sealed one and cannot be relied on: whether it is closed is asked at each check.
        var toHide = unknown.Where(e => e.Copies.Count > 0).Concat(marks.Concat(seals).Where(e => doubted.Contains(e.Id))).ToList();
        // The orders that seal, by anything the journal says of them: the part about orders of nondisclosure leaves them alone.
        // An order to destroy that keeps a record closed is not one of them: its entries in the seal's form are held by themselves.
        var sealing = seals.Where(e => !IsOfRetainedLine(e)).Select(e => e.Entry!.OrderId)
            .Concat(journal.Where(e => e.IsOfSeal && !IsOfRetainedLine(e)).SelectMany(e => e.Copies).Select(c => c.OrderId)).ToHashSet();
        var (set, notSet, failed) = await SetMarksAsync(marks, toHide, seals, sealing, order => isAllRead && CanRepeat(order), apply, cancellationToken);
        unresolved += notSet;
        var (setSeals, notSealed, failedSeals) = await SetSealsAsync(seals, toHide, sealing, wentAt, order => isAllRead && CanRepeat(order), apply, cancellationToken);
        (set, unresolved) = (set + setSeals, unresolved + notSealed);
        unresolved += await GiveUpWhatSealsKeptAsync(takenOut, cancellationToken);
        // With every order in the register that the journal can put there: what they say of a record that is gone goes, and then those end that have none left.
        var (linesEnded, linesLeft) = await EndLinesOfRemovedAsync(known.Where(e => !doubted.Contains(e.Id)), sealedRecords, endings, apply, cancellationToken);
        // Before those that ended are written again: a line that names its entry is taken for one that has emptied, or given up, what that says.
        var (emptied, notEmptied) = await EmptyNamesOfGoneAsync(seals, wentAt, order => isAllRead && CanRepeat(order), apply, cancellationToken);
        (set, unresolved) = (set + emptied, unresolved + notEmptied);
        // Once the lines of removed records have ended: what is left of an order in force is on records that its person is not on any more.
        var (forgotten, notForgotten) = await SetPeopleAsync(people, understood, doubted, wereCarriedOut, backRecords, apply, cancellationToken);
        var (othersEnded, othersLeft) = await SetEndingsAsync(endings.Values.Where(e => !e.Removes).ToList(), stillBack, removedRecords, sealedRecords, apply, cancellationToken);
        unresolved += linesLeft + othersLeft + notForgotten;
        // Each order by itself: what is hidden, and who is told, is of one order's agency.
        foreach (var order in failed.Concat(failedSeals).GroupBy(e => e.Entry!.OrderId).Select(g => g.ToList()))
            held += (await HideAsync(order, isBack: true)).Hidden;
        var accounted = await AccountedForAsync(toHide.Concat(seals).Where(e => e.IsOfMark || e.IsOfSeal).DistinctBy(e => e.Id).ToList(), cancellationToken);
        foreach (var order in toHide.Where(e => !accounted.Contains(e.Id)).GroupBy(e => e.Copies[0].OrderId).Select(g => g.ToList()))
            if (await HideAsync(order, isBack: false) is { AnyBack: true } kept)
                (unresolved, held) = (unresolved + order.Count, held + kept.Hidden);
        // Those whose records are gone as they should be: the audit trail can say of them what it did, as after a restore of it alone, or
        // when they went before the trail could be emptied (D27).
        unresolved += await EmptyTrailAsync(
            known.GroupBy(e => e.Entry!.OrderId).Where(o => CanRepeat(o) && !o.Any(e => back.Contains(e.Id))), apply, cancellationToken);
        // An entry nobody can read may name any record, and so may one that only a home that was not read has.
        if (copyBack && isAllRead)
            await ShowAgainAsync(known.Concat(marks).Where(e => CanRepeat([e]))
                    .Concat(unknown.Concat(seals).Where(e => e is { IsOfSeal: true, Content: not null } && accounted.Contains(e.Id) && !doubted.Contains(e.Id)))
                .Where(e => !hidden.Contains(e.Content!.RecordId)), cancellationToken);
        return new CourtOrderRestoreReport(journal.Count, again, unresolved, held, journal.Count(e => e.Damaged), set, endedAgain.Union(linesEnded).Union(othersEnded).Union(forgotten).Count());
    }

    /// <summary>
    /// The entries that were carried out: complete in either home, or named by the scope line itself, or by the order's lift. And which of them are not to
    /// be acted on.
    /// </summary>
    private async Task<(HashSet<Guid> CarriedOut, HashSet<Guid> Doubted)> CarriedOutAsync(
        IReadOnlyList<CourtOrderJournaled> journal, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var unproven = journal.Where(e => !e.IsCompletionSound).Select(e => e.Id).ToList();
        var named = unproven.Count == 0
            ? []
            : await db.CourtOrders.IgnoreQueryFilters().AsNoTracking()
                .SelectMany(o => o.ScopeLines.Where(l => l.JournalEntryId != null && unproven.Contains(l.JournalEntryId.Value)), (_, l) => l.JournalEntryId!.Value)
                .ToHashSetAsync(cancellationToken);
        if (unproven.Count > 0)
            named.UnionWith(await db.CourtOrders.IgnoreQueryFilters().AsNoTracking()
                .Where(o => o.ReductionJournalEntryId != null && unproven.Contains(o.ReductionJournalEntryId.Value)).Select(o => o.ReductionJournalEntryId!.Value)
                .ToListAsync(cancellationToken));
        if (unproven.Count > 0)
            named.UnionWith(await db.CourtOrders.IgnoreQueryFilters().AsNoTracking()
                .Where(o => o.PersonJournalEntryId != null && unproven.Contains(o.PersonJournalEntryId.Value)).Select(o => o.PersonJournalEntryId!.Value)
                .ToListAsync(cancellationToken));
        if (unproven.Count > 0)
            named.UnionWith(await db.CourtOrders.IgnoreQueryFilters().AsNoTracking()
                .Where(o => o.Lift!.JournalEntryId != null && unproven.Contains(o.Lift.JournalEntryId.Value)).Select(o => o.Lift!.JournalEntryId!.Value).ToListAsync(cancellationToken));
        // The end of a retained line is named by the line that ended (PR 7b-3).
        if (unproven.Count > 0)
            named.UnionWith(await db.CourtOrders.IgnoreQueryFilters().AsNoTracking()
                .SelectMany(o => o.ScopeLines.Where(l => l.EndedAtUtc != null && l.EndJournalEntryId != null && unproven.Contains(l.EndJournalEntryId.Value)),
                    (_, l) => l.EndJournalEntryId!.Value)
                .ToListAsync(cancellationToken));
        named.UnionWith(CommittedWithOthers(journal, named));
        var carriedOut = journal.Where(e => e.CompletedAtUtc is not null || named.Contains(e.Id)).ToList();
        var doubted = await DoubtedAsync(db, carriedOut, cancellationToken);
        doubted.UnionWith(carriedOut.Where(e => !e.IsCompletionSound && !named.Contains(e.Id)).Select(e => e.Id));
        return (carriedOut.Select(e => e.Id).ToHashSet(), doubted);
    }

    /// <summary>
    /// The entries of marks that nothing says were completed, and that were written with one that was: an order's marks are committed as one. Left
    /// out, its record would stay open to the public, and the order be written as if it had never had that line. So is the entry of a record retained and
    /// closed, which is written with those of what its order removed (PR 7b-3).
    /// </summary>
    private static List<Guid> CommittedWithOthers(IReadOnlyCollection<CourtOrderJournaled> journal, HashSet<Guid> named)
    {
        var entries = journal.Where(e => e.Entry is not null).ToLookup(e => e.IsCompletionSound || named.Contains(e.Id));
        // The two homes do not keep a time to the same fraction of a second.
        return entries[false].Where(e => (e.IsOfMark || e.IsOfSeal) && entries[true].Any(o => o.Entry!.OrderId == e.Entry!.OrderId
            && (o.Entry.Disposition == e.Entry.Disposition || (IsOfRetainedLine(e) && CourtOrders.Seal == e.Entry.Disposition && CourtOrders.TakesAway(o.Entry.Disposition)))
            && (o.Entry.WrittenAtUtc - e.Entry.WrittenAtUtc).Duration() < TimeSpan.FromMilliseconds(1))).Select(e => e.Id).ToList();
    }

    /// <summary>
    /// The entries that the register of court orders contradicts: the order is another agency's, was closed for good with nothing
    /// removed, or was carried out without such a line, or with one that puts somebody else in the person's place. An order the register does not have, or has as it was earlier, contradicts nothing: that is
    /// what a backup is: nor does an order that is not lifted there, where an entry says that it was. And the entries of one line that contradict each other: one says that its record went, another that it stayed without
    /// a person. That an order was reduced is judged by its own rule (<see cref="IsEndContradicted"/>).
    /// </summary>
    private static async Task<HashSet<Guid>> DoubtedAsync(
        AppDbContext db, IReadOnlyCollection<CourtOrderJournaled> carriedOut, CancellationToken cancellationToken)
    {
        var ids = carriedOut.Where(e => e.Entry is not null).Select(e => e.Entry!.OrderId).Distinct().ToList();
        var orders = (await db.CourtOrders.IgnoreQueryFilters().AsNoTracking().Where(o => ids.Contains(o.Id))
                .Select(o => new
                {
                    o.Id, o.JurisdictionId, o.AgencyId, o.Status, o.Effect, o.KindCode, IsCarriedOut = o.CarriedOutAtUtc != null,
                    Lines = o.ScopeLines.Select(l => new { l.Id, l.RecordType, l.RecordId, l.Disposition, l.RetainClosed, l.IdentityBasis, l.SubstituteNameId }).ToList(),
                }).ToListAsync(cancellationToken))
            .ToDictionary(o => o.Id);
        // The end of a retained line is an entry of that line, after the one that sealed its record: the two say what happened, one after the other.
        var ofLines = carriedOut.Where(e => e is { Entry: not null, IsOfRegister: false }).ToList();
        var doubted = ofLines.GroupBy(e => e.Entry!.LineId)
            .Where(line => line.Select(e => e.Entry!.Disposition).Where(d => d != CourtOrderJournalEntry.Lifted).Distinct().Count() > 1)
            .SelectMany(line => line.Select(e => e.Id)).ToHashSet();
        doubted.UnionWith(ofLines.Where(e => e.Entry is { } entry && orders.TryGetValue(entry.OrderId, out var order)
                                     && (order.JurisdictionId != entry.JurisdictionId || order.AgencyId != entry.AgencyId
                                         || CourtOrders.FinalOutcomes.Contains(order.Status)
                                         // A lift is of an order of nondisclosure, or of one that sealed, or the end of a line that an order to destroy
                                         // kept closed: by the kind it names.
                                         || (e.IsOfMark && order.Effect != (e.Content is not { } of ? CourtOrders.Restrict
                                             : CourtOrderJournalForm.IsOfSealingOrder(of) ? CourtOrders.Seal
                                             : IsOfRetainedLine(e) ? CourtOrders.Remove : CourtOrders.Restrict))
                                         || (e.IsOfSeal && order.Effect != (IsOfRetainedLine(e) ? CourtOrders.Remove : CourtOrders.Seal))
                                         // The end of a retained line is of a line the order has, and one that it keeps closed.
                                         || (order.IsCarriedOut && entry.Disposition == CourtOrderJournalEntry.Lifted && entry.LineId != entry.OrderId
                                             && !order.Lines.Any(l => l.Id == entry.LineId && l.Disposition == CourtOrders.Retain && l.RetainClosed == true))
                                         || (order.IsCarriedOut && entry.Disposition != CourtOrderJournalEntry.Lifted && !order.Lines.Any(l =>
                                             l.Id == entry.LineId
                                             && (l.Disposition == entry.Disposition
                                                 // A record retained and closed has its entry in the seal's form (PR 7b-3).
                                                 || (entry.Disposition == CourtOrders.Seal && order.Effect == CourtOrders.Remove
                                                     && l.Disposition == CourtOrders.Retain && l.RetainClosed == true))
                                             && (e.Content is not { } content || (l.RecordType == content.RecordType && l.RecordId == content.RecordId
                                                 && (l.IdentityBasis == null || content.Identity is not { } identity
                                                     || (identity.Basis == l.IdentityBasis && identity.SubstituteNameId == l.SubstituteNameId))))))))
            .Select(e => e.Id));
        var didSomething = ofLines.Where(e => !CourtOrderJournalEntry.OfWholeOrder.Contains(e.Entry!.Disposition)).Select(e => e.Entry!.OrderId).ToHashSet();
        doubted.UnionWith(carriedOut.Where(e => e is { IsOfReduction: true, Entry: { } entry, Content.Reduction: { } said }
                                                && ((said.Status == CourtOrders.NoRecords && didSomething.Contains(entry.OrderId))
                                                    || (orders.TryGetValue(entry.OrderId, out var order)
                                                        && ((order.JurisdictionId, order.AgencyId, order.KindCode) != (entry.JurisdictionId, entry.AgencyId, said.KindCode)
                                                            || IsEndContradicted(said.Status, order.Status, order.IsCarriedOut)))))
            .Select(e => e.Id));
        // What became of an order's person is of that order, by its kind. One that was withdrawn can have such an entry too, but not one that says it forgot them in force.
        doubted.UnionWith(carriedOut.Where(e => e is { IsOfPerson: true, Entry: { } entry, Content.Person: { } said } && orders.TryGetValue(entry.OrderId, out var order)
                                                && ((order.JurisdictionId, order.AgencyId, order.KindCode) != (entry.JurisdictionId, entry.AgencyId, said.KindCode)
                                                    || (said.Forgotten is not null && CourtOrders.FinalOutcomes.Contains(order.Status))))
            .Select(e => e.Id));
        return doubted;
    }

    /// <summary>
    /// The register says of an order what can never have become the end the journal has: it was closed for good otherwise, or it was carried out where the journal
    /// says that nothing was found. One that could not be matched to a record contradicts nothing: a corrected order opens it again (D6).
    /// </summary>
    private static bool IsEndContradicted(string said, string status, bool isCarriedOut) =>
        (CourtOrders.FinalOutcomes.Contains(status) && status != said) || (said != CourtOrders.Verified && isCarriedOut);

    /// <summary>
    /// Writes to one home what only the other has: a database restored to before the order, or a volume that was lost. An intent
    /// that may still be being written is left alone.
    /// </summary>
    private async Task WriteMissingCopiesAsync(
        IEnumerable<CourtOrderJournaled> journal, HashSet<Guid> carriedOut, CancellationToken cancellationToken)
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
    private static bool IsUnderstood(CourtOrderJournaled entry, CourtOrderTables tables) =>
        entry is { Entry: { Disposition: { } disposition } of, Content: { } content } && CourtOrderJournalForm.IsKnown(disposition, content, tables)
        // A lift is of its own order; the end of a retained line names its order too, under the line's id (PR 7b-3).
        && (disposition is not (CourtOrderJournalEntry.Reduced or CourtOrderJournalEntry.PersonOut) || (content.RecordId == of.OrderId && of.LineId == of.OrderId))
        && (disposition != CourtOrderJournalEntry.Lifted
            || (content.RecordId == of.OrderId && (of.LineId == of.OrderId || CourtOrderJournalForm.IsOfRetainedLine(content))));

    /// <summary>
    /// The entry is of a record that an order to destroy lets the agency keep closed (D16, PR 7b-3): the line's own, in the seal's form, or the end of
    /// that line. What the order removed has entries of its own.
    /// </summary>
    private static bool IsOfRetainedLine(CourtOrderJournaled entry) =>
        entry is { Entry.Disposition: CourtOrders.Seal or CourtOrderJournalEntry.Lifted, Content: { } content } && CourtOrderJournalForm.IsOfRetainedLine(content);

    /// <summary>
    /// The entries of which a row or a file is there again, or whose arrest or citation names somebody else than the order left on it, or a vehicle or an item of which
    /// names somebody again. A file that this records database says is still to be deleted was never
    /// gone: <see cref="CourtOrderAfterCommit"/> goes on trying, and says so.
    /// </summary>
    /// <param name="closed">By order, the lines whose record the journal says was sealed with it (PR 7b-3).</param>
    /// <returns>Those entries, and which of them have a row or a text there again.</returns>
    private async Task<(HashSet<Guid> Back, HashSet<Guid> Rows)> CameBackAsync(
        IReadOnlyList<CourtOrderJournaled> known, ILookup<Guid, Guid> closed, CancellationToken cancellationToken)
    {
        var back = new HashSet<Guid>();
        if (known.Count == 0)
            return (back, []);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using (await db.Database.BeginTransactionAsync(cancellationToken))
        {
            var tables = new CourtOrderTables(db);
            var journaled = known.SelectMany(e => new CourtOrderJournaledLine(e.Id, [(e.Entry!.WrittenAtUtc, e.Content!)]).Rows.Select(r => (Entry: e.Id, r.Table, r.Column, r.Id))).ToList();
            // A request to dispose of evidence is there for what is on it: while an item on it stays it stays, with its terms and its prints, and an item of
            // the order's that is back says so itself. So of all that is there for as long as the request is, only a request with nothing on it came back.
            var withRequests = await CourtOrderGather.WithRequestsAsync(tables, journaled.Select(r => (r.Table, r.Id)).ToList(), cancellationToken);
            var requests = withRequests.Where(r => r.Table == CourtOrderGather.EvidenceRequests).Select(r => r.Id).ToList();
            var kept = await CourtOrderGather.RequestsKeptAsync(tables, new CourtOrderRows(), requests, cancellationToken);
            withRequests.ExceptWith(requests.Where(id => !kept.Contains(id)).Select(id => (CourtOrderGather.EvidenceRequests, id)));
            foreach (var by in journaled.Where(r => !withRequests.Contains((r.Table, r.Id))).GroupBy(r => (r.Table, r.Column)))
            {
                var table = tables[by.Key.Table];
                var column = by.Key.Column ?? table.KeyColumns[0];
                var entries = by.ToLookup(r => r.Id, r => r.Entry);
                foreach (var row in await tables.SelectAsync(table, column, entries.Select(e => e.Key).ToList(), [column], cancellationToken))
                    back.UnionWith(entries[CourtOrderTables.ToGuid(row[^1])]);
            }
            back.UnionWith(await TextsCameBackAsync(db, tables, known, cancellationToken));
            back.UnionWith(await PeopleCameBackAsync(db, known, closed, cancellationToken));
        }
        var rows = back.ToHashSet();
        var orders = known.Select(e => e.Entry!.OrderId).Distinct().ToList();
        var waiting = (await db.CourtOrderPendingFiles.IgnoreQueryFilters().AsNoTracking().Where(f => orders.Contains(f.OrderId))
            .Select(f => new { f.Store, f.Key }).ToListAsync(cancellationToken)).Select(f => new CourtOrderJournalFile(f.Store, f.Key)).ToHashSet();
        foreach (var entry in known.Where(e => !back.Contains(e.Id)))
            try
            {
                foreach (var file in entry.Content!.Files.Where(f => !waiting.Contains(f)))
                    if (await CourtOrderAfterCommit.ExistsAsync(scope.ServiceProvider, file.Store, file.Key, cancellationToken))
                    {
                        back.Add(entry.Id);
                        break;
                    }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Whether it is there cannot be told. Taken as back: removing it again then fails and says so, for its order alone.
                logger.LogError(exception, "Whether a file that court order {OrderId} removed is back cannot be told.", entry.Entry!.OrderId);
                back.Add(entry.Id);
            }
        return (back, rows);
    }

    /// <summary>
    /// The entries of a mistaken identity whose arrest or citation names somebody who is not whom the order put there, in a backup from before the order: one
    /// that has it as it was before it was carried out, or does not have it. An arrest that somebody was linked to since the order is what it should be, so
    /// a backup from after the order says nothing here; nor does one in which this check, or a later order, has settled it. And the entries of an order that took
    /// somebody off a record where a vehicle or an item names somebody again whose name the order emptied, by the same rule: of a person who was on the record in
    /// no other way no row went, so none is back. One that somebody saved since is as they left it, but where the register still has the order as it was just before
    /// it was carried out: that says itself whom it takes off.
    /// </summary>
    private static async Task<HashSet<Guid>> PeopleCameBackAsync(
        AppDbContext db, IReadOnlyList<CourtOrderJournaled> known, ILookup<Guid, Guid> closed, CancellationToken cancellationToken)
    {
        var asked = known.Where(e => e.Content is { Identity: not null, RecordType: CourtOrders.ArrestRecord or CourtOrders.CitationRecord } content
                && content.Emptied.Any(c => c.Table == CourtOrderRemoval.TableOf(content.RecordType) && c.Column is nameof(Arrest.NameId) or nameof(Citation.DefendantNameId))
                && !known.Any(later => later.Content!.RecordId == content.RecordId && later.Entry!.WrittenAtUtc > e.Entry!.WrittenAtUtc)).ToList();
        var owners = (await CourtOrderJournaledOwners.NamedAsync(db, known.Select(e => e.Content!), cancellationToken)).ToLookup(o => (o.Table, o.Column, o.Id));
        var owned = owners.Count == 0
            ? []
            : known.Select(e => (Entry: e, Named: CourtOrderJournaledOwners.In([e.Content!]).SelectMany(emptied => owners[emptied])
                .Where(o => o.NameId != e.Content!.Identity?.SubstituteNameId).ToList())).Where(e => e.Named.Count > 0).ToList();
        if (asked.Count == 0 && owned.Count == 0)
            return [];
        var records = asked.Select(e => e.Content!.RecordId).ToList();
        var named = (await db.Arrests.IgnoreQueryFilters().AsNoTracking().Where(a => records.Contains(a.Id) && a.NameId != null)
                .Select(a => new { a.Id, NameId = a.NameId!.Value }).ToListAsync(cancellationToken))
            .Concat(await db.Citations.IgnoreQueryFilters().AsNoTracking().Where(c => records.Contains(c.Id) && c.DefendantNameId != null)
                .Select(c => new { c.Id, NameId = c.DefendantNameId!.Value }).ToListAsync(cancellationToken))
            .ToDictionary(r => r.Id, r => r.NameId);
        var other = asked.Where(e => named.TryGetValue(e.Content!.RecordId, out var name) && name != e.Content.Identity!.SubstituteNameId).ToList();
        var orders = other.Concat(owned.Select(o => o.Entry)).Select(e => e.Entry!.OrderId).Distinct().ToList();
        var registered = await db.CourtOrders.IgnoreQueryFilters().AsNoTracking().Where(o => orders.Contains(o.Id)).ToListAsync(cancellationToken);
        var done = registered.SelectMany(o => o.ScopeLines.Where(l => o.CarriedOutAtUtc is not null || l.JournalEntryId is not null)).Select(l => l.Id).ToHashSet();
        var entriesOf = known.ToLookup(e => e.Entry!.OrderId);
        var isToFinish = registered.Where(o => o.WasCarriedOutAs(DispositionsOf(entriesOf[o.Id]), closed[o.Id].ToHashSet())).Select(o => o.Id).ToHashSet();
        // Of an order that the backup does not have, or has from before this line was on it or confirmed, only this check's own rows say what was done again, and when:
        // a line that a person carried out by hand after that has an entry that is younger.
        var doneAgain = (await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
                .Where(a => a.EventType == Writer && a.ActionType == IntegrityActions.RestoredRecordsRemoved && orders.Contains(a.AggregateId))
                .Select(a => new { a.OccurredOnUtc, a.Payload }).ToListAsync(cancellationToken))
            .SelectMany(a => LinesIn(a.Payload).Select(line => (Line: line, a.OccurredOnUtc)))
            .GroupBy(a => a.Line).ToDictionary(g => g.Key, g => g.Max(a => a.OccurredOnUtc));
        bool IsSettled(CourtOrderJournalEntry entry) =>
            done.Contains(entry.LineId) || (doneAgain.TryGetValue(entry.LineId, out var at) && at >= entry.WrittenAtUtc);
        bool IsBack(CourtOrderJournalEntry entry, Guid? substitute, IEnumerable<CourtOrderJournaledOwners.Named> things) =>
            isToFinish.Contains(entry.OrderId) || things.Any(n => n.IsFromBefore(entry.WrittenAtUtc, substitute));
        return other.Concat(owned.Where(o => IsBack(o.Entry.Entry!, o.Entry.Content!.Identity?.SubstituteNameId, o.Named)).Select(o => o.Entry))
            .Where(e => !IsSettled(e.Entry!)).Select(e => e.Id).ToHashSet();

        static IReadOnlyList<Guid> LinesIn(string? payload)
        {
            try
            {
                using var document = JsonDocument.Parse(payload ?? "{}");
                return document.RootElement is { ValueKind: JsonValueKind.Object } root
                       && root.TryGetProperty("lineIds", out var ids) && ids.ValueKind == JsonValueKind.Array
                    ? ids.EnumerateArray().Where(id => id.ValueKind == JsonValueKind.String).Select(id => Guid.TryParse(id.GetString(), out var line) ? line : Guid.Empty).ToList()
                    : [];
            }
            catch (JsonException)
            {
                return [];
            }
        }
    }

    /// <summary>
    /// The entries of which a text is again as it was before it was redacted. Only one that can be proved to be: any other text
    /// than the one the order left is, as a rule, one that somebody has gone on writing since. Nor one that says who holds an evidence item, as
    /// the backup has it: nothing takes that out while they do, so it would be back at every check. It is back once the item is checked in.
    /// </summary>
    private async Task<HashSet<Guid>> TextsCameBackAsync(
        AppDbContext db, CourtOrderTables tables, IReadOnlyList<CourtOrderJournaled> known, CancellationToken cancellationToken)
    {
        var kept = new CourtOrderProtectedTexts(scopes);
        var back = new HashSet<Guid>();
        foreach (var entry in known.Where(e => e.Content!.Texts is not null))
        {
            var texts = await CourtOrderRemoval.JournaledTextsAsync(
                tables, entry.Content!.Texts!, (table, id, value) => kept.ReadAsync(table, id, value, closed: () => { }, cancellationToken), cancellationToken);
            var sayWhoHolds = await CourtOrderRemoval.SayingWhoHoldsAsync(db, texts.Select(t => (t.Text.Table, t.Row, t.Text.Column, t.Was)), cancellationToken);
            foreach (var (text, row, spans, was) in texts.Where(t => !sayWhoHolds.Contains((t.Row, t.Text.Column))))
                if (await kept.DigestAsync(text.Table, row, was, cancellationToken) != text.Digest
                    && await CourtOrderRemoval.RedactedAgainAsync(kept, text, row, spans, was, cancellationToken) is not null)
                    back.Add(entry.Id);
        }
        return back;
    }

    /// <summary>
    /// The orders that an earlier check could not finish and this one can. What stood in the way can be gone with its record, when another
    /// order named that too: then nothing is back any more, and nobody but the check may finish the order
    /// (<see cref="CourtOrder.IsFinishedBySystem"/>).
    /// </summary>
    /// <param name="closed">By order, the lines whose record the journal says was sealed with it (PR 7b-3).</param>
    private async Task<HashSet<Guid>> AwaitedAsync(IEnumerable<CourtOrderJournaled> known, ILookup<Guid, Guid> closed, CancellationToken cancellationToken)
    {
        var lines = known.GroupBy(e => e.Entry!.OrderId).ToDictionary(g => g.Key, DispositionsOf);
        var ids = lines.Keys.ToList();
        await using var scope = scopes.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<AppDbContext>().CourtOrders.IgnoreQueryFilters().AsNoTracking()
                .Where(o => ids.Contains(o.Id) && o.CarriedOutAtUtc == null
                            && (o.RemovalAwaitedSinceUtc != null || o.ScopeLines.Any(l => l.JournalEntryId != null))).ToListAsync(cancellationToken))
            .Where(o => o.WasCarriedOutAs(lines[o.Id], closed[o.Id].ToHashSet())).Select(o => o.Id).ToHashSet();
    }

    /// <summary>What each line of an order did, by its entries: those of one line say the same, or are in doubt (<see cref="DoubtedAsync"/>).</summary>
    private static IReadOnlyDictionary<Guid, string> DispositionsOf(IEnumerable<CourtOrderJournaled> entries) =>
        entries.DistinctBy(e => e.Entry!.LineId).ToDictionary(e => e.Entry!.LineId, e => e.Entry!.Disposition);

    /// <summary>
    /// Writes on an order of which something is back and could not be removed again that nobody else is to change or end it, when the
    /// backup holds it as it was before it was carried out. What fails is logged: the records are hidden all the same, and the next check
    /// tries again.
    /// </summary>
    /// <param name="closed">The lines of the order whose record the journal says was sealed with it.</param>
    /// <param name="wereSealed">The records that were sealed when it was carried out (<see cref="SealedWhen"/>).</param>
    private async Task LeaveToTheSystemAsync(
        IReadOnlyList<CourtOrderJournaled> entries, IReadOnlySet<Guid> closed, IReadOnlySet<Guid> wereSealed, CancellationToken cancellationToken)
    {
        var of = entries[0].Entry!;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(of.JurisdictionId);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var order = await CourtOrderRepeat.FindAsync(db, RecordAccess.AllOf(of.AgencyId), of.OrderId, DispositionsOf(entries), closed, wereSealed,
                scope.ServiceProvider.GetRequiredService<IAgencyTimeZoneProvider>().GetTimeZone(of.AgencyId), cancellationToken);
            if (order is not null && await order.AwaitAsync(db, DateTime.UtcNow, cancellationToken))
                await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Court order {OrderId}, whose records are back from a restored backup, could not be kept from being changed. The next check tries again.", of.OrderId);
        }
    }

    /// <summary>
    /// Removes again what went with one order, all of its lines in one transaction. A line that something stands in the way of is
    /// left out and the others are planned again without it: a court ordered each of them destroyed.
    /// </summary>
    /// <param name="back">The entries of which something is there again. None are when all that is left is to finish the order (<see cref="AwaitedAsync"/>).</param>
    /// <param name="rowsBack">Those of them of which it is more than a file.</param>
    /// <param name="closed">The lines of the order whose record the journal says was sealed with it (PR 7b-3).</param>
    /// <param name="seals">What the journal says of seals and of their ends.</param>
    /// <param name="sealedRecords">The records the journal says were sealed, before they went, whatever the backup says.</param>
    /// <param name="endings">The orders that the journal says ended, by their id.</param>
    /// <returns>How many lines were done, and the entries of those that were not.</returns>
    private async Task<(int Removed, List<CourtOrderJournaled> Blocked)> RepeatAsync(
        List<CourtOrderJournaled> entries, HashSet<Guid> back, HashSet<Guid> rowsBack, IReadOnlySet<Guid> closed, IReadOnlyCollection<CourtOrderJournaled> seals,
        IReadOnlySet<Guid> sealedRecords, IReadOnlyDictionary<Guid, EndedOrder> endings,
        List<(CourtOrderSubject By, IReadOnlyDictionary<Guid, IReadOnlySet<Guid>> People)> takenOut, CancellationToken cancellationToken)
    {
        var order = entries[0].Entry!;
        // A line carried out, restored and carried out again by hand has two entries: what either says went, goes.
        var lines = entries.GroupBy(e => e.Entry!.LineId).Select(g => new CourtOrderSubjectLine(
            g.Key, g.Last().Content!.RecordType, g.Last().Content!.RecordId, g.Last().Entry!.Disposition,
            new CourtOrderJournaledLine(g.Last().Id, g.Select(e => (e.Entry!.WrittenAtUtc, e.Content!)).ToList()))
        {
            IsBack = g.Any(e => back.Contains(e.Id)), AreRowsBack = g.Any(e => rowsBack.Contains(e.Id)),
            Identity = g.Last().Content!.Identity is { } identity
                ? new CourtOrderSubjectIdentity(identity.Basis, identity.SubstituteNameId, ProtectionOrderNamedWrongPerson: false)
                {
                    Moved = g.SelectMany(e => e.Content!.Identity!.Moved).SelectMany(t => t.Value.Select(id => (t.Key, Guid.Parse(id)))).ToHashSet(),
                }
                : null,
        }).ToList();
        var wereSealed = SealedWhen(seals, entries.Min(e => e.Entry!.WrittenAtUtc));
        var blocked = new HashSet<Guid>();
        using var noRebuild = CourtOrderRepeat.TryHoldRebuilds(order.JurisdictionId);
        if (noRebuild is null)
        {
            logger.LogWarning("Records a restored backup brought back are not removed yet: the read models are being rebuilt. Trying again in the next maintenance window.");
            return (0, entries);
        }
        while (lines.Where(l => !blocked.Contains(l.Id)).ToList() is { Count: > 0 } todo)
        {
            // The others went at an earlier check: there is nothing to do, and nothing to tell, until what is in the way of this one is gone.
            if (blocked.Count > 0 && !entries.Any(e => back.Contains(e.Id) && !blocked.Contains(e.Entry!.LineId)))
                return (0, entries.Where(e => blocked.Contains(e.Entry!.LineId)).ToList());
            try
            {
                var carriedOutAt = entries.Max(e => e.CompletedAtUtc ?? e.Entry!.WrittenAtUtc);
                var (obstacles, removed) = await RepeatOnceAsync(
                    new CourtOrderSubject(order.OrderId, order.JurisdictionId, order.AgencyId, todo, [], Again: true) { WereSealed = wereSealed },
                    lines, closed, sealedRecords, endings, carriedOutAt, takenOut, cancellationToken);
                if (obstacles.Count == 0)
                    return (removed ? todo.Count : 0, entries.Where(e => blocked.Contains(e.Entry!.LineId)).ToList());
                foreach (var reasons in obstacles.GroupBy(o => o.LineId))
                {
                    blocked.Add(reasons.Key);
                    logger.LogWarning(
                        "A record that court order {OrderId} removed is back from a restored backup and cannot be removed again by the system until "
                        + "somebody has dealt with what stands in the way. {Reasons}", order.OrderId, string.Join(' ', reasons.Select(o => o.Reason).Distinct()));
                }
                // With the arrests and the citations gone nothing would say any more who was on such a report, and without them there is nobody to look for.
                var together = lines.Where(l => l.IsNamedByOthers || l.RecordType is CourtOrders.ArrestRecord or CourtOrders.CitationRecord).ToList();
                if (together.Exists(l => l.IsNamedByOthers) && together.Exists(l => blocked.Contains(l.Id)))
                    blocked.UnionWith(together.Select(l => l.Id));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                blocked.UnionWith(todo.Select(l => l.Id));
                logger.LogError(exception,
                    "The records that court order {OrderId} removed are back from a restored backup and could not be removed again. The next check tries again.", order.OrderId);
            }
        }
        return (0, entries);
    }

    /// <summary>The records that were sealed when an order was carried out: the journal has a seal from before that, and no end of it by then.</summary>
    private static HashSet<Guid> SealedWhen(IReadOnlyCollection<CourtOrderJournaled> seals, DateTime at)
    {
        // The end of a line is written under the line's id, the lift of an order under the order's.
        var ends = seals.Where(e => e.Entry!.Disposition == CourtOrderJournalEntry.Lifted && e.Entry.WrittenAtUtc < at).ToLookup(e => e.Entry!.LineId, e => e.Entry!.WrittenAtUtc);
        return seals.Where(e => e.Entry!.Disposition == CourtOrders.Seal && e.Entry.WrittenAtUtc < at
                && !ends[e.Entry.LineId].Concat(ends[e.Entry.OrderId]).Any(end => end >= e.Entry.WrittenAtUtc))
            .Select(e => e.Content!.RecordId).ToHashSet();
    }

    /// <summary>
    /// What was removed again, with what the journal says of the seals: a backup from before a record was sealed has it as open, and what an order's line then says of
    /// the record, once it is gone, would be anybody's to read. Not of a record that stays: it can have been sealed since.
    /// </summary>
    private static CourtOrderRemovalResult WithSealsOf(
        CourtOrderRemovalResult done, IReadOnlyList<CourtOrderSubjectLine> lines, IReadOnlySet<Guid> sealedRecords)
    {
        var ofSealed = lines.Where(l => !l.TakesPersonOut && sealedRecords.Contains(l.RecordId)).Select(l => l.Id).ToHashSet();
        return done with
        {
            Lines = done.Lines.ToDictionary(l => l.Key, l => ofSealed.Contains(l.Key) ? l.Value with { WasSealed = true } : l.Value),
            Gone = done.Gone.Select(r => sealedRecords.Contains(r.RecordId) ? r with { WasSealed = true } : r).ToList(),
        };
    }

    /// <param name="all">Every line the order removed, those included that something stands in the way of now.</param>
    /// <param name="closed">Every line whose record the order sealed: the order is not carried out again in the register where that has others.</param>
    /// <param name="sealedRecords">As for <see cref="RepeatAsync"/>.</param>
    /// <param name="takenOut">Whom this takes out of a record that stays is added, once it is done.</param>
    /// <returns>What stands in the way, or else whether anything was left to remove.</returns>
    private async Task<(IReadOnlyList<CourtOrderObstacle> Obstacles, bool Removed)> RepeatOnceAsync(
        CourtOrderSubject of, IReadOnlyCollection<CourtOrderSubjectLine> all, IReadOnlySet<Guid> closed, IReadOnlySet<Guid> sealedRecords,
        IReadOnlyDictionary<Guid, EndedOrder> endings, DateTime carriedOutAtUtc, List<(CourtOrderSubject By, IReadOnlyDictionary<Guid, IReadOnlySet<Guid>> People)> takenOut,
        CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(of.JurisdictionId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // Nobody in particular: every record of the order's agency, as the executor reads in system mode.
        var access = RecordAccess.AllOf(of.AgencyId);
        await using var removal = new CourtOrderRemoval(
            db, await db.Database.BeginTransactionAsync(cancellationToken), of, scopes, store, afterCommit, tombstones, logger);

        var order = await CourtOrderRepeat.FindAsync(db, access, of.OrderId, all.ToDictionary(l => l.Id, l => l.Disposition), closed, of.WereSealed,
            scope.ServiceProvider.GetRequiredService<IAgencyTimeZoneProvider>().GetTimeZone(of.AgencyId), cancellationToken);
        var plan = await removal.PlanAsync(
            await CourtOrderRepeat.PersonNamesAsync(
                db, access,
                of.Lines.Select(l => new CourtOrderRemovedRecord(l.Id, l.RecordType, l.RecordId, l.TakesPersonOut ? order?.StillToTakeOut(l.Id) ?? [] : null)).ToList(),
                cancellationToken),
            cancellationToken);
        if (plan.Obstacles.Count > 0)
            return (plan.Obstacles, false);

        // Of those left out too: what goes now can be what says that one of them was restricted.
        var restricted = await CourtOrderRemoval.RestrictedAsync(db, new CourtOrderTables(db), all, cancellationToken);
        var gone = await removal.GoneAsync(all, cancellationToken);
        // Neither the journal nor an order that the backup does not have says who is taken out of a record that stays: whoever is on it before, and not after.
        var stays = of.Lines.Where(l => l.TakesPersonOut).Select(l => l.RecordId).Distinct().ToList();
        // A report that an arrest or a citation goes from stays too, and whoever was on it by that alone, or by a filing that goes with it, is on it no more.
        var others = of.Lines.Where(l => l.RecordType is CourtOrders.ArrestRecord or CourtOrders.CitationRecord).Select(l => l.RecordId).ToList();
        var reports = (await CourtOrderPeopleOut.ReportsOfAsync(db, access, others, cancellationToken)).Except(of.Lines.Select(l => l.RecordId)).ToList();
        var onReports = await CourtOrderPeopleOut.OnReportsAsync(db, access, reports, cancellationToken);
        var before = await CourtOrderRepeat.NamesOnAsync(db, stays, cancellationToken);
        var done = WithSealsOf(await removal.DeleteAsync(cancellationToken), of.Lines, sealedRecords);
        var after = await CourtOrderRepeat.NamesOnAsync(db, stays, cancellationToken);
        var onReportsAfter = await CourtOrderPeopleOut.OnReportsAsync(db, access, reports, cancellationToken);
        var people = stays.Select(r => (Record: r, Names: before[r].Except(after[r]).ToHashSet()))
            .Concat(reports.Select(r => (Record: r, Names: onReports[r].Except(onReportsAfter[r]).ToHashSet())))
            .Where(p => p.Names.Count > 0).ToDictionary(p => p.Record, p => (IReadOnlySet<Guid>)p.Names);
        await CourtOrderRepeat.ResyncAsync(db, of.JurisdictionId, of.AgencyId, plan.Survivors, cancellationToken);
        // The backup has the agency's other orders as they were too: what they say of these records goes again (B11 (4)).
        await EndOthersAsync(db, of, done.Gone, endings, cancellationToken);
        if (people.Count > 0)
            await CourtOrderPeopleOut.GiveUpNameFieldsAsync(db, of.AgencyId, of.OrderId, people, cancellationToken);
        var files = await removal.FindFilesAsync(cancellationToken);
        var cases = await CasesToldAsync(scope.ServiceProvider, of.AgencyId, removal.CasesOpenedSince, cancellationToken);
        if (order is not null)
            await order.CompleteAsync(db, done, restricted, gone, carriedOutAtUtc, cancellationToken);
        // One of which a part is still to be removed again is marked carried out with that part, and one that had ended is written as it ended: nobody has to
        // enter either.
        var orderStands = order is not null || endings.GetValueOrDefault(of.OrderId) is { Note: not null, IsWhole: true }
            || await db.CourtOrders.IgnoreQueryFilters().AsNoTracking().AnyAsync(o => o.Id == of.OrderId && o.CarriedOutAtUtc != null, cancellationToken);
        var removed = removal.RowsDeleted > 0 || files > 0 || removal.TextsRedactedAgain > 0 || removal.OwnersEmptied > 0 || order is null;
        var finished = order is { IsFinished: true };
        db.AuditLogReadModels.Add(AuditRow(IntegrityActions.RestoredRecordsRemoved, of.OrderId, of.JurisdictionId, of.AgencyId,
            (removed
                ? "Records that a court order had removed were back, as after a restored backup, and were removed again."
                : finished
                    ? "The last of the records that a court order had removed, and a restored backup had brought back, was gone already: the order is finished."
                    : "Records that a court order had removed, and a restored backup had brought back, were gone already. The order is not finished: it has others.")
            + (orderStands ? string.Empty : " The order itself is not in the register as carried out: somebody has to enter that.")
            + (removal.TextsToRead == 0 ? string.Empty : " Records that stay have text, or a proposed update waiting, that may speak of them: somebody has to read it.")
            + (cases.Count == 0 ? string.Empty : $" {CasesWent(cases)}")
            + (removal.LeftToAgencies.Count == 0 ? string.Empty : " Another agency's own log of a print of one of them stays, and that agency's administrator was told."),
            new
            {
                lines = of.Lines.Count, lineIds = of.Lines.Select(l => l.Id).ToList(), rows = removal.RowsDeleted, files, orderStands, textsRedacted = removal.TextsRedactedAgain, textsToRead = removal.TextsToRead,
                ownersEmptied = removal.OwnersEmptied,
                casesOpenedSince = cases.Count, leftToOtherAgencies = removal.LeftToAgencies.Sum(a => a.Rows.Count),
            }));
        await db.SaveChangesAsync(cancellationToken);
        if (removed)
            await CourtOrderAfterCommit.GoneNowAsync(db, of.OrderId, cancellationToken);
        await removal.CommitAgainAsync(cancellationToken);
        if (people.Count > 0)
            takenOut.Add((of, people));
        // After the commit: an alert about what did not happen would send somebody looking for nothing. Each on its agency's own log, of which
        // only those who manage that agency's log read what it says: who opened a case is not another agency's to know, nor is what an agency printed.
        foreach (var theirs in removal.LeftToAgencies)
            await alerts.OpenOrRaiseAsync(
                AuditAlertKinds.RemovedRecordInPrintLog, AuditChains.For(AuditCategories.AuditRead, of.JurisdictionId, theirs.AgencyId), theirs.Told(again: true), cancellationToken);
        if (cases.Count > 0)
            await alerts.OpenOrRaiseAsync(
                AuditAlertKinds.RestoredCaseRemoved, AuditChains.For(AuditCategories.AuditRead, of.JurisdictionId, of.AgencyId), CasesWent(cases), cancellationToken);

        if (!removed)
        {
            logger.LogWarning(
                "Records that court order {OrderId} removed and a restored backup had brought back were gone already. The order is finished: {Finished}.", of.OrderId, finished);
            return ([], false);
        }
        logger.LogWarning(
            "Records that court order {OrderId} removed were back, as after a restored backup, and were removed again ({Rows} rows, {Files} files). "
            + "The order is in the register as it should be: {OrderStands}. Texts of other records to read: {Texts}.",
            of.OrderId, removal.RowsDeleted, files, orderStands, removal.TextsToRead);
        if (of.Lines.Any(l => l.AreRowsBack))
            afterCommit.RemovedAgain(of.OrderId, of.Lines.Where(l => l.AreRowsBack).Select(l => l.Id), removal.LeftToAgencies.SelectMany(a => a.Rows),
                done.Gone.Where(r => r.WasSealed).Select(r => r.RecordId), DateTime.UtcNow);
        await AlertAsync(of.JurisdictionId, "Records a court order had removed were back and were removed again. The audit entry says what is left to do.", cancellationToken);
        return ([], true);
    }

    /// <summary>
    /// Each case that went with a restored incident, as the alert names it (the owner, 28 December 2026): when it was opened, in the agency's
    /// time, and by whom. A case has no number of its own, and its report's number is what the order removed.
    /// </summary>
    private static async Task<IReadOnlyList<string>> CasesToldAsync(
        IServiceProvider services, Guid agencyId, IReadOnlyList<CourtOrderCaseOpenedSince> cases, CancellationToken cancellationToken)
    {
        if (cases.Count == 0)
            return [];
        var zone = services.GetRequiredService<IAgencyTimeZoneProvider>().GetTimeZone(agencyId);
        var names = new Dictionary<Guid, string>();
        try
        {
            names = (await services.GetRequiredService<IUserDirectory>().GetAgencyUsersAsync(agencyId, cancellationToken))
                .Where(u => u.HasName).GroupBy(u => u.UserId).ToDictionary(g => g.Key, g => g.First().DisplayName);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Who opened it is a help, not a condition: the removal goes on, and the case is told of by its time alone.
        }
        return cases.Select(c =>
            $"{TimeZoneInfo.ConvertTimeFromUtc(c.OpenedAtUtc, zone).ToString("MMMM d, yyyy 'at' h:mm tt", CultureInfo.InvariantCulture)} {AgencyTimeZone.Abbreviation(zone, c.OpenedAtUtc)}"
            + (c.OpenedByUserId is { } by && names.TryGetValue(by, out var name) ? $" by {name}" : string.Empty)).ToList();
    }

    /// <summary>At most three are named, so that the alert's text stays within its length whatever a name's.</summary>
    private static string CasesWent(IReadOnlyList<string> cases) =>
        (cases.Count == 1
            ? $"A case was opened on a report after a backup had brought it back, and went with the report when the court order's removal was repeated: the case opened on {cases[0]}."
            : $"{cases.Count} cases were opened on reports after a backup had brought them back, and went with their reports when the court order's removal was repeated: "
              + $"those opened on {string.Join("; ", cases.Take(3))}{(cases.Count > 3 ? "; and others" : string.Empty)}.")
        + " Whoever worked on it has to be told.";

    /// <summary>
    /// Empties what the audit trail says again of the records of carried-out orders, by the journal, and counts it on the order where that
    /// says the trail was not cleared.
    /// </summary>
    /// <returns>How many lines have such entries still: those of a look, and of an order that failed.</returns>
    private async Task<int> EmptyTrailAsync(IEnumerable<IEnumerable<CourtOrderJournaled>> orders, bool apply, CancellationToken cancellationToken)
    {
        var left = 0;
        foreach (var order in orders.Select(o => o.OrderBy(e => e.Entry!.WrittenAtUtc).ToList()))
        {
            var of = order[^1].Entry!;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(of.JurisdictionId);
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
                var tables = new CourtOrderTables(db);
                var lines = order.Select(e => new CourtOrderTrail.Line(e.Entry!.LineId, e.Entry.Disposition, e.Content!)).ToList();
                var (people, allKnown) = await CourtOrderTrail.PeopleAsync(db, of.AgencyId, of.OrderId, lines, cancellationToken);
                var request = new AuditTombstoneRequest(of.JurisdictionId)
                {
                    Removed = await CourtOrderTrail.GoneAsync(tables, CourtOrderTrail.RowsOf(lines), cancellationToken),
                    Changed = await CourtOrderTrail.ChangedAsync(db, new CourtOrderWalk(tables), of.OrderId, lines, cancellationToken),
                    Read = CourtOrderTrail.Read(lines),
                    People = people,
                    ChangedBeforeUtc = of.WrittenAtUtc,
                    PlainMessages = CourtOrderStoreCatalog.PlainAuditMessages,
                    WithWhatWasAsked = true,
                    CountedFor = of.AgencyId,
                };
                // What a request that was running then has written since is for the second look, while that is to come: nothing was restored. Where a
                // restored trail has such an entry, it has older ones.
                var isRecent = DateTime.UtcNow - of.WrittenAtUtc < CourtOrderAfterCommit.SweepAgainWithin;
                if (!await CourtOrderTrail.IsThereAsync(db, request, isRecent ? of.WrittenAtUtc - CourtOrderAfterCommit.LongestRequest : of.WrittenAtUtc, cancellationToken))
                    continue;
                if (!apply)
                {
                    left += order.DistinctBy(e => e.Entry!.LineId).Count();
                    continue;
                }

                var emptied = await tombstones.ReplaceAsync(db, request, cancellationToken);
                await CountTrailAsync(db, of.OrderId, emptied, cancellationToken);
                // Told as records removed again are: nothing was removed here, and an entry of the journal that no order wrote would end up here. Where every
                // entry was another agency's, the agency of the order is told nothing: that some were emptied and none counted would say whose they were.
                var isTold = emptied.Count > 0;
                if (isTold)
                    db.AuditLogReadModels.Add(AuditRow(IntegrityActions.RestoredEntriesEmptied, of.OrderId, of.JurisdictionId, of.AgencyId,
                        "The audit trail said again, or still, what a court order had removed, and those entries were emptied."
                        + (allKnown ? string.Empty : " Nothing says any more whom the order took out of a record that stays: entries that name both can be left."),
                        new { entries = emptied.Sum(e => e.Entries), listed = emptied.Sum(e => e.Subjects), peopleKnown = allKnown }));
                await db.SaveChangesAsync(cancellationToken);
                await CourtOrderAfterCommit.GoneNowAsync(db, of.OrderId, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                logger.LogWarning(
                    "The audit trail still said, or said again, what court order {OrderId} removed. {Count} entries that the order counts were emptied.",
                    of.OrderId, emptied.Sum(e => e.Entries));
                if (isTold)
                    await AlertAsync(of.JurisdictionId, "The audit trail said again what a court order had removed, and was emptied of it. The audit entry says how much.", cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                left += order.DistinctBy(e => e.Entry!.LineId).Count();
                logger.LogError(exception, "Audit entries that say what court order {OrderId} removed could not be emptied. The next check tries again.", of.OrderId);
            }
        }
        return left;
    }

    /// <summary>The order's own counts, where they say that the trail was found and not cleared. One that says it was cleared stays as it is.</summary>
    private static async Task CountTrailAsync(
        AppDbContext db, Guid orderId, IReadOnlyList<AuditTombstoneCount> emptied, CancellationToken cancellationToken)
    {
        if (!await db.CourtOrders.IgnoreQueryFilters().AnyAsync(o => o.Id == orderId && o.CarriedOutAtUtc != null, cancellationToken))
            return;
        var counts = await db.CourtOrderStoreCounts.IgnoreQueryFilters()
            .Where(c => c.OrderId == orderId && (c.Store == CourtOrderTrail.Entries || c.Store == CourtOrderTrail.Listed)).ToListAsync(cancellationToken);
        db.CourtOrderStoreCounts.RemoveRange(counts.Where(c => c.Cleared < c.Found));
        var stand = counts.Where(c => c.Cleared == c.Found).Select(c => (c.LineId, c.Store)).ToHashSet();
        foreach (var of in emptied)
            foreach (var (store, count) in new[] { (CourtOrderTrail.Entries, of.Entries), (CourtOrderTrail.Listed, of.Subjects) })
                if (count > 0 && !stand.Contains((of.Key, store)))
                    db.CourtOrderStoreCounts.Add(new CourtOrderStoreCount(orderId, of.Key, store, count, count));
    }

    /// <summary>What was found of the whole records some entries name.</summary>
    /// <param name="AnyBack">Some are there, or whether they are could not be told.</param>
    /// <param name="Hidden">How many are hidden.</param>
    private readonly record struct Kept(bool AnyBack, int Hidden);

    /// <summary>
    /// Hides what is back and was not removed again (<see cref="HoldAsync"/>), and tells somebody, once for each order. What fails
    /// for one order is logged and keeps no other from being looked at.
    /// </summary>
    /// <param name="isBack">Something of theirs is there, whether or not a whole record is; false when only the whole records can be asked for.</param>
    private async Task<Kept> KeepAsync(IReadOnlyList<CourtOrderJournaled> entries, bool isBack, bool apply, CancellationToken cancellationToken)
    {
        var of = entries[0].Copies[0];
        // The record of a mark, or of a seal, was never gone.
        var isOfMark = entries.All(e => e.IsOfMark || e.IsOfSeal);
        var left = isOfMark
            ? "An entry about an order that keeps records from the public cannot be relied on, and there is no record to hide. The log says why."
            : "Something a court order had removed is back and could not be removed again, and there is no whole record to hide. The log says why.";
        Kept kept;
        try
        {
            kept = await HoldAsync(entries, apply, cancellationToken);
            if (kept.Hidden > 0)
                left = isOfMark
                    ? "Records under an order that keeps them from the public are without its mark, and it could not be put on again. They are hidden until it can. The log says why."
                    : "Records a court order had removed are back and could not be removed again. They are hidden until somebody has dealt with them.";
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (isOfMark)
                logger.LogCritical(exception,
                    "Records that court order {OrderId} keeps from the public are without its mark, as after a restored backup, and could be neither marked nor hidden. "
                    + "The next check tries again.", of.OrderId);
            else
                logger.LogCritical(exception,
                    "Records that court order {OrderId} removed are back, as after a restored backup, and could be neither removed nor hidden. The next check tries again.",
                    of.OrderId);
            kept = new Kept(AnyBack: true, 0);
            left = isOfMark
                ? "Records under an order that keeps them from the public are without its mark, and could be neither marked nor hidden. The log says why."
                : "Records a court order had removed are back and could be neither removed again nor hidden. The log says why.";
        }
        if (apply && (isBack || kept.AnyBack) && _told.TryAdd(of.OrderId, true))
            await AlertAsync(of.JurisdictionId, left, cancellationToken);
        return kept;
    }

    /// <summary>
    /// Hides every whole record of the order's agency that the entries name and that is there, from everyone but those who carry
    /// court orders out. The mark stays until the record is removed, or for one a person was taken out of until they are out of it again
    /// (<see cref="ShowAgainAsync"/>): that nothing asks for it any more is a person's to say.
    /// </summary>
    private async Task<Kept> HoldAsync(IReadOnlyList<CourtOrderJournaled> entries, bool apply, CancellationToken cancellationToken)
    {
        var named = entries.SelectMany(e => e.Records(CourtOrderRemoval.SubjectTables)).Distinct().ToList();
        if (named.Count == 0)
            return default;
        var of = entries[0].Copies[0];
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(of.JurisdictionId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var tables = new CourtOrderTables(db);
        var there = new List<(string Type, Guid Id, Guid JurisdictionId, Guid AgencyId)>();
        foreach (var by in named.GroupBy(r => r.Table))
            foreach (var row in await tables.SelectAsync(tables[by.Key], "Id", by.Select(r => r.Id).ToList(), ["JurisdictionId", "AgencyId"], cancellationToken))
                there.Add((CourtOrderMarking.TypeOf(by.Key), CourtOrderTables.ToGuid(row[0]), CourtOrderTables.ToGuid(row[1]), CourtOrderTables.ToGuid(row[2])));
        if (there.Count == 0 || !apply)
            return new Kept(there.Count > 0, 0);

        // An order reaches its own agency's records, and the names of the jurisdiction. Others an entry does not hide.
        var others = there.RemoveAll(r => r.JurisdictionId != of.JurisdictionId || (r.Type != CourtOrders.NameRecord && r.AgencyId != of.AgencyId));
        if (others > 0)
            logger.LogError(
                "The journal's entry of court order {OrderId} names {Count} records of another agency, which are left as they are. Somebody has to "
                + "look at the entry (runbook, \"After a restore\").", of.OrderId, others);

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
            return new Kept(true, there.Count);
        // An order of nondisclosure removed nothing, nor did one that seals: whoever reads this must not take its records for ones to delete.
        var isOfSeal = entries.All(e => e.IsOfSeal);
        var isOfMark = isOfSeal || entries.All(e => e.IsOfMark);
        db.AuditLogReadModels.Add(AuditRow(IntegrityActions.RestoredRecordsHeld, of.OrderId, of.JurisdictionId, of.AgencyId,
            (isOfMark
                ? $"Records under an order {(isOfSeal ? "that seals them" : "of nondisclosure")} are without its mark, as after a restored backup, and the system could not put it on again. The order removed "
                  + "nothing, and the agency keeps them. "
                : "Records that a court order had removed are back, as after a restored backup, and could not be removed again by the system. ")
            + "They are hidden from everyone but those who carry court orders out.", new { records = hidden }));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (isOfMark)
            logger.LogError(
                "{Count} records that court order {OrderId} keeps from the public are without its mark, as after a restored backup, and it could not be put on again. They "
                + "are hidden from everyone but those who carry court orders out (runbook, \"After a restore\").", hidden, of.OrderId);
        else
            logger.LogError(
                "{Count} records that court order {OrderId} removed are back, as after a restored backup, and could not be removed again. They are hidden "
                + "from everyone but those who carry court orders out (runbook, \"After a restore\").", hidden, of.OrderId);
        return new Kept(true, there.Count);
    }

    /// <summary>
    /// Shows a record again that an earlier check, or an older version, hid, now that the person is out of it as the order left it, or that it is under
    /// the order's own mark or its seal: that record stays, so what hides it would never go by itself. A version from before a seal had a form of its own
    /// hides every sealed record at each of its checks.
    /// </summary>
    /// <param name="entries">Entries that can be relied on, and whose record nothing in this check asks to hide.</param>
    private async Task ShowAgainAsync(IEnumerable<CourtOrderJournaled> entries, CancellationToken cancellationToken)
    {
        foreach (var order in entries.Where(e => CourtOrders.TakesPersonOut(e.Entry!.Disposition) || e.Entry.Disposition is CourtOrders.Restrict or CourtOrders.Seal)
                     .GroupBy(e => e.Entry!.OrderId))
        {
            var of = order.First().Entry!;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(of.JurisdictionId);
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var ids = order.Select(e => e.Content!.RecordId).Distinct().ToList();
                var held = db.Set<RestrictedRecord>().IgnoreQueryFilters().Where(r => ids.Contains(r.RecordId) && r.JurisdictionId == of.JurisdictionId
                    && r.AgencyId == of.AgencyId && (r.Restrictions & (int)RecordRestrictions.HeldForCourtOrder) != 0);
                if (!await held.AnyAsync(cancellationToken))
                    continue;

                await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
                await RecordRestrictionStamper.LockRecordsAsync(db, ids, cancellationToken);
                var marks = await held.ToListAsync(cancellationToken);
                foreach (var mark in marks)
                    if (mark.Flags == RecordRestrictions.HeldForCourtOrder)
                        db.Set<RestrictedRecord>().Remove(mark);
                    else
                        mark.Set(mark.Flags & ~RecordRestrictions.HeldForCourtOrder, DateTime.UtcNow);
                db.AuditLogReadModels.Add(AuditRow(IntegrityActions.RestoredRecordsShown, of.OrderId, of.JurisdictionId, of.AgencyId,
                    "Records that stay under a court order, and that were hidden because they were not found as it had left them, are as it left them. "
                    + "They are no longer hidden for it.", new { records = marks.Count }));
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                logger.LogWarning("{Count} records that stay are as court order {OrderId} left them again, and are no longer hidden.", marks.Count, of.OrderId);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception,
                    "Records that stay are as court order {OrderId} left them again and could not be shown. The next check tries again.", of.OrderId);
            }
        }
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
