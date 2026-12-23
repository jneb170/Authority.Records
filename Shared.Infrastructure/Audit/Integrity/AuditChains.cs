using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Audit.Integrity;

/// <summary>
/// Which hash chain a row belongs to (D8). Change, account and integrity rows are never purged and go in their
/// jurisdiction's <c>records:</c> chain. Every other row (access, sign-in, a refused command) goes in its agency's
/// <c>access:</c> chain, which that agency's retention will shorten from its start, so purging one agency never leaves a
/// hole in another's. Rows with no agency (Super, unknown users, background work) go in <c>access:system</c>.
/// </summary>
public static class AuditChains
{
    public const string RecordsSystem = "records:system";
    public const string AccessSystem = "access:system";

    public static string For(string category, Guid? jurisdictionId, Guid? agencyId)
    {
        if (category is AuditCategories.Change or AuditCategories.Account or AuditCategories.Integrity)
            return jurisdictionId is { } j ? $"records:{j:D}" : RecordsSystem;
        return jurisdictionId is { } jurisdiction && agencyId is { } agency ? $"access:{jurisdiction:D}:{agency:D}" : AccessSystem;
    }

    /// <summary>
    /// The jurisdiction and agency a chain belongs to, for the Integrity row that reports on it. Only a <c>records:</c> or
    /// <c>access:</c> chain has one; any other name a break is filed under (the epochs, an unreadable row) is the system's.
    /// </summary>
    public static (Guid? JurisdictionId, Guid? AgencyId) Owner(string chainId) => AuditChainNames.Owner(chainId);
}

/// <summary>Reads shared by the sealer and the verifier.</summary>
internal static class AuditIntegrityReads
{
    /// <summary>
    /// Whether reading a row failed on one of its values rather than on the database: a time outside .NET's range (which
    /// PostgreSQL holds), text where a time or a number belongs (which SQLite holds). Anything else, a lost connection
    /// above all, is not this, so an outage is never reported as rows altered.
    /// </summary>
    public static bool IsUnreadableValue(Exception exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is InvalidCastException or FormatException or OverflowException or ArgumentOutOfRangeException)
                return true;
        }
        return false;
    }

    /// <summary>Whether a save failed on a unique index (PostgreSQL or SQLite), and on nothing else.</summary>
    public static bool IsUniqueViolation(Exception exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation }
                || e is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 19, SqliteExtendedErrorCode: 2067 or 1555 })
                return true;
        }
        return false;
    }

    /// <summary>
    /// The rows with these ids. A row with a value the application cannot read fails the whole read, so the rows are then
    /// read one at a time and the unreadable ones named.
    /// </summary>
    public static async Task<(List<Modules.Records.Application.ReadModels.AuditLogReadModel> Rows, List<Guid> Unreadable)> ReadRowsAsync(
        AppDbContext db, List<Guid> ids, CancellationToken cancellationToken)
    {
        var rows = db.Set<Modules.Records.Application.ReadModels.AuditLogReadModel>().IgnoreQueryFilters().AsNoTracking();
        try
        {
            return (await rows.Where(r => ids.Contains(r.Id)).ToListAsync(cancellationToken), []);
        }
        catch (Exception exception) when (IsUnreadableValue(exception))
        {
            var read = new List<Modules.Records.Application.ReadModels.AuditLogReadModel>();
            var unreadable = new List<Guid>();
            foreach (var id in ids)
            {
                try
                {
                    if (await rows.FirstOrDefaultAsync(r => r.Id == id, cancellationToken) is { } row)
                        read.Add(row);
                }
                catch (Exception inner) when (IsUnreadableValue(inner))
                {
                    unreadable.Add(id);
                }
            }
            return (read, unreadable);
        }
    }

    /// <summary>
    /// The state of a chain's rows at one place, for a break found there (PR 5e, review round 2): every column of each row
    /// (its content, its other columns, its MAC, its chain columns), in id order, digested. For a place below entry 1 (rows
    /// placed in the chain from outside, reported at the lowest), every row below entry 1. An acknowledgement covers the rows
    /// as they were; any change to them afterwards, or another row put there, changes it. Null when no row is there.
    /// </summary>
    /// <remarks>
    /// The content counts as it was before the application replaced it for a court order (1.20 PR 9): emptying an entry a person
    /// has acknowledged is not a change made to it behind their back, and must not open its break again.
    /// </remarks>
    public static async Task<string?> FingerprintAtAsync(
        AppDbContext db, AuditKeyRing keys, string chainId, long sequence, CancellationToken cancellationToken)
    {
        var rows = db.Set<Modules.Records.Application.ReadModels.AuditLogReadModel>().IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.ChainId == chainId);
        var ids = await (sequence < 1 ? rows.Where(r => r.ChainSequence < 1) : rows.Where(r => r.ChainSequence == sequence))
            .OrderBy(r => r.Id).Select(r => r.Id).Take(1000).ToListAsync(cancellationToken);
        if (ids.Count == 0)
            return null;
        var (read, _) = await ReadRowsAsync(db, ids, cancellationToken);
        var byId = read.ToDictionary(r => r.Id);
        var subjects = await SubjectsAsync(db, read.Select(r => r.Id).ToList(), cancellationToken);
        var contents = await AuditRowContents.ReadAsync(db, keys, read, subjects, cancellationToken);
        var w = new AuditCanonical.Writer(AuditCanonical.EntryFingerprintLabel);
        foreach (var id in ids)
        {
            w.Id("Id", id);
            if (!byId.TryGetValue(id, out var row))
            {
                w.Text("Unreadable", "unreadable");
                continue;
            }
            w.Text("Content", contents[id].Original)
                .Text("Row", AuditCanonical.Sha256(AuditCanonical.Row(row, row.ContentDigest ?? string.Empty, row.RowMacKeyId ?? Guid.Empty)))
                .Text("ContentDigest", row.ContentDigest)
                .Text("RowMac", row.RowMac)
                .Id("RowMacKeyId", row.RowMacKeyId)
                .Text("ChainId", row.ChainId)
                .Number("ChainSequence", row.ChainSequence)
                .Text("PreviousHash", row.PreviousHash)
                .Text("Hash", row.Hash)
                .Id("HashKeyId", row.HashKeyId)
                .Text("SealFlag", row.SealFlag);
        }
        return AuditCanonical.Sha256(w.ToArray());
    }

    /// <summary>The listed subjects of each row, in order: what its content digest covers.</summary>
    public static async Task<Dictionary<Guid, IReadOnlyList<Modules.Records.Application.ReadModels.AuditEntrySubjectReadModel>>> SubjectsAsync(
        AppDbContext db, List<Guid> ids, CancellationToken cancellationToken) =>
        (await db.Set<Modules.Records.Application.ReadModels.AuditEntrySubjectReadModel>().AsNoTracking()
            .Where(s => ids.Contains(s.AuditEntryId))
            .ToListAsync(cancellationToken))
        .GroupBy(s => s.AuditEntryId)
        .ToDictionary(g => g.Key, g => (IReadOnlyList<Modules.Records.Application.ReadModels.AuditEntrySubjectReadModel>)g.OrderBy(s => s.Ordinal).ToList());
}

/// <summary>Writes the Integrity rows (roadmap 1.4 PR 5): in the records database, MAC'd and sealed like any other row.</summary>
internal static class AuditIntegrityRows
{
    /// <summary>
    /// The <see cref="IntegrityActions.MaintenanceUpdate"/> row of a background job that changed records with set-based
    /// updates, which write no change rows (roadmap 1.4 PR 5d): in the system's chain, naming the job and its counts. Never
    /// throws; a row that cannot be written is logged.
    /// </summary>
    public static Task WriteMaintenanceAsync(
        IServiceProvider services, ILogger logger, string job, string message, object payload, CancellationToken cancellationToken) =>
        WriteAsync(services.GetRequiredService<IServiceScopeFactory>(), logger, IntegrityActions.MaintenanceUpdate, job, "Information",
            null, null, message, payload, cancellationToken);

    public static async Task WriteAsync(
        IServiceScopeFactory scopes, ILogger logger, string action, string writer, string severity,
        Guid? jurisdictionId, Guid? agencyId, string message, object payload, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IAuditWriter>().WriteAsync(new AuditAccessEntry
            {
                Category = AuditCategories.Integrity,
                ActionType = action,
                EventType = writer,
                Outcome = AuditOutcomes.Succeeded,
                Severity = severity,
                OccurredOnUtc = DateTime.UtcNow,
                JurisdictionId = jurisdictionId,
                AgencyId = jurisdictionId is null ? null : agencyId,
                Source = AuditSources.System,
                Message = message,
                Payload = JsonSerializer.Serialize(payload),
            }, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // What it would have said is already in the log line its caller wrote.
            logger.LogError(exception, "The audit integrity row {Action} could not be written.", action);
        }
    }
}

/// <summary>How a break was reported: found for the first time, known and still open, or known and acknowledged.</summary>
public enum AuditBreakReport
{
    New,
    Known,
    Acknowledged,
}

/// <summary>
/// Records a break once (roadmap 1.4 PR 5, "Breaks"): in <c>AuditChainBreaks</c> in the accounts database, as a
/// critical log entry, and as a <see cref="IntegrityActions.BreakDetected"/> row in the records database, and opens its
/// alert (PR 5e). A break found again by a later run is known and reported no more, its alert refreshed while it is open;
/// one acknowledged as a known exception is reported as acknowledged. One row deleted at a chain's end is first a deleted
/// tail and, once the chain grows past it, missing rows at the same place, which is the same break (as is a deleted chain
/// that grows again).
/// </summary>
public sealed class AuditBreakReporter(
    IServiceScopeFactory scopes, AuditKeyRing keys, AuditAlertBook alerts, TimeProvider time, ILogger<AuditBreakReporter> logger)
{
    public const string Writer = "AuditIntegrity";

    /// <summary>
    /// Returns <see cref="AuditBreakReport.New"/> when the break is new. A break that cannot be recorded in the accounts
    /// database (it is down) is still logged and written to the audit trail, and counts as new: losing it would be worse than
    /// reporting it twice. A known break counts as acknowledged only when a record of it whose MAC checks out says so, and
    /// only as far as the acknowledgement went (the security review and review round 2 of PR 5e).
    /// </summary>
    /// <param name="through">
    /// For a gap, the last entry it takes in (see <see cref="AuditChainBreak.ThroughSequence"/>). A gap acknowledged through an
    /// earlier entry that now reaches further is not the acknowledged break: the entries past it are reported as a break of
    /// their own, so rows deleted next to an acknowledged gap are never taken in by it. An open gap that reaches further is
    /// recorded so, and reported again.
    /// </param>
    /// <param name="fingerprint">
    /// For a break at an entry, the state of the rows there (<see cref="AuditIntegrityReads.FingerprintAtAsync"/>). An
    /// acknowledged break whose rows have changed since, or whose scope no longer checks out, is reopened and reported as new;
    /// an open one is recorded with the rows as they are now.
    /// </param>
    public async Task<AuditBreakReport> ReportAsync(
        string chainId, int epoch, long sequence, string kind, string detail, CancellationToken cancellationToken,
        long? through = null, string? fingerprint = null)
    {
        var gap = kind is AuditBreakKinds.MissingRows or AuditBreakKinds.DeletedTail or AuditBreakKinds.DeletedChain;
        long? beyondAcknowledged = null;
        var key = await keys.CurrentAsync(cancellationToken);
        AuditChainBreak? recorded = null;
        string? again = null;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            // A deleted chain that grows again is missing rows from its first entry: the same break, at the same place.
            var sameKinds = gap
                ? new[] { AuditBreakKinds.MissingRows, AuditBreakKinds.DeletedTail, AuditBreakKinds.DeletedChain }
                : [kind];
            // Known only when the record of it is genuine: one planted to stand in for this break, with no valid MAC, is
            // replaced by a true one, and the break is reported.
            var existing = await auth.AuditChainBreaks
                .Where(b => b.ChainId == chainId && b.Epoch == epoch && b.Sequence == sequence && sameKinds.Contains(b.Kind))
                .ToListAsync(cancellationToken);
            var genuine = new List<(AuditChainBreak Record, bool ScopeChecksOut)>();
            foreach (var record in existing)
            {
                if (await ChecksOutAsync(keys, record, cancellationToken))
                    genuine.Add((record, await ScopeChecksOutAsync(keys, record, cancellationToken)));
            }

            var acknowledged = genuine.Where(g => g.Record.AcknowledgedUtc is not null).ToList();
            if (acknowledged.Count > 0 && gap)
            {
                // A gap covers what it was acknowledged through: reaching further, the rest is reported past it, below.
                var covered = acknowledged.Max(g => g.Record.ThroughWhen(g.ScopeChecksOut));
                if (through is not { } reach || reach <= covered)
                    return AuditBreakReport.Acknowledged;
                beyondAcknowledged = covered;
            }
            else if (acknowledged.Count > 0)
            {
                // A break at an entry covers its rows as they were when acknowledged. Recorded before PR 5e with no state, it
                // takes them as they are now, once.
                var (known, scopeChecksOut) = acknowledged[0];
                if (scopeChecksOut && (fingerprint is null || known.EntryFingerprint is null || known.EntryFingerprint == fingerprint))
                {
                    if (known.EntryFingerprint is null && fingerprint is not null)
                    {
                        known.Pin(fingerprint, key);
                        await auth.SaveChangesAsync(cancellationToken);
                    }
                    return AuditBreakReport.Acknowledged;
                }
                again = scopeChecksOut
                    ? $"(Reopened: its entries changed after it was acknowledged on {known.AcknowledgedUtc:u}.)"
                    : $"(Reopened: what its acknowledgement of {known.AcknowledgedUtc:u} covers no longer checks out.)";
                known.Reopen(fingerprint, known.ThroughSequence, again, key);
                await auth.SaveChangesAsync(cancellationToken);
                recorded = known;
                detail = again + " " + detail;
            }
            else if (genuine.Count > 0)
            {
                // Still open: the same break, recorded as far as it now reaches and with its rows as they are now. A scope that
                // does not check out (never set, or altered) is set again from what was found, and said only in the log: the
                // break grew only when its recorded extent could be trusted (review round 3).
                var (open, scopeChecksOut) = genuine[0];
                var grew = scopeChecksOut && gap && through is { } reach && reach > open.ThroughWhen(scopeChecksOut);
                if (!scopeChecksOut)
                {
                    if (open.ScopeMac is not null)
                        logger.LogWarning(
                            "The scope of the audit break in chain {ChainId} at entry {Sequence} ({Kind}) does not match its MAC; it is recorded again as found.",
                            chainId, sequence, kind);
                    open.ResetScope(gap ? through : null, gap ? null : fingerprint, key);
                }
                else if (grew)
                    open.Extend(through!.Value, key);
                else if (!gap && fingerprint is not null && open.EntryFingerprint != fingerprint)
                    open.Pin(fingerprint, key);
                if (auth.ChangeTracker.HasChanges())
                    await auth.SaveChangesAsync(cancellationToken);
                await RefreshAlertAsync(open, cancellationToken);
                if (!grew)
                    return AuditBreakReport.Known;
                // More entries are gone: said as loudly as the break was.
                logger.LogCritical(
                    "Audit integrity break in chain {ChainId} (epoch {Epoch}) at entry {Sequence} now reaches entry {Through}: {Kind}. {Detail}",
                    chainId, epoch, sequence, through, kind, detail);
                var (owner, ownerAgency) = AuditChains.Owner(chainId);
                await AuditIntegrityRows.WriteAsync(scopes, logger, IntegrityActions.BreakDetected, Writer, "Critical",
                    owner, ownerAgency,
                    $"Audit integrity break ({Describe(kind)}) at entry {sequence} of {Name(chainId)} now reaches entry {through}.",
                    new { chainId, epoch, sequence, kind, detail, through },
                    cancellationToken);
                return AuditBreakReport.Known;
            }
            else if (existing.Count > 0)
            {
                logger.LogCritical(
                    "A record of the audit break in chain {ChainId} at entry {Sequence} ({Kind}) does not match its MAC: it was planted. It is replaced.",
                    chainId, sequence, kind);
                auth.AuditChainBreaks.RemoveRange(existing.Where(b => b.Kind == kind));
                detail = "(Its earlier record did not match its MAC.) " + detail;
            }

            if (beyondAcknowledged is null && recorded is null)
            {
                recorded = AuditChainBreak.Detected(
                    chainId, epoch, sequence, kind, detail, time.GetUtcNow().UtcDateTime, key, gap ? through : null, gap ? null : fingerprint);
                auth.AuditChainBreaks.Add(recorded);
                await auth.SaveChangesAsync(cancellationToken);
            }
        }
        catch (DbUpdateException exception) when (AuditIntegrityReads.IsUniqueViolation(exception) || exception is DbUpdateConcurrencyException)
        {
            // Another run recorded it, or an acknowledgement changed its record, at the same moment: the next run reads it.
            return AuditBreakReport.Known;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            recorded = null;
            logger.LogError(exception,
                "The audit break in chain {ChainId} at entry {Sequence} ({Kind}) could not be recorded in the accounts database; it is logged and written to the audit trail all the same.",
                chainId, sequence, kind);
        }

        // Rows deleted next to an acknowledged gap: a break of their own, from the first entry past what was acknowledged.
        if (beyondAcknowledged is { } coveredThrough)
            return await ReportAsync(chainId, epoch, coveredThrough + 1, AuditBreakKinds.MissingRows,
                $"Entries {coveredThrough + 1} to {through} are missing, past the gap at entry {sequence} acknowledged through entry {coveredThrough}.",
                cancellationToken, through);

        logger.LogCritical(
            "Audit integrity break in chain {ChainId} (epoch {Epoch}) at entry {Sequence}: {Kind}. {Detail}",
            chainId, epoch, sequence, kind, detail);

        var (jurisdictionId, agencyId) = AuditChains.Owner(chainId);
        await AuditIntegrityRows.WriteAsync(scopes, logger, IntegrityActions.BreakDetected, Writer, "Critical",
            jurisdictionId, agencyId,
            again is null
                ? $"Audit integrity break ({Describe(kind)}) at entry {sequence} of {Name(chainId)}."
                : $"Audit integrity break ({Describe(kind)}) at entry {sequence} of {Name(chainId)}, acknowledged before, is open again: its entries changed after the acknowledgement.",
            new { chainId, epoch, sequence, kind, detail, through = gap ? through : null, reopened = again is not null },
            cancellationToken);
        // Its alert, once the break is recorded (an alert names the break it is about). One that cannot be recorded now is
        // found again by the next run, or given its alert by the alert monitor.
        if (recorded is not null)
            await RefreshAlertAsync(recorded, cancellationToken);
        return AuditBreakReport.New;
    }

    /// <summary>Opens the break's alert, or refreshes the open one; never throws, so the run goes on.</summary>
    private async Task RefreshAlertAsync(AuditChainBreak found, CancellationToken cancellationToken)
    {
        try
        {
            await alerts.OpenOrRefreshAsync(AuditAlertKinds.Break, found.ChainId, found.Id, AlertDetail(found), cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(exception, "The alert of the audit break in chain {ChainId} at entry {Sequence} could not be recorded; the alert monitor tries again.",
                found.ChainId, found.Sequence);
        }
    }

    /// <summary>A break's alert's detail: its kind, place and what was found.</summary>
    internal static string AlertDetail(AuditChainBreak found) =>
        $"{char.ToUpperInvariant(Describe(found.Kind)[0])}{Describe(found.Kind)[1..]} at entry {found.Sequence}" +
        (found.ThroughSequence is { } through && through > found.Sequence ? $" to {through}" : "") +
        $" of {Name(found.ChainId)} (epoch {found.Epoch}). {found.Detail}";

    /// <summary>Whether a break's scope (its extent, its rows' state, its acknowledgement; PR 5e) is as the application wrote it.</summary>
    internal static async Task<bool> ScopeChecksOutAsync(AuditKeyRing keys, AuditChainBreak record, CancellationToken cancellationToken)
    {
        if (record.ScopeMac is null)
            return false;
        var (state, recordKey) = await keys.FindAsync(record.KeyId, cancellationToken);
        return state == AuditKeyState.Available && recordKey!.Verifies(record.ScopeCanonical(record.KeyId), record.ScopeMac);
    }

    /// <summary>Whether a break's record is as the application wrote it: its MAC checks out with a key that can be read.</summary>
    internal static async Task<bool> ChecksOutAsync(AuditKeyRing keys, AuditChainBreak record, CancellationToken cancellationToken)
    {
        var (state, recordKey) = await keys.FindAsync(record.KeyId, cancellationToken);
        return state == AuditKeyState.Available && recordKey!.Verifies(record.Canonical(record.KeyId), record.Mac);
    }

    internal static string Describe(string kind) => kind switch
    {
        AuditBreakKinds.AlteredContent => "altered content",
        AuditBreakKinds.AlteredRow => "altered row",
        AuditBreakKinds.UnauthenticatedInsert => "unauthenticated insert",
        AuditBreakKinds.MissingRows => "missing rows",
        AuditBreakKinds.DeletedTail => "deleted tail",
        AuditBreakKinds.DeletedChain => "deleted chain",
        AuditBreakKinds.AlteredHead => "altered head",
        AuditBreakKinds.KeyUnavailable => "key unavailable",
        _ => kind,
    };

    internal static string Name(string chainId) => AuditChainNames.Describe(chainId);
}
