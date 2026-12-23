using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.ReadModels;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Audit.Integrity;

/// <summary>
/// Links audit rows into hash chains (roadmap 1.4 PR 5, "Sealer"), oldest first, in batches. Each row's write-time MAC is
/// checked first; a row without a valid one is still sealed, so it cannot be hidden, but flagged and reported, and MAC'd
/// as it was found with the current key, so it cannot change unseen from then on. Each row then takes the next free
/// sequence of its chain, the hash of the link before it, and its own hash; after the batch commits, each chain's head in
/// the accounts database moves to its last row.
/// </summary>
/// <remarks>
/// <para>
/// <b>Where a chain stands.</b> From its head in this epoch (or, where the epoch has none yet, the newest head of an
/// earlier epoch whose rows this database still holds), forward along the rows whose chain hash checks out with a key this
/// installation can read, each continuing from the one before: a head left behind (the process stopped between the two
/// databases' commits) is caught up that way, and a row placed by anyone else, at any sequence, is never taken for the
/// chain's end. A sequence such a row occupies is skipped, so it can stop nothing; the verifier reports it. When the newest
/// rows were deleted the head is ahead of them, and the chain continues from the head, so the deletion stays a gap.
/// </para>
/// <para>
/// <b>Rows that cannot be read.</b> A batch is chosen by id, then read; a row whose values the application cannot read (a
/// time no .NET value holds) is reported once, under a chain of its own, and passed over, so it cannot stop the sealer.
/// </para>
/// <para>
/// Each update is conditional on the row being unsealed, and a sequence is unique per chain, so a second sealer that lost a
/// race rolls its batch back and starts again. Heads carry a concurrency token, so an older writer never moves one back.
/// This process runs one batch at a time.
/// </para>
/// </remarks>
public sealed class AuditChainSealer(
    IServiceScopeFactory scopes,
    AuditKeyRing keys,
    AuditEpochService epochs,
    AuditBreakReporter breaks,
    TimeProvider time,
    ILogger<AuditChainSealer> logger)
{
    /// <summary>Rows per batch: few enough that a batch of large searches' subjects stays small in memory.</summary>
    public const int BatchSize = 200;

    public const string Writer = "AuditChainSealer";

    /// <summary>The prefix of the chain a row that cannot be read is reported under: it belongs to none it can be put in.</summary>
    public const string UnreadablePrefix = "unreadable:";

    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Rows found unreadable by this process: reported once, then passed over.</summary>
    private readonly ConcurrentDictionary<Guid, byte> _unreadable = new();

    private sealed record Seal(
        Guid Id, string ChainId, long Sequence, string? PreviousHash, string Hash, Guid HashKeyId,
        string? SealFlag, string? ContentDigest, string? RowMac, Guid? RowMacKeyId);

    /// <summary>A sealed row's link: only columns any value of which the application can read.</summary>
    private sealed record Link(long Sequence, string? PreviousHash, string? Hash, string? RowMac, Guid? RowMacKeyId, string? SealFlag, Guid? HashKeyId);

    /// <summary>Where a chain stands, and the sequences past it that rows not of the chain occupy.</summary>
    private sealed class Tail(long sequence, string? hash, SortedSet<long> occupied, long occupiedThrough)
    {
        public long Sequence { get; set; } = sequence;
        public string? Hash { get; set; } = hash;
        public SortedSet<long> Occupied { get; } = occupied;
        public long OccupiedThrough { get; set; } = occupiedThrough;
        public long? FirstInBatch { get; set; }
    }

    private long _caughtUpTicks = time.GetUtcNow().UtcDateTime.Ticks;

    /// <summary>
    /// When a batch last found less than a full batch to deal with, so nothing more was waiting (roadmap 1.4 PR 5e): rows
    /// waiting more than 15 minutes while this is older open an alert. Counted from the start of the process.
    /// </summary>
    public DateTime CaughtUpUtc => new(Interlocked.Read(ref _caughtUpTicks), DateTimeKind.Utc);

    /// <summary>Seals up to <see cref="BatchSize"/> rows; returns how many it dealt with. A full batch means there may be more.</summary>
    public async Task<int> SealBatchAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var dealt = await SealOnceAsync(cancellationToken);
            if (dealt < BatchSize)
                Interlocked.Exchange(ref _caughtUpTicks, time.GetUtcNow().UtcDateTime.Ticks);
            return dealt;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Moves every head of the current epoch that is behind its chain up to where the chain stands. Run when the sealer
    /// starts, for heads left behind by a process that stopped between the two databases' commits.
    /// </summary>
    public async Task CatchUpHeadsAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var epoch = await epochs.CurrentAsync(cancellationToken);
            if (epoch.Number == 0)
                return;
            var key = await keys.CurrentAsync(cancellationToken);
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            var lineage = await LineageStartAsync(auth, epoch.Number, cancellationToken);
            var chainIds = await auth.AuditChainHeads.Where(h => h.Epoch == epoch.Number).Select(h => h.ChainId).ToListAsync(cancellationToken);
            var tails = new Dictionary<string, Tail>(StringComparer.Ordinal);
            var alteredHeads = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var chainId in chainIds)
                tails[chainId] = await TailAsync(db, auth, chainId, epoch.Number, lineage, alteredHeads, cancellationToken);
            await MoveHeadsAsync(auth, tails, alteredHeads, epoch.Number, key, cancellationToken);
            await ReportAlteredHeadsAsync(alteredHeads, epoch.Number, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<int> SealOnceAsync(CancellationToken cancellationToken)
    {
        var key = await keys.CurrentAsync(cancellationToken);
        var epoch = await epochs.CurrentAsync(cancellationToken);
        if (epoch.Number == 0)
        {
            // Startup begins the first epoch before the host runs; a host that skipped it seals nothing until it does.
            await epochs.EnsureAsync(recordsDatabaseEmpty: false, cancellationToken);
            epoch = await epochs.CurrentAsync(cancellationToken);
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var rows = db.Set<AuditLogReadModel>().IgnoreQueryFilters().AsNoTracking();

        // Chosen by id: a row with a value the application cannot read is found when the rows are read, not here. A row
        // with a sequence but no chain was never sealed by this application (its chain columns were set from outside, which
        // would keep it out of every chain): it is sealed like any other row and reported. The unsealed rows by their own
        // index, the others by the unique index on (ChainId, ChainSequence).
        var skip = _unreadable.Keys.ToList();
        var orphanIds = await rows
            .Where(r => r.ChainId == null && r.ChainSequence != null && !skip.Contains(r.Id))
            .OrderBy(r => r.Id)
            .Select(r => r.Id)
            .Take(BatchSize)
            .ToListAsync(cancellationToken);
        var unsealedIds = await rows
            .Where(r => r.ChainSequence == null && !skip.Contains(r.Id))
            .OrderBy(r => r.OccurredOnUtc).ThenBy(r => r.Id)
            .Select(r => r.Id)
            .Take(BatchSize - orphanIds.Count)
            .ToListAsync(cancellationToken);
        var ids = orphanIds.Concat(unsealedIds).ToList();
        if (ids.Count == 0)
            return 0;

        var (batch, unreadable) = await AuditIntegrityReads.ReadRowsAsync(db, ids, cancellationToken);
        foreach (var id in unreadable)
        {
            _unreadable.TryAdd(id, 0);
            await breaks.ReportAsync(UnreadablePrefix + id.ToString("D"), epoch.Number, 0, AuditBreakKinds.AlteredRow,
                $"Entry {id:D} cannot be read: a value in it is one the application never stores. It is left unsealed.",
                cancellationToken);
        }
        if (batch.Count == 0)
            return ids.Count;
        batch = batch.OrderBy(r => r.OccurredOnUtc).ThenBy(r => r.Id).ToList();
        var subjects = await AuditIntegrityReads.SubjectsAsync(db, batch.Select(r => r.Id).ToList(), cancellationToken);
        var contents = await AuditRowContents.ReadAsync(db, keys, batch, subjects, cancellationToken);

        // A key another process made since this one last read the ring must not be taken for a forgery, which the seal
        // below would make permanent: one fresh read of the ring per batch that names a key this process has not seen.
        foreach (var keyId in batch.Where(r => r.RowMac is not null).Select(r => r.RowMacKeyId).Distinct())
        {
            if ((await keys.FindAsync(keyId, cancellationToken)).State == AuditKeyState.Unknown)
            {
                await keys.FindAsync(keyId, refreshNow: true, cancellationToken);
                break;
            }
        }

        var lineage = await LineageStartAsync(auth, epoch.Number, cancellationToken);
        var tails = new Dictionary<string, Tail>(StringComparer.Ordinal);
        var alteredHeads = new Dictionary<string, long>(StringComparer.Ordinal);
        var seals = new List<Seal>(batch.Count);
        var found = new List<(string ChainId, long Sequence, string Kind, string Detail)>();
        foreach (var row in batch)
        {
            var chainId = AuditChains.For(row.Category, row.JurisdictionId, row.AgencyId);
            if (!tails.TryGetValue(chainId, out var tail))
            {
                tail = await TailAsync(db, auth, chainId, epoch.Number, lineage, alteredHeads, cancellationToken);
                tails[chainId] = tail;
            }

            var check = await CheckAsync(row, contents[row.Id], key, cancellationToken);
            var sequence = await NextFreeAsync(db, chainId, tail, cancellationToken);
            var hash = key.Mac(AuditCanonical.Chain(chainId, sequence, tail.Hash, check.Mac, check.MacKeyId, check.Flag, key.Id));
            seals.Add(new Seal(row.Id, chainId, sequence, tail.Hash, hash, key.Id, check.Flag,
                check.Recomputed ? check.Digest : null, check.Recomputed ? check.Mac : null, check.Recomputed ? check.MacKeyId : null));
            tail.FirstInBatch ??= sequence;
            tail.Sequence = sequence;
            tail.Hash = hash;
            if (check.ProblemKind is { } kind)
                found.Add((chainId, sequence, kind, check.Problem!));
            if (row.ChainSequence is { } preset)
                found.Add((chainId, sequence, AuditBreakKinds.AlteredRow,
                    $"Entry {row.Id:D} had sequence {preset} but no chain: its chain columns were set outside the application."));
        }

        if (!await ApplyAsync(db, seals, cancellationToken))
            return 0;

        await MoveHeadsAsync(auth, tails, alteredHeads, epoch.Number, key, cancellationToken);
        await ReportAlteredHeadsAsync(alteredHeads, epoch.Number, cancellationToken);
        // One break per run of rows flagged alike, at its first entry, however many rows it covers: a day of rows written by
        // an image from before integrity, or a thousand rows inserted at once, is one report, not a thousand. A run is the
        // rows of one chain with one flag at consecutive entries, as the verifier and retention read it (PR 5e); one that goes
        // on from the entry before this batch, whose run's break is still open, is part of that break, so a run spanning
        // batches is one break and one alert (review round 1). Rows added after that break was acknowledged are a break of
        // their own: an acknowledgement covers the run as it was (review round 3). Rows given a sequence from outside are one
        // break per batch.
        foreach (var group in found.GroupBy(f => (f.ChainId, f.Kind)))
        {
            var flag = group.Key.Kind switch
            {
                AuditBreakKinds.UnauthenticatedInsert => AuditSealFlags.Unauthenticated,
                AuditBreakKinds.KeyUnavailable => AuditSealFlags.Unverified,
                _ => null,
            };
            foreach (var runOf in flag is null ? [group.ToList()] : Runs(group.ToList()))
            {
                var first = runOf[0];
                if (flag is not null && await ContinuesOpenRunAsync(db, auth, first.ChainId, epoch.Number, first.Kind, flag, first.Sequence, cancellationToken))
                    continue;
                var count = runOf.Count;
                var detail = count == 1
                    ? first.Detail
                    : $"{count} entries, from {first.Sequence} to {runOf[^1].Sequence}. The first: {first.Detail}";
                await breaks.ReportAsync(first.ChainId, epoch.Number, first.Sequence, first.Kind, detail, cancellationToken,
                    fingerprint: await AuditIntegrityReads.FingerprintAtAsync(db, keys, first.ChainId, first.Sequence, cancellationToken));
            }
        }
        return ids.Count;

        static IEnumerable<List<(string ChainId, long Sequence, string Kind, string Detail)>> Runs(
            List<(string ChainId, long Sequence, string Kind, string Detail)> rows)
        {
            var current = new List<(string ChainId, long Sequence, string Kind, string Detail)>();
            foreach (var row in rows.OrderBy(r => r.Sequence))
            {
                if (current.Count > 0 && row.Sequence != current[^1].Sequence + 1)
                {
                    yield return current;
                    current = [];
                }
                current.Add(row);
            }
            if (current.Count > 0)
                yield return current;
        }
    }

    /// <summary>
    /// Whether the rows from <paramref name="from"/> go on from a run of rows flagged <paramref name="flag"/> whose break is
    /// recorded inside it and still open: the nearest record of <paramref name="kind"/> before them, genuine and not
    /// acknowledged, with every entry from it up to them flagged alike.
    /// </summary>
    private async Task<bool> ContinuesOpenRunAsync(
        AppDbContext db, AuthDbContext auth, string chainId, int epoch, string kind, string flag, long from, CancellationToken cancellationToken)
    {
        var rows = db.Set<AuditLogReadModel>().IgnoreQueryFilters().AsNoTracking().Where(r => r.ChainId == chainId);
        if (from < 2 || await rows.Where(r => r.ChainSequence == from - 1).Select(r => r.SealFlag).FirstOrDefaultAsync(cancellationToken) != flag)
            return false;
        var record = await auth.AuditChainBreaks.AsNoTracking()
            .Where(b => b.ChainId == chainId && b.Epoch == epoch && b.Kind == kind && b.Sequence < from)
            .OrderByDescending(b => b.Sequence)
            .FirstOrDefaultAsync(cancellationToken);
        if (record is null || record.AcknowledgedUtc is not null || !await AuditBreakReporter.ChecksOutAsync(keys, record, cancellationToken))
            return false;
        var start = record.Sequence;
        var flagged = await rows.LongCountAsync(r => r.ChainSequence >= start && r.ChainSequence < from && r.SealFlag == flag, cancellationToken);
        return flagged == from - start;
    }

    /// <summary>
    /// A head that failed its MAC was replaced, so a forged one cannot stay ahead of its chain and hide a deleted tail from
    /// then on; what it was is reported here, under the sequence the verifier would report it at.
    /// </summary>
    private async Task ReportAlteredHeadsAsync(Dictionary<string, long> alteredHeads, int epoch, CancellationToken cancellationToken)
    {
        foreach (var (chainId, sequence) in alteredHeads)
            await breaks.ReportAsync(chainId, epoch, sequence, AuditBreakKinds.AlteredHead,
                "Its head in the accounts database does not match its MAC.", cancellationToken);
    }

    private sealed record Check(string? Flag, bool Recomputed, string? Digest, string? Mac, Guid? MacKeyId, string? ProblemKind, string? Problem);

    /// <summary>
    /// The row's flag and the MAC it is chained with: its own when it checks out, otherwise one made now with the current
    /// key, with what was wrong. A row MAC'd with a key that cannot be read now could not be checked: it is MAC'd again,
    /// flagged <see cref="AuditSealFlags.Unverified"/> and reported, so that every row sealed in an epoch names a key the
    /// epoch can read.
    /// </summary>
    private async Task<Check> CheckAsync(
        AuditLogReadModel row, AuditRowContent content, AuditIntegrityKey key, CancellationToken cancellationToken)
    {
        // What a row is MAC'd with again is its content as it stands; what it is checked by is what it was written with, which a
        // row emptied by the application before it was sealed still names (1.20 PR 9).
        var digest = content.Current;
        var remac = key.Mac(AuditCanonical.Row(row, digest, key.Id));
        if (row.RowMac is null)
            return new Check(AuditSealFlags.Unauthenticated, true, digest, remac, key.Id, AuditBreakKinds.UnauthenticatedInsert,
                $"Entry {row.Id:D} has no MAC: it was written outside the application.");

        var (state, rowKey) = await keys.FindAsync(row.RowMacKeyId, cancellationToken);
        if (state == AuditKeyState.Unavailable)
            return new Check(AuditSealFlags.Unverified, true, digest, remac, key.Id, AuditBreakKinds.KeyUnavailable,
                $"Entry {row.Id:D} was MAC'd with key {row.RowMacKeyId:D}, which cannot be read now, so it could not be checked (its MAC was {row.RowMac}).");
        if (state == AuditKeyState.Available
            && content.IsAsWritten(row)
            && rowKey!.Verifies(AuditCanonical.Row(row, row.ContentDigest!, row.RowMacKeyId!.Value), row.RowMac))
            // MAC'd when it was written, or at startup when it was there before integrity began (Legacy).
            return new Check(row.SealFlag == AuditSealFlags.Legacy ? AuditSealFlags.Legacy : null, false,
                row.ContentDigest, row.RowMac, row.RowMacKeyId, null, null);

        return new Check(AuditSealFlags.Unauthenticated, true, digest, remac, key.Id, AuditBreakKinds.UnauthenticatedInsert,
            state == AuditKeyState.Unknown
                ? $"Entry {row.Id:D} names an integrity key this installation never had (its MAC was {row.RowMac})."
                : $"Entry {row.Id:D} does not match its write-time MAC (it was {row.RowMac}): changed, or written, outside the application before it was sealed.");
    }

    /// <summary>The first epoch whose records database the current one still uses: after the last that began on an empty one.</summary>
    internal static async Task<int> LineageStartAsync(AuthDbContext auth, int epoch, CancellationToken cancellationToken) =>
        await auth.AuditEpochs.AsNoTracking()
            .Where(e => e.Number <= epoch && e.Reason == AuditEpochReasons.RecordsDatabaseEmpty)
            .MaxAsync(e => (int?)e.Number, cancellationToken) ?? 1;

    /// <summary>
    /// Where a chain stands (see the remarks): from its head, or an earlier head of the same records database, forward
    /// along the links whose hash checks out. A head whose MAC fails is not trusted, and is noted in
    /// <paramref name="alteredHeads"/> (with the sequence it claims), so it is replaced and reported once the batch is written.
    /// </summary>
    private async Task<Tail> TailAsync(
        AppDbContext db, AuthDbContext auth, string chainId, int epoch, int lineageStart, Dictionary<string, long> alteredHeads,
        CancellationToken cancellationToken)
    {
        var head = await auth.AuditChainHeads.AsNoTracking()
            .FirstOrDefaultAsync(h => h.ChainId == chainId && h.Epoch == epoch, cancellationToken);
        if (head is not null && !await HeadVerifiesAsync(head, cancellationToken))
        {
            alteredHeads[chainId] = head.Sequence;
            head = null;
        }
        var trustedHead = head is not null;

        // No head in this epoch yet: the chain goes on from where an earlier epoch over the same records database left it
        // (a new key's epoch). That head may not verify now (its key is gone), but nobody without the accounts database
        // can have changed it.
        head ??= await auth.AuditChainHeads.AsNoTracking()
            .Where(h => h.ChainId == chainId && h.Epoch < epoch && h.Epoch >= lineageStart)
            .OrderByDescending(h => h.Epoch)
            .FirstOrDefaultAsync(cancellationToken);

        var sequence = head?.Sequence ?? 0;
        var hash = head?.Hash;
        // Never below where retention removed the chain's start (PR 5d): with no head to trust, the walk below would
        // otherwise start at 1, find nothing there, and give the next row a place a removed one held. A head of this epoch
        // that checks out is never behind a checkpoint (retention removes nothing past it, and a head never moves back), so
        // the checkpoints are read only without one. The verifier reports a checkpoint it cannot trust.
        if (!trustedHead
            && await AuditCheckpoints.TrustedAsync(auth, keys, chainId, epoch, lineageStart, untrusted: null, cancellationToken) is { } checkpoint
            && checkpoint.PurgedThroughSequence > sequence)
        {
            sequence = checkpoint.PurgedThroughSequence;
            hash = checkpoint.HashAtSequence;
        }
        var links = db.Set<AuditLogReadModel>().IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.ChainId == chainId && r.ChainSequence != null);
        while (true)
        {
            var from = sequence;
            var page = await links.Where(r => r.ChainSequence > from)
                .OrderBy(r => r.ChainSequence)
                .Take(BatchSize)
                .Select(r => new Link(r.ChainSequence!.Value, r.PreviousHash, r.Hash, r.RowMac, r.RowMacKeyId, r.SealFlag, r.HashKeyId))
                .ToListAsync(cancellationToken);
            var walked = 0;
            foreach (var link in page)
            {
                if (link.Sequence != sequence + 1 || !SameOrBothNull(link.PreviousHash, hash) || !await LinkVerifiesAsync(chainId, link, cancellationToken))
                    break;
                sequence = link.Sequence;
                hash = link.Hash;
                walked++;
            }
            if (walked < BatchSize || walked < page.Count)
                break;
        }

        var tail = new Tail(sequence, hash, [], sequence);
        await FetchOccupiedAsync(db, chainId, tail, cancellationToken);
        return tail;
    }

    /// <summary>The next sequence of the chain that no row occupies.</summary>
    private async Task<long> NextFreeAsync(AppDbContext db, string chainId, Tail tail, CancellationToken cancellationToken)
    {
        var next = tail.Sequence + 1;
        while (true)
        {
            if (next > tail.OccupiedThrough)
                await FetchOccupiedAsync(db, chainId, tail, cancellationToken);
            if (!tail.Occupied.Contains(next))
                return next;
            next++;
        }
    }

    /// <summary>The occupied sequences in the next window past what is known, so a run of rows placed there is stepped over.</summary>
    private static async Task FetchOccupiedAsync(AppDbContext db, string chainId, Tail tail, CancellationToken cancellationToken)
    {
        var from = Math.Max(tail.Sequence, tail.OccupiedThrough);
        var to = from + 2 * BatchSize;
        var occupied = await db.Set<AuditLogReadModel>().IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.ChainId == chainId && r.ChainSequence > from && r.ChainSequence <= to)
            .Select(r => r.ChainSequence!.Value)
            .ToListAsync(cancellationToken);
        tail.Occupied.UnionWith(occupied);
        tail.OccupiedThrough = to;
    }

    private async Task<bool> LinkVerifiesAsync(string chainId, Link link, CancellationToken cancellationToken)
    {
        var (state, key) = await keys.FindAsync(link.HashKeyId, cancellationToken);
        return state == AuditKeyState.Available
            && key!.Verifies(AuditCanonical.Chain(chainId, link.Sequence, link.PreviousHash, link.RowMac, link.RowMacKeyId, link.SealFlag, link.HashKeyId!.Value), link.Hash);
    }

    private static bool SameOrBothNull(string? a, string? b) => a is null ? b is null : AuditCanonical.Same(a, b);

    private async Task<bool> HeadVerifiesAsync(AuditChainHead head, CancellationToken cancellationToken)
    {
        var (state, key) = await keys.FindAsync(head.KeyId, cancellationToken);
        return state == AuditKeyState.Available && key!.Verifies(head.Canonical(head.KeyId), head.Mac);
    }

    /// <summary>Writes the batch in one transaction; false, with nothing written, when another sealer got there first.</summary>
    private async Task<bool> ApplyAsync(AppDbContext db, List<Seal> seals, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            foreach (var seal in seals)
            {
                var rows = db.Set<AuditLogReadModel>().IgnoreQueryFilters()
                    .Where(r => r.Id == seal.Id && (r.ChainSequence == null || r.ChainId == null));
                var updated = seal.RowMac is null
                    ? await rows.ExecuteUpdateAsync(set => set
                        .SetProperty(r => r.ChainId, seal.ChainId)
                        .SetProperty(r => r.ChainSequence, seal.Sequence)
                        .SetProperty(r => r.PreviousHash, seal.PreviousHash)
                        .SetProperty(r => r.Hash, seal.Hash)
                        .SetProperty(r => r.HashKeyId, seal.HashKeyId)
                        .SetProperty(r => r.SealFlag, seal.SealFlag), cancellationToken)
                    : await rows.ExecuteUpdateAsync(set => set
                        .SetProperty(r => r.ChainId, seal.ChainId)
                        .SetProperty(r => r.ChainSequence, seal.Sequence)
                        .SetProperty(r => r.PreviousHash, seal.PreviousHash)
                        .SetProperty(r => r.Hash, seal.Hash)
                        .SetProperty(r => r.HashKeyId, seal.HashKeyId)
                        .SetProperty(r => r.SealFlag, seal.SealFlag)
                        .SetProperty(r => r.ContentDigest, seal.ContentDigest)
                        .SetProperty(r => r.RowMac, seal.RowMac)
                        .SetProperty(r => r.RowMacKeyId, seal.RowMacKeyId), cancellationToken);
                if (updated == 0)
                {
                    logger.LogInformation("Another sealer sealed audit entry {Id} first; this batch starts again.", seal.Id);
                    return false;
                }
            }

            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        catch (Exception exception) when (AuditIntegrityReads.IsUniqueViolation(exception))
        {
            // A sequence another sealer took for another row at the same moment (the unique index).
            logger.LogInformation("Another sealer extended a chain at the same moment; this batch starts again.");
            return false;
        }
    }

    /// <summary>
    /// Moves each chain's head in this epoch to where its chain now stands, and replaces one that failed its MAC wherever it
    /// claimed to be. A head new in this epoch records the first sequence sealed in it. Logged, not thrown: a head left
    /// behind is caught up by the next batch of its chain, or when the sealer next starts.
    /// </summary>
    private async Task MoveHeadsAsync(
        AuthDbContext auth, Dictionary<string, Tail> tails, Dictionary<string, long> alteredHeads,
        int epoch, AuditIntegrityKey key, CancellationToken cancellationToken)
    {
        try
        {
            var chainIds = tails.Keys.ToList();
            var heads = await auth.AuditChainHeads.Where(h => h.Epoch == epoch && chainIds.Contains(h.ChainId))
                .ToDictionaryAsync(h => h.ChainId, StringComparer.Ordinal, cancellationToken);
            var now = time.GetUtcNow().UtcDateTime;
            foreach (var (chainId, tail) in tails)
            {
                if (tail.Hash is null)
                    continue;
                if (!heads.TryGetValue(chainId, out var head))
                {
                    head = AuditChainHead.Create(chainId, epoch, tail.FirstInBatch ?? tail.Sequence);
                    auth.AuditChainHeads.Add(head);
                }
                // Read again here: another sealer may have moved, and signed, the head since this batch read it.
                if (tail.Sequence > head.Sequence
                    || (alteredHeads.ContainsKey(chainId) && !await HeadVerifiesAsync(head, cancellationToken)))
                    head.MoveTo(tail.Sequence, tail.Hash, now, key);
            }
            await auth.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            logger.LogInformation("Another sealer moved an audit chain head at the same moment; the next batch moves it on.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "The audit chain heads could not be moved; the next batch moves them.");
        }
    }
}

/// <summary>Runs the sealer: whenever rows are saved, and every few seconds, until it has caught up.</summary>
internal sealed class AuditChainSealerService(AuditChainSealer sealer, AuditSealSignal signal, ILogger<AuditChainSealerService> logger)
    : BackgroundService
{
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan AfterFailure = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var caughtUp = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!caughtUp)
                {
                    // Heads a stopped process left behind its chains, before anything is sealed after them.
                    await sealer.CatchUpHeadsAsync(stoppingToken);
                    caughtUp = true;
                }
                while (await sealer.SealBatchAsync(stoppingToken) == AuditChainSealer.BatchSize)
                {
                }
                await signal.WaitAsync(Idle, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Sealing the audit trail failed; trying again shortly.");
                try
                {
                    await Task.Delay(AfterFailure, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }
}
