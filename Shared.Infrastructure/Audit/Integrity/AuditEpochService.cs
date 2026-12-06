using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Audit.Integrity;

/// <summary>The current epoch as the sealer and the verifier read it.</summary>
/// <param name="Number">The latest epoch's number; 0 when there is none yet.</param>
/// <param name="MacValid">Whether its MAC checks out. One that does not is reported.</param>
public sealed record AuditEpochState(int Number, bool MacValid);

/// <summary>
/// The epochs of the chain heads (roadmap 1.4 PR 5, "Epochs"). The demo's nightly reset starts on an empty records
/// database and keeps the accounts one, and a restore can do the same: on a start where the records database holds no row
/// at all once migrated, and the current epoch has heads, the heads move to a new epoch, so the new chains are not
/// reported as the old ones deleted. Whether the database holds anything is read at every start, not remembered from the
/// start that created it, so a start that stopped between migrating a new database and this step does not leave the next
/// one comparing it with the old heads. A whole deleted database cannot be hidden this way, because every record in it is
/// gone too; rows deleted out of a database that still holds anything are a break, not a new epoch. A new epoch also
/// begins when the current key could not be read and a new one was made, and the first when integrity began.
/// </summary>
public sealed class AuditEpochService(
    IServiceScopeFactory scopes, AuditKeyRing keys, AuditBreakReporter breaks, TimeProvider time, ILogger<AuditEpochService> logger)
{
    public const string Writer = "AuditIntegrityStartup";

    /// <summary>
    /// How old a stored integrity key must be to show that integrity began before this start: older than a start that
    /// made its first key and stopped before it began the first epoch.
    /// </summary>
    internal static readonly TimeSpan InterruptedFirstStart = TimeSpan.FromMinutes(10);

    /// <summary>The latest epoch. The newest row is current even when its MAC fails, which is reported, so a forged or
    /// damaged epoch cannot make the heads before it disappear.</summary>
    public async Task<AuditEpochState> CurrentAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var latest = await auth.AuditEpochs.AsNoTracking().OrderByDescending(e => e.Number).FirstOrDefaultAsync(cancellationToken);
        if (latest is null)
            return new AuditEpochState(0, false);

        return new AuditEpochState(latest.Number, await VerifiesAsync(latest, cancellationToken));
    }

    /// <summary>
    /// Starts the first epoch, or a new one when the records database is empty (<paramref name="recordsDatabaseEmpty"/>:
    /// no row in any table once migrated) and the current epoch has heads, or when the key ring replaced a key it could
    /// not read; and writes its <see cref="IntegrityActions.EpochStarted"/> row. Called once at startup, after both
    /// databases are migrated and before anything else writes.
    /// </summary>
    public async Task<AuditEpoch?> EnsureAsync(bool recordsDatabaseEmpty, CancellationToken cancellationToken)
    {
        var key = await keys.EnsureLoadedAsync(cancellationToken);
        await FinishLegacyWindowAsync(key, cancellationToken);
        var now = time.GetUtcNow().UtcDateTime;

        AuditEpoch? previous;
        AuditEpoch started;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            previous = await auth.AuditEpochs.AsNoTracking().OrderByDescending(e => e.Number).FirstOrDefaultAsync(cancellationToken);

            // An empty records database under an epoch that sealed nothing yet loses nothing: no new epoch for it.
            var emptied = recordsDatabaseEmpty && previous is not null
                && await auth.AuditChainHeads.AnyAsync(h => h.Epoch == previous.Number, cancellationToken);
            var app = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            // No epoch, yet integrity had begun here: heads, progress or breaks in this database, rows already MAC'd or
            // sealed in the records database, or a key older than an interrupted first start. The epochs were removed.
            // Never a legacy window then (the rows a legacy window would seal could be anyone's), and the epoch the
            // remaining heads belong to is begun again, so they are still compared.
            int? removedEpoch = null;
            if (previous is null)
            {
                var recorded = new[]
                {
                    await auth.AuditChainHeads.MaxAsync(h => (int?)h.Epoch, cancellationToken),
                    await auth.AuditChainVerifications.MaxAsync(v => (int?)v.Epoch, cancellationToken),
                    await auth.AuditChainBreaks.MaxAsync(b => (int?)b.Epoch, cancellationToken),
                }.Max();
                var keysBefore = now - InterruptedFirstStart;
                var began = recorded is not null
                    || await app.Set<AuditLogReadModel>().AnyAsync(r => r.RowMac != null || r.ChainSequence != null || r.ChainId != null, cancellationToken)
                    || await auth.AuditKeys.AnyAsync(k => k.Purpose == AuditKeyPurposes.Integrity && k.CreatedUtc < keysBefore, cancellationToken);
                if (began)
                    removedEpoch = recorded ?? 1;
            }

            // The key the current epoch was MAC'd with cannot be read now: replaced by this start, or by one that stopped
            // before it began the epoch (read from the database, not remembered, so that start is not forgotten).
            var epochKeyLost = previous is not null
                && (keys.ReplacedUnavailableKey || (await keys.FindAsync(previous.KeyId, cancellationToken)).State == AuditKeyState.Unavailable);
            string? reason = removedEpoch is not null ? AuditEpochReasons.EpochsMissing
                : previous is null ? AuditEpochReasons.IntegrityStarted
                : emptied ? AuditEpochReasons.RecordsDatabaseEmpty
                : epochKeyLost ? AuditEpochReasons.KeyUnavailable
                : null;
            if (reason is null)
                return null;

            // Rows saved before integrity began have no MAC: they are MAC'd as legacy entries below, before the host serves
            // anything, and the window closes there. Only on a true first start: a first epoch over an empty records
            // database has none, and one begun again after the epochs were removed opens no window at all.
            DateTime? legacyBefore = null;
            if (reason == AuditEpochReasons.IntegrityStarted && !recordsDatabaseEmpty
                && await app.Set<AuditLogReadModel>().AnyAsync(r => r.RowMac == null && r.ChainSequence == null, cancellationToken))
                legacyBefore = now;

            started = AuditEpoch.Start(removedEpoch ?? (previous?.Number ?? 0) + 1, now, reason, legacyBefore, key);
            auth.AuditEpochs.Add(started);
            await auth.SaveChangesAsync(cancellationToken);
        }

        var legacy = 0;
        if (started.LegacyWindowOpen)
        {
            legacy = await MacLegacyAsync(key, cancellationToken);
            await using var scope = scopes.CreateAsyncScope();
            var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            var epoch = await auth.AuditEpochs.SingleAsync(e => e.Number == started.Number, cancellationToken);
            epoch.CloseLegacyWindow(time.GetUtcNow().UtcDateTime, key);
            await auth.SaveChangesAsync(cancellationToken);
        }

        logger.LogWarning("Audit integrity epoch {Epoch} started: {Reason}.", started.Number, started.Reason);
        if (started.Reason == AuditEpochReasons.EpochsMissing)
        {
            await breaks.ReportAsync(AuditChainVerifier.EpochsChain, started.Number, started.Number,
                AuditBreakKinds.AlteredHead,
                $"The audit epochs were missing from the accounts database while integrity records remained; epoch {started.Number} was begun again with no legacy window.",
                cancellationToken);
        }

        // A new installation's first epoch moved nothing; every other start of an epoch is written in the records
        // database too, in the system's chain, so the trail itself says when and why its heads moved.
        if (previous is not null || !recordsDatabaseEmpty)
        {
            await AuditIntegrityRows.WriteAsync(scopes, logger, IntegrityActions.EpochStarted, Writer, "Warning", null, null,
                started.Reason switch
                {
                    AuditEpochReasons.RecordsDatabaseEmpty =>
                        $"Audit integrity epoch {started.Number} began: the records database was empty (created afresh). The chain heads of epoch {previous?.Number} are kept.",
                    AuditEpochReasons.EpochsMissing =>
                        $"Audit integrity epoch {started.Number} was begun again: the epochs were missing from the accounts database while integrity records remained.",
                    AuditEpochReasons.KeyUnavailable =>
                        $"Audit integrity epoch {started.Number} began: the integrity key could not be read, so a new one was made. Entries sealed with the old key can no longer be verified.",
                    _ => started.LegacyBeforeUtc is null
                        ? $"Audit integrity began (epoch {started.Number})."
                        : $"Audit integrity began (epoch {started.Number}). The {legacy:N0} entries written before it had no MAC of their own; each was MAC'd now as a legacy entry.",
                },
                new { epoch = started.Number, reason = started.Reason, previousEpoch = previous?.Number, legacyEntries = legacy },
                cancellationToken);
        }

        return started;
    }

    /// <summary>
    /// Finishes a first start that stopped while it MAC'd the legacy rows (the process died, or the database went away):
    /// its epoch was saved with the window open, and no later start has a reason for a new epoch, so without this the rest
    /// of those rows would be sealed as unauthenticated inserts. Only when the epoch's MAC checks out: the window cannot be
    /// opened from the records database, nor reopened once closed, since closing it is part of what the MAC covers. Until
    /// it closes the host serves nothing, so the rows it MACs are those that were there when integrity began, as on a start
    /// that did not stop, with the same limit (one inserted directly in that time would be taken for one of them).
    /// </summary>
    private async Task FinishLegacyWindowAsync(AuditIntegrityKey key, CancellationToken cancellationToken)
    {
        AuditEpoch open;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            var latest = await auth.AuditEpochs.AsNoTracking().OrderByDescending(e => e.Number).FirstOrDefaultAsync(cancellationToken);
            if (latest is not { LegacyWindowOpen: true } || !await VerifiesAsync(latest, cancellationToken))
                return;
            open = latest;
        }

        var legacy = await MacLegacyAsync(key, cancellationToken);
        await using (var scope = scopes.CreateAsyncScope())
        {
            var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            var epoch = await auth.AuditEpochs.SingleAsync(e => e.Number == open.Number, cancellationToken);
            epoch.CloseLegacyWindow(time.GetUtcNow().UtcDateTime, key);
            await auth.SaveChangesAsync(cancellationToken);
        }

        logger.LogWarning(
            "Audit integrity epoch {Epoch}: a start before this one stopped while it MAC'd the entries written before integrity; this one finished it.",
            open.Number);
        await AuditIntegrityRows.WriteAsync(scopes, logger, IntegrityActions.EpochStarted, Writer, "Warning", null, null,
            $"Audit integrity began (epoch {open.Number}). A start before this one stopped while it MAC'd the entries written before integrity; this start MAC'd the {legacy:N0} left as legacy entries.",
            new { epoch = open.Number, reason = open.Reason, legacyEntries = legacy, finishedInterruptedStart = true },
            cancellationToken);
    }

    /// <summary>
    /// MACs, as legacy entries, the rows already in the records database when integrity begins, in batches, before the host
    /// serves anything: from then on a row with no MAC is an unauthenticated insert, however old it claims to be. A row a
    /// value of which cannot be read is left as it is; the sealer reports it.
    /// </summary>
    private async Task<int> MacLegacyAsync(AuditIntegrityKey key, CancellationToken cancellationToken)
    {
        var done = 0;
        var unreadable = new List<Guid>();
        while (true)
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var rows = db.Set<AuditLogReadModel>().IgnoreQueryFilters();
            var ids = await rows.AsNoTracking()
                .Where(r => r.RowMac == null && r.ChainSequence == null && !unreadable.Contains(r.Id))
                .OrderBy(r => r.Id)
                .Select(r => r.Id)
                .Take(LegacyBatch)
                .ToListAsync(cancellationToken);
            if (ids.Count == 0)
                break;

            var (batch, cannotRead) = await AuditIntegrityReads.ReadRowsAsync(db, ids, cancellationToken);
            unreadable.AddRange(cannotRead);
            var subjects = await AuditIntegrityReads.SubjectsAsync(db, batch.Select(r => r.Id).ToList(), cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            foreach (var row in batch)
            {
                var digest = AuditCanonical.Sha256(AuditCanonical.Content(row, subjects.GetValueOrDefault(row.Id, [])));
                var mac = key.Mac(AuditCanonical.Row(row, digest, key.Id));
                done += await rows.Where(r => r.Id == row.Id && r.RowMac == null).ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.ContentDigest, digest)
                    .SetProperty(r => r.RowMac, mac)
                    .SetProperty(r => r.RowMacKeyId, key.Id)
                    .SetProperty(r => r.SealFlag, AuditSealFlags.Legacy), cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
        }

        logger.LogInformation("MAC'd {Count} audit entries written before integrity began, as legacy entries.", done);
        return done;
    }

    private const int LegacyBatch = 500;

    private async Task<bool> VerifiesAsync(AuditEpoch epoch, CancellationToken cancellationToken)
    {
        var (state, key) = await keys.FindAsync(epoch.KeyId, cancellationToken);
        return state == AuditKeyState.Available && key!.Verifies(epoch.Canonical(epoch.KeyId), epoch.Mac);
    }
}

/// <summary>
/// Startup's step for audit integrity: the integrity key and the epoch, then the identifier and user-name keys (PR 5b),
/// before anything else writes.
/// </summary>
public static class AuditIntegrityStartup
{
    /// <param name="recordsDatabaseEmpty">Whether the records database holds no row in any table, once migrated.</param>
    public static async Task RunAsync(IServiceProvider services, bool recordsDatabaseEmpty, CancellationToken cancellationToken = default)
    {
        await services.GetRequiredService<AuditEpochService>().EnsureAsync(recordsDatabaseEmpty, cancellationToken);
        await services.GetRequiredService<AuditIdentifierTokenizer>().EnsureLoadedAsync(cancellationToken);
    }
}
