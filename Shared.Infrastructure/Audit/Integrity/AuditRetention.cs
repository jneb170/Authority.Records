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

    /// <summary>
    /// Nothing changed, but the audit trail held no record of the state (a records database created afresh or restored):
    /// it is recorded again, so the next run can hold the state to it.
    /// </summary>
    Restated,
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
/// gap, a broken link, a content, MAC or hash that fails, a key that cannot be read, a row that cannot be read, a row the
/// sealer flagged): it stops there, so it never removes the evidence of a break the verifier reports, until that break is
/// acknowledged as a known exception (PR 5e). Then it goes on past it, and removes the break's entries only with a later
/// entry that checks out and is past the cutoff; the break's record and its <see cref="IntegrityActions.BreakDetected"/>
/// row stay (the owner's ruling of 8 December 2026).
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
        long evidence = 0;
        long through = 0;
        var finished = false;
        try
        {
            while (true)
            {
                var step = await PurgePageAsync(chainId, epoch, cutoff, days, now, key, cancellationToken);
                removed += step.Removed;
                leftBehind += step.LeftBehind;
                evidence += step.BreakEvidence;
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
                    (evidence > 0 ? $", {evidence:N0} of them the entries of breaks acknowledged as known exceptions, whose records stay" : "") +
                    (finished ? "." : "; the run stopped before it finished, and the next takes up the rest."),
                    new { chainId, epoch, removed, leftBehind, acknowledgedBreakEntries = evidence, cutoffUtc = cutoff, retentionDays = days, purgedThrough = through, finished },
                    CancellationToken.None);
            }
        }
        return (removed, false);
    }

    /// <summary>The agency's audit settings as stored now, whatever its jurisdiction (this runs in no tenant); a reset one is at its default.</summary>
    private async Task<AuditSettings> SettingsAsync(Guid agencyId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return AuditSettings.From(await AgencySettings.ReadAsync(db, agencyId, anyJurisdiction: true, cancellationToken));
    }

    /// <summary>
    /// Decides the retention the chain is kept under now (<see cref="Decide"/>), writes a
    /// <see cref="IntegrityActions.RetentionChanged"/> row for a change, then saves the state, neither with the run's token,
    /// so no change is saved before its row was tried. A row the audit store refuses (logged as an error), or a state whose
    /// save fails after its row, leaves the two out of step: the next run reports that as it would a state put back, and
    /// starts again keeping everything, which errs toward keeping entries. A state that fails its MAC, or does not match the
    /// trail's last record of it (<see cref="AnchorProblemAsync"/>), is reported and replaced, as if there were none. A suspension (<c>AuditPurgeSuspended</c>) is kept as the longest period: it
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
                // A key another process made since this one last read the ring is not taken for a forgery (review round 4).
                if (keyState == AuditKeyState.Unknown)
                    (keyState, stateKey) = await keys.FindAsync(state.KeyId, refreshNow: true, cancellationToken);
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
            // RetentionChanged row, in the records database, in full (period, cut waiting and since when), and that row must
            // itself check out (review rounds 3 and 4).
            var (problem, restate) = trusted is null
                ? (null, false)
                : await AnchorProblemAsync(auth, epoch, jurisdictionId, agencyId, chainId, trusted, cancellationToken);
            if (problem is not null)
            {
                trusted = null;
                // Logged every time, though a break of this kind is recorded once an epoch until 5e acknowledges it.
                logger.LogCritical("Audit retention of chain {ChainId}: {Problem}", chainId, problem);
                await breaks.ReportAsync(chainId, epoch, 0, AuditBreakKinds.AlteredHead,
                    problem + " Retention starts again keeping everything, and the saved period waits 30 days.",
                    cancellationToken);
            }

            decision = Decide(trusted, suspended ? ConfigurationKeys.MaxAuditAccessRetentionDays : storedDays, now);
            if (restate && decision.Change == AuditRetentionChange.None)
                decision = decision with { Change = AuditRetentionChange.Restated };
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
                // Not the run's token: its row is written, and a state left behind it would read as put back (review round 4).
                state.Set(decision.AppliedDays, decision.PendingDays, decision.PendingSinceUtc, now, await keys.CurrentAsync(CancellationToken.None));
                await auth.SaveChangesAsync(CancellationToken.None);
            }
        }
        return decision.AppliedDays;
    }

    /// <summary>
    /// Why the trusted state cannot stand against the trail's last record of it, or null when it matches or there is no
    /// record to hold it to. The record is the chain's latest <see cref="IntegrityActions.RetentionChanged"/> row: it must say
    /// the same period, cut waiting and since when; it must check out as the application wrote it (its content digest and
    /// MAC, with a key that can be read, and not flagged by the sealer); once sealed, its chain hash must check out in the
    /// chain its columns name, and its change log must run without a gap from it to the log's end, so a newer record cannot
    /// have been removed to bring an older one to the top; still unsealed, nothing in that log may have occurred well after
    /// it. With no record at all, a chain retention has removed from (it has checkpoints over this records database) had one,
    /// so that does not stand either; one that never had any (before retention, or a records database created afresh) is
    /// held to nothing, and the run records the state again (<c>NoRecord</c>). A record that cannot be read is a problem, not
    /// a pass (review rounds 4 and 5).
    /// </summary>
    /// <remarks>
    /// This stops someone holding only the accounts database, who cannot touch the records. Someone holding both databases,
    /// even without the Data Protection keys, can still get past it, by changing the newer change rows (their time, kind or
    /// owner) so that they no longer read as records of the state: those rows then fail their MAC, which the verifier
    /// reports, but only after the entries are gone. Checking every change row since the record on every run is the
    /// verifier's work, not retention's; the owner accepted that someone holding both databases can hide changes until 1.6I
    /// (the ruling on #517).
    /// </remarks>
    /// <summary>How far behind newer sealed entries an unsealed record may sit: rows saved within moments of each other.</summary>
    private static readonly TimeSpan UnsealedSlack = TimeSpan.FromHours(1);

    private async Task<(string? Problem, bool NoRecord)> AnchorProblemAsync(
        AuthDbContext auth, int epoch, Guid? jurisdictionId, Guid? agencyId, string chainId, AuditRetentionState state,
        CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var audit = db.Set<AuditLogReadModel>().IgnoreQueryFilters().AsNoTracking();
        List<Guid> ids;
        try
        {
            ids = await audit
                .Where(r => r.Category == AuditCategories.Integrity && r.ActionType == IntegrityActions.RetentionChanged
                            && r.JurisdictionId == jurisdictionId && r.AgencyId == (jurisdictionId == null ? null : agencyId))
                .OrderByDescending(r => r.OccurredOnUtc)
                .Select(r => r.Id)
                .Take(8)
                .ToListAsync(cancellationToken);
        }
        catch (Exception exception) when (AuditIntegrityReads.IsUnreadableValue(exception))
        {
            return ("The audit trail's last record of its retention state cannot be read.", false);
        }

        AuditLogReadModel? record = null;
        System.Text.Json.JsonElement payload = default;
        foreach (var id in ids)
        {
            var (rows, unreadable) = await AuditIntegrityReads.ReadRowsAsync(db, [id], cancellationToken);
            if (unreadable.Count > 0 || rows.Count == 0)
                return ("The audit trail's last record of its retention state cannot be read.", false);
            try
            {
                payload = System.Text.Json.JsonDocument.Parse(rows[0].Payload).RootElement.Clone();
                if (payload.GetProperty("chainId").GetString() != chainId)
                    continue;
            }
            catch (Exception exception) when (exception is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
            {
                return ("The audit trail's last record of its retention state cannot be read.", false);
            }
            record = rows[0];
            break;
        }

        if (record is null)
        {
            var lineageStart = await AuditChainSealer.LineageStartAsync(auth, epoch, cancellationToken);
            if (await AuditCheckpoints.AnyAsync(auth, chainId, epoch, lineageStart, cancellationToken))
                return ("The audit trail holds no record of its retention state, though retention has removed entries from it.", false);
            // Nothing to hold it to (a records database created afresh, or restored): the run records the state again, so it
            // is anchored from here on (review round 5).
            return (null, true);
        }

        // As the application wrote it: its digest and MAC check out with a key that can be read, and the sealer flagged nothing.
        var subjects = await AuditIntegrityReads.SubjectsAsync(db, [record.Id], cancellationToken);
        var (keyState, key) = await keys.FindAsync(record.RowMacKeyId, cancellationToken);
        if (keyState == AuditKeyState.Unknown)
            (keyState, key) = await keys.FindAsync(record.RowMacKeyId, refreshNow: true, cancellationToken);
        if (record.SealFlag is not null
            || keyState != AuditKeyState.Available
            || !AuditCanonical.Same(AuditCanonical.Sha256(AuditCanonical.Content(record, subjects.GetValueOrDefault(record.Id, []))), record.ContentDigest)
            || !key!.Verifies(AuditCanonical.Row(record, record.ContentDigest!, record.RowMacKeyId!.Value), record.RowMac))
            return ($"The audit trail's last record of its retention state (entry {record.Id:D}) does not check out as the application wrote it.", false);

        // Its place in its change log is the sealer's: once sealed, its chain hash (which binds its chain, place and seal
        // flag) checks out in the chain its own columns name; still unsealed, nothing in that log occurred well after it, as
        // the sealer takes rows oldest first. A forged record sealed as an unauthenticated insert with its flag then cleared,
        // or an older record taken out of the log to sit at its end again, is caught here (review round 5).
        var expectedLog = AuditChains.For(record.Category, record.JurisdictionId, record.AgencyId);
        if (record.ChainSequence is { } sealedAt)
        {
            var (hashState, hashKey) = await keys.FindAsync(record.HashKeyId, cancellationToken);
            if (hashState == AuditKeyState.Unknown)
                (hashState, hashKey) = await keys.FindAsync(record.HashKeyId, refreshNow: true, cancellationToken);
            if (!string.Equals(record.ChainId, expectedLog, StringComparison.Ordinal)
                || hashState != AuditKeyState.Available
                || !hashKey!.Verifies(
                    AuditCanonical.Chain(expectedLog, sealedAt, record.PreviousHash, record.RowMac, record.RowMacKeyId, record.SealFlag, record.HashKeyId!.Value),
                    record.Hash))
                return ($"The audit trail's last record of its retention state (entry {record.Id:D}) does not check out as the application sealed it.", false);
        }
        else
        {
            var sealedAfter = record.OccurredOnUtc + UnsealedSlack;
            if (await audit.AnyAsync(r => r.ChainId == expectedLog && r.ChainSequence != null && r.OccurredOnUtc > sealedAfter, cancellationToken))
                return ($"The audit trail's last record of its retention state (entry {record.Id:D}) is unsealed behind newer sealed entries of its change log.", false);
        }

        // Once sealed, nothing after it in its change log is missing: a newer record taken out to bring this one to the top
        // would leave a gap. The rows in between are counted, not checked (see the remarks).
        if (record.ChainSequence is { } at && record.ChainId is { } log)
        {
            var head = await auth.AuditChainHeads.AsNoTracking().FirstOrDefaultAsync(h => h.ChainId == log && h.Epoch == epoch, cancellationToken);
            var last = await audit.Where(r => r.ChainId == log && r.ChainSequence != null).MaxAsync(r => r.ChainSequence, cancellationToken) ?? at;
            var end = Math.Max(last, head?.Sequence ?? 0);
            var present = await audit.LongCountAsync(r => r.ChainId == log && r.ChainSequence >= at && r.ChainSequence <= end, cancellationToken);
            if (present != end - at + 1)
                return ($"Entries of the change log after the audit trail's last record of its retention state (entry {at}) are missing.", false);
        }

        try
        {
            var pending = payload.GetProperty("pendingDays");
            var since = payload.GetProperty("pendingSinceUtc");
            int? recordedPending = pending.ValueKind == System.Text.Json.JsonValueKind.Null ? null : pending.GetInt32();
            DateTime? recordedSince = since.ValueKind == System.Text.Json.JsonValueKind.Null ? null : since.GetDateTime().ToUniversalTime();
            var recordedDays = payload.GetProperty("retentionDays").GetInt32();
            if (recordedDays == state.AppliedDays && recordedPending == state.PendingDays
                && recordedSince?.Ticks == state.PendingSinceUtc?.Ticks)
                return (null, false);

            return ($"Its retention state in the accounts database (kept {state.AppliedDays:N0} days, waiting {Waiting(state.PendingDays, state.PendingSinceUtc)}) " +
                   $"does not match the audit trail's last record of it (kept {recordedDays:N0} days, waiting {Waiting(recordedPending, recordedSince)}): " +
                   "an older state was put back, or the last change's row or the state's save failed.", false);
        }
        catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return ("The audit trail's last record of its retention state cannot be read.", false);
        }

        static string Waiting(int? days, DateTime? since) => days is { } d
            ? $"{d.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} days since {since?.ToString("u", System.Globalization.CultureInfo.InvariantCulture)}"
            : "none";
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
            AuditRetentionChange.Restated =>
                $"Access entries are kept {decision.AppliedDays:N0} days" +
                (decision.PendingDays is { } pendingDays ? $", and {pendingDays:N0} days apply from {Day(decision.PendingSinceUtc!.Value + CutDelay)}" : "") +
                ": recorded again, since the audit trail held no record of it.",
            _ => $"The shorter retention waiting to apply is no longer saved: access entries are still kept {decision.AppliedDays:N0} days.",
        };
        logger.LogWarning("Audit retention of chain {ChainId}: {Message}", chainId, message);
        await AuditIntegrityRows.WriteAsync(scopes, logger, IntegrityActions.RetentionChanged, Writer,
            decision.Change is AuditRetentionChange.Began or AuditRetentionChange.Restated ? "Information" : "Warning",
            jurisdictionId, agencyId, message,
            new
            {
                chainId,
                change = decision.Change.ToString(),
                retentionDays = decision.AppliedDays,
                previousDays = decision.PreviousDays,
                pendingDays = decision.PendingDays,
                // Exactly as the state stores it, so the next run can hold the state to it (review round 4).
                pendingSinceUtc = decision.PendingSinceUtc is { } pendingSince ? AuditEpoch.TruncateToMilliseconds(pendingSince) : (DateTime?)null,
                appliesFromUtc = decision.PendingSinceUtc is { } waiting ? waiting + CutDelay : (DateTime?)null,
                suspended,
            },
            CancellationToken.None);
    }

    private sealed record Page(long Removed, long LeftBehind, long Through, bool More, long BreakEvidence = 0);

    /// <summary>Ids deleted per statement.</summary>
    private const int DeleteChunk = 500;

    /// <summary>
    /// Checks and removes the chain's oldest entries, about a page of them (and the entries of acknowledged breaks before the
    /// next that checks out, which a later entry past the cutoff must exist for): from the first entry a checkpoint covers that is
    /// still there (a run that stopped partway), or else from the one after the checkpoint, up to the first that is not older
    /// than the cutoff, is past the head, or does not check out. Writes the checkpoint first, then removes the entries checked,
    /// by id, with their subjects.
    /// </summary>
    /// <remarks>
    /// An entry that does not check out stops retention, unless every break it is the evidence of was acknowledged as a known
    /// exception (PR 5e; the owner's ruling of 8 December 2026): a gap, a broken link, an altered or unreadable entry at its own
    /// place, or an entry in a run of them (written outside the application, or under a key that cannot be read) whose run's
    /// break, the nearest of its kind at or before it, was acknowledged. Retention then goes past it, but removes it only with a
    /// later entry that checks out and is itself past the cutoff: an altered entry's own time cannot be trusted, and the entries
    /// after it are what the ruling lets go. The break's record and its <see cref="IntegrityActions.BreakDetected"/> row stay.
    /// </remarks>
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
        KnownBreaks? known = null;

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

        var checkedIds = new List<Guid>();
        // Entries past an acknowledged break that do not check out: removed only with a later entry that does (see the remarks).
        var waiting = new List<(Guid Id, long Sequence)>();
        var through = purgedThrough;
        string? throughHash = checkpoint?.HashAtSequence;
        long newRows = 0;
        long leftovers = 0;
        long evidence = 0;
        var stopped = false;
        var more = false;
        // Where the run of each kind the walk is in began (rows flagged, or whose key cannot be read or is unknown), as the
        // verifier tracks it: from one row to the next it walks, gaps aside.
        var runStarts = new Dictionary<string, long>(StringComparer.Ordinal);
        while (true)
        {
            var (page, _) = await AuditChainVerifier.ReadPageAsync(rows, expected, cancellationToken, PageSize);
            if (page.Count == 0)
                break;
            var subjects = await AuditIntegrityReads.SubjectsAsync(db, page.Where(p => p.Row is not null).Select(p => p.Id).ToList(), cancellationToken);
            var contents = await AuditRowContents.ReadAsync(db, keys, page.Select(p => p.Row).OfType<AuditLogReadModel>().ToList(), subjects, cancellationToken);
            foreach (var (id, sequence, row) in page)
            {
                if (sequence > head.Sequence || (row is not null && row.OccurredOnUtc >= cutoff))
                {
                    stopped = true;
                    break;
                }

                var (problems, hashChecks) = await ProblemsAsync(
                    chainId, sequence, row, contents.GetValueOrDefault(id), expected, previous, previousKnown,
                    checkpoint is not null && sequence == purgedThrough ? checkpoint.HashAtSequence : null, head.FirstSequence,
                    cancellationToken);
                TrackRuns(runStarts, sequence, row is null, problems);
                if (problems.Count > 0)
                {
                    known ??= await KnownBreaks.ReadAsync(auth, keys, chainId, epoch, cancellationToken);
                    // Entries begin to wait for a later one that checks out past the cutoff: when none could (none after them
                    // is past the cutoff, unflagged, under keys that can be read, as after a lost key until the new key's
                    // entries are old enough), the walk stops here rather than read the rest of a long run every day for
                    // nothing (review round 3).
                    if (waiting.Count == 0 && !await LaterCandidateAsync(rows, sequence, cutoff, cancellationToken))
                    {
                        stopped = true;
                        break;
                    }
                    // The rows at this place as they are now, where a break is recorded here: an acknowledgement covers them only
                    // as they were (review round 2).
                    var fingerprint = known.RecordedAt(sequence)
                        ? await AuditIntegrityReads.FingerprintAtAsync(db, keys, chainId, sequence, cancellationToken)
                        : null;
                    if (!problems.All(p => known.Acknowledged(p, runStarts, sequence, fingerprint)))
                    {
                        stopped = true;
                        break;
                    }
                    waiting.Add((id, sequence));
                }
                else
                {
                    // Checks out and is past the cutoff: it and the acknowledged break's entries before it go.
                    foreach (var (waitingId, waitingSequence) in waiting)
                    {
                        checkedIds.Add(waitingId);
                        evidence++;
                        if (waitingSequence <= purgedThrough)
                            leftovers++;
                        else
                            newRows++;
                    }
                    waiting.Clear();
                    checkedIds.Add(id);
                    if (sequence <= purgedThrough)
                        leftovers++;
                    else
                    {
                        newRows++;
                        through = sequence;
                        throughHash = row!.Hash;
                    }
                }
                expected = sequence + 1;
                previous = row?.Hash;
                previousKnown = row is not null && hashChecks;
            }

            if (stopped || page.Count < PageSize)
                break;
            if (checkedIds.Count >= PageSize)
            {
                more = true;
                break;
            }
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
            foreach (var chunk in checkedIds.Chunk(DeleteChunk))
            {
                await db.Set<AuditEntrySubjectReadModel>().IgnoreQueryFilters()
                    .Where(s => chunk.Contains(s.AuditEntryId))
                    .ExecuteDeleteAsync(cancellationToken);
                await db.Set<AuditLogReadModel>().IgnoreQueryFilters()
                    .Where(r => chunk.Contains(r.Id))
                    .ExecuteDeleteAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
        }
        // Every entry removed is counted, those a stopped run left behind its checkpoint too, so the run's row names them
        // (review round 2).
        return new Page(newRows + leftovers, leftovers, through, more, evidence);
    }

    /// <summary>How the break a problem is the evidence of is found among the records (see <see cref="KnownBreaks"/>).</summary>
    private enum Matching
    {
        /// <summary>A break at the problem's own place (for a gap, at its first missing entry).</summary>
        Place,

        /// <summary>
        /// The break of the run the entry is in, reported at the run's first entry (or at a later one where a verification
        /// began inside the run): the nearest record of its kind at or before the entry, inside the run.
        /// </summary>
        Run,

    }

    /// <summary>
    /// Whether an entry after <paramref name="sequence"/> could check out and is past the cutoff: unflagged, MAC'd and chained
    /// under keys that can be read now. Only such an entry lets the entries of an acknowledged break before it go.
    /// </summary>
    private async Task<bool> LaterCandidateAsync(IQueryable<AuditLogReadModel> rows, long sequence, DateTime cutoff, CancellationToken cancellationToken)
    {
        var readable = (await keys.ReadableAsync(cancellationToken)).Select(k => (Guid?)k.Id).ToList();
        return await rows.AnyAsync(r => r.ChainSequence > sequence && r.OccurredOnUtc < cutoff && r.SealFlag == null
            && readable.Contains(r.RowMacKeyId) && readable.Contains(r.HashKeyId), cancellationToken);
    }

    /// <summary>
    /// One break an entry is the evidence of: its kind and place, how its record is found, and for a gap the last entry it
    /// takes in.
    /// </summary>
    private readonly record struct Problem(string Kind, long Sequence, Matching Matching, long Through = 0);

    /// <summary>
    /// Moves the run starts on to <paramref name="sequence"/>: each kind of run the entry is in keeps its start, or begins
    /// here; every other kind ends. An entry that cannot be read ends only a run of rows the sealer flagged, as the verifier
    /// counts it.
    /// </summary>
    private static void TrackRuns(Dictionary<string, long> runStarts, long sequence, bool unreadable, List<Problem> problems)
    {
        var kinds = problems.Where(p => p.Matching == Matching.Run).Select(p => p.Kind).ToHashSet(StringComparer.Ordinal);
        foreach (var kind in runStarts.Keys.ToList())
        {
            if (!kinds.Contains(kind) && (!unreadable || kind == AuditBreakKinds.UnauthenticatedInsert))
                runStarts.Remove(kind);
        }
        foreach (var kind in kinds)
            runStarts.TryAdd(kind, sequence);
    }

    /// <summary>
    /// The breaks a sealed entry is the evidence of, as the verifier and the sealer report them, and whether its chain hash
    /// checks out, so the next entry's link to it can be checked. None when it checks out as the verifier checks it: in the
    /// chain its own columns name, in its place, linked to the entry before, its content matching its digest, its MAC and its
    /// chain hash recomputing, each with a key that can be read now, and not flagged by the sealer.
    /// </summary>
    private async Task<(List<Problem> Problems, bool HashChecks)> ProblemsAsync(
        string chainId, long sequence, AuditLogReadModel? row, AuditRowContent content, long expected,
        string? previous, bool previousKnown, string? checkpointHash, long firstSealedThisEpoch, CancellationToken cancellationToken)
    {
        var problems = new List<Problem>();
        if (sequence > expected)
            problems.Add(new Problem(AuditBreakKinds.MissingRows, expected, Matching.Place, sequence - 1));
        else if (sequence < expected)
            // A second entry at a place already walked (the unique index dropped to insert it): the verifier reports the place
            // as shared (review round 3).
            problems.Add(new Problem(AuditBreakKinds.UnauthenticatedInsert, sequence, Matching.Place));
        if (row is null)
        {
            // A value in it is one the application never stores: an altered row, at its own place.
            problems.Add(new Problem(AuditBreakKinds.AlteredRow, sequence, Matching.Place));
            return (problems, false);
        }
        if (sequence == expected && previousKnown && !SameOrBothNull(row.PreviousHash, previous))
            problems.Add(new Problem(AuditBreakKinds.AlteredRow, sequence, Matching.Place));
        if (checkpointHash is not null && !AuditCanonical.Same(row.Hash, checkpointHash))
            problems.Add(new Problem(AuditBreakKinds.AlteredRow, sequence, Matching.Place));
        // Flagged by the sealer: reported once for each run of them, at its first entry.
        if (row.SealFlag == AuditSealFlags.Unauthenticated)
            problems.Add(new Problem(AuditBreakKinds.UnauthenticatedInsert, sequence, Matching.Run));
        else if (row.SealFlag == AuditSealFlags.Unverified)
            problems.Add(new Problem(AuditBreakKinds.KeyUnavailable, sequence, Matching.Run));
        if (!string.Equals(AuditChains.For(row.Category, row.JurisdictionId, row.AgencyId), chainId, StringComparison.Ordinal))
            problems.Add(new Problem(AuditBreakKinds.AlteredRow, sequence, Matching.Place));
        // From the first entry this epoch sealed, an entry names keys the epoch can read, and so does what says that it was emptied.
        var sealedThisEpoch = sequence >= firstSealedThisEpoch;
        if (content.KeyUnavailable && !sealedThisEpoch)
            problems.Add(KeyProblem(AuditKeyState.Unavailable, sequence, sealedThisEpoch));
        else if (!content.IsAsWritten(row))
            problems.Add(new Problem(AuditBreakKinds.AlteredContent, sequence, Matching.Place));

        // Both keys must be readable: an entry whose key was lost could have had its time changed unseen (only its MAC
        // covers it), and removing it would hide that, so it is kept, as a break's evidence is (review round 2). From the
        // first entry this epoch sealed, one naming a key the epoch cannot read had its key columns changed.
        var (macState, macKey) = await keys.FindAsync(row.RowMacKeyId, cancellationToken);
        if (macState != AuditKeyState.Available)
            problems.Add(KeyProblem(macState, sequence, sealedThisEpoch));
        else if (row.ContentDigest is null || !macKey!.Verifies(AuditCanonical.Row(row, row.ContentDigest, row.RowMacKeyId!.Value), row.RowMac))
            problems.Add(new Problem(AuditBreakKinds.AlteredRow, sequence, Matching.Place));

        var hashChecks = true;
        var (hashState, hashKey) = await keys.FindAsync(row.HashKeyId, cancellationToken);
        if (hashState != AuditKeyState.Available)
        {
            hashChecks = false;
            problems.Add(KeyProblem(hashState, sequence, sealedThisEpoch));
        }
        else if (!hashKey!.Verifies(
                     AuditCanonical.Chain(chainId, sequence, row.PreviousHash, row.RowMac, row.RowMacKeyId, row.SealFlag, row.HashKeyId!.Value),
                     row.Hash))
        {
            hashChecks = false;
            problems.Add(new Problem(AuditBreakKinds.AlteredRow, sequence, Matching.Place));
        }
        return (problems, hashChecks);

        static Problem KeyProblem(AuditKeyState state, long sequence, bool sealedThisEpoch) =>
            sealedThisEpoch ? new Problem(AuditBreakKinds.AlteredRow, sequence, Matching.Place)
            : state == AuditKeyState.Unavailable ? new Problem(AuditBreakKinds.KeyUnavailable, sequence, Matching.Run)
            : new Problem(AuditBreakKinds.AlteredRow, sequence, Matching.Run);
    }

    /// <summary>
    /// The chain's breaks in the epoch whose records check out (MAC'd with a key that can be read), and which of them were
    /// acknowledged as known exceptions. A problem at one entry is acknowledged when a record of its kind at that place is;
    /// gaps are one break whatever they were first reported as (missing rows, a deleted tail or chain). A problem in a run
    /// (rows flagged by the sealer as unauthenticated, or whose key cannot be read or is unknown) is the run's break: the
    /// nearest record of its kind at or before the entry, which must lie inside the run (at or after its start), so an earlier
    /// break of the same kind, acknowledged, never covers a later run the verifier has not recorded yet, and must be
    /// acknowledged (an entry the sealer flagged as unverified, whose run the sealer reports, is one of a run too). A gap is
    /// acknowledged only as far as it was recorded when acknowledged: from its first missing entry, a record acknowledged
    /// through some entry, then from the entry after, another, until the gap is taken in; entries deleted next to an
    /// acknowledged gap are a break of their own, which must be acknowledged too (the security review of PR 5e).
    /// </summary>
    private sealed class KnownBreaks(List<(AuditChainBreak Record, bool ScopeChecksOut)> records)
    {
        private static readonly string[] Gaps = [AuditBreakKinds.MissingRows, AuditBreakKinds.DeletedTail, AuditBreakKinds.DeletedChain];

        public static async Task<KnownBreaks> ReadAsync(
            AuthDbContext auth, AuditKeyRing keys, string chainId, int epoch, CancellationToken cancellationToken)
        {
            var genuine = new List<(AuditChainBreak, bool)>();
            foreach (var record in await auth.AuditChainBreaks.AsNoTracking()
                         .Where(b => b.ChainId == chainId && b.Epoch == epoch).ToListAsync(cancellationToken))
            {
                if (await AuditBreakReporter.ChecksOutAsync(keys, record, cancellationToken))
                    genuine.Add((record, await AuditBreakReporter.ScopeChecksOutAsync(keys, record, cancellationToken)));
            }
            return new KnownBreaks(genuine);
        }

        /// <summary>Whether a break is recorded at this very entry.</summary>
        public bool RecordedAt(long sequence) => records.Any(g => g.Record.Sequence == sequence);

        /// <summary>
        /// Whether the problem's break is acknowledged, for the entry at <paramref name="sequence"/> whose rows are in the state
        /// <paramref name="fingerprint"/>: a break at that very entry only while its rows are as they were acknowledged (and its
        /// scope checks out), a gap only as far as it was acknowledged.
        /// </summary>
        public bool Acknowledged(Problem problem, IReadOnlyDictionary<string, long> runStarts, long sequence, string? fingerprint)
        {
            if (problem.Kind == AuditBreakKinds.MissingRows)
            {
                if (problem.Through < problem.Sequence)
                    return false;
                for (var from = problem.Sequence; from <= problem.Through;)
                {
                    var covered = records
                        .Where(g => g.Record.Sequence == from && Gaps.Contains(g.Record.Kind) && g.Record.AcknowledgedUtc is not null)
                        .Select(g => (long?)g.Record.ThroughWhen(g.ScopeChecksOut)).Max();
                    if (covered is not { } through)
                        return false;
                    from = through + 1;
                }
                return true;
            }
            long at;
            if (problem.Matching == Matching.Place)
                at = problem.Sequence;
            else
            {
                var nearest = records.Where(g => g.Record.Kind == problem.Kind && g.Record.Sequence <= problem.Sequence)
                    .Select(g => (long?)g.Record.Sequence).Max();
                if (nearest is not { } found || !runStarts.TryGetValue(problem.Kind, out var start) || found < start)
                    return false;
                at = found;
            }
            return records.Any(g => g.Record.Sequence == at && g.Record.Kind == problem.Kind && g.Record.AcknowledgedUtc is not null
                // The record at this very entry binds its rows' state; one at a run's start was held to its own when walked.
                && (at != sequence || (g.ScopeChecksOut && g.Record.EntryFingerprint is not null && g.Record.EntryFingerprint == fingerprint)));
        }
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
