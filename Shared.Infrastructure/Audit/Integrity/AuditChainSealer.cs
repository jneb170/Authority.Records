using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Audit.Integrity;

/// <summary>
/// Links audit rows into hash chains (roadmap 1.4 PR 5, "Sealer"), oldest first, in batches. Each row's write-time MAC is
/// checked first; a row without a valid one is still sealed, so it cannot be hidden, but flagged and reported as an
/// unauthenticated insert, and MAC'd as it was found, so it cannot change unseen from then on. Rows written before
/// integrity began are sealed as legacy the same way, until all have been. Each row then takes the next sequence of its
/// chain, the hash of the row before it, and its own hash; after the batch commits, each chain's head in the accounts
/// database moves to its last row.
/// </summary>
/// <remarks>
/// <para>
/// A chain continues from whichever is further on, its last sealed row or its head: when the newest rows were deleted
/// the head is ahead, and the next row continues from the head, so the deletion stays a gap the verifier reports. A head
/// behind the table (the process stopped between the two commits) is caught up by the next batch.
/// </para>
/// <para>
/// Each update is conditional on the row being unsealed, and a sequence is unique per chain, so a second sealer that lost a
/// race rolls its batch back and starts again from the new head. This process runs one batch at a time.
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

    private readonly SemaphoreSlim _gate = new(1, 1);

    private sealed record Seal(
        Guid Id, string ChainId, long Sequence, string? PreviousHash, string Hash, Guid HashKeyId,
        string? SealFlag, string? ContentDigest, string? RowMac, Guid? RowMacKeyId);

    /// <summary>Seals up to <see cref="BatchSize"/> rows; returns how many. A full batch means there may be more.</summary>
    public async Task<int> SealBatchAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await SealOnceAsync(cancellationToken);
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
        var rows = db.Set<AuditLogReadModel>().IgnoreQueryFilters();

        var legacyBefore = epoch.LegacyBeforeUtc;
        if (legacyBefore is { } before
            && !await rows.AnyAsync(r => r.ChainSequence == null && r.RowMac == null && r.OccurredOnUtc < before, cancellationToken))
        {
            await epochs.CloseLegacyWindowAsync(epoch.Number, cancellationToken);
            legacyBefore = null;
            var legacy = await rows.CountAsync(r => r.SealFlag == AuditSealFlags.Legacy, cancellationToken);
            await AuditIntegrityRows.WriteAsync(scopes, logger, IntegrityActions.Sealed, Writer, "Information", null, null,
                $"Sealed {legacy:N0} audit entries written before integrity began. Each is MAC'd from now on.",
                new { epoch = epoch.Number, legacyEntries = legacy }, cancellationToken);
        }

        // A row with a sequence but no chain was never sealed by this application: its chain columns were set from outside,
        // which would otherwise keep it out of every chain, unsealed and never checked. It is sealed like any other row and
        // reported. Read by the unique index on (ChainId, ChainSequence), the unsealed rows by their own.
        var orphans = await rows.AsNoTracking()
            .Where(r => r.ChainId == null && r.ChainSequence != null)
            .Take(BatchSize)
            .ToListAsync(cancellationToken);
        var unsealed = await rows.AsNoTracking()
            .Where(r => r.ChainSequence == null)
            .OrderBy(r => r.OccurredOnUtc).ThenBy(r => r.Id)
            .Take(BatchSize - orphans.Count)
            .ToListAsync(cancellationToken);
        var batch = orphans.Concat(unsealed).OrderBy(r => r.OccurredOnUtc).ThenBy(r => r.Id).ToList();
        if (batch.Count == 0)
            return 0;
        var subjects = await AuditIntegrityReads.SubjectsAsync(db, batch.Select(r => r.Id).ToList(), cancellationToken);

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

        var tails = new Dictionary<string, (long Sequence, string? Hash)>(StringComparer.Ordinal);
        var alteredHeads = new Dictionary<string, long>(StringComparer.Ordinal);
        var seals = new List<Seal>(batch.Count);
        var found = new List<(string ChainId, long Sequence, string Kind, string Detail)>();
        foreach (var row in batch)
        {
            var chainId = AuditChains.For(row.Category, row.JurisdictionId, row.AgencyId);
            if (!tails.TryGetValue(chainId, out var tail))
                tail = await TailAsync(db, auth, chainId, epoch.Number, alteredHeads, cancellationToken);

            var (flag, recomputed, digest, mac, macKeyId, problem) = await CheckAsync(
                row, subjects.GetValueOrDefault(row.Id, []), legacyBefore, key, cancellationToken);
            var sequence = tail.Sequence + 1;
            var hash = key.Mac(AuditCanonical.Chain(chainId, sequence, tail.Hash, mac, macKeyId, flag, key.Id));
            seals.Add(new Seal(row.Id, chainId, sequence, tail.Hash, hash, key.Id, flag,
                recomputed ? digest : null, recomputed ? mac : null, recomputed ? macKeyId : null));
            tails[chainId] = (sequence, hash);
            if (problem is not null)
                found.Add((chainId, sequence, AuditBreakKinds.UnauthenticatedInsert, problem));
            if (row.ChainSequence is { } preset)
                found.Add((chainId, sequence, AuditBreakKinds.AlteredRow,
                    $"Entry {row.Id:D} had sequence {preset} but no chain: its chain columns were set outside the application."));
        }

        if (!await ApplyAsync(db, seals, cancellationToken))
            return 0;

        await MoveHeadsAsync(auth, tails, alteredHeads, epoch.Number, key, cancellationToken);
        // A head that failed its MAC was replaced above, so a forged one cannot stay ahead of its chain and hide a
        // deleted tail from then on; what it was is reported here, under the sequence the verifier would report it at.
        foreach (var (chainId, sequence) in alteredHeads)
            await breaks.ReportAsync(chainId, epoch.Number, sequence, AuditBreakKinds.AlteredHead,
                "Its head in the accounts database does not match its MAC.", cancellationToken);
        foreach (var (chainId, sequence, kind, detail) in found)
            await breaks.ReportAsync(chainId, epoch.Number, sequence, kind, detail, cancellationToken);
        return batch.Count;
    }

    /// <summary>
    /// The row's flag and the MAC it is chained with: its own when it checks out (or cannot be checked for want of its
    /// key), otherwise one made now, with what was wrong.
    /// </summary>
    private async Task<(string? Flag, bool Recomputed, string? Digest, string? Mac, Guid? MacKeyId, string? Problem)> CheckAsync(
        AuditLogReadModel row, IReadOnlyList<AuditEntrySubjectReadModel> subjects, DateTime? legacyBefore,
        AuditIntegrityKey key, CancellationToken cancellationToken)
    {
        var digest = AuditCanonical.Sha256(AuditCanonical.Content(row, subjects));
        string? problem;
        if (row.RowMac is not null)
        {
            var (state, rowKey) = await keys.FindAsync(row.RowMacKeyId, cancellationToken);
            if (state == AuditKeyState.Unavailable)
                return (AuditSealFlags.Unverified, false, row.ContentDigest, row.RowMac, row.RowMacKeyId, null);
            if (state == AuditKeyState.Available
                && AuditCanonical.Same(digest, row.ContentDigest)
                && rowKey!.Verifies(AuditCanonical.Row(row, row.ContentDigest!, row.RowMacKeyId!.Value), row.RowMac))
                return (null, false, row.ContentDigest, row.RowMac, row.RowMacKeyId, null);

            problem = state == AuditKeyState.Unknown
                ? $"Entry {row.Id:D} names an integrity key this installation never had (its MAC was {row.RowMac})."
                : $"Entry {row.Id:D} does not match its write-time MAC (it was {row.RowMac}): changed, or written, outside the application before it was sealed.";
        }
        else if (legacyBefore is { } before && row.OccurredOnUtc < before)
        {
            return (AuditSealFlags.Legacy, true, digest, key.Mac(AuditCanonical.Row(row, digest, key.Id)), key.Id, null);
        }
        else
        {
            problem = $"Entry {row.Id:D} has no MAC: it was written outside the application.";
        }

        return (AuditSealFlags.Unauthenticated, true, digest, key.Mac(AuditCanonical.Row(row, digest, key.Id)), key.Id, problem);
    }

    /// <summary>
    /// Where a chain continues: its last sealed row, or its head in this epoch when that is further on. A head whose MAC
    /// fails is not trusted, and is noted in <paramref name="alteredHeads"/> (with the sequence it claims), so it is
    /// replaced and reported once the batch is written.
    /// </summary>
    private async Task<(long Sequence, string? Hash)> TailAsync(
        AppDbContext db, AuthDbContext auth, string chainId, int epoch, Dictionary<string, long> alteredHeads,
        CancellationToken cancellationToken)
    {
        var last = await db.Set<AuditLogReadModel>().IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.ChainId == chainId && r.ChainSequence != null)
            .OrderByDescending(r => r.ChainSequence)
            .Select(r => new { r.ChainSequence, r.Hash })
            .FirstOrDefaultAsync(cancellationToken);
        var head = await auth.AuditChainHeads.AsNoTracking()
            .FirstOrDefaultAsync(h => h.ChainId == chainId && h.Epoch == epoch, cancellationToken);

        if (head is not null && !await HeadVerifiesAsync(head, cancellationToken))
        {
            alteredHeads[chainId] = head.Sequence;
            head = null;
        }
        if (head is not null && head.Sequence > (last?.ChainSequence ?? 0))
            return (head.Sequence, head.Hash);
        return (last?.ChainSequence ?? 0, last?.Hash);
    }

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
        catch (Exception exception) when (IsUniqueViolation(exception))
        {
            // A sequence another sealer took for another row at the same moment (the unique index).
            logger.LogInformation("Another sealer extended a chain at the same moment; this batch starts again.");
            return false;
        }
    }

    private static bool IsUniqueViolation(Exception exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation }
                || e is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 19 })
                return true;
        }
        return false;
    }

    /// <summary>
    /// Moves each chain's head in this epoch to its last row, and replaces one that failed its MAC wherever it claimed to
    /// be. Logged, not thrown: a head left behind is caught up next batch.
    /// </summary>
    private async Task MoveHeadsAsync(
        AuthDbContext auth, Dictionary<string, (long Sequence, string? Hash)> tails, Dictionary<string, long> alteredHeads,
        int epoch, AuditIntegrityKey key, CancellationToken cancellationToken)
    {
        try
        {
            var chainIds = tails.Keys.ToList();
            var heads = await auth.AuditChainHeads.Where(h => h.Epoch == epoch && chainIds.Contains(h.ChainId))
                .ToDictionaryAsync(h => h.ChainId, StringComparer.Ordinal, cancellationToken);
            var now = time.GetUtcNow().UtcDateTime;
            foreach (var (chainId, (sequence, hash)) in tails)
            {
                if (!heads.TryGetValue(chainId, out var head))
                {
                    head = AuditChainHead.Create(chainId, epoch);
                    auth.AuditChainHeads.Add(head);
                }
                // Read again here: another sealer may have moved, and signed, the head since this batch read it.
                if (sequence >= head.Sequence
                    || (alteredHeads.ContainsKey(chainId) && !await HeadVerifiesAsync(head, cancellationToken)))
                    head.MoveTo(sequence, hash!, now, key);
            }
            await auth.SaveChangesAsync(cancellationToken);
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
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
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
