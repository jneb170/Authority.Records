using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Audit.Integrity;

/// <summary>The current epoch as the sealer and the verifier read it.</summary>
/// <param name="Number">The latest epoch's number; 0 when there is none yet.</param>
/// <param name="MacValid">Whether its MAC checks out. One that does not is reported, and opens no legacy window.</param>
/// <param name="LegacyBeforeUtc">While the legacy window is open (and the epoch's MAC checks out), the moment before
/// which a row with no MAC is legacy; null otherwise.</param>
public sealed record AuditEpochState(int Number, bool MacValid, DateTime? LegacyBeforeUtc);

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
            return new AuditEpochState(0, false, null);

        var valid = await VerifiesAsync(latest, cancellationToken);
        return new AuditEpochState(latest.Number, valid, valid && latest.LegacyWindowOpen ? latest.LegacyBeforeUtc : null);
    }

    /// <summary>Closes the legacy window: every row written before integrity began has been sealed.</summary>
    public async Task CloseLegacyWindowAsync(int number, CancellationToken cancellationToken)
    {
        var key = await keys.CurrentAsync(cancellationToken);
        await using var scope = scopes.CreateAsyncScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var epoch = await auth.AuditEpochs.SingleAsync(e => e.Number == number, cancellationToken);
        if (!await VerifiesAsync(epoch, cancellationToken))
            return;
        epoch.CloseLegacyWindow(time.GetUtcNow().UtcDateTime, key);
        await auth.SaveChangesAsync(cancellationToken);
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

            string? reason = removedEpoch is not null ? AuditEpochReasons.EpochsMissing
                : previous is null ? AuditEpochReasons.IntegrityStarted
                : emptied ? AuditEpochReasons.RecordsDatabaseEmpty
                : keys.ReplacedUnavailableKey ? AuditEpochReasons.KeyUnavailable
                : null;
            if (reason is null)
                return null;

            // Rows saved before integrity began have no MAC; they are sealed as legacy until the sealer has found them
            // all. Only on a true first start: a first epoch over an empty records database has none, so its window is
            // closed from the start, and so is one begun again after the epochs were removed.
            DateTime? legacyBefore = null;
            if (reason == AuditEpochReasons.IntegrityStarted && !recordsDatabaseEmpty
                && await app.Set<AuditLogReadModel>().AnyAsync(r => r.RowMac == null && r.ChainSequence == null, cancellationToken))
                legacyBefore = now;

            started = AuditEpoch.Start(removedEpoch ?? (previous?.Number ?? 0) + 1, now, reason, legacyBefore, key);
            auth.AuditEpochs.Add(started);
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
                        : $"Audit integrity began (epoch {started.Number}). Entries written before now have no MAC of their own; they are sealed as legacy entries.",
                },
                new { epoch = started.Number, reason = started.Reason, previousEpoch = previous?.Number, legacy = started.LegacyBeforeUtc is not null },
                cancellationToken);
        }

        return started;
    }

    private async Task<bool> VerifiesAsync(AuditEpoch epoch, CancellationToken cancellationToken)
    {
        var (state, key) = await keys.FindAsync(epoch.KeyId, cancellationToken);
        return state == AuditKeyState.Available && key!.Verifies(epoch.Canonical(epoch.KeyId), epoch.Mac);
    }
}

/// <summary>Startup's step for audit integrity: the key ring, then the epoch, before anything else writes.</summary>
public static class AuditIntegrityStartup
{
    /// <param name="recordsDatabaseEmpty">Whether the records database holds no row in any table, once migrated.</param>
    public static async Task RunAsync(IServiceProvider services, bool recordsDatabaseEmpty, CancellationToken cancellationToken = default) =>
        await services.GetRequiredService<AuditEpochService>().EnsureAsync(recordsDatabaseEmpty, cancellationToken);
}
