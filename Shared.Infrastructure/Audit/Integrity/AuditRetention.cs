using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Audit.Integrity;

/// <summary>What one retention run did.</summary>
/// <param name="Chains">Access chains looked at.</param>
/// <param name="Removed">Entries removed, past the checkpoints before the run.</param>
/// <param name="Suspended">Chains whose agency suspended removal (<c>AuditPurgeSuspended</c>).</param>
/// <param name="Failed">Chains the run could not finish; the next run tries again.</param>
public sealed record AuditRetentionResult(int Chains, long Removed, int Suspended, int Failed);

/// <summary>How a run changed the retention a chain is kept under.</summary>
public enum AuditRetentionChange
{
    None,

    /// <summary>A longer period was saved; it applies at once.</summary>
    Lengthened,

    /// <summary>A shorter period was saved (or a different one while another waited): it waits <see cref="AuditRetention.CutDelay"/>.</summary>
    CutSaved,

    /// <summary>
    /// The chain had no trusted state (its first run, or one lost or spoiled): it keeps everything, as before retention
    /// existed, and the saved period waits <see cref="AuditRetention.CutDelay"/>, as a cut does.
    /// </summary>
    Began,

    /// <summary>A shorter period has waited <see cref="AuditRetention.CutDelay"/> and applies.</summary>
    CutApplied,

    /// <summary>A shorter period that was waiting is no longer saved.</summary>
    CutWithdrawn,
}

/// <summary>The retention a chain is kept under after a run, and how it changed.</summary>
public sealed record AuditRetentionDecision(
    int AppliedDays, int? PendingDays, DateTime? PendingSinceUtc, AuditRetentionChange Change, int PreviousDays);

/// <summary>
/// Removes access entries older than their agency's retention (roadmap 1.4 PR 5d; spec, "Retention"; CJIS AU-11). For each
/// <c>access:</c> chain with a head in the current epoch, unless the agency suspended removal (<c>AuditPurgeSuspended</c>):
/// the retention it applies (a longer period at once, a cut only once it has waited <see cref="CutDelay"/>, never under a
/// year), then the sealed entries from the chain's start that all occurred before the cutoff, a page at a time: each page is
/// checked as the verifier checks it, a MAC'd checkpoint naming its last entry is written in the accounts database, and only
/// then are its entries and their subjects removed. A <see cref="IntegrityActions.RetentionApplied"/> row in the
/// jurisdiction's <c>records:</c> chain says how many went, and a <see cref="IntegrityActions.RetentionChanged"/> row each
/// change of the period.
/// </summary>
/// <remarks>
/// <para>
/// Nothing else removes audit entries. Retention never touches a <c>records:</c> chain (change, account and integrity rows,
/// D6), an unsealed entry, an entry past the chain's head, or anything after the first entry that does not check out (a
/// gap, a broken link, a content, MAC or hash that fails, a row that cannot be read): it stops there, so it never removes the
/// evidence of a break, which the verifier reports. An entry sealed in an earlier epoch with a key that can no longer be read
/// is checked by its link alone, as the verifier can check it.
/// </para>
/// <para>
/// The checkpoint is written before the rows are removed, so a run that stops partway leaves entries the checkpoint covers,
/// which the next run removes, never a gap that nothing covers. Runs and verifications are one at a time in a process
/// (<see cref="AuditChainVerifier.ExclusiveAsync"/>), so a verification never reads a chain whose start is going.
/// </para>
/// </remarks>
public sealed class AuditRetention(
    IServiceScopeFactory scopes,
    AuditKeyRing keys,
    AuditEpochService epochs,
    AuditChainVerifier verifier,
    AuditBreakReporter breaks,
    TimeProvider time,
    ILogger<AuditRetention> logger)
{
    /// <summary>How long a shorter retention waits before it applies, so nobody can shorten it and remove their own entries the same day.</summary>
    public static readonly TimeSpan CutDelay = TimeSpan.FromDays(30);

    /// <summary>Entries read, checked and removed at a time, each page under a checkpoint of its own.</summary>
    public const int PageSize = 500;

    public const string Writer = "AuditRetention";

    private const string AccessPrefix = "access:";

    public Task<AuditRetentionResult> ApplyAsync(CancellationToken cancellationToken) =>
        verifier.ExclusiveAsync(() => ApplyOnceAsync(cancellationToken), cancellationToken);

    /// <summary>
    /// The retention a chain is kept under, from what its state says it applied and what the agency has saved now
    /// (<paramref name="storedDays"/>). With no trusted state, the chain is taken to keep everything (the longest period
    /// there is), as it did before retention existed: so whatever is saved is a cut that waits <see cref="CutDelay"/> from
    /// the run that first sees it, and removing or spoiling the state in the accounts database never lets a cut apply early
    /// (security review).
    /// </summary>
    public static AuditRetentionDecision Decide(AuditRetentionState? state, int storedDays, DateTime nowUtc)
    {
        var stored = Math.Clamp(storedDays, ConfigurationKeys.MinAuditAccessRetentionDays, ConfigurationKeys.MaxAuditAccessRetentionDays);
        var applied = Math.Clamp(
            state?.AppliedDays ?? ConfigurationKeys.MaxAuditAccessRetentionDays,
            ConfigurationKeys.MinAuditAccessRetentionDays, ConfigurationKeys.MaxAuditAccessRetentionDays);
        // No trusted state: retention begins (or begins again), always with a row, so the trail's last record of the state is
        // always the state saved (see RetentionDaysAsync).
        if (state is null)
        {
            return stored >= applied
                ? new AuditRetentionDecision(applied, null, null, AuditRetentionChange.Began, applied)
                : new AuditRetentionDecision(applied, stored, nowUtc, AuditRetentionChange.Began, applied);
        }
        if (stored >= applied)
        {
            var change = stored > applied ? AuditRetentionChange.Lengthened
                : state?.PendingDays is not null ? AuditRetentionChange.CutWithdrawn
                : AuditRetentionChange.None;
            return new AuditRetentionDecision(stored, null, null, change, applied);
        }

        if (state?.PendingDays == stored && state.PendingSinceUtc is { } since)
        {
            return nowUtc - since >= CutDelay
                ? new AuditRetentionDecision(stored, null, null, AuditRetentionChange.CutApplied, applied)
                : new AuditRetentionDecision(applied, stored, since, AuditRetentionChange.None, applied);
        }
        return new AuditRetentionDecision(applied, stored, nowUtc, AuditRetentionChange.CutSaved, applied);
    }

    private async Task<AuditRetentionResult> ApplyOnceAsync(CancellationToken cancellationToken)
    {
        var epoch = await epochs.CurrentAsync(cancellationToken);
        if (epoch.Number == 0 || !epoch.MacValid)
        {
            // An epoch that fails its MAC is a break the verifier reports; nothing is removed under it.
            if (epoch.Number > 0)
                logger.LogCritical("Audit retention removed nothing: the current epoch does not match its MAC.");
            return new AuditRetentionResult(0, 0, 0, 0);
        }

        List<string> chainIds;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            chainIds = (await auth.AuditChainHeads.AsNoTracking()
                    .Where(h => h.Epoch == epoch.Number)
                    .Select(h => h.ChainId)
                    .ToListAsync(cancellationToken))
                .Where(c => c.StartsWith(AccessPrefix, StringComparison.Ordinal))
                .Order(StringComparer.Ordinal)
                .ToList();
        }

        long removed = 0;
        int suspended = 0, failed = 0;
        foreach (var chainId in chainIds)
        {
            try
            {
                var (count, wasSuspended) = await ApplyToChainAsync(chainId, epoch.Number, cancellationToken);
                removed += count;
                if (wasSuspended)
                    suspended++;
            }
            // A cancellation that is not the host stopping (a provider's own timeout) fails this chain, not the run.
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                failed++;
                logger.LogError(exception, "Audit retention of chain {ChainId} failed; the other chains go on, and it is tried again tomorrow.", chainId);
            }
        }
        return new AuditRetentionResult(chainIds.Count, removed, suspended, failed);
    }

    private async Task<(long Removed, bool Suspended)> ApplyToChainAsync(string chainId, int epoch, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var (jurisdictionId, agencyId) = AuditChains.Owner(chainId);
        // The system's access log (Super, unknown users, background work) has no agency to choose: the default, never suspended.
        var settings = agencyId is { } agency ? await SettingsAsync(agency, cancellationToken) : null;
        var suspended = settings?.PurgeSuspended == true;
        var days = await RetentionDaysAsync(
            chainId, jurisdictionId, agencyId, settings?.AccessRetentionDays ?? ConfigurationKeys.DefaultAuditAccessRetentionDays,
            suspended, epoch, now, cancellationToken);
        if (suspended)
            return (0, true);

        var cutoff = now - TimeSpan.FromDays(days);
        var key = await keys.CurrentAsync(cancellationToken);
        long removed = 0;
        long leftBehind = 0;
        long through = 0;
        var finished = false;
        try
        {
            while (true)
            {
                var step = await PurgePageAsync(chainId, epoch, cutoff, days, now, key, cancellationToken);
                removed += step.Removed;
                leftBehind += step.LeftBehind;
                through = Math.Max(through, step.Through);
                if (!step.More)
                    break;
            }
            finished = true;
        }
        finally
        {
            // Whatever stops the run (an error, the host stopping), the pages already removed are recorded: each has its
            // checkpoint, and the row says how many went (CJIS AU-2 c (5)). Not the run's token, which may be cancelled.
            if (removed > 0)
            {
                logger.LogInformation(
                    "Audit retention removed {Removed} entries of chain {ChainId} older than {Cutoff:u} ({Days}-day retention), through entry {Through}{Stopped}.",
                    removed, chainId, cutoff, days, through, finished ? "" : "; the run stopped before it finished");
                await AuditIntegrityRows.WriteAsync(scopes, logger, IntegrityActions.RetentionApplied, Writer, "Information",
                    jurisdictionId, agencyId,
                    $"Removed {removed:N0} access {(removed == 1 ? "entry" : "entries")} older than {Day(cutoff)} under a {days:N0}-day retention" +
                    (leftBehind > 0 ? $" ({leftBehind:N0} of them left behind its checkpoint by a run that stopped)" : "") +
                    (finished ? "." : "; the run stopped before it finished, and the next takes up the rest."),
                    new { chainId, epoch, removed, leftBehind, cutoffUtc = cutoff, retentionDays = days, purgedThrough = through, finished },
                    CancellationToken.None);
            }
        }
        return (removed, false);
    }

    /// <summary>The agency's audit settings as stored now, read past the tenant filters (this runs in no tenant), deleted rows left out.</summary>
    private async Task<AuditSettings> SettingsAsync(Guid agencyId, CancellationToken cancellationToken)
    {
        string[] keysWanted = [.. AuditSettings.Keys];
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var rows = await db.AgencyConfigurations.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.AgencyId == agencyId && !c.IsDeleted && keysWanted.Contains(c.Key))
            .Select(c => new StoredSetting(c.Key, c.Value, c.ModifiedAt ?? c.CreatedAt))
            .ToListAsync(cancellationToken);
        return AuditSettings.From(AgencySettings.From(rows));
    }

    /// <summary>
    /// Decides the retention the chain is kept under now (<see cref="Decide"/>), writes a
    /// <see cref="IntegrityActions.RetentionChanged"/> row for a change, then saves the state, so no change is saved before
    /// its row was tried (a row written twice, when the save fails, is the lesser harm; a row the audit store refuses is
    /// logged as an error, and the next run finds the state no longer matching the trail). A state that fails its MAC, or
    /// does not match the trail's last record of it, is reported and replaced, as if there were none. A suspension (<c>AuditPurgeSuspended</c>) is kept as the longest period: it
    /// applies at once, and lifting it is a cut, which waits 30 days and is recorded, so a hold lifted outside the
    /// application (the setting's row changed in the records database) removes nothing for a month (review round 2).
    /// </summary>
    private async Task<int> RetentionDaysAsync(
        string chainId, Guid? jurisdictionId, Guid? agencyId, int storedDays, bool suspended, int epoch, DateTime now,
        CancellationToken cancellationToken)
    {
        AuditRetentionDecision decision;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            var state = await auth.AuditRetentionStates.FirstOrDefaultAsync(s => s.ChainId == chainId, cancellationToken);
            var trusted = state;
            if (state is null
                && await AuditCheckpoints.AnyAsync(auth, chainId, epoch, await AuditChainSealer.LineageStartAsync(auth, epoch, cancellationToken), cancellationToken))
            {
                // Retention has removed from this chain, so it had a state: it was deleted from the accounts database.
                await breaks.ReportAsync(chainId, epoch, 0, AuditBreakKinds.AlteredHead,
                    "Its retention state is missing from the accounts database, though retention has removed entries from it. Retention starts again keeping everything, and the saved period waits 30 days.",
                    cancellationToken);
            }
            if (state is not null)
            {
                var (keyState, stateKey) = await keys.FindAsync(state.KeyId, cancellationToken);
                if (keyState != AuditKeyState.Available || !stateKey!.Verifies(state.Canonical(state.KeyId), state.Mac))
                {
                    trusted = null;
                    // A state whose key was lost with the Data Protection keys is no forgery (that loss is reported as
                    // KeyUnavailable); one that fails its MAC, or names a key never had, is.
                    if (keyState != AuditKeyState.Unavailable)
                    {
                        await breaks.ReportAsync(chainId, epoch, 0, AuditBreakKinds.AlteredHead,
                            "Its retention state in the accounts database does not match its MAC. Retention starts again keeping everything, and the saved period waits 30 days.",
                            cancellationToken);
                    }
                }
            }

            // A state whose MAC checks out may still be an older one put back from a copy of the accounts database (its MAC binds
            // no version), which would let a cut apply at once: it must match the trail's last record of it, the latest
            // RetentionChanged row, in the records database (review round 3).
            if (trusted is not null
                && await LastRecordedAsync(jurisdictionId, agencyId, chainId, cancellationToken) is { } recorded
                && (recorded.AppliedDays != trusted.AppliedDays || recorded.PendingDays != trusted.PendingDays))
            {
                trusted = null;
                await breaks.ReportAsync(chainId, epoch, 0, AuditBreakKinds.AlteredHead,
                    $"Its retention state in the accounts database (kept {state!.AppliedDays:N0} days, waiting {state.PendingDays?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}) does not match the audit trail's last record of it (kept {recorded.AppliedDays:N0} days, waiting {recorded.PendingDays?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}): an older state was put back, or the last change's row could not be written. Retention starts again keeping everything, and the saved period waits 30 days.",
                    cancellationToken);
            }

            decision = Decide(trusted, suspended ? ConfigurationKeys.MaxAuditAccessRetentionDays : storedDays, now);
            if (decision.Change != AuditRetentionChange.None)
                await RecordChangeAsync(chainId, jurisdictionId, agencyId, decision, suspended);
            var unchanged = trusted is not null
                && trusted.AppliedDays == decision.AppliedDays
                && trusted.PendingDays == decision.PendingDays
                && trusted.PendingSinceUtc == (decision.PendingSinceUtc is { } since ? AuditEpoch.TruncateToMilliseconds(since) : null);
            if (!unchanged)
            {
                if (state is null)
                {
                    state = AuditRetentionState.Create(chainId);
                    auth.AuditRetentionStates.Add(state);
                }
                state.Set(decision.AppliedDays, decision.PendingDays, decision.PendingSinceUtc, now, await keys.CurrentAsync(cancellationToken));
                await auth.SaveChangesAsync(cancellationToken);
            }
        }
        return decision.AppliedDays;
    }

    private sealed record Recorded(int AppliedDays, int? PendingDays);

    /// <summary>
    /// What the chain's latest <see cref="IntegrityActions.RetentionChanged"/> row says the state became: the trail's own
    /// record, MAC'd and sealed in the records database, which a copy of the accounts database put back cannot change. Null
    /// when there is none (a chain from before retention, a records database created afresh) or it cannot be read.
    /// </summary>
    private async Task<Recorded?> LastRecordedAsync(Guid? jurisdictionId, Guid? agencyId, string chainId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var payloads = await db.Set<AuditLogReadModel>().IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.Category == AuditCategories.Integrity && r.ActionType == IntegrityActions.RetentionChanged
                        && r.JurisdictionId == jurisdictionId && r.AgencyId == (jurisdictionId == null ? null : agencyId))
            .OrderByDescending(r => r.OccurredOnUtc)
            .Select(r => r.Payload)
            .Take(8)
            .ToListAsync(cancellationToken);
        foreach (var payload in payloads)
        {
            try
            {
                using var json = System.Text.Json.JsonDocument.Parse(payload);
                var root = json.RootElement;
                if (root.GetProperty("chainId").GetString() != chainId)
                    continue;
                var pending = root.GetProperty("pendingDays");
                return new Recorded(root.GetProperty("retentionDays").GetInt32(),
                    pending.ValueKind == System.Text.Json.JsonValueKind.Null ? null : pending.GetInt32());
            }
            catch (Exception exception) when (exception is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
            {
                // An altered payload is the verifier's to report; this check then has nothing to compare.
                return null;
            }
        }
        return null;
    }

    /// <summary>The <see cref="IntegrityActions.RetentionChanged"/> row of a change, written whatever the run's token says.</summary>
    private async Task RecordChangeAsync(string chainId, Guid? jurisdictionId, Guid? agencyId, AuditRetentionDecision decision, bool suspended)
    {
        var keptEverything = decision.PreviousDays >= ConfigurationKeys.MaxAuditAccessRetentionDays;
        var before = keptEverything ? "until now none was removed" : $"they were kept {decision.PreviousDays:N0}";
        var message = decision.Change switch
        {
            AuditRetentionChange.Lengthened or AuditRetentionChange.CutWithdrawn when suspended =>
                $"Removal of access entries is suspended (a hold): none is removed while it lasts" +
                (decision.Change == AuditRetentionChange.Lengthened ? $" ({before})." : ", and the shorter period that was waiting is withdrawn.") +
                " Once it is lifted, the saved period waits 30 days.",
            AuditRetentionChange.Lengthened =>
                $"Access entries are kept {decision.AppliedDays:N0} days from now on ({before}).",
            AuditRetentionChange.Began when decision.PendingDays is null =>
                suspended
                    ? "Retention of access entries begins with removal suspended (a hold): none is removed while it lasts. Once it is lifted, the saved period waits 30 days."
                    : $"Retention of access entries begins: they are kept {decision.AppliedDays:N0} days.",
            AuditRetentionChange.Began =>
                $"Access entries are to be kept {decision.PendingDays:N0} days: the oldest are removed from {Day(decision.PendingSinceUtc!.Value + CutDelay)}, 30 days on. Until then none is removed.",
            AuditRetentionChange.CutSaved =>
                $"A retention of {decision.PendingDays:N0} days was saved for access entries. It applies from {Day(decision.PendingSinceUtc!.Value + CutDelay)}, 30 days on; until then {(keptEverything ? "none is removed" : $"they are kept {decision.AppliedDays:N0} days")}.",
            AuditRetentionChange.CutApplied =>
                $"Access entries are kept {decision.AppliedDays:N0} days from now on ({before}): the period has waited 30 days.",
            _ => $"The shorter retention waiting to apply is no longer saved: access entries are still kept {decision.AppliedDays:N0} days.",
        };
        logger.LogWarning("Audit retention of chain {ChainId}: {Message}", chainId, message);
        await AuditIntegrityRows.WriteAsync(scopes, logger, IntegrityActions.RetentionChanged, Writer,
            decision.Change == AuditRetentionChange.Began ? "Information" : "Warning",
            jurisdictionId, agencyId, message,
            new
            {
                chainId,
                change = decision.Change.ToString(),
                retentionDays = decision.AppliedDays,
                previousDays = decision.PreviousDays,
                pendingDays = decision.PendingDays,
                appliesFromUtc = decision.PendingSinceUtc is { } waiting ? waiting + CutDelay : (DateTime?)null,
                suspended,
            },
            CancellationToken.None);
    }

    private sealed record Page(long Removed, long LeftBehind, long Through, bool More);

    /// <summary>
    /// Checks and removes one page of the chain's oldest entries: from the first entry a checkpoint covers that is still
    /// there (a run that stopped partway), or else from the one after the checkpoint, up to the first that is not older than
    /// the cutoff, is past the head, or does not check out. Writes the checkpoint first, then removes the entries checked,
    /// by id, with their subjects.
    /// </summary>
    private async Task<Page> PurgePageAsync(
        string chainId, int epoch, DateTime cutoff, int days, DateTime now, AuditIntegrityKey key, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

        // Only what this epoch's head, MAC'd, says was sealed: a chain with no head here, or a forged one, keeps its rows.
        var head = await auth.AuditChainHeads.AsNoTracking()
            .FirstOrDefaultAsync(h => h.ChainId == chainId && h.Epoch == epoch, cancellationToken);
        if (head is null || !await VerifiesAsync(head.KeyId, head.Canonical(head.KeyId), head.Mac, cancellationToken))
            return new Page(0, 0, 0, false);

        var lineageStart = await AuditChainSealer.LineageStartAsync(auth, epoch, cancellationToken);
        var checkpoint = await AuditCheckpoints.TrustedAsync(auth, keys, chainId, epoch, lineageStart, untrusted: null, cancellationToken);
        var purgedThrough = checkpoint?.PurgedThroughSequence ?? 0;
        var rows = db.Set<AuditLogReadModel>().IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.ChainId == chainId && r.ChainSequence != null);
        var first = await rows.Where(r => r.ChainSequence >= 1).MinAsync(r => r.ChainSequence, cancellationToken);
        if (first is null)
            return new Page(0, 0, purgedThrough, false);

        // Rows a checkpoint covers that are still there follow one already removed: the first is not linked back, and the
        // one at the checkpoint must be the entry it names.
        long expected;
        string? previous;
        bool previousKnown;
        if (first.Value <= purgedThrough)
        {
            expected = first.Value;
            previous = null;
            previousKnown = first.Value == 1;
        }
        else
        {
            expected = purgedThrough + 1;
            previous = checkpoint?.HashAtSequence;
            previousKnown = true;
        }

        var (page, _) = await AuditChainVerifier.ReadPageAsync(rows, expected, cancellationToken, PageSize);
        var subjects = await AuditIntegrityReads.SubjectsAsync(db, page.Where(p => p.Row is not null).Select(p => p.Id).ToList(), cancellationToken);
        var checkedIds = new List<Guid>(page.Count);
        var through = purgedThrough;
        string? throughHash = checkpoint?.HashAtSequence;
        long newRows = 0;
        long leftovers = 0;
        var stopped = false;
        foreach (var (id, sequence, row) in page)
        {
            // An entry the sealer flagged (written outside the application, or whose key could not be read when sealed) is a
            // break's evidence: kept, with everything after it, until the break is dealt with.
            if (row is null
                || row.SealFlag is AuditSealFlags.Unauthenticated or AuditSealFlags.Unverified
                || sequence != expected
                || sequence > head.Sequence
                || row.OccurredOnUtc >= cutoff
                || (previousKnown && !SameOrBothNull(row.PreviousHash, previous))
                || (checkpoint is not null && sequence == purgedThrough && !AuditCanonical.Same(row.Hash, checkpoint.HashAtSequence))
                || !await ChecksOutAsync(chainId, row, subjects.GetValueOrDefault(row.Id, []), cancellationToken))
            {
                stopped = true;
                break;
            }

            checkedIds.Add(id);
            if (sequence <= purgedThrough)
                leftovers++;
            if (sequence > purgedThrough)
            {
                newRows++;
                through = sequence;
                throughHash = row.Hash;
            }
            expected = sequence + 1;
            previous = row.Hash;
            previousKnown = true;
        }
        if (checkedIds.Count == 0)
            return new Page(0, 0, purgedThrough, false);

        if (through > purgedThrough)
        {
            auth.AuditChainCheckpoints.Add(AuditChainCheckpoint.Create(chainId, epoch, through, throughHash!, newRows, cutoff, days, now, key));
            try
            {
                await auth.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (AuditIntegrityReads.IsUniqueViolation(exception))
            {
                // Another process recorded this checkpoint at the same moment and removes these rows.
                return new Page(0, 0, purgedThrough, false);
            }
        }

        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            await db.Set<AuditEntrySubjectReadModel>().IgnoreQueryFilters()
                .Where(s => checkedIds.Contains(s.AuditEntryId))
                .ExecuteDeleteAsync(cancellationToken);
            await db.Set<AuditLogReadModel>().IgnoreQueryFilters()
                .Where(r => checkedIds.Contains(r.Id))
                .ExecuteDeleteAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        // Every entry removed is counted, those a stopped run left behind its checkpoint too, so the run's row names them
        // (review round 2).
        return new Page(newRows + leftovers, leftovers, through, !stopped && page.Count == PageSize);
    }

    /// <summary>
    /// Whether a sealed row checks out as the verifier checks it: in the chain its own columns name, its content matching its
    /// digest, its MAC and its chain hash recomputing, each with a key that can be read now.
    /// </summary>
    private async Task<bool> ChecksOutAsync(
        string chainId, AuditLogReadModel row, IReadOnlyList<AuditEntrySubjectReadModel> subjects, CancellationToken cancellationToken)
    {
        var sequence = row.ChainSequence!.Value;
        if (!string.Equals(AuditChains.For(row.Category, row.JurisdictionId, row.AgencyId), chainId, StringComparison.Ordinal))
            return false;
        if (row.ContentDigest is null || !AuditCanonical.Same(AuditCanonical.Sha256(AuditCanonical.Content(row, subjects)), row.ContentDigest))
            return false;

        // Both keys must be readable: an entry whose key was lost could have had its time changed unseen (only its MAC
        // covers it), and removing it would hide that, so it is kept, as a break's evidence is (review round 2).
        var (macState, macKey) = await keys.FindAsync(row.RowMacKeyId, cancellationToken);
        if (macState != AuditKeyState.Available
            || !macKey!.Verifies(AuditCanonical.Row(row, row.ContentDigest, row.RowMacKeyId!.Value), row.RowMac))
            return false;

        var (hashState, hashKey) = await keys.FindAsync(row.HashKeyId, cancellationToken);
        return hashState == AuditKeyState.Available
            && hashKey!.Verifies(
                AuditCanonical.Chain(chainId, sequence, row.PreviousHash, row.RowMac, row.RowMacKeyId, row.SealFlag, row.HashKeyId!.Value),
                row.Hash);
    }

    private async Task<bool> VerifiesAsync(Guid keyId, byte[] canonical, string mac, CancellationToken cancellationToken)
    {
        var (state, key) = await keys.FindAsync(keyId, cancellationToken);
        return state == AuditKeyState.Available && key!.Verifies(canonical, mac);
    }

    private static bool SameOrBothNull(string? a, string? b) => a is null ? b is null : AuditCanonical.Same(a, b);

    /// <summary>A UTC day as the rows write it, whatever the host's culture (its calendar included).</summary>
    private static string Day(DateTime utc) => utc.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>Runs audit retention daily: first some minutes after the host starts, after the verifier's first run, then every day.</summary>
internal sealed class AuditRetentionService(AuditRetention retention, ILogger<AuditRetentionService> logger) : BackgroundService
{
    private static readonly TimeSpan FirstRun = TimeSpan.FromMinutes(20);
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
                    var result = await retention.ApplyAsync(stoppingToken);
                    logger.LogInformation(
                        "Audit retention: {Removed} entries removed from {Chains} access chains ({Suspended} suspended, {Failed} failed).",
                        result.Removed, result.Chains, result.Suspended, result.Failed);
                }
                // Only the host stopping ends the loop: any other cancellation is a failed run, tried again tomorrow.
                catch (Exception exception) when (exception is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(exception, "Audit retention failed; it runs again tomorrow.");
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
