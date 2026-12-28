using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Audit.Integrity;

/// <summary>What one verification run did.</summary>
/// <param name="Chains">Chains looked at.</param>
/// <param name="Entries">Entries checked.</param>
/// <param name="FullChains">Chains checked from their start (the weekly check, or one whose progress could not be trusted).</param>
/// <param name="Breaks">Breaks found that are not acknowledged, known ones included.</param>
/// <param name="NewBreaks">Breaks found for the first time, each reported.</param>
/// <param name="Acknowledged">Breaks found again that were acknowledged as known exceptions (PR 5e): not counted in <paramref name="Breaks"/>.</param>
public sealed record AuditVerificationResult(int Chains, long Entries, int FullChains, int Breaks, int NewBreaks, int Acknowledged = 0);

/// <summary>
/// Checks the audit chains (roadmap 1.4 PR 5, "Verifier"). Incremental: it keeps how far each chain was checked, MAC'd,
/// in the accounts database, and reads only newer rows, except that each chain is checked from its start every
/// <see cref="FullEvery"/>, and at once when its rows no longer run without a gap or its progress fails its MAC.
/// </summary>
/// <remarks>
/// For each chain it checks that every row's content matches its digest, that every row MAC and chain hash recomputes with
/// the key the row names, that the row is in the chain its own columns name, that sequence numbers run from 1 (or from the
/// entry after the chain's retention checkpoint, PR 5d) without a gap, that each row continues from the one before it, and that the chain reaches its head in the current epoch: a head
/// ahead of the table is a deleted tail, a head whose chain is gone a deleted chain. Each break is reported once
/// (<see cref="AuditBreakReporter"/>); every row before and after it is still checked, and one acknowledged as a known
/// exception (PR 5e) is counted as acknowledged, so it no longer keeps a run from passing.
/// </remarks>
public sealed class AuditChainVerifier(
    IServiceScopeFactory scopes,
    AuditKeyRing keys,
    AuditEpochService epochs,
    AuditBreakReporter breaks,
    TimeProvider time,
    ILogger<AuditChainVerifier> logger)
{
    public static readonly TimeSpan FullEvery = TimeSpan.FromDays(7);
    public const int PageSize = 200;
    public const string Writer = "AuditChainVerifier";

    /// <summary>The pseudo-chain under which a damaged epoch is reported.</summary>
    public const string EpochsChain = "epochs";

    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// The scheduled run, over every chain: each from where it was last checked, in full once a week. A run that completes
    /// with every chain read to its end is recorded (<see cref="AuditVerifierRun"/>), so one overdue opens an alert (PR 5e).
    /// </summary>
    public async Task<AuditVerificationResult> VerifyAsync(bool forceFull, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await VerifyOnceAsync(forceFull, null, onDemand: false, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// An on-demand run (PR 5e, <c>VerifyAuditIntegrityCommand</c>): the new entries of <paramref name="chains"/> (every
    /// chain when null), never the weekly check in full, which stays the scheduled run's. Null when a run or retention is
    /// under way, so none was started: a reader never waits behind the weekly check.
    /// </summary>
    public async Task<AuditVerificationResult?> TryVerifyAsync(IReadOnlyCollection<string>? chains, CancellationToken cancellationToken)
    {
        if (!await _gate.WaitAsync(TimeSpan.Zero, cancellationToken))
            return null;
        try
        {
            return await VerifyOnceAsync(false, chains, onDemand: true, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Runs <paramref name="work"/> while no verification runs in this process: retention removes the start of a chain, and a
    /// run reading that chain meanwhile would take the rows going for missing ones.
    /// </summary>
    internal async Task<T> ExclusiveAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await work();
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class Run(int epoch)
    {
        public int Epoch { get; } = epoch;
        public long Entries;
        public int Full;
        public int Breaks;
        public int NewBreaks;
        public int Acknowledged;
        public int Failed;

        /// <summary>Whether the run of unauthenticated rows being read was reported as acknowledged.</summary>
        public bool UnauthenticatedAcknowledged;

        /// <summary>The records context of the chain being read, and its id: where a break's rows are read for its state.</summary>
        public AppDbContext? Db;
        public string? ChainId;
    }

    private async Task<AuditVerificationResult> VerifyOnceAsync(
        bool forceFull, IReadOnlyCollection<string>? only, bool onDemand, CancellationToken cancellationToken)
    {
        var epoch = await epochs.CurrentAsync(cancellationToken);
        var run = new Run(epoch.Number);
        if (epoch.Number > 0 && !epoch.MacValid)
            await FoundAsync(run, EpochsChain, epoch.Number, "The current epoch does not match its MAC.", AuditBreakKinds.AlteredHead, cancellationToken);

        List<string> chainIds;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            var inTable = await db.Set<AuditLogReadModel>().IgnoreQueryFilters()
                .Where(r => r.ChainId != null && r.ChainSequence != null)
                .Select(r => r.ChainId!)
                .Distinct()
                .ToListAsync(cancellationToken);
            // Every chain with a head in an epoch over this same records database, not only the current one: after a new
            // key's epoch, a chain that has sealed nothing since and is then deleted whole has no head in it (round 2 review).
            var lineageStart = await AuditChainSealer.LineageStartAsync(auth, epoch.Number, cancellationToken);
            var withHeads = await auth.AuditChainHeads.Where(h => h.Epoch <= epoch.Number && h.Epoch >= lineageStart)
                .Select(h => h.ChainId).Distinct().ToListAsync(cancellationToken);
            chainIds = inTable.Union(withHeads, StringComparer.Ordinal)
                .Where(c => only is null || only.Contains(c))
                .Order(StringComparer.Ordinal).ToList();
        }

        foreach (var chainId in chainIds)
        {
            // One chain that cannot be read to its end (the database went away mid-run) does not stop the others.
            try
            {
                await VerifyChainAsync(run, chainId, forceFull, onDemand, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                run.Failed++;
                logger.LogError(exception, "Verifying audit chain {ChainId} failed; the other chains go on.", chainId);
            }
        }

        var result = new AuditVerificationResult(chainIds.Count, run.Entries, run.Full, run.Breaks, run.NewBreaks, run.Acknowledged);
        // An on-demand run reads only what is new in some chains: it writes no row saying nothing was found (its request's own
        // audit row records it), so the trail's "no break found" is always the scheduled run's (review round 2).
        if (!onDemand && result.Breaks == 0 && result.Entries > 0 && run.Failed == 0)
        {
            await AuditIntegrityRows.WriteAsync(scopes, logger, IntegrityActions.VerificationPassed, Writer, "Information", null, null,
                $"Verified {result.Entries:N0} audit entries in {result.Chains:N0} chains ({result.FullChains:N0} in full): no break found" +
                (result.Acknowledged > 0 ? $" but the {result.Acknowledged:N0} acknowledged as known exceptions." : "."),
                new { epoch = epoch.Number, chains = result.Chains, entries = result.Entries, fullChains = result.FullChains, acknowledged = result.Acknowledged, onDemand },
                cancellationToken);
        }
        else if (result.Breaks > 0)
        {
            logger.LogCritical(
                "Audit verification found {Breaks} breaks ({NewBreaks} new) in {Chains} chains.", result.Breaks, result.NewBreaks, result.Chains);
        }
        // A scheduled run that read every chain to its end completed: the alert monitor counts 48 hours from it.
        if (!onDemand && run.Failed == 0)
        {
            try
            {
                await AuditVerifierRuns.RecordAsync(scopes, keys, epoch.Number, result, time.GetUtcNow().UtcDateTime, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "The completed audit verification could not be recorded; it is recorded after the next run.");
            }
        }
        return result;
    }

    private async Task VerifyChainAsync(Run run, string chainId, bool forceFull, bool onDemand, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var rows = db.Set<AuditLogReadModel>().IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.ChainId == chainId && r.ChainSequence != null);
        (run.Db, run.ChainId) = (db, chainId);

        var head = await auth.AuditChainHeads.AsNoTracking()
            .FirstOrDefaultAsync(h => h.ChainId == chainId && h.Epoch == run.Epoch, cancellationToken);
        if (head is not null && !await VerifiesAsync(head.KeyId, head.Canonical(head.KeyId), head.Mac, cancellationToken))
        {
            await FoundAsync(run, chainId, head.Sequence, "Its head in the accounts database does not match its MAC.", AuditBreakKinds.AlteredHead, cancellationToken);
            head = null;
        }

        var progress = await auth.AuditChainVerifications
            .FirstOrDefaultAsync(v => v.ChainId == chainId && v.Epoch == run.Epoch, cancellationToken);
        var progressTrusted = progress is not null
            && await VerifiesAsync(progress.KeyId, progress.Canonical(progress.KeyId), progress.Mac, cancellationToken);
        if (progress is not null && !progressTrusted)
            await FoundAsync(run, chainId, progress.VerifiedSequence, "The verifier's progress in the accounts database does not match its MAC.", AuditBreakKinds.AlteredHead, cancellationToken);
        // What an earlier run checked, before this one records its own.
        var (verifiedThrough, verifiedHash) = progressTrusted ? (progress!.VerifiedSequence, progress.VerifiedHash) : (0L, null);

        // The heads of earlier epochs over this same records database (a new key's epoch keeps the table): the chain must
        // still reach each. Their MACs may not verify now (their key is gone), but nobody without the accounts database can
        // have changed them, so their values are compared.
        var lineageStart = await AuditChainSealer.LineageStartAsync(auth, run.Epoch, cancellationToken);
        var earlierHeads = await auth.AuditChainHeads.AsNoTracking()
            .Where(h => h.ChainId == chainId && h.Epoch < run.Epoch && h.Epoch >= lineageStart)
            .ToListAsync(cancellationToken);

        // Where retention removed the chain's start (PR 5d): entries up to the checkpoint may be gone, and the first left
        // continues from the hash it names. One that cannot be trusted is reported and passed over, so the rows it would
        // cover are missing rows.
        var checkpoint = await AuditCheckpoints.TrustedAsync(auth, keys, chainId, run.Epoch, lineageStart,
            untrusted => FoundAsync(run, chainId, untrusted.Checkpoint.PurgedThroughSequence, untrusted.Detail, untrusted.Kind, cancellationToken),
            cancellationToken);
        var purgedThrough = checkpoint?.PurgedThroughSequence ?? 0;
        var purgedHash = checkpoint?.HashAtSequence;
        if (checkpoint is not null && head is not null && head.Sequence == purgedThrough && !AuditCanonical.Same(head.Hash, purgedHash))
            await FoundAsync(run, chainId, purgedThrough, "Its head in the accounts database differs from the retention checkpoint at the same entry.", AuditBreakKinds.AlteredHead, cancellationToken);

        // An on-demand run reads a chain only on from trusted progress: one with none is the scheduled run's, before the chain is
        // counted in full (review round 3).
        if (onDemand && !progressTrusted)
            return;

        // Counted in full only by the scheduled run: an on-demand one reads no more than what is new (its gaps and shared places
        // are the scheduled run's to find).
        if (onDemand && !await rows.AnyAsync(cancellationToken))
            return;
        var count = onDemand ? 1 : await rows.LongCountAsync(cancellationToken);
        if (count == 0)
        {
            var reached = Math.Max(head?.Sequence ?? 0, Math.Max(verifiedThrough, earlierHeads.Select(h => h.Sequence).DefaultIfEmpty(0).Max()));
            if (reached > purgedThrough && purgedThrough == 0)
                await FoundAsync(run, chainId, 1, $"The chain had reached entry {reached}, and none of its entries is left.", AuditBreakKinds.DeletedChain, cancellationToken, reached);
            else if (reached > purgedThrough)
                await FoundAsync(run, chainId, purgedThrough + 1,
                    $"The chain had reached entry {reached}; retention removed it through entry {purgedThrough}, and none of its entries after is left.",
                    AuditBreakKinds.DeletedTail, cancellationToken, reached);
            return;
        }

        var stats = new
        {
            First = (await rows.MinAsync(r => r.ChainSequence, cancellationToken))!.Value,
            Last = (await rows.MaxAsync(r => r.ChainSequence, cancellationToken))!.Value,
        };
        // Distinct sequences, so a shared one cannot make up for a missing one in the count below.
        var distinct = onDemand ? count : await rows.Select(r => r.ChainSequence).Distinct().LongCountAsync(cancellationToken);
        // A chain with no gap starts at its first entry (or the one after its checkpoint) and has one row per sequence up to
        // its last: anything else sends the daily run back to the start, so a deleted row is found the next day, not only at
        // the weekly check. Rows a checkpoint covers that are still there (a purge stopped partway) send it back too.
        var unbroken = stats.First == purgedThrough + 1 && count == distinct && distinct == stats.Last - purgedThrough;
        // The first entry from 1 on: where a check in full starts when rows a checkpoint covers are still there.
        var firstPlaced = stats.First >= 1
            ? stats.First
            : await rows.Where(r => r.ChainSequence >= 1).MinAsync(r => r.ChainSequence, cancellationToken) ?? 0;
        var leftover = firstPlaced >= 1 && firstPlaced <= purgedThrough;

        // The sealer gives sequences from 1. A row below that was placed in the chain from outside, where the walk below,
        // which starts at 1, would never read it: it is reported here, once for all of them, at the lowest.
        if (stats.First < 1)
        {
            var below = await rows.LongCountAsync(r => r.ChainSequence < 1, cancellationToken);
            await FoundAsync(run, chainId, stats.First,
                $"{below:N0} {(below == 1 ? "entry holds" : "entries hold")} a place below entry 1 (from {stats.First}), which the sealer never gives: placed in the chain outside the application.",
                AuditBreakKinds.UnauthenticatedInsert, cancellationToken);
        }

        // More rows than sequences: two share one, which the unique index forbids, so it was dropped to insert one. The
        // paging below, by sequence, can step over one that falls at a page's edge, so they are found here.
        if (count > distinct)
        {
            var shared = await rows.GroupBy(r => r.ChainSequence).Where(g => g.Count() > 1).Select(g => g.Key!.Value)
                .OrderBy(x => x).Take(100).ToListAsync(cancellationToken);
            foreach (var sequence in shared)
                await FoundAsync(run, chainId, sequence, $"Two or more entries share entry {sequence}.", AuditBreakKinds.UnauthenticatedInsert, cancellationToken);
        }
        // Reading a chain in full is the scheduled run's (the weekly check, a chain with a gap, progress that cannot be
        // trusted): an on-demand run reads only what is new since trusted progress, and leaves a chain that would need reading
        // from its start to the scheduled run, so a reader cannot have a whole shared log read once a minute (review round 1).
        var full = forceFull || !progressTrusted
            || (!onDemand && (!unbroken || now - progress!.FullVerifiedUtc >= FullEvery))
            || progress!.VerifiedSequence > stats.Last;
        if (onDemand && full)
            return;

        // From the chain's start (its first entry follows none), from the checkpoint retention left (the entry after it
        // follows the hash it names), or from the last entry an earlier run checked. Rows a checkpoint covers that are still
        // there (a purge stopped partway) are checked from the first of them, which follows a removed one, and the one at the
        // checkpoint must be the entry it names.
        if (full)
            run.Full++;
        long expected;
        string? previous;
        var previousKnown = true;
        if (full && leftover)
        {
            expected = firstPlaced;
            previous = null;
            previousKnown = firstPlaced == 1;
        }
        else if (full || progress!.VerifiedSequence < purgedThrough)
        {
            expected = purgedThrough + 1;
            previous = purgedHash;
        }
        else
        {
            expected = progress.VerifiedSequence + 1;
            previous = progress.VerifiedHash;
        }

        // The breaks recorded inside runs (rows flagged by the sealer, or whose key cannot be read or is unknown): a run is
        // reported at its first entry, but the sealer reported one for each batch before PR 5e, and a daily run that begins
        // inside a run reports one there too. Each is consulted where it stands, as retention and the status read them, so an
        // acknowledged run's start never passes a later record of the run that is still open (review round 1).
        // The breaks cannot be read when the accounts database cannot (they could not be recorded either, and are still
        // logged and written to the trail): the run goes on without them.
        HashSet<(string Kind, long Sequence)> runRecords;
        try
        {
            runRecords = (await auth.AuditChainBreaks.AsNoTracking()
                    .Where(b => b.ChainId == chainId && b.Epoch == run.Epoch
                                && (b.Kind == AuditBreakKinds.UnauthenticatedInsert || b.Kind == AuditBreakKinds.KeyUnavailable || b.Kind == AuditBreakKinds.AlteredRow))
                    .Select(b => new { b.Kind, b.Sequence })
                    .ToListAsync(cancellationToken))
                .Select(b => (b.Kind, b.Sequence)).ToHashSet();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "The audit breaks recorded in chain {ChainId} could not be read; it is checked without them.", chainId);
            runRecords = [];
        }

        var lastSequence = expected - 1;
        var lastHash = previousKnown ? previous : null;
        var unavailableRun = false;
        var unknownRun = false;
        var unauthenticatedRun = false;
        // The last place a sequence can hold: a row there ends the walk, which would otherwise wrap round to the start.
        var atEnd = false;
        while (true)
        {
            var from = expected;
            var (page, _) = await ReadPageAsync(rows, from, cancellationToken);
            if (page.Count == 0)
                break;
            var subjects = await AuditIntegrityReads.SubjectsAsync(db, page.Where(p => p.Row is not null).Select(p => p.Id).ToList(), cancellationToken);
            var contents = await AuditRowContents.ReadAsync(db, keys, page.Select(p => p.Row).OfType<AuditLogReadModel>().ToList(), subjects, cancellationToken);

            foreach (var (id, sequence, row) in page)
            {
                if (row is null)
                {
                    // A value in it is one the application never stores (a time outside .NET's range): it was altered.
                    await FoundAsync(run, chainId, sequence, $"Entry {id:D} cannot be read: a value in it is one the application never stores.", AuditBreakKinds.AlteredRow, cancellationToken);
                    run.Entries++;
                    atEnd = sequence == long.MaxValue;
                    expected = atEnd ? sequence : sequence + 1;
                    previousKnown = false;
                    lastSequence = sequence;
                    lastHash = null;
                    unauthenticatedRun = false;
                    continue;
                }
                if (sequence > expected)
                {
                    await FoundAsync(run, chainId, expected,
                        sequence - expected == 1 ? $"Entry {expected} is missing." : $"Entries {expected} to {sequence - 1} are missing.",
                        AuditBreakKinds.MissingRows, cancellationToken, sequence - 1);
                    previousKnown = false;
                }
                else if (previousKnown && !SameOrBothNull(row.PreviousHash, previous))
                {
                    await FoundAsync(run, chainId, sequence, $"Entry {row.Id:D} does not continue from the entry before it.", AuditBreakKinds.AlteredRow, cancellationToken);
                }

                // From the first entry this epoch sealed, every entry names a key this epoch can read: the sealer MACs again
                // what it cannot check. One naming another key had its key columns changed to escape the check.
                var sealedThisEpoch = head is not null && sequence >= head.FirstSequence;
                var (unavailable, unknown, hashChecks) = await CheckRowAsync(
                    run, chainId, row, contents[row.Id], unavailableRun, unknownRun, unauthenticatedRun, sealedThisEpoch,
                    runRecords, cancellationToken);
                unavailableRun = unavailable;
                unknownRun = unknown;
                unauthenticatedRun = row.SealFlag == AuditSealFlags.Unauthenticated;
                if (head is not null && sequence == head.Sequence && !AuditCanonical.Same(row.Hash, head.Hash))
                    await FoundAsync(run, chainId, sequence, $"Entry {row.Id:D} differs from the chain's head in the accounts database.", AuditBreakKinds.AlteredRow, cancellationToken);
                if (checkpoint is not null && sequence == purgedThrough && !AuditCanonical.Same(row.Hash, purgedHash))
                    await FoundAsync(run, chainId, sequence, $"Entry {row.Id:D} differs from the retention checkpoint at the same entry.", AuditBreakKinds.AlteredRow, cancellationToken);
                foreach (var earlier in earlierHeads.Where(h => h.Sequence == sequence && !AuditCanonical.Same(row.Hash, h.Hash)))
                    await FoundAsync(run, chainId, sequence, $"Entry {row.Id:D} differs from the chain's head of epoch {earlier.Epoch}.", AuditBreakKinds.AlteredRow, cancellationToken);

                run.Entries++;
                atEnd = sequence == long.MaxValue;
                expected = atEnd ? sequence : sequence + 1;
                previous = row.Hash;
                // A row whose own hash failed is reported once, there; the next is not blamed for not following it.
                previousKnown = hashChecks;
                lastSequence = sequence;
                lastHash = row.Hash;
            }

            if (page.Count < PageSize || atEnd)
                break;
        }

        // The chain must still reach what an earlier run checked, and that entry must be the one it checked: rows deleted
        // past a head that had fallen behind, and filled again by the sealer, would otherwise leave no gap.
        if (verifiedThrough > stats.Last)
        {
            await FoundAsync(run, chainId, stats.Last + 1,
                $"The chain ends at entry {stats.Last}; it was checked through entry {verifiedThrough}.",
                AuditBreakKinds.DeletedTail, cancellationToken, verifiedThrough);
        }
        else if (verifiedThrough > 0)
        {
            var at = await rows.Where(r => r.ChainSequence == verifiedThrough).Select(r => new { r.Id, r.Hash }).FirstOrDefaultAsync(cancellationToken);
            if (at is not null && !AuditCanonical.Same(at.Hash, verifiedHash))
                await FoundAsync(run, chainId, verifiedThrough, $"Entry {at.Id:D} is not the entry an earlier run checked there.", AuditBreakKinds.AlteredRow, cancellationToken);
        }
        foreach (var earlier in earlierHeads.Where(h => h.Sequence > stats.Last))
        {
            await FoundAsync(run, chainId, stats.Last + 1,
                $"The chain ends at entry {stats.Last}; its head of epoch {earlier.Epoch} is at entry {earlier.Sequence}.",
                AuditBreakKinds.DeletedTail, cancellationToken, earlier.Sequence);
        }

        if (head is not null)
        {
            if (stats.Last < head.Sequence)
            {
                await FoundAsync(run, chainId, stats.Last + 1,
                    $"The chain ends at entry {stats.Last}; its head in the accounts database is at entry {head.Sequence}.",
                    AuditBreakKinds.DeletedTail, cancellationToken, head.Sequence);
            }
            else if (head.Sequence > 0 && head.Sequence < (full ? 1 : Math.Max(progress!.VerifiedSequence, purgedThrough) + 1))
            {
                // The head's row was checked by an earlier run: it must still be the row the head names.
                var at = await rows.Where(r => r.ChainSequence == head.Sequence).Select(r => new { r.Id, r.Hash }).FirstOrDefaultAsync(cancellationToken);
                if (at is not null && !AuditCanonical.Same(at.Hash, head.Hash))
                    await FoundAsync(run, chainId, head.Sequence, $"Entry {at.Id:D} differs from the chain's head in the accounts database.", AuditBreakKinds.AlteredRow, cancellationToken);
            }
        }

        if (lastSequence > 0)
        {
            var key = await keys.CurrentAsync(cancellationToken);
            if (progress is null)
            {
                progress = AuditChainVerification.Create(chainId, run.Epoch);
                auth.AuditChainVerifications.Add(progress);
            }
            // Progress that failed its MAC is overwritten whole: this run was in full.
            progress.Record(lastSequence, lastHash, now, full, key);
            await auth.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Checks one sealed row. Returns whether its key cannot be read (so it is in a run of such rows), whether it names a key
    /// this installation does not have (likewise), and whether its chain hash checked out, so that the next row's link to it
    /// can be checked (not when the hash failed, or its key cannot be read or is unknown).
    /// </summary>
    private async Task<(bool Unavailable, bool Unknown, bool HashChecks)> CheckRowAsync(
        Run run, string chainId, AuditLogReadModel row, AuditRowContent content, bool unavailableRun,
        bool unknownRun, bool unauthenticatedRun, bool sealedThisEpoch, IReadOnlySet<(string Kind, long Sequence)> runRecords,
        CancellationToken cancellationToken)
    {
        var sequence = row.ChainSequence!.Value;
        var unavailable = false;
        var unknown = false;

        // One report per run of rows that reached the sealer without a valid MAC, at its first entry, as the sealer reports
        // them, and at any record inside the run; each is still checked below, since it was MAC'd as found when sealed.
        if (row.SealFlag == AuditSealFlags.Unauthenticated
            && (!unauthenticatedRun || runRecords.Contains((AuditBreakKinds.UnauthenticatedInsert, sequence))))
            run.UnauthenticatedAcknowledged = await FoundAsync(run, chainId, sequence, $"Entries from {sequence} reached the sealer without a valid MAC.", AuditBreakKinds.UnauthenticatedInsert, cancellationToken)
                == AuditBreakReport.Acknowledged;

        // The rest of an acknowledged run is that one acknowledged break (counted at its start); of an open one, each row counts.
        else if (row.SealFlag == AuditSealFlags.Unauthenticated && !run.UnauthenticatedAcknowledged)
            run.Breaks++;

        if (!string.Equals(AuditChains.For(row.Category, row.JurisdictionId, row.AgencyId), chainId, StringComparison.Ordinal))
            await FoundAsync(run, chainId, sequence, $"Entry {row.Id:D} is not in the chain its own columns name.", AuditBreakKinds.AlteredRow, cancellationToken);

        // As it was written, or replaced since by the application, which says so in the never-purged chain (1.20 PR 9). When the
        // key of what says so is gone, whether it was cannot be told, as for the row itself: a row of an earlier epoch. One
        // sealed in this epoch was replaced after that, under keys this epoch reads.
        if (content.KeyUnavailable && !sealedThisEpoch)
            unavailable = true;
        else if (!content.IsAsWritten(row))
            await FoundAsync(run, chainId, sequence, $"The content of entry {row.Id:D} does not match its digest.", AuditBreakKinds.AlteredContent, cancellationToken);

        var (macState, macKey) = await keys.FindAsync(row.RowMacKeyId, cancellationToken);
        if (macState == AuditKeyState.Unavailable)
            unavailable = true;
        else if (macState == AuditKeyState.Unknown)
            unknown = true;
        else if (row.ContentDigest is null
                 || !macKey!.Verifies(AuditCanonical.Row(row, row.ContentDigest, row.RowMacKeyId!.Value), row.RowMac))
            await FoundAsync(run, chainId, sequence, $"Entry {row.Id:D} does not match its MAC.", AuditBreakKinds.AlteredRow, cancellationToken);

        var hashChecks = true;
        var (hashState, hashKey) = await keys.FindAsync(row.HashKeyId, cancellationToken);
        if (hashState == AuditKeyState.Unavailable)
        {
            // Its hash cannot be checked, so neither can it pin the next row's link: a head left behind and a lost key at
            // the same start make the sealer link past such rows to the last one it could check, which is not a break.
            unavailable = true;
            hashChecks = false;
        }
        else if (hashState == AuditKeyState.Unknown)
        {
            unknown = true;
            hashChecks = false;
        }
        else if (!hashKey!.Verifies(AuditCanonical.Chain(chainId, sequence, row.PreviousHash, row.RowMac, row.RowMacKeyId, row.SealFlag, row.HashKeyId!.Value), row.Hash))
        {
            hashChecks = false;
            await FoundAsync(run, chainId, sequence, $"Entry {row.Id:D} does not match its chain hash.", AuditBreakKinds.AlteredRow, cancellationToken);
        }

        // Sealed in this epoch, so sealed with keys this epoch can read: one that names another key cannot be from the sealer.
        if (sealedThisEpoch && (unavailable || unknown))
        {
            await FoundAsync(run, chainId, sequence,
                $"Entry {row.Id:D} names a key this epoch cannot read, though it was sealed in this epoch: its key columns were changed.",
                AuditBreakKinds.AlteredRow, cancellationToken);
            return (false, false, false);
        }

        // One report per run of rows whose key is gone, at its first entry (and at any record inside the run).
        if (unavailable && (!unavailableRun || runRecords.Contains((AuditBreakKinds.KeyUnavailable, sequence))))
            await FoundAsync(run, chainId, sequence, $"Entries from {sequence} were MAC'd with a key that cannot be read now.", AuditBreakKinds.KeyUnavailable, cancellationToken);
        // A row whose key could not be read when it was sealed is checked as any other (it was MAC'd again then); the sealer's
        // record of its run is consulted, so an open one keeps the run from passing.
        else if (row.SealFlag == AuditSealFlags.Unverified && runRecords.Contains((AuditBreakKinds.KeyUnavailable, sequence)))
            await FoundAsync(run, chainId, sequence, $"Entries from {sequence} were sealed when their key could not be read.", AuditBreakKinds.KeyUnavailable, cancellationToken);
        // Likewise for rows naming a key this installation does not have (forged, or an accounts database restored from
        // before the key was made): one break for the run, not one for every row of it.
        if (unknown && (!unknownRun || runRecords.Contains((AuditBreakKinds.AlteredRow, sequence))))
            await FoundAsync(run, chainId, sequence, $"Entries from {sequence} name an integrity key this installation does not have.", AuditBreakKinds.AlteredRow, cancellationToken);
        return (unavailable, unknown, hashChecks);
    }

    private async Task<AuditBreakReport> FoundAsync(
        Run run, string chainId, long sequence, string detail, string kind, CancellationToken cancellationToken, long? through = null)
    {
        // A break at an entry is bound to the state of the rows there, so an acknowledgement never covers them rewritten after
        // it (review round 2); read only when a break is reported.
        var fingerprint = kind is AuditBreakKinds.AlteredRow or AuditBreakKinds.AlteredContent or AuditBreakKinds.UnauthenticatedInsert
                              or AuditBreakKinds.KeyUnavailable
                          && run.Db is { } db && string.Equals(run.ChainId, chainId, StringComparison.Ordinal)
            ? await AuditIntegrityReads.FingerprintAtAsync(db, keys, chainId, sequence, cancellationToken)
            : null;
        var report = await breaks.ReportAsync(chainId, run.Epoch, sequence, kind, detail, cancellationToken, through, fingerprint);
        switch (report)
        {
            case AuditBreakReport.Acknowledged:
                run.Acknowledged++;
                break;
            case AuditBreakReport.New:
                run.Breaks++;
                run.NewBreaks++;
                break;
            default:
                run.Breaks++;
                break;
        }
        return report;
    }

    private async Task<bool> VerifiesAsync(Guid keyId, byte[] canonical, string mac, CancellationToken cancellationToken)
    {
        var (state, key) = await keys.FindAsync(keyId, cancellationToken);
        return state == AuditKeyState.Available && key!.Verifies(canonical, mac);
    }

    private static bool SameOrBothNull(string? a, string? b) => a is null ? b is null : AuditCanonical.Same(a, b);

    /// <summary>
    /// A page of a chain's rows from <paramref name="from"/>, in order: each row's id and sequence (always readable), and
    /// the row itself unless a value in it is one the application cannot read, in which case it is null, so the run goes on.
    /// </summary>
    internal static async Task<(List<(Guid Id, long Sequence, AuditLogReadModel? Row)> Page, int Unreadable)> ReadPageAsync(
        IQueryable<AuditLogReadModel> rows, long from, CancellationToken cancellationToken, int pageSize = PageSize)
    {
        var places = await rows.Where(r => r.ChainSequence >= from)
            .OrderBy(r => r.ChainSequence)
            .Take(pageSize)
            .Select(r => new { r.Id, Sequence = r.ChainSequence!.Value })
            .ToListAsync(cancellationToken);
        var ids = places.Select(p => p.Id).ToList();
        Dictionary<Guid, AuditLogReadModel> read;
        try
        {
            read = await rows.Where(r => ids.Contains(r.Id)).ToDictionaryAsync(r => r.Id, cancellationToken);
        }
        catch (Exception exception) when (AuditIntegrityReads.IsUnreadableValue(exception))
        {
            read = [];
            foreach (var id in ids)
            {
                try
                {
                    if (await rows.FirstOrDefaultAsync(r => r.Id == id, cancellationToken) is { } row)
                        read[id] = row;
                }
                catch (Exception inner) when (AuditIntegrityReads.IsUnreadableValue(inner))
                {
                    // Left out: named below with no row.
                }
            }
        }

        var page = places.Select(p => (p.Id, p.Sequence, read.GetValueOrDefault(p.Id))).ToList();
        return (page, page.Count(p => p.Item3 is null));
    }
}

/// <summary>
/// Runs the verifier daily: shortly after the host starts, then every day. Each chain it reads from where it last
/// stopped, and in full once a week.
/// </summary>
internal sealed class AuditVerificationService(AuditChainVerifier verifier, ILogger<AuditVerificationService> logger) : BackgroundService
{
    private static readonly TimeSpan FirstRun = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Every = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(FirstRun, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var result = await verifier.VerifyAsync(forceFull: false, stoppingToken);
                    logger.LogInformation(
                        "Audit verification: {Entries} entries in {Chains} chains ({Full} in full), {Breaks} breaks ({NewBreaks} new).",
                        result.Entries, result.Chains, result.FullChains, result.Breaks, result.NewBreaks);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogError(exception, "Verifying the audit trail failed; it runs again tomorrow.");
                }
                await Task.Delay(Every, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }
}
